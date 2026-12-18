// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Mqtt.Test
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Microsoft.Azure.Devices.ProtocolGateway.Identity;
    using Moq;
    using Xunit;

    public class DeviceIdentityProviderTest
    {
        public static IEnumerable<object[]> GetIdentityProviderInputs()
        {
            string sasToken = TokenHelper.CreateSasToken("TestHub.azure-devices.net/devices/device_2", "AAAAAAAAAAAzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz");
            var certificate = Util.Test.Common.CertificateHelper.GenerateSelfSignedCert("some cert");
            IList<X509Certificate2> chain = new List<X509Certificate2> { certificate };

            yield return new object[]
            {
                "TestHub.azure-devices.net",
                "Device_2",
                $"127.0.0.1/Device_2/api-version=2016-11-14&DeviceClientType={Uri.EscapeDataString("Microsoft.Azure.Devices.Client/1.2.2")}",
                sasToken,
                null,
                null,
                true,
                typeof(ProtocolGatewayIdentity)
            };

            yield return new object[]
            {
                "TestHub.azure-devices.net",
                "Device_1",
                $"127.0.0.1/Device_2/api-version=2016-11-14&DeviceClientType={Uri.EscapeDataString("Microsoft.Azure.Devices.Client/1.2.2")}",
                sasToken,
                null,
                null,
                true,
                typeof(UnauthenticatedDeviceIdentity)
            };

            yield return new object[]
            {
                "TestHub.azure-devices.net",
                "Device_2",
                $"127.0.0.1/Device_2/api-version=2016-11-14&DeviceClientType={Uri.EscapeDataString("Microsoft.Azure.Devices.Client/1.2.2")}",
                sasToken,
                null,
                null,
                false,
                typeof(UnauthenticatedDeviceIdentity)
            };

            yield return new object[]
            {
                "TestHub.azure-devices.net",
                "Device_2",
                $"127.0.0.1/Device_2/api-version=2016-11-14&DeviceClientType={Uri.EscapeDataString("Microsoft.Azure.Devices.Client/1.2.2")}",
                null,
                certificate,
                chain,
                true,
                typeof(ProtocolGatewayIdentity)
            };

            yield return new object[]
            {
                "TestHub.azure-devices.net",
                "Device_1",
                $"127.0.0.1/Device_2/api-version=2016-11-14&DeviceClientType={Uri.EscapeDataString("Microsoft.Azure.Devices.Client/1.2.2")}",
                null,
                certificate,
                chain,
                true,
                typeof(UnauthenticatedDeviceIdentity)
            };

            yield return new object[]
            {
                "TestHub.azure-devices.net",
                "Device_2",
                $"127.0.0.1/Device_2/api-version=2016-11-14&DeviceClientType={Uri.EscapeDataString("Microsoft.Azure.Devices.Client/1.2.2")}",
                null,
                certificate,
                chain,
                false,
                typeof(UnauthenticatedDeviceIdentity)
            };
        }

        [Theory]
        [Integration]
        [MemberData(nameof(GetIdentityProviderInputs))]
        public async Task GetDeviceIdentityTest(
            string iotHubHostName,
            string clientId,
            string username,
            string password,
            X509Certificate2 certificate,
            IList<X509Certificate2> chain,
            bool authRetVal,
            Type expectedType)
        {
            var authenticator = new Mock<IAuthenticator>();
            var metadataStore = Mock.Of<IMetadataStore>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(authRetVal);
            var deviceIdentityProvider = new DeviceIdentityProvider(authenticator.Object, new MqttUsernameParser(), new ClientCredentialsFactory(new IdentityProvider(iotHubHostName)), metadataStore, true);
            if (certificate != null)
            {
                deviceIdentityProvider.RegisterConnectionCertificate(certificate, chain);
            }

            IDeviceIdentity deviceIdentity = await deviceIdentityProvider.GetAsync(clientId, username, password, null);
            Assert.IsAssignableFrom(expectedType, deviceIdentity);
        }

        [Fact]
        [Unit]
        public async Task GetIdentityCertAuthNotEnabled()
        {
            string iotHubHostName = "foo.azure-devices.net";
            var authenticator = new Mock<IAuthenticator>();
            var metadataStore = Mock.Of<IMetadataStore>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(true);
            var deviceIdentityProvider = new DeviceIdentityProvider(authenticator.Object, new MqttUsernameParser(), new ClientCredentialsFactory(new IdentityProvider(iotHubHostName)), metadataStore, false);
            deviceIdentityProvider.RegisterConnectionCertificate(
                Util.Test.Common.CertificateHelper.GenerateSelfSignedCert("cert1"),
                new List<X509Certificate2>
                {
                    Util.Test.Common.CertificateHelper.GenerateSelfSignedCert("cert2")
                });
            IDeviceIdentity deviceIdentity = await deviceIdentityProvider.GetAsync(
                "Device_2",
                $"127.0.0.1/Device_2/api-version=2016-11-14&DeviceClientType={Uri.EscapeDataString("Microsoft.Azure.Devices.Client/1.2.2")}",
                null,
                null);
            Assert.Equal(UnauthenticatedDeviceIdentity.Instance, deviceIdentity);
        }

        [Theory]
        [Unit]
        [InlineData("victim", "127.0.0.1/victim/?api-version=2018-06-30&model-id=dtmi:test:1&auth-chain=leaf1;edge1")]
        [InlineData("victim/mod1", "127.0.0.1/victim/mod1/?api-version=2018-06-30&model-id=dtmi:test:1&auth-chain=leaf1;edge1")]
        [InlineData("Leaf1", "127.0.0.1/Leaf1/?api-version=2018-06-30&model-id=dtmi:test:1&auth-chain=leaf1;edge1")]
        [InlineData("leaf1", "127.0.0.1/leaf1/?api-version=2018-06-30&model-id=dtmi:test:1&auth-chain=;;")]
        [InlineData("leaf1", "127.0.0.1/leaf1/?api-version=2018-06-30&model-id=dtmi:test:1&auth-chain=")]
        [InlineData("leaf1", "127.0.0.1/leaf1/?api-version=2018-06-30&model-id=dtmi:test:1&auth-chain=%20%20")]
        public async Task RejectedAuthChainDoesNotAuthenticateOrWriteMetadataTest(string clientId, string username)
        {
            string iotHubHostName = "foo.azure-devices.net";
            string sasToken = TokenHelper.CreateSasToken($"{iotHubHostName}/devices/edge1/modules/$edgeHub");
            var authenticator = new Mock<IAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(true);
            var metadataStore = new Mock<IMetadataStore>();
            var deviceIdentityProvider = new DeviceIdentityProvider(
                authenticator.Object,
                new MqttUsernameParser(),
                new ClientCredentialsFactory(new IdentityProvider(iotHubHostName)),
                metadataStore.Object,
                true);

            IDeviceIdentity deviceIdentity = await deviceIdentityProvider.GetAsync(clientId, username, sasToken, null);

            Assert.Equal(UnauthenticatedDeviceIdentity.Instance, deviceIdentity);
            authenticator.Verify(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>()), Times.Never);
            metadataStore.Verify(m => m.SetModelId(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            metadataStore.Verify(m => m.SetMetadata(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Util.Option<string>>()), Times.Never);
        }

        [Fact]
        [Unit]
        public async Task ValidOnBehalfOfAndCanonicalSelfEdgeHubArePreservedTest()
        {
            string iotHubHostName = "foo.azure-devices.net";
            string actorToken = TokenHelper.CreateSasToken($"{iotHubHostName}/devices/edge1/modules/$edgeHub");
            IClientCredentials captured = null;
            var authenticator = new Mock<IAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>()))
                .Callback<IClientCredentials>(c => captured = c)
                .ReturnsAsync(true);
            var metadataStore = new Mock<IMetadataStore>();
            var provider = new DeviceIdentityProvider(
                authenticator.Object,
                new MqttUsernameParser(),
                new ClientCredentialsFactory(new IdentityProvider(iotHubHostName)),
                metadataStore.Object,
                true);

            // Delegated OnBehalfOf leaf1 via edge1
            IDeviceIdentity leafIdentity = await provider.GetAsync(
                "leaf1",
                "127.0.0.1/leaf1/?api-version=2018-06-30&model-id=dtmi:leaf:1&auth-chain=leaf1;edge1",
                actorToken,
                null);
            Assert.IsType<ProtocolGatewayIdentity>(leafIdentity);
            Assert.Equal("leaf1", leafIdentity.Id);
            Assert.Equal("edge1/$edgeHub", captured.Identity.Id);
            Assert.Equal("leaf1;edge1", captured.AuthChain.OrDefault());
            metadataStore.Verify(m => m.SetMetadata("leaf1", string.Empty, Util.Option.Some("dtmi:leaf:1")), Times.Once);

            // Canonical self-$edgeHub normalized to direct proof
            captured = null;
            IDeviceIdentity selfIdentity = await provider.GetAsync(
                "edge1/$edgeHub",
                $"127.0.0.1/edge1/$edgeHub/?api-version=2018-06-30&auth-chain={Uri.EscapeDataString("edge1/$edgeHub;edge1")}",
                actorToken,
                null);
            Assert.IsType<ProtocolGatewayIdentity>(selfIdentity);
            Assert.Equal("edge1/$edgeHub", selfIdentity.Id);
            Assert.Equal("edge1/$edgeHub", captured.Identity.Id);
            Assert.False(captured.AuthChain.HasValue);
        }
    }
}
