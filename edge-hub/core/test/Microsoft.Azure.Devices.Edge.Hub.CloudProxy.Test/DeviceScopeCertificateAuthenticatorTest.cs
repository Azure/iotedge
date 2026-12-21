// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Test
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Authenticators;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Device;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity.Service;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Moq;
    using Xunit;
    using TestCertificateHelper = Microsoft.Azure.Devices.Edge.Util.Test.Common.CertificateHelper;

    [Unit]
    public class DeviceScopeCertificateAuthenticatorTest
    {
        static readonly IAuthenticator UnderlyingAuthenticator = new NullAuthenticator();

        [Fact]
        public void DeviceScopeCertificateAuthenticatorNullArgumentsThrows()
        {
            var deviceScopeIdentitiesCache = Mock.Of<IDeviceScopeIdentitiesCache>();
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>();

            Assert.Throws<ArgumentNullException>(() => new DeviceScopeCertificateAuthenticator(null, UnderlyingAuthenticator, trustBundle, true));
            Assert.Throws<ArgumentNullException>(() => new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache, null, trustBundle, true));
            Assert.Throws<ArgumentNullException>(() => new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache, UnderlyingAuthenticator, null, true));
        }

        [Fact]
        public async Task AuthenticateAsyncWithNonX509CredsFails()
        {
            var deviceScopeIdentitiesCache = Mock.Of<IDeviceScopeIdentitiesCache>();
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>();
            IClientCredentials clientCredentials = Mock.Of<IClientCredentials>();
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache, UnderlyingAuthenticator, trustBundle, true);

            Assert.False(await authenticator.AuthenticateAsync(clientCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithDeviceThumbprintX509InScopeCacheSucceeds()
        {
            string deviceId = "d1";
            var primaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("primo");
            var primaryClientCertChain = new List<X509Certificate2>() { primaryCertificate };
            var secondaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("secondo");
            var secondaryClientCertChain = new List<X509Certificate2>() { secondaryCertificate };

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>();
            var primaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == primaryCertificate && c.ClientCertificateChain == primaryClientCertChain);

            var secondaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == secondaryCertificate && c.ClientCertificateChain == secondaryClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(new X509ThumbprintAuthentication(primaryCertificate.Thumbprint, secondaryCertificate.Thumbprint)),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(serviceIdentity));
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(deviceId));

            // Assert
            Assert.True(await authenticator.AuthenticateAsync(primaryCredentials));
            Assert.True(await authenticator.AuthenticateAsync(secondaryCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithDeviceThumbprintX509InScopeCacheSucceedsWithCACert()
        {
            string deviceId = "d1";
            var primaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("primo", true);
            var primaryClientCertChain = new List<X509Certificate2>() { primaryCertificate };
            var secondaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("secondo", true);
            var secondaryClientCertChain = new List<X509Certificate2>() { secondaryCertificate };

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>();
            var primaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == primaryCertificate && c.ClientCertificateChain == primaryClientCertChain);

            var secondaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == secondaryCertificate && c.ClientCertificateChain == secondaryClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(new X509ThumbprintAuthentication(primaryCertificate.Thumbprint, secondaryCertificate.Thumbprint)),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(serviceIdentity));
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(deviceId));

            // Assert
            Assert.True(await authenticator.AuthenticateAsync(primaryCredentials));
            Assert.True(await authenticator.AuthenticateAsync(secondaryCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithDeviceThumbprintX509MismatchInScopeCacheFails()
        {
            string deviceId = "d1";
            var primaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("primo");
            var primaryClientCertChain = new List<X509Certificate2>() { primaryCertificate };
            var secondaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("secondo");
            var secondaryClientCertChain = new List<X509Certificate2>() { secondaryCertificate };

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>();
            var primaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == primaryCertificate && c.ClientCertificateChain == primaryClientCertChain);

            var secondaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == secondaryCertificate && c.ClientCertificateChain == secondaryClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(new X509ThumbprintAuthentication("7A57E1E55", "DECAF")),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(serviceIdentity));

            // Assert
            Assert.False(await authenticator.AuthenticateAsync(primaryCredentials));
            Assert.False(await authenticator.AuthenticateAsync(secondaryCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithDeviceThumbprintX509NotInScopeCacheFails()
        {
            string deviceId = "d1";
            var primaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("primo");
            var primaryClientCertChain = new List<X509Certificate2>() { primaryCertificate };
            var secondaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("secondo");
            var secondaryClientCertChain = new List<X509Certificate2>() { secondaryCertificate };

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>();
            var primaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == primaryCertificate && c.ClientCertificateChain == primaryClientCertChain);

            var secondaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == secondaryCertificate && c.ClientCertificateChain == secondaryClientCertChain);

            // setup identity for another device id
            var serviceIdentity = new ServiceIdentity(
                "some_other_device",
                "1234",
                new string[0],
                new ServiceAuthentication(new X509ThumbprintAuthentication(primaryCertificate.Thumbprint, secondaryCertificate.Thumbprint)),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == "some_other_device"))).ReturnsAsync(Option.Some(serviceIdentity));

            // Assert
            Assert.False(await authenticator.AuthenticateAsync(primaryCredentials));
            Assert.False(await authenticator.AuthenticateAsync(secondaryCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithDeviceThumbprintX509InconsistentAuthInScopeCacheFails()
        {
            string deviceId = "d1";
            var primaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("primo");
            var primaryClientCertChain = new List<X509Certificate2>() { primaryCertificate };
            var secondaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("secondo");
            var secondaryClientCertChain = new List<X509Certificate2>() { secondaryCertificate };

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>();
            var primaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == primaryCertificate && c.ClientCertificateChain == primaryClientCertChain);

            var secondaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == secondaryCertificate && c.ClientCertificateChain == secondaryClientCertChain);

            string key = GetKey();
            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(new SymmetricKeyAuthentication(key, GetKey())),
                ServiceIdentityStatus.Enabled);

            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(serviceIdentity));

            // Assert
            Assert.False(await authenticator.AuthenticateAsync(secondaryCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithDeviceCAX509InScopeCacheSucceeds()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> issuedClientCertChain = new List<X509Certificate2>() { caCert };
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>() { caCert };
            string deviceId = "MyIssuedTestClient";

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            var clientCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == issuedClientCert && c.ClientCertificateChain == issuedClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(ServiceAuthenticationType.CertificateAuthority),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(serviceIdentity));
            deviceScopeIdentitiesCache.Setup(d => d.GetAuthChain(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(deviceId));

            Assert.True(await authenticator.AuthenticateAsync(clientCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithDeviceCAX509NotInScopeCacheFails()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> issuedClientCertChain = new List<X509Certificate2>() { caCert };
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>() { caCert };
            string deviceId = "MyIssuedTestClient";
            string someOtherDeviceId = "some other device id";

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            var clientCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == issuedClientCert && c.ClientCertificateChain == issuedClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                someOtherDeviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(ServiceAuthenticationType.CertificateAuthority),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == someOtherDeviceId))).ReturnsAsync(Option.Some(serviceIdentity));

            Assert.False(await authenticator.AuthenticateAsync(clientCredentials));
        }

        [Theory]
        [InlineData("device1, OU=\"site, CN=device2, floor\"")]
        [InlineData("device1, O=\"site, CN=device2, floor\"")]
        public async Task AuthenticateAsyncWithDeviceCAX509BindsActualCommonName(string subjectName)
        {
            var notBefore = DateTime.Now.AddDays(-1);
            var notAfter = DateTime.Now.AddDays(1);
            using (X509Certificate2 caCert = TestCertificateHelper.GenerateSelfSignedCert("TestCA", notBefore, notAfter, true))
            using (X509Certificate2 clientCert = TestCertificateHelper.GenerateCertificate(subjectName, notBefore, notAfter, caCert, false, null, null))
            {
                IList<X509Certificate2> chain = new List<X509Certificate2>() { caCert };
                var cache = new Mock<IDeviceScopeIdentitiesCache>();
                var authenticator = new DeviceScopeCertificateAuthenticator(cache.Object, UnderlyingAuthenticator, chain, true, true);

                foreach (string deviceId in new[] { "device2", "device1" })
                {
                    var serviceIdentity = new ServiceIdentity(
                        deviceId,
                        "1234",
                        Array.Empty<string>(),
                        new ServiceAuthentication(ServiceAuthenticationType.CertificateAuthority),
                        ServiceIdentityStatus.Enabled);
                    cache.Setup(c => c.GetServiceIdentity(deviceId)).ReturnsAsync(Option.Some(serviceIdentity));
                    cache.Setup(c => c.GetAuthChain(deviceId)).ReturnsAsync(Option.Some(deviceId));
                    var credentials = Mock.Of<ICertificateCredentials>(
                        c => c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                            && c.AuthenticationType == AuthenticationType.X509Cert
                            && c.ClientCertificate == clientCert && c.ClientCertificateChain == chain);

                    Assert.Equal(deviceId == "device1", await authenticator.AuthenticateAsync(credentials));
                }
            }
        }

        [Fact]
        public async Task AuthenticateAsyncWithDeviceCAX509ExpiredCertInScopeCacheFails()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.Subtract(TimeSpan.FromDays(1));
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> issuedClientCertChain = new List<X509Certificate2>() { caCert };
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>() { caCert };
            string deviceId = "MyIssuedTestClient";

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            var clientCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == issuedClientCert && c.ClientCertificateChain == issuedClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(ServiceAuthenticationType.CertificateAuthority),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(serviceIdentity));

            Assert.False(await authenticator.AuthenticateAsync(clientCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithDeviceCAX509FutureValidCertInScopeCacheFails()
        {
            var notBefore = DateTime.Now.AddYears(1);
            var notAfter = DateTime.Now.AddYears(2);

            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> issuedClientCertChain = new List<X509Certificate2>() { caCert };
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>() { caCert };
            string deviceId = "MyIssuedTestClient";

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            var clientCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == issuedClientCert && c.ClientCertificateChain == issuedClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(ServiceAuthenticationType.CertificateAuthority),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(serviceIdentity));

            Assert.False(await authenticator.AuthenticateAsync(clientCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithDeviceCAX509CATrueInScopeCacheFails()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);

            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, true, null, null);
            IList<X509Certificate2> issuedClientCertChain = new List<X509Certificate2>() { caCert };
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>() { caCert };
            string deviceId = "MyIssuedTestClient";

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            var clientCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == issuedClientCert && c.ClientCertificateChain == issuedClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(ServiceAuthenticationType.CertificateAuthority),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(serviceIdentity));

            Assert.False(await authenticator.AuthenticateAsync(clientCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithMismatchDeviceIDCAX509InScopeCacheFails()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> issuedClientCertChain = new List<X509Certificate2>() { caCert };
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>() { caCert };
            string deviceId = "different from CN";

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            var clientCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == issuedClientCert && c.ClientCertificateChain == issuedClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(ServiceAuthenticationType.CertificateAuthority),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(serviceIdentity));

            Assert.False(await authenticator.AuthenticateAsync(clientCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithEmptyChainDeviceCAX509InScopeCacheFails()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> issuedClientCertChain = new List<X509Certificate2>() { }; // empty chain supplied
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>() { caCert };
            string deviceId = "different from CN";

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            var clientCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == issuedClientCert && c.ClientCertificateChain == issuedClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(ServiceAuthenticationType.CertificateAuthority),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(serviceIdentity));

            Assert.False(await authenticator.AuthenticateAsync(clientCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithInvalidChainDeviceCAX509InScopeCacheFails()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var otherCaCert = TestCertificateHelper.GenerateSelfSignedCert("MyOtherTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> issuedClientCertChain = new List<X509Certificate2>() { otherCaCert }; // invalid chain supplied
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>() { caCert };
            string deviceId = "different from CN";

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            var clientCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == issuedClientCert && c.ClientCertificateChain == issuedClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(ServiceAuthenticationType.CertificateAuthority),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == deviceId))).ReturnsAsync(Option.Some(serviceIdentity));

            Assert.False(await authenticator.AuthenticateAsync(clientCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithModuleThumbprintX509InScopeCacheFails()
        {
            string deviceId = "d1";
            string moduleId = "m1";
            string identity = FormattableString.Invariant($"{deviceId}/{moduleId}");
            var primaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("primo");
            var primaryClientCertChain = new List<X509Certificate2>() { primaryCertificate };
            var secondaryCertificate = TestCertificateHelper.GenerateSelfSignedCert("secondo");
            var secondaryClientCertChain = new List<X509Certificate2>() { secondaryCertificate };

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>();
            var primaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IModuleIdentity>(
                        i => i.DeviceId == deviceId && i.ModuleId == moduleId
                                                    && i.Id == identity)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == primaryCertificate && c.ClientCertificateChain == primaryClientCertChain);

            var secondaryCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IModuleIdentity>(
                        i => i.DeviceId == deviceId && i.ModuleId == moduleId
                                                    && i.Id == identity)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == secondaryCertificate && c.ClientCertificateChain == secondaryClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                moduleId,
                "e1",
                new List<string>(),
                "1234",
                new string[0],
                new ServiceAuthentication(new X509ThumbprintAuthentication(primaryCertificate.Thumbprint, secondaryCertificate.Thumbprint)),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == identity))).ReturnsAsync(Option.Some(serviceIdentity));

            // Assert
            Assert.False(await authenticator.AuthenticateAsync(primaryCredentials));
            Assert.False(await authenticator.AuthenticateAsync(secondaryCredentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithModuleCAX509InScopeCacheFails()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> issuedClientCertChain = new List<X509Certificate2>() { caCert };
            IList<X509Certificate2> trustBundle = new List<X509Certificate2>() { caCert };
            string deviceId = "d1";
            string moduleId = "MyIssuedTestClient";
            string identity = FormattableString.Invariant($"{deviceId}/{moduleId}");

            var deviceScopeIdentitiesCache = new Mock<IDeviceScopeIdentitiesCache>();
            var clientCredentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IModuleIdentity>(
                        i => i.DeviceId == deviceId && i.ModuleId == moduleId
                                                    && i.Id == identity)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == issuedClientCert && c.ClientCertificateChain == issuedClientCertChain);

            var serviceIdentity = new ServiceIdentity(
                deviceId,
                moduleId,
                "e1",
                new List<string>(),
                "1234",
                new string[0],
                new ServiceAuthentication(ServiceAuthenticationType.CertificateAuthority),
                ServiceIdentityStatus.Enabled);
            var authenticator = new DeviceScopeCertificateAuthenticator(deviceScopeIdentitiesCache.Object, UnderlyingAuthenticator, trustBundle, true);
            deviceScopeIdentitiesCache.Setup(d => d.GetServiceIdentity(It.Is<string>(i => i == identity))).ReturnsAsync(Option.Some(serviceIdentity));

            Assert.False(await authenticator.AuthenticateAsync(clientCredentials));
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task AuthenticateAsyncWithDeviceCAX509RejectsLocalEdgeCaIssuedCert(bool issuedByLocalEdgeCa, bool expected)
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var otherCa = TestCertificateHelper.GenerateSelfSignedCert("OtherEdgeCA", notBefore, notAfter, true);
            string deviceId = "MyIssuedTestClient";
            var issuedClientCert = TestCertificateHelper.GenerateCertificate(deviceId, notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> chain = new List<X509Certificate2>() { caCert };
            var credentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == issuedClientCert && c.ClientCertificateChain == chain);
            var serviceIdentity = new ServiceIdentity(deviceId, "1234", new string[0], new ServiceAuthentication(ServiceAuthenticationType.CertificateAuthority), ServiceIdentityStatus.Enabled);
            var cache = new Mock<IDeviceScopeIdentitiesCache>();
            cache.Setup(d => d.GetServiceIdentity(deviceId)).ReturnsAsync(Option.Some(serviceIdentity));
            cache.Setup(d => d.GetAuthChain(deviceId)).ReturnsAsync(Option.Some(deviceId));
            var authenticator = new DeviceScopeCertificateAuthenticator(cache.Object, UnderlyingAuthenticator, chain, true, true, Option.Some(issuedByLocalEdgeCa ? caCert : otherCa));

            Assert.Equal(expected, await authenticator.AuthenticateAsync(credentials));
        }

        [Fact]
        public async Task AuthenticateAsyncWithDeviceThumbprintX509IgnoresLocalEdgeCa()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            string deviceId = "d1";
            var issuedClientCert = TestCertificateHelper.GenerateCertificate(deviceId, notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> chain = new List<X509Certificate2>() { caCert };
            var credentials = Mock.Of<ICertificateCredentials>(
                c =>
                    c.Identity == Mock.Of<IDeviceIdentity>(i => i.DeviceId == deviceId && i.Id == deviceId)
                    && c.AuthenticationType == AuthenticationType.X509Cert
                    && c.ClientCertificate == issuedClientCert && c.ClientCertificateChain == chain);
            var serviceIdentity = new ServiceIdentity(
                deviceId,
                "1234",
                new string[0],
                new ServiceAuthentication(new X509ThumbprintAuthentication(issuedClientCert.Thumbprint, issuedClientCert.Thumbprint)),
                ServiceIdentityStatus.Enabled);
            var cache = new Mock<IDeviceScopeIdentitiesCache>();
            cache.Setup(d => d.GetServiceIdentity(deviceId)).ReturnsAsync(Option.Some(serviceIdentity));
            cache.Setup(d => d.GetAuthChain(deviceId)).ReturnsAsync(Option.Some(deviceId));
            var authenticator = new DeviceScopeCertificateAuthenticator(cache.Object, UnderlyingAuthenticator, chain, true, true, Option.Some(caCert));

            Assert.True(await authenticator.AuthenticateAsync(credentials));
        }

        static string GetKey() => Convert.ToBase64String(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString()));
    }
}
