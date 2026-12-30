// Copyright (c) Microsoft. All rights reserved.

use std::collections::{BTreeMap, HashMap};
use std::path::{Component, Path, PathBuf};
use std::sync::Arc;
use std::time::{Duration, SystemTime, UNIX_EPOCH};
use std::{process, str};

use anyhow::Context;
use hyper::body::Incoming;
use hyper_util::client::legacy::connect::Connect;
use sysinfo::{Disks, Process, System};
use tokio::sync::Mutex;
use tokio::sync::mpsc::UnboundedSender;
use url::Url;

use docker::apis::{Configuration, DockerApi, DockerApiClient};
use docker::models::{ContainerCreateBody, ContainerTopResponse, Ipam, NetworkConfig};
use edgelet_core::{
    DiskInfo, LogOptions, Module, ModuleAction, ModuleRegistry, ModuleRuntime, ModuleRuntimeState,
    RegistryOperation, RuntimeOperation, SystemInfo as CoreSystemInfo, SystemResources, UrlExt,
};
use edgelet_settings::{
    DockerConfig, Ipam as CoreIpam, MobyNetwork, ModuleSpec, RuntimeSettings, Settings,
};
use edgelet_utils::ensure_not_empty;
use http_common::Connector;

use crate::error::Error;
use crate::module::{DockerModule, MODULE_TYPE as DOCKER_MODULE_TYPE, runtime_state};
use crate::{ImagePruneData, MakeModuleRuntime};

type Deserializer = &'static mut serde_json::Deserializer<serde_json::de::IoRead<std::io::Empty>>;

const OWNER_LABEL_KEY: &str = "net.azure-devices.edge.owner";
const OWNER_LABEL_VALUE: &str = "Microsoft.Azure.Devices.Edge.Agent";
const ORIGINAL_IMAGE_LABEL_KEY: &str = "net.azure-devices.edge.original-image";
const LABELS: &[&str] = &["net.azure-devices.edge.owner=Microsoft.Azure.Devices.Edge.Agent"];

#[derive(Clone)]
pub struct DockerModuleRuntime<C> {
    client: DockerApiClient<C>,
    system_resources: Arc<Mutex<System>>,
    create_socket_channel: UnboundedSender<ModuleAction>,
    allow_elevated_docker_permissions: bool,
    allowed_bind_sources: Vec<PathBuf>,
    workload_socket_dir: PathBuf,
    management_socket: Option<PathBuf>,
    agent_name: String,
    additional_info: BTreeMap<String, String>,
    image_use_data: ImagePruneData,
}

impl<C> DockerModuleRuntime<C> {
    // Each module may access only its own workload socket; only Edge Agent may access management.
    fn implicit_bind_sources(&self, module_name: &str) -> Vec<PathBuf> {
        let mut sources = vec![self.workload_socket_dir.join(format!("{module_name}.sock"))];

        if module_name == self.agent_name
            && let Some(management_socket) = &self.management_socket
        {
            sources.push(management_socket.clone());
        }

        sources
    }
}

fn merge_env(cur_env: Option<&[String]>, new_env: &BTreeMap<String, String>) -> Vec<String> {
    // build a new merged map containing string slices for keys and values
    // pointing into String instances in new_env
    let mut merged_env = BTreeMap::new();
    merged_env.extend(new_env.iter().map(|(k, v)| (k.as_str(), v.as_str())));

    if let Some(env) = cur_env {
        // extend merged_env with variables in cur_env (again, these are
        // only string slices pointing into strings inside cur_env)
        merged_env.extend(env.iter().filter_map(|s| {
            let mut tokens = s.splitn(2, '=');
            tokens
                .next()
                .map(|key| (key, tokens.next().unwrap_or_default()))
        }));
    }

    // finally build a new Vec<String>; we alloc new strings here
    merged_env
        .iter()
        .map(|(key, value)| format!("{key}={value}"))
        .collect()
}

impl<C> std::fmt::Debug for DockerModuleRuntime<C> {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("DockerModuleRuntime").finish()
    }
}

#[async_trait::async_trait]
impl<C> ModuleRegistry for DockerModuleRuntime<C>
where
    C: Clone + Connect + Send + Sync + 'static,
{
    type Config = DockerConfig;

    async fn pull(&self, config: &Self::Config) -> anyhow::Result<()> {
        let image = config.image().to_owned();
        let is_content_trust_enabled = false;

        if is_content_trust_enabled {
            log::info!("Pulling image via digest {image}...");
        } else {
            log::info!("Pulling image via tag {image}...");
        }

        let creds = match config.auth() {
            Some(a) => {
                let json = serde_json::to_string(&a).with_context(|| {
                    Error::RegistryOperation(RegistryOperation::PullImage(image.clone()))
                })?;
                let engine = base64::engine::general_purpose::URL_SAFE;
                base64::Engine::encode(&engine, json)
            }
            None => String::new(),
        };

        self.client
            .image_create(&image, "", "", "", "", "", &creds, "")
            .await
            .context(Error::Docker)
            .map_err(|e| {
                log::warn!("{e:?}");
                e
            })
            .with_context(|| {
                Error::RegistryOperation(RegistryOperation::PullImage(image.clone()))
            })?;

        log::info!("Successfully pulled image {image}");

        // Now, get the image_id of the image we just pulled for image garbage collection in future
        match self.list_images().await {
            Ok(image_name_to_id) => {
                if image_name_to_id.is_empty() {
                    log::error!(
                        "No docker images present on device: {image} was just pulled, but not found on device"
                    );
                } else if let Some(image_id) = image_name_to_id.get(config.image()) {
                    self.image_use_data.record_image_use_timestamp(image_id)?;
                } else {
                    log::warn!(
                        "Could not retrieve image id. {image} was not added to image garbage collection list and will not be garbage collected"
                    );
                }
            }
            Err(e) => log::error!("Could not get list of docker images: {e}"),
        }

        Ok(())
    }

    async fn remove(&self, name: &str) -> anyhow::Result<()> {
        log::info!("Removing image {name}...");

        ensure_not_empty(name).with_context(|| {
            Error::RegistryOperation(RegistryOperation::RemoveImage(name.to_string()))
        })?;

        self.client
            .image_delete(name, true, false)
            .await
            .context(Error::Docker)
            .map_err(|e| {
                log::warn!("{e:?}");
                e
            })
            .with_context(|| {
                Error::RegistryOperation(RegistryOperation::RemoveImage(name.to_string()))
            })?;

        log::info!("Successfully removed image {name}");
        Ok(())
    }
}

#[async_trait::async_trait]
impl MakeModuleRuntime for DockerModuleRuntime<Connector> {
    type Config = DockerConfig;
    type Settings = Settings;
    type ModuleRuntime = Self;

    async fn make_runtime(
        settings: &Settings,
        create_socket_channel: UnboundedSender<ModuleAction>,
        image_use_data: ImagePruneData,
    ) -> anyhow::Result<Self::ModuleRuntime> {
        log::info!("Initializing module runtime...");

        let client = init_client(settings.moby_runtime().uri())?;
        create_network_if_missing(settings, &client).await?;

        // to avoid excessive FD usage, we will not allow sysinfo to keep files open.
        sysinfo::set_open_files_limit(0);
        let system_resources = System::new_all();
        log::info!("Successfully initialized module runtime");

        let workload_socket_dir = settings.homedir().canonicalize()?.join("mnt");
        let management_socket = socket_path(settings.connect().management_uri());

        let runtime = Self {
            client,
            system_resources: Arc::new(Mutex::new(system_resources)),
            create_socket_channel,
            allow_elevated_docker_permissions: settings.allow_elevated_docker_permissions(),
            allowed_bind_sources: settings.allowed_bind_sources().to_vec(),
            workload_socket_dir,
            management_socket,
            agent_name: settings.agent().name().to_owned(),
            additional_info: settings.additional_info().clone(),
            image_use_data,
        };

        Ok(runtime)
    }
}

pub fn init_client(docker_url: &Url) -> anyhow::Result<DockerApiClient<Connector>> {
    // build the hyper client
    let connector = Connector::new(docker_url).context(Error::Initialization)?;

    // extract base path - the bit that comes after the scheme
    let base_path = docker_url
        .to_base_path()
        .context(Error::Initialization)?
        .to_str()
        .ok_or(Error::Initialization)?
        .to_string();

    let configuration = Configuration {
        base_path,
        uri_composer: Box::new(|base_path, path| {
            // https://docs.rs/hyperlocal/0.6.0/src/hyperlocal/lib.rs.html#59
            let host = hex::encode(base_path.as_bytes());
            let host_str = format!("unix://{host}:0{path}");
            Ok(host_str.parse()?)
        }),
        ..Default::default()
    };

    Ok(DockerApiClient::new(connector).with_configuration(configuration))
}

async fn create_network_if_missing(
    settings: &Settings,
    client: &DockerApiClient<Connector>,
) -> anyhow::Result<()> {
    let (enable_ipv6, ipam) = get_ipv6_settings(settings.moby_runtime().network());
    let network_id = settings.moby_runtime().network().name();
    log::info!("Using runtime network id {network_id}");

    let filter = format!(r#"{{"name":{{"{network_id}":true}}}}"#);
    let existing_iotedge_networks = client
        .network_list(&filter)
        .await
        .context(Error::Docker)
        .map_err(|e| {
            log::warn!("{e:?}");
            e
        })
        .context(Error::RuntimeOperation(RuntimeOperation::Init))?;

    if existing_iotedge_networks.is_empty() {
        let network_config = NetworkConfig {
            name: network_id.to_owned(),
            ipam,
            enable_ipv6: Some(enable_ipv6),
        };

        client
            .network_create(network_config)
            .await
            .context(Error::Docker)
            .map_err(|e| {
                log::warn!("{e:?}");
                e
            })
            .context(Error::RuntimeOperation(RuntimeOperation::Init))?;
    }

    Ok(())
}

fn get_ipv6_settings(network_configuration: &MobyNetwork) -> (bool, Option<Ipam>) {
    if let MobyNetwork::Network(network) = network_configuration {
        let ipv6 = network.ipv6().unwrap_or_default();
        network.ipam().and_then(CoreIpam::config).map_or_else(
            || (ipv6, None),
            |ipam_config| {
                let config = ipam_config
                    .iter()
                    .map(|ipam_config| {
                        let mut config_map = BTreeMap::new();

                        if let Some(gateway_config) = ipam_config.gateway() {
                            config_map.insert("Gateway".to_string(), gateway_config.to_string());
                        }

                        if let Some(subnet_config) = ipam_config.subnet() {
                            config_map.insert("Subnet".to_string(), subnet_config.to_string());
                        }

                        if let Some(ip_range_config) = ipam_config.ip_range() {
                            config_map.insert("IPRange".to_string(), ip_range_config.to_string());
                        }

                        config_map
                    })
                    .collect();

                (
                    ipv6,
                    Some(Ipam {
                        config: Some(config),
                    }),
                )
            },
        )
    } else {
        (false, None)
    }
}

#[async_trait::async_trait]
impl<C> ModuleRuntime for DockerModuleRuntime<C>
where
    C: Clone + Connect + Send + Sync + 'static,
{
    type Config = DockerConfig;
    type Module = DockerModule<C>;
    type ModuleRegistry = Self;

    async fn create(&self, mut module: ModuleSpec<Self::Config>) -> anyhow::Result<()> {
        log::info!("Creating module {}...", module.name());

        // we only want "docker" modules
        if module.r#type() != DOCKER_MODULE_TYPE {
            return Err(Error::InvalidModuleType(module.r#type().to_string()).into());
        }

        unset_privileged(
            self.allow_elevated_docker_permissions,
            module.config_mut().create_options_mut(),
        );
        drop_unsafe_privileges(
            self.allow_elevated_docker_permissions,
            module.config_mut().create_options_mut(),
        );
        let module_name = module.name().to_owned();
        let implicit_bind_sources = self.implicit_bind_sources(&module_name);
        filter_privileged_properties(
            self.allow_elevated_docker_permissions,
            &self.allowed_bind_sources,
            &implicit_bind_sources,
            &module_name,
            module.config_mut().create_options_mut(),
        );

        let image = module.config().image().to_owned();
        let is_content_trust_enabled = false;

        if is_content_trust_enabled {
            log::info!("Creating image via digest {image}...");
        } else {
            log::info!("Creating image via tag {image}...");
        }

        log::debug!("Creating container {} with image {image}...", module.name());

        let mut create_options = module.config().create_options().clone();

        create_options.image = Some(image);

        create_options.env = Some(merge_env(create_options.env.as_deref(), module.env()));

        let labels = create_options.labels.get_or_insert_default();
        labels.insert(OWNER_LABEL_KEY.to_string(), OWNER_LABEL_VALUE.to_string());
        labels.insert(
            ORIGINAL_IMAGE_LABEL_KEY.to_string(),
            module.config().image().to_string(),
        );

        // Here we don't add the container to the iot edge docker network as the edge-agent is expected to do that.
        // It contains the logic to add a container to the iot edge network only if a network is not already specified.
        self.client
            .container_create(module.name(), "", create_options)
            .await
            .context(Error::Docker)
            .map_err(|e| {
                log::warn!("{e:?}");
                e
            })
            .with_context(|| {
                Error::RuntimeOperation(RuntimeOperation::CreateModule(module.name().to_string()))
            })?;

        // Now, get the image id of the image associated with the module we started
        let module_with_details = self.get(module.name()).await?;

        // update image use timestamp for image garbage collection job later
        self.image_use_data.record_image_use_timestamp(
            module_with_details
                .0
                .config()
                .image_hash()
                .ok_or(Error::GetImageId())?,
        )?;

        Ok(())
    }

    async fn get(&self, id: &str) -> anyhow::Result<(Self::Module, ModuleRuntimeState)> {
        log::debug!("Getting module {id}...");

        ensure_not_empty(id)
            .with_context(|| Error::RuntimeOperation(RuntimeOperation::GetModule(id.to_owned())))?;

        let response = self
            .client
            .container_inspect(id, false)
            .await
            .context(Error::Docker)
            .with_context(|| Error::RuntimeOperation(RuntimeOperation::GetModule(id.to_owned())))?;

        let name = response
            .name
            .ok_or_else(|| Error::RuntimeOperation(RuntimeOperation::GetModule(id.to_owned())))?;
        let name = name.trim_start_matches('/').to_owned();

        let mut create_options = ContainerCreateBody::default();
        let mut image = name.clone();

        if let Some(config) = response.config
            && let Some(labels) = config.labels
        {
            // Conversion of HashMap to BTreeMap.
            let mut btree_labels = std::collections::BTreeMap::new();

            for (key, value) in labels {
                btree_labels.insert(key.clone(), value.clone());

                if key == "net.azure-devices.edge.original-image" {
                    image = value;
                }
            }

            create_options.labels = Some(btree_labels);
        }

        let mut config = DockerConfig::new(
            image,
            create_options,
            None,
            None,
            self.allow_elevated_docker_permissions,
        )
        .map_err(|_| Error::RuntimeOperation(RuntimeOperation::GetModule(id.to_string())))?;

        if let Some(image_hash) = response.image {
            config = config.with_image_hash(image_hash.clone());
        }

        let module = DockerModule::new(self.client.clone(), name, config).with_context(|| {
            Error::RuntimeOperation(RuntimeOperation::GetModule(id.to_string()))
        })?;
        let state = runtime_state(response.id, response.state);

        Ok((module, state))
    }

    async fn start(&self, id: &str) -> anyhow::Result<()> {
        log::info!("Starting module {id}...");

        ensure_not_empty(id).with_context(|| {
            Error::RuntimeOperation(RuntimeOperation::StartModule(id.to_owned()))
        })?;

        let (sender, receiver) = tokio::sync::oneshot::channel::<()>();

        self.create_socket_channel
            .send(ModuleAction::Start(id.to_string(), sender))
            .map_err(|_| {
                log::error!("Could not notify workload manager, start of module: {id}");
                Error::RuntimeOperation(RuntimeOperation::StartModule(id.to_string()))
            })?;

        receiver.await.map_err(|_| {
            log::error!("Could not wait on workload manager response, start of module: {id}");
            Error::RuntimeOperation(RuntimeOperation::StartModule(id.to_owned()))
        })?;

        self.client
            .container_start(id, "")
            .await
            .context(Error::Docker)
            .map_err(|e| {
                log::warn!("{e:?}");
                e
            })
            .with_context(|| Error::RuntimeOperation(RuntimeOperation::StartModule(id.to_owned())))
    }

    async fn stop(&self, id: &str, wait_before_kill: Option<Duration>) -> anyhow::Result<()> {
        log::info!("Stopping module {id}...");

        ensure_not_empty(id).with_context(|| {
            Error::RuntimeOperation(RuntimeOperation::StopModule(id.to_owned()))
        })?;

        #[allow(clippy::cast_possible_truncation, clippy::cast_sign_loss)]
        let wait_timeout = wait_before_kill.map(|s| match s.as_secs() {
            s if s > i32::MAX as u64 => i32::MAX,
            s => s as i32,
        });

        self.create_socket_channel
            .send(ModuleAction::Stop(id.to_string()))
            .map_err(|_| {
                log::error!("Could not notify workload manager, stop of module: {id}");
                Error::RuntimeOperation(RuntimeOperation::GetModule(id.to_string()))
            })?;

        self.client
            .container_stop(id, wait_timeout)
            .await
            .context(Error::Docker)
            .map_err(|e| {
                log::warn!("{e:?}");
                e
            })
            .with_context(|| Error::RuntimeOperation(RuntimeOperation::StopModule(id.to_owned())))
    }

    async fn restart(&self, id: &str) -> anyhow::Result<()> {
        log::info!("Restarting module {id}...");
        ensure_not_empty(id).with_context(|| {
            Error::RuntimeOperation(RuntimeOperation::RestartModule(id.to_owned()))
        })?;

        self.client
            .container_restart(id, None)
            .await
            .context(Error::Docker)
            .map_err(|e| {
                log::warn!("{e:?}");
                e
            })
            .with_context(|| {
                Error::RuntimeOperation(RuntimeOperation::RestartModule(id.to_owned()))
            })
    }

    async fn remove(&self, id: &str) -> anyhow::Result<()> {
        // get the image id of the image associated with the module we want to delete
        let module_with_details = self.get(id).await?;
        let image_id = module_with_details
            .0
            .config()
            .image_hash()
            .ok_or(Error::GetImageId())?;

        log::info!("Removing module {id}...");

        ensure_not_empty(id).with_context(|| {
            Error::RuntimeOperation(RuntimeOperation::RemoveModule(id.to_owned()))
        })?;

        self.client
            .container_delete(
                id, /* remove volumes */ false, /* force */ true,
                /* remove link */ false,
            )
            .await
            .context(Error::Docker)
            .map_err(|e| {
                log::warn!("{e:?}");
                e
            })
            .with_context(|| {
                Error::RuntimeOperation(RuntimeOperation::RemoveModule(id.to_owned()))
            })?;

        // update image use timestamp for image garbage collection job later
        self.image_use_data.record_image_use_timestamp(image_id)?;

        // Remove the socket to avoid having socket files polluting the home folder.
        self.create_socket_channel
            .send(ModuleAction::Remove(id.to_string()))
            .map_err(|_| {
                log::error!("Could not notify workload manager, remove of module: {id}");
                anyhow::anyhow!(Error::RuntimeOperation(RuntimeOperation::GetModule(
                    id.to_string()
                )))
            })
    }

    async fn system_info(&self) -> anyhow::Result<CoreSystemInfo> {
        log::info!("Querying system info...");

        let total_memory = {
            let mut system_resources = self.system_resources.as_ref().lock().await;
            system_resources.refresh_memory();
            total_memory_bytes(&system_resources)
        };

        let mut system_info = CoreSystemInfo::default();

        let docker_info = self
            .client
            .system_info()
            .await
            .context(Error::Docker)
            .context(Error::RuntimeOperation(RuntimeOperation::SystemInfo))?;
        system_info
            .server_version
            .clone_from(&docker_info.server_version);
        system_info.total_memory = Some(total_memory);
        system_info.merge_additional(self.additional_info.clone());

        log::info!("Successfully queried system info");
        Ok(system_info)
    }

    async fn system_resources(&self) -> anyhow::Result<SystemResources> {
        log::info!("Querying system resources...");

        let uptime = nix::sys::sysinfo::sysinfo()?.uptime().as_secs();

        // Get system resources
        let mut system_resources = self.system_resources.as_ref().lock().await;
        system_resources.refresh_all();

        let start_time = system_resources
            .process(sysinfo::Pid::from_u32(process::id()))
            .map_or_default(Process::start_time);

        let current_time = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap_or_default()
            .as_secs();

        let used_cpu = system_resources.global_cpu_usage();
        let total_memory = total_memory_bytes(&system_resources);
        let used_memory = used_memory_bytes(&system_resources);

        let disks = Disks::new_with_refreshed_list()
            .list()
            .iter()
            .map(|disk| {
                DiskInfo::new(
                    disk.name().to_string_lossy().into_owned(),
                    disk.available_space(),
                    disk.total_space(),
                    disk.file_system().to_string_lossy().into_owned(),
                    format!("{:?}", disk.kind()),
                )
            })
            .collect();

        // Get Docker Stats
        // Note a for_each loop is used for simplicity with async operations
        // While a stream could be used for parallel operations, it isn't necessary here
        let modules = self.list().await?;
        let mut docker_stats = Vec::with_capacity(modules.len());
        for module in modules {
            let stats = self
                .client
                .container_stats(module.name(), false, false)
                .await
                .context(Error::Docker)?;

            docker_stats.push(stats);
        }
        let docker_stats = serde_json::to_string(&docker_stats)
            .map_err(|_| Error::RuntimeOperation(RuntimeOperation::SystemResources))?;

        Ok(SystemResources::new(
            uptime,
            current_time - start_time,
            used_cpu,
            used_memory,
            total_memory,
            disks,
            docker_stats,
        ))
    }

    async fn list(&self) -> anyhow::Result<Vec<Self::Module>> {
        log::debug!("Listing modules...");

        let mut filters = HashMap::new();
        filters.insert("label", LABELS);
        let filters = serde_json::to_string(&filters)
            .context(Error::RuntimeOperation(RuntimeOperation::ListModules))?;

        let containers = self
            .client
            .container_list(
                true,  /*all*/
                0,     /*limit*/
                false, /*size*/
                &filters,
            )
            .await
            .context(Error::Docker)
            .context(Error::RuntimeOperation(RuntimeOperation::ListModules))?;

        let result = containers
            .into_iter()
            .flat_map(|container| {
                DockerConfig::new(
                    container.image,
                    ContainerCreateBody {
                        labels: Some(container.labels),
                        ..Default::default()
                    },
                    None,
                    None,
                    self.allow_elevated_docker_permissions,
                )
                .map(|config| {
                    (
                        container
                            .names
                            .first()
                            .map_or("Unknown", |s| &s[1..])
                            .to_owned(),
                        config.with_image_hash(container.image_id),
                    )
                })
            })
            .flat_map(|(name, config)| DockerModule::new(self.client.clone(), name, config))
            .collect();

        Ok(result)
    }

    async fn list_with_details(&self) -> anyhow::Result<Vec<(Self::Module, ModuleRuntimeState)>> {
        let mut result = Vec::new();
        for module in self.list().await? {
            // Note, if error calling just drop module from list
            match self.get(module.name()).await {
                Ok(module_with_details) => {
                    result.push(module_with_details);
                }
                Err(err) => {
                    log::warn!(
                        "error when getting details for {}: {:?}",
                        module.name(),
                        err
                    );
                }
            }
        }

        Ok(result)
    }

    async fn list_images(&self) -> anyhow::Result<HashMap<String, String>> {
        let images = self
            .client
            .images_list(false, "", false)
            .await
            .context(Error::Docker)
            .map_err(|e| {
                log::warn!("{e:?}");
                e
            })
            .context(Error::RuntimeOperation(RuntimeOperation::ListImages))?;

        let result = images
            .into_iter()
            .flat_map(|image| {
                image
                    .repo_tags
                    .into_iter()
                    .flatten()
                    .map(move |name| (name, image.id.clone()))
            })
            .collect();
        Ok(result)
    }

    async fn logs(&self, id: &str, options: &LogOptions) -> anyhow::Result<Incoming> {
        log::info!("Getting logs for module {id}...");

        self.client
            .container_logs(
                id,
                options.follow(),
                true,
                true,
                options.since(),
                options.until(),
                options.timestamps(),
                &options.tail().to_string(),
            )
            .await
            .context(Error::Docker)
            .map_err(|e| {
                log::warn!("{e:?}");
                e
            })
    }

    async fn remove_all(&self) -> anyhow::Result<()> {
        let modules = self.list().await?;
        let mut remove = vec![];

        for module in &modules {
            remove.push(ModuleRuntime::remove(self, module.name()));
        }

        for result in futures_util::future::join_all(remove).await {
            if let Err(err) = result {
                log::warn!("Failed to remove module: {err:?}");
            }
        }

        Ok(())
    }

    async fn stop_all(&self, wait_before_kill: Option<Duration>) -> anyhow::Result<()> {
        let modules = self.list().await?;
        let mut stop = vec![];

        for module in &modules {
            stop.push(self.stop(module.name(), wait_before_kill));
        }

        for result in futures_util::future::join_all(stop).await {
            if let Err(err) = result {
                log::warn!("Failed to stop module: {err:?}");
            }
        }

        Ok(())
    }

    async fn module_top(&self, id: &str) -> anyhow::Result<Vec<i32>> {
        let top_response = self
            .client
            .container_top(id, "")
            .await
            .context(Error::Docker)
            .map_err(|e| {
                log::warn!("{e:?}");
                e
            })
            .with_context(|| Error::RuntimeOperation(RuntimeOperation::TopModule(id.to_owned())))?;

        let pids = parse_top_response::<Deserializer>(top_response)
            .with_context(|| Error::RuntimeOperation(RuntimeOperation::TopModule(id.to_owned())))?;

        Ok(pids)
    }

    fn registry(&self) -> &Self::ModuleRegistry {
        self
    }

    fn error_code(error: &anyhow::Error) -> hyper::StatusCode {
        if let Some(error) = error.root_cause().downcast_ref::<docker::apis::ApiError>() {
            error.code
        } else {
            hyper::StatusCode::INTERNAL_SERVER_ERROR
        }
    }
}

fn total_memory_bytes(system_resources: &System) -> u64 {
    system_resources.total_memory()
}

fn used_memory_bytes(system_resources: &System) -> u64 {
    system_resources.used_memory()
}

fn parse_top_response<'de, D>(resp: ContainerTopResponse) -> Result<Vec<i32>, D::Error>
where
    D: serde::Deserializer<'de>,
{
    let titles = resp
        .titles
        .ok_or_else(|| serde::de::Error::missing_field("Titles"))?;
    let pid_index = titles.iter().position(|s| s == "PID").ok_or_else(|| {
        serde::de::Error::invalid_value(
            serde::de::Unexpected::Seq,
            &"array including the column title 'PID'",
        )
    })?;
    let processes = resp
        .processes
        .ok_or_else(|| serde::de::Error::missing_field("Processes"))?;
    let pids = processes
        .iter()
        .map(|p| {
            let val = p.get(pid_index).ok_or_else(|| {
                serde::de::Error::invalid_length(
                    p.len(),
                    &&*format!("at least {} columns", pid_index + 1),
                )
            })?;
            let pid = val.parse::<i32>().map_err(|_| {
                serde::de::Error::invalid_value(
                    serde::de::Unexpected::Str(val),
                    &"a process ID number",
                )
            })?;
            Ok(pid)
        })
        .collect::<Result<_, _>>();

    pids
}

// Disallow adding privileged and other capabilities if allow_elevated_docker_permissions is false
fn unset_privileged(
    allow_elevated_docker_permissions: bool,
    create_options: &mut ContainerCreateBody,
) {
    if allow_elevated_docker_permissions {
        return;
    }
    if let Some(config) = &mut create_options.host_config
        && (config.privileged == Some(true) || config.cap_add.as_ref().map_or(0, Vec::len) != 0)
    {
        log::warn!(
            "Privileged capabilities are disallowed on this device. Privileged capabilities can be used to gain root access. If a module needs to run as privileged, and you are aware of the consequences, set `allow_elevated_docker_permissions` to `true` in the config.toml and restart the service."
        );

        config.privileged = Some(false);
        config.cap_add = None;
    }
}

fn drop_unsafe_privileges(
    allow_elevated_docker_permissions: bool,
    create_options: &mut ContainerCreateBody,
) {
    // Don't change default behavior unless privileged containers are disallowed
    if allow_elevated_docker_permissions {
        return;
    }

    // These capabilities are provided by default and can be used to gain root access:
    // https://labs.f-secure.com/blog/helping-root-out-of-the-container/
    // They must be explicitly enabled
    let mut caps_to_drop = vec!["CHOWN".to_owned(), "SETUID".to_owned()];

    let host_config = create_options.host_config.get_or_insert_default();

    // Don't drop caps that the user added explicitly
    if let Some(cap_add) = &host_config.cap_add {
        caps_to_drop.retain(|cap_drop| {
            !(cap_add.contains(cap_drop) || cap_add.contains(&format!("CAP_{cap_drop}")))
        });
    }

    // Add customer specified cap_drops
    if let Some(cap_drop) = &host_config.cap_drop {
        caps_to_drop.extend_from_slice(cap_drop);
    }

    host_config.cap_drop = Some(caps_to_drop);
}

fn socket_path(uri: &Url) -> Option<PathBuf> {
    (uri.scheme() == "unix").then(|| PathBuf::from(uri.path()))
}

// TODO(rustup): Replace with Path::normalize_lexically when it is stabilized.
fn normalize_lexically(path: &Path) -> Option<PathBuf> {
    if !path.is_absolute() {
        return None;
    }

    let mut normalized = PathBuf::from("/");
    for component in path.components() {
        match component {
            Component::RootDir | Component::CurDir => {}
            Component::Normal(component) => normalized.push(component),
            Component::ParentDir => {
                if !normalized.pop() {
                    return None;
                }
            }
            Component::Prefix(_) => return None,
        }
    }

    Some(normalized)
}

fn is_allowed_bind_source(
    source: &Path,
    allowed_bind_sources: &[PathBuf],
    implicit_bind_sources: &[PathBuf],
) -> bool {
    let Some(source) = normalize_lexically(source) else {
        return false;
    };

    // Runtime sockets require exact matches;
    // configured sources allow all descendants.
    implicit_bind_sources
        .iter()
        .filter_map(|path| normalize_lexically(path))
        .any(|path| source == path)
        || allowed_bind_sources
            .iter()
            .filter_map(|path| normalize_lexically(path))
            .any(|path| source.starts_with(path))
}

fn remove_case_insensitive_keys(
    properties: &mut BTreeMap<String, serde_json::Value>,
    keys: &[&str],
) -> bool {
    let original_len = properties.len();
    properties.retain(|property, _| {
        property.is_ascii() && !keys.iter().any(|key| property.eq_ignore_ascii_case(key))
    });
    properties.len() != original_len
}

fn has_volume_driver_config(properties: &BTreeMap<String, serde_json::Value>) -> bool {
    properties
        .iter()
        .filter(|(property, _)| property.eq_ignore_ascii_case("VolumeOptions"))
        .filter_map(|(_, value)| value.as_object())
        .any(|options| {
            options.iter().any(|(property, value)| {
                !property.is_ascii()
                    || (property.eq_ignore_ascii_case("DriverConfig") && !value.is_null())
            })
        })
}

fn filter_privileged_properties(
    allow_elevated_docker_permissions: bool,
    allowed_bind_sources: &[PathBuf],
    implicit_bind_sources: &[PathBuf],
    module_name: &str,
    create_options: &mut ContainerCreateBody,
) {
    // These properties may allow elevation of container privilege.
    // Drop them if allow_elevated_docker_permissions is not set.
    const DISALLOWED_PROPERTIES: [&str; 16] = [
        "Devices",
        "PidMode",
        "NetworkMode",
        "IpcMode",
        "SecurityOpt",
        "UsernsMode",
        "CgroupParent",
        "DeviceCgroupRules",
        // Docker uses its default lists only when these are omitted;
        // an empty list unmasks /proc and /sys paths.
        "MaskedPaths",
        "ReadonlyPaths",
        "CgroupnsMode",
        "UTSMode",
        "DeviceRequests",
        "GroupAdd",
        "Runtime",
        "Sysctls",
    ];

    if allow_elevated_docker_permissions {
        return;
    }

    if remove_case_insensitive_keys(&mut create_options.other_properties, &DISALLOWED_PROPERTIES) {
        log::warn!(
            "At least one of the following disallowed properties {DISALLOWED_PROPERTIES:?} was removed from the container create body. Set `allow_elevated_docker_permissions = true` in config.toml to allow usage of these properties."
        );
    }

    if remove_case_insensitive_keys(&mut create_options.other_properties, &["HostConfig"]) {
        log::warn!(
            "Removing case-insensitive duplicate of Docker field `HostConfig` from module '{module_name}'."
        );
    }

    let Some(host_config) = &mut create_options.host_config else {
        return;
    };

    let original_len = host_config.other_properties.len();
    host_config.other_properties.retain(|property, value| {
        property.is_ascii()
            && ((property.eq_ignore_ascii_case("NetworkMode") && value.as_str() == Some("none"))
                || !DISALLOWED_PROPERTIES
                    .iter()
                    .any(|key| property.eq_ignore_ascii_case(key)))
    });
    if host_config.other_properties.len() != original_len {
        log::warn!(
            "Removing disallowed Docker HostConfig properties from module '{module_name}'. Set `allow_elevated_docker_permissions = true` in config.toml to allow usage of these properties."
        );
    }

    if remove_case_insensitive_keys(
        &mut host_config.other_properties,
        &[
            "Binds",
            "Mounts",
            "VolumesFrom",
            "Privileged",
            "CapAdd",
            "CapDrop",
        ],
    ) {
        log::warn!(
            "Removing case-insensitive duplicate Docker permission fields from module '{module_name}'."
        );
    }

    if let Some(binds) = &mut host_config.binds {
        binds.retain(|bind| {
            let Some((source, _)) = bind.split_once(':') else {
                return true;
            };
            if source.is_empty() {
                log::warn!("Removing malformed bind '{bind}' from module '{module_name}'.");
                return false;
            }
            let source = Path::new(source);
            // A non-absolute source in Binds is interpreted as a Docker volume name,
            // not as a host filesystem path.
            if !source.is_absolute() {
                return true;
            }

            let allowed =
                is_allowed_bind_source(source, allowed_bind_sources, implicit_bind_sources);

            if !allowed {
                log::warn!(
                    "Removing disallowed host bind '{bind}' from module '{module_name}'. Add its source to `allowed_bind_sources` in config.toml to allow it."
                );
            }

            allowed
        });
    }

    if let Some(mounts) = &mut host_config.mounts {
        mounts.retain(|mount| {
            if mount.other_properties.keys().any(|property| {
                !property.is_ascii()
                    || property.eq_ignore_ascii_case("Source")
                    || property.eq_ignore_ascii_case("Type")
            }) {
                log::warn!(
                    "Removing mount with a case-insensitive duplicate source or type from module '{module_name}'."
                );
                return false;
            }

            if mount.r#type.as_deref() == Some("volume")
                && has_volume_driver_config(&mount.other_properties)
            {
                log::warn!(
                    "Removing volume mount with driver configuration from module '{module_name}'. Volume drivers can expose disallowed host paths."
                );
                return false;
            }

            if mount.r#type.as_deref() != Some("bind") {
                return true;
            }

            let allowed = mount.source.as_deref().is_some_and(|source| {
                is_allowed_bind_source(
                    Path::new(source),
                    allowed_bind_sources,
                    implicit_bind_sources,
                )
            });

            if !allowed {
                log::warn!(
                    "Removing disallowed host bind mount '{:?}' from module '{module_name}'. Add its source to `allowed_bind_sources` in config.toml to allow it.",
                    mount.source
                );
            }

            allowed
        });
    }

    if host_config
        .volumes_from
        .take()
        .is_some_and(|volumes_from| !volumes_from.is_empty())
    {
        log::warn!(
            "Removing `VolumesFrom` from module '{module_name}'. Inherited volumes can expose disallowed host paths."
        );
    }
}

#[cfg(test)]
mod tests {
    use std::process::{Command, Stdio};

    use docker::models::{HostConfig, Mount};
    use tokio::io::{AsyncReadExt, AsyncWriteExt};

    use super::*;

    #[test]
    fn parse_top_response_returns_pid_array() {
        let response = ContainerTopResponse {
            titles: Some(vec!["PID".to_string()]),
            processes: Some(vec![vec!["123".to_string()]]),
        };

        let pids = parse_top_response::<Deserializer>(response);

        assert_eq!(vec![123], pids.unwrap());
    }

    #[test]
    fn parse_top_response_returns_error_when_titles_is_missing() {
        let response = ContainerTopResponse {
            processes: Some(vec![vec!["123".to_string()]]),
            ..Default::default()
        };

        let pids = parse_top_response::<Deserializer>(response);

        assert_eq!("missing field `Titles`", format!("{}", pids.unwrap_err()));
    }

    #[test]
    fn parse_top_response_returns_error_when_pid_title_is_missing() {
        let response = ContainerTopResponse {
            titles: Some(vec!["Command".to_string()]),
            ..Default::default()
        };

        let pids = parse_top_response::<Deserializer>(response);

        assert_eq!(
            "invalid value: sequence, expected array including the column title 'PID'",
            format!("{}", pids.unwrap_err())
        );
    }

    #[test]
    fn parse_top_response_returns_error_when_processes_is_missing() {
        let response = ContainerTopResponse {
            titles: Some(vec!["PID".to_string()]),
            ..Default::default()
        };

        let pids = parse_top_response::<Deserializer>(response);

        assert_eq!(
            "missing field `Processes`",
            format!("{}", pids.unwrap_err())
        );
    }

    #[test]
    fn parse_top_response_returns_error_when_process_pid_is_missing() {
        let response = ContainerTopResponse {
            titles: Some(vec!["Command".to_string(), "PID".to_string()]),
            processes: Some(vec![vec!["sh".to_string()]]),
        };

        let pids = parse_top_response::<Deserializer>(response);

        assert_eq!(
            "invalid length 1, expected at least 2 columns",
            format!("{}", pids.unwrap_err())
        );
    }

    #[test]
    fn parse_top_response_returns_error_when_process_pid_is_not_i32() {
        let response = ContainerTopResponse {
            titles: Some(vec!["PID".to_string()]),
            processes: Some(vec![vec!["xyz".to_string()]]),
        };

        let pids = parse_top_response::<Deserializer>(response);

        assert_eq!(
            "invalid value: string \"xyz\", expected a process ID number",
            format!("{}", pids.unwrap_err())
        );
    }

    #[test]
    fn unset_privileged_works() {
        let mut create_options = ContainerCreateBody {
            host_config: Some(HostConfig {
                privileged: Some(true),
                ..Default::default()
            }),
            ..Default::default()
        };

        // Doesn't remove privileged
        unset_privileged(true, &mut create_options);
        assert!(
            create_options
                .host_config
                .as_ref()
                .unwrap()
                .privileged
                .unwrap()
        );

        // Removes privileged
        unset_privileged(false, &mut create_options);
        assert!(
            !create_options
                .host_config
                .as_ref()
                .unwrap()
                .privileged
                .unwrap()
        );
        create_options.host_config = Some(HostConfig {
            cap_add: Some(vec!["CAP1".to_owned(), "CAP2".to_owned()]),
            ..Default::default()
        });

        // Doesn't remove caps
        unset_privileged(true, &mut create_options);
        assert_eq!(
            create_options.host_config.as_ref().unwrap().cap_add,
            Some(vec!["CAP1".to_owned(), "CAP2".to_owned()])
        );

        // Removes caps
        unset_privileged(false, &mut create_options);
        assert_eq!(create_options.host_config.as_ref().unwrap().cap_add, None);
    }

    #[test]
    fn drop_unsafe_privileges_works() {
        let mut create_options = ContainerCreateBody {
            host_config: Some(Default::default()),
            ..Default::default()
        };

        // Do nothing if privileged is allowed
        drop_unsafe_privileges(true, &mut create_options);
        assert_eq!(create_options.host_config.as_ref().unwrap().cap_drop, None);

        // Drops privileges by if privileged is false
        drop_unsafe_privileges(false, &mut create_options);
        assert_eq!(
            create_options.host_config.as_ref().unwrap().cap_drop,
            Some(vec!["CHOWN".to_owned(), "SETUID".to_owned()])
        );

        // Doesn't drop caps if specified
        create_options.host_config = Some(HostConfig {
            cap_add: Some(vec!["CAP_CHOWN".to_owned()]),
            ..Default::default()
        });
        drop_unsafe_privileges(false, &mut create_options);
        assert_eq!(
            create_options.host_config.as_ref().unwrap().cap_drop,
            Some(vec!["SETUID".to_owned()])
        );

        // Doesn't drop caps if specified without CAP_
        create_options.host_config = Some(HostConfig {
            cap_add: Some(vec!["CHOWN".to_owned()]),
            ..Default::default()
        });
        drop_unsafe_privileges(false, &mut create_options);
        assert_eq!(
            create_options.host_config.as_ref().unwrap().cap_drop,
            Some(vec!["SETUID".to_owned()])
        );
    }

    #[test]
    fn filter_privileged_properties_does_nothing_when_elevated_permissions_are_allowed() {
        let mut other_properties = BTreeMap::new();
        other_properties.insert("Devices".into(), "/dev/sda".into());
        other_properties.insert("PidMode".into(), "host".into());
        other_properties.insert("NetworkMode".into(), "host".into());
        other_properties.insert("IpcMode".into(), "host".into());
        other_properties.insert("UsernsMode".into(), "host".into());
        other_properties.insert("SecurityOpt".into(), "seccomp=unconfined".into());
        other_properties.insert("CgroupParent".into(), "group".into());

        let mut create_options = ContainerCreateBody {
            host_config: Some(HostConfig {
                binds: Some(vec!["/:/host".to_owned()]),
                mounts: Some(vec![Mount {
                    source: Some("/var/run/docker.sock".to_owned()),
                    target: Some("/var/run/docker.sock".to_owned()),
                    r#type: Some("bind".to_owned()),
                    ..Default::default()
                }]),
                ..Default::default()
            }),
            other_properties: other_properties.clone(),
            ..Default::default()
        };

        filter_privileged_properties(true, &[], &[], "module1", &mut create_options);

        let host_config = create_options.host_config.unwrap();
        assert_eq!(host_config.binds, Some(vec!["/:/host".to_owned()]));
        assert_eq!(host_config.mounts.unwrap().len(), 1);

        assert_eq!(create_options.other_properties, other_properties);
    }

    #[test]
    fn filter_privileged_properties_removes_disallowed_properties() {
        let mut other_properties = BTreeMap::new();
        other_properties.insert("Devices".into(), "/dev/sda".into());
        other_properties.insert("PidMode".into(), "host".into());
        other_properties.insert("NetworkMode".into(), "host".into());
        other_properties.insert("IpcMode".into(), "host".into());
        other_properties.insert("UsernsMode".into(), "host".into());
        other_properties.insert("SecurityOpt".into(), "seccomp=unconfined".into());
        other_properties.insert("CgroupParent".into(), "group".into());
        other_properties.insert("OtherProp".into(), "test".into());

        let mut create_options = ContainerCreateBody {
            host_config: Some(HostConfig {
                binds: Some(vec!["/:/host".to_owned()]),
                mounts: Some(vec![Mount {
                    source: Some("/var/run/docker.sock".to_owned()),
                    target: Some("/var/run/docker.sock".to_owned()),
                    r#type: Some("bind".to_owned()),
                    ..Default::default()
                }]),
                ..Default::default()
            }),
            other_properties,
            ..Default::default()
        };

        filter_privileged_properties(false, &[], &[], "module1", &mut create_options);

        assert_eq!(1, create_options.other_properties.len());
        assert_eq!(
            "test",
            create_options.other_properties.remove("OtherProp").unwrap()
        );
    }

    #[test]
    fn filter_privileged_properties_handles_nested_docker_properties() {
        let disallowed_properties = serde_json::json!({
            "Devices": [{
                "PathOnHost": "/dev/test-device",
                "PathInContainer": "/dev/test-device",
                "CgroupPermissions": "rwm",
            }],
            "PidMode": "host",
            "NetworkMode": "host",
            "IpcMode": "host",
            "SecurityOpt": ["seccomp=unconfined"],
            "UsernsMode": "host",
            "CgroupParent": "/test-group",
        });

        for allow_elevated_docker_permissions in [true, false] {
            let mut host_config = serde_json::json!({
                "Memory": 1_048_576,
                "RestartPolicy": {"Name": "unless-stopped"},
            });
            for (name, value) in disallowed_properties.as_object().unwrap() {
                for name in [
                    name.clone(),
                    name.to_ascii_lowercase(),
                    name.to_ascii_uppercase(),
                ] {
                    host_config
                        .as_object_mut()
                        .unwrap()
                        .insert(name, value.clone());
                }
            }

            let mut create_options: ContainerCreateBody =
                serde_json::from_value(serde_json::json!({
                    "Image": "test-image",
                    "HostConfig": host_config,
                }))
                .unwrap();
            let original = serde_json::to_value(&create_options).unwrap();

            filter_privileged_properties(
                allow_elevated_docker_permissions,
                &[],
                &[],
                "module1",
                &mut create_options,
            );

            let actual = serde_json::to_value(&create_options).unwrap();
            if allow_elevated_docker_permissions {
                assert_eq!(actual, original);
            } else {
                assert_eq!(
                    actual,
                    serde_json::json!({
                        "Image": "test-image",
                        "HostConfig": {
                            "Memory": 1_048_576,
                            "RestartPolicy": {"Name": "unless-stopped"},
                        },
                    }),
                );
            }
        }
    }

    #[test]
    fn filter_privileged_properties_removes_isolation_overrides() {
        let fields = [
            ("DeviceCgroupRules", serde_json::json!(["c 1:3 r"])),
            ("MaskedPaths", serde_json::json!(["/proc/example"])),
            ("ReadonlyPaths", serde_json::json!(["/proc/example"])),
            ("CgroupnsMode", serde_json::json!("host")),
            ("UTSMode", serde_json::json!("host")),
            (
                "DeviceRequests",
                serde_json::json!([{"Driver": "nvidia", "Count": -1, "Capabilities": [["gpu"]]}]),
            ),
            ("GroupAdd", serde_json::json!(["0"])),
            ("Runtime", serde_json::json!("example-runtime")),
            ("Sysctls", serde_json::json!({"net.ipv4.ip_forward": "1"})),
        ];
        // Null keeps Docker's defaults, but an empty list replaces them.
        let cases: [(&str, fn(&serde_json::Value) -> serde_json::Value); 3] = [
            ("null", |_| serde_json::Value::Null),
            ("empty", |_| serde_json::json!([])),
            ("list", serde_json::Value::clone),
        ];
        let workload_socket = "/var/lib/aziot/edged/mnt/module1.sock";
        let ordinary = serde_json::json!({
            "Image": "test-image",
            "Env": ["KEY=value"],
            "ExposedPorts": {"8080/tcp": {}},
            "HostConfig": {
                "Memory": 1_048_576,
                "NanoCpus": 500_000_000,
                "Binds": [format!("{workload_socket}:/var/run/iotedge/workload.sock")],
                "PortBindings": {"8080/tcp": [{"HostPort": "8080"}]},
                "RestartPolicy": {"Name": "unless-stopped"},
            },
            "NetworkingConfig": {"EndpointsConfig": {"azure-iot-edge": {}}},
        });

        for (case, value) in cases {
            let mut overrides = serde_json::Map::new();
            for (name, list) in &fields {
                // Docker's JSON decoder matches names case-insensitively and folds U+017F to 's'.
                for alias in [
                    (*name).to_owned(),
                    name.to_ascii_lowercase(),
                    name.to_ascii_uppercase(),
                    name.replacen('s', "\u{17f}", 1),
                ] {
                    overrides.insert(alias, value(list));
                }
            }

            let mut request = ordinary.clone();
            let request_fields = request.as_object_mut().unwrap();
            request_fields["HostConfig"]
                .as_object_mut()
                .unwrap()
                .extend(overrides.clone());
            request_fields.insert("hostConfig".to_owned(), overrides.clone().into());
            request_fields.extend(overrides);

            for allow_elevated_docker_permissions in [true, false] {
                let mut create_options: ContainerCreateBody =
                    serde_json::from_value(request.clone()).unwrap();

                filter_privileged_properties(
                    allow_elevated_docker_permissions,
                    &[],
                    &[PathBuf::from(workload_socket)],
                    "module1",
                    &mut create_options,
                );

                let body = serde_json::to_string(&create_options).unwrap();
                let actual: serde_json::Value = serde_json::from_str(&body).unwrap();
                let expected = if allow_elevated_docker_permissions {
                    &request
                } else {
                    &ordinary
                };
                assert_eq!(
                    &actual, expected,
                    "case: {case}, allow_elevated_docker_permissions: {allow_elevated_docker_permissions}"
                );
            }
        }
    }

    #[test]
    fn filter_privileged_properties_preserves_none_network_mode() {
        for key in ["NetworkMode", "networkmode", "NETWORKMODE"] {
            let mut create_options: ContainerCreateBody =
                serde_json::from_value(serde_json::json!({"HostConfig": {(key): "none"}})).unwrap();

            filter_privileged_properties(false, &[], &[], "module1", &mut create_options);

            let actual = serde_json::to_value(&create_options).unwrap();
            assert_eq!(actual["HostConfig"][key], "none", "key: {key}");
        }
    }

    #[test]
    fn filter_privileged_properties_uses_normalized_component_prefixes() {
        let mut create_options = ContainerCreateBody {
            host_config: Some(HostConfig {
                binds: Some(vec![
                    "/iotedge/storage:/storage".to_owned(),
                    "/iotedge/storage/module/./data:/data:ro".to_owned(),
                    "/iotedge/storage-other:/collision".to_owned(),
                    "/iotedge/storage/../../etc:/etc".to_owned(),
                    "named-volume:/volume".to_owned(),
                    "/anonymous".to_owned(),
                    ":/malformed".to_owned(),
                ]),
                ..Default::default()
            }),
            ..Default::default()
        };

        filter_privileged_properties(
            false,
            &[PathBuf::from("/iotedge/storage")],
            &[],
            "module1",
            &mut create_options,
        );

        assert_eq!(
            create_options.host_config.unwrap().binds,
            Some(vec![
                "/iotedge/storage:/storage".to_owned(),
                "/iotedge/storage/module/./data:/data:ro".to_owned(),
                "named-volume:/volume".to_owned(),
                "/anonymous".to_owned(),
            ])
        );
    }

    #[test]
    fn filter_privileged_properties_filters_only_structured_bind_mounts() {
        let mut create_options = ContainerCreateBody {
            host_config: Some(HostConfig {
                mounts: Some(vec![
                    Mount {
                        source: Some("/iotedge/storage/edgeHub".to_owned()),
                        target: Some("/storage".to_owned()),
                        r#type: Some("bind".to_owned()),
                        read_only: Some(true),
                        ..Default::default()
                    },
                    Mount {
                        source: Some("/var/run/docker.sock".to_owned()),
                        target: Some("/var/run/docker.sock".to_owned()),
                        r#type: Some("bind".to_owned()),
                        ..Default::default()
                    },
                    Mount {
                        source: Some("named-volume".to_owned()),
                        target: Some("/volume".to_owned()),
                        r#type: Some("volume".to_owned()),
                        ..Default::default()
                    },
                    Mount {
                        source: Some("driver-volume".to_owned()),
                        target: Some("/host".to_owned()),
                        r#type: Some("volume".to_owned()),
                        other_properties: [(
                            "VolumeOptions".to_owned(),
                            serde_json::json!({
                                "DriverConfig": {
                                    "Name": "local",
                                    "Options": {
                                        "type": "none",
                                        "o": "bind",
                                        "device": "/"
                                    }
                                }
                            }),
                        )]
                        .into(),
                        ..Default::default()
                    },
                    Mount {
                        source: None,
                        target: Some("/missing".to_owned()),
                        r#type: Some("bind".to_owned()),
                        ..Default::default()
                    },
                ]),
                ..Default::default()
            }),
            ..Default::default()
        };

        filter_privileged_properties(
            false,
            &[PathBuf::from("/iotedge/storage")],
            &[],
            "edgeHub",
            &mut create_options,
        );

        let mounts = create_options.host_config.unwrap().mounts.unwrap();
        assert_eq!(mounts.len(), 2);
        assert_eq!(
            mounts[0].source.as_deref(),
            Some("/iotedge/storage/edgeHub")
        );
        assert_eq!(mounts[0].read_only, Some(true));
        assert_eq!(mounts[1].r#type.as_deref(), Some("volume"));
    }

    #[test]
    fn filter_privileged_properties_removes_inherited_volumes() {
        let mut create_options = ContainerCreateBody {
            host_config: Some(HostConfig {
                volumes_from: Some(vec!["other-container".to_owned()]),
                ..Default::default()
            }),
            ..Default::default()
        };

        filter_privileged_properties(false, &[], &[], "module1", &mut create_options);

        assert_eq!(create_options.host_config.unwrap().volumes_from, None);
    }

    #[test]
    fn filter_privileged_properties_removes_case_insensitive_field_collisions() {
        let mut create_options = ContainerCreateBody {
            host_config: Some(HostConfig {
                mounts: Some(vec![
                    Mount {
                        source: Some("driver-volume".to_owned()),
                        target: Some("/host".to_owned()),
                        r#type: Some("volume".to_owned()),
                        other_properties: [(
                            "volumeOptions".to_owned(),
                            serde_json::json!({
                                "driverConfig": {
                                    "Name": "local",
                                    "Options": {
                                        "type": "none",
                                        "o": "bind",
                                        "device": "/"
                                    }
                                }
                            }),
                        )]
                        .into(),
                        ..Default::default()
                    },
                    Mount {
                        source: Some("/iotedge/storage".to_owned()),
                        target: Some("/storage".to_owned()),
                        r#type: Some("bind".to_owned()),
                        other_properties: [(
                            "source".to_owned(),
                            serde_json::Value::String("/".to_owned()),
                        )]
                        .into(),
                        ..Default::default()
                    },
                ]),
                other_properties: [
                    ("binds".to_owned(), serde_json::json!(["/:/host"])),
                    ("volumesFrom".to_owned(), serde_json::json!(["other"])),
                    ("privileged".to_owned(), serde_json::Value::Bool(true)),
                    ("capDrop".to_owned(), serde_json::json!([])),
                ]
                .into(),
                ..Default::default()
            }),
            other_properties: [(
                "Ho\u{17f}tConfig".to_owned(),
                serde_json::json!({"Binds": ["/:/host"]}),
            )]
            .into(),
            ..Default::default()
        };

        filter_privileged_properties(
            false,
            &[PathBuf::from("/iotedge/storage")],
            &[],
            "module1",
            &mut create_options,
        );

        assert!(create_options.other_properties.is_empty());
        let host_config = create_options.host_config.unwrap();
        assert!(host_config.other_properties.is_empty());
        assert!(host_config.mounts.unwrap().is_empty());
    }

    #[test]
    fn filter_privileged_properties_preserves_required_runtime_sockets() {
        let mut create_options = ContainerCreateBody {
            host_config: Some(HostConfig {
                binds: Some(vec![
                    "/var/lib/aziot/edged/mnt/edgeAgent.sock:/var/run/iotedge/workload.sock"
                        .to_owned(),
                    "/var/run/iotedge/mgmt.sock:/var/run/iotedge/mgmt.sock".to_owned(),
                ]),
                ..Default::default()
            }),
            ..Default::default()
        };

        filter_privileged_properties(
            false,
            &[],
            &[
                PathBuf::from("/var/lib/aziot/edged/mnt/edgeAgent.sock"),
                PathBuf::from("/var/run/iotedge/mgmt.sock"),
            ],
            "edgeAgent",
            &mut create_options,
        );

        assert_eq!(
            create_options
                .host_config
                .as_ref()
                .unwrap()
                .binds
                .as_ref()
                .unwrap()
                .len(),
            2
        );

        create_options.host_config.as_mut().unwrap().binds = Some(vec![
            "/var/lib/aziot/edged/mnt/module1.sock:/var/run/iotedge/workload.sock".to_owned(),
            "/var/run/iotedge/mgmt.sock:/var/run/iotedge/mgmt.sock".to_owned(),
        ]);
        filter_privileged_properties(
            false,
            &[],
            &[PathBuf::from("/var/lib/aziot/edged/mnt/module1.sock")],
            "module1",
            &mut create_options,
        );

        assert_eq!(
            create_options.host_config.unwrap().binds,
            Some(vec![
                "/var/lib/aziot/edged/mnt/module1.sock:/var/run/iotedge/workload.sock".to_owned()
            ])
        );
    }

    // Compare the total memory returned by the 'total_memory_bytes()' helper method
    // to the value in /proc/meminfo
    #[test]
    #[allow(clippy::zombie_processes)]
    fn test_total_memory_bytes() {
        // Use 'total_memory_bytes()' helper method to get total memory
        let system_resources = System::new_all();
        let total_memory_bytes = total_memory_bytes(&system_resources);

        // Get expected total memory directly from /proc/meminfo
        let cat_proc_meminfo = Command::new("cat")
            .arg("/proc/meminfo")
            .stdout(Stdio::piped())
            .spawn()
            .expect("Failed to execute 'cat /proc/meminfo'");
        let grep_memtotal = Command::new("grep")
            .arg("-i")
            .arg("memtotal")
            .stdin(Stdio::from(cat_proc_meminfo.stdout.unwrap()))
            .stdout(Stdio::piped())
            .spawn()
            .expect("Failed to execute 'grep -i memtotal'");
        let grep_value = Command::new("grep")
            .arg("-o")
            .arg("[0-9]*")
            .stdin(Stdio::from(grep_memtotal.stdout.unwrap()))
            .stdout(Stdio::piped())
            .spawn()
            .expect("Failed to execute 'grep -o [0-9]*'");
        let output = grep_value.wait_with_output().unwrap();
        let expected_total_memory_kilobytes_str = str::from_utf8(&output.stdout).unwrap().trim();
        let expected_total_memory_bytes =
            expected_total_memory_kilobytes_str.parse::<u64>().unwrap() * 1024;

        // Compare
        assert_eq!(total_memory_bytes, expected_total_memory_bytes);
    }

    #[tokio::test]
    async fn create_applies_hardening_to_docker_request() {
        for allow_elevated in [true, false] {
            let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
            let url = Url::parse(&format!("http://{}", listener.local_addr().unwrap())).unwrap();
            let (create_socket_channel, _receiver) = tokio::sync::mpsc::unbounded_channel();
            let runtime = DockerModuleRuntime {
                client: init_client(&url).unwrap(),
                system_resources: Arc::new(Mutex::new(System::new())),
                create_socket_channel,
                allow_elevated_docker_permissions: allow_elevated,
                allowed_bind_sources: vec![],
                workload_socket_dir: PathBuf::from("/run/aziot"),
                management_socket: None,
                agent_name: "edgeAgent".to_owned(),
                additional_info: BTreeMap::new(),
                image_use_data: ImagePruneData::new(
                    Path::new("/nonexistent"),
                    serde_json::from_value(serde_json::json!({})).unwrap(),
                )
                .unwrap(),
            };
            let module = serde_json::from_value(serde_json::json!({
                "name": "module1", "type": "docker", "env": {},
                "config": {"image": "test-image", "createOptions": {"HostConfig": {
                    "Privileged": true, "CapAdd": ["NET_BIND_SERVICE"],
                    "Devices": [{"PathOnHost": "/dev/null", "PathInContainer": "/dev/null"}],
                    "PidMode": "host", "DeviceRequests": [], "Memory": 1_048_576,
                }}},
            }))
            .unwrap();

            let server = async {
                let (mut stream, _) = listener.accept().await.unwrap();
                let mut request = [0; 4096];
                let mut len = 0;
                let body = loop {
                    assert!(len < request.len(), "Docker create request is too large");
                    let n = stream.read(&mut request[len..]).await.unwrap();
                    assert_ne!(n, 0, "Docker request ended before its body was read");
                    len += n;
                    let text = str::from_utf8(&request[..len]).unwrap();
                    if let Some((head, body)) = text.split_once("\r\n\r\n")
                        && let Ok(body) = serde_json::from_str::<serde_json::Value>(body)
                    {
                        assert!(head.starts_with("POST /containers/create"), "{head}");
                        break body;
                    }
                };
                // Stop after the create request; later calls are not under test.
                stream.write_all(b"HTTP/1.1 500 Error\r\ncontent-type: application/json\r\ncontent-length: 15\r\nconnection: close\r\n\r\n{\"message\":\"x\"}").await.unwrap();
                body
            };
            let (result, body) = tokio::time::timeout(Duration::from_secs(10), async {
                tokio::join!(runtime.create(module), server)
            })
            .await
            .expect("timed out waiting for the Docker create request");
            assert!(result.is_err());

            let host = body["HostConfig"].as_object().unwrap();
            assert_eq!(host["Privileged"], allow_elevated, "{body}");
            if allow_elevated {
                assert_eq!(
                    host["CapAdd"],
                    serde_json::json!(["NET_BIND_SERVICE"]),
                    "{body}"
                );
                assert!(!host.contains_key("CapDrop"), "{body}");
            } else {
                assert!(!host.contains_key("CapAdd"), "{body}");
                let dropped = host["CapDrop"].as_array().unwrap();
                for cap in ["CHOWN", "SETUID"] {
                    assert!(dropped.iter().any(|value| value == cap), "{cap}: {body}");
                }
            }
            for field in ["Devices", "PidMode", "DeviceRequests"] {
                assert_eq!(host.contains_key(field), allow_elevated, "{field}: {body}");
            }
            assert_eq!(host["Memory"], 1_048_576);
        }
    }
}
