# ADR: Scope the workload module list to the authenticated caller

## Status

Proposed for Azure IoT Edge 1.7 (`main`).

## Context

The workload and management sockets both expose `GET /modules`. The management
API is for device-wide administration; the workload socket is available to
modules and, on a default installation, its legacy listener is world-accessible.

## Background and Motivation

An unscoped workload response includes module names, images, and Docker labels.
Although the separate `env` array is empty, configuration labels can hold
serialized environment and create options. Workload callers do not need access
to other modules' configuration or to the device inventory.

## Goals & Non-Goals

- Authenticate a workload caller using the daemon's existing Unix peer PID
  and runtime process membership model.
- Return only the caller's module without changing the response envelope or
  the management endpoint.
- Do not change socket permissions or the authentication of other routes.

## Detailed design

For `/modules` and `/modules/`, the daemon reads the socket peer PID rather than
trusting request parameters. Unlike workload routes with a module name in the
path, this route uses the runtime's managed module list and `module_top` to find
the module containing that PID. Modules whose process list cannot be read (for
example stopped containers) do not authenticate the caller. A missing PID, a
failed inventory lookup, or no unique match produces `403 Forbidden`. The
daemon then fetches details only for the matched module and returns them in
the existing `modules` array.

## Compatibility

The repository audit found no first-party runtime client of the workload list:

- Edge Agent's `ModuleManagementHttpClient`, the `iotedge list` CLI, and the
  diagnostics image invocation in `connect_management_uri.rs` use the
  management socket. The E2E module-list helper uses the CLI.
- Edge Hub's registry list operations are separate registry requests. Its
  workload client calls, and those in Edge Agent, the API proxy, and other
  in-repo modules, do not call the workload list. The .NET workload test
  server has a generated list stub but does not implement the operation.
- The workload documentation and Swagger specs describe the route; the daemon
  API test guide's module-list example is a management request.

Workload clients still receive the same response shape, but no longer get a
device inventory; host processes without a module identity are denied. Clients
that need inventory must use the management API with its existing access
requirements. Returning a redacted inventory was rejected: none of the audited
clients needs it, and it would still disclose the presence of other modules.

## Security & authentication

This change relies on the same peer PID and Docker process membership checks as
other workload routes. The list route now performs up to one process lookup per
managed module; it does not change the existing PID-based trust model.

## Validation status

Route tests exercise both path spellings, verify the one-module response, and
check denial for missing, invalid, unmatched, and ambiguous peer PIDs.
