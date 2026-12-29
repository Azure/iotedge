// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Core.Test
{
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Storage;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Moq;
    using Xunit;

    [Unit]
    public class NestedCredentialsCacheTest
    {
        [Fact]
        public async Task RoundtripTest()
        {
            // Arrange
            var underlyingCredentialsCache = new NullCredentialsCache();
            var credentialsCache = new NestedCredentialsCache(underlyingCredentialsCache);
            var identity1 = Mock.Of<IIdentity>(i => i.Id == "d1");
            var identity2 = Mock.Of<IIdentity>(i => i.Id == "d2/m2");
            var identity3 = Mock.Of<IIdentity>(i => i.Id == "d3");
            var identity4 = Mock.Of<IIdentity>(i => i.Id == "d4");
            var edgeHub = Mock.Of<IIdentity>(i => i.Id == "edge1/$edgeHub");
            var creds1 = Mock.Of<ITokenCredentials>(c => c.Identity == identity1);
            var creds2 = Mock.Of<IClientCredentials>(c => c.Identity == identity2);
            var creds3 = Mock.Of<IClientCredentials>(c => c.Identity == edgeHub && c.AuthChain == Option.Some("d3;edge1"));
            var creds4 = Mock.Of<IClientCredentials>(c => c.Identity == edgeHub && c.AuthChain == Option.Some("d4;edge1"));

            // Act
            await credentialsCache.Add(creds1);
            await credentialsCache.Add(creds2);
            await credentialsCache.Add(creds3);
            await credentialsCache.Add(creds4);

            Option<IClientCredentials> receivedClientCredentials1 = await credentialsCache.Get(identity1);
            Option<IClientCredentials> receivedClientCredentials2 = await credentialsCache.Get(identity2);
            Option<IClientCredentials> receivedClientCredentials3 = await credentialsCache.Get(identity3);
            Option<IClientCredentials> receivedClientCredentials4 = await credentialsCache.Get(identity4);

            // Assert
            Assert.True(receivedClientCredentials1.HasValue);
            Assert.True(receivedClientCredentials2.HasValue);
            Assert.True(receivedClientCredentials3.HasValue);
            Assert.True(receivedClientCredentials4.HasValue);
            Assert.Equal(creds1, receivedClientCredentials1.OrDefault());
            Assert.Equal(creds2, receivedClientCredentials2.OrDefault());
            Assert.Equal(creds3, receivedClientCredentials3.OrDefault());
            Assert.Equal(creds4, receivedClientCredentials4.OrDefault());
        }

        [Fact]
        public async Task GetFromPersistedCacheTest()
        {
            // Arrange
            var identity1 = Mock.Of<IIdentity>(i => i.Id == "d1");
            var identity2 = Mock.Of<IIdentity>(i => i.Id == "d2/m2");
            var identity3 = Mock.Of<IIdentity>(i => i.Id == "d3");
            var identity4 = Mock.Of<IIdentity>(i => i.Id == "d4");
            var edgeHub = Mock.Of<IIdentity>(i => i.Id == "edge1/$edgeHub");
            var creds1 = Mock.Of<ITokenCredentials>(c => c.Identity == identity1);
            var creds2 = Mock.Of<IClientCredentials>(c => c.Identity == identity2);
            var creds3 = Mock.Of<IClientCredentials>(c => c.Identity == edgeHub && c.AuthChain == Option.Some("d3;edge1"));
            var creds4 = Mock.Of<IClientCredentials>(c => c.Identity == edgeHub && c.AuthChain == Option.Some("d4;edge1"));
            var underlyingCredentialsCache = new Mock<ICredentialsCache>();
            underlyingCredentialsCache.Setup(u => u.Get(identity1)).ReturnsAsync(Option.Some((IClientCredentials)creds1));
            underlyingCredentialsCache.Setup(u => u.Get(identity2)).ReturnsAsync(Option.Some(creds2));
            underlyingCredentialsCache.Setup(u => u.Get(identity3)).ReturnsAsync(Option.Some(creds3));
            underlyingCredentialsCache.Setup(u => u.Get(identity4)).ReturnsAsync(Option.Some(creds4));
            var credentialsCache = new NestedCredentialsCache(underlyingCredentialsCache.Object);

            // Act
            Option<IClientCredentials> receivedClientCredentials1_1 = await credentialsCache.Get(identity1);
            Option<IClientCredentials> receivedClientCredentials2_1 = await credentialsCache.Get(identity2);
            Option<IClientCredentials> receivedClientCredentials1_2 = await credentialsCache.Get(identity1);
            Option<IClientCredentials> receivedClientCredentials2_2 = await credentialsCache.Get(identity2);
            Option<IClientCredentials> receivedClientCredentials3 = await credentialsCache.Get(identity3);
            Option<IClientCredentials> receivedClientCredentials4 = await credentialsCache.Get(identity4);

            // Assert
            Assert.True(receivedClientCredentials1_1.HasValue);
            Assert.True(receivedClientCredentials2_1.HasValue);
            Assert.Equal(creds1, receivedClientCredentials1_1.OrDefault());
            Assert.Equal(creds2, receivedClientCredentials2_1.OrDefault());

            Assert.True(receivedClientCredentials1_2.HasValue);
            Assert.True(receivedClientCredentials2_2.HasValue);
            Assert.Equal(creds1, receivedClientCredentials1_2.OrDefault());
            Assert.Equal(creds2, receivedClientCredentials2_2.OrDefault());

            underlyingCredentialsCache.Verify(u => u.Get(identity1), Times.Once);
            underlyingCredentialsCache.Verify(u => u.Get(identity2), Times.Once);

            Assert.True(receivedClientCredentials3.HasValue);
            Assert.True(receivedClientCredentials4.HasValue);
            Assert.Equal(creds3, receivedClientCredentials3.OrDefault());
            Assert.Equal(creds4, receivedClientCredentials4.OrDefault());
        }

        [Fact]
        public async Task OnBehalfOfCredentialsUpdateTest()
        {
            // Arrange
            var underlyingCredentialsCache = new NullCredentialsCache();
            var credentialsCache = new NestedCredentialsCache(underlyingCredentialsCache);
            var identity1 = Mock.Of<IIdentity>(i => i.Id == "d1");
            var identity2 = Mock.Of<IIdentity>(i => i.Id == "d2");
            var edgeHub = Mock.Of<IIdentity>(i => i.Id == "edge1/$edgeHub");
            var creds1 = new TokenCredentials(edgeHub, "edgeHubToken1", "productinfo1", Option.Some("modelId1"), Option.Some("d1;edge1"), true);
            var creds2 = new TokenCredentials(edgeHub, "edgeHubToken1", "productinfo2", Option.Some("modelId2"), Option.Some("d2;edge1"), true);
            var newActorCreds = new TokenCredentials(edgeHub, "edgeHubToken2", "productinfo3", Option.Some("modelId3"), Option.None<string>(), true);

            // Act
            await credentialsCache.Add(creds1);
            await credentialsCache.Add(creds2);
            await credentialsCache.Add(newActorCreds);

            Option<IClientCredentials> receivedClientCredentials1 = await credentialsCache.Get(identity1);
            Option<IClientCredentials> receivedClientCredentials2 = await credentialsCache.Get(identity2);

            // Assert
            Assert.True(receivedClientCredentials1.HasValue);
            Assert.True(receivedClientCredentials2.HasValue);

            var receivedToken1 = receivedClientCredentials1.OrDefault() as ITokenCredentials;
            Assert.Equal(newActorCreds.Identity, receivedToken1.Identity);
            Assert.Equal(newActorCreds.Token, receivedToken1.Token);
            Assert.Equal(creds1.AuthChain, receivedToken1.AuthChain);
            Assert.Equal(creds1.ProductInfo, receivedToken1.ProductInfo);
            Assert.Equal(creds1.ModelId, receivedToken1.ModelId);

            var receivedToken2 = receivedClientCredentials2.OrDefault() as ITokenCredentials;
            Assert.Equal(newActorCreds.Identity, receivedToken2.Identity);
            Assert.Equal(newActorCreds.Token, receivedToken2.Token);
            Assert.Equal(creds2.AuthChain, receivedToken2.AuthChain);
            Assert.Equal(creds2.ProductInfo, receivedToken2.ProductInfo);
            Assert.Equal(creds2.ModelId, receivedToken2.ModelId);
        }

        [Fact]
        public async Task SwitchingToDirectOrNewActorDetachesFormerActorAndPersistsRenewalsTest()
        {
            var storeProvider = new StoreProvider(new InMemoryDbStoreProvider());
            var encryptedStore = new EncryptedStore<string, string>(
                storeProvider.GetEntityStore<string, string>("tokenCredentials"),
                new NullEncryptionProvider());
            var persistedCache = new PersistedTokenCredentialsCache(encryptedStore);
            var nestedCache = new NestedCredentialsCache(persistedCache);

            var leaf1 = new DeviceIdentity("hub.azure-devices.net", "leaf1");
            var leaf2 = new DeviceIdentity("hub.azure-devices.net", "leaf2");
            var actor1 = new ModuleIdentity("hub.azure-devices.net", "edge1", Constants.EdgeHubModuleId);

            await nestedCache.Add(new TokenCredentials(actor1, "actor1-token-v1", string.Empty, Option.None<string>(), Option.Some("leaf1;edge1"), true));
            await nestedCache.Add(new TokenCredentials(actor1, "actor1-token-v1", string.Empty, Option.None<string>(), Option.Some("leaf2;edge1"), true));

            // leaf1 switches to direct credentials; former actor1 must be detached from leaf1
            await nestedCache.Add(new TokenCredentials(leaf1, "leaf1-direct-token", string.Empty, Option.None<string>(), Option.None<string>(), true));

            // actor1 renews its token: must update leaf2 (including persisted store) and MUST NOT overwrite leaf1
            await nestedCache.Add(new TokenCredentials(actor1, "actor1-token-v2", string.Empty, Option.None<string>(), Option.None<string>(), true));

            var cachedLeaf1 = (await nestedCache.Get(leaf1)).OrDefault() as ITokenCredentials;
            Assert.Equal("leaf1", cachedLeaf1.Identity.Id);
            Assert.Equal("leaf1-direct-token", cachedLeaf1.Token);
            Assert.False(cachedLeaf1.AuthChain.HasValue);

            var persistedLeaf2 = (await persistedCache.Get(leaf2)).OrDefault() as ITokenCredentials;
            Assert.NotNull(persistedLeaf2);
            Assert.Equal("edge1/$edgeHub", persistedLeaf2.Identity.Id);
            Assert.Equal("actor1-token-v2", persistedLeaf2.Token);
        }

        [Fact]
        public async Task HttpSingletonPreservesProtocolCredentialsWhileMqttReconnectReplacesAmqpAndDetachesActorTest()
        {
            var storeProvider = new StoreProvider(new InMemoryDbStoreProvider());
            var encryptedStore = new EncryptedStore<string, string>(
                storeProvider.GetEntityStore<string, string>("tokenCredentials"),
                new NullEncryptionProvider());
            var persistedCache = new PersistedTokenCredentialsCache(encryptedStore);
            var nestedCache = new NestedCredentialsCache(persistedCache);

            var leaf1 = new DeviceIdentity("hub.azure-devices.net", "leaf1");
            var actor1 = new ModuleIdentity("hub.azure-devices.net", "edge1", Constants.EdgeHubModuleId);

            await nestedCache.Add(new TokenCredentials(actor1, "amqp-actor-token", string.Empty, Option.None<string>(), Option.None<string>(), true));
            await nestedCache.Add(new TokenCredentials(actor1, "amqp-actor-token", string.Empty, Option.None<string>(), Option.Some("leaf1;edge1"), true));

            // HTTP first-hop singleton (AuthChain = "edge1") must not overwrite edge1/$edgeHub or propagate over leaf1
            await nestedCache.Add(new TokenCredentials(actor1, "http-singleton-token", string.Empty, Option.None<string>(), Option.Some("edge1"), false));

            var actorCached = (await nestedCache.Get(actor1)).OrDefault() as ITokenCredentials;
            Assert.NotNull(actorCached);
            Assert.Equal("amqp-actor-token", actorCached.Token);
            Assert.True(actorCached.IsUpdatable);

            var leafCached = (await nestedCache.Get(leaf1)).OrDefault() as ITokenCredentials;
            Assert.NotNull(leafCached);
            Assert.Equal("amqp-actor-token", leafCached.Token);
            Assert.True(leafCached.IsUpdatable);

            // Legitimate direct MQTT reconnect (IsUpdatable == false) must replace the previous AMQP delegated
            // credential for leaf1 and detach former actor1 so later actor1 renewals do not overwrite leaf1.
            await nestedCache.Add(new TokenCredentials(leaf1, "mqtt-direct-token", string.Empty, Option.None<string>(), Option.None<string>(), false));
            await nestedCache.Add(new TokenCredentials(actor1, "amqp-actor-token-v2", string.Empty, Option.None<string>(), Option.None<string>(), true));

            var leafAfterMqtt = (await nestedCache.Get(leaf1)).OrDefault() as ITokenCredentials;
            Assert.NotNull(leafAfterMqtt);
            Assert.Equal("leaf1", leafAfterMqtt.Identity.Id);
            Assert.Equal("mqtt-direct-token", leafAfterMqtt.Token);
            Assert.False(leafAfterMqtt.IsUpdatable);
            Assert.False(leafAfterMqtt.AuthChain.HasValue);
        }
    }
}
