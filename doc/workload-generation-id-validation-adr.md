# ADR: Validate module generation IDs in workload encryption routes

## Status

Proposed

- Proposed: 2026-12-30.
- Target release: IoT Edge 1.7 only. No backport to 1.6.
- Review: in the pull request that adds this ADR.

## Context

The workload encrypt and decrypt routes authenticate the caller's process against the
module ID in the URL. They also use the module ID and generation ID as authenticated
additional data (AAD) under a device-wide encryption key. The generation ID was taken
from the URL without verifying that it belonged to the authenticated module's current
identity.

## Goals & Non-Goals

- Require the generation ID supplied to encrypt and decrypt to match the current
  generation ID of the authenticated module.
- Preserve the ciphertext format and the ability to decrypt existing ciphertext for
  the current generation.
- Do not change the workload server-certificate route in this pull request.

## Decision

After authenticating the caller, fetch the module's identity from `aziot-identityd`.
Require a matching Aziot module identity and generation ID before using the device key.
Return HTTP 403 when the lookup fails or the identity cannot establish a match. The
identity client's lookup errors do not consistently preserve the upstream HTTP status,
so log lookup failures internally and deny the operation rather than trusting the
generation ID from the URL.

## Consequences

The routes now depend on identityd availability. A module that sends a generation ID
from an earlier identity must refresh it. Updating the URL does not make ciphertext
from an earlier generation decryptable under the current identity.

## Residual risk

The legacy AAD concatenates the module ID and generation ID without explicit
boundaries, so different identity pairs can still produce the same AAD. Validation
prevents a module from choosing its own generation ID.
Defer versioned, length-prefixed AAD and the migration strategy for existing ciphertext
to a follow-up ADR.

Apply the shared generation-ID check to the server-certificate route after
[#7633](https://github.com/Azure/iotedge/pull/7633) merges.

## Validation status

Unit coverage includes the current generation, rejection of a stale generation in
both routes, and rejection when the identity or its generation ID is missing.
The tests and Clippy could not run in the development environment because Cargo was
unavailable. The Rust CI checks are needed to validate compilation and behavior.
