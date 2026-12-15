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
cached, the module can still lack an authentication chain. Missing-chain recovery
can look up an explicitly identified owner separately, as described below. A later
bulk refresh can still remove identities omitted from its response.

Overlapping module lookups for the same missing owner share recovery state, not
the module requests themselves. One failed lookup does not invalidate another
lookup's valid owner response. Parent insertion remains conditional: it cannot
replace a cached parent or undo a parent update or removal that occurs while
the module lookup is in flight. Cleanup from an older lookup cannot discard
newer recovery state.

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
background retry loop: a later successful identity refresh can retry after the
shared cooldown, including when a previously recovered gateway has been removed
from the cache.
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

## Missing nested gateways in the device scope cache

When nested authentication lacks a usable chain, Edge Hub uses the supplied chain
as device-ID hints and repairs missing ancestors from the nearest usable cached
gateway downward, bootstrapping the local Edge identity if necessary. Each
gateway is retrieved on behalf of its validated parent, using the
existing `getDeviceAndModuleOnBehalfOf` endpoint with no module ID. The HTTP
point-lookup handler also attempts this recovery when the originating gateway's
chain is missing. No HTTP API or environment variable is added.

Gateway IDs, enabled status, Edge capability, scope relationships, and the
resulting cached chains are checked before proceeding. Malformed, cyclic, or
over-depth hints are rejected; hints are limited to six IDs including the local
Edge device. Scope IDs alone are not used to invent missing device IDs or trusted
relationships.

Ancestor recovery fetches only missing identities. Restoring a gateway reconnects
its cached descendants without refreshing them, including targets still in their
normal refresh cooldown.

For a module, the chain can explicitly identify its owner immediately after the
module ID, for example `leaf/m1;leaf;gateway`. That owner may be an Edge or
non-Edge device; intermediate gateways must still be Edge devices. A separate
owner lookup requires the expected device ID, enabled status, and a parent scope
matching the validated gateway. A cached module can regain its chain through an owner-only
lookup without another module request, even during the module's refresh cooldown.
When the module is missing, its lookup's bundled owner is reused; if that response
omits the owner, a separate owner lookup can recover it.

If the target's chain is still unusable after ancestor repair, its normal identity
refresh remains subject to the existing cooldown. Cached owners and gateways,
including disabled ones, are not replaced by recovery, and delayed recovery
responses cannot undo newer updates or removals.

Device recovery serializes lookups per device and reuses cached successes, with
a cooldown per device/parent pair after success, empty results, rejection, or failure.
Cooldown tracking is bounded to 1000 pairs; new pairs are deferred until an
entry expires when that limit is reached. Module-owner recovery and the
local-gateway fallback use this same mechanism. Ordinary target-identity refreshes
retain their existing retry behavior.

A nested leaf that eventually proves out of scope can still require ancestor
lookups first. Successful ancestors are then reused, rather than fetched for
each rejected leaf request. These are logical lookup counts; existing HTTP
forwarding and transport retries still apply.

There is no background recovery loop. Network failures preserve cached
identities; a later request can retry after the cooldown. Valid cached chains
remain usable offline, but identities absent from all reachable caches cannot
be recovered until an upstream source is available. Complete bulk refreshes can
still evict identities. Recovery cannot discover ancestors absent from both
chain hints and the cache.
