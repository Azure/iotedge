// Copyright (c) Microsoft. All rights reserved.

use edgelet_core::Module;

pub(crate) struct Route<M>
where
    M: edgelet_core::ModuleRuntime + Send + Sync,
{
    runtime: std::sync::Arc<tokio::sync::Mutex<M>>,
    pid: Option<libc::pid_t>,
}

const PATH: &str = "/modules";

#[async_trait::async_trait]
impl<M> http_common::server::Route for Route<M>
where
    M: edgelet_core::ModuleRuntime + Send + Sync,
{
    type ApiVersion = edgelet_http::ApiVersion;
    fn api_version() -> &'static dyn http_common::DynRangeBounds<Self::ApiVersion> {
        &((edgelet_http::ApiVersion::V2018_06_28)..)
    }

    type Service = crate::Service<M>;
    fn from_uri(
        service: &Self::Service,
        path: &str,
        _query: &[(std::borrow::Cow<'_, str>, std::borrow::Cow<'_, str>)],
        extensions: &http::Extensions,
    ) -> Option<Self> {
        // A bug in certain versions of the diagnostics image causes it to make requests to "/modules/"
        // instead of "/modules". To maintain compatibility with these versions of diagnostics, this API
        // will allow both endpoints.
        if path != PATH && path != "/modules/" {
            return None;
        }

        Some(Route {
            runtime: service.runtime.clone(),
            pid: extensions.get::<Option<libc::pid_t>>().copied().flatten(),
        })
    }

    type DeleteBody = serde::de::IgnoredAny;

    async fn get(self) -> http_common::server::RouteResponse {
        let Some(pid) = self.pid.filter(|&pid| pid > 0) else {
            log::info!("Workload module listing requires a Unix peer PID.");
            return Err(edgelet_http::error::FORBIDDEN);
        };

        let runtime = self.runtime.lock().await;
        let modules = runtime.list().await.map_err(|err| {
            log::warn!("Could not resolve workload module for PID {pid}: {err}");
            edgelet_http::error::FORBIDDEN
        })?;

        let mut caller = None;
        for module in &modules {
            let name = module.name();
            match runtime.module_top(name).await {
                Ok(pids) if pids.contains(&pid) => {
                    if caller.replace(name).is_some() {
                        log::warn!("PID {pid} matched more than one workload module.");
                        return Err(edgelet_http::error::FORBIDDEN);
                    }
                }
                Ok(_) => (),
                // Docker cannot report PIDs for a stopped container.
                Err(err) => log::debug!("Could not check workload module {name}: {err}"),
            }
        }

        let Some(caller) = caller else {
            log::info!("PID {pid} did not match a workload module.");
            return Err(edgelet_http::error::FORBIDDEN);
        };

        let details = runtime.get(caller).await.map_err(|err| {
            log::warn!("Could not get details for workload module {caller}: {err}");
            edgelet_http::error::server_error("could not get workload module details")
        })?;
        if details.0.name() != caller {
            log::warn!("Runtime returned details for a different workload module than {caller}.");
            return Err(edgelet_http::error::FORBIDDEN);
        }

        let res = edgelet_http::ListModulesResponse {
            modules: vec![details.into()],
        };
        let res = http_common::server::response::json(hyper::StatusCode::OK, &res);

        Ok(res)
    }

    type PostBody = serde::de::IgnoredAny;

    type PutBody = serde::de::IgnoredAny;
}

#[cfg(test)]
mod tests {
    use edgelet_test_utils::runtime::{Module, Runtime};
    use edgelet_test_utils::{test_route_err, test_route_ok};
    use http_body_util::BodyExt;
    use http_common::server::Route as _;

    const CALLER_PID: libc::pid_t = 1000;

    fn route(
        path: &str,
        pid: Option<libc::pid_t>,
        other_pid: libc::pid_t,
    ) -> super::Route<Runtime> {
        let runtime = Runtime {
            modules: ["runtimeError", "otherModule", "caller"]
                .into_iter()
                .map(|name| Module {
                    name: name.to_string(),
                    ..Module::default()
                })
                .collect(),
            module_auth: [
                ("caller".to_string(), vec![CALLER_PID]),
                ("otherModule".to_string(), vec![other_pid]),
            ]
            .into(),
        };
        let mut extensions = http::Extensions::new();
        extensions.insert(pid);
        super::Route::from_uri(&crate::Service::new(runtime), path, &[], &extensions).unwrap()
    }

    #[test]
    fn parse_uri() {
        // Valid URI
        test_route_ok!(super::PATH);
        test_route_ok!("/modules/");

        // Extra character at beginning of URI
        test_route_err!(&format!("a{}", super::PATH));

        // Extra character at end of URI
        test_route_err!(&format!("{}a", super::PATH));
    }

    #[tokio::test]
    async fn lists_only_the_authenticated_module() {
        for path in [super::PATH, "/modules/"] {
            let response = route(path, Some(CALLER_PID), 1001).get().await.unwrap();
            assert_eq!(http::StatusCode::OK, response.status());

            let body = response.into_body().collect().await.unwrap().to_bytes();
            let list: edgelet_http::ListModulesResponse = serde_json::from_slice(&body).unwrap();
            assert_eq!(1, list.modules.len());
            assert_eq!("caller", list.modules[0].name);
        }
    }

    #[tokio::test]
    async fn rejects_missing_unmatched_or_ambiguous_peer_pid() {
        for path in [super::PATH, "/modules/"] {
            for (pid, other_pid) in [
                (None, 1001),
                (Some(0), 1001),
                (Some(1002), 1001),
                (Some(CALLER_PID), CALLER_PID),
            ] {
                let err = route(path, pid, other_pid).get().await.unwrap_err();
                assert_eq!(http::StatusCode::FORBIDDEN, err.status_code);
            }
        }
    }
}
