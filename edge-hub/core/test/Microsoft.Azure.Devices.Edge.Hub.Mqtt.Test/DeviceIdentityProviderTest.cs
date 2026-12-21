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
        [InlineData("leaf1", "leaf1;edge1", true)]
        [InlineData("edge1/$edgeHub", "edge1/$edgeHub;edge1", true)]
        [InlineData("leaf1", "leaf1", true)]
        [InlineData("leaf1", "leaf2;edge1", false)]
        [InlineData("leaf1", "leaf1/mod1;edge1", false)]
        [InlineData("leaf1", "leaf1;edge1/$edgeHub", false)]
        public async Task GetIdentityBindsAuthChainTargetToSessionIdentity(string clientId, string authChain, bool expectAuthenticated)
        {
            string iotHubHostName = "foo.azure-devices.net";
            string sasToken = TokenHelper.CreateSasToken($"{iotHubHostName}/devices/edge1/modules/$edgeHub");
            var authenticator = new Mock<IAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>())).ReturnsAsync(true);
            var deviceIdentityProvider = new DeviceIdentityProvider(authenticator.Object, new MqttUsernameParser(), new ClientCredentialsFactory(new IdentityProvider(iotHubHostName)), Mock.Of<IMetadataStore>(), true);
            string username = $"127.0.0.1/{clientId}/api-version=2018-06-30&auth-chain={Uri.EscapeDataString(authChain)}";

            IDeviceIdentity deviceIdentity = await deviceIdentityProvider.GetAsync(clientId, username, sasToken, null);

            if (expectAuthenticated)
            {
                Assert.Equal(clientId, Assert.IsType<ProtocolGatewayIdentity>(deviceIdentity).Id);
            }
            else
            {
                Assert.Equal(UnauthenticatedDeviceIdentity.Instance, deviceIdentity);
                authenticator.Verify(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>()), Times.Never);
            }
        }

        [Fact]
        [Unit]
        public async Task GetIdentityUsesActorCredentialsOnlyForDelegatedChain()
        {
            string iotHubHostName = "foo.azure-devices.net";
            string sasToken = TokenHelper.CreateSasToken($"{iotHubHostName}/devices/edge1/modules/$edgeHub");
            var authenticated = new List<IClientCredentials>();
            var authenticator = new Mock<IAuthenticator>();
            authenticator.Setup(a => a.AuthenticateAsync(It.IsAny<IClientCredentials>()))
                .Callback<IClientCredentials>(c => authenticated.Add(c))
                .ReturnsAsync(true);
            var deviceIdentityProvider = new DeviceIdentityProvider(authenticator.Object, new MqttUsernameParser(), new ClientCredentialsFactory(new IdentityProvider(iotHubHostName)), Mock.Of<IMetadataStore>(), true);

            await deviceIdentityProvider.GetAsync("leaf1", $"127.0.0.1/leaf1/api-version=2018-06-30&auth-chain={Uri.EscapeDataString("leaf1;edge1")}", sasToken, null);
            await deviceIdentityProvider.GetAsync("edge1/$edgeHub", $"127.0.0.1/edge1/$edgeHub/api-version=2018-06-30&auth-chain={Uri.EscapeDataString("edge1/$edgeHub;edge1")}", sasToken, null);

            Assert.Equal(2, authenticated.Count);
            Assert.Equal("edge1/$edgeHub", authenticated[0].Identity.Id);
            Assert.Equal("leaf1;edge1", authenticated[0].AuthChain.OrDefault());
            Assert.Equal("edge1/$edgeHub", authenticated[1].Identity.Id);
            Assert.False(authenticated[1].AuthChain.HasValue);
        }
    }
}
