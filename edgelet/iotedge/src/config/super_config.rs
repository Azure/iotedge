// Copyright (c) Microsoft. All rights reserved.

use std::collections::BTreeMap;

use edgelet_settings::base::image;
use url::Url;

use aziotctl_common::config as common_config;

#[derive(Debug, serde::Deserialize, serde::Serialize)]
pub struct Config {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub trust_bundle_cert: Option<Url>,

    #[serde(skip_serializing_if = "Option::is_none")]
    pub allow_elevated_docker_permissions: Option<bool>,

    #[serde(skip_serializing_if = "Option::is_none")]
    pub allowed_bind_sources: Option<Vec<std::path::PathBuf>>,

    #[serde(skip_serializing_if = "Option::is_none")]
    pub server_cert_allowed_names: Option<BTreeMap<String, Vec<String>>>,

    #[serde(default = "edgelet_settings::base::aziot::AutoReprovisioningMode::default")]
    pub auto_reprovisioning_mode: edgelet_settings::base::aziot::AutoReprovisioningMode,

    /// This property only exists to be able to import IoT Edge 1.1 and earlier's master encryption key
    /// so that Edge modules that used the workload encrypt/decrypt API can continue to decrypt secrets
    /// that they encrypted with 1.1.
    ///
    /// It has to exist here in the super-config because the super-config is the only way
    /// that `iotedge config import` can affect the preloaded keys in the final keyd config
    /// created by `iotedge config apply`, We don't expect users to set this property, or even know about it,
    /// for clean installs; the only thing that sets it is `iotedge config import` and it's not documented
    /// in the super-config template.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub imported_master_encryption_key: Option<std::path::PathBuf>,

    #[serde(skip_serializing_if = "Option::is_none")]
    pub additional_info: Option<Url>,

    #[serde(
        default,
        skip_serializing_if = "edgelet_settings::IotedgeMaxRequests::is_default"
    )]
    pub iotedge_max_requests: edgelet_settings::IotedgeMaxRequests,

    #[serde(flatten)]
    pub aziot: aziotctl_common::config::super_config::Config,

    #[serde(default = "default_agent")]
    pub agent: edgelet_settings::ModuleSpec<edgelet_settings::DockerConfig>,

    #[serde(default)]
    pub connect: edgelet_settings::uri::Connect,
    #[serde(default)]
    pub listen: edgelet_settings::uri::Listen,

    #[serde(default)]
    pub watchdog: edgelet_settings::watchdog::Settings,

    #[serde(skip_serializing_if = "Option::is_none")]
    pub edge_ca: Option<EdgeCa>,

    #[serde(default)]
    pub moby_runtime: MobyRuntime,

    #[serde(default, skip_serializing_if = "image::ImagePruneSettings::is_default")]
    pub image_garbage_collection: image::ImagePruneSettings,
}

pub fn default_agent() -> edgelet_settings::ModuleSpec<edgelet_settings::DockerConfig> {
    edgelet_settings::ModuleSpec::new(
        /* image */ "edgeAgent".to_owned(),
        /* type */ "docker".to_owned(),
        /* config */
        edgelet_settings::DockerConfig::new(
            /* image */ "mcr.microsoft.com/azureiotedge-agent:1.6".to_owned(),
            /* create_options */ Default::default(),
            /* digest */ None,
            /* auth */ None,
            /* allow_elevated_docker_permissions */ true,
        )
        .expect("image is never empty"),
        /* env */ Default::default(),
        /* image pull policy */ Default::default(),
    )
    .expect("name and type are never empty")
}

#[derive(Debug, serde::Deserialize, serde::Serialize)]
#[serde(untagged)]
pub enum EdgeCa {
    Issued {
        #[serde(flatten)]
        cert: Box<common_config::super_config::CertIssuanceOptions>,
    },
    Preloaded {
        cert: Url,
        pk: Url,
    },
    Quickstart {
        auto_generated_edge_ca_expiry_days: u32,

        #[serde(
            default,
            skip_serializing_if = "cert_renewal::AutoRenewConfig::is_default"
        )]
        auto_renew: cert_renewal::AutoRenewConfig,

        #[serde(flatten, skip_serializing_if = "Option::is_none")]
        subject: Option<aziot_certd_config::CertSubject>,
    },
}

#[derive(Debug, serde::Deserialize, serde::Serialize)]
pub struct MobyRuntime {
    pub uri: Url,
    pub network: edgelet_settings::MobyNetwork,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub content_trust: Option<ContentTrust>,
}

impl Default for MobyRuntime {
    fn default() -> Self {
        const DEFAULT_URI: &str = "unix:///var/run/docker.sock";

        MobyRuntime {
            uri: DEFAULT_URI
                .parse()
                .expect("hard-coded url::Url must parse successfully"),
            network: edgelet_settings::MobyNetwork::Name(
                edgelet_settings::DEFAULT_NETWORKID.to_owned(),
            ),
            content_trust: None,
        }
    }
}

#[derive(Debug, serde::Deserialize, serde::Serialize)]
pub struct ContentTrust {
    pub ca_certs: Option<BTreeMap<String, Url>>,
}
