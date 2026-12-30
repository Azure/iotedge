// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Amqp.Test
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading.Tasks;
    using Microsoft.Azure.Amqp.X509;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Moq;
    using Xunit;
    using TestCertificateHelper = Microsoft.Azure.Devices.Edge.Util.Test.Common.CertificateHelper;

    [Unit]
    public class EdgeX509PrincipalTest
    {
        [Fact]
        public void TestInvalidConstructorInputs_Fails()
        {
            var certificate = TestCertificateHelper.GenerateSelfSignedCert("test moi");
            var chain = new List<X509Certificate2>() { certificate };
            var identity = new X509CertificateIdentity(certificate, true);
            var auth = Mock.Of<IAuthenticator>();
            var cf = Mock.Of<IClientCredentialsFactory>();

            Assert.Throws<ArgumentNullException>(() => new EdgeX509Principal(identity, null, auth, cf));
            Assert.Throws<ArgumentNullException>(() => new EdgeX509Principal(identity, chain, null, cf));
            Assert.Throws<ArgumentNullException>(() => new EdgeX509Principal(identity, chain, auth, null));
        }

        [Fact]
        public void TestValidConstructorInputs_Succeeds()
        {
            var certificate = TestCertificateHelper.GenerateSelfSignedCert("test moi");
            var chain = new List<X509Certificate2>() { certificate };
            var identity = new X509CertificateIdentity(certificate, true);
            var auth = Mock.Of<IAuthenticator>();
            var cf = Mock.Of<IClientCredentialsFactory>();

            Assert.NotNull(new EdgeX509Principal(identity, chain, auth, cf));
        }

        [Fact]
        public async Task TestAuthenticateAsyncWithInvalidId_FailsAsync()
        {
            var certificate = TestCertificateHelper.GenerateSelfSignedCert("test moi");
            var chain = new List<X509Certificate2>() { certificate };
            var identity = new X509CertificateIdentity(certificate, true);
            var auth = Mock.Of<IAuthenticator>();
            var cf = Mock.Of<IClientCredentialsFactory>();

            var principal = new EdgeX509Principal(identity, chain, auth, cf);
            await Assert.ThrowsAsync<ArgumentException>(() => principal.AuthenticateAsync(null, Option.None<string>(), Option.None<string>()));
            await Assert.ThrowsAsync<ArgumentException>(() => principal.AuthenticateAsync(string.Empty, Option.None<string>(), Option.None<string>()));
            await Assert.ThrowsAsync<ArgumentException>(() => principal.AuthenticateAsync("   ", Option.None<string>(), Option.None<string>()));
            Assert.False(await principal.AuthenticateAsync("/   ", Option.None<string>(), Option.None<string>()));
            Assert.False(await principal.AuthenticateAsync("   /", Option.None<string>(), Option.None<string>()));
            Assert.False(await principal.AuthenticateAsync("   /   ", Option.None<string>(), Option.None<string>()));
            Assert.False(await principal.AuthenticateAsync("did/", Option.None<string>(), Option.None<string>()));
            Assert.False(await principal.AuthenticateAsync("did/   ", Option.None<string>(), Option.None<string>()));
            Assert.False(await principal.AuthenticateAsync("/mid", Option.None<string>(), Option.None<string>()));
            Assert.False(await principal.AuthenticateAsync("   /mid", Option.None<string>(), Option.None<string>()));
            Assert.False(await principal.AuthenticateAsync("did/mid/blah", Option.None<string>(), Option.None<string>()));
        }

        [Fact]
        public async Task TestAsyncAuthentionReturnsFalse_FailsAsync()
        {
            var certificate = TestCertificateHelper.GenerateSelfSignedCert("test moi");
            var chain = new List<X509Certificate2>() { certificate };
            var identity = new X509CertificateIdentity(certificate, true);
            var authenticator = Mock.Of<IAuthenticator>();
            var clientCredentialsFactory = Mock.Of<IClientCredentialsFactory>();
            var clientCredentials = Mock.Of<IClientCredentials>();
            var principal = new EdgeX509Principal(identity, chain, authenticator, clientCredentialsFactory);
            string deviceId = "myDid";
            string moduleId = "myMid";

            Mock.Get(clientCredentialsFactory).Setup(
                    f => f.GetWithX509Cert(
                        deviceId,
                        moduleId,
                        string.Empty,
                        certificate,
                        chain,
                        Option.None<string>(),
                        Option.None<string>()))
                .Returns(clientCredentials);
            Mock.Get(authenticator).Setup(a => a.AuthenticateAsync(clientCredentials)).ReturnsAsync(false);

            Assert.False(await principal.AuthenticateAsync($"{deviceId}/{moduleId}", Option.None<string>(), Option.None<string>()));
        }

        [Fact]
        public async Task TestAsyncAuthentionDeviceIdReturnsTrus_SucceedsAsync()
        {
            var certificate = TestCertificateHelper.GenerateSelfSignedCert("test moi");
            var chain = new List<X509Certificate2>() { certificate };
            var identity = new X509CertificateIdentity(certificate, true);
            var authenticator = Mock.Of<IAuthenticator>();
            var clientCredentialsFactory = Mock.Of<IClientCredentialsFactory>();
            var clientCredentials = Mock.Of<IClientCredentials>();
            var principal = new EdgeX509Principal(identity, chain, authenticator, clientCredentialsFactory);
            string deviceId = "myDid";
            string moduleId = string.Empty;

            Mock.Get(clientCredentialsFactory).Setup(
                    f => f.GetWithX509Cert(
                        deviceId,
                        moduleId,
                        string.Empty,
                        certificate,
                        chain,
                        Option.None<string>(),
                        Option.None<string>()))
                .Returns(clientCredentials);
            Mock.Get(authenticator).Setup(a => a.AuthenticateAsync(clientCredentials)).ReturnsAsync(true);

            Assert.True(await principal.AuthenticateAsync($"{deviceId}", Option.None<string>(), Option.None<string>()));
        }

        [Fact]
        public async Task TestAsyncAuthentionModuleIdReturnsTrus_SucceedsAsync()
        {
            var certificate = TestCertificateHelper.GenerateSelfSignedCert("test moi");
            var chain = new List<X509Certificate2>() { certificate };
            var identity = new X509CertificateIdentity(certificate, true);
            var authenticator = Mock.Of<IAuthenticator>();
            var clientCredentialsFactory = Mock.Of<IClientCredentialsFactory>();
            var clientCredentials = Mock.Of<IClientCredentials>();
            var principal = new EdgeX509Principal(identity, chain, authenticator, clientCredentialsFactory);
            string deviceId = "myDid";
            string moduleId = "myMid";

            Mock.Get(clientCredentialsFactory).Setup(
                    f => f.GetWithX509Cert(
                        deviceId,
                        moduleId,
                        string.Empty,
                        certificate,
                        chain,
                        Option.None<string>(),
                        Option.None<string>()))
                .Returns(clientCredentials);
            Mock.Get(authenticator).Setup(a => a.AuthenticateAsync(clientCredentials)).ReturnsAsync(true);

            Assert.True(await principal.AuthenticateAsync($"{deviceId}/{moduleId}", Option.None<string>(), Option.None<string>()));
        }

        [Fact]
        public async Task TestAuthChainIsValidatedAndDropped()
        {
            var certificate = TestCertificateHelper.GenerateSelfSignedCert("test moi");
            var chain = new List<X509Certificate2>() { certificate };
            var identity = new X509CertificateIdentity(certificate, true);
            var authenticator = Mock.Of<IAuthenticator>();
            var clientCredentialsFactory = Mock.Of<IClientCredentialsFactory>();
            var clientCredentials = Mock.Of<IClientCredentials>();
            var principal = new EdgeX509Principal(identity, chain, authenticator, clientCredentialsFactory);

            Mock.Get(clientCredentialsFactory).Setup(
                    f => f.GetWithX509Cert("leaf1", string.Empty, string.Empty, certificate, chain, Option.None<string>(), Option.None<string>()))
                .Returns(clientCredentials);
            Mock.Get(authenticator).Setup(a => a.AuthenticateAsync(clientCredentials)).ReturnsAsync(true);

            Assert.True(await principal.AuthenticateAsync("leaf1", Option.None<string>(), Option.Some("leaf1;edge1")));
            Assert.False(await principal.AuthenticateAsync("leaf1", Option.None<string>(), Option.Some("leaf2;edge1")));
            Mock.Get(clientCredentialsFactory).Verify(
                f => f.GetWithX509Cert(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<X509Certificate2>(), It.IsAny<IList<X509Certificate2>>(), It.IsAny<Option<string>>(), It.Is<Option<string>>(c => c.HasValue)),
                Times.Never);
        }
    }
}
