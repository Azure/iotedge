// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Test
{
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Client.Exceptions;
    using Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Authenticators;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Cloud;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Storage;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Moq;
    using Xunit;

    public class TokenCacheAuthenticatorTest
    {
        [Unit]
        [Fact]
        public async Task AuthenticateWithIotHubTest()
        {
            // Arrange
            var cloudProxy = Mock.Of<ICloudProxy>(c => c.IsActive && c.OpenAsync() == Task.FromResult(true));
            var connectionManager = Mock.Of<IConnectionManager>(
                c =>
                    c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()) == Task.FromResult(Try.Success(cloudProxy)));

            var credentialsStore = new Mock<ICredentialsCache>();
            credentialsStore.Setup(c => c.Get(It.IsAny<IIdentity>()))
                .ReturnsAsync(Option.None<IClientCredentials>());
            credentialsStore.Setup(c => c.Add(It.IsAny<IClientCredentials>()))
                .Returns(Task.CompletedTask);

            string iothubHostName = "iothub1.azure.net";
            string callerProductInfo = "productInfo";
            string sasToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/device1/modules/moduleId");
            var identity = Mock.Of<IIdentity>(i => i.Id == "d1");
            var credentials = new TokenCredentials(identity, sasToken, callerProductInfo, Option.None<string>(), Option.None<string>(), false);

            var tokenCredentialsAuthenticator = new TokenCacheAuthenticator(new CloudTokenAuthenticator(connectionManager, iothubHostName), credentialsStore.Object, iothubHostName);

            // Act
            bool isAuthenticated = await tokenCredentialsAuthenticator.AuthenticateAsync(credentials);

            // assert
            Assert.True(isAuthenticated);
            Mock.Verify(credentialsStore);
            Mock.Verify(Mock.Get(connectionManager));
            Mock.Verify(Mock.Get(cloudProxy));
        }

        [Unit]
        [Fact]
        public async Task AuthenticateFromCacheTest()
        {
            // Arrange
            var cloudProxy = Mock.Of<ICloudProxy>(c => c.IsActive && c.OpenAsync() == Task.FromResult(true));
            var connectionManager = Mock.Of<IConnectionManager>(
                c =>
                    c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()) == Task.FromResult(Try.Success(cloudProxy)));

            string iothubHostName = "iothub1.azure.net";
            string callerProductInfo = "productInfo";
            string sasToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/device1/modules/moduleId");
            var identity = new ModuleIdentity(iothubHostName, "device1", "moduleId");
            var credentials = new TokenCredentials(identity, sasToken, callerProductInfo, Option.None<string>(), Option.None<string>(), false);

            var storedTokenCredentials = new TokenCredentials(identity, sasToken, callerProductInfo, Option.None<string>(), Option.None<string>(), false);
            var credentialsStore = new Mock<ICredentialsCache>();
            credentialsStore.Setup(c => c.Get(It.IsAny<IIdentity>()))
                .ReturnsAsync(Option.Some((IClientCredentials)storedTokenCredentials));
            credentialsStore.Setup(c => c.Add(It.IsAny<IClientCredentials>()))
                .Returns(Task.CompletedTask);

            var tokenCredentialsAuthenticator = new TokenCacheAuthenticator(new CloudTokenAuthenticator(connectionManager, iothubHostName), credentialsStore.Object, iothubHostName);

            // Act
            bool isAuthenticated = await tokenCredentialsAuthenticator.AuthenticateAsync(credentials);

            // assert
            Assert.True(isAuthenticated);
            Mock.Verify(credentialsStore);
            Mock.Get(connectionManager).Verify(c => c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()), Times.Never);
            Mock.Get(cloudProxy).Verify(c => c.OpenAsync(), Times.Never);
        }

        [Unit]
        [Fact]
        public async Task NotAuthenticatedTest()
        {
            // Arrange
            var connectionManager = Mock.Of<IConnectionManager>(
                c =>
                    c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()) == Task.FromResult(Try<ICloudProxy>.Failure(new UnauthorizedException("Not authorized"))));

            string iothubHostName = "iothub1.azure.net";
            string callerProductInfo = "productInfo";
            string sasToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/device1/modules/moduleId");
            var identity = Mock.Of<IIdentity>(i => i.Id == "d1");
            var credentials = new TokenCredentials(identity, sasToken, callerProductInfo, Option.None<string>(), Option.None<string>(), false);

            string sasToken2 = TokenHelper.CreateSasToken($"{iothubHostName}/devices/device1/modules/moduleId") + "a";
            var storedTokenCredentials = Mock.Of<ITokenCredentials>(c => c.Token == sasToken2);
            var credentialsStore = new Mock<ICredentialsCache>();
            credentialsStore.Setup(c => c.Get(It.IsAny<IIdentity>()))
                .ReturnsAsync(Option.Some((IClientCredentials)storedTokenCredentials));
            credentialsStore.Setup(c => c.Add(It.IsAny<IClientCredentials>()))
                .Returns(Task.CompletedTask);

            var tokenCredentialsAuthenticator = new TokenCacheAuthenticator(new CloudTokenAuthenticator(connectionManager, iothubHostName), credentialsStore.Object, iothubHostName);

            // Act
            bool isAuthenticated = await tokenCredentialsAuthenticator.AuthenticateAsync(credentials);

            // assert
            Assert.False(isAuthenticated);
            Mock.Verify(credentialsStore);
            Mock.Verify(Mock.Get(connectionManager));
        }

        [Unit]
        [Fact]
        public async Task CacheTokenExpiredNotAuthenticatedTest()
        {
            // Arrange
            var connectionManager = Mock.Of<IConnectionManager>(
                c =>
                    c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()) == Task.FromResult(Try<ICloudProxy>.Failure(new UnauthorizedException("Not authorized"))));

            string iothubHostName = "iothub1.azure.net";
            string callerProductInfo = "productInfo";
            string sasToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/device1/modules/moduleId", expired: true);
            var identity = Mock.Of<IIdentity>(i => i.Id == "d1");
            var credentials = new TokenCredentials(identity, sasToken, callerProductInfo, Option.None<string>(), Option.None<string>(), false);

            var storedTokenCredentials = Mock.Of<ITokenCredentials>(c => c.Token == sasToken);
            var credentialsStore = new Mock<ICredentialsCache>();
            credentialsStore.Setup(c => c.Get(It.IsAny<IIdentity>()))
                .ReturnsAsync(Option.Some((IClientCredentials)storedTokenCredentials));
            credentialsStore.Setup(c => c.Add(It.IsAny<IClientCredentials>()))
                .Returns(Task.CompletedTask);

            var tokenCredentialsAuthenticator = new TokenCacheAuthenticator(new CloudTokenAuthenticator(connectionManager, iothubHostName), credentialsStore.Object, iothubHostName);

            // Act
            bool isAuthenticated = await tokenCredentialsAuthenticator.AuthenticateAsync(credentials);

            // assert
            Assert.False(isAuthenticated);
            Mock.Verify(credentialsStore);
            Mock.Verify(Mock.Get(connectionManager));
        }

        [Unit]
        [Fact]
        public async Task DirectAuthDoesNotReuseCachedDelegatedProofTest()
        {
            string iothubHostName = "iothub1.azure.net";
            string actorToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/edge1/modules/$edgeHub");
            var leafIdentity = new DeviceIdentity(iothubHostName, "leaf1");
            var actorIdentity = new ModuleIdentity(iothubHostName, "edge1", Constants.EdgeHubModuleId);

            var nestedCache = new NestedCredentialsCache(new NullCredentialsCache());
            await nestedCache.Add(new TokenCredentials(actorIdentity, actorToken, string.Empty, Option.None<string>(), Option.Some("leaf1;edge1"), true));

            var denyingCloudAuth = new Mock<IAuthenticator>();
            denyingCloudAuth.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(false);
            var tokenCacheAuthenticator = new TokenCacheAuthenticator(denyingCloudAuth.Object, nestedCache, iothubHostName);

            var directAttemptWithActorToken = new TokenCredentials(leafIdentity, actorToken, string.Empty, Option.None<string>(), Option.None<string>(), false);
            Assert.False(await tokenCacheAuthenticator.AuthenticateAsync(directAttemptWithActorToken));
            denyingCloudAuth.Verify(a => a.AuthenticateAsync(directAttemptWithActorToken), Times.Once);
        }

        [Unit]
        [Fact]
        public async Task DirectAuthQuarantinesLegacyUnverifiedPersistedRecordsAndPromotesOnFreshProofTest()
        {
            string iothubHostName = "iothub1.azure.net";
            var deviceIdentity = new DeviceIdentity(iothubHostName, "leaf1");
            string deviceToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/leaf1");

            var storeProvider = new StoreProvider(new InMemoryDbStoreProvider());
            var encryptedStore = new EncryptedStore<string, string>(
                storeProvider.GetEntityStore<string, string>("tokenCredentials"),
                new NullEncryptionProvider());
            var persistedCache = new PersistedTokenCredentialsCache(encryptedStore);

            // Seed a legacy v1 JSON record (no schemaVersion/credentialIdentityId provenance)
            await encryptedStore.Put("leaf1", $"{{\"token\":\"{deviceToken}\",\"isUpdatable\":true,\"authChain\":null}}");

            var cloudAuth = new Mock<IAuthenticator>();
            cloudAuth.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(false);
            var tokenCacheAuth = new TokenCacheAuthenticator(cloudAuth.Object, persistedCache, iothubHostName);
            var creds = new TokenCredentials(deviceIdentity, deviceToken, string.Empty, Option.None<string>(), Option.None<string>(), false);

            // Legacy v1 record must NOT be accepted offline as validated direct proof
            Assert.False(await tokenCacheAuth.AuthenticateAsync(creds));
            cloudAuth.Verify(a => a.AuthenticateAsync(creds), Times.Once);

            // Legacy raw SAS string must likewise miss cache
            await encryptedStore.Put("leaf1", deviceToken);
            Assert.False(await tokenCacheAuth.AuthenticateAsync(creds));
            cloudAuth.Verify(a => a.AuthenticateAsync(creds), Times.Exactly(2));

            // Unverified CBS renewal (hasVerifiedProvenance: false) must also miss cache
            await persistedCache.Add(new TokenCredentials(deviceIdentity, deviceToken, string.Empty, Option.None<string>(), Option.None<string>(), true, false));
            Assert.False(await tokenCacheAuth.AuthenticateAsync(creds));
            cloudAuth.Verify(a => a.AuthenticateAsync(creds), Times.Exactly(3));

            // Fresh cloud proof succeeds and promotes the persisted record to v2
            cloudAuth.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(true);
            Assert.True(await tokenCacheAuth.AuthenticateAsync(creds));
            cloudAuth.Verify(a => a.AuthenticateAsync(creds), Times.Exactly(4));

            // Subsequent offline reconnect hits the verified v2 cache without calling cloud
            cloudAuth.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(false);
            Assert.True(await tokenCacheAuth.AuthenticateAsync(creds));
            cloudAuth.Verify(a => a.AuthenticateAsync(creds), Times.Exactly(4));
        }

        [Unit]
        [Fact]
        public async Task DirectAuthDoesNotReusePersistedDelegatedProofTest()
        {
            string iothubHostName = "iothub1.azure.net";
            var leafIdentity = new DeviceIdentity(iothubHostName, "leaf1");
            var actorIdentity = new ModuleIdentity(iothubHostName, "edge1", Constants.EdgeHubModuleId);
            string actorToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/edge1/modules/$edgeHub");

            var storeProvider = new StoreProvider(new InMemoryDbStoreProvider());
            var encryptedStore = new EncryptedStore<string, string>(
                storeProvider.GetEntityStore<string, string>("tokenCredentials"),
                new NullEncryptionProvider());
            var persistedCache = new PersistedTokenCredentialsCache(encryptedStore);
            await persistedCache.Add(new TokenCredentials(actorIdentity, actorToken, string.Empty, Option.None<string>(), Option.Some("leaf1;edge1"), true));

            var denyingCloudAuth = new Mock<IAuthenticator>();
            denyingCloudAuth.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(false);
            var tokenCacheAuth = new TokenCacheAuthenticator(denyingCloudAuth.Object, persistedCache, iothubHostName);

            var directAttempt = new TokenCredentials(leafIdentity, actorToken, string.Empty, Option.None<string>(), Option.None<string>(), false);
            Assert.False(await tokenCacheAuth.AuthenticateAsync(directAttempt));
            denyingCloudAuth.Verify(a => a.AuthenticateAsync(directAttempt), Times.Once);
        }

        [Unit]
        [Fact]
        public async Task ReauthenticateAsyncDoesNotPromoteUnverifiedRenewalOrLegacyRecordToVerifiedV2Test()
        {
            string iothubHostName = "iothub1.azure.net";
            var deviceIdentity = new DeviceIdentity(iothubHostName, "d1");
            string forgedToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/d1");

            var storeProvider = new StoreProvider(new InMemoryDbStoreProvider());
            var encryptedStore = new EncryptedStore<string, string>(
                storeProvider.GetEntityStore<string, string>("tokenCredentials"),
                new NullEncryptionProvider());
            var persistedCache = new PersistedTokenCredentialsCache(encryptedStore);

            // Seed unverified CBS renewal (hasVerifiedProvenance: false -> schemaVersion 1)
            await persistedCache.Add(new TokenCredentials(deviceIdentity, forgedToken, string.Empty, Option.None<string>(), Option.None<string>(), true, false));

            var denyingConnectionManager = new Mock<IConnectionManager>();
            denyingConnectionManager
                .Setup(c => c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()))
                .ReturnsAsync(Try<ICloudProxy>.Failure(new UnauthorizedException("forged")));

            var cloudAuth = new CloudTokenAuthenticator(denyingConnectionManager.Object, iothubHostName);
            var tokenCacheAuth = new TokenCacheAuthenticator(cloudAuth, persistedCache, iothubHostName);
            var topAuthenticator = new Authenticator(tokenCacheAuth, Mock.Of<IAuthenticator>(), persistedCache);

            var stored = (await persistedCache.Get(deviceIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(stored);
            Assert.False(stored.HasVerifiedProvenance);

            // Expiry+audience reauth returns true, but must NOT promote the unverified renewal to V2.
            Assert.True(await topAuthenticator.ReauthenticateAsync(stored));

            var afterReauth = (await persistedCache.Get(deviceIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(afterReauth);
            Assert.False(afterReauth.HasVerifiedProvenance);

            // Offline reconnect with a fresh TokenCacheAuthenticator must still reject the forged token.
            var freshCache = new PersistedTokenCredentialsCache(encryptedStore);
            var freshTokenCacheAuth = new TokenCacheAuthenticator(cloudAuth, freshCache, iothubHostName);
            var reconnectCreds = new TokenCredentials(deviceIdentity, forgedToken, string.Empty, Option.None<string>(), Option.None<string>(), false);
            Assert.False(await freshTokenCacheAuth.AuthenticateAsync(reconnectCreds));
            denyingConnectionManager.Verify(c => c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()), Times.Once);

            // Same non-promotion invariant for a legacy pre-upgrade v1 JSON record.
            await encryptedStore.Put("d1", $"{{\"token\":\"{forgedToken}\",\"isUpdatable\":true,\"authChain\":null}}");
            var legacyStored = (await persistedCache.Get(deviceIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(legacyStored);
            Assert.False(legacyStored.HasVerifiedProvenance);
            Assert.True(await topAuthenticator.ReauthenticateAsync(legacyStored));

            var legacyAfterReauth = (await freshCache.Get(deviceIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(legacyAfterReauth);
            Assert.False(legacyAfterReauth.HasVerifiedProvenance);
            Assert.False(await freshTokenCacheAuth.AuthenticateAsync(reconnectCreds));
            denyingConnectionManager.Verify(c => c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()), Times.Exactly(2));
        }

        [Unit]
        [Fact]
        public async Task PendingRefreshHandoffDoesNotBypassCloudAuthOrPersistV2Test()
        {
            string iothubHostName = "iothub1.azure.net";
            string deviceId = "d1";
            var deviceIdentity = new DeviceIdentity(iothubHostName, deviceId);
            string expiringValidToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/{deviceId}", System.DateTime.UtcNow.AddMinutes(3));
            string expiredForgedToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/{deviceId}", expired: true);
            string shortLivedForgedToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/{deviceId}", System.DateTime.UtcNow.AddMinutes(2));
            string forgedToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/{deviceId}", System.DateTime.UtcNow.AddMinutes(30));
            string freshValidToken = TokenHelper.CreateSasToken($"{iothubHostName}/devices/{deviceId}", System.DateTime.UtcNow.AddMinutes(45));

            ITokenProvider capturedTokenProvider = null;
            int openCount = 0;
            var clientProvider = new Mock<IClientProvider>();
            clientProvider
                .Setup(p => p.Create(It.IsAny<IIdentity>(), It.IsAny<ITokenProvider>(), It.IsAny<Microsoft.Azure.Devices.Client.ITransportSettings[]>(), Option.None<string>()))
                .Returns<IIdentity, ITokenProvider, Microsoft.Azure.Devices.Client.ITransportSettings[], Option<string>>((id, tp, ts, modelId) =>
                {
                    bool isFirstClient = capturedTokenProvider == null;
                    if (isFirstClient)
                    {
                        capturedTokenProvider = tp;
                    }

                    var client = new Mock<IClient>();
                    client.SetupGet(c => c.IsActive).Returns(true);
                    client.Setup(c => c.CloseAsync())
                        .Callback(() => client.SetupGet(c => c.IsActive).Returns(false))
                        .Returns(Task.CompletedTask);
                    client.Setup(c => c.OpenAsync())
                        .Returns(async () =>
                        {
                            openCount++;
                            if (!isFirstClient)
                            {
                                string presented = await tp.GetTokenAsync(Option.None<System.TimeSpan>());
                                if (string.Equals(presented, forgedToken, System.StringComparison.Ordinal)
                                    || string.Equals(presented, shortLivedForgedToken, System.StringComparison.Ordinal))
                                {
                                    throw new UnauthorizedException("forged token rejected by IoT Hub");
                                }
                            }
                        });
                    return client.Object;
                });

            var metadataStore = new Mock<IMetadataStore>();
            metadataStore.Setup(m => m.GetMetadata(It.IsAny<string>())).ReturnsAsync(new ConnectionMetadata("dummy"));
            var scopeCache = new Mock<IDeviceScopeIdentitiesCache>();
            scopeCache.Setup(s => s.GetAuthChain(It.IsAny<string>())).ReturnsAsync(Option.None<string>());

            var storeProvider = new StoreProvider(new InMemoryDbStoreProvider());
            var encryptedStore = new EncryptedStore<string, string>(
                storeProvider.GetEntityStore<string, string>("tokenCredentials"),
                new NullEncryptionProvider());
            var persistedCache = new PersistedTokenCredentialsCache(encryptedStore);

            var cloudConnectionProvider = new CloudConnectionProvider(
                Mock.Of<IMessageConverterProvider>(),
                1,
                clientProvider.Object,
                Option.None<UpstreamProtocol>(),
                Mock.Of<ITokenProvider>(),
                scopeCache.Object,
                persistedCache,
                new ModuleIdentity(iothubHostName, "edgeHubDevice", Constants.EdgeHubModuleId),
                System.TimeSpan.FromMinutes(60),
                true,
                System.TimeSpan.FromSeconds(20),
                System.TimeSpan.FromSeconds(50),
                false,
                Option.None<System.Net.IWebProxy>(),
                metadataStore.Object,
                scopeAuthenticationOnly: false,
                trackDeviceState: false,
                false);
            cloudConnectionProvider.BindEdgeHub(Mock.Of<IEdgeHub>());

            var connectionManager = new ConnectionManager(
                cloudConnectionProvider,
                persistedCache,
                new IdentityProvider(iothubHostName),
                Mock.Of<IDeviceConnectivityManager>());
            var cloudAuth = new CloudTokenAuthenticator(connectionManager, iothubHostName);
            var tokenCacheAuth = new TokenCacheAuthenticator(cloudAuth, persistedCache, iothubHostName);

            // 1. Initial valid authentication establishes the active ClientTokenCloudConnection.
            var initialCreds = new TokenCredentials(deviceIdentity, expiringValidToken, string.Empty, Option.None<string>(), Option.None<string>(), true);
            Assert.True(await tokenCacheAuth.AuthenticateAsync(initialCreds));
            Assert.NotNull(capturedTokenProvider);
            Assert.Equal(1, openCount);

            // 2. Trigger pending tokenGetter waiter (simulates TokenNearExpiry refresh window).
            Task<string> pendingWaiter = capturedTokenProvider.GetTokenAsync(Option.None<System.TimeSpan>());
            Assert.False(pendingWaiter.IsCompleted);

            // 3. Attacker submits expired, short-lived (<= 5 min), and long-lived forged tokens during the
            //    pending-refresh window: none may deadlock, take the unverified tokenGetter shortcut, or persist V2.
            var expiredForgedCreds = new TokenCredentials(deviceIdentity, expiredForgedToken, string.Empty, Option.None<string>(), Option.None<string>(), false);
            Assert.False(await tokenCacheAuth.AuthenticateAsync(expiredForgedCreds));
            Assert.False(pendingWaiter.IsCompleted);
            Assert.Equal(1, openCount);

            var shortLivedForgedCreds = new TokenCredentials(deviceIdentity, shortLivedForgedToken, string.Empty, Option.None<string>(), Option.None<string>(), false);
            Assert.False(await tokenCacheAuth.AuthenticateAsync(shortLivedForgedCreds));
            Assert.False(pendingWaiter.IsCompleted);
            Assert.Equal(2, openCount);

            var forgedCreds = new TokenCredentials(deviceIdentity, forgedToken, string.Empty, Option.None<string>(), Option.None<string>(), false);
            Assert.False(await tokenCacheAuth.AuthenticateAsync(forgedCreds));
            Assert.False(pendingWaiter.IsCompleted);
            Assert.Equal(3, openCount);

            var storedAfterForged = (await persistedCache.Get(deviceIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(storedAfterForged);
            Assert.Equal(expiringValidToken, storedAfterForged.Token);

            // 4. Legitimate fresh token accepted by IoT Hub succeeds and updates verified V2 cache.
            var validNewCreds = new TokenCredentials(deviceIdentity, freshValidToken, string.Empty, Option.None<string>(), Option.None<string>(), true);
            Assert.True(await tokenCacheAuth.AuthenticateAsync(validNewCreds));
            Assert.Equal(4, openCount);

            var storedAfterValid = (await persistedCache.Get(deviceIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(storedAfterValid);
            Assert.Equal(freshValidToken, storedAfterValid.Token);
            Assert.True(storedAfterValid.HasVerifiedProvenance);
        }
    }
}
