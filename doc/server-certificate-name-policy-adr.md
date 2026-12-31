# ADR: Restrict names in module server certificates

## Status

Proposed

- Owner and decider: @yophilav; repository-maintainer approval recorded on the pull request.
- Proposed: 2026-12-22. Updated: 2026-12-29 (module ID SAN checks, leading `$` handling).
- Target release: IoT Edge 1.7 only. No backport to 1.6 or 1.5.
- Review: pull request #7633.
- Implementation anchor: the pull request head that contains this revision of the record.
- Validation: checked by the pull request's CI pipelines (Rust build, tests, `rustfmt`, `clippy`). Not tested on a real device. See [Open questions](#open-questions).

## Context

`aziot-edged` issues TLS server certificates to modules through the workload API. The
certificates are signed by the device's Edge CA, which downstream devices and leaf
clients trust. Before 1.7, the daemon checked who was calling but did not check the
requested name. Any module could get a trusted certificate for any DNS name or IP
address, including wildcards, the IoT Hub hostname, the parent device's hostname, and
other modules' IDs.

A client that trusts the Edge CA therefore cannot tell whether it is talking to the
service that owns a name or to some other module on the same device.

## Background and Motivation

Operators and module authors need:

- A module's server certificate to name only things that module is entitled to serve.
- Edge Hub, the API proxy module, and the edgehub-proxy sample to keep working without
  configuration changes.
- A supported, per-device way to grant extra exact names (DNS aliases, IP addresses) to
  specific modules.
- A clear signal and recovery path when a request is rejected after the upgrade.

## Goals & Non-Goals

### Goals

- DO: Reject server certificate requests for names the calling module is not entitled to,
  before any key or certificate is created.
- DO: Keep requests for the module's own ID and the device hostname working by default.
- DONE WHEN: The workload route enforces the policy below, `iotedge config apply` delivers
  the allow-list to `aziot-edged`, and operators have a migration path.

### Non-Goals

- DON'T: Isolate modules on the same device from each other. Any module can still get a
  certificate for the device hostname (see [Residual risk](#residual-risk)).
- DON'T: Change identity certificates, the Edge CA, trust bundles, or client authentication.
- DON'T: Re-check or revoke certificates issued before the upgrade.

## Terminology

| Term | Definition |
| ---- | ---------- |
| Workload API | The `aziot-edged` HTTP API that modules reach through `IOTEDGE_WORKLOADURI`. |
| Server certificate request | `POST /modules/{moduleId}/genid/{genId}/certificate/server` with a `commonName` body. |
| Requested name | The `commonName` value. It becomes a subject alternative name (SAN) alongside the caller's module ID. |
| Device hostname | The top-level `hostname` in `/etc/aziot/config.toml`. Modules see it as `IOTEDGE_GATEWAYHOSTNAME`. |
| Parent hostname | The gateway host of a nested (child) device, as reported by Identity Service. |
| Allow-list | The `[server_cert_allowed_names]` table: exact extra names per module ID. |
| Deployed module | A module returned by the container runtime's module list when the request is checked. |

## High-Level Architecture

The operator writes the allow-list in `/etc/aziot/config.toml`. `iotedge config apply`
validates it and writes it into the `aziot-edged` configuration. At startup, `aziot-edged`
builds the workload configuration from settings and the Identity Service device
information. On each request, the workload route authenticates the caller and then applies
the name policy before it asks Keys Service and Certificates Service for a key and
certificate.

```mermaid
flowchart TB
    toml["/etc/aziot/config.toml"] -->|"iotedge config apply"| edged["aziot-edged settings"]
    ids["Identity Service device info"] -->|"hub and parent hostname"| wc["WorkloadConfig"]
    edged -->|"hostname and allow-list"| wc
    mod["Module"] -->|"server cert request"| route["Workload route"]
    route -->|"authenticate caller"| rt["Container runtime"]
    route -->|"check name"| policy["Name policy"]
    wc --> policy
    policy -->|"list deployed modules"| rt
    policy -->|"allowed"| issue["Keys and Certificates Services"]
    policy -->|"rejected: 403, nothing issued"| mod
```

## Detailed design

### Name policy

Every issued certificate has two SANs: the requested name and the caller's module ID. Both
are checked. The route applies these rules in order; the first matching rule decides.

| # | Condition | Result |
| ---- | ---- | ---- |
| 1 | The requested name or the caller's module ID is empty, contains `*`, or is the IoT Hub or parent hostname | Rejected |
| 2 | The requested name is not the caller's own module ID (leading `$` ignored on both sides), not the device hostname, and not in the caller's allow-list | Rejected |
| 3 | The requested name or the caller's module ID matches another deployed module's ID | Rejected |
| 4 | Otherwise | Issued |

Rule 1 applies even when an allow-list entry names the hub host or the parent host. Rule 3
applies even when an allow-list entry names another module, and to the device hostname: if
the hostname equals another module's ID, only the module that owns that ID gets it. Rule 3
also rejects module IDs that differ only in case, such as `sensor` and `SENSOR`. IoT Hub
treats them as different modules, but they are the same DNS name.

Names are compared case-insensitively and ignore one trailing dot. If both names are IP
literals they are compared as addresses (including IPv4-mapped IPv6). A DNS name never
matches an IP literal.

The SAN contents are unchanged from earlier releases.

### Rejection and failure behavior

| Outcome | Observable behavior |
| ---- | ---- |
| Name rejected | HTTP `403 Forbidden`, message `requested server certificate name is not allowed for this module`. No key or certificate is created. `aziot-edged` logs a warning that names the module and the requested name. |
| Runtime can't list modules while checking rule 3 | HTTP `500`. No key or certificate is created (fails closed). |
| Caller authentication fails | Unchanged from earlier releases. |

### Configuration plumbing

- `[server_cert_allowed_names]` is an optional top-level table in `/etc/aziot/config.toml`.
  Keys are module IDs; values are lists of exact DNS names or IP addresses.
- `iotedge config apply` rejects empty or wildcard entries. It does not check entries against
  the hub host, the parent host, or module IDs, because those can change after apply. Those
  checks run on every request.
- `aziot-edged` reads the table from its own configuration. The workload configuration also
  takes the device hostname from settings, and the IoT Hub and parent hostnames from Identity
  Service. When the gateway host equals the IoT Hub hostname, the device is not nested and no
  parent hostname is set.

## Compatibility

### What keeps working

- Edge Hub requests the device hostname. Issued under rule 4.
- The API proxy module and the edgehub-proxy sample request `IOTEDGE_GATEWAYHOSTNAME`, which
  is the device hostname. Issued under rule 4.
- Any module that requests its own module ID. Issued under rule 4.
- Certificates issued before the upgrade stay valid until they expire.

All three are rejected under rule 3 if the device hostname equals the ID of another deployed
module. Operators should check for that before upgrading (Appendix A.1).

### What breaks

Requests for any other name fail after the upgrade, including on renewal or module restart.
Typical cases are DNS aliases, load-balancer names, IP addresses, wildcards, another
module's name, the IoT Hub hostname, and, in nested deployments, the parent hostname.
Exact DNS aliases and IP addresses can be restored with the allow-list. The other cases
need a change to the module or to how clients connect. See
[Appendix A](#appendix-a-customer-migration).

### Why this balance

- Denying the device hostname to ordinary modules would break the API proxy and edgehub-proxy
  with no configuration-only fix. Allowing it keeps the default deployments working.
- A per-module, exact-name allow-list grants extra names to one module at a time. A global
  list or wildcards would bring back the cross-module exposure this change removes.
- The reserved names (wildcards, hub host, parent host, other module IDs) are never safe to
  grant to a module, so they can't be allow-listed.

## Security & authentication

The policy runs after caller authentication and before key creation. A rejected request
creates nothing in Keys Service or Certificates Service.

### Residual risk

Any module on the device can still get a valid certificate for the device hostname. This
was accepted on purpose so that Edge Hub, the API proxy, and edgehub-proxy keep working.
Modules on the same device are trusted to that extent. Operators who run untrusted modules
should not run them on a gateway that downstream clients reach by the device hostname.

The module ID check (rule 3) needs the current module list from the container runtime. If
the list call fails, the request fails with `500` instead of issuing a certificate. This
applies to every request that would otherwise be issued, including own-ID and
device-hostname requests, so Edge Hub and the proxies can't get a new certificate while the
runtime can't list modules. They succeed after the runtime recovers.

## Open questions

- Does each revision build and pass tests on Linux? The pull request's CI pipelines check this
  for every push. To check locally on Linux:

  ```bash
  cd edgelet && cargo test -p edgelet-http-workload -p edgelet-settings -p iotedge
  cargo fmt --all -- --check
  cargo clippy --all && cargo clippy --all --tests
  ```

- Do real deployments behave as described? To close this, run Edge Hub, the API proxy, and a
  custom module with an allow-listed alias on a 1.7 test device, and confirm that a
  disallowed request returns `403` with no certificate.

## Appendix A: Customer migration

This appendix is self-contained. The operator guide (Appendix D) has the same content with
more detail.

### A.1 Find affected modules

1. Before upgrading, compare the top-level `hostname` in `/etc/aziot/config.toml` with every
   deployed module ID (`sudo iotedge list`), ignoring case and a trailing dot. If they match,
   rename the module or choose a distinct fully qualified device hostname with the
   hostname-change procedure (A.2 row 6). Also rename any module whose ID differs from
   another only in case (A.2 row 8).
2. In module code and configuration, find calls to `certificate/server` and note the
   `commonName` each sends. Requests for the module's own ID or for `IOTEDGE_GATEWAYHOSTNAME`
   don't need any change unless step 1 found a collision.
3. Upgrade one test device that runs your real deployment, then watch for rejections:

   ```bash
   sudo iotedge system logs -- -f
   ```

   Each rejection is logged as:

   ```
   Rejected server certificate request from module <moduleId> for name "<requested name>"
   ```

### A.2 Choose a mitigation

| # | Name the module requests | Mitigation |
| ---- | ---- | ---- |
| 1 | Exact DNS alias or IP address | Allow-list it for that module (A.3). |
| 2 | Wildcard | Can't be allow-listed. Request one exact name and allow-list each name the module needs, or have clients connect by the device hostname. |
| 3 | IoT Hub hostname | Can't be allow-listed. Have clients connect to the device hostname instead. |
| 4 | Parent device hostname (nested) | Can't be allow-listed. Have clients of the child device connect to the child's hostname, or run the service on the parent device. |
| 5 | Another module's ID | Can't be allow-listed. Have clients connect to the module that owns the name, or give the serving module its own name and allow-list it. |
| 6 | Device hostname, and the hostname equals another module's ID | Rejected for every module except the one with that ID. Set `hostname` to a fully qualified name that is not a module ID, or rename the module. |
| 7 | Device hostname, but clients use a different form (short name vs FQDN) | Allow-list the other form for the module, or set `hostname` to the form clients use. |
| 8 | Any name, from a module whose ID contains `*`, is the IoT Hub or parent hostname, or differs from another module's ID only in case | Rename the module in the deployment. |

### A.3 Configure the allow-list

Add a top-level table to `/etc/aziot/config.toml`:

```toml
[server_cert_allowed_names]
myModule = ["my-alias.contoso.com", "192.168.1.10"]
"$edgeHub" = ["edge-gateway.contoso.com"]
```

- Each key is a module ID as it appears in the deployment. A leading `$` is ignored, so
  `edgeHub` and `"$edgeHub"` mean the same module. Keys that start with `$` must be quoted.
- Each value is a list of exact DNS names or IP addresses. Matching is case-insensitive.
- Entries apply only to the listed module. You can't grant a name to every module.
- Wildcard or empty entries make `iotedge config apply` fail with
  `invalid server_cert_allowed_names entry ...`.
- Entries for the IoT Hub hostname, the parent hostname, or another module's ID are accepted
  by `config apply` but rejected at request time. Use A.2 rows 2 to 6 instead.
- You don't need to list the device hostname or the module's own ID.

You can add the table before upgrading. Releases before 1.7 ignore it.

### A.4 Apply, restart, and verify

1. Apply the configuration. This also restarts the IoT Edge services. Run it again after
   upgrading to 1.7, because the package upgrade doesn't re-apply `/etc/aziot/config.toml`:

   ```bash
   sudo iotedge config apply
   ```

2. Confirm the allow-list reached the daemon configuration:

   ```bash
   sudo grep -A 5 '^\[server_cert_allowed_names\]' /etc/aziot/edged/config.d/00-super.toml
   ```

3. Restart each affected module so that it requests a new certificate, and check for rejections:

   ```bash
   sudo iotedge restart <moduleId>
   sudo iotedge list
   sudo iotedge system logs -- --since "10 minutes ago" | grep "Rejected server certificate"
   ```

4. Optionally, check the names in the served certificate:

   ```bash
   openssl s_client -connect <address>:<port> -servername <name> </dev/null 2>/dev/null \
     | openssl x509 -noout -ext subjectAltName
   ```

### A.5 Roll out

- Upgrade one test device first, clear its rejections, then upgrade the fleet in stages.
- When a new module needs extra names, update the allow-list and run `sudo iotedge config apply`
  before or together with the deployment.
- If a module gets HTTP `500`, the container runtime couldn't list modules. Check the runtime,
  then restart the module.

## Appendix B: Decision history

### Should ordinary modules keep the device hostname?

- **Tried:** Reviewed which built-in and sample modules request which names. Edge Hub, the API
  proxy, and edgehub-proxy request the device hostname.
- **Options:**
  - Only Edge Hub gets the hostname: stronger isolation, but the API proxy and edgehub-proxy
    break with no configuration-only fix.
  - Any module gets the hostname: keeps default deployments working, and accepts that local
    modules are trusted for the hostname.
- **Decision:** The owner chose that any module can get the hostname, accepting the residual
  risk described in Security & authentication.
- **Revisit if:** The proxies can be identified or configured so that the hostname can be
  limited to them.

### What form should extra names take?

- **Tried:** Compared a global list, per-module lists, and wildcard support.
- **Options:**
  - Global list: simple, but every module gets every listed name.
  - Per-module exact names: one module gets each grant.
  - Wildcards: flexible, but one entry covers names the operator didn't intend.
- **Decision:** Per-module exact names, without wildcards.
- **Revisit if:** Operators need many names per module and can't list them exactly.

### Does the device hostname override the module ID check?

- **Tried:** An interim local change let the device hostname win when it equals another
  module's ID. The owner did not approve that exception, and it was reverted.
- **Options:**
  - Hostname wins: a module can get a certificate naming another module when the hostname
    collides with that module's ID.
  - Module ID check wins: other modules' IDs are always rejected, and every request for the
    hostname needs the module list.
- **Decision:** Module ID check wins (rule 3). Hostname requests fail closed when the module
  list isn't available.
- **Revisit if:** Runtime list failures cause real Edge Hub or proxy outages.

### Is the caller's own module ID always safe to issue?

- **Tried:** Review found that the caller's module ID is a SAN on every certificate, but was
  issued without the reserved-name and module ID checks. IoT Hub module IDs can contain `*`
  and `.`, and are case-sensitive.
- **Options:**
  - Trust the module ID: a module whose ID is the IoT Hub hostname, the parent hostname, a
    wildcard, or a case variant of another module's ID gets a certificate for that name.
  - Check the module ID like the requested name: such modules get no server certificate and
    must be renamed. Own-ID requests also need the module list.
- **Decision:** Check both SANs (rules 1 and 3).
- **Revisit if:** A supported module needs an ID that matches a reserved name.

## Appendix C: Reference labels

No reference labels are used.

## Appendix D: Links

Local source paths below refer to the implementation anchor in Status.

- [Operator guide: module server certificate names](ServerCertificateNames.md).
- [Workload route and name policy](../edgelet/edgelet-http-workload/src/module/cert/server.rs).
- [Workload configuration](../edgelet/edgelet-http-workload/src/lib.rs).
- [Daemon settings](../edgelet/edgelet-settings/src/base/mod.rs).
- [Settings test fixture with an allow-list](../edgelet/edgelet-settings/test-files/sample_settings.server_cert_names.toml).
- [`iotedge config apply` validation](../edgelet/iotedge/src/config/apply.rs).
- [Super-config schema](../edgelet/iotedge/src/config/super_config.rs).
- [Configuration template](../edgelet/contrib/config/linux/template.toml).
