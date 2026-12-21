// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Http.Test
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading.Tasks;
    using Microsoft.AspNetCore.Http;
    using Microsoft.AspNetCore.Mvc;
    using Microsoft.Azure.Devices.Edge.Hub.CloudProxy;
    using Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Authenticators;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity.Service;
    using Microsoft.Azure.Devices.Edge.Hub.Http;
    using Microsoft.Azure.Devices.Edge.Hub.Http.Controllers;
    using Microsoft.Azure.Devices.Edge.Storage;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Microsoft.Azure.Devices.Shared;
    using Microsoft.Extensions.Primitives;
    using Microsoft.Net.Http.Headers;
    using Moq;
    using Newtonsoft.Json;
    using Xunit;

    [Unit]
    public class DeviceScopeControllerTest
    {
        // [SuppressMessage("Microsoft.Security", "CS002:SecretInNextLine", Justification="Synthetic symmetric keys used in tests")]
        readonly string primaryKey = "t3LtII3CppvtVqycKp9bo043vCEgWbGBJAzXZNmoBXo=";

        // [SuppressMessage("Microsoft.Security", "CS002:SecretInNextLine", Justification="Synthetic symmetric keys used in tests")]
        readonly string secondaryKey = "kT4ac4PpH5UY0vA1JpLQWOu2yG6qKoqwvzee3j1Z3bA=";

        [Fact]
        public async Task GetDevicesAndModulesInTargetDeviceScope_RoundTripTest()
        {
            // Setup ServiceIdentity results
            string parentEdgeId = "edge1";
            string childEdgeId = "edge2";
            string deviceId = "device1";
            string moduleId = "module1";
            string deviceScope = "deviceScope1";
            string parentScope = "parentScope1";
            string generationId = "generation1";
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(this.primaryKey, this.secondaryKey));
            var resultDeviceIdentity = new ServiceIdentity(deviceId, null, deviceScope, new List<string>() { parentScope }, generationId, Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var resultModuleIdentity = new ServiceIdentity(deviceId, moduleId, null, new List<string>(), generationId, Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var resultIdentities = new List<ServiceIdentity>() { resultDeviceIdentity, resultModuleIdentity };
            var authChainMapping = new Dictionary<string, string>();
            authChainMapping.Add(childEdgeId, "edge2;edge1;edgeroot");
            var controller = MakeController(childEdgeId, resultIdentities, authChainMapping);

            // Act
            var request = new NestedScopeRequest(0, string.Empty, "edge2;edge1");
            await controller.GetDevicesAndModulesInTargetDeviceScopeAsync(parentEdgeId, "$edgeHub", request);

            // Verify EdgeHub result types
            var expectedAuth = new AuthenticationMechanism() { SymmetricKey = new SymmetricKey() { PrimaryKey = this.primaryKey, SecondaryKey = this.secondaryKey } };
            var expectedDeviceIdentities = new List<EdgeHubScopeDevice>() { new EdgeHubScopeDevice(deviceId, generationId, DeviceStatus.Enabled, expectedAuth, new DeviceCapabilities(), deviceScope, new List<string> { parentScope }) };
            var expectedModuleIdentities = new List<EdgeHubScopeModule>() { new EdgeHubScopeModule(moduleId, deviceId, generationId, expectedAuth) };
            var responseExpected = new EdgeHubScopeResultSuccess(expectedDeviceIdentities, expectedModuleIdentities);
            var responseExpectedJson = JsonConvert.SerializeObject(responseExpected);

            var responseActualBytes = GetResponseBodyBytes(controller);
            var responseActualJson = Encoding.UTF8.GetString(responseActualBytes);

            Assert.Equal((int)HttpStatusCode.OK, controller.HttpContext.Response.StatusCode);
            Assert.Equal(responseExpectedJson, responseActualJson);

            // Deserialize JSON back to SDK result types
            var scopeResult = JsonConvert.DeserializeObject<ScopeResult>(responseActualJson);

            // Convert to original ServiceIdentity type
            Assert.Equal(1, (int)scopeResult.Devices.Count());
            Assert.Equal(1, (int)scopeResult.Modules.Count());
            ServiceIdentity device = scopeResult.Devices.First().ToServiceIdentity();
            ServiceIdentity module = scopeResult.Modules.First().ToServiceIdentity();
            Assert.Equal(resultDeviceIdentity, device);
            Assert.Equal(resultModuleIdentity, module);
        }

        [Fact]
        public async Task GetModuleOnBehalfOf()
        {
            // Setup ServiceIdentity results
            string parentEdgeId = "edge1";
            string childEdgeId = "edge2";
            string moduleId = "module1";
            string deviceScope = "deviceScope1";
            string parentScope = "parentScope1";
            string generationId = "generation1";
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(this.primaryKey, this.secondaryKey));
            var resultDeviceIdentity = new ServiceIdentity(childEdgeId, null, deviceScope, new List<string>() { parentScope }, generationId, Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var resultModuleIdentity = new ServiceIdentity(childEdgeId, moduleId, null, new List<string>() { deviceScope }, generationId, Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var resultIdentities = new List<ServiceIdentity>() { resultDeviceIdentity, resultModuleIdentity };
            var authChainMapping = new Dictionary<string, string>();
            string targetId = childEdgeId + "/" + moduleId;
            authChainMapping.Add(targetId, $"{targetId};{childEdgeId};{parentEdgeId};edgeroot");
            authChainMapping.Add(childEdgeId, $"{childEdgeId};{parentEdgeId};edgeroot");
            var controller = MakeController(childEdgeId, resultIdentities, authChainMapping);

            // Act
            var request = new IdentityOnBehalfOfRequest(childEdgeId, moduleId, $"{childEdgeId};{parentEdgeId}");
            await controller.GetDeviceAndModuleOnBehalfOfAsync(parentEdgeId, "$edgeHub", request);

            // Verify EdgeHub result types
            var expectedAuth = new AuthenticationMechanism() { SymmetricKey = new SymmetricKey() { PrimaryKey = this.primaryKey, SecondaryKey = this.secondaryKey } };
            var expectedDeviceIdentities = new List<EdgeHubScopeDevice>() { new EdgeHubScopeDevice(childEdgeId, generationId, DeviceStatus.Enabled, expectedAuth, new DeviceCapabilities(), deviceScope, new List<string> { parentScope }) };
            var expectedModuleIdentities = new List<EdgeHubScopeModule>() { new EdgeHubScopeModule(moduleId, childEdgeId, generationId, expectedAuth) };
            var responseExpected = new EdgeHubScopeResultSuccess(expectedDeviceIdentities, expectedModuleIdentities);
            var responseExpectedJson = JsonConvert.SerializeObject(responseExpected);

            var responseActualBytes = GetResponseBodyBytes(controller);
            var responseActualJson = Encoding.UTF8.GetString(responseActualBytes);

            Assert.Equal((int)HttpStatusCode.OK, controller.HttpContext.Response.StatusCode);
            Assert.Equal(responseExpectedJson, responseActualJson);
        }

        [Fact]
        public async Task GetDeviceOnBehalfOf()
        {
            // Setup ServiceIdentity results
            string parentEdgeId = "edge1";
            string childEdgeId = "edge2";
            string deviceId = "device1";
            string moduleId = "module1";
            string deviceScope = "deviceScope1";
            string parentScope = "parentScope1";
            string generationId = "generation1";
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(this.primaryKey, this.secondaryKey));
            var resultDeviceIdentity = new ServiceIdentity(deviceId, null, deviceScope, new List<string>() { parentScope }, generationId, Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var resultModuleIdentity = new ServiceIdentity(deviceId, moduleId, null, new List<string>() { deviceScope }, generationId, Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var resultIdentities = new List<ServiceIdentity>() { resultDeviceIdentity, resultModuleIdentity };
            var authChainMapping = new Dictionary<string, string>();
            authChainMapping.Add(deviceId, $"{deviceId};{childEdgeId};{parentEdgeId};edgeroot");
            var controller = MakeController(childEdgeId, resultIdentities, authChainMapping);

            // Act
            var request = new IdentityOnBehalfOfRequest(deviceId, null, $"{deviceId};{childEdgeId};{parentEdgeId}");
            await controller.GetDeviceAndModuleOnBehalfOfAsync(parentEdgeId, "$edgeHub", request);

            // Verify EdgeHub result types
            var expectedAuth = new AuthenticationMechanism() { SymmetricKey = new SymmetricKey() { PrimaryKey = this.primaryKey, SecondaryKey = this.secondaryKey } };
            var expectedDeviceIdentities = new List<EdgeHubScopeDevice>() { new EdgeHubScopeDevice(deviceId, generationId, DeviceStatus.Enabled, expectedAuth, new DeviceCapabilities(), deviceScope, new List<string> { parentScope }) };
            var responseExpected = new EdgeHubScopeResultSuccess(expectedDeviceIdentities, new List<EdgeHubScopeModule>());
            var responseExpectedJson = JsonConvert.SerializeObject(responseExpected);

            var responseActualBytes = GetResponseBodyBytes(controller);
            var responseActualJson = Encoding.UTF8.GetString(responseActualBytes);

            Assert.Equal((int)HttpStatusCode.OK, controller.HttpContext.Response.StatusCode);
            Assert.Equal(responseExpectedJson, responseActualJson);
        }

        [Fact]
        public void ValidateChainTest()
        {
            // Correct case
            Assert.True(AuthChainHelpers.ValidateAuthChain("edge1", "leaf1", "leaf1;edge1;edgeRoot"));

            // Unauthorized actor
            Assert.False(AuthChainHelpers.ValidateAuthChain("edge1", "leaf1", "leaf1;edge2;edgeRoot"));

            // Bad target
            Assert.False(AuthChainHelpers.ValidateAuthChain("edge1", "leaf1", "leaf2;edge1;edgeRoot"));

            // Invalid format
            Assert.False(AuthChainHelpers.ValidateAuthChain("edge1", "leaf1", ";"));
        }

        [Theory]
        [InlineData("l4", "l3", "l3;l4;l5", true)]
        [InlineData("l4", "l4", "l4;l5", true)]
        [InlineData("l4", "l2", "l2;l3;l4;l5", true)]
        [InlineData("l3", "l2", "l2;l3;l4;l5", true)]
        [InlineData("l3-2", "l2", "l2;l3;l4;l5", false)]
        [InlineData("l5", "l2", "l2;l3;l4;l5", true)]
        public void ValidateAuthChainForRequestorTest(string actorDeviceId, string targetDeviceId, string authChain, bool expectedResult)
        {
            // Act
            (bool result, string _) = DeviceScopeController.ValidateAuthChainForRequestor(actorDeviceId, targetDeviceId, Option.Maybe(authChain));

            // Verify
            Assert.Equal(expectedResult, result);
        }

        [Theory]
        [InlineData("l4", "$edgeHub", "l3;l4", "l3", "l3;l4;l5", HttpStatusCode.OK)]
        [InlineData("l4", "$edgeHub", "l2;l3;l4", "l2", "l2;l3;l4;l5", HttpStatusCode.OK)]
        [InlineData("l3", "$edgeHub", "l2;l3", "l2", "l2;l3;l4;l5", HttpStatusCode.OK)]
        [InlineData("l3", "$edgeHub", "l4", "l4", "l4;l5", HttpStatusCode.Unauthorized)]
        [InlineData("l3", "$edgeHub", "l4", "l4", "l5", HttpStatusCode.Unauthorized)]
        public async Task HandleDevicesAndModulesInTargetDeviceScopeAsyncTest(
            string actorDeviceId,
            string actorModuleId,
            string authChain,
            string targetDeviceId,
            string authChainToTarget,
            HttpStatusCode expectedStatus)
        {
            // Setup
            var request = new NestedScopeRequest(1, string.Empty, authChain);
            var identitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            identitiesCache.Setup(i => i.GetAuthChain(targetDeviceId)).Returns(Task.FromResult(Option.Some(authChainToTarget)));
            identitiesCache.Setup(i => i.GetServiceIdentity(targetDeviceId)).Returns(Task.FromResult(Option.None<ServiceIdentity>()));
            identitiesCache.Setup(i => i.GetDevicesAndModulesInTargetScopeAsync(targetDeviceId)).Returns(Task.FromResult(new List<ServiceIdentity>() as IList<ServiceIdentity>));

            // Act
            EdgeHubScopeResult result = await DeviceScopeController.HandleDevicesAndModulesInTargetDeviceScopeAsync(actorDeviceId, actorModuleId, request, identitiesCache.Object);

            // Verify
            Assert.Equal(expectedStatus, result.Status);
        }

        [Theory]
        [InlineData("l4", "$edgeHub", "leaf1", null, "l3;l4", "l3", "leaf1;l3;l4;l5", HttpStatusCode.OK)]
        [InlineData("l4", "$edgeHub", "leaf1", "leafmod", "l3;l4", "l3", "leaf1/leafmod;leaf1;l3;l4;l5", HttpStatusCode.OK)]
        [InlineData("l4", "$edgeHub", "leaf1", null, "l4", "l4", "leaf1;l3;l4;l5", HttpStatusCode.OK)]
        [InlineData("l3", "$edgeHub", "leaf1", "leafmod", "l3;l4;l5", "l3", "leaf1/leafmod;leaf1;l3;l4;l5", HttpStatusCode.OK)]
        [InlineData("l3", "$edgeHub", "l4", "mod1", "l3;l4;l5", "l3", "l4/mod1;l4;l5", HttpStatusCode.Unauthorized)]
        [InlineData("l3", "$edgeHub", "l4child", null, "l3;l4", "l3", "l4child;l4", HttpStatusCode.Unauthorized)]
        [InlineData("l3", "$edgeHub", "l4child", null, "l3;l4l;5", "l3", "l4child;l4;l5", HttpStatusCode.Unauthorized)]
        [InlineData("l3", "$edgeHub", "l4", null, "l3;l4", "l3", "l4", HttpStatusCode.Unauthorized)]
        public async Task HandleGetDeviceAndModuleOnBehalfOfAsync(
            string actorDeviceId,
            string actorModuleId,
            string targetDeviceId,
            string targetModuleId,
            string authChain,
            string originatorDeviceId,
            string authChainToTarget,
            HttpStatusCode expectedStatus)
        {
            // Setup
            var request = new IdentityOnBehalfOfRequest(targetDeviceId, targetModuleId, authChain);
            var identitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string targetId = targetDeviceId + (string.IsNullOrWhiteSpace(targetModuleId) ? string.Empty : $"/{targetModuleId}");
            identitiesCache.Setup(i => i.RefreshServiceIdentityOnBehalfOf(targetId, originatorDeviceId)).Returns(Task.CompletedTask);
            var targetServiceIdentity = new ServiceIdentity(targetId, "dummy", Enumerable.Empty<string>(), new ServiceAuthentication(ServiceAuthenticationType.None), ServiceIdentityStatus.Enabled);
            identitiesCache.Setup(i => i.GetServiceIdentity(targetId)).Returns(Task.FromResult(Option.Some(targetServiceIdentity)));
            identitiesCache.Setup(i => i.GetAuthChain(targetId)).Returns(Task.FromResult(Option.Some(authChainToTarget)));

            // Act
            EdgeHubScopeResult edgeHubScopeResult = await DeviceScopeController.HandleGetDeviceAndModuleOnBehalfOfAsync(actorDeviceId, actorModuleId, originatorDeviceId, request, identitiesCache.Object);

            // Verity
            Assert.Equal(expectedStatus, edgeHubScopeResult.Status);
        }

        [Theory]
        [InlineData(true, "a", "$edgeAgent", "a")]
        [InlineData(false, "a", "$edgeAgent", "a")]
        [InlineData(true, "root", "$edgeHub", "root")]
        [InlineData(false, "root", "$edgeHub", "root")]
        [InlineData(true, "a", "$edgeHub", "b")]
        [InlineData(false, "a", "$edgeHub", "b")]
        [InlineData(true, "a", "$edgeHub", "s;b")]
        [InlineData(true, "a", "$edgeHub", "a/$edgeHub;a")]
        public async Task ScopeRequestNotBoundToChildEdgeHubIsRejectedBeforeAuthentication(bool onBehalfOf, string actorDeviceId, string actorModuleId, string authChain)
        {
            NestedScopeFixture fixture = await NestedScopeFixture.CreateAsync();
            var authenticator = new Mock<IHttpRequestAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<string>(), It.IsAny<Option<string>>(), It.IsAny<Option<string>>(), It.IsAny<HttpContext>()))
                .ReturnsAsync(new HttpAuthResult(true, string.Empty));

            (int status, IList<string> _) = await fixture.SendAsync(authenticator.Object, onBehalfOf, actorDeviceId, actorModuleId, authChain, "s", null);

            Assert.NotEqual((int)HttpStatusCode.OK, status);
            authenticator.Verify(a => a.AuthenticateAsync(It.IsAny<string>(), It.IsAny<Option<string>>(), It.IsAny<Option<string>>(), It.IsAny<HttpContext>()), Times.Never);
            Assert.Empty(fixture.UpstreamLookups);
            Assert.Empty(fixture.RemovedIdentities);
        }

        [Theory]
        [InlineData("a", "t", null, false, HttpStatusCode.OK, "t")]
        [InlineData("o;a", "t", null, false, HttpStatusCode.OK, "t")]
        [InlineData("p;o;a", "u", null, false, HttpStatusCode.OK, "u")]
        [InlineData("o;unknown;a", "t", null, false, HttpStatusCode.OK, "t")]
        [InlineData("o;a", "o", "$edgeAgent", false, HttpStatusCode.OK, "o/$edgeAgent,o")]
        [InlineData("o;a", "t", null, true, HttpStatusCode.OK, "t")]
        [InlineData("a", "t", null, true, HttpStatusCode.OK, "t")]
        [InlineData("a", "s", null, false, HttpStatusCode.Unauthorized, "")]
        [InlineData("a", "s", null, true, HttpStatusCode.Unauthorized, "")]
        [InlineData("a", "b", "$edgeHub", false, HttpStatusCode.Unauthorized, "")]
        [InlineData("a", "root", null, false, HttpStatusCode.Unauthorized, "")]
        [InlineData("b;a", "s", null, false, HttpStatusCode.Unauthorized, "")]
        [InlineData("o;a", "a", "$edgeHub", false, HttpStatusCode.Unauthorized, "")]
        [InlineData("p;o;a", "t", null, false, HttpStatusCode.Unauthorized, "")]
        public async Task OnBehalfOfLookupIsLimitedToTheAuthenticatedActorAndOrigin(string authChain, string targetDeviceId, string targetModuleId, bool upstreamOffline, HttpStatusCode expectedStatus, string expectedIds)
        {
            NestedScopeFixture fixture = await NestedScopeFixture.CreateAsync();
            fixture.UpstreamOffline = upstreamOffline;

            (int status, IList<string> ids) = await fixture.SendAsync(true, "a", authChain, targetDeviceId, targetModuleId);

            Assert.Equal((int)expectedStatus, status);
            Assert.Equal(expectedIds, string.Join(",", ids));

            // A denied or offline lookup must not remove identities that other clients depend on.
            Assert.Empty(fixture.RemovedIdentities);
            foreach (string id in fixture.InitiallyCachedIds)
            {
                Assert.True((await fixture.Cache.GetServiceIdentity(id)).HasValue, $"{id} was removed from the identity cache");
            }
        }

        [Theory]
        [InlineData("a", HttpStatusCode.OK, "a,a/$edgeHub,o")]
        [InlineData("o;a", HttpStatusCode.OK, "o,o/$edgeAgent,p,t")]
        [InlineData("n;a", HttpStatusCode.OK, "n")]
        [InlineData("b;a", HttpStatusCode.Unauthorized, "")]
        public async Task ScopeLookupIsLimitedToTheAuthenticatedActor(string authChain, HttpStatusCode expectedStatus, string expectedIds)
        {
            NestedScopeFixture fixture = await NestedScopeFixture.CreateAsync();
            (int status, IList<string> ids) = await fixture.SendAsync(false, "a", authChain, null, null);

            Assert.Equal((int)expectedStatus, status);
            Assert.Equal(expectedIds, string.Join(",", ids.OrderBy(i => i, StringComparer.Ordinal)));
            Assert.Empty(fixture.RemovedIdentities);
        }

        [Fact]
        public async Task TargetMovedIntoOriginScopeIsFoundAfterItsCachedPlacementIsChecked()
        {
            NestedScopeFixture fixture = await NestedScopeFixture.CreateAsync();
            // Upstream moved leaf s from gateway b to gateway o, but this hub still caches it under b.
            fixture.MoveUpstream("s", "oScope");

            (int status, IList<string> ids) = await fixture.SendAsync(true, "a", "o;a", "s", null);

            Assert.Equal((int)HttpStatusCode.OK, status);
            Assert.Equal("s", string.Join(",", ids));
            Assert.Equal("s;o;a;root", (await fixture.Cache.GetAuthChain("s")).OrDefault());
        }

        [Theory]
        [InlineData(true, HttpStatusCode.OK, "l")]
        [InlineData(false, HttpStatusCode.Unauthorized, "")]
        public async Task UncachedOriginIsOnlyLookedUpAfterTheActorIsAuthenticated(bool validActorToken, HttpStatusCode expectedStatus, string expectedIds)
        {
            NestedScopeFixture fixture = await NestedScopeFixture.CreateAsync();
            string token = validActorToken ? null : NestedScopeFixture.GetModuleToken("a", "$edgeHub", NestedScopeFixture.NewKey());

            (int status, IList<string> ids) = await fixture.SendAsync(true, "a", "n;a", "l", null, token);

            Assert.Equal((int)expectedStatus, status);
            Assert.Equal(expectedIds, string.Join(",", ids));
            Assert.Equal(validActorToken, fixture.UpstreamLookups.Any(l => l.Id == "n"));
            Assert.Equal(validActorToken, fixture.UpstreamLookups.Any(l => l.Id == "l"));
        }

        [Fact]
        public async Task ScopeRequestsDoNotReplaceProtocolCredentials()
        {
            NestedScopeFixture fixture = await NestedScopeFixture.CreateAsync();
            // Renewable credentials of the actor's own session, a client it acts for, and a client of another gateway.
            var actorCredentials = new TokenCredentials(new ModuleIdentity(NestedScopeFixture.IotHubHostName, "a", "$edgeHub"), "protocol-token-a", string.Empty, Option.None<string>(), Option.None<string>(), true);
            var delegatedCredentials = new TokenCredentials(new DeviceIdentity(NestedScopeFixture.IotHubHostName, "t"), "protocol-token-t", string.Empty, Option.None<string>(), Option.Some("t;o;a"), true);
            var otherCredentials = new TokenCredentials(new DeviceIdentity(NestedScopeFixture.IotHubHostName, "v"), "protocol-token-v", string.Empty, Option.None<string>(), Option.Some("v;b"), true);
            await fixture.CredentialsCache.Add(actorCredentials);
            await fixture.CredentialsCache.Add(delegatedCredentials);
            await fixture.CredentialsCache.Add(otherCredentials);

            // The fallback authenticator would accept the actor, as an IoT Hub check could.
            fixture.FallbackResult = true;

            Assert.Equal((int)HttpStatusCode.OK, (await fixture.SendAsync(true, "a", "a", "t", null)).Status);
            Assert.Equal((int)HttpStatusCode.OK, (await fixture.SendAsync(true, "a", "o;a", "t", null)).Status);
            Assert.Equal((int)HttpStatusCode.OK, (await fixture.SendAsync(true, "a", "n;a", "l", null)).Status);
            Assert.Equal((int)HttpStatusCode.OK, (await fixture.SendAsync(false, "a", "a", null, null)).Status);
            Assert.Equal((int)HttpStatusCode.Unauthorized, (await fixture.SendAsync(true, "a", "v;a", "t", null)).Status);
            Assert.Equal((int)HttpStatusCode.Unauthorized, (await fixture.SendAsync(false, "a", "v;a", null, null)).Status);

            foreach (TokenCredentials expected in new[] { actorCredentials, delegatedCredentials, otherCredentials })
            {
                var actual = (await fixture.CredentialsCache.Get(expected.Identity)).OrDefault() as ITokenCredentials;
                Assert.NotNull(actual);
                Assert.Equal(expected.Token, actual.Token);
                Assert.Equal(expected.AuthChain, actual.AuthChain);
                Assert.True(actual.IsUpdatable, $"{expected.Identity.Id} lost its renewable credential");
            }
        }

        [Theory]
        [InlineData("o;a", "t", HttpStatusCode.OK, 1)]
        [InlineData("a", "t", HttpStatusCode.Unauthorized, 0)]
        [InlineData("n;a", "l", HttpStatusCode.Unauthorized, 0)]
        public async Task PartialActorModuleCacheKeepsTheCredentialFallbackOfEachRequestType(string authChain, string targetDeviceId, HttpStatusCode expectedStatus, int expectedFallbackCount)
        {
            // The "n;a" row is an open owner decision, not a guarantee: an uncached origin is only
            // looked up after the caller is proven without the delegated fallback, so this case
            // no longer reaches the fallback that the previous code used after an unproven lookup.
            NestedScopeFixture fixture = await NestedScopeFixture.CreateAsync(includeActorModule: false);
            fixture.FallbackResult = true;

            (int status, IList<string> _) = await fixture.SendAsync(true, "a", authChain, targetDeviceId, null);

            Assert.Equal((int)expectedStatus, status);
            Assert.Equal(expectedFallbackCount, fixture.FallbackCount);
            Assert.DoesNotContain(fixture.UpstreamLookups, l => l.Id == "n");
        }

        [Theory]
        [InlineData("a", "t", false, HttpStatusCode.OK)]
        [InlineData("a", "t", true, HttpStatusCode.OK)]
        [InlineData("o;a", "t", false, HttpStatusCode.OK)]
        [InlineData("o;a", "t", true, HttpStatusCode.Unauthorized)]
        [InlineData("n;a", "l", false, HttpStatusCode.OK)]
        [InlineData("n;a", "l", true, HttpStatusCode.Unauthorized)]
        public async Task DelegatedRequestsRequireTheActorModuleKeyWhetherOrNotTheOriginIsCached(string authChain, string targetDeviceId, bool signWithDeviceKey, HttpStatusCode expectedStatus)
        {
            NestedScopeFixture fixture = await NestedScopeFixture.CreateAsync();
            string key = fixture.GetKey(signWithDeviceKey ? "a" : "a/$edgeHub");

            (int status, IList<string> ids) = await fixture.SendAsync(true, "a", authChain, targetDeviceId, null, NestedScopeFixture.GetModuleToken("a", "$edgeHub", key));

            Assert.Equal((int)expectedStatus, status);
            Assert.Equal(expectedStatus == HttpStatusCode.OK ? targetDeviceId : string.Empty, string.Join(",", ids));
            Assert.Empty(fixture.RemovedIdentities);
        }

        [Theory]
        [InlineData(true, " ;a")]
        [InlineData(false, " ;a")]
        [InlineData(true, "o; ;a")]
        [InlineData(false, "o; ;a")]
        public async Task BlankChainElementIsRejectedBeforeAuthentication(bool onBehalfOf, string authChain)
        {
            NestedScopeFixture fixture = await NestedScopeFixture.CreateAsync();
            var authenticator = new Mock<IHttpRequestAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<string>(), It.IsAny<Option<string>>(), It.IsAny<Option<string>>(), It.IsAny<HttpContext>()))
                .ReturnsAsync(new HttpAuthResult(true, string.Empty));

            (int status, IList<string> _) = await fixture.SendAsync(authenticator.Object, onBehalfOf, "a", Constants.EdgeHubModuleId, authChain, "t", null);

            Assert.Equal((int)HttpStatusCode.BadRequest, status);
            authenticator.Verify(a => a.AuthenticateAsync(It.IsAny<string>(), It.IsAny<Option<string>>(), It.IsAny<Option<string>>(), It.IsAny<HttpContext>()), Times.Never);
            Assert.Empty(fixture.UpstreamLookups);
        }

        [Fact]
        public async Task PersistedCredentialsAreOnlyWrittenForTheCallerOrAVerifiedOrigin()
        {
            var store = new Dictionary<string, string>();
            var keyValueStore = new Mock<IKeyValueStore<string, string>>();
            keyValueStore.Setup(s => s.Put(It.IsAny<string>(), It.IsAny<string>()))
                .Callback((string k, string v) => store[k] = v)
                .Returns(Task.CompletedTask);
            keyValueStore.Setup(s => s.Get(It.IsAny<string>()))
                .ReturnsAsync((string k) => store.TryGetValue(k, out string v) ? Option.Some(v) : Option.None<string>());
            var credentialsCache = new PersistedTokenCredentialsCache(keyValueStore.Object);
            NestedScopeFixture fixture = await NestedScopeFixture.CreateAsync(credentialsCache: credentialsCache);

            var actorCredentials = new TokenCredentials(new ModuleIdentity(NestedScopeFixture.IotHubHostName, "a", "$edgeHub"), "protocol-token-a", string.Empty, Option.None<string>(), Option.None<string>(), true);
            var delegatedCredentials = new TokenCredentials(new DeviceIdentity(NestedScopeFixture.IotHubHostName, "t"), "protocol-token-t", string.Empty, Option.None<string>(), Option.Some("t;o;a"), true);
            var otherCredentials = new TokenCredentials(new DeviceIdentity(NestedScopeFixture.IotHubHostName, "v"), "protocol-token-v", string.Empty, Option.None<string>(), Option.Some("v;b"), true);
            await credentialsCache.Add(actorCredentials);
            await credentialsCache.Add(delegatedCredentials);
            await credentialsCache.Add(otherCredentials);
            fixture.FallbackResult = true;

            Assert.Equal((int)HttpStatusCode.OK, (await fixture.SendAsync(true, "a", "a", "t", null)).Status);
            Assert.Equal((int)HttpStatusCode.OK, (await fixture.SendAsync(true, "a", "o;a", "t", null)).Status);
            Assert.Equal((int)HttpStatusCode.OK, (await fixture.SendAsync(true, "a", "n;a", "l", null)).Status);
            Assert.Equal((int)HttpStatusCode.Unauthorized, (await fixture.SendAsync(true, "a", "v;a", "t", null)).Status);
            Assert.Equal((int)HttpStatusCode.Unauthorized, (await fixture.SendAsync(true, "a", "b", "s", null)).Status);

            // Existing behavior kept: the caller's own device slot and the verified origins
            // receive the caller's HTTP credential. No other identity is written.
            Assert.Equal(new[] { "a", "a/$edgeHub", "n", "o", "t", "v" }, store.Keys.OrderBy(k => k, StringComparer.Ordinal));
            foreach (TokenCredentials expected in new[] { actorCredentials, delegatedCredentials, otherCredentials })
            {
                var actual = (await credentialsCache.Get(expected.Identity)).OrDefault() as ITokenCredentials;
                Assert.Equal(expected.Token, actual.Token);
                Assert.True(actual.IsUpdatable, $"{expected.Identity.Id} lost its renewable credential");
            }
        }

        private static DeviceScopeController MakeController(string targetEdgeId, IList<ServiceIdentity> resultIdentities, IDictionary<string, string> authChains)
        {
            var identitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            var edgeHub = new Mock<IEdgeHub>();
            edgeHub.Setup(e => e.GetDeviceScopeIdentitiesCache())
                .Returns(identitiesCache.Object);

            identitiesCache.Setup(c => c.GetDevicesAndModulesInTargetScopeAsync(It.Is<string>(id => id == targetEdgeId)))
                .ReturnsAsync(resultIdentities);

            foreach (KeyValuePair<string, string> entry in authChains)
            {
                identitiesCache.Setup(c => c.GetAuthChain(It.Is<string>(i => i == entry.Key)))
                .ReturnsAsync(Option.Some<string>(entry.Value));
            }

            foreach (ServiceIdentity identity in resultIdentities)
            {
                identitiesCache.Setup(c => c.GetServiceIdentity(It.Is<string>(id => id == identity.Id)))
                .ReturnsAsync(Option.Some(identity));
            }

            var authenticator = new Mock<IHttpRequestAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<string>(), It.IsAny<Option<string>>(), It.IsAny<Option<string>>(), It.IsAny<HttpContext>()))
                .ReturnsAsync(new HttpAuthResult(true, string.Empty));

            var controller = new DeviceScopeController(Task.FromResult(edgeHub.Object), Task.FromResult(authenticator.Object));
            SetupControllerContext(controller);

            return controller;
        }

        private static void SetupControllerContext(Controller controller)
        {
            var httpContext = new DefaultHttpContext();
            var httpResponse = new DefaultHttpResponse(httpContext);
            httpResponse.Body = new MemoryStream();
            var controllerContext = new ControllerContext();
            controllerContext.HttpContext = httpContext;
            controller.ControllerContext = controllerContext;
        }

        private static byte[] GetResponseBodyBytes(Controller controller)
        {
            return (controller.HttpContext.Response.Body as MemoryStream).ToArray();
        }

        // A receiving hub "root" with a real identity cache, real scoped token authentication and
        // a fake upstream that only returns identities within the scope of the requested gateway.
        //   root -> a (a/$edgeHub) -> o (o/$edgeAgent) -> t, p -> u
        //   root -> b (b/$edgeHub) -> s
        //   Known only upstream: a -> n -> l
        sealed class NestedScopeFixture
        {
            public const string IotHubHostName = "testhub.azure-devices.net";

            readonly Dictionary<string, ServiceIdentity> upstream = new Dictionary<string, ServiceIdentity>();
            readonly List<ServiceIdentity> bulk = new List<ServiceIdentity>();
            readonly Dictionary<string, string> keys = new Dictionary<string, string>();
            readonly Mock<IEdgeHub> edgeHub = new Mock<IEdgeHub>();

            DeviceScopeIdentitiesCache cache;
            IHttpRequestAuthenticator httpAuthenticator;

            NestedScopeFixture(ICredentialsCache credentialsCache)
            {
                this.CredentialsCache = credentialsCache;
            }

            public IDeviceScopeIdentitiesCache Cache => this.cache;

            public ICredentialsCache CredentialsCache { get; }

            public List<(string Id, string OnBehalfOf)> UpstreamLookups { get; } = new List<(string Id, string OnBehalfOf)>();

            public List<string> RemovedIdentities { get; } = new List<string>();

            public IList<string> InitiallyCachedIds { get; private set; }

            public bool UpstreamOffline { get; set; }

            public bool FallbackResult { get; set; }

            public int FallbackCount { get; private set; }

            public static async Task<NestedScopeFixture> CreateAsync(bool includeActorModule = true, ICredentialsCache credentialsCache = null)
            {
                var fixture = new NestedScopeFixture(credentialsCache ?? new NestedCredentialsCache(new NullCredentialsCache()));
                fixture.AddEdge("root", "rootScope", null, true);
                fixture.AddEdge("a", "aScope", "rootScope", true);
                fixture.AddModule("a", "$edgeHub", includeActorModule);
                fixture.AddEdge("b", "bScope", "rootScope", true);
                fixture.AddModule("b", "$edgeHub", true);
                fixture.AddEdge("o", "oScope", "aScope", true);
                fixture.AddModule("o", "$edgeAgent", true);
                fixture.AddLeaf("t", "oScope", true);
                fixture.AddEdge("p", "pScope", "oScope", true);
                fixture.AddLeaf("u", "pScope", true);
                fixture.AddLeaf("s", "bScope", true);
                fixture.AddEdge("n", "nScope", "aScope", false);
                fixture.AddLeaf("l", "nScope", false);
                await fixture.InitializeAsync();
                return fixture;
            }

            public string GetKey(string id) => this.keys[id];

            public static string NewKey() => Convert.ToBase64String(Guid.NewGuid().ToByteArray());

            public static string GetModuleToken(string deviceId, string moduleId, string key)
            {
                string audience = WebUtility.UrlEncode($"{IotHubHostName}/devices/{deviceId}/modules/{moduleId}");
                string expiresOn = SasTokenHelper.BuildExpiresOn(DateTime.UtcNow, TimeSpan.FromHours(1));
                using (var algorithm = new HMACSHA256(Convert.FromBase64String(key)))
                {
                    string signature = Convert.ToBase64String(algorithm.ComputeHash(Encoding.UTF8.GetBytes(audience + "\n" + expiresOn)));
                    return SasTokenHelper.BuildSasToken(audience, signature, expiresOn);
                }
            }

            public void MoveUpstream(string leafId, string parentScope)
            {
                ServiceIdentity leaf = this.upstream[leafId];
                this.upstream[leafId] = new ServiceIdentity(leafId, null, parentScope, new List<string> { parentScope }, "gen2", Enumerable.Empty<string>(), leaf.Authentication, ServiceIdentityStatus.Enabled);
            }

            public Task<(int Status, IList<string> Ids)> SendAsync(bool onBehalfOf, string actorDeviceId, string authChain, string targetDeviceId, string targetModuleId, string token = null) =>
                this.SendAsync(this.httpAuthenticator, onBehalfOf, actorDeviceId, Constants.EdgeHubModuleId, authChain, targetDeviceId, targetModuleId, token);

            public async Task<(int Status, IList<string> Ids)> SendAsync(IHttpRequestAuthenticator authenticator, bool onBehalfOf, string actorDeviceId, string actorModuleId, string authChain, string targetDeviceId, string targetModuleId, string token = null)
            {
                var controller = new DeviceScopeController(Task.FromResult(this.edgeHub.Object), Task.FromResult(authenticator));
                SetupControllerContext(controller);
                string actorKey = this.keys.TryGetValue($"{actorDeviceId}/{actorModuleId}", out string key) ? key : NewKey();
                controller.HttpContext.Request.Headers.Append(HeaderNames.Authorization, new StringValues(token ?? GetModuleToken(actorDeviceId, actorModuleId, actorKey)));

                if (onBehalfOf)
                {
                    await controller.GetDeviceAndModuleOnBehalfOfAsync(actorDeviceId, actorModuleId, new IdentityOnBehalfOfRequest(targetDeviceId, targetModuleId, authChain));
                }
                else
                {
                    await controller.GetDevicesAndModulesInTargetDeviceScopeAsync(actorDeviceId, actorModuleId, new NestedScopeRequest(0, string.Empty, authChain));
                }

                int status = controller.HttpContext.Response.StatusCode;
                var ids = new List<string>();
                if (status == (int)HttpStatusCode.OK)
                {
                    var result = JsonConvert.DeserializeObject<ScopeResult>(Encoding.UTF8.GetString(GetResponseBodyBytes(controller)));
                    ids.AddRange(result.Modules.Select(m => $"{m.DeviceId}/{m.Id}"));
                    ids.AddRange(result.Devices.Select(d => d.Id));
                }

                return (status, ids);
            }

            async Task InitializeAsync()
            {
                var serviceProxy = new Mock<IServiceProxy>();
                serviceProxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(() => new BulkIterator(this.bulk.ToList()));
                serviceProxy.Setup(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>()))
                    .Returns((string id, string onBehalfOf) => this.LookupAsync(id, onBehalfOf));
                serviceProxy.Setup(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                    .Returns(async (string deviceId, string moduleId, string onBehalfOf) =>
                    {
                        Option<ServiceIdentity> module = await this.LookupAsync($"{deviceId}/{moduleId}", onBehalfOf);
                        return (module, module.Map(_ => this.upstream[deviceId]));
                    });

                this.cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("root"), serviceProxy.Object, new NullKeyValueStore<string, string>(), TimeSpan.FromHours(1), TimeSpan.Zero);
                await this.cache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));
                this.cache.ServiceIdentityRemoved += (_, id) => this.RemovedIdentities.Add(id);
                this.InitiallyCachedIds = await this.cache.GetAllIds();

                var fallback = new Mock<IAuthenticator>();
                fallback.Setup(f => f.AuthenticateAsync(It.IsAny<IClientCredentials>()))
                    .ReturnsAsync(() =>
                    {
                        this.FallbackCount++;
                        return this.FallbackResult;
                    });
                var tokenAuthenticator = new DeviceScopeTokenAuthenticator(this.cache, IotHubHostName, "edgehub", fallback.Object, true, true, true);
                var authenticator = new Authenticator(tokenAuthenticator, Mock.Of<IAuthenticator>(), this.CredentialsCache);
                this.httpAuthenticator = new HttpRequestAuthenticator(authenticator, new ClientCredentialsFactory(new IdentityProvider(IotHubHostName)), IotHubHostName, Mock.Of<IHttpProxiedCertificateExtractor>());

                this.edgeHub.Setup(e => e.GetEdgeDeviceId()).Returns("root");
                this.edgeHub.Setup(e => e.GetDeviceScopeIdentitiesCache()).Returns(this.cache);
            }

            async Task<Option<ServiceIdentity>> LookupAsync(string id, string onBehalfOf)
            {
                await Task.Yield();
                this.UpstreamLookups.Add((id, onBehalfOf));
                if (this.UpstreamOffline)
                {
                    throw new TimeoutException("Upstream is unreachable");
                }

                // Like the upstream API, deny identities outside the scope of the requested gateway.
                for (Option<ServiceIdentity> current = this.GetUpstream(id); current.HasValue; current = this.GetUpstreamParent(current.OrDefault()))
                {
                    if (current.OrDefault().Id == onBehalfOf)
                    {
                        return this.GetUpstream(id);
                    }
                }

                throw new DeviceInvalidStateException("Device not in scope");
            }

            Option<ServiceIdentity> GetUpstream(string id) => this.upstream.TryGetValue(id, out ServiceIdentity identity) ? Option.Some(identity) : Option.None<ServiceIdentity>();

            Option<ServiceIdentity> GetUpstreamParent(ServiceIdentity identity) =>
                identity.IsModule
                    ? this.GetUpstream(identity.DeviceId)
                    : Option.Maybe(this.upstream.Values.FirstOrDefault(p => p.IsEdgeDevice && p.DeviceScope.HasValue && identity.ParentScopes.Contains(p.DeviceScope.OrDefault())));

            void AddEdge(string id, string scope, string parentScope, bool cached) =>
                this.Add(id, null, scope, parentScope == null ? new List<string>() : new List<string> { parentScope }, new[] { Constants.IotEdgeIdentityCapability }, cached);

            void AddLeaf(string id, string parentScope, bool cached) =>
                this.Add(id, null, parentScope, new List<string> { parentScope }, Enumerable.Empty<string>(), cached);

            void AddModule(string deviceId, string moduleId, bool known) =>
                this.Add(deviceId, moduleId, null, new List<string>(), Enumerable.Empty<string>(), known);

            void Add(string deviceId, string moduleId, string scope, IList<string> parentScopes, IEnumerable<string> capabilities, bool cached)
            {
                string key = NewKey();
                var identity = new ServiceIdentity(deviceId, moduleId, scope, parentScopes, "gen1", capabilities, new ServiceAuthentication(new SymmetricKeyAuthentication(key, NewKey())), ServiceIdentityStatus.Enabled);
                this.keys[identity.Id] = key;

                // A missing actor module is absent both here and upstream, the remaining ones are only cold.
                if (cached)
                {
                    this.bulk.Add(identity);
                    this.upstream[identity.Id] = identity;
                }
                else if (moduleId == null)
                {
                    this.upstream[identity.Id] = identity;
                }
            }
        }

        sealed class BulkIterator : IServiceIdentitiesIterator
        {
            readonly IList<ServiceIdentity> identities;

            public BulkIterator(IList<ServiceIdentity> identities)
            {
                this.identities = identities;
            }

            public bool HasNext { get; private set; } = true;

            public Task<IEnumerable<ServiceIdentity>> GetNext()
            {
                this.HasNext = false;
                return Task.FromResult(this.identities.AsEnumerable());
            }
        }
    }
}
