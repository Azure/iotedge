// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Test
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Authenticators;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Cloud;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Device;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity.Service;
    using Microsoft.Azure.Devices.Edge.Storage;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Moq;
    using Xunit;

    [Unit]
    public class DeviceScopeTokenAuthenticatorTest
    {
        [Fact]
        public async Task AuthenticateTest_Device()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();
            var serviceIdentity = new ServiceIdentity(deviceId, "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(key, GetKey())), ServiceIdentityStatus.Enabled);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(serviceIdentity));
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(deviceId));

            IAuthenticator authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string token = GetDeviceToken(iothubHostName, deviceId, key);
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == identity && t.Token == token);

            // Act
            bool isAuthenticated = await authenticator.AuthenticateAsync(tokenCredentials);

            // Assert
            Assert.True(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public async Task AuthenticateTest_DeviceUpdateServiceIdentity()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();
            var serviceIdentity1 = new ServiceIdentity(deviceId, "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey())), ServiceIdentityStatus.Enabled);
            var serviceIdentity2 = new ServiceIdentity(deviceId, "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(key, GetKey())), ServiceIdentityStatus.Enabled);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(serviceIdentity1));
            deviceScopeIdentitiesCache.Setup(d => d.RefreshServiceIdentity(deviceId))
                .Callback<string>((id) => deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(deviceId)).ReturnsAsync(Option.Some(serviceIdentity2)))
                .Returns(Task.CompletedTask);
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(deviceId));

            IAuthenticator authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string token = GetDeviceToken(iothubHostName, deviceId, key);
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == identity && t.Token == token);

            // Act
            bool isAuthenticated = await authenticator.AuthenticateAsync(tokenCredentials);

            // Assert
            Assert.True(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
            deviceScopeIdentitiesCache.Verify(d => d.GetServiceIdentity(deviceId), Times.Exactly(2));
            deviceScopeIdentitiesCache.Verify(d => d.RefreshServiceIdentity(deviceId), Times.Once);
        }

        [Fact]
        public async Task ReauthenticateTest_DeviceUpdateServiceIdentity()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();
            var serviceIdentity1 = new ServiceIdentity(deviceId, "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey())), ServiceIdentityStatus.Enabled);
            var serviceIdentity2 = new ServiceIdentity(deviceId, "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(key, GetKey())), ServiceIdentityStatus.Enabled);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(deviceId))
                .ReturnsAsync(Option.Some(serviceIdentity1));
            deviceScopeIdentitiesCache.Setup(d => d.RefreshServiceIdentity(deviceId))
                .Callback<string>((id) => deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(deviceId)).ReturnsAsync(Option.Some(serviceIdentity2)))
                .Returns(Task.CompletedTask);
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(deviceId));

            IAuthenticator authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string token = GetDeviceToken(iothubHostName, deviceId, key);
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == identity && t.Token == token);

            // Act
            bool isAuthenticated = await authenticator.ReauthenticateAsync(tokenCredentials);

            // Assert
            Assert.False(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
            deviceScopeIdentitiesCache.Verify(d => d.GetServiceIdentity(deviceId), Times.Once);
            deviceScopeIdentitiesCache.Verify(d => d.RefreshServiceIdentity(deviceId), Times.Never);
        }

        [Fact]
        public async Task AuthenticateTest_Module()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            string moduleId = "m1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();
            var serviceIdentity = new ServiceIdentity(deviceId, moduleId, "e1", new List<string>(), "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(key, GetKey())), ServiceIdentityStatus.Enabled);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == $"{deviceId}/{moduleId}")))
                .ReturnsAsync(Option.Some(serviceIdentity));
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == $"{deviceId}/{moduleId}")))
                .ReturnsAsync(Option.Some($"{deviceId}/{moduleId}"));

            IAuthenticator authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IModuleIdentity>(d => d.DeviceId == deviceId && d.ModuleId == moduleId && d.Id == $"{deviceId}/{moduleId}");
            string token = GetDeviceToken(iothubHostName, deviceId, moduleId, key);
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == identity && t.Token == token);

            // Act
            bool isAuthenticated = await authenticator.AuthenticateAsync(tokenCredentials);

            // Assert
            Assert.True(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public async Task AuthenticateTest_ModuleWithDeviceToken()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            string moduleId = "m1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();
            var deviceServiceIdentity = new ServiceIdentity(deviceId, "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(key, GetKey())), ServiceIdentityStatus.Enabled);
            var moduleServiceIdentity = new ServiceIdentity(deviceId, moduleId, "e1", new List<string>(), "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey())), ServiceIdentityStatus.Enabled);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == $"{deviceId}/{moduleId}")))
                .ReturnsAsync(Option.Some(moduleServiceIdentity));
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == $"{deviceId}/{moduleId}")))
                .ReturnsAsync(Option.Some($"{deviceId}/{moduleId}"));
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(deviceServiceIdentity));
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(deviceId));

            IAuthenticator authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IModuleIdentity>(d => d.DeviceId == deviceId && d.ModuleId == moduleId && d.Id == $"{deviceId}/{moduleId}");
            string token = GetDeviceToken(iothubHostName, deviceId, key);
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == identity && t.Token == token);

            // Act
            bool isAuthenticated = await authenticator.AuthenticateAsync(tokenCredentials);

            // Assert
            Assert.True(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public async Task AuthenticateTest_ModuleWithDeviceKey()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            string moduleId = "m1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();
            var deviceServiceIdentity = new ServiceIdentity(deviceId, "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(key, GetKey())), ServiceIdentityStatus.Enabled);
            var moduleServiceIdentity = new ServiceIdentity(deviceId, moduleId, "e1", new List<string>(), "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey())), ServiceIdentityStatus.Enabled);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == $"{deviceId}/{moduleId}")))
                .ReturnsAsync(Option.Some(moduleServiceIdentity));
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == $"{deviceId}/{moduleId}")))
                .ReturnsAsync(Option.Some($"{deviceId}/{moduleId}"));
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(deviceServiceIdentity));
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(deviceId));

            IAuthenticator authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IModuleIdentity>(d => d.DeviceId == deviceId && d.ModuleId == moduleId && d.Id == $"{deviceId}/{moduleId}");
            string token = GetDeviceToken(iothubHostName, deviceId, moduleId, key);
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == identity && t.Token == token);

            // Act
            bool isAuthenticated = await authenticator.AuthenticateAsync(tokenCredentials);

            // Assert
            Assert.True(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public async Task AuthenticateTest_Device_ServiceIdentityNotEnabled()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();
            var serviceIdentity = new ServiceIdentity(deviceId, "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(key, GetKey())), ServiceIdentityStatus.Disabled);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(serviceIdentity));

            IAuthenticator authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string token = GetDeviceToken(iothubHostName, deviceId, key);
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == identity && t.Token == token);

            // Act
            bool isAuthenticated = await authenticator.AuthenticateAsync(tokenCredentials);

            // Assert
            Assert.False(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public async Task AuthenticateTest_Device_WrongToken()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();
            var serviceIdentity = new ServiceIdentity(deviceId, "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey())), ServiceIdentityStatus.Enabled);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(serviceIdentity));

            IAuthenticator authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string token = GetDeviceToken(iothubHostName, deviceId, key);
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == identity && t.Token == token);

            // Act
            bool isAuthenticated = await authenticator.AuthenticateAsync(tokenCredentials);

            // Assert
            Assert.False(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public async Task AuthenticateTest_Device_TokenExpired()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();
            var serviceIdentity = new ServiceIdentity(deviceId, "1234", new string[0], new ServiceAuthentication(new SymmetricKeyAuthentication(key, GetKey())), ServiceIdentityStatus.Enabled);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.Some(serviceIdentity));

            IAuthenticator authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string token = GetDeviceToken(iothubHostName, deviceId, key, TimeSpan.FromHours(-1));
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == identity && t.Token == token);

            // Act
            bool isAuthenticated = await authenticator.AuthenticateAsync(tokenCredentials);

            // Assert
            Assert.False(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public async Task AuthenticateTest_Nested_Device()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string actorDeviceId = "actorEdge";
            string leafDeviceId = "leaf";
            var authChain = Option.Some<string>(leafDeviceId + ";" + actorDeviceId);
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();
            var actorAuth = new SymmetricKeyAuthentication(key, key);
            var actorEdgeHubServiceIdentity = new ServiceIdentity(actorDeviceId, Constants.EdgeHubModuleId, null, new List<string>(), "1234", Enumerable.Empty<string>(), new ServiceAuthentication(actorAuth), ServiceIdentityStatus.Enabled);
            string actorEdgeHubId = actorEdgeHubServiceIdentity.Id;

            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == leafDeviceId)))
                .ReturnsAsync(authChain);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == actorEdgeHubId)))
                .ReturnsAsync(Option.Some(actorEdgeHubServiceIdentity));

            var authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true, true);

            var actorEdgeHubIdentity = Mock.Of<IModuleIdentity>(d => d.DeviceId == actorDeviceId && d.ModuleId == Constants.EdgeHubModuleId && d.Id == $"{actorDeviceId}/{Constants.EdgeHubModuleId}");
            string token = GetDeviceToken(iothubHostName, actorDeviceId, Constants.EdgeHubModuleId, key);
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == actorEdgeHubIdentity && t.Token == token && t.AuthChain == authChain);

            // Act
            bool isAuthenticated = await authenticator.AuthenticateAsync(tokenCredentials);

            // Assert
            Assert.True(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public async Task AuthenticateTest_Nested_Module()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string actorEdgeId = "parentEdge";
            string nestedEdgeId = "childEdge";
            string nestedModuleId = nestedEdgeId + "/" + Constants.EdgeHubModuleId;
            var authChain = Option.Some<string>(nestedModuleId + ";" + nestedEdgeId + ";" + actorEdgeId);
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();
            var nestedModuleIdentity = Mock.Of<IModuleIdentity>(i => i.DeviceId == nestedEdgeId && i.ModuleId == Constants.EdgeHubModuleId && i.Id == nestedModuleId);
            var actorAuth = new SymmetricKeyAuthentication(key, key);
            var actorEdgeHubServiceIdentity = new ServiceIdentity(actorEdgeId, Constants.EdgeHubModuleId, null, new List<string>(), "1234", Enumerable.Empty<string>(), new ServiceAuthentication(actorAuth), ServiceIdentityStatus.Enabled);
            string actorEdgeHubId = actorEdgeHubServiceIdentity.Id;

            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == nestedModuleId)))
                .ReturnsAsync(authChain);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == actorEdgeHubId)))
                .ReturnsAsync(Option.Some(actorEdgeHubServiceIdentity));

            var authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true, true);

            var actorEdgeHubIdentity = Mock.Of<IModuleIdentity>(d => d.DeviceId == actorEdgeId && d.ModuleId == Constants.EdgeHubModuleId && d.Id == $"{actorEdgeId}/{Constants.EdgeHubModuleId}");
            string token = GetDeviceToken(iothubHostName, actorEdgeId, Constants.EdgeHubModuleId, key);
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == actorEdgeHubIdentity && t.Token == token && t.AuthChain == authChain);

            // Act
            bool isAuthenticated = await authenticator.AuthenticateAsync(tokenCredentials);

            // Assert
            Assert.True(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public void ValidateAudienceTest()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = Mock.Of<IDeviceScopeIdentitiesCache>();
            string key = GetKey();

            var authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string token = GetDeviceToken(iothubHostName, deviceId, key);
            SharedAccessSignature sharedAccessSignature = SharedAccessSignature.Parse(iothubHostName, token);
            string audience = sharedAccessSignature.Audience;

            // Act
            bool isAuthenticated = authenticator.ValidateAudience(audience, identity);

            // Assert
            Assert.True(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public void ValidateAudienceWithEdgeHubHostNameTest()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = Mock.Of<IDeviceScopeIdentitiesCache>();
            string key = GetKey();

            var authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string token = GetDeviceToken(edgehubHostName, deviceId, key);
            SharedAccessSignature sharedAccessSignature = SharedAccessSignature.Parse(edgehubHostName, token);
            string audience = sharedAccessSignature.Audience;

            // Act
            bool isAuthenticated = authenticator.ValidateAudience(audience, identity);

            // Assert
            Assert.True(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public void InvalidAudienceTest_DeviceId()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";

            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = Mock.Of<IDeviceScopeIdentitiesCache>();
            string key = GetKey();

            var authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string token = GetDeviceToken(edgehubHostName, "d2", key);
            SharedAccessSignature sharedAccessSignature = SharedAccessSignature.Parse(edgehubHostName, token);
            string audience = sharedAccessSignature.Audience;

            // Act
            bool isAuthenticated = authenticator.ValidateAudience(audience, identity);

            // Assert
            Assert.False(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public void InvalidAudienceTest_Hostname()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";

            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = Mock.Of<IDeviceScopeIdentitiesCache>();
            string key = GetKey();

            var authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string token = GetDeviceToken("edgehub2", deviceId, key);
            SharedAccessSignature sharedAccessSignature = SharedAccessSignature.Parse(edgehubHostName, token);
            string audience = sharedAccessSignature.Audience;

            // Act
            bool isAuthenticated = authenticator.ValidateAudience(audience, identity);

            // Assert
            Assert.False(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public void InvalidAudienceTest_Device_Format()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";

            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = Mock.Of<IDeviceScopeIdentitiesCache>();

            var authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string audience = $"{iothubHostName}/devices/{deviceId}/foo";

            // Act
            bool isAuthenticated = authenticator.ValidateAudience(audience, identity);

            // Assert
            Assert.False(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public void InvalidAudienceTest_Module_Format()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            string moduleId = "m1";

            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = Mock.Of<IDeviceScopeIdentitiesCache>();

            var authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IModuleIdentity>(d => d.DeviceId == deviceId && d.ModuleId == moduleId && d.Id == $"{deviceId}/{moduleId}");
            string audience = $"{iothubHostName}/devices/{deviceId}/modules/{moduleId}/m1";

            // Act
            bool isAuthenticated = authenticator.ValidateAudience(audience, identity);

            // Assert
            Assert.False(isAuthenticated);
            Mock.Get(underlyingAuthenticator).VerifyAll();
        }

        [Fact]
        public async Task InvalidAuthChainTest_UnauthorizedActor()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string rootEdgeId = "rootEdge";
            string actorEdgeId = "childEdge";
            string leafDeviceId = "leaf";
            var authChain = Option.Some<string>(leafDeviceId + ";" + "NotActorEdge" + ";" + rootEdgeId);
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            string key = GetKey();

            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == leafDeviceId)))
                .ReturnsAsync(authChain);

            var authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IModuleIdentity>(d => d.DeviceId == actorEdgeId && d.ModuleId == Constants.EdgeHubModuleId && d.Id == $"{actorEdgeId}/{Constants.EdgeHubModuleId}");
            string token = GetDeviceToken(iothubHostName, actorEdgeId, Constants.EdgeHubModuleId, key);
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == identity && t.Token == token);

            // Act
            bool isAuthenticated = await authenticator.AuthenticateAsync(tokenCredentials);

            // Assert
            Assert.False(isAuthenticated);
        }

        [Fact]
        public async Task ValidateUnderlyingAuthenticatorErrorTest()
        {
            // Arrange
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string deviceId = "d1";
            var underlyingAuthenticator = Mock.Of<IAuthenticator>();
            Mock.Get(underlyingAuthenticator).Setup(u => u.AuthenticateAsync(It.IsAny<IClientCredentials>())).ThrowsAsync(new TimeoutException());
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId)))
                .ReturnsAsync(Option.None<ServiceIdentity>());

            IAuthenticator authenticator = new DeviceScopeTokenAuthenticator(deviceScopeIdentitiesCache.Object, iothubHostName, edgehubHostName, underlyingAuthenticator, true, true);

            var identity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == deviceId && d.Id == deviceId);
            string token = GetDeviceToken(iothubHostName, deviceId, GetKey());
            var tokenCredentials = Mock.Of<ITokenCredentials>(t => t.Identity == identity && t.Token == token);

            // Act
            await Assert.ThrowsAsync<TimeoutException>(() => authenticator.AuthenticateAsync(tokenCredentials));

            // Assert
            Mock.Get(underlyingAuthenticator).VerifyAll();
            Mock.Get(underlyingAuthenticator).Verify(u => u.AuthenticateAsync(It.IsAny<IClientCredentials>()), Times.Once);
        }

        [Fact]
        public async Task AuthenticateTest_EdgeHubModuleCannotImpersonateBareHostDevice()
        {
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string edgeDeviceId = "childEdge";
            string parentEdgeId = "parentEdge";
            string actorKey = GetKey();
            var actorServiceIdentity = new ServiceIdentity(
                edgeDeviceId,
                Constants.EdgeHubModuleId,
                null,
                new List<string>(),
                "1234",
                Enumerable.Empty<string>(),
                new ServiceAuthentication(new SymmetricKeyAuthentication(actorKey, actorKey)),
                ServiceIdentityStatus.Enabled);

            var underlyingAuthenticator = new Mock<IAuthenticator>();
            underlyingAuthenticator.Setup(u => u.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(true);
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(edgeDeviceId))
                .ReturnsAsync(Option.Some($"{edgeDeviceId};{parentEdgeId}"));
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity($"{edgeDeviceId}/{Constants.EdgeHubModuleId}"))
                .ReturnsAsync(Option.Some(actorServiceIdentity));

            var authenticator = new DeviceScopeTokenAuthenticator(
                deviceScopeIdentitiesCache.Object,
                iothubHostName,
                edgehubHostName,
                underlyingAuthenticator.Object,
                true,
                true,
                true);

            var actorIdentity = Mock.Of<IModuleIdentity>(
                d => d.DeviceId == edgeDeviceId && d.ModuleId == Constants.EdgeHubModuleId && d.Id == $"{edgeDeviceId}/{Constants.EdgeHubModuleId}");
            string actorToken = GetDeviceToken(iothubHostName, edgeDeviceId, Constants.EdgeHubModuleId, actorKey);
            var creds = new TokenCredentials(actorIdentity, actorToken, string.Empty, Option.None<string>(), Option.Some($"{edgeDeviceId};{edgeDeviceId}"), false);

            Assert.False(await authenticator.AuthenticateAsync(creds));
            underlyingAuthenticator.Verify(u => u.AuthenticateAsync(It.IsAny<IClientCredentials>()), Times.Never);
        }

        [Fact]
        public void InvalidAudienceTest_NonCanonicalResourcePathSegments()
        {
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            var authenticator = new DeviceScopeTokenAuthenticator(
                Mock.Of<IDeviceScopeIdentitiesCache>(),
                iothubHostName,
                edgehubHostName,
                Mock.Of<IAuthenticator>(),
                true,
                true);

            var deviceIdentity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == "d1" && d.Id == "d1");
            var moduleIdentity = Mock.Of<IModuleIdentity>(d => d.DeviceId == "edge1" && d.ModuleId == Constants.EdgeHubModuleId && d.Id == $"edge1/{Constants.EdgeHubModuleId}");

            Assert.False(authenticator.ValidateAudience($"{iothubHostName}/notdevices/d1", deviceIdentity));
            Assert.False(authenticator.ValidateAudience($"{iothubHostName}/notdevices/edge1/notmodules/{Constants.EdgeHubModuleId}", moduleIdentity));
            Assert.False(authenticator.ValidateAudience($"{iothubHostName}/devices/edge1/notmodules/{Constants.EdgeHubModuleId}", moduleIdentity));
        }

        [Fact]
        public async Task AuthenticateTest_DelegatedRejectsMismatchedPrincipalAndTargetTokenWithActorKey()
        {
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string actorDeviceId = "actorEdge";
            string leafDeviceId = "leaf";
            string actorKey = GetKey();
            var actorServiceIdentity = new ServiceIdentity(
                actorDeviceId,
                Constants.EdgeHubModuleId,
                null,
                new List<string>(),
                "1234",
                Enumerable.Empty<string>(),
                new ServiceAuthentication(new SymmetricKeyAuthentication(actorKey, actorKey)),
                ServiceIdentityStatus.Enabled);

            var underlyingAuthenticator = new Mock<IAuthenticator>();
            underlyingAuthenticator.Setup(u => u.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(true);
            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(leafDeviceId))
                .ReturnsAsync(Option.Some($"{leafDeviceId};{actorDeviceId}"));
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity($"{actorDeviceId}/{Constants.EdgeHubModuleId}"))
                .ReturnsAsync(Option.Some(actorServiceIdentity));

            var authenticator = new DeviceScopeTokenAuthenticator(
                deviceScopeIdentitiesCache.Object,
                iothubHostName,
                edgehubHostName,
                underlyingAuthenticator.Object,
                true,
                true,
                true);

            // Target-identity credentials signed with actor's key (simulates AMQP staged-target bypass)
            var leafIdentity = Mock.Of<IDeviceIdentity>(d => d.DeviceId == leafDeviceId && d.Id == leafDeviceId);
            string forgedTargetToken = GetDeviceToken(iothubHostName, leafDeviceId, actorKey);
            var mismatchedCreds = new TokenCredentials(
                leafIdentity,
                forgedTargetToken,
                string.Empty,
                Option.None<string>(),
                Option.Some($"{leafDeviceId};{actorDeviceId}"),
                false);

            Assert.False(await authenticator.AuthenticateAsync(mismatchedCreds));
            underlyingAuthenticator.Verify(u => u.AuthenticateAsync(It.IsAny<IClientCredentials>()), Times.Never);
        }

        [Fact]
        public async Task AuthenticateTest_DelegatedRejectsBareDeviceAudienceAndPreservesParentOnBehalfOfChildDevice()
        {
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string parentEdgeId = "parentEdge";
            string childEdgeId = "childEdge";
            string parentKey = GetKey();
            var parentServiceIdentity = new ServiceIdentity(
                parentEdgeId,
                Constants.EdgeHubModuleId,
                null,
                new List<string>(),
                "1234",
                Enumerable.Empty<string>(),
                new ServiceAuthentication(new SymmetricKeyAuthentication(parentKey, parentKey)),
                ServiceIdentityStatus.Enabled);

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(childEdgeId))
                .ReturnsAsync(Option.Some($"{childEdgeId};{parentEdgeId}"));
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity($"{parentEdgeId}/{Constants.EdgeHubModuleId}"))
                .ReturnsAsync(Option.Some(parentServiceIdentity));

            var authenticator = new DeviceScopeTokenAuthenticator(
                deviceScopeIdentitiesCache.Object,
                iothubHostName,
                edgehubHostName,
                Mock.Of<IAuthenticator>(),
                true,
                true,
                true);

            var parentIdentity = new ModuleIdentity(iothubHostName, parentEdgeId, Constants.EdgeHubModuleId);

            // Delegated actor presenting a bare device SAS token (missing /modules/$edgeHub) must be rejected
            string bareDeviceToken = GetDeviceToken(iothubHostName, parentEdgeId, parentKey);
            var bareCreds = new TokenCredentials(parentIdentity, bareDeviceToken, string.Empty, Option.None<string>(), Option.Some($"{childEdgeId};{parentEdgeId}"), false);
            Assert.False(await authenticator.AuthenticateAsync(bareCreds));

            // Delegated parent $edgeHub module presenting its canonical module SAS token for child bare device succeeds
            string moduleToken = GetDeviceToken(iothubHostName, parentEdgeId, Constants.EdgeHubModuleId, parentKey);
            var validCreds = new TokenCredentials(parentIdentity, moduleToken, string.Empty, Option.None<string>(), Option.Some($"{childEdgeId};{parentEdgeId}"), false);
            Assert.True(await authenticator.AuthenticateAsync(validCreds));
        }

        [Fact]
        public async Task AuthenticateTest_SelfEdgeHubAndFirstHopSingletonPreservedWithNestingDisabled()
        {
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string edgeId = "edge1";
            string key = GetKey();
            var edgeHubServiceIdentity = new ServiceIdentity(
                edgeId,
                Constants.EdgeHubModuleId,
                null,
                new List<string>(),
                "1234",
                Enumerable.Empty<string>(),
                new ServiceAuthentication(new SymmetricKeyAuthentication(key, key)),
                ServiceIdentityStatus.Enabled);

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity($"{edgeId}/{Constants.EdgeHubModuleId}"))
                .ReturnsAsync(Option.Some(edgeHubServiceIdentity));
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain("leaf1"))
                .ReturnsAsync(Option.Some($"leaf1;{edgeId}"));

            var underlying = new Mock<IAuthenticator>();
            underlying.Setup(u => u.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(true);
            var authenticator = new DeviceScopeTokenAuthenticator(
                deviceScopeIdentitiesCache.Object,
                iothubHostName,
                edgehubHostName,
                underlying.Object,
                true,
                true,
                nestedEdgeEnabled: false);

            var edgeHubIdentity = new ModuleIdentity(iothubHostName, edgeId, Constants.EdgeHubModuleId);
            string token = GetDeviceToken(iothubHostName, edgeId, Constants.EdgeHubModuleId, key);

            // Canonical self-$edgeHub succeeds with nesting disabled
            var selfCreds = new TokenCredentials(edgeHubIdentity, token, string.Empty, Option.None<string>(), Option.Some($"{edgeId}/{Constants.EdgeHubModuleId};{edgeId}"), false);
            Assert.True(await authenticator.AuthenticateAsync(selfCreds));

            // Canonical HTTP first-hop singleton succeeds with nesting disabled
            var firstHopCreds = new TokenCredentials(edgeHubIdentity, token, string.Empty, Option.None<string>(), Option.Some(edgeId), false);
            Assert.True(await authenticator.AuthenticateAsync(firstHopCreds));

            // Foreign singleton is rejected without fallback
            var foreignSingletonCreds = new TokenCredentials(edgeHubIdentity, token, string.Empty, Option.None<string>(), Option.Some("otherEdge"), false);
            Assert.False(await authenticator.AuthenticateAsync(foreignSingletonCreds));

            // Real delegated descendant is rejected when nesting is disabled without fallback
            var delegatedCreds = new TokenCredentials(edgeHubIdentity, token, string.Empty, Option.None<string>(), Option.Some($"leaf1;{edgeId}"), false);
            Assert.False(await authenticator.AuthenticateAsync(delegatedCreds));
            underlying.Verify(u => u.AuthenticateAsync(It.IsAny<IClientCredentials>()), Times.Never);
        }

        [Fact]
        public async Task ReauthenticateTest_OfflineLegacyPersistedDelegatedAndSingletonRecordsRevalidateAndPromoteToV2()
        {
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string actorDeviceId = "edge1";
            string leafDeviceId = "leaf1";
            string directDeviceId = "direct1";
            string actorKey = GetKey();
            string directKey = GetKey();

            var actorServiceIdentity = new ServiceIdentity(
                actorDeviceId,
                Constants.EdgeHubModuleId,
                null,
                new List<string>(),
                "1234",
                Enumerable.Empty<string>(),
                new ServiceAuthentication(new SymmetricKeyAuthentication(actorKey, actorKey)),
                ServiceIdentityStatus.Enabled);
            var directServiceIdentity = new ServiceIdentity(
                directDeviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(new SymmetricKeyAuthentication(directKey, directKey)),
                ServiceIdentityStatus.Enabled);

            var scopeCache = new Mock<IDeviceScopeIdentitiesCache>();
            scopeCache.Setup(d => d.GetAuthChain(leafDeviceId)).ReturnsAsync(Option.Some($"{leafDeviceId};{actorDeviceId}"));
            scopeCache.Setup(d => d.GetServiceIdentity($"{actorDeviceId}/{Constants.EdgeHubModuleId}")).ReturnsAsync(Option.Some(actorServiceIdentity));
            scopeCache.Setup(d => d.GetServiceIdentity(directDeviceId)).ReturnsAsync(Option.Some(directServiceIdentity));

            var storeProvider = new StoreProvider(new InMemoryDbStoreProvider());
            var encryptedStore = new EncryptedStore<string, string>(
                storeProvider.GetEntityStore<string, string>("tokenCredentials"),
                new NullEncryptionProvider());
            var persistedCache = new PersistedTokenCredentialsCache(encryptedStore);

            string actorToken = GetDeviceToken(iothubHostName, actorDeviceId, Constants.EdgeHubModuleId, actorKey);
            string directToken = GetDeviceToken(iothubHostName, directDeviceId, directKey);
            await encryptedStore.Put(leafDeviceId, $"{{\"token\":\"{actorToken}\",\"isUpdatable\":true,\"authChain\":\"{leafDeviceId};{actorDeviceId}\"}}");
            await encryptedStore.Put(directDeviceId, $"{{\"token\":\"{directToken}\",\"isUpdatable\":true,\"authChain\":\"{directDeviceId}\"}}");

            var scopeAuth = new DeviceScopeTokenAuthenticator(scopeCache.Object, iothubHostName, edgehubHostName, Mock.Of<IAuthenticator>(), true, true, true);
            var authenticator = new Authenticator(scopeAuth, Mock.Of<IAuthenticator>(), persistedCache);

            // Rehydrate legacy delegated record and reauthenticate offline using authoritative cached key/ancestry
            var leafIdentity = new DeviceIdentity(iothubHostName, leafDeviceId);
            var legacyDelegated = (await persistedCache.Get(leafIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(legacyDelegated);
            Assert.False(legacyDelegated.HasVerifiedProvenance);
            Assert.True(await authenticator.ReauthenticateAsync(legacyDelegated));

            // Reauthentication succeeds without promoting unverified provenance; fresh AuthenticateAsync promotes to v2.
            var afterReauthDelegated = (await persistedCache.Get(leafIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(afterReauthDelegated);
            Assert.False(afterReauthDelegated.HasVerifiedProvenance);
            Assert.Equal($"{actorDeviceId}/{Constants.EdgeHubModuleId}", afterReauthDelegated.Identity.Id);

            Assert.True(await authenticator.AuthenticateAsync(legacyDelegated));
            var promotedDelegated = (await persistedCache.Get(leafIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(promotedDelegated);
            Assert.True(promotedDelegated.HasVerifiedProvenance);

            // Legacy singleton direct record normalizes, cryptographically revalidates offline, and promotes on fresh AuthenticateAsync
            var directIdentity = new DeviceIdentity(iothubHostName, directDeviceId);
            var legacySingleton = (await persistedCache.Get(directIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(legacySingleton);
            Assert.False(legacySingleton.HasVerifiedProvenance);
            Assert.False(legacySingleton.AuthChain.HasValue);
            Assert.True(await authenticator.ReauthenticateAsync(legacySingleton));

            var afterReauthDirect = (await persistedCache.Get(directIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(afterReauthDirect);
            Assert.False(afterReauthDirect.HasVerifiedProvenance);

            Assert.True(await authenticator.AuthenticateAsync(legacySingleton));
            var promotedDirect = (await persistedCache.Get(directIdentity)).OrDefault() as TokenCredentials;
            Assert.NotNull(promotedDirect);
            Assert.True(promotedDirect.HasVerifiedProvenance);
        }

        [Fact]
        public async Task AuthenticateTest_PartialActorCacheFallbackStripsAuthChainForRealCloudAuthenticator()
        {
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string actorDeviceId = "edgeA";
            string originDeviceId = "edgeOrigin";
            string rootDeviceId = "edgeRoot";

            var scopeCache = new Mock<IDeviceScopeIdentitiesCache>();
            scopeCache.Setup(d => d.GetAuthChain(originDeviceId))
                .ReturnsAsync(Option.Some($"{originDeviceId};{actorDeviceId};{rootDeviceId}"));
            scopeCache.Setup(d => d.GetServiceIdentity($"{actorDeviceId}/{Constants.EdgeHubModuleId}"))
                .ReturnsAsync(Option.None<ServiceIdentity>());

            var cloudProxy = Mock.Of<ICloudProxy>(p => p.IsActive);
            var connectionManager = new Mock<IConnectionManager>();
            connectionManager
                .Setup(c => c.CreateCloudConnectionAsync(It.Is<IClientCredentials>(creds => !creds.AuthChain.HasValue && creds.Identity.Id == $"{actorDeviceId}/{Constants.EdgeHubModuleId}")))
                .ReturnsAsync(Try.Success(cloudProxy));

            var realCloudAuth = new CloudTokenAuthenticator(connectionManager.Object, iothubHostName);
            var scopeAuth = new DeviceScopeTokenAuthenticator(scopeCache.Object, iothubHostName, edgehubHostName, realCloudAuth, true, false, true);

            var actorIdentity = new ModuleIdentity(iothubHostName, actorDeviceId, Constants.EdgeHubModuleId);
            string actorToken = GetDeviceToken(iothubHostName, actorDeviceId, Constants.EdgeHubModuleId, GetKey());
            var delegatedCreds = new TokenCredentials(actorIdentity, actorToken, string.Empty, Option.None<string>(), Option.Some($"{originDeviceId};{actorDeviceId}"), false);

            Assert.True(await scopeAuth.AuthenticateAsync(delegatedCreds));
            connectionManager.Verify(c => c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()), Times.Once);
        }

        [Fact]
        public async Task AuthenticateTest_DelegatedFallbackRejectsCachedDeviceAudienceTokenAndPreservesProtocolSlot()
        {
            string iothubHostName = "testiothub.azure-devices.net";
            string edgehubHostName = "edgehub1";
            string actorDeviceId = "edgeA";
            string originDeviceId = "edgeOrigin";
            string rootDeviceId = "edgeRoot";
            string deviceKey = GetKey();
            string moduleKey = GetKey();

            var actorIdentity = new ModuleIdentity(iothubHostName, actorDeviceId, Constants.EdgeHubModuleId);
            var leafIdentity = new DeviceIdentity(iothubHostName, "leaf1");
            string bareDeviceToken = GetDeviceToken(iothubHostName, actorDeviceId, deviceKey);
            string canonicalModuleToken = GetDeviceToken(iothubHostName, actorDeviceId, Constants.EdgeHubModuleId, moduleKey);
            string protocolModuleToken = GetDeviceToken(iothubHostName, actorDeviceId, Constants.EdgeHubModuleId, GetKey());

            var scopeCache = new Mock<IDeviceScopeIdentitiesCache>();
            scopeCache.Setup(d => d.GetAuthChain(originDeviceId))
                .ReturnsAsync(Option.Some($"{originDeviceId};{actorDeviceId};{rootDeviceId}"));
            scopeCache.Setup(d => d.GetServiceIdentity($"{actorDeviceId}/{Constants.EdgeHubModuleId}"))
                .ReturnsAsync(Option.None<ServiceIdentity>());

            var nestedCache = new NestedCredentialsCache(new NullCredentialsCache());
            // 1. Seed a cached bare device-audience token under actor/$edgeHub (possible via direct allowDeviceAuthForModule):
            await nestedCache.Add(new TokenCredentials(actorIdentity, bareDeviceToken, string.Empty, Option.None<string>(), Option.None<string>(), true));

            var cloudProxy = Mock.Of<ICloudProxy>(p => p.IsActive);
            var connectionManager = new Mock<IConnectionManager>();
            connectionManager
                .Setup(c => c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()))
                .ReturnsAsync(Try.Success(cloudProxy));

            var realCloudAuth = new CloudTokenAuthenticator(connectionManager.Object, iothubHostName);
            var tokenCacheAuth = new TokenCacheAuthenticator(realCloudAuth, nestedCache, iothubHostName, edgehubHostName);
            var scopeAuth = new DeviceScopeTokenAuthenticator(scopeCache.Object, iothubHostName, edgehubHostName, tokenCacheAuth, true, false, true);

            // Delegated request carrying a bare device-audience token MUST be rejected before reaching TokenCacheAuthenticator
            var bareDelegatedCreds = new TokenCredentials(actorIdentity, bareDeviceToken, string.Empty, Option.None<string>(), Option.Some($"{originDeviceId};{actorDeviceId}"), false);
            Assert.False(await scopeAuth.AuthenticateAsync(bareDelegatedCreds));
            connectionManager.Verify(c => c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()), Times.Never);

            // 2. Now seed active renewable protocol credentials for actor/$edgeHub and a delegated child leaf1.
            await nestedCache.Add(new TokenCredentials(actorIdentity, protocolModuleToken, string.Empty, Option.None<string>(), Option.None<string>(), true));
            await nestedCache.Add(new TokenCredentials(actorIdentity, protocolModuleToken, string.Empty, Option.None<string>(), Option.Some($"leaf1;{actorDeviceId}"), true));

            // Canonical delegated HTTP request (IsUpdatable == false) succeeds via partial-actor-cache cloud fallback
            // WITHOUT overwriting actor/$edgeHub's renewable protocol slot or propagating to leaf1.
            var validHttpDelegated = new TokenCredentials(actorIdentity, canonicalModuleToken, string.Empty, Option.None<string>(), Option.Some($"{originDeviceId};{actorDeviceId}"), false);
            Assert.True(await scopeAuth.AuthenticateAsync(validHttpDelegated));
            connectionManager.Verify(c => c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()), Times.Once);

            var actorSlot = (await nestedCache.Get(actorIdentity)).OrDefault() as ITokenCredentials;
            Assert.NotNull(actorSlot);
            Assert.Equal(protocolModuleToken, actorSlot.Token);
            Assert.True(actorSlot.IsUpdatable);

            var leafSlot = (await nestedCache.Get(leafIdentity)).OrDefault() as ITokenCredentials;
            Assert.NotNull(leafSlot);
            Assert.Equal(protocolModuleToken, leafSlot.Token);
            Assert.True(leafSlot.IsUpdatable);
        }

        static string GetDeviceToken(string iothubHostName, string deviceId, string key, TimeSpan timeToLive)
        {
            DateTime startTime = DateTime.UtcNow;
            string audience = WebUtility.UrlEncode($"{iothubHostName}/devices/{deviceId}");
            string expiresOn = SasTokenHelper.BuildExpiresOn(startTime, timeToLive);
            string data = string.Join("\n", new List<string> { audience, expiresOn });
            string signature = Sign(data, key);
            return SasTokenHelper.BuildSasToken(audience, signature, expiresOn);
        }

        static string GetDeviceToken(string iothubHostName, string deviceId, string key)
            => GetDeviceToken(iothubHostName, deviceId, key, TimeSpan.FromHours(1));

        static string GetDeviceToken(string iothubHostName, string deviceId, string moduleId, string key)
        {
            DateTime startTime = DateTime.UtcNow;
            string audience = WebUtility.UrlEncode($"{iothubHostName}/devices/{deviceId}/modules/{moduleId}");
            string expiresOn = SasTokenHelper.BuildExpiresOn(startTime, TimeSpan.FromHours(1));
            string data = string.Join("\n", new List<string> { audience, expiresOn });
            string signature = Sign(data, key);
            return SasTokenHelper.BuildSasToken(audience, signature, expiresOn);
        }

        static string Sign(string requestString, string key)
        {
            using (var algorithm = new HMACSHA256(Convert.FromBase64String(key)))
            {
                return Convert.ToBase64String(algorithm.ComputeHash(Encoding.UTF8.GetBytes(requestString)));
            }
        }

        static string GetKey() => Convert.ToBase64String(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString()));
    }
}
