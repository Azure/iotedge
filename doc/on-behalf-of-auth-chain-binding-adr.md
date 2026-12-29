# ADR: Bind OnBehalfOf authentication to the connection's identity

## Status

Proposed

- Owner and decider: @yophilav for the change; acceptance and repository-maintainer approval pending.
- Proposed: 2026-12-29.
- Target release: IoT Edge 1.7 only. No backport to 1.6 or 1.5.
- Review: in the pull request that adds this ADR. Not merged.
- Implementation anchor: the commits "Bind OnBehalfOf auth-chain target to the session identity"
  and "Cover delegated auth-chain ancestor shapes and error handling" in the same pull request.
- Validation: the unit tests for this change have not been built or run. See
  [Validation status](#validation-status).
- Cloud mode: kept as is, by owner decision. `AuthenticationMode=Cloud` does not check
  delegation ancestry; this is accepted residual risk. See [Residual risk](#residual-risk) and
  [Appendix A](#appendix-a-rejected-option-remove-cloud-authentication-mode-in-17).

## Context

In a nested deployment, a child edge device's edgeHub connects to its parent edgeHub on behalf
of its own downstream devices and modules. It does this with OnBehalfOf (OBO) authentication:
the child presents the token of its own `$edgeHub` module together with an auth-chain such as
`leaf;childEdge`. The first entry is the target identity, and the last entry is the acting edge
device.

Before 1.7, the parent edgeHub treated the auth-chain as a claim about the connection without
checking it against the identity the connection asked for:

- On MQTT, the client ID and username named one identity, but the auth-chain could name a
  different target.
- On AMQP, the CBS token cache was keyed by link identity only, so an earlier successful
  authentication could be reused for a different auth-chain.
- The scope authenticator took the actor from the client-supplied chain. If the target was not
  in scope or an error occurred, it fell back to the underlying authenticator, which in
  `CloudAndScope` mode validates the actor's token with IoT Hub and never looks at the target.

A child edge device could therefore end up authenticated as an identity it does not parent.

## Background and Motivation

Operators of nested deployments need:

- A child edge device to act only for identities below it in the IoT Hub hierarchy.
- Each connection to be authorized for the identity it names, and nothing else.
- Legitimate nested traffic to keep working unchanged: direct device and module connections,
  an edgeHub's own connection, and the HTTP scope and registry requests that child edges send.
- Authorization to fail closed when edgeHub cannot establish the relationship.

## Goals & Non-Goals

### Goals

- DO: Require the auth-chain target to equal the identity the connection authenticates as, at
  the MQTT, AMQP CBS, and AMQP X.509 protocol heads.
- DO: Require the delegated credential to be exactly `<actor>/$edgeHub`, and keep validating
  the token audience against that identity.
- DO: Require the actor to be a strict ancestor of the target in edgeHub's own cached
  auth-chain for the target.
- DO: Deny delegated authentication when the target is out of scope or an error occurs, with
  no fallback to the cloud authenticator, on both authentication and re-authentication.
- DONE WHEN: Every delegated token authentication in `Scope` and `CloudAndScope` mode passes
  these checks, and the preserved shapes in [What keeps working](#what-keeps-working) still
  authenticate.

### Non-Goals

- DON'T: Change how tokens are persisted, or record where a cached token came from. That is a
  separate design.
- DON'T: Change `AuthenticationMode=Cloud`. The owner decided to keep it; Appendix A records
  the rejected removal option.
- DON'T: Change the HTTP scope-lookup binding. That is a separate 1.7 change, already in
  `main`.
- DON'T: Change the wire format of the auth-chain or of any protocol.

## Terminology

| Term | Definition |
| ---- | ---------- |
| Auth-chain | A `;`-separated list of identities. The first entry is the target; each later entry is an edge device ID, ending with the acting edge device. |
| Target | The device or module the connection acts as. |
| Actor | The edge device whose `$edgeHub` credential is presented for a delegated connection. |
| Delegated (OBO) connection | A connection whose auth-chain has more than one entry and is not the self-`$edgeHub` chain. |
| Singleton chain | An auth-chain with one entry. It is direct authentication. |
| Self-`$edgeHub` chain | `<edge>/$edgeHub;<edge>`: an edgeHub naming itself. It is direct authentication. |
| Authoritative auth-chain | The auth-chain for the target that edgeHub holds in its device scope cache, received from upstream. |
| Strict ancestor | An edge device that appears after the target in the authoritative auth-chain. |
| Protocol head | The MQTT, AMQP, or HTTP front end that accepts client connections. |

## High-Level Architecture

Each protocol head first binds the client-supplied auth-chain to the identity of the
connection. Only a delegated chain is passed on, with the actor's `$edgeHub` credential. The
scope authenticator then checks the actor against the authoritative auth-chain and validates
the actor's token. A delegated request never reaches the cloud fallback.

```mermaid
flowchart TB
    mqtt["MQTT head"] --> bind["Bind chain target to connection identity"]
    cbs["AMQP CBS head"] --> bind
    x509["AMQP X.509 head"] --> bind
    bind -->|"no chain, singleton, self chain"| direct["Direct authentication"]
    bind -->|"delegated chain"| obo["Delegated authentication"]
    bind -->|"target mismatch or malformed"| deny["Denied"]
    obo --> cred["Credential is actor's $edgeHub"]
    cred --> anc["Actor is strict ancestor in cached chain"]
    anc --> tok["Validate actor token and audience"]
    tok --> ok["Authenticated as target"]
    cred -->|"fails"| deny
    anc -->|"fails, out of scope, or error"| deny
    direct --> scope["Scope check, cloud fallback in CloudAndScope"]
```

## Detailed design

### Binding at the protocol heads

`AuthChainHelpers.TryValidateTargetAuthChain(expectedTargetId, authChain, out actor)` is the
shared check. It parses the chain strictly: no empty or padded entries, a target of at most
`device/module`, and only edge device IDs after the target. The target must equal the identity
of the connection. It returns an actor only for delegated chains.

- **MQTT** (`DeviceIdentityProvider`): the client ID must equal the identity in the username,
  and the auth-chain must target that identity. For direct, singleton, and self chains, the
  credential is built for the client with no auth-chain. For a delegated chain, the
  authenticator receives a credential for `<actor>/$edgeHub` carrying the chain. The session
  identity stays the target.
- **AMQP CBS** (`CbsNode`): the link identity is the expected target. The token is looked up
  under the actor's `$edgeHub` for a delegated chain, or under the link identity otherwise. A
  cached success is reused only if both the token owner and the auth-chain are the same, so a
  later request with a different chain authenticates again. A token update re-authenticates a
  link only when the updated token belongs to that link's own token owner.
- **AMQP X.509** (`EdgeX509Principal`): the auth-chain must target the certificate's identity.
  The certificate proves the target directly, so the credential never carries an auth-chain.

### Delegated authentication

`DeviceScopeAuthenticator` handles any credential that carries an auth-chain:

1. A malformed chain is rejected.
2. A singleton chain is direct only if it names the client itself, or names the edge device of
   an `$edgeHub` client (the shape the HTTP scope requests use). Any other singleton is
   rejected.
3. The self-`$edgeHub` chain is direct.
4. Any other chain is delegated. If nested edge is disabled, it is rejected. Otherwise:
   - The credential identity must be `<actor>/$edgeHub`, where the actor is the last chain
     entry. The token audience is validated against this identity.
   - edgeHub reads the authoritative auth-chain for the target from its scope cache. If it is
     missing, it refreshes the target once through the actor; if still missing, the target is
     out of scope.
   - `ValidateDelegatedAuthChain` requires the authoritative chain to start with the target and
     contain the actor after it.
   - The token is checked against the actor's `$edgeHub` service identity.

A delegated request returns without falling back, whatever the result. If an exception is
thrown, the authenticator falls back only for non-delegated credentials.

### Code changes

- `AuthChainHelpers`: adds strict parsing, the self-chain test, the head-level target check,
  and the strict-ancestor check.
- `DeviceScopeAuthenticator`: the delegation rules above and the no-fallback behavior.
- `DeviceIdentityProvider`, `CbsNode`, `EdgeX509Principal`: the head-level binding.
- Tests in `CbsNodeTest`, `EdgeX509PrincipalTest`, `DeviceIdentityProviderTest`, and
  `DeviceScopeTokenAuthenticatorTest`. `CbsNodeTest.OnBehalfOfAuthTest` now asserts that a
  cached success is not reused for an invalid chain.

## Compatibility

### What keeps working

- Direct SAS and token connections from devices and modules, with no auth-chain.
- Singleton chains naming the client itself.
- An edgeHub's own singleton chain naming its device, used by the HTTP scope requests.
- The self-`$edgeHub` chain.
- Delegated connections from a child edge for any identity below it, including the child
  edge's own modules and identities several levels down. The new tests cover these shapes.
- HTTP scope and registry delegation (`DeviceScopeController`, `RegistryController`). These
  build chains of the shapes above, and their own authorization is unchanged by this commit.
- X.509 connections. A certificate never authorized delegation; the chain is now only checked
  for a matching target.

### What breaks

- A connection whose auth-chain names a target other than the connection's identity.
- A delegated connection whose credential is not the actor's own `$edgeHub`.
- A delegated connection where the actor is not above the target in the authoritative chain,
  including an edgeHub acting for its own bare device.
- A delegated connection whose target is not in the parent's scope. Before, `CloudAndScope`
  could accept it through IoT Hub; now it is denied.
- Delegated connections when nested edge is disabled.

Supported IoT Edge clients do not send these shapes. Whether any deployment relies on them is
unknown.

No configuration change is needed. A child edge whose identities are missing from the parent's
scope cache will see its delegated connections denied instead of falling back to IoT Hub. The
parent refreshes the target once before denying, which covers a newly added device. Denials
are logged as `UnauthorizedAuthChain` or `NoAuthChain` events in the parent's edgeHub log.
Operators fix a denial by setting the device's parent in IoT Hub so that the hierarchy matches
the deployment.

### Why this balance

- Binding at the protocol heads uses the identity each head already holds, so no credential
  interface or wire format changes, and every supported client keeps sending what it sends
  today.
- Keeping the actor's `$edgeHub` as the credential identity leaves token and audience
  validation exactly as before. Only the authorization around it is tightened.
- Denying out-of-scope delegated targets removes the one path where only the actor's token was
  checked. The cost is that a child edge must be placed correctly in the IoT Hub hierarchy,
  which nested deployments already require for scope sync.
- Leaving Cloud mode unchanged keeps a supported configuration value working. The owner chose
  this; the gap is recorded in [Residual risk](#residual-risk), and Appendix A records the
  rejected removal option.

## Security & authentication

- The target of every delegated connection is the connection's own identity, checked at the
  protocol head before any credential is built.
- Authority comes from the authoritative auth-chain received from upstream, never from the
  client's chain.
- The actor proves possession of its own `$edgeHub` key; the token audience must match.
- Failure is closed: no cloud fallback for delegated requests on any path.

### Residual risk

- **`AuthenticationMode=Cloud` does not check ancestry.** In this mode the token authenticator
  is `CloudTokenAuthenticator` directly (`CommonModule`), and the scope cache is
  `NullDeviceScopeIdentitiesCache`. A delegated credential is validated only as the actor's
  `$edgeHub` token with IoT Hub, and the auth-chain sent upstream is looked up for the actor,
  not the target (`CloudConnectionProvider.Connect`). So edgeHub can accept an actor as a target
  it does not parent. The head-level target binding still applies in this mode, but the
  ancestry check does not. The owner decided to keep Cloud mode as is, accepting this risk. The
  mode is documented as not supported in production (`doc/EnvironmentVariables.md`, lines
  110-116); operators who need delegation checked should use `Scope` or `CloudAndScope`.
  Appendix A records the rejected removal option.
- **The scope cache is trusted.** If the authoritative auth-chain in the cache is wrong, the
  ancestry check is wrong too.
- **Persisted tokens are unchanged.** A token cached before the upgrade is not tagged with how it
  was obtained.

## Validation status

The repository targets `net10.0` (`netcoreappVersion.props`).

| # | Item | Environment | Result |
| ---- | ---- | ---- | ---- |
| 1 | Source review of the MQTT, AMQP CBS, AMQP X.509, and HTTP paths against the goals | Windows authoring machine | Done. The findings are recorded in this ADR. |
| 2 | Unit tests added by "Bind OnBehalfOf auth-chain target to the session identity" (`CbsNodeTest`, `EdgeX509PrincipalTest`, `DeviceIdentityProviderTest`, `DeviceScopeTokenAuthenticatorTest`) | — | Not built or run |
| 3 | Unit tests added by "Cover delegated auth-chain ancestor shapes and error handling" (`OnBehalfOfAncestorChainsAuthenticateTest`, `OnBehalfOfErrorDoesNotFallBackTest`) | — | Not built or run |
| 4 | Release build with StyleCop | — | Not run |
| 5 | Nested end-to-end tests | — | Not run |

The authoring machine has the .NET host but no SDK, so it cannot build the repository.

## Open questions

- Do the changed projects build in Release and pass their unit tests? To close this, run at
  this pull request's head on a host with the .NET 10 SDK:

  ```bash
  dotnet test edge-hub/core/test/Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Test --filter "FullyQualifiedName~DeviceScopeTokenAuthenticatorTest"
  dotnet test edge-hub/core/test/Microsoft.Azure.Devices.Edge.Hub.Amqp.Test --filter "FullyQualifiedName~CbsNodeTest|FullyQualifiedName~EdgeX509PrincipalTest"
  dotnet test edge-hub/core/test/Microsoft.Azure.Devices.Edge.Hub.Mqtt.Test --filter "FullyQualifiedName~DeviceIdentityProviderTest"
  dotnet test --configuration Release --filter "Category=Unit"
  ```

- Do real nested deployments keep working? To close this, run the nested end-to-end tests on
  1.7 with at least three levels, MQTT and AMQP upstream, and a device added after startup.
- How many deployments use `AuthenticationMode=Cloud`? Unknown.

## Appendix A: Rejected option: remove Cloud authentication mode in 1.7

The owner decided to keep Cloud mode as is. This appendix records the analysis of removing it,
so the option can be revisited. It is self-contained: apart from the Cloud-mode gap in
[Residual risk](#residual-risk), it does not depend on the main body.

### A.1 What would change

- `AuthenticationMode` enum (`edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Service/AuthenticationMode.cs`):
  remove `Cloud`. `CloudAndScope` (0) and `Scope` (1) keep their values.
- `CommonModule`: remove the `case AuthenticationMode.Cloud` branch of the token authenticator.
  The scope cache registration then always creates the real `DeviceScopeIdentitiesCache`,
  because its condition already covers `CloudAndScope` and `Scope`.
- `Program.cs`, line 153: `ConnectionReauthenticator` is skipped only in Cloud mode. Without
  Cloud mode it always starts.
- Startup parsing in `DependencyManager` and `Program.cs` (see A.3).
- `doc/EnvironmentVariables.md`: remove `Cloud` from the allowed values and the note at
  lines 110-116.
- Tests: no test or deployment file in this tree sets `AuthenticationMode=Cloud`. The E2E test
  `DependencyManager` uses `Scope`. New tests would cover the parsing rule.

`CloudTokenAuthenticator` and `GetCloudTokenAuthenticator` stay: `CloudAndScope` uses them as
the fallback for direct identities that are not in scope.

### A.2 Why this closes the gap

With Cloud mode gone, every token credential goes through `DeviceScopeTokenAuthenticator`:

- `Scope` uses a `NullAuthenticator` fallback, so nothing is accepted outside the scope check.
- `CloudAndScope` falls back to IoT Hub only when `AuthenticateInternalAsync` returns
  `shouldFallback`. For a delegated chain it always returns `(isAuthenticated, false)`, and on
  exception it returns `!IsDelegated(credentials)`, which is false for delegated chains. So
  delegated requests always get the ancestry check and never reach the fallback.

### A.3 The startup parsing trap

`DependencyManager` reads the setting with `Enum.TryParse(..., ignoreCase: true)` and uses
`Scope` if parsing fails, with no log. `Program.cs` parses it again separately. If `Cloud` is
removed from the enum:

- `AuthenticationMode=Cloud` would silently become `Scope`.
- `Enum.TryParse` also accepts numeric strings, including undefined values. `2` would parse
  to an undefined mode. `CommonModule` would then take its `default` branch (`CloudAndScope`
  authentication) but register `NullDeviceScopeIdentitiesCache`, because that registration
  only creates the real cache for `CloudAndScope` or `Scope`. `DependencyManager` would treat
  it as not `Scope` for routing.

Either way, the two parsers should share one rule that accepts only defined names
(`Enum.IsDefined`) and handles `Cloud` explicitly:

| # | Handling of `Cloud` | Benefit | Cost |
| ---- | ---- | ---- | ---- |
| 1 | Fail at startup with a clear error | Operators see the change immediately; no silent behavior change | edgeHub restarts in a loop until the setting is changed; downstream devices are offline during that time |
| 2 | Log a warning and use `CloudAndScope` | Keeps edgeHub running; closest behavior, since direct identities outside scope still authenticate with IoT Hub | The change is easy to miss in logs; X.509, offline, and nested behavior change silently (see A.4) |
| 3 | Map silently to `Scope` (current parser behavior) | None beyond no code change | Out-of-scope direct identities stop authenticating with no explanation |

### A.4 Downstream impact

| # | Client or behavior | Cloud mode today (from source) | After removal, `CloudAndScope` | After removal, `Scope` | Must act? |
| ---- | ---- | ---- | ---- | ---- | ---- |
| 1 | Direct SAS/token devices and modules in scope | Token validated with IoT Hub | Validated locally from the scope cache | Validated locally | No |
| 2 | Direct SAS/token devices not in scope | Validated with IoT Hub | Falls back to IoT Hub | Denied | Only if moving to `Scope` |
| 3 | X.509 devices | Certificate authenticator uses the null scope cache, so they fail (also documented) | Supported | Supported | No; they start working |
| 4 | Nested child edges acting OBO | Actor token validated with IoT Hub; no ancestry check | Ancestry checked; out-of-scope targets denied | Same | Only if the hierarchy is not set up in IoT Hub |
| 5 | Child edges' HTTP scope and registry requests | Null scope cache returns no identities or auth-chains | Served from the scope cache | Same | No; they start working |
| 6 | Offline operation | Not supported (documented): every new token goes to IoT Hub | In-scope identities work offline; out-of-scope ones need IoT Hub | In-scope identities work offline | No |
| 7 | Re-authentication of live connections | `ConnectionReauthenticator` not started | Started | Started | No |
| 8 | Device-state tracking and scope-only routing | Off (`trackDeviceState` and `scopeAuthenticationOnly` are true only in `Scope`) | Off | On by default (`TrackDeviceState`) | No |
| 9 | Cloud connections by identity when nested edge is enabled | `CloudConnectionProvider.ConnectInternal` requires an auth-chain that the null cache never returns | Auth-chain from the scope cache | Same | No |
| 10 | Deployments, templates, tests, and docs | Only `doc/EnvironmentVariables.md` mentions Cloud mode in this tree | — | — | Docs update only |

Only operators who set `AuthenticationMode=Cloud` on edgeHub must act. How many do is unknown.

### A.5 Customer migration

1. Find the setting: in the deployment manifest, check the `env` section of `$edgeHub` under
   `systemModules` for `AuthenticationMode`. Without it, edgeHub uses `Scope`
   from `appsettings_hub.json`, and nothing needs to change.
2. Choose the replacement:
   - `"AuthenticationMode": { "value": "Scope" }` when every client is a device or module in
     this edge device's scope (the default and recommended setting).
   - `"AuthenticationMode": { "value": "CloudAndScope" }` when some direct clients are not set
     as children of this edge device in IoT Hub.
3. For `Scope`, make each downstream device a child of the edge device in IoT Hub (set its
   parent) before the change.
4. Verify after deployment:
   - edgeHub logs show no `AuthenticationMode` parse warning or error (once A.3 is implemented).
   - Downstream devices reconnect; failed authentications show in edgeHub's
     `client_connect_failed` metric and in `AuthenticatedInScope` log events.
   - Child edges sync their scope and their devices connect.
5. Roll out: change one test device first, confirm step 4, then change the fleet in stages.

### A.6 Unknowns

- How many deployments set `AuthenticationMode=Cloud`.
- Whether any deployment relies on Cloud mode for clients that cannot be put in scope.
- Which handling in A.3 would be preferred if the option is revisited.

## Appendix B: Decision history

### Where should the target be bound?

- **Tried:** Compared adding a separate session-target field passed down to the authenticator
  with checking the chain at each protocol head.
- **Options:**
  - Separate field: one check in the authenticator, but it changes `IClientCredentials` and
    every factory and caller, and a head that forgets to set the field stays unbound.
  - Head-level binding: each head checks the chain against the identity it already holds,
    before credentials are built. No interface change.
- **Decision:** Head-level binding, with a shared helper.
- **Revisit if:** A new protocol head is added, or credentials gain a target field for other
  reasons.

### Which credential identity should a delegated connection carry?

- **Tried:** Considered building the credential as the target and validating the token
  separately.
- **Options:**
  - Target as credential identity: the token audience (the actor's `$edgeHub`) would no longer
    match the credential.
  - Actor's `$edgeHub` as credential identity: the audience check stays as is, and the target
    comes from the bound chain.
- **Decision:** Keep the actor's `$edgeHub` as the credential identity.
- **Revisit if:** The token format changes.

### What relationship should the actor have to the target?

- **Tried:** Reviewed the previous `ValidateAuthChain`, which only checks that the actor appears
  somewhere in the chain, including at the target position.
- **Options:**
  - Actor anywhere in the chain: lets an edgeHub act for its own bare device.
  - Strict ancestor: the actor must appear after the target.
- **Decision:** Strict ancestor. `ValidateAuthChain` is left in place for the HTTP scope and
  registry controllers, which this change does not modify.
- **Revisit if:** A supported scenario needs an edgeHub to act for its own device identity.

### Should delegated requests fall back to the cloud authenticator?

- **Tried:** Traced the `CloudAndScope` fallback. For a delegated credential, IoT Hub validates
  the actor's `$edgeHub` token and never sees the target.
- **Options:**
  - Fall back: an out-of-scope target can still be authenticated, but only the actor's token is
    checked upstream.
  - No fallback: out-of-scope targets and errors are denied.
- **Decision:** No fallback, on authentication, re-authentication, and errors.
- **Revisit if:** IoT Hub gains a way to validate a delegated target upstream.

### Should this change also redesign token persistence?

- **Tried:** Considered recording how each cached token was obtained, so that a token persisted
  before the upgrade could be re-checked.
- **Options:**
  - Redesign now: closes the persisted-token residual risk, but changes the cache format and
    its migration.
  - Defer: keeps this change to authorization binding.
- **Decision:** Defer. Recording where a cached token came from is a separate design.
- **Revisit if:** Persisted tokens from before the upgrade are shown to authorize delegated
  connections after it.

### Should this change fix Cloud mode?

- **Tried:** Traced the Cloud-mode wiring in `CommonModule`. The token authenticator is
  `CloudTokenAuthenticator` directly, so the delegated checks in this change never run.
- **Options:**
  - Add the ancestry check to Cloud mode: needs the scope cache, which Cloud mode replaces with
    an empty one.
  - Remove Cloud mode: closes the gap, but changes supported configuration (Appendix A).
  - Leave it: keeps `AuthenticationMode=Cloud` working as before and records the gap as
    residual risk.
- **Decision:** The owner decided to keep Cloud mode as is ("Keep it"). Removal (Appendix A) and
  adding the ancestry check are rejected for 1.7. Cloud mode is documented as not supported in
  production, and the missing ancestry check is accepted residual risk.
- **Revisit if:** Cloud-mode usage is found in production, or a later release removes or
  changes the mode.

## Appendix C: Reference labels

No reference labels are used.

## Appendix D: Links

Local source paths below refer to the implementation anchor in Status.

- [Auth-chain helpers](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Core/AuthChainHelpers.cs).
- [Scope authenticator](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Core/DeviceScopeAuthenticator.cs).
- [MQTT identity provider](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Mqtt/DeviceIdentityProvider.cs).
- [AMQP CBS node](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Amqp/CbsNode.cs).
- [AMQP X.509 principal](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Amqp/EdgeX509Principal.cs).
- [Cloud token authenticator](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.CloudProxy/authenticators/CloudTokenAuthenticator.cs).
- [Cloud connection provider](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.CloudProxy/CloudConnectionProvider.cs).
- [Authentication mode enum](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Service/AuthenticationMode.cs).
- [Dependency wiring](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Service/modules/CommonModule.cs).
- [Startup configuration](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Service/DependencyManager.cs).
- [edgeHub entry point](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Service/Program.cs).
- [HTTP scope controller](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Http/controllers/DeviceScopeController.cs).
- [HTTP registry controller](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Http/controllers/RegistryController.cs).
- [edgeHub environment variables](EnvironmentVariables.md).
- [Scope authenticator tests](../edge-hub/core/test/Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Test/DeviceScopeTokenAuthenticatorTest.cs).
- Companion ADR [Restrict which certificates edgeHub accepts from downstream devices](downstream-device-certificate-policy-adr.md).
- [Create a gateway hierarchy for IoT Edge devices](https://learn.microsoft.com/en-us/azure/iot-edge/how-to-connect-downstream-iot-edge-device).
