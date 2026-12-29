// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Amqp.Test
{
    using System;
    using System.Threading.Tasks;
    using Microsoft.Azure.Amqp;
    using Microsoft.Azure.Amqp.Framing;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Moq;
    using Xunit;

    [Unit]
    public class CbsNodeTest
    {
        const string IoTHubHostName = "someIotHub1.azure-devices.net";

        [Fact]
        public void ValidateTestSucceeds()
        {
            // Arrange
            string sasToken = TokenHelper.CreateSasToken(IoTHubHostName);
            var amqpValue = new AmqpValue
            {
                Value = sasToken
            };
            AmqpMessage validAmqpMessage = AmqpMessage.Create(amqpValue);
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.PutToken.Type] = "azure-devices.net:sastoken";
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.PutToken.Audience] = IoTHubHostName;
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.Operation] = CbsConstants.PutToken.OperationValue;

            // Act
            (string token, string audience) = CbsNode.ValidateAndParseMessage(IoTHubHostName, validAmqpMessage);

            // Assert
            Assert.Equal(sasToken, token);
            Assert.Equal(IoTHubHostName, audience);
        }

        [Fact]
        public void ValidateTestThrowsOnInvalidTokenType()
        {
            // Arrange
            var amqpValue = new AmqpValue
            {
                Value = TokenHelper.CreateSasToken(IoTHubHostName)
            };
            AmqpMessage invalidAmqpMessage1 = AmqpMessage.Create(amqpValue);
            invalidAmqpMessage1.ApplicationProperties.Map[CbsConstants.PutToken.Type] = "foobar";
            invalidAmqpMessage1.ApplicationProperties.Map[CbsConstants.PutToken.Audience] = "iothub";
            invalidAmqpMessage1.ApplicationProperties.Map[CbsConstants.Operation] = CbsConstants.PutToken.OperationValue;
            // Act/Assert
            Assert.Throws<InvalidOperationException>(() => CbsNode.ValidateAndParseMessage(IoTHubHostName, invalidAmqpMessage1));
        }

        [Fact]
        public void ValidateTestThrowsOnInvalidAudience()
        {
            // Arrange
            var amqpValue = new AmqpValue
            {
                Value = TokenHelper.CreateSasToken(IoTHubHostName)
            };
            AmqpMessage invalidAmqpMessage2 = AmqpMessage.Create(amqpValue);
            invalidAmqpMessage2.ApplicationProperties.Map[CbsConstants.PutToken.Type] = "azure-devices.net:sastoken";
            invalidAmqpMessage2.ApplicationProperties.Map[CbsConstants.PutToken.Audience] = string.Empty;
            invalidAmqpMessage2.ApplicationProperties.Map[CbsConstants.Operation] = CbsConstants.PutToken.OperationValue;
            // Act/Assert
            Assert.Throws<InvalidOperationException>(() => CbsNode.ValidateAndParseMessage(IoTHubHostName, invalidAmqpMessage2));
        }

        [Fact]
        public void ValidateTestThrowsOnInvalidOperation()
        {
            // Arrange
            var amqpValue = new AmqpValue
            {
                Value = TokenHelper.CreateSasToken(IoTHubHostName)
            };
            AmqpMessage invalidAmqpMessage3 = AmqpMessage.Create(amqpValue);
            invalidAmqpMessage3.ApplicationProperties.Map[CbsConstants.PutToken.Type] = "azure-devices.net:sastoken";
            invalidAmqpMessage3.ApplicationProperties.Map[CbsConstants.PutToken.Audience] = "iothub";
            invalidAmqpMessage3.ApplicationProperties.Map[CbsConstants.Operation] = "foobar";
            // Act/Assert
            Assert.Throws<InvalidOperationException>(() => CbsNode.ValidateAndParseMessage(IoTHubHostName, invalidAmqpMessage3));
        }

        [Fact]
        public void ValidateTestThrowsOnInvalidContents()
        {
            // Arrange
            AmqpMessage invalidAmqpMessage4 = AmqpMessage.Create(new AmqpValue { Value = "azure-devices.net:sastoken" });
            invalidAmqpMessage4.ApplicationProperties.Map[CbsConstants.PutToken.Type] = "azure-devices.net:sastoken";
            invalidAmqpMessage4.ApplicationProperties.Map[CbsConstants.PutToken.Audience] = IoTHubHostName;
            invalidAmqpMessage4.ApplicationProperties.Map[CbsConstants.Operation] = CbsConstants.PutToken.OperationValue;
            // Act/Assert
            Assert.Throws<InvalidOperationException>(() => CbsNode.ValidateAndParseMessage(IoTHubHostName, invalidAmqpMessage4));
        }

        [Fact]
        public void ParseIdsTest()
        {
            string deviceId;
            string moduleId;

            // Arrange
            string audience = "edgehubtest1.azure-devices.net/devices/device1";
            // Act
            (deviceId, moduleId) = CbsNode.ParseIds(audience);
            // Assert
            Assert.Equal("device1", deviceId);
            Assert.Null(moduleId);

            // Arrange
            audience = "edgehubtest1.azure-devices.net/devices/device1/modules/mod1";
            // Act
            (deviceId, moduleId) = CbsNode.ParseIds(audience);
            // Assert
            Assert.Equal("device1", deviceId);
            Assert.Equal("mod1", moduleId);

            // Arrange
            audience = "edgehubtest1.azure-devices.net/device/device1/module/mod1";
            // Act/Assert
            Assert.Throws<InvalidOperationException>(() => CbsNode.ParseIds(audience));

            // Arrange
            audience = "edgehubtest1.azure-devices.net/devices/d%40n.f/modules/m%40n.p";
            // Act
            (deviceId, moduleId) = CbsNode.ParseIds(audience);
            // Assert
            Assert.Equal("d@n.f", deviceId);
            Assert.Equal("m@n.p", moduleId);
        }

        [Fact]
        public void GetClientTokenTest()
        {
            // Arrange
            var amqpValue = new AmqpValue
            {
                Value = TokenHelper.CreateSasToken("edgehubtest1.azure-devices.net/devices/device1/modules/mod1")
            };
            AmqpMessage validAmqpMessage = AmqpMessage.Create(amqpValue);
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.PutToken.Type] = "azure-devices.net:sastoken";
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.PutToken.Audience] = "edgehubtest1.azure-devices.net/devices/device1/modules/mod1";
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.Operation] = CbsConstants.PutToken.OperationValue;

            var identityFactory = new Mock<IClientCredentialsFactory>();
            string iotHubHostName = "edgehubtest1.azure-devices.net";
            var authenticator = new Mock<IAuthenticator>();
            var cbsNode = new CbsNode(identityFactory.Object, iotHubHostName, authenticator.Object, new NullCredentialsCache());

            // Act
            CbsNode.ClientToken clientToken = cbsNode.GetClientToken(validAmqpMessage);

            // Assert
            Assert.NotNull(clientToken);
            Assert.Equal("device1/mod1", clientToken.Id);
            Assert.Equal(amqpValue.Value, clientToken.Token);
        }

        [Fact]
        public async Task UpdateCbsTokenTest()
        {
            // Arrange
            var amqpValue = new AmqpValue
            {
                Value = TokenHelper.CreateSasToken("edgehubtest1.azure-devices.net/devices/device1/modules/mod1")
            };
            AmqpMessage validAmqpMessage = AmqpMessage.Create(amqpValue);
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.PutToken.Type] = "azure-devices.net:sastoken";
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.PutToken.Audience] = "edgehubtest1.azure-devices.net/devices/device1";
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.Operation] = CbsConstants.PutToken.OperationValue;

            var identity = Mock.Of<IIdentity>(i => i.Id == "device1/mod1");
            var clientCredentials = Mock.Of<IClientCredentials>(c => c.Identity == identity);
            var clientCredentialsFactory = new Mock<IClientCredentialsFactory>();
            clientCredentialsFactory.Setup(i => i.GetWithSasToken(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), true, It.IsAny<Option<string>>(), It.IsAny<Option<string>>()))
                .Returns(clientCredentials);

            string iotHubHostName = "edgehubtest1.azure-devices.net";
            var authenticator = new Mock<IAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(true);
            var cbsNode = new CbsNode(clientCredentialsFactory.Object, iotHubHostName, authenticator.Object, new NullCredentialsCache());

            // Act
            (AmqpResponseStatusCode statusCode, string description) = await cbsNode.UpdateCbsToken(validAmqpMessage);
            bool isAuthenticated = await cbsNode.AuthenticateAsync(identity.Id, Option.None<string>(), Option.None<string>());

            // Assert
            Assert.True(isAuthenticated);
            Assert.Equal(AmqpResponseStatusCode.OK, statusCode);
            Assert.Equal(AmqpResponseStatusCode.OK.ToString(), description);
        }

        [Fact]
        public async Task OnBehalfOfAuthTest()
        {
            // Arrange
            var amqpValue = new AmqpValue
            {
                Value = TokenHelper.CreateSasToken("edgehubtest1.azure-devices.net/devices/edge1/modules/$edgeHub")
            };
            AmqpMessage validAmqpMessage = AmqpMessage.Create(amqpValue);
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.PutToken.Type] = "azure-devices.net:sastoken";
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.PutToken.Audience] = "edgehubtest1.azure-devices.net/devices/edge1/modules/$edgeHub";
            validAmqpMessage.ApplicationProperties.Map[CbsConstants.Operation] = CbsConstants.PutToken.OperationValue;
            Option<string> authChain = Option.Some("device1;edge1");

            var actorEdgeHubIdentity = Mock.Of<IIdentity>(i => i.Id == "edge1/$edgeHub");
            var clientCredentials = Mock.Of<IClientCredentials>(c => c.Identity == actorEdgeHubIdentity && c.AuthChain == authChain);
            var clientCredentialsFactory = new Mock<IClientCredentialsFactory>();
            clientCredentialsFactory.Setup(i => i.GetWithSasToken(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), true, It.IsAny<Option<string>>(), It.Is<Option<string>>(chain => chain == authChain)))
                .Returns(clientCredentials);

            string iotHubHostName = "edgehubtest1.azure-devices.net";
            var authenticator = new Mock<IAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.Is<IClientCredentials>(cred => cred == clientCredentials))).ReturnsAsync(true);
            var cbsNode = new CbsNode(clientCredentialsFactory.Object, iotHubHostName, authenticator.Object, new NullCredentialsCache());

            // Act
            (AmqpResponseStatusCode statusCode, string description) = await cbsNode.UpdateCbsToken(validAmqpMessage);
            bool isAuthenticated = await cbsNode.AuthenticateAsync("device1", Option.None<string>(), authChain);

            // Auth again with mismatched auth-chain must be rejected even with cached auth state
            (statusCode, description) = await cbsNode.UpdateCbsToken(validAmqpMessage);
            bool isReauthenticatedWithBadChain = await cbsNode.AuthenticateAsync("device1", Option.None<string>(), Option.Some("not;valid;authchain"));

            // Auth again with same valid binding succeeds from cached auth state
            bool isReauthenticatedWithValidChain = await cbsNode.AuthenticateAsync("device1", Option.None<string>(), authChain);

            // Assert
            Assert.True(isAuthenticated);
            Assert.False(isReauthenticatedWithBadChain);
            Assert.True(isReauthenticatedWithValidChain);
            Assert.Equal(AmqpResponseStatusCode.OK, statusCode);
            Assert.Equal(AmqpResponseStatusCode.OK.ToString(), description);
        }

        [Fact]
        public async Task AuthenticateAsync_RejectsMismatchedTargetBeforeTokenAndCacheTest()
        {
            string actorToken = TokenHelper.CreateSasToken($"{IoTHubHostName}/devices/edge1/modules/$edgeHub");
            AmqpMessage actorMessage = CreateCbsMessage($"{IoTHubHostName}/devices/edge1/modules/$edgeHub", actorToken);

            var clientCredentialsFactory = new ClientCredentialsFactory(new IdentityProvider(IoTHubHostName));
            var authenticator = new Mock<IAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(true);
            var credentialsCache = new Mock<ICredentialsCache>();
            var cbsNode = new CbsNode(clientCredentialsFactory, IoTHubHostName, authenticator.Object, credentialsCache.Object);

            await cbsNode.UpdateCbsToken(actorMessage);

            // Positive control: matching target succeeds
            Assert.True(await cbsNode.AuthenticateAsync("leaf1", Option.None<string>(), Option.Some("leaf1;edge1")));

            // Mismatched target must fail before invoking authenticator
            Assert.False(await cbsNode.AuthenticateAsync("victim", Option.None<string>(), Option.Some("leaf1;edge1")));
            Assert.False(await cbsNode.AuthenticateAsync("victim/mod1", Option.None<string>(), Option.Some("leaf1;edge1")));
            Assert.False(await cbsNode.AuthenticateAsync("Leaf1", Option.None<string>(), Option.Some("leaf1;edge1")));

            // Warm cache for leaf1 must NOT bypass target/chain binding on malformed or mismatched chains
            Assert.False(await cbsNode.AuthenticateAsync("leaf1", Option.None<string>(), Option.Some("other;edge1")));
            Assert.False(await cbsNode.AuthenticateAsync("leaf1", Option.None<string>(), Option.Some(string.Empty)));
            Assert.False(await cbsNode.AuthenticateAsync("leaf1", Option.None<string>(), Option.Some(";;")));

            // Unproven target token pushed via CBS must NOT be written into credentialsCache
            string fakeLeafToken = TokenHelper.CreateSasToken($"{IoTHubHostName}/devices/leaf1");
            AmqpMessage fakeLeafMessage = CreateCbsMessage($"{IoTHubHostName}/devices/leaf1", fakeLeafToken);
            await cbsNode.UpdateCbsToken(fakeLeafMessage);
            credentialsCache.Verify(c => c.Add(It.Is<IClientCredentials>(cred => cred.Identity.Id == "leaf1")), Times.Never);

            authenticator.Verify(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>()), Times.Once);
        }

        [Fact]
        public async Task AuthenticateAsync_DirectTargetProofWithNestedMetadataUsesDirectPathTest()
        {
            string targetToken = TokenHelper.CreateSasToken($"{IoTHubHostName}/devices/leaf1");
            AmqpMessage targetMessage = CreateCbsMessage($"{IoTHubHostName}/devices/leaf1", targetToken);

            var clientCredentialsFactory = new ClientCredentialsFactory(new IdentityProvider(IoTHubHostName));
            IClientCredentials captured = null;
            var authenticator = new Mock<IAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>()))
                .Callback<IClientCredentials>(c => captured = c)
                .ReturnsAsync(true);
            var cbsNode = new CbsNode(clientCredentialsFactory, IoTHubHostName, authenticator.Object, new NullCredentialsCache());

            await cbsNode.UpdateCbsToken(targetMessage);
            bool result = await cbsNode.AuthenticateAsync("leaf1", Option.None<string>(), Option.Some("leaf1;edge1"));

            Assert.True(result);
            Assert.NotNull(captured);
            Assert.Equal("leaf1", captured.Identity.Id);
            Assert.False(captured.AuthChain.HasValue);
        }

        [Fact]
        public async Task AuthenticateAsync_CanonicalSelfEdgeHubUsesDirectProofTest()
        {
            string selfToken = TokenHelper.CreateSasToken($"{IoTHubHostName}/devices/edge1/modules/$edgeHub");
            AmqpMessage selfMessage = CreateCbsMessage($"{IoTHubHostName}/devices/edge1/modules/$edgeHub", selfToken);

            var clientCredentialsFactory = new ClientCredentialsFactory(new IdentityProvider(IoTHubHostName));
            IClientCredentials captured = null;
            var authenticator = new Mock<IAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>()))
                .Callback<IClientCredentials>(c => captured = c)
                .ReturnsAsync(true);
            var cbsNode = new CbsNode(clientCredentialsFactory, IoTHubHostName, authenticator.Object, new NullCredentialsCache());

            await cbsNode.UpdateCbsToken(selfMessage);
            bool result = await cbsNode.AuthenticateAsync("edge1/$edgeHub", Option.None<string>(), Option.Some("edge1/$edgeHub;edge1"));

            Assert.True(result);
            Assert.NotNull(captured);
            Assert.Equal("edge1/$edgeHub", captured.Identity.Id);
            Assert.False(captured.AuthChain.HasValue);
        }

        [Fact]
        public async Task AuthenticateAsync_DirectDelegatedDirectReopenRestoresDirectCacheBindingTest()
        {
            string targetToken = TokenHelper.CreateSasToken($"{IoTHubHostName}/devices/leaf1");
            string actorToken = TokenHelper.CreateSasToken($"{IoTHubHostName}/devices/edge1/modules/$edgeHub");
            var clientCredentialsFactory = new ClientCredentialsFactory(new IdentityProvider(IoTHubHostName));
            var nestedCache = new NestedCredentialsCache(new NullCredentialsCache());
            var tokenAuth = new Mock<IAuthenticator>();
            tokenAuth.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(true);
            var authenticator = new Authenticator(tokenAuth.Object, Mock.Of<IAuthenticator>(), nestedCache);
            var cbsNode = new CbsNode(clientCredentialsFactory, IoTHubHostName, authenticator, nestedCache);

            await cbsNode.UpdateCbsToken(CreateCbsMessage($"{IoTHubHostName}/devices/leaf1", targetToken));
            Assert.True(await cbsNode.AuthenticateAsync("leaf1", Option.None<string>(), Option.None<string>()));

            // Switch to delegated binding (staging only actor token on a fresh direct->delegated transition)
            await cbsNode.UpdateCbsToken(CreateCbsMessage($"{IoTHubHostName}/devices/edge1/modules/$edgeHub", actorToken));
            tokenAuth.Setup(a => a.AuthenticateAsync(It.Is<IClientCredentials>(c => c.Identity.Id == "leaf1" && !c.AuthChain.HasValue))).ReturnsAsync(false);
            Assert.True(await cbsNode.AuthenticateAsync("leaf1", Option.None<string>(), Option.Some("leaf1;edge1")));
            var afterDelegated = (await nestedCache.Get(new DeviceIdentity(IoTHubHostName, "leaf1"))).OrDefault() as ITokenCredentials;
            Assert.Equal("edge1/$edgeHub", afterDelegated.Identity.Id);
            Assert.True(afterDelegated.AuthChain.HasValue);

            // Reopen directly: must NOT reuse stale memo without restoring direct credentials in cache
            tokenAuth.Setup(a => a.AuthenticateAsync(It.Is<IClientCredentials>(c => c.Identity.Id == "leaf1" && !c.AuthChain.HasValue))).ReturnsAsync(true);
            Assert.True(await cbsNode.AuthenticateAsync("leaf1", Option.None<string>(), Option.None<string>()));
            var afterDirectReopen = (await nestedCache.Get(new DeviceIdentity(IoTHubHostName, "leaf1"))).OrDefault() as ITokenCredentials;
            Assert.Equal("leaf1", afterDirectReopen.Identity.Id);
            Assert.False(afterDirectReopen.AuthChain.HasValue);
        }

        [Fact]
        public async Task AuthenticateAsync_ConcurrentActorRenewalDuringInitialProofIsNotLostTest()
        {
            string actorToken1 = TokenHelper.CreateSasToken($"{IoTHubHostName}/devices/edge1/modules/$edgeHub", DateTime.UtcNow.AddMinutes(30));
            string actorToken2 = TokenHelper.CreateSasToken($"{IoTHubHostName}/devices/edge1/modules/$edgeHub", DateTime.UtcNow.AddMinutes(60));
            var clientCredentialsFactory = new ClientCredentialsFactory(new IdentityProvider(IoTHubHostName));
            var nestedCache = new NestedCredentialsCache(new NullCredentialsCache());

            var authEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseAuth = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var tokenAuth = new Mock<IAuthenticator>();
            tokenAuth.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>()))
                .Returns(async () =>
                {
                    authEntered.SetResult(true);
                    return await releaseAuth.Task;
                });
            var authenticator = new Authenticator(tokenAuth.Object, Mock.Of<IAuthenticator>(), nestedCache);
            var cbsNode = new CbsNode(clientCredentialsFactory, IoTHubHostName, authenticator, nestedCache);

            await cbsNode.UpdateCbsToken(CreateCbsMessage($"{IoTHubHostName}/devices/edge1/modules/$edgeHub", actorToken1));

            Task<bool> authTask = cbsNode.AuthenticateAsync("leaf1", Option.None<string>(), Option.Some("leaf1;edge1"));
            await authEntered.Task;

            // Stage newer token while initial proof is still blocked; must not deadlock.
            (AmqpResponseStatusCode status, string _) = await cbsNode.UpdateCbsToken(CreateCbsMessage($"{IoTHubHostName}/devices/edge1/modules/$edgeHub", actorToken2));
            Assert.Equal(AmqpResponseStatusCode.OK, status);

            releaseAuth.SetResult(true);
            Assert.True(await authTask);

            // Both the actor and dependent leaf1 must observe the renewed actorToken2.
            var leafCreds = (await nestedCache.Get(new DeviceIdentity(IoTHubHostName, "leaf1"))).OrDefault() as ITokenCredentials;
            Assert.NotNull(leafCreds);
            Assert.Equal("edge1/$edgeHub", leafCreds.Identity.Id);
            Assert.Equal(actorToken2, leafCreds.Token);
        }

        [Fact]
        public async Task AuthenticateAsync_ForgedRenewalDoesNotReuseMemoOnLinkReopenTest()
        {
            string validToken = TokenHelper.CreateSasToken($"{IoTHubHostName}/devices/d1", DateTime.UtcNow.AddMinutes(30));
            string forgedToken = TokenHelper.CreateSasToken($"{IoTHubHostName}/devices/d1", DateTime.UtcNow.AddMinutes(60));
            var clientCredentialsFactory = new ClientCredentialsFactory(new IdentityProvider(IoTHubHostName));
            var nestedCache = new NestedCredentialsCache(new NullCredentialsCache());

            var tokenAuth = new Mock<IAuthenticator>();
            tokenAuth.Setup(a => a.AuthenticateAsync(It.Is<IClientCredentials>(c => c is ITokenCredentials && ((ITokenCredentials)c).Token == validToken))).ReturnsAsync(true);
            tokenAuth.Setup(a => a.AuthenticateAsync(It.Is<IClientCredentials>(c => c is ITokenCredentials && ((ITokenCredentials)c).Token == forgedToken))).ReturnsAsync(false);

            var authenticator = new Authenticator(tokenAuth.Object, Mock.Of<IAuthenticator>(), nestedCache);
            var cbsNode = new CbsNode(clientCredentialsFactory, IoTHubHostName, authenticator, nestedCache);

            await cbsNode.UpdateCbsToken(CreateCbsMessage($"{IoTHubHostName}/devices/d1", validToken));
            Assert.True(await cbsNode.AuthenticateAsync("d1", Option.None<string>(), Option.None<string>()));

            // Reopening with the same valid token hits the memo without calling authenticator again.
            Assert.True(await cbsNode.AuthenticateAsync("d1", Option.None<string>(), Option.None<string>()));
            tokenAuth.Verify(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>()), Times.Once);

            // Staging a forged renewal must invalidate the memo and re-invoke authenticator on link reopen.
            await cbsNode.UpdateCbsToken(CreateCbsMessage($"{IoTHubHostName}/devices/d1", forgedToken));
            Assert.False(await cbsNode.AuthenticateAsync("d1", Option.None<string>(), Option.None<string>()));
            tokenAuth.Verify(a => a.AuthenticateAsync(It.Is<IClientCredentials>(c => c is ITokenCredentials && ((ITokenCredentials)c).Token == forgedToken)), Times.Once);
        }

        static AmqpMessage CreateCbsMessage(string audience, string token)
        {
            AmqpMessage message = AmqpMessage.Create(new AmqpValue { Value = token });
            message.ApplicationProperties.Map[CbsConstants.PutToken.Type] = "azure-devices.net:sastoken";
            message.ApplicationProperties.Map[CbsConstants.PutToken.Audience] = audience;
            message.ApplicationProperties.Map[CbsConstants.Operation] = CbsConstants.PutToken.OperationValue;
            return message;
        }
    }
}
