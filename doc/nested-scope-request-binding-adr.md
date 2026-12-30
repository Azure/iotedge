# ADR: Bind nested scope requests to the authenticated caller

## Status

Accepted (implemented)

- Owner and decider: @yophilav; merged by repository maintainers.
- Implemented: 2026-12-29, in [#7615](https://github.com/Azure/iotedge/pull/7615).
- Target release: IoT Edge 1.7 only. No backport to 1.6 or 1.5.
- Review: this ADR is added after the implementation merged, to record the decision and its
  customer impact. It changes no code.
- Implementation anchor: Azure/iotedge commit `7178a6937`, "Bind HTTP scope lookups to the
  authenticated route caller (#7615)".
- Validation: reported in #7615; see [Validation status](#validation-status).

## Context

In a nested deployment, a child edgeHub keeps its device scope cache filled by calling its
parent edgeHub over HTTPS (`DeviceScopeController`):

- `devicesAndModulesInTargetDeviceScope` returns the devices and modules below a target edge
  device.
- `getDeviceAndModuleOnBehalfOf` returns one device or module, refreshed on demand.

Each request names the caller in the route (`devices/{actorDeviceId}/modules/{actorModuleId}`)
and carries an auth-chain whose first entry is the originating edge device and whose last entry
is the caller. The response includes each identity's authentication data, so the requests
must return only identities the caller is entitled to.

Before 1.7, the parent authenticated the caller with the request's auth-chain and then trusted
that chain's entries to decide which identities were in scope. A caller could name an
originating device it does not parent, or an auth-chain that did not end at itself, and the
parent would look up and return identities outside the caller's part of the hierarchy. A lookup
for an uncached origin could also start before the caller was authenticated.

## Background and Motivation

Operators of nested deployments need:

- A child edgeHub to receive only identities at or below itself in the IoT Hub hierarchy.
- The parent to decide that from its own hierarchy, not from data in the request.
- Legitimate scope sync, on-demand refresh, and reparenting to keep working, including when
  the parent is temporarily disconnected and serves from a warm cache.

## Goals & Non-Goals

### Goals

- DO: Accept scope requests only from a child `$edgeHub`, never from the receiving edgeHub
  itself, and require the request auth-chain to end at the route caller.
- DO: Authenticate the caller before looking up an uncached originating device.
- DO: Build any delegated auth-chain used for authentication from this hub's own cached
  hierarchy.
- DO: Return a target only if one trusted auth-chain places the target, the originating
  device, and the caller in that order.
- DO: Recheck a target cached under another edge gateway through that gateway, instead of
  evicting it.
- DONE WHEN: Both scope endpoints apply these checks, and warm-cache and reparenting scenarios
  still work.

### Non-Goals

- DON'T: Change the request or response format.
- DON'T: Change the registry controller's on-behalf-of module requests.
- DON'T: Change how MQTT and AMQP on-behalf-of connections are authenticated. That is a
  separate 1.7 change (see [Links](#appendix-d-links)).
- DON'T: Make the shared credential cache read-only for these requests.

## Terminology

| Term | Definition |
| ---- | ---------- |
| Route caller (actor) | The device and module named in the request route. It must be a child `$edgeHub`. |
| Originating edge device (origin) | The first entry of the request auth-chain: the edge device whose scope is being synced or on whose behalf a lookup is made. |
| Request auth-chain | The `;`-separated chain in the request body, from the origin to the caller. |
| Trusted auth-chain | An identity's auth-chain as held in the serving hub's device scope cache, received from upstream. |
| Warm cache | The serving hub already holds the identities needed to answer a request. |
| Cold origin | The originating device is not in the serving hub's cache. |

## High-Level Architecture

```mermaid
flowchart TB
    req["Scope request from child edgeHub"] --> who["Caller is a child $edgeHub, chain ends at caller"]
    who -->|"no"| r401["401 or 400"]
    who --> warm["Origin cached under caller?"]
    warm -->|"yes"| authd["Authenticate caller with chain built from cache"]
    warm -->|"no"| autha["Authenticate caller alone"]
    autha --> lookup["Look up origin within caller's scope"]
    lookup -->|"not found"| r401
    lookup --> authd
    authd -->|"fails"| r401
    authd --> target["Target, origin, caller in one trusted chain?"]
    target -->|"no"| r401
    target --> ok["Return identities"]
```

## Detailed design

### Caller and request checks

`AuthenticateOnBehalfOfAsync` runs first for both endpoints:

| # | Check | Result on failure |
| ---- | ---- | ---- |
| 1 | Route module is `$edgeHub` and route device is not this edge device | `401` |
| 2 | Request auth-chain is present, and no entry is empty or contains `/` | `400` |
| 3 | Last entry of the request auth-chain is the route caller | `401` |
| 4 | Caller authenticates (see below) | `401` |
| 5 | Origin is in the caller's scope in this hub's hierarchy | `401` |

Only the first and last entries of the request auth-chain are used. The entries in between
are not trusted.

### Authentication order

- If the origin is the caller, the caller authenticates with its singleton chain.
- If this hub already caches the origin under the caller, the caller authenticates with the
  chain from the origin up to the caller, built from the cache.
- Otherwise the caller first authenticates on its own. Only then does this hub look up the
  origin within the caller's scope, refreshing it upstream if needed. If the origin is found,
  the caller authenticates again with the chain built from the cache, because delegated
  requests require the caller's `$edgeHub` credentials.

### Target authorization

- `devicesAndModulesInTargetDeviceScope`: the target is the origin. Its trusted auth-chain must
  contain the caller (`ValidateAuthChainForRequestor`).
- `getDeviceAndModuleOnBehalfOf`: the target is refreshed upstream, then returned only if its
  trusted auth-chain starts at the target and contains the origin, with the caller at or above
  the origin (`IsInScope`).

### Out-of-scope cached targets

If a target is cached under another edge gateway, the hub refreshes it through that gateway
first. A valid identity that a caller cannot see is therefore not removed from the cache, and
an identity that has been reparented under the caller is still found.

### Code changes

- `DeviceScopeController`: the checks above.
- `doc/DeviceScopeIdentitiesCache.md`: the authorization and compatibility contract.
- `DeviceScopeControllerTest`: route-caller binding, non-`$edgeHub` and self-hub rejection,
  empty and malformed bodies, sibling and parent isolation, cache-eviction protection,
  cold-origin refresh order, and multi-hop bulk and single lookups.

## Compatibility

### What keeps working

- Scope sync and on-demand refresh from child edgeHubs whose hierarchy is set up in IoT Hub,
  across several levels.
- Reparenting: a device moved under a caller is found through on-demand refresh.
- Warm-cache answers while the serving hub is disconnected from upstream.
- Direct (non-nested) devices and modules, which don't use these endpoints.

### What breaks

- A request whose route caller is not a `$edgeHub`, or is the serving edge device itself.
- A request whose auth-chain does not end at the route caller.
- A lookup for an origin or target that is not below the caller in the serving hub's
  hierarchy.
- In `CloudAndScope` mode, a request for a cold origin whose caller's `$edgeHub` identity is
  also missing from the serving hub's cache. It now gets `401` instead of falling back to cloud
  authentication before the caller is proven. A warm request in the same situation succeeds.

Supported child edgeHubs don't send the first three shapes.

### Why this balance

- Using only the first and last entries of the request chain, and deciding everything else
  from the serving hub's hierarchy, removes trust in request data without changing the wire
  format.
- Authenticating the caller before a cold lookup costs a possible `401` in the last case
  above, but no lookup or upstream refresh runs for an unauthenticated caller.
- Rechecking cached targets through their own gateway avoids evicting valid identities, which
  would otherwise disconnect devices under a sibling.

## Security & authentication

- Every scope response is bounded by the serving hub's trusted hierarchy and the authenticated
  caller.
- No identity lookup or upstream refresh for a cold origin runs before the caller is
  authenticated.

### Residual risk

- **The scope cache is trusted.** If the cached hierarchy is wrong, authorization is wrong too.
- **Credentials can still be cached.** Authenticating a caller can add HTTP credentials for the
  caller or a verified origin to the shared credential cache.
- **Cold-origin `401` in `CloudAndScope`.** Described in [What breaks](#what-breaks). Recovery
  depends on the next cache refresh.

## Validation status

| # | Item | Environment | Result |
| ---- | ---- | ---- | ---- |
| 1 | `Microsoft.Azure.Devices.Edge.Hub.Http.Test`, Debug with locked restore and Release with analyzers | Reported in #7615 | 165 passed; 0 warnings, 0 errors |
| 2 | Live HTTPS tests against a dedicated IoT Hub: direct, delegated, bulk, reparenting, and disconnected warm-cache scenarios | Reported in #7615 | Reported passing |
| 3 | Results for this ADR | — | None. This ADR adds documentation only and was not built or re-tested. |

## Open questions

- How often does the cold-origin `401` in `CloudAndScope` happen in real nested deployments,
  and how long does recovery take? `doc/DeviceScopeIdentitiesCache.md` says this needs
  qualification before release. A proposal to recover missing nested gateways earlier, #7592,
  was closed without merging.
- Should the registry controller's on-behalf-of requests use the same strict-ancestor check?
  They still use `ValidateAuthChain`, which accepts the caller anywhere in the target's chain.

## Appendix A: Customer migration

This appendix is self-contained.

### A.1 Who needs to act

Only nested deployments whose IoT Hub hierarchy does not match how edge devices actually
connect. Child edgeHubs that sync scope through their own parent need no change.

### A.2 Check the hierarchy

1. In IoT Hub, confirm that each child edge device has its parent set to the edge device it
   connects through, and that each downstream device has its parent set to its edge device.
2. Confirm that every child edge device uses the default `$edgeHub` module to talk to its
   parent.

### A.3 Verify after upgrade

1. Upgrade the top-level edge device first, then each lower layer.
2. In each parent's edgeHub logs, look for scope requests that were refused. They log errors
   containing `not authorized to`, `is not a child of`, or `Invalid auth chain`.
3. On each child, confirm that downstream devices and modules connect.
4. If a request is refused for a newly added device, confirm its parent in IoT Hub and wait for
   the next scope refresh.

### A.4 Roll out

Upgrade one test hierarchy first, clear any `401` responses, then upgrade the fleet layer by
layer, top down.

## Appendix B: Decision history

### Which request data should the serving hub trust?

- **Tried:** Reviewed the request auth-chain. Only its ends are needed: the caller to bind to
  the route, and the origin to look up.
- **Options:**
  - Trust the whole request chain: no lookups, but the caller chooses the hierarchy.
  - Use only the ends and the serving hub's own hierarchy.
- **Decision:** Use only the ends.

### When should the caller be authenticated?

- **Tried:** Traced the cold-origin path. The previous order looked up the origin first.
- **Options:**
  - Look up first: no `401` for a cold origin, but lookups and upstream refreshes run for an
    unauthenticated caller.
  - Authenticate first: lookups run only for a proven caller; one `CloudAndScope` case returns
    `401`.
- **Decision:** Authenticate first.
- **Revisit if:** The cold-origin `401` is common in practice.

### What to do with a target cached under another gateway?

- **Options:**
  - Refresh on behalf of the caller: an upstream denial would evict a valid identity.
  - Recheck through the target's own gateway.
- **Decision:** Recheck through its own gateway.

## Appendix C: Reference labels

No reference labels are used.

## Appendix D: Links

Local source paths below refer to the implementation anchor in Status.

- [#7615: Bind HTTP scope lookups to the authenticated route caller](https://github.com/Azure/iotedge/pull/7615).
- [Scope controller](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Http/controllers/DeviceScopeController.cs).
- [Registry controller](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Http/controllers/RegistryController.cs).
- [HTTP request authenticator](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Http/controllers/HttpRequestAuthenticator.cs).
- [Device scope identities cache](DeviceScopeIdentitiesCache.md).
- [Scope controller tests](../edge-hub/core/test/Microsoft.Azure.Devices.Edge.Hub.Http.Test/DeviceScopeControllerTest.cs).
- Companion ADR on on-behalf-of authentication, `doc/on-behalf-of-auth-chain-binding-adr.md`. It is in a separate change and not in this tree.
- [Create a gateway hierarchy for IoT Edge devices](https://learn.microsoft.com/en-us/azure/iot-edge/how-to-connect-downstream-iot-edge-device).
