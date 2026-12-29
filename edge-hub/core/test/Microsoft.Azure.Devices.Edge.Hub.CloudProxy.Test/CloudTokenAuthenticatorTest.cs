// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Test
{
    using System;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Authenticators;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Cloud;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Device;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Moq;
    using Xunit;

    [Unit]
    public class CloudTokenAuthenticatorTest
    {
        const string IotHubHostName = "test.azure-devices.net";

        [Fact]
        public async Task AuthenticateTest()
        {
            // Arrange
            var deviceIdentity = Mock.Of<IDeviceIdentity>(d => d.Id == "d1" && d.DeviceId == "d1");
            IClientCredentials credentials = new TokenCredentials(deviceIdentity, Guid.NewGuid().ToString(), string.Empty, Option.None<string>(), Option.None<string>(), false);
            var cloudProxy = Mock.Of<ICloudProxy>(c => c.OpenAsync() == Task.FromResult(true));
            var connectionManager = Mock.Of<IConnectionManager>(c => c.CreateCloudConnectionAsync(credentials) == Task.FromResult(Try.Success(cloudProxy)));
            IAuthenticator cloudAuthenticator = new CloudTokenAuthenticator(connectionManager, IotHubHostName);

            // Act
            bool isAuthenticated = await cloudAuthenticator.AuthenticateAsync(credentials);

            // Assert
            Assert.True(isAuthenticated);
        }

        [Fact]
        public async Task AuthenticateFailureTest()
        {
            // Arrange
            var deviceIdentity = Mock.Of<IDeviceIdentity>(d => d.Id == "d1" && d.DeviceId == "d1");
            IClientCredentials credentials = new TokenCredentials(deviceIdentity, Guid.NewGuid().ToString(), string.Empty, Option.None<string>(), Option.None<string>(), false);
            var connectionManager = Mock.Of<IConnectionManager>(c => c.CreateCloudConnectionAsync(credentials) == Task.FromResult(Try<ICloudProxy>.Failure(new TimeoutException())));
            IAuthenticator cloudAuthenticator = new CloudTokenAuthenticator(connectionManager, IotHubHostName);

            // Act
            bool isAuthenticated = await cloudAuthenticator.AuthenticateAsync(credentials);

            // Assert
            Assert.False(isAuthenticated);
        }

        [Fact]
        public async Task RejectsAuthChainAndEnforcesAudienceOnReauthenticateTest()
        {
            var deviceIdentity = new DeviceIdentity(IotHubHostName, "d1");
            string matchingToken = TokenHelper.CreateSasToken($"{IotHubHostName}/devices/d1");
            string foreignToken = TokenHelper.CreateSasToken($"{IotHubHostName}/devices/otherDevice");

            var connectionManager = new Mock<IConnectionManager>();
            IAuthenticator cloudAuthenticator = new CloudTokenAuthenticator(connectionManager.Object, IotHubHostName);

            var delegatedCreds = new TokenCredentials(deviceIdentity, matchingToken, string.Empty, Option.None<string>(), Option.Some("d1;edge1"), false);
            Assert.False(await cloudAuthenticator.AuthenticateAsync(delegatedCreds));
            Assert.False(await cloudAuthenticator.ReauthenticateAsync(delegatedCreds));
            connectionManager.Verify(c => c.CreateCloudConnectionAsync(It.IsAny<IClientCredentials>()), Times.Never);

            var wrongAudienceCreds = new TokenCredentials(deviceIdentity, foreignToken, string.Empty, Option.None<string>(), Option.None<string>(), false);
            Assert.False(await cloudAuthenticator.ReauthenticateAsync(wrongAudienceCreds));

            var validDirectCreds = new TokenCredentials(deviceIdentity, matchingToken, string.Empty, Option.None<string>(), Option.None<string>(), false);
            Assert.True(await cloudAuthenticator.ReauthenticateAsync(validDirectCreds));
        }
    }
}
