# Device scope identities cache

For configuration settings, see [Environment variables](EnvironmentVariables.md).

## Module identities in the device scope cache

When an individual module lookup returns both the module and its matching parent
device, Edge Hub caches the parent before the module if the parent is not already
cached, so the authentication hierarchy can build the module's upstream
authentication chain. This uses the same response, without a separate owner
lookup or a refresh interval change. Existing parents are left to device and bulk
refreshes to update.

A missing parent is not inferred: if the response omits it and it is not already
cached, the module can still lack an authentication chain. A later bulk refresh
can still remove identities omitted from its response. For the local gateway,
the parent existence check and insertion run under the same per-identity lock,
and a version guard rejects responses after a concurrent gateway update or
removal. For other parents, the existence check and insertion are not atomic,
so a concurrent update can still be overwritten or a removed parent reinserted.
This is a partial mitigation, not a guarantee against all stale responses.

## Local gateway recovery after individual identity lookups

After a successful individual lookup of an enabled device or module, Edge Hub
can recover its own missing gateway identity if the refreshed identity still
lacks an authentication chain. This includes child Edge devices, their
`$edgeHub` modules, and modules on non-Edge leaf devices. With
nested support enabled, this uses `getDeviceAndModuleOnBehalfOf` without a module
ID, acting on behalf of the current Edge device. The gateway is cached only when
its ID matches the local Edge device, it is enabled, it has the IoT Edge
capability, and its `deviceScope` is present.

The self-lookup does not require the gateway's scope to match the refreshed
identity's immediate parent scope: that identity can be a module or nested
descendant. The hierarchy still builds chains only through known parent/scope
relationships. Recovering the local gateway does not authorize an unrelated
identity or supply missing intermediate ancestors.

This fallback does not replace a cached gateway or overwrite a gateway update
or removal that occurs while the lookup is in flight. Concurrent identity refreshes
share the parent lookup, and successful, empty, rejected, and failed lookups all
use the configured identity refresh cooldown before another recovery attempt.
If recovery fails, the refreshed identity remains cached, but no authentication
chain is synthesized.

No gateway recovery lookup is made when the identity lookup fails or returns no
identity, the identity is disabled or is the local gateway itself, the gateway
is already cached, or the identity already has an authentication chain. After
successful recovery, other identities reuse the cached gateway. There is no
background retry loop: a later successful identity refresh can retry after the shared
cooldown, or recover a gateway that was subsequently removed from the cache.
The existing lookup behavior for unknown or out-of-scope targets is unchanged.
These counts refer to logical lookups; existing transport retries still apply.

This fallback does not discover missing intermediate gateways from scope IDs or bypass the
authorization chain required to query other devices in a nested hierarchy.
Periodic bulk refreshes can still remove identities omitted from their results.

## Incomplete bulk refreshes and module reattachment

Bulk refreshes skip removals if a response is null, identity processing fails,
or the fully enumerated scope omits the local Edge identity. Successful
additions and updates are retained; this is not a transactional refresh. A
partial response that includes the local Edge identity can still omit valid
identities and cause their removal. An incomplete initial scope retains the
existing initialization retry behavior.

When any device owner is inserted, its cached modules are reattached, whether
or not the owner is an Edge device. Child-device attachment remains Edge-only.
