# Module server certificate names (IoT Edge 1.7)

Modules can ask the IoT Edge workload API (`$IOTEDGE_WORKLOADURI`) for a TLS server certificate signed by the device's Edge CA:

```
POST /modules/{moduleId}/genid/{generationId}/certificate/server
{ "commonName": "<requested name>" }
```

Starting with IoT Edge 1.7, `aziot-edged` restricts which names a module can request. This guide explains what changed, how to tell whether your deployment is affected, and how to migrate.

## What changed

| # | Requested name | Before 1.7 | 1.7 and later |
|---|---|---|---|
| 1 | The calling module's own module ID (a leading `$` is ignored on both sides) | Issued | Issued, unless row 9 applies |
| 2 | The device hostname (top-level `hostname` in `/etc/aziot/config.toml`) | Issued | Issued to any module, unless rows 8 or 9 apply |
| 3 | A DNS name or IP address listed for the calling module in `[server_cert_allowed_names]` | Issued | Issued, unless rows 8 or 9 apply |
| 4 | Any other DNS name or IP address | Issued | **Rejected** |
| 5 | A wildcard name, for example `*.contoso.com` | Issued | **Rejected**, even if allow-listed |
| 6 | The IoT Hub hostname | Issued | **Rejected**, even if allow-listed |
| 7 | The parent device hostname (nested Edge) | Issued | **Rejected**, even if allow-listed |
| 8 | The module ID of another deployed module | Issued | **Rejected**, even if allow-listed or equal to the device hostname |
| 9 | Any name, when the calling module's own ID contains a wildcard, is the IoT Hub or parent hostname, or differs from another deployed module's ID only in case | Issued | **Rejected** |

Names are compared case-insensitively, and a trailing dot is ignored. IP addresses are compared as addresses. Every issued certificate also contains the calling module's ID as a subject alternative name, as in earlier releases, which is why row 9 checks the module ID too.

System and proxy modules keep working without configuration, with one exception. Edge Hub, the API proxy module, and the edgehub-proxy sample request the device hostname, which every module is still allowed to request. If the device hostname equals the ID of a deployed module other than the caller (row 8), those requests get `403` at startup or renewal, even if the hostname is allow-listed. Check for this before you upgrade (see [Am I affected?](#am-i-affected)).

> [!NOTE]
> Any module can still get a certificate for the device hostname. Modules running on the same device are trusted to that extent. If you run modules you don't trust, don't deploy them on a gateway device that downstream clients connect to by hostname.

## Am I affected?

You're affected if any module asks the workload API for a server certificate for a name in rows 4 to 9 of the table. Typical examples:

* A custom module requests a certificate for a DNS alias, a load-balancer name, or the device's IP address instead of `hostname`.
* A module requests a wildcard certificate.
* A module requests a certificate for another module's name, for example one container serving TLS for several module names.
* In a nested deployment, a module on a child device requests the parent's hostname, or a module requests the IoT Hub hostname.
* The device hostname equals the ID of a deployed module. Then only that module can get a certificate for the hostname, and Edge Hub and the proxy modules can't.
* Two deployed module IDs differ only in case, for example `sensor` and `SENSOR`. Neither can get a server certificate.

To find affected requests:

1. **Check the hostname and module IDs before you upgrade.** Compare the top-level `hostname` in `/etc/aziot/config.toml` with every module ID in the deployment, ignoring case and a trailing dot. Also check that no two module IDs differ only in case. For example:

   ```bash
   sudo grep '^hostname' /etc/aziot/config.toml
   sudo iotedge list
   ```

   If the hostname equals a module ID, either rename the module in the deployment, or choose a distinct fully qualified device hostname and change it with the existing hostname-change procedure. If two module IDs differ only in case, rename one of them.

2. **Review your modules.** Search your module code and configuration for calls to `certificate/server`, and note the `commonName` each one sends. Modules that request their own module ID or the value of `IOTEDGE_GATEWAYHOSTNAME` (the device hostname) are not affected, unless step 1 found a collision.
3. **Validate on a test device.** Upgrade one representative device to 1.7 and watch the `aziot-edged` logs for rejected requests:

   ```bash
   sudo iotedge system logs -- -f
   ```

   Each rejected request is logged as a warning that names the module and the requested name:

   ```
   Rejected server certificate request from module <moduleId> for name "<requested name>"
   ```

## What a rejected request looks like

* The workload API returns HTTP `403 Forbidden` with the message `requested server certificate name is not allowed for this module`. No certificate or private key is returned.
* The module receives no certificate. Most modules then fail to start their TLS listener, or retry and restart.
* If `aziot-edged` can't list the deployed modules, the request fails with HTTP `500` instead of issuing a certificate. This applies to every request the policy would otherwise issue, including Edge Hub's. Retry after the container runtime recovers.

Certificates issued before the upgrade stay valid until they expire. The policy applies to new requests, including renewals and module restarts.

## Migrate

Pick the option that matches each affected request.

| # | Name the module requests | What to do |
|---|---|---|
| 1 | Exact DNS alias or IP address | Add it for that module under `[server_cert_allowed_names]` (see below). |
| 2 | Wildcard | Wildcards can't be allow-listed. Request one exact name and allow-list each name the module needs, or have clients connect by the device hostname. |
| 3 | IoT Hub hostname | Not supported. Have clients connect to the device hostname instead. |
| 4 | Parent device hostname | Not supported. Have clients of the child device connect to the child's hostname, or run the service on the parent device. |
| 5 | Another module's ID | Not supported. Each module requests only its own ID. Have clients connect to the module that owns the name, or give the serving module its own name and allow-list it. |
| 6 | Device hostname, but clients use a different form (short name vs FQDN) | Allow-list the other form for the module, or change `hostname` to the form clients use. |
| 7 | Device hostname, and the hostname equals another deployed module's ID | Allow-listing doesn't help. Rename that module in the deployment, or choose a distinct fully qualified device hostname and change it with the hostname-change procedure. |
| 8 | Any name, from a module whose ID contains a wildcard, is the IoT Hub or parent hostname, or differs from another module's ID only in case | Rename the module in the deployment. |

### Configure the allow-list

Add a top-level `[server_cert_allowed_names]` table to `/etc/aziot/config.toml`. Each key is a module ID as it appears in the deployment, and each value is the list of exact DNS names or IP addresses that module may request:

```toml
[server_cert_allowed_names]
myModule = ["my-alias.contoso.com", "192.168.1.10"]
"$edgeHub" = ["edge-gateway.contoso.com"]
```

* Module IDs are matched exactly. A leading `$` is ignored, so `edgeHub` and `"$edgeHub"` mean the same module. Keys starting with `$` must be quoted in TOML.
* Entries apply only to the listed module, so you can't grant a name to every module.
* Wildcard or empty entries make `iotedge config apply` fail with `invalid server_cert_allowed_names entry ...`.
* Entries for the IoT Hub hostname, the parent hostname, or another deployed module's ID are accepted by `config apply` but are rejected when a module requests them.
* You don't need to list the device hostname or the module's own ID.

### Apply and verify

1. Apply the configuration. This writes the `aziot-edged` configuration and restarts the IoT Edge services:

   ```bash
   sudo iotedge config apply
   ```

   To use a file other than `/etc/aziot/config.toml`, pass it with `-c <path>`.

2. Confirm that the allow-list reached the daemon configuration:

   ```bash
   sudo grep -A 5 '^\[server_cert_allowed_names\]' /etc/aziot/edged/config.d/00-super.toml
   ```

3. Restart the affected module so that it requests a new certificate, then confirm that it's running and that `aziot-edged` logged no rejections for it:

   ```bash
   sudo iotedge restart <moduleId>
   sudo iotedge list
   sudo iotedge system logs -- --since "10 minutes ago" | grep "Rejected server certificate"
   ```

4. Optionally, check the names in the certificate that the module serves:

   ```bash
   openssl s_client -connect <address>:<port> -servername <name> </dev/null 2>/dev/null \
     | openssl x509 -noout -ext subjectAltName
   ```

## Upgrade and rollout

* Versions before 1.7 ignore `[server_cert_allowed_names]`, so you can add the table to `/etc/aziot/config.toml` before you upgrade.
* Upgrading the `aziot-edge` package doesn't re-apply `/etc/aziot/config.toml`. After the upgrade, run `sudo iotedge config apply` with the 1.7 `iotedge` CLI so that the allow-list is written to the `aziot-edged` configuration. Until you do, only the module's own ID and the device hostname are allowed.
* Roll out in stages. Upgrade a test device that runs your real deployment, fix any rejections it logs, and then upgrade the rest of the fleet.
* When you add a module that serves TLS under extra names, update `[server_cert_allowed_names]` and run `sudo iotedge config apply` on each device before or together with the deployment.
* If you change the device `hostname`, follow the existing guidance for hostname changes. Modules that requested the old hostname need to restart to get a certificate for the new one.
