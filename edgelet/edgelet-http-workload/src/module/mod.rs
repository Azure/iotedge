// Copyright (c) Microsoft. All rights reserved.

pub(super) mod list;

pub(super) mod cert;
pub(super) mod data;

async fn verify_module_gen_id(
    client: &tokio::sync::Mutex<crate::IdentityClient>,
    module_id: &str,
    gen_id: &str,
) -> Result<(), http_common::server::Error> {
    let identity = client
        .lock()
        .await
        .get_identity(module_id)
        .await
        .map_err(|err| {
            log::warn!("Unable to look up module identity for generation ID validation: {err}");
            edgelet_http::error::FORBIDDEN
        })?;

    let aziot_identity_common::Identity::Aziot(identity) = identity else {
        return Err(edgelet_http::error::FORBIDDEN);
    };

    if identity.module_id.is_some_and(|id| id.0 == module_id)
        && identity.gen_id.is_some_and(|id| id.0 == gen_id)
    {
        Ok(())
    } else {
        Err(edgelet_http::error::FORBIDDEN)
    }
}

#[cfg(test)]
mod tests {
    use super::verify_module_gen_id;

    #[tokio::test]
    async fn verifies_current_generation() {
        let client = tokio::sync::Mutex::new(crate::IdentityClient::default());

        verify_module_gen_id(&client, "testModule", "test-gen-id")
            .await
            .unwrap();
    }

    #[tokio::test]
    async fn rejects_missing_identity() {
        let client = tokio::sync::Mutex::new(crate::IdentityClient::default());

        let error = verify_module_gen_id(&client, "missingModule", "test-gen-id")
            .await
            .unwrap_err();
        assert_eq!(error.status_code, http::StatusCode::FORBIDDEN);
    }

    #[tokio::test]
    async fn rejects_identity_without_generation() {
        let client = crate::IdentityClient::default();
        {
            let identities = client.identities.lock().await;
            identities.replace_with(|identities| {
                let aziot_identity_common::Identity::Aziot(identity) =
                    identities.get_mut("testModule").unwrap()
                else {
                    panic!("expected an Aziot identity");
                };
                identity.gen_id = None;
                identities.clone()
            });
        }
        let client = tokio::sync::Mutex::new(client);

        let error = verify_module_gen_id(&client, "testModule", "test-gen-id")
            .await
            .unwrap_err();
        assert_eq!(error.status_code, http::StatusCode::FORBIDDEN);
    }
}
