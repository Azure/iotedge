# ADR: Restrict which certificates edgeHub accepts from downstream devices

## Status

Proposed

- Owner and decider: @yophilav for the change; acceptance and repository-maintainer approval pending.
- Proposed: 2026-12-22.
- Target release: IoT Edge 1.7 only. No backport to 1.6 or 1.5.
- Review: in the pull request that adds this ADR. Not merged.
- Implementation anchor: the commit "Tighten downstream device certificate validation" in the
  same pull request.
- Validation: on a devbox with the .NET 10 SDK, the Edge.Util unit tests passed and its Release
  build succeeded on an earlier branch with identical Edge.Util changes. The edgeHub test
  suites have not been run. See [Validation status](#validation-status).

## Context

edgeHub authenticates downstream devices that use X.509 CA authentication by building the
device certificate's chain and accepting it if the chain reaches a certificate in edgeHub's
trust bundle. The trust bundle is the same one that `aziot-edged` gives to every module. It
normally contains the root that issued this device's Edge CA.

The workload API signs module certificates with the Edge CA:

- Server certificates carry only the serverAuth extended key usage (EKU).
- Identity certificates carry the clientAuth EKU and a URI subject alternative name of the
  form `azureiot://<hub>/devices/<device>/modules/<module>`.

Before 1.7, edgeHub did not look at the EKU, the URI, or which CA issued the device
certificate. A module on this edge device could therefore get a certificate with a downstream
device's name and have edgeHub accept it as that device's credential. The same holds for a
module on another edge device whose Edge CA chains to the same root.

## Background and Motivation

Operators and device owners need:

- A certificate issued by the IoT Edge workload API, on this device or a peer, never to
  authenticate as a downstream device.
- Genuine downstream devices to keep working without configuration changes, including
  devices whose certificates come from the same customer root or intermediate as the
  Edge CA.
- X.509 thumbprint and SAS authentication to stay unchanged.
- A clear signal and recovery path when a device is rejected after the upgrade.

## Goals & Non-Goals

### Goals

- DO: Reject downstream-device certificates that chain through this edge device's Edge CA key.
- DO: Reject device certificates that carry an EKU extension without clientAuth or
  anyExtendedKeyUsage.
- DO: Reject device certificates that carry the workload identity URI.
- DO: Keep certificates with no EKU extension working, as RFC 5280 allows.
- DONE WHEN: Every downstream X.509 CA authentication applies the policy below, the
  thumbprint and SAS paths are unchanged, and operators have a migration path.

### Non-Goals

- DON'T: Change which names the workload API will issue. That is a separate 1.7 change
  (see the companion ADR in [Links](#appendix-d-links)).
- DON'T: Change X.509 thumbprint authentication, SAS authentication, or module
  authentication. Modules can't use X.509 with edgeHub today.
- DON'T: Check edgeHub's or edgeAgent's upstream TLS connections. That is deferred.
- DON'T: Provide a setting that turns any part of the policy off.

## Terminology

| Term | Definition |
| ---- | ---------- |
| Downstream device | A device that connects to IoT Hub through this edgeHub. |
| X.509 CA authentication | IoT Hub authentication type `CertificateAuthority`: the device certificate's common name equals the device ID, and its chain reaches a trusted CA. |
| Thumbprint authentication | IoT Hub authentication type `CertificateThumbprint`: the certificate's thumbprint matches the one registered for the device. |
| Edge CA | The CA that signs module certificates on this edge device. Its key is held by the IoT Edge key service. |
| Local Edge CA | The certificate that issued edgeHub's own server certificate, taken from the chain the workload API returns with it. |
| Built chain | The chain .NET builds from the device certificate and the certificates the device presents. Element 0 is the device certificate. |
| Workload identity URI | A URI subject alternative name that starts with `azureiot://`, which the workload API puts in module identity certificates. |
| EKU | The extended key usage extension. clientAuth is `1.3.6.1.5.5.7.3.2`; anyExtendedKeyUsage is `2.5.29.37.0`. |

## High-Level Architecture

At startup, edgeHub gets its server certificate and chain from the workload API, and picks
out the local Edge CA. When a downstream device connects with X.509 CA authentication, the
certificate authenticator checks the common name and then runs the device certificate
policy. The policy rejects the certificate before IoT Hub or the device's identity is used.

```mermaid
flowchart TB
    wl["Workload API"] -->|"server cert and chain"| certs["EdgeHubCertificates"]
    certs -->|"issuer of server cert"| edgeca["Local Edge CA"]
    dev["Downstream device"] -->|"TLS client cert"| auth["Certificate authenticator"]
    proxy["API proxy module"] -->|"forwarded client cert"| auth
    auth -->|"thumbprint identity"| thumb["Thumbprint check, unchanged"]
    auth -->|"CA identity, CN matches"| policy["Device certificate policy"]
    edgeca --> policy
    policy -->|"accepted"| ok["Device authenticated"]
    policy -->|"rejected"| deny["Authentication fails, warning logged"]
```

## Detailed design

### Device certificate policy

`CertificateHelper.ValidateClientCert` runs these checks in order. The first failure decides.
The only production caller is the X.509 CA branch of `DeviceScopeCertificateAuthenticator`,
after the common name has matched the device ID.

| # | Check | Result if it fails |
| ---- | ---- | ---- |
| 1 | The certificate has not expired and is not yet invalid | Rejected (unchanged) |
| 2 | The certificate is not a CA certificate | Rejected (unchanged) |
| 3 | If the certificate has an EKU extension, every EKU extension contains clientAuth or anyExtendedKeyUsage | Rejected (new) |
| 4 | No URI subject alternative name starts with `azureiot://` (case-insensitive). An unreadable subject alternative name counts as a match. | Rejected (new) |
| 5 | The chain builds, and an element of it is both presented by the device and in the trust bundle | Rejected (unchanged) |
| 6 | No element of the built chain after the device certificate has the same public key as the local Edge CA | Rejected (new) |

Check 6 compares the whole SubjectPublicKeyInfo, not the thumbprint. An Edge CA certificate
that is renewed with the same key is still matched.

Check 6 excludes only the local Edge CA, not every certificate the workload API returns. That
chain can include a customer root or intermediate that also issues genuine device
certificates. Excluding it would reject those devices.

### Local Edge CA discovery

`EdgeHubCertificates` sets the local Edge CA to the first certificate in edgeHub's server
certificate chain whose subject equals the server certificate's issuer. It prefers the first
element of the chain.

| Certificate source | Local Edge CA |
| ---- | ---- |
| Workload API (production) | The issuer of edgeHub's server certificate, from the returned chain |
| Development certificate files, or the Docker PFX path | Found only if the configured chain file contains the issuer |

If no issuer is found, edgeHub logs this warning at startup and skips check 6:

```
Could not determine the CA that issued the Edge Hub server certificate; downstream device certificates will not be checked against it.
```

Checks 3 and 4 still apply, so workload server certificates (serverAuth only) and workload
identity certificates (URI marker) are still rejected.

### Rejection behavior

A rejected certificate fails authentication like any other invalid device certificate. edgeHub
logs one of these warnings, followed by the existing invalid-certificate event for the device:

| Check | Warning |
| ---- | ---- |
| 3 | `Certificate with subject: <subject> has an extended key usage that does not permit client authentication` |
| 4 | `Certificate with subject: <subject> is a module identity certificate and cannot authenticate a device` |
| 6 | `Certificate with subject: <subject> was issued by this edge device's CA, which is not permitted for device authentication` |

### Code changes

- `CertificateHelper`: adds the checks above, a `ValidateClientCert` overload that takes the
  local Edge CA, and `GetIssuingCaCertificate`. The existing four-argument overload keeps
  working and skips check 6.
- `EdgeHubCertificates`, `Program`, `DependencyManager`, and `CommonModule`: pass the local
  Edge CA to `DeviceScopeCertificateAuthenticator`.
- The test helper that builds "client" certificates emitted the timestamping EKU
  (`1.3.6.1.5.5.7.3.8`) instead of clientAuth, and added separate EKU extensions for client
  and server. It now emits clientAuth and puts all usages in one extension.

## Compatibility

### What keeps working

- Device certificates from the repository's certificate scripts. Their profile has
  `clientAuth, emailProtection`.
- Device certificates with no EKU, with clientAuth, with serverAuth and clientAuth, or with
  anyExtendedKeyUsage.
- Device certificates issued by a customer root or intermediate that also issued the Edge CA.
- X.509 thumbprint devices and SAS devices. Those paths don't call the policy.
- Device certificates forwarded by the API proxy module. They go through the same policy.
- Child edge devices. Their edgeHub and edgeAgent connect to the parent with SAS, not X.509.

### What breaks

These devices fail to authenticate after edgeHub is upgraded:

- Device certificates whose EKU doesn't include clientAuth or anyExtendedKeyUsage, for
  example serverAuth only.
- Device certificates issued with this edge device's Edge CA key, directly or through an
  intermediate signed with that key.
- Device certificates with a URI subject alternative name that starts with `azureiot://`.

How many deployed devices fall into these cases is unknown. The migration path is in
[Appendix A](#appendix-a-customer-migration).

### Why this balance

- Requiring clientAuth only when an EKU is present keeps no-EKU certificates working, which
  RFC 5280 permits and existing tests use.
- Allowing anyExtendedKeyUsage keeps certificates working that were issued to allow any
  usage. The workload API never issues it: server certificates carry serverAuth and identity
  certificates carry clientAuth.
- There is no opt-out. A setting that relaxed the EKU check would accept workload server
  certificates from peer edge devices that share a root, which check 6 can't catch.

## Security & authentication

The policy closes three paths:

| # | Certificate | Closed by |
| ---- | ---- | ---- |
| 1 | Workload server certificate from this edge device | Checks 3 and 6 |
| 2 | Workload server certificate from a peer edge device under a shared root | Check 3 |
| 3 | Workload identity certificate from this or a peer edge device | Check 4, and check 6 for this device |

The policy is applied on every authentication, so it also covers workload certificates issued
before the upgrade and certificates issued by peer edge devices that run older versions.

### Residual risk

- If the local Edge CA can't be found, check 6 is skipped. A certificate signed with the Edge
  CA key that has a clientAuth EKU (or none) and no workload URI would then pass. Getting such
  a certificate needs the Edge CA key, which only the key service holds; the workload API
  doesn't issue one.
- Check 6 sees only the built chain. If a device leaves its issuer out of the chain it
  presents, the chain is built from what it presents plus the platform certificate stores. On
  Linux, edgeHub installs its own chain and trust bundle into the current user's Root store,
  so chain building probably still finds the Edge CA. This is Likely, not tested. Workload
  certificates are rejected by checks 3 and 4 regardless of the chain.
- A device refused by edgeHub may still be able to connect directly to IoT Hub, depending on
  what IoT Hub requires of the EKU. Not established.

## Validation status

The repository targets `net10.0` (`netcoreappVersion.props`). Two environments were used:

- A Windows authoring machine with .NET runtimes but no .NET SDK. It cannot build the
  repository's projects, so it ran only a helper harness.
- A devbox with .NET SDK 10.0.405, which built and tested the repository at commit
  `7502714647d46837d58d6b1f322aa87469994943`. That commit is on an earlier combined branch.
  It contains this change on an older `main`, together with the related edgeHub changes linked
  from this pull request. Its Edge.Util source and tests are identical to this branch's. This
  branch itself has not been built.

| # | Item | Environment | Result |
| ---- | ---- | ---- | ---- |
| 1 | Helper harness: the real `CertificateHelper.cs`, `Option.cs`, `CollectionEx.cs`, and `Preconditions.cs`, compiled with stubs for the workload client and logger, through PowerShell on the .NET 11 runtime | Windows authoring machine | 22 of 22 cases passed: the EKU, URI, local Edge CA, renewed-key, and shared-intermediate cases from the new unit tests, peer-edge server and identity certificates, `GetIssuingCaCertificate`, and the four-argument overload. This is not a build of the repository: it does not use the `net10.0` target, the project files, or the analyzers, and the harness is not part of the change. |
| 2 | Edge.Util unit test project, including the new `CertificateHelperTest` cases, Debug | Devbox, SDK 10.0.405 | 353 of 353 passed |
| 3 | Edge.Util Release build, which enables StyleCop with warnings as errors | Devbox, SDK 10.0.405 | Succeeded |
| 4 | The five edgeHub test suites, including the new `DeviceScopeCertificateAuthenticatorTest` cases | — | Not run |
| 5 | Linux, Docker, and end-to-end tests | — | Not run |

## Open questions

- Do the edgeHub projects build in Release and pass their unit tests? Edge.Util already has.
  To close this, run on a devbox with the .NET 10 SDK:

  ```bash
  dotnet test edge-hub/core/test/Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Test --filter "FullyQualifiedName~DeviceScopeCertificateAuthenticatorTest"
  dotnet test --configuration Release --filter "Category=Unit"
  ```

- Does the workload API return the Edge CA as the issuer in edgeHub's server chain when the
  Edge CA is preloaded with intermediates? To close this, inspect the chain on a host with that
  configuration and check for the startup warning.
- Do real deployments behave as described? To close this, run on 1.7 test devices with: the
  quickstart Edge CA; a customer root issuing both the Edge CA and devices through one
  intermediate; two edge devices sharing a root; and the API proxy forwarding client
  certificates. Genuine devices should connect, and workload certificates from this or the
  peer device should be refused.
- How many deployed device certificates have an EKU without clientAuth? This decides how much
  customer communication the change needs. Needs support data.
- Does IoT Hub require clientAuth for direct X.509 CA authentication? This decides whether
  customer guidance can say that the same certificate works both directly and through edgeHub.

## Appendix A: Customer migration

This appendix is self-contained.

### A.1 Find affected devices

Only downstream devices registered in IoT Hub with X.509 CA authentication are affected.
Thumbprint and SAS devices need no change.

1. Check each device certificate's EKU and subject alternative names (OpenSSL 1.1.1 or later):

   ```bash
   openssl x509 -in device.cert.pem -noout -ext extendedKeyUsage,subjectAltName
   ```

   The certificate is affected if it has an `X509v3 Extended Key Usage` line without
   `TLS Web Client Authentication` or `Any Extended Key Usage`, or a `URI:azureiot://` entry.
   If there's no `X509v3 Extended Key Usage` line, the EKU check doesn't apply.

2. Check that no certificate in the device's chain uses the Edge CA key. Compare the public
   key of the Edge CA certificate (the `[edge_ca]` `cert` in `/etc/aziot/config.toml`) with each
   CA certificate in the device's chain:

   ```bash
   openssl x509 -in edge-ca.cert.pem -noout -pubkey | openssl sha256
   openssl x509 -in device-issuer.cert.pem -noout -pubkey | openssl sha256
   ```

   Matching hashes mean the device is rejected.

3. Upgrade one test gateway, connect its devices, and watch edgeHub for rejections:

   ```bash
   sudo iotedge logs edgeHub -f | grep -E "does not permit client authentication|module identity certificate|issued by this edge device's CA"
   ```

### A.2 Choose a mitigation

| # | Device certificate | Mitigation |
| ---- | ---- | ---- |
| 1 | EKU without clientAuth | Reissue the certificate with clientAuth (A.3), or remove the EKU extension. |
| 2 | Issued with the Edge CA key | Issue device certificates from a separate device CA under your root, register that CA in IoT Hub if needed, and reissue the device certificates. |
| 3 | Has an `azureiot://` URI | Reissue the certificate without that URI. |
| 4 | Can't be reissued soon | Register the device with thumbprint or SAS authentication instead (A.4). |

### A.3 Reissue with clientAuth

Add clientAuth to the EKU in the profile used for device certificates. For OpenSSL:

```ini
[ device_cert ]
basicConstraints = CA:FALSE
keyUsage = critical, digitalSignature, keyEncipherment
extendedKeyUsage = clientAuth
```

The common name must still equal the device ID. Deploy the new certificate and key to the
device, then reconnect it.

### A.4 Switch to thumbprint or SAS

Change the device's authentication type in IoT Hub to X.509 self-signed (thumbprint) or
symmetric key, and update the device's connection configuration to match. A downstream device
still needs its parent set to the edge device after the change. Thumbprint authentication
doesn't check the EKU, the issuer, or the URI. It accepts only the registered certificate.

### A.5 Verify and roll out

1. After the change, reconnect the device and confirm there are no rejection warnings:

   ```bash
   sudo iotedge logs edgeHub --since 10m | grep -E "does not permit client authentication|module identity certificate|issued by this edge device's CA"
   ```

2. Confirm that edgeHub found the Edge CA. This warning should not appear on a device that gets
   its certificates from the workload API:

   ```bash
   sudo iotedge logs edgeHub | grep "Could not determine the CA that issued the Edge Hub server certificate"
   ```

3. Upgrade one gateway first, clear its rejections, then upgrade the rest in stages.

## Appendix B: Decision history

### How should edgeHub recognize the local Edge CA?

- **Tried:** Compared matching every certificate the workload API returns, matching the issuer
  by thumbprint, and matching the issuer by public key. Modeled with synthetic certificates.
- **Options:**
  - Every returned certificate: simple, but rejects every genuine device when a customer
    intermediate issues both the Edge CA and devices.
  - Issuer by thumbprint: misses an Edge CA certificate renewed with the same key.
  - Issuer by public key: matches renewals and leaves shared intermediates alone.
- **Decision:** The issuer of edgeHub's server certificate, matched by public key.
- **Revisit if:** The workload API's chain doesn't reliably start with the Edge CA.

### What EKU rule should apply? (option A)

- **Tried:** Modeled each EKU shape against the workload certificates and common device
  profiles.
- **Options:**
  - Require clientAuth only: rejects certificates issued with anyExtendedKeyUsage, which the
    workload API never issues.
  - Require clientAuth or anyExtendedKeyUsage when an EKU is present, and accept no EKU:
    rejects workload server certificates and keeps the common device profiles.
  - Require an EKU with clientAuth: rejects no-EKU certificates, which RFC 5280 allows.
- **Decision:** The owner chose option A: require clientAuth or anyExtendedKeyUsage when an EKU
  is present, allow no EKU, reject the workload identity URI and local Edge CA chains, and
  offer no opt-out. How many devices this breaks is unknown.
- **Revisit if:** Support data shows many devices with an EKU that lacks clientAuth.

### Should there be an opt-out?

- **Tried:** Considered a setting to turn off the EKU check for devices that can't be reissued.
- **Options:**
  - Opt-out setting: unblocks those devices without reissuing, but anyone who sets it accepts
    workload server certificates from peer edge devices under a shared root. Check 6 can't
    catch those, because they don't chain through this device's Edge CA.
  - No opt-out: affected devices must be reissued or moved to thumbprint or SAS authentication.
- **Decision:** No opt-out. Thumbprint and SAS are the escape hatches.
- **Revisit if:** A device population can neither be reissued nor moved to thumbprint or SAS.

### Should workload certificates carry a marker instead?

- **Tried:** Considered having `aziot-edged` add a dedicated certificate-policy OID to every
  workload certificate, and having edgeHub reject certificates with it.
- **Options:**
  - Marker: a direct test for "issued by the workload API", but it needs a host-package change
    and an allocated OID. It doesn't cover certificates issued before the upgrade or by peer
    edge devices that run older versions. In nested deployments the parent edgeHub's own
    certificate is also a workload certificate, so the marker can't be used upstream. Whether
    every certificate issuance path keeps the extension hasn't been verified.
  - Checks on existing properties (option A): work for certificates from every version, need
    only the edgeHub image, and break only the device shapes listed in Compatibility.
- **Decision:** Option A. The marker remains a possible later hardening.
- **Revisit if:** A future workload certificate format can't be told apart by EKU or URI.

### Should edgeHub use a separate trust bundle for devices?

- **Tried:** Considered giving edgeHub a device trust bundle without the Edge CA.
- **Options:**
  - Separate trust bundle: needs host-package, workload API, and edgeHub changes in lock step,
    and doesn't help when the Edge CA and devices share a root.
  - Check the built chain (option A): works when roots are shared, and needs only edgeHub.
- **Decision:** Check the built chain.
- **Revisit if:** Device and module trust need to be separated for other reasons.

## Appendix C: Reference labels

No reference labels are used.

## Appendix D: Links

Local source paths below refer to the implementation anchor in Status.

- [Device certificate policy and Edge CA discovery](../edge-util/src/Microsoft.Azure.Devices.Edge.Util/CertificateHelper.cs).
- [Certificate authenticator](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.CloudProxy/authenticators/DeviceScopeCertificateAuthenticator.cs).
- [edgeHub certificate loading](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Service/EdgeHubCertificates.cs).
- [edgeHub startup warning](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Service/Program.cs).
- [Dependency wiring](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Service/modules/CommonModule.cs).
- [API proxy forwarded certificates](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Http/HttpProxiedCertificateExtractor.cs).
- [Workload server certificate EKU](../edgelet/edgelet-http-workload/src/module/cert/server.rs).
- [Workload identity certificate EKU and URI](../edgelet/edgelet-http-workload/src/module/cert/identity.rs).
- [Certificate script profiles](../tools/CACertificates/openssl_root_ca.cnf).
- [Policy unit tests](../edge-util/test/Microsoft.Azure.Devices.Edge.Util.Test/certificate/CertificateHelperTest.cs).
- [Authenticator unit tests](../edge-hub/core/test/Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Test/DeviceScopeCertificateAuthenticatorTest.cs).
- [Test certificate helper](../edge-util/test/Microsoft.Azure.Devices.Edge.Util.Test.Common/CertificateHelper.cs).
- Companion ADR "Restrict names in module server certificates", `edgelet/doc/server-certificate-name-policy-adr.md`. It is in a separate change and not in this tree.
- [Authenticate a downstream device to Azure IoT Hub](https://learn.microsoft.com/en-us/azure/iot-edge/how-to-authenticate-downstream-device).
- [RFC 5280, section 4.2.1.12: Extended Key Usage](https://www.rfc-editor.org/rfc/rfc5280#section-4.2.1.12).
