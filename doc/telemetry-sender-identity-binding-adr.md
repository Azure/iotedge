# ADR: Bind the telemetry sender to the connection's identity

## Status

Proposed

- Owner and decider: @yophilav for the change; acceptance and repository-maintainer approval pending.
- Proposed: 2026-12-30.
- Target release: IoT Edge 1.7 only. No backport to 1.6 or 1.5.
- Review: in the pull request that adds this ADR. Not merged.
- Implementation anchor: the commit "Bind telemetry sender to the authenticated connection
  identity" in the same pull request.
- Validation: the unit tests for this change have not been built or run. See
  [Validation status](#validation-status).

## Context

edgeHub records the sender of every telemetry message in two system properties,
`connectionDeviceId` and `connectionModuleId`. They decide:

- the message source used by routing (`RoutingMessageConverter.GetMessageSource`): a module
  output such as `FROM /messages/modules/<module>/outputs/<output>`, or device telemetry;
- the identity whose cloud connection forwards the message to IoT Hub
  (`CloudEndpoint.GetIdentity`);
- the `$connectionDeviceId` and `$connectionModuleId` values that route queries, IoT Hub, and
  downstream consumers see;
- whether the message counts as internal or downstream (`RoutingEdgeHub.AddEdgeSystemProperties`).

On AMQP, `EventsLinkHandler` already sets both properties from the identity of the link. On
MQTT, before 1.7, `ProtocolGatewayMessageConverter` set them from the device and module IDs
in the publish topic. edgeHub did not compare the topic with the identity the client had
authenticated as. A connected client could therefore publish on another device's or module's
topic, and edgeHub would route and forward the message as if that identity had sent it.

## Background and Motivation

Operators and solution builders need:

- The sender of a message to be the identity that authenticated the connection, so routes,
  IoT Hub, and downstream consumers can rely on it.
- Supported clients, which publish on their own topics, to keep working unchanged.
- Nested deployments, where a child edgeHub forwards telemetry on behalf of its devices and
  modules, to keep each message attributed to the device or module it came from.

## Goals & Non-Goals

### Goals

- DO: Set `connectionDeviceId` and `connectionModuleId` from the connection's authenticated
  identity for every telemetry message, whatever the topic or address says.
- DO: Apply this centrally in `DeviceMessageHandler` for single and batch messages, so every
  protocol head is covered, and also in the MQTT head before the message is processed.
- DO: For a device identity, remove any `connectionModuleId`.
- DO: Reject telemetry from an identity that is neither a device nor a module, instead of
  forwarding it without a sender.
- DONE WHEN: No telemetry message leaves `DeviceMessageHandler` with a sender other than the
  connection's identity, and supported clients see no change.

### Non-Goals

- DON'T: Change reported properties. They already carry the sender from the connection
  identity in separate internal properties.
- DON'T: Reject a publish whose topic names another identity. The message is attributed to the
  connection's identity instead.
- DON'T: Change topic parsing, output names, or user properties.
- DON'T: Change how on-behalf-of connections are authenticated. That is a separate 1.7 change
  (see [Links](#appendix-d-links)).

## Terminology

| Term | Definition |
| ---- | ---------- |
| Sender properties | The `connectionDeviceId` and `connectionModuleId` system properties. On the wire they are `$.cdid` and `$.cmid`, and in IoT Hub `iothub-connection-device-id` and `iothub-connection-module-id`. |
| Connection identity | The device or module identity the connection authenticated as. For an on-behalf-of connection it is the target, not the acting edgeHub. |
| Protocol head | The MQTT or AMQP front end that accepts client connections. |
| Telemetry topic | The MQTT publish topic `devices/<device>/messages/events/...` or `devices/<device>/modules/<module>/messages/events/...`. |

## High-Level Architecture

```mermaid
flowchart TB
    mqtt["MQTT publish"] --> conv["Topic converter fills sender from topic"]
    conv --> mbind["MQTT head sets sender from connection identity"]
    amqp["AMQP events link"] --> abind["Link sets sender from link identity"]
    mbind --> dmh["DeviceMessageHandler sets sender from connection identity"]
    abind --> dmh
    dmh --> route["Routing: message source and route queries"]
    route --> cloud["Cloud endpoint: forwarded on the sender's cloud connection"]
    route --> mod["Module inputs"]
```

## Detailed design

### Central binding

`DeviceMessageHandler.ProcessDeviceMessageAsync` and `ProcessDeviceMessageBatchAsync` call
`BindSenderToIdentity` for every message before the model ID is added and before the message
reaches `IEdgeHub`:

| # | Connection identity | `connectionDeviceId` | `connectionModuleId` |
| ---- | ---- | ---- | ---- |
| 1 | Module | The module's device ID | The module ID |
| 2 | Device | The device ID | Removed |
| 3 | Any other type | — | — (throws `InvalidOperationException`) |

The batch path materializes the messages once, so the same list is bound, given a model ID,
and handed to `IEdgeHub`.

### MQTT head

`MessagingServiceClient.SendAsync` applies the same rule to the converted message before it
calls the device listener. The converter still parses the topic, so a topic that names a
module still yields an output name and properties, but the sender always comes from the
connection. An unsupported identity type throws, and the existing error handling drops the
message. This duplicates the central binding on purpose, so the MQTT head never passes on a
topic-derived sender.

### On-behalf-of connections

For a nested child edge, the parent sees one connection per target device or module, and the
connection identity is the target. Telemetry is therefore attributed to the leaf or module it
came from, as before, not to the acting edgeHub.

### Code changes

- `DeviceMessageHandler`: `BindSenderToIdentity` for single and batch telemetry.
- `MessagingServiceClient`: sender binding in the MQTT head.
- Tests in `DeviceMessageHandlerTest` (single, batch, and unsupported identity) and
  `MessagingServiceClientTest` (topic for another device or module, unsupported identity, and
  nested on-behalf-of targets).

## Compatibility

### What keeps working

- Devices and modules that publish on their own telemetry topics, which is what the Azure IoT
  device SDKs do.
- Module outputs: the output name still comes from the message, and the module ID is the
  connection's.
- AMQP clients. The AMQP link already set the sender from the link identity.
- Nested deployments: on-behalf-of telemetry is attributed to the target device or module.
- Reported properties, direct methods, twin operations, and C2D messages.

### What breaks

- A client that publishes on a topic for another device or module. The message is now
  attributed to the client's own identity, so it may match different routes and is forwarded
  on the client's own cloud connection.
- A module that publishes on the device telemetry topic (`devices/<device>/messages/events`).
  It is now attributed to the module, so routes that match only device telemetry, for example
  `WHERE NOT IS_DEFINED($connectionModuleId)`, no longer match it.
- A device that publishes on a module topic. It is now attributed to the device, so it is no
  longer treated as that module's output.

Supported SDKs don't publish on such topics. Whether any custom MQTT client does is unknown.

### Why this balance

- Overwriting instead of rejecting keeps the connection up for clients that use a nonstandard
  topic by mistake, and still removes the ability to claim another sender.
- Binding centrally covers every head, including any added later. Binding in the MQTT head as
  well keeps the topic-derived sender from reaching the listener at all.
- Leaving reported properties alone avoids touching a path that was already bound.

## Security & authentication

- The sender of every telemetry message is the authenticated connection identity.
- Routing, the cloud endpoint, and IoT Hub can rely on the sender properties.

### Residual risk

- **Connection authentication is trusted.** If a connection authenticates as the wrong
  identity, its messages carry that identity. Delegated authentication is tightened by a
  separate 1.7 change.
- **No mismatch signal.** edgeHub does not log when a topic names a different sender. An
  operator can't see from edgeHub logs that a client relied on the old behavior.

## Validation status

The repository targets `net10.0` (`netcoreappVersion.props`).

| # | Item | Environment | Result |
| ---- | ---- | ---- | ---- |
| 1 | Source review of the MQTT and AMQP telemetry paths, routing, and the cloud endpoint | Windows authoring machine | Done. The findings are recorded in this ADR. |
| 2 | New tests in `DeviceMessageHandlerTest` and `MessagingServiceClientTest` | — | Not built or run |
| 3 | Release build with StyleCop | — | Not run |
| 4 | End-to-end and nested tests | — | Not run |

The authoring machine has the .NET host but no SDK, so it cannot build the repository.

## Open questions

- Do the changed projects build in Release and pass their unit tests? To close this, run at
  this pull request's head on a host with the .NET 10 SDK:

  ```bash
  dotnet test edge-hub/core/test/Microsoft.Azure.Devices.Edge.Hub.Core.Test --filter "FullyQualifiedName~DeviceMessageHandlerTest"
  dotnet test edge-hub/core/test/Microsoft.Azure.Devices.Edge.Hub.Mqtt.Test --filter "FullyQualifiedName~MessagingServiceClientTest"
  dotnet test --configuration Release --filter "Category=Unit"
  ```

- Do real deployments keep working? To close this, run the end-to-end tests, including
  nested, with MQTT and AMQP clients and module-to-module routes.
- Should edgeHub log when a topic names a different sender? This would help operators find
  affected clients. Not part of this change.
- How many custom MQTT clients publish on another identity's topic? Unknown.

## Appendix A: Customer migration

This appendix is self-contained.

### A.1 Find affected clients

1. In custom MQTT client code, find the publish topics. A client authenticated as device
   `<d>` should publish on `devices/<d>/messages/events/...`. A module `<d>/<m>` should publish
   on `devices/<d>/modules/<m>/messages/events/...`. Clients built on the Azure IoT device
   SDKs already do.
2. Before upgrading, compare the sender IoT Hub records for messages that pass through edgeHub
   (`iothub-connection-device-id` and `iothub-connection-module-id`) with the identity each
   client connects as. Any difference marks an affected client.
3. In the edgeHub routes, look for conditions on `$connectionDeviceId` or
   `$connectionModuleId`, and for routes that rely on a module's messages being treated as
   device telemetry.

### A.2 Choose a mitigation

| # | Situation | Mitigation |
| ---- | ---- | ---- |
| 1 | A client publishes on another identity's topic | Publish on its own topic. If messages must appear as another identity, that identity must connect itself. |
| 2 | A module publishes on the device telemetry topic | Publish on the module's topic with an output name, and route `FROM /messages/modules/<m>/outputs/<output>`. |
| 3 | A route depends on the old attribution | Update the route condition to the sender that now appears. |

### A.3 Verify

1. Upgrade one test device that runs your real deployment.
2. Send telemetry from each client and confirm in IoT Hub that the sender properties match the
   client's identity.
3. Confirm that module-to-module routes and upstream routes still deliver, for example with
   edgeHub's routing metrics or the receiving module's logs.
4. For nested deployments, confirm that telemetry from a device under a child edge reaches IoT
   Hub with that device as the sender.

### A.4 Roll out

Upgrade the test device first, clear any differences, then upgrade the fleet in stages.

## Appendix B: Decision history

### Overwrite or reject a mismatched topic?

- **Tried:** Reviewed how the topic reaches the sender properties. The converter fills them
  before any identity is available to it.
- **Options:**
  - Reject the publish: a clear signal, but a client using a nonstandard topic loses data.
  - Overwrite the sender: no data loss, and the sender can't be claimed.
- **Decision:** Overwrite.
- **Revisit if:** Operators need a signal for mismatched topics. A log could be added without
  changing the decision.

### Where should the binding live?

- **Tried:** Compared binding only in the MQTT head with binding in `DeviceMessageHandler`.
- **Options:**
  - MQTT head only: fixes the known path, but a future head could repeat the problem.
  - `DeviceMessageHandler` only: covers every head, but the MQTT head would still pass a
    topic-derived sender to the listener.
  - Both.
- **Decision:** Both.
- **Revisit if:** The MQTT head stops filling the sender from the topic.

### Should reported properties change too?

- **Tried:** Read the reported-properties path in `DeviceMessageHandler`. It already sets
  internal sender properties from the connection identity.
- **Decision:** No change.

## Appendix C: Reference labels

No reference labels are used.

## Appendix D: Links

Local source paths below refer to the implementation anchor in Status.

- [Device message handler](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Core/device/DeviceMessageHandler.cs).
- [MQTT messaging client](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Mqtt/MessagingServiceClient.cs).
- [MQTT topic converter](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Mqtt/ProtocolGatewayMessageConverter.cs).
- [AMQP events link](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Amqp/linkhandlers/EventsLinkHandler.cs).
- [Routing message source](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Core/routing/RoutingMessageConverter.cs).
- [Cloud endpoint](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Core/routing/CloudEndpoint.cs).
- [System properties](../edge-hub/core/src/Microsoft.Azure.Devices.Edge.Hub.Core/SystemProperties.cs).
- [Device message handler tests](../edge-hub/core/test/Microsoft.Azure.Devices.Edge.Hub.Core.Test/DeviceMessageHandlerTest.cs).
- [MQTT messaging client tests](../edge-hub/core/test/Microsoft.Azure.Devices.Edge.Hub.Mqtt.Test/MessagingServiceClientTest.cs).
- Companion ADR on on-behalf-of authentication, `doc/on-behalf-of-auth-chain-binding-adr.md`. It is in a separate change and not in this tree.
- [Declare routes in IoT Edge](https://learn.microsoft.com/en-us/azure/iot-edge/module-composition#declare-routes).
- [Communicate with an IoT hub using the MQTT protocol](https://learn.microsoft.com/en-us/azure/iot/iot-mqtt-connect-to-iot-hub).
