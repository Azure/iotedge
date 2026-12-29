// Copyright (c) Microsoft. All rights reserved.

use std::str::FromStr;

pub(crate) struct Route<M>
where
    M: edgelet_core::ModuleRuntime + Send + Sync,
{
    module_id: String,
    gen_id: String,
    pid: libc::pid_t,
    api: super::CertApi,
    runtime: std::sync::Arc<tokio::sync::Mutex<M>>,
    name_policy: NamePolicy,
}

/// Names that a module may request in a server certificate, in addition to its own module ID.
struct NamePolicy {
    hostname: String,
    hub_name: String,
    parent_hostname: Option<String>,

    /// Names allow-listed for the calling module in the aziot-edged config.
    allowed_names: Vec<String>,
}

#[derive(Debug, serde::Deserialize)]
pub(crate) struct ServerCertificateRequest {
    #[serde(rename = "commonName")]
    common_name: String,
}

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
        let uri_regex = regex::Regex::new(
            "^/modules/(?P<moduleId>[^/]+)/genid/(?P<genId>[^/]+)/certificate/server$",
        )
        .expect("hard-coded regex must compile");
        let captures = uri_regex.captures(path)?;

        let module_id = &captures["moduleId"];
        let module_id = percent_encoding::percent_decode_str(module_id)
            .decode_utf8()
            .ok()?;

        let gen_id = &captures["genId"];
        let gen_id = percent_encoding::percent_decode_str(gen_id)
            .decode_utf8()
            .ok()?;

        let pid = extensions.get::<Option<libc::pid_t>>().copied()??;

        let api = super::CertApi::new(
            service.key_client.clone(),
            service.cert_client.clone(),
            &service.config,
        );

        let allowed_names = service
            .config
            .server_cert_allowed_names
            .iter()
            .filter(|(id, _)| id.trim_start_matches('$') == module_id.trim_start_matches('$'))
            .flat_map(|(_, names)| names.iter().cloned())
            .collect();

        let name_policy = NamePolicy {
            hostname: service.config.hostname.clone(),
            hub_name: service.config.hub_name.clone(),
            parent_hostname: service.config.parent_hostname.clone(),
            allowed_names,
        };

        Some(Route {
            module_id: module_id.into_owned(),
            gen_id: gen_id.into_owned(),
            pid,
            api,
            runtime: service.runtime.clone(),
            name_policy,
        })
    }

    type DeleteBody = serde::de::IgnoredAny;

    type PostBody = ServerCertificateRequest;
    async fn post(self, body: Option<Self::PostBody>) -> http_common::server::RouteResponse {
        edgelet_http::auth_caller(&self.module_id, self.pid, &self.runtime).await?;

        let common_name = match body {
            Some(body) => body.common_name,
            None => return Err(edgelet_http::error::bad_request("missing request body")),
        };

        // Remove any leading '$' from modules like '$edgeAgent' and '$edgeHub' for consistency
        // with previous versions.
        let module_id = self.module_id.trim_start_matches('$');

        if !self.is_allowed_name(&common_name, module_id).await? {
            log::warn!(
                "Rejected server certificate request from module {module_id} for name {common_name:?}"
            );

            return Err(http_common::server::Error {
                status_code: hyper::StatusCode::FORBIDDEN,
                message: "requested server certificate name is not allowed for this module".into(),
            });
        }

        let cert_id = format!("aziot-edged/module/{}:{}:server", module_id, self.gen_id);

        // SANs take precedence over CN. The CN must be in the SAN list to be considered.
        let common_name_san = common_name.clone();

        let common_name_san = if std::net::IpAddr::from_str(&common_name_san).is_ok() {
            super::SubjectAltName::Ip(common_name_san)
        } else {
            super::SubjectAltName::Dns(common_name_san)
        };

        // Server certificates have the module ID and certificate CN as the SANs.
        let module_id_san = super::SubjectAltName::Dns(module_id.to_string());

        let subject_alt_names = vec![common_name_san, module_id_san];

        let csr_extensions = server_cert_extensions().map_err(|_| {
            edgelet_http::error::server_error("failed to set server csr extensions")
        })?;

        self.api
            .issue_cert(cert_id, common_name, subject_alt_names, csr_extensions)
            .await
    }

    type PutBody = serde::de::IgnoredAny;
}

impl<M> Route<M>
where
    M: edgelet_core::ModuleRuntime + Send + Sync,
{
    /// Checks whether the calling module may request a server certificate for `name`.
    ///
    /// The certificate's SANs are `name` and the caller's module ID, so both are checked.
    ///
    /// Allowed: the caller's own module ID (leading `$` ignored), the device hostname, and
    /// names allow-listed for the caller. Rejected: wildcards, the IoT Hub and parent
    /// hostnames, any other deployed module's ID (even if it is the hostname or allow-listed),
    /// a caller whose own ID is reserved or matches another deployed module's ID, and
    /// everything else. Fails closed if the deployed modules can't be listed.
    async fn is_allowed_name(
        &self,
        name: &str,
        module_id: &str,
    ) -> Result<bool, http_common::server::Error> {
        let policy = &self.name_policy;
        let module_id = module_id.trim_start_matches('$');

        if policy.is_reserved(name) || policy.is_reserved(module_id) {
            return Ok(false);
        }

        if !names_match(name.trim_start_matches('$'), module_id)
            && !names_match(name, &policy.hostname)
            && !policy
                .allowed_names
                .iter()
                .any(|allowed| names_match(name, allowed))
        {
            return Ok(false);
        }

        // Neither SAN may impersonate another module. This includes module IDs that differ
        // only in case, which are distinct in IoT Hub but equal as DNS names.
        let modules = {
            let runtime = self.runtime.lock().await;

            runtime
                .list()
                .await
                .map_err(|_| edgelet_http::error::server_error("failed to list modules"))?
        };

        let name = name.trim_start_matches('$');
        let is_other_module = modules.iter().any(|module| {
            let other_id = edgelet_core::Module::name(module).trim_start_matches('$');

            other_id != module_id
                && (names_match(name, other_id) || names_match(module_id, other_id))
        });

        Ok(!is_other_module)
    }
}

impl NamePolicy {
    /// Names that no module may have in a server certificate: empty names, wildcards, and the
    /// IoT Hub and parent hostnames.
    fn is_reserved(&self, name: &str) -> bool {
        name.is_empty()
            || name.contains('*')
            || names_match(name, &self.hub_name)
            || self
                .parent_hostname
                .as_deref()
                .is_some_and(|parent| names_match(name, parent))
    }
}

/// Compares names as IP addresses if both are IP literals, otherwise as DNS names
/// (case-insensitive, ignoring a trailing dot).
fn names_match(a: &str, b: &str) -> bool {
    match (std::net::IpAddr::from_str(a), std::net::IpAddr::from_str(b)) {
        (Ok(a), Ok(b)) => a.to_canonical() == b.to_canonical(),
        (Ok(_), Err(_)) | (Err(_), Ok(_)) => false,
        (Err(_), Err(_)) => {
            let a = a.strip_suffix('.').unwrap_or(a);
            let b = b.strip_suffix('.').unwrap_or(b);

            !a.is_empty() && a.eq_ignore_ascii_case(b)
        }
    }
}

fn server_cert_extensions()
-> Result<openssl::stack::Stack<openssl::x509::X509Extension>, openssl::error::ErrorStack> {
    let mut csr_extensions = openssl::stack::Stack::new()?;

    let mut ext_key_usage = openssl::x509::extension::ExtendedKeyUsage::new();
    ext_key_usage.server_auth();

    let ext_key_usage = ext_key_usage.build()?;
    csr_extensions.push(ext_key_usage)?;

    Ok(csr_extensions)
}

#[cfg(test)]
mod tests {
    use http_body_util::BodyExt as _;

    use http_common::server::Route;

    use edgelet_test_utils::{test_route_err, test_route_ok};

    use crate::module::cert::CertificateResponse;

    const TEST_PATH: &str = "/modules/testModule/genid/1/certificate/server";

    const MODULE_NAME: &str = "testModule";

    async fn post(
        route: super::Route<edgelet_test_utils::runtime::Runtime>,
    ) -> http_common::server::RouteResponse {
        let body = super::ServerCertificateRequest {
            common_name: MODULE_NAME.to_string(),
        };

        route.post(Some(body)).await
    }

    #[test]
    fn parse_uri() {
        // Valid URI
        let route = test_route_ok!(TEST_PATH);
        assert_eq!(MODULE_NAME, &route.module_id);
        assert_eq!("1", &route.gen_id);
        assert_eq!(nix::unistd::getpid().as_raw(), route.pid);

        // Missing module ID
        test_route_err!("/modules//genid/1/certificate/server");

        // Missing generation ID
        test_route_err!("/modules/testModule/genid//certificate/server");

        // Extra character at beginning of URI
        test_route_err!(&format!("a{TEST_PATH}"));

        // Extra character at end of URI
        test_route_err!(&format!("{TEST_PATH}a"));
    }

    #[tokio::test]
    async fn auth() {
        edgelet_test_utils::test_auth_caller!(TEST_PATH, MODULE_NAME, post);
    }

    #[tokio::test]
    async fn verifysans() {
        let route = edgelet_test_utils::test_route_ok!(TEST_PATH);
        {
            let pid = nix::unistd::getpid().as_raw();
            let mut runtime = route.runtime.lock().await;
            runtime.module_auth = std::collections::BTreeMap::new();
            runtime
                .module_auth
                .insert(MODULE_NAME.to_string(), vec![pid]);
        }

        let response = post(route).await.unwrap();
        let body = response.into_body().collect().await.unwrap().to_bytes();
        let cert_response =
            serde_json::from_str::<CertificateResponse>(str::from_utf8(&body).unwrap())
                .unwrap()
                .certificate;

        let cert = openssl::x509::X509::from_pem(cert_response.as_bytes())
            .map_err(|_| edgelet_http::error::server_error("failed to parse cert"));
        let sans = cert.unwrap().subject_alt_names();
        for san in &sans.unwrap() {
            let name = san.dnsname().unwrap();
            assert_eq!(MODULE_NAME.to_lowercase(), name.to_lowercase());
        }
    }

    // Values from the test WorkloadConfig in crate::Service::new.
    const HOSTNAME: &str = "test-device.test.net";
    const HUB_NAME: &str = "test-hub.test.net";
    const PARENT_HOSTNAME: &str = "parent-device.test.net";

    async fn post_name(
        route: super::Route<edgelet_test_utils::runtime::Runtime>,
        name: &str,
    ) -> http_common::server::RouteResponse {
        let body = super::ServerCertificateRequest {
            common_name: name.to_string(),
        };

        route.post(Some(body)).await
    }

    /// Requests a certificate for `name` and returns its SANs. Panics if the request fails.
    async fn assert_issued(
        route: super::Route<edgelet_test_utils::runtime::Runtime>,
        name: &str,
    ) -> Vec<String> {
        let response = post_name(route, name)
            .await
            .unwrap_or_else(|err| panic!("{name:?} was rejected: {}", err.message));
        assert_eq!(hyper::StatusCode::CREATED, response.status());

        let body = response.into_body().collect().await.unwrap().to_bytes();
        let response: CertificateResponse = serde_json::from_slice(&body).unwrap();

        let cert = openssl::x509::X509::from_pem(response.certificate.as_bytes()).unwrap();
        cert.subject_alt_names()
            .unwrap()
            .iter()
            .map(|san| {
                if let Some(dns) = san.dnsname() {
                    dns.to_string()
                } else {
                    let ip = san.ipaddress().unwrap();
                    let ip = match ip.len() {
                        4 => std::net::IpAddr::from(<[u8; 4]>::try_from(ip).unwrap()),
                        _ => std::net::IpAddr::from(<[u8; 16]>::try_from(ip).unwrap()),
                    };
                    ip.to_string()
                }
            })
            .collect()
    }

    /// Requests a certificate for `name` and checks that it is rejected. A rejected
    /// request returns an error, so no certificate or private key is returned.
    async fn assert_rejected(
        route: super::Route<edgelet_test_utils::runtime::Runtime>,
        name: &str,
    ) {
        match post_name(route, name).await {
            Ok(_) => panic!("{name:?} was issued"),
            Err(err) => assert_eq!(
                hyper::StatusCode::FORBIDDEN,
                err.status_code,
                "unexpected status for {name:?}"
            ),
        }
    }

    #[tokio::test]
    async fn own_module_id_and_hostname_issued() {
        for name in [
            MODULE_NAME,
            "TESTMODULE",
            HOSTNAME,
            "Test-Device.TEST.net",
            "test-device.test.net.",
        ] {
            let sans = assert_issued(test_route_ok!(TEST_PATH), name).await;
            assert!(sans.contains(&name.to_string()));
            assert!(sans.contains(&MODULE_NAME.to_string()));
        }
    }

    #[tokio::test]
    async fn disallowed_names_rejected() {
        for name in [
            "",
            "*",
            "*.test.net",
            "*.test-device.test.net",
            HUB_NAME,
            "TEST-HUB.test.net.",
            PARENT_HOSTNAME,
            "Parent-Device.test.net",
            "edgeHub",
            "$edgeHub",
            "IoTEdgeAPIProxy",
            "other.test.net",
            "test-device.test.net.evil.net",
            "10.0.0.5",
            "::1",
        ] {
            assert_rejected(test_route_ok!(TEST_PATH), name).await;
        }
    }

    #[tokio::test]
    async fn allow_listed_names_issued() {
        let allowed_names = vec!["alias.test.net".to_string(), "10.0.0.5".to_string()];

        for name in ["alias.test.net", "ALIAS.test.net", "10.0.0.5"] {
            let mut route = test_route_ok!(TEST_PATH);
            route.name_policy.allowed_names.clone_from(&allowed_names);

            let sans = assert_issued(route, name).await;
            assert!(sans.contains(&name.to_string()));
        }

        for name in [
            "other.test.net",
            "10.0.0.6",
            "*.test.net",
            "alias.test.net.evil.net",
        ] {
            let mut route = test_route_ok!(TEST_PATH);
            route.name_policy.allowed_names.clone_from(&allowed_names);

            assert_rejected(route, name).await;
        }
    }

    #[tokio::test]
    async fn allow_list_does_not_permit_reserved_names() {
        let allowed_names = vec![
            "*.test.net".to_string(),
            HUB_NAME.to_string(),
            PARENT_HOSTNAME.to_string(),
            "edgeHub".to_string(),
            "IoTEdgeAPIProxy".to_string(),
        ];

        for name in [
            "*.test.net",
            HUB_NAME,
            PARENT_HOSTNAME,
            "edgeHub",
            "EDGEHUB",
            "IoTEdgeAPIProxy",
        ] {
            let mut route = test_route_ok!(TEST_PATH);
            route.name_policy.allowed_names.clone_from(&allowed_names);
            {
                let mut runtime = route.runtime.lock().await;
                runtime.modules = vec![
                    "edgeAgent".to_string(),
                    "edgeHub".to_string(),
                    "IoTEdgeAPIProxy".to_string(),
                    MODULE_NAME.to_string(),
                ];
            }

            assert_rejected(route, name).await;
        }
    }

    #[tokio::test]
    async fn hostname_does_not_permit_other_module_id() {
        let modules = vec!["edgeAgent".to_string(), "edgeHub".to_string()];

        for name in ["edgeHub", "EDGEHUB", "edgeHub."] {
            let mut route = test_route_ok!(TEST_PATH);
            route.name_policy.hostname = "edgeHub".to_string();
            route.runtime.lock().await.modules.clone_from(&modules);

            assert_rejected(route, name).await;
        }

        // The module that owns the ID may still request it.
        let mut route = test_route_ok!("/modules/$edgeHub/genid/1/certificate/server");
        route.name_policy.hostname = "edgeHub".to_string();
        route.runtime.lock().await.modules.clone_from(&modules);

        assert_issued(route, "edgeHub").await;
    }

    #[tokio::test]
    async fn own_module_id_with_leading_dollar_issued() {
        for name in ["$edgeHub", "edgeHub", "EDGEHUB"] {
            let route = test_route_ok!("/modules/$edgeHub/genid/1/certificate/server");
            route.runtime.lock().await.modules =
                vec!["edgeAgent".to_string(), "edgeHub".to_string()];

            assert_issued(route, name).await;
        }
    }

    #[tokio::test]
    async fn reserved_module_id_rejected() {
        // The caller's module ID is always a SAN, so a reserved ID is rejected whatever name
        // is requested.
        for module_id in [HUB_NAME, "TEST-HUB.test.net.", PARENT_HOSTNAME, "*.test.net"] {
            for name in [module_id, HOSTNAME] {
                let path = format!("/modules/{module_id}/genid/1/certificate/server");
                assert_rejected(test_route_ok!(&path), name).await;
            }
        }
    }

    #[tokio::test]
    async fn module_ids_differing_only_in_case_rejected() {
        for module_id in ["sensor", "SENSOR"] {
            for name in [module_id, HOSTNAME] {
                let path = format!("/modules/{module_id}/genid/1/certificate/server");
                let route = test_route_ok!(&path);
                route.runtime.lock().await.modules =
                    vec!["sensor".to_string(), "SENSOR".to_string()];

                assert_rejected(route, name).await;
            }
        }
    }

    #[tokio::test]
    async fn fails_closed_when_modules_cannot_be_listed() {
        for name in ["alias.test.net", HOSTNAME, MODULE_NAME] {
            let mut route = test_route_ok!(TEST_PATH);
            route.name_policy.allowed_names = vec!["alias.test.net".to_string()];
            {
                let mut runtime = route.runtime.lock().await;
                runtime.modules = vec!["runtimeError".to_string()];
            }

            let err = post_name(route, name).await.unwrap_err();
            assert_eq!(hyper::StatusCode::INTERNAL_SERVER_ERROR, err.status_code);
        }
    }

    #[tokio::test]
    async fn system_and_proxy_module_requests_issued() {
        // edgeHub requests its server certificate for the device hostname (EdgeDeviceHostName).
        // api-proxy and the edgehub-proxy sample request IOTEDGE_GATEWAYHOSTNAME, which is
        // also the device hostname.
        for (module_id, san_module_id) in [
            ("$edgeHub", "edgeHub"),
            ("IoTEdgeAPIProxy", "IoTEdgeAPIProxy"),
            ("edgehub-proxy", "edgehub-proxy"),
        ] {
            let path = format!("/modules/{module_id}/genid/1/certificate/server");
            let route = test_route_ok!(&path);
            {
                let mut runtime = route.runtime.lock().await;
                runtime.modules = vec![
                    "edgeAgent".to_string(),
                    "edgeHub".to_string(),
                    "IoTEdgeAPIProxy".to_string(),
                    "edgehub-proxy".to_string(),
                ];
            }

            let sans = assert_issued(route, HOSTNAME).await;
            assert!(sans.contains(&HOSTNAME.to_string()));
            assert!(sans.contains(&san_module_id.to_string()));
        }
    }
}
