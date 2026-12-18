// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Core.Test
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Storage;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Moq;
    using Xunit;

    public class PersistedTokenCredentialsCacheTest
    {
        [Fact]
        [Unit]
        public async Task RoundtripTokenCredentialsTest()
        {
            // Arrange
            string iothubHostName = "iothub1.azure.net";
            string callerProductInfo = "productInfo";
            string sasToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/device1/modules/moduleId");
            string authChain = "d1;edge1;edge2";
            var identity = Mock.Of<IIdentity>(i => i.Id == "d1");
            var credentials = new TokenCredentials(identity, sasToken, callerProductInfo, Option.None<string>(), Option.Some(authChain), true);

            var dbStoreProvider = new InMemoryDbStoreProvider();
            IStoreProvider storeProvider = new StoreProvider(dbStoreProvider);
            var encryptedStore = new EncryptedStore<string, string>(storeProvider.GetEntityStore<string, string>("tokenCredentials"), new NullEncryptionProvider());
            var tokenCredentialsStore = new PersistedTokenCredentialsCache(encryptedStore);

            // Act
            await tokenCredentialsStore.Add(credentials);
            Option<IClientCredentials> storedCredentials = await tokenCredentialsStore.Get(identity);

            // Assert
            Assert.True(storedCredentials.HasValue);
            var storedTokenCredentials = storedCredentials.OrDefault() as ITokenCredentials;
            Assert.NotNull(storedTokenCredentials);
            Assert.Equal(sasToken, storedTokenCredentials.Token);
            Assert.Equal(credentials.IsUpdatable, storedTokenCredentials.IsUpdatable);
            Assert.Equal(authChain, credentials.AuthChain.OrDefault());
        }

        [Fact]
        [Unit]
        public async Task RoundtripTokenCredentialsWithEncryptionTest()
        {
            // Arrange
            string iothubHostName = "iothub1.azure.net";
            string callerProductInfo = "productInfo";
            string sasToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/device1/modules/moduleId");
            var identity = Mock.Of<IIdentity>(i => i.Id == "d1");
            var credentials = new TokenCredentials(identity, sasToken, callerProductInfo, Option.None<string>(), Option.None<string>(), false);

            var dbStoreProvider = new InMemoryDbStoreProvider();
            IStoreProvider storeProvider = new StoreProvider(dbStoreProvider);
            var encryptedStore = new EncryptedStore<string, string>(storeProvider.GetEntityStore<string, string>("tokenCredentials"), new TestEncryptionProvider());
            var tokenCredentialsStore = new PersistedTokenCredentialsCache(encryptedStore);

            // Act
            await tokenCredentialsStore.Add(credentials);
            Option<IClientCredentials> storedCredentials = await tokenCredentialsStore.Get(identity);

            // Assert
            Assert.True(storedCredentials.HasValue);
            var storedTokenCredentials = storedCredentials.OrDefault() as ITokenCredentials;
            Assert.NotNull(storedTokenCredentials);
            Assert.Equal(sasToken, storedTokenCredentials.Token);
            Assert.Equal(credentials.IsUpdatable, storedTokenCredentials.IsUpdatable);
        }

        [Fact]
        [Unit]
        public async Task RoundtripNonTokenCredentialsTest()
        {
            // Arrange
            string callerProductInfo = "productInfo";
            var identity = Mock.Of<IIdentity>(i => i.Id == "d1");
            var clientCertificate = Util.Test.Common.CertificateHelper.GenerateSelfSignedCert("client cert");
            var clientCertChain = new List<X509Certificate2>();
            var credentials = new X509CertCredentials(identity, callerProductInfo, Option.None<string>(), Option.None<string>(), clientCertificate, clientCertChain);

            var dbStoreProvider = new InMemoryDbStoreProvider();
            IStoreProvider storeProvider = new StoreProvider(dbStoreProvider);
            var encryptedStore = new EncryptedStore<string, string>(storeProvider.GetEntityStore<string, string>("tokenCredentials"), new TestEncryptionProvider());
            var tokenCredentialsStore = new PersistedTokenCredentialsCache(encryptedStore);

            // Act
            await tokenCredentialsStore.Add(credentials);
            Option<IClientCredentials> storedCredentials = await tokenCredentialsStore.Get(identity);

            // Assert
            Assert.False(storedCredentials.HasValue);
        }

        [Fact]
        [Unit]
        public async Task RoundtripTokenCredentialsWithEncryptionBackwardCompatibilityTest()
        {
            // Arrange
            string iothubHostName = "iothub1.azure.net";
            string callerProductInfo = "productInfo";
            string sasToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/device1/modules/moduleId");
            var identity = Mock.Of<IIdentity>(i => i.Id == "d1");
            var credentials = new TokenCredentials(identity, sasToken, callerProductInfo, Option.None<string>(), Option.None<string>(), true);

            var dbStoreProvider = new InMemoryDbStoreProvider();
            IStoreProvider storeProvider = new StoreProvider(dbStoreProvider);
            var encryptedStore = new EncryptedStore<string, string>(storeProvider.GetEntityStore<string, string>("tokenCredentials"), new TestEncryptionProvider());
            var tokenCredentialsStore = new PersistedTokenCredentialsCache(encryptedStore);

            // Act
            await encryptedStore.Put(credentials.Identity.Id, credentials.Token);
            Option<IClientCredentials> storedCredentials = await tokenCredentialsStore.Get(identity);

            // Assert
            Assert.True(storedCredentials.HasValue);
            var storedTokenCredentials = storedCredentials.OrDefault() as ITokenCredentials;
            Assert.NotNull(storedTokenCredentials);
            Assert.Equal(sasToken, storedTokenCredentials.Token);
            Assert.False(storedTokenCredentials.IsUpdatable);
        }

        [Fact]
        [Unit]
        public async Task PersistedV2AndLegacyMigrationRehydrationTest()
        {
            string iothubHostName = "iothub1.azure.net";
            string actorToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/edge1/modules/$edgeHub");
            string leafToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/leaf1");
            var leafIdentity = new DeviceIdentity(iothubHostName, "leaf1");
            var actorIdentity = new ModuleIdentity(iothubHostName, "edge1", Constants.EdgeHubModuleId);

            var storeProvider = new StoreProvider(new InMemoryDbStoreProvider());
            var encryptedStore = new EncryptedStore<string, string>(
                storeProvider.GetEntityStore<string, string>("tokenCredentials"),
                new NullEncryptionProvider());
            var cache = new PersistedTokenCredentialsCache(encryptedStore);

            // V2 delegated record preserves actor principal and verified provenance across rehydration
            await cache.Add(new TokenCredentials(actorIdentity, actorToken, string.Empty, Option.None<string>(), Option.Some("leaf1;edge1"), true));
            var rehydratedV2 = (await cache.Get(leafIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(rehydratedV2);
            Assert.Equal("edge1/$edgeHub", rehydratedV2.Identity.Id);
            Assert.Equal("leaf1;edge1", rehydratedV2.AuthChain.OrDefault());
            Assert.True(rehydratedV2.HasVerifiedProvenance);

            // Legacy v1 delegated record reconstructs actor identity with unverified provenance
            await encryptedStore.Put("leaf1", $"{{\"token\":\"{actorToken}\",\"isUpdatable\":true,\"authChain\":\"leaf1;edge1\"}}");
            var rehydratedLegacyDelegated = (await cache.Get(leafIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(rehydratedLegacyDelegated);
            Assert.Equal("edge1/$edgeHub", rehydratedLegacyDelegated.Identity.Id);
            Assert.Equal("leaf1;edge1", rehydratedLegacyDelegated.AuthChain.OrDefault());
            Assert.False(rehydratedLegacyDelegated.HasVerifiedProvenance);

            // Legacy v1 matching singleton direct record normalizes to chainless direct with unverified provenance
            await encryptedStore.Put("leaf1", $"{{\"token\":\"{leafToken}\",\"isUpdatable\":true,\"authChain\":\"leaf1\"}}");
            var rehydratedLegacySingleton = (await cache.Get(leafIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(rehydratedLegacySingleton);
            Assert.Equal("leaf1", rehydratedLegacySingleton.Identity.Id);
            Assert.False(rehydratedLegacySingleton.AuthChain.HasValue);
            Assert.False(rehydratedLegacySingleton.HasVerifiedProvenance);

            // Legacy mismatched or malformed auth-chain is rejected on load
            await encryptedStore.Put("leaf1", $"{{\"token\":\"{actorToken}\",\"isUpdatable\":true,\"authChain\":\"other;edge1\"}}");
            Assert.False((await cache.Get(leafIdentity)).HasValue);

            await encryptedStore.Put("leaf1", $"{{\"token\":\"{actorToken}\",\"isUpdatable\":true,\"authChain\":\";;\"}}");
            Assert.False((await cache.Get(leafIdentity)).HasValue);

            // Unknown future or invalid schema versions must be rejected
            await encryptedStore.Put("leaf1", $"{{\"token\":\"{leafToken}\",\"isUpdatable\":true,\"authChain\":null,\"schemaVersion\":99,\"credentialIdentityId\":\"leaf1\"}}");
            Assert.False((await cache.Get(leafIdentity)).HasValue);

            await encryptedStore.Put("leaf1", $"{{\"token\":\"{leafToken}\",\"isUpdatable\":true,\"authChain\":null,\"schemaVersion\":0,\"credentialIdentityId\":\"leaf1\"}}");
            Assert.False((await cache.Get(leafIdentity)).HasValue);

            // Bare-device self-delegation must be rejected
            var edgeDeviceIdentity = new DeviceIdentity(iothubHostName, "edge1");
            await encryptedStore.Put("edge1", $"{{\"token\":\"{actorToken}\",\"isUpdatable\":true,\"authChain\":\"edge1;edge1\",\"schemaVersion\":2,\"credentialIdentityId\":\"edge1/$edgeHub\"}}");
            Assert.False((await cache.Get(edgeDeviceIdentity)).HasValue);
        }

        class TestEncryptionProvider : IEncryptionProvider
        {
            public Task<string> DecryptAsync(string encryptedText) => Task.FromResult(Encoding.UTF8.GetString(Convert.FromBase64String(encryptedText)));

            public Task<string> EncryptAsync(string plainText) => Task.FromResult(Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText)));
        }
    }
}
