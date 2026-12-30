# ADR: Require secure transport for workload certificates and trust bundles

## Status

Proposed

- Target release: IoT Edge 1.7 (`main` only).
- Review: in the pull request that adds this ADR.

## Context

In workload mode, Edge Hub reads `IOTEDGE_WORKLOADURI`, requests its server certificate and
trust bundle from the workload API, then installs the returned certificate chain and trust
bundle. It also requests the manifest trust bundle when the client API supports it. Plaintext
HTTP does not authenticate the server or protect the response, so certificates returned over
that transport cannot be treated as trust material.

## Goals & Non-Goals

- Allow only `unix` and `https` for C# workload certificate and trust-bundle requests.
- Reject invalid transport before sending a request, with a configuration error that says
  which schemes to use.
- Do not change the daemon listener, unrelated workload and management API operations,
  other language clients, or Edge Hub's local certificate-file modes.

## Detailed design

Use a dedicated HTTP client factory for certificate operations in the shared, versioned C#
workload clients. This covers the regular trust bundle across all workload API versions,
server-certificate issuance (including the private key), and manifest trust-bundle fetches
when implemented. Versions without a manifest endpoint still return an empty result
without a request. Edge Hub therefore rejects an insecure URI at its first certificate
operation, before downloading or installing any trust material. The general HTTP client
factory remains unchanged for other operations such as signing, encryption, and decryption.

## Compatibility

Supported deployments use Unix sockets and need no configuration change. HTTPS uses
normal platform TLS certificate validation. A custom C# client configuration that used
HTTP for certificates must use the Unix socket or a trusted HTTPS endpoint instead. This
also applies to Edge Agent, diagnostics, and the Cloud-to-Device test module when they
fetch the regular trust bundle through the shared client.

## Validation status

Unit tests cover rejection of HTTP and unsupported schemes, client creation for Unix and
HTTPS, and continued HTTP use for unrelated workload operations. Runtime validation status
is recorded in the pull request.
