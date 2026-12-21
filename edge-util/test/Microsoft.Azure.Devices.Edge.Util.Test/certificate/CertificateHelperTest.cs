// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Util.Test.Certificate
{
    using System;
    using System.Collections.Generic;
    using System.Formats.Asn1;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using Microsoft.Azure.Devices.Edge.Util.Edged;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Xunit;
    using CertificateHelper = Microsoft.Azure.Devices.Edge.Util.CertificateHelper;
    using TestCertificateHelper = Microsoft.Azure.Devices.Edge.Util.Test.Common.CertificateHelper;

    [Unit]
    public class CertificateHelperTest
    {
        [Theory]
        [InlineData("CN=device1", "device1", true)]
        [InlineData("CN=device1", "Device1", false)]
        [InlineData("CN=device1, OU=\"site, CN=device2, floor\"", "device2", false)]
        [InlineData("CN=device1, OU=\"site, CN=device2, floor\"", "device1", true)]
        [InlineData("CN=device1, O=\"site, CN=device2, floor\"", "device2", false)]
        [InlineData("CN=device1, O=\"site, CN=device2, floor\"", "device1", true)]
        [InlineData("CN=\"device,1=main\", O=site", "device,1=main", true)]
        [InlineData("CN=\"device=1\"", "device", false)]
        [InlineData("O=device1", "device1", false)]
        [InlineData("O=\"site, CN=device1, floor\"", "device1", false)]
        [InlineData("CN=device1, CN=device2", "device1", false)]
        [InlineData("CN=device1, CN=device2", "device2", false)]
        [InlineData("CN=device1, CN=device1", "device1", false)]
        public void ValidateCommonNameUsesOnlyUnambiguousSubjectAttribute(string subject, string commonName, bool expected)
        {
            AssertCommonName(new X500DistinguishedName(subject), commonName, expected);
        }

        [Theory]
        [InlineData("2.5.4.3", "device1", "2.5.4.11", "site", false, "device1", true)]
        [InlineData("2.5.4.10", "site", "2.5.4.11", "floor", true, "device1", true)]
        [InlineData("2.5.4.3", "device1", "2.5.4.3", "device2", false, "device2", false)]
        public void ValidateCommonNameHandlesMultiValuedRdn(string firstOid, string firstValue, string secondOid, string secondValue, bool separateCommonName, string commonName, bool expected)
        {
            // Encode the RDN directly because distinguished-name text parsing varies by platform.
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                using (writer.PushSetOf())
                {
                    WriteSubjectAttribute(writer, firstOid, firstValue);
                    WriteSubjectAttribute(writer, secondOid, secondValue);
                }

                if (separateCommonName)
                {
                    using (writer.PushSetOf())
                    {
                        WriteSubjectAttribute(writer, "2.5.4.3", commonName);
                    }
                }
            }

            AssertCommonName(new X500DistinguishedName(writer.Encode()), commonName, expected);
        }

        [Theory]
        [InlineData(UniversalTagNumber.UTF8String, "device1", true)]
        [InlineData(UniversalTagNumber.PrintableString, "device1", true)]
        [InlineData(UniversalTagNumber.T61String, "device1", true)]
        [InlineData(UniversalTagNumber.BMPString, "device1", true)]
        [InlineData(UniversalTagNumber.UTF8String, "", false)]
        public void ValidateCommonNameDecodesSubjectValue(UniversalTagNumber encoding, string commonName, bool expected)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            using (writer.PushSetOf())
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("2.5.4.3");
                writer.WriteCharacterString(encoding, commonName);
            }

            AssertCommonName(new X500DistinguishedName(writer.Encode()), commonName, expected);
        }

        [Theory]
        [InlineData(new byte[] { 0x04, 0x01, 0x31 })]
        [InlineData(new byte[] { 0x0C, 0x01, 0xFF })]
        [InlineData(new byte[] { 0x80, 0x01, 0x31 })]
        public void GetCommonNameFromSubjectRejectsInvalidSubjectValue(byte[] encodedValue)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            using (writer.PushSetOf())
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("2.5.4.3");
                writer.WriteEncodedValue(encodedValue);
            }

            // Certificate loading can reject these values before the subject parser runs.
            Assert.False(CertificateHelper.GetCommonNameFromSubject(new X500DistinguishedName(writer.Encode())).HasValue);
        }

        [Fact]
        public void GetThumbprintNullCertThrows()
        {
            Assert.Throws<ArgumentNullException>(() => CertificateHelper.GetSha256Thumbprint(null));
        }

        [Fact]
        public void BuildCertificateListSuccess()
        {
            X509Certificate2 cert = TestCertificateHelper.GenerateSelfSignedCert("top secret");
            (IList<X509Certificate2> certs, Option<string> errors) = CertificateHelper.BuildCertificateList(cert, Option.None<IList<X509Certificate2>>());
            Assert.True(certs.Count == 1);
            Assert.False(errors.HasValue);
        }

        [Fact]
        public void ValidateCertNullArgumentsThrows()
        {
            var trustedCACerts = Option.None<IList<X509Certificate2>>();
            X509Certificate2 cert = TestCertificateHelper.GenerateSelfSignedCert("top secret");
            Assert.Throws<ArgumentNullException>(() => CertificateHelper.ValidateCert(null, Array.Empty<X509Certificate2>(), trustedCACerts));
            Assert.Throws<ArgumentNullException>(() => CertificateHelper.ValidateCert(cert, null, trustedCACerts));
        }

        [Fact]
        public void ValidateCertSuccess()
        {
            var trustedCACerts = Option.None<IList<X509Certificate2>>();
            X509Certificate2 cert = TestCertificateHelper.GenerateSelfSignedCert("top secret");
            (bool validated, Option<string> errors) = CertificateHelper.ValidateCert(cert, new[] { cert }, trustedCACerts);
            Assert.True(validated);
            Assert.False(errors.HasValue);
        }

        [Fact]
        public void ValidateCertNoMatchFailure()
        {
            X509Certificate2 cert = TestCertificateHelper.GenerateSelfSignedCert("top secret");
            X509Certificate2 root = TestCertificateHelper.GenerateSelfSignedCert("root");
            IList<X509Certificate2> ca = new List<X509Certificate2>() { root };
            (bool validated, Option<string> errors) = CertificateHelper.ValidateCert(cert, new[] { cert }, Option.Some(ca));
            Assert.False(validated);
            Assert.True(errors.HasValue);
        }

        [Fact]
        public void ClientCertCallbackNullArgumentThrows()
        {
            var trustedCACerts = Option.None<IList<X509Certificate2>>();
            X509Certificate2 cert = TestCertificateHelper.GenerateSelfSignedCert("top secret");
            Assert.Throws<ArgumentNullException>(
                () =>
                    CertificateHelper.ValidateClientCert(null, new List<X509Certificate2>(), trustedCACerts, Logger.Factory.CreateLogger("something")));
            Assert.Throws<ArgumentNullException>(
                () =>
                    CertificateHelper.ValidateClientCert(cert, null, trustedCACerts, Logger.Factory.CreateLogger("something")));
        }

        [Fact]
        public void ClientCertCallbackNoCaCertsFails()
        {
            X509Certificate2 cert = TestCertificateHelper.GenerateSelfSignedCert("top secret");
            IList<X509Certificate2> ca = new List<X509Certificate2>();
            var trustedCACerts = Option.Some(ca);
            Assert.False(CertificateHelper.ValidateClientCert(cert, new List<X509Certificate2>(), trustedCACerts, Logger.Factory.CreateLogger("something")));
        }

        [Fact]
        public void ExtractCertsNullArgumentFails()
        {
            Assert.Throws<ArgumentException>(() => CertificateHelper.ExtractCertsFromPem(null));
            Assert.Throws<ArgumentException>(() => CertificateHelper.ExtractCertsFromPem(string.Empty));
        }

        [Fact]
        public void GetServerCertificateAndChainFromFileRaisesArgExceptionWithInvalidCertFile()
        {
            string testFile = Path.GetRandomFileName();
            Assert.Throws<ArgumentException>(() => CertificateHelper.GetServerCertificateAndChainFromFile(null, testFile));
            Assert.Throws<ArgumentException>(() => CertificateHelper.GetServerCertificateAndChainFromFile(string.Empty, testFile));
            Assert.Throws<ArgumentException>(() => CertificateHelper.GetServerCertificateAndChainFromFile("   ", testFile));
        }

        [Fact]
        public void GetServerCertificateAndChainFromFileRaisesArgExceptionWithInvalidPrivateKeyFile()
        {
            string testFile = Path.GetRandomFileName();
            Assert.Throws<ArgumentException>(() => CertificateHelper.GetServerCertificateAndChainFromFile(testFile, null));
            Assert.Throws<ArgumentException>(() => CertificateHelper.GetServerCertificateAndChainFromFile(testFile, string.Empty));
            Assert.Throws<ArgumentException>(() => CertificateHelper.GetServerCertificateAndChainFromFile(testFile, "   "));
        }

        [Fact]
        public void ParseTrustedBundleFromFileRaisesExceptionWithInvalidTBFile()
        {
            string testFile = Path.GetRandomFileName();
            Assert.Throws<ArgumentException>(() => CertificateHelper.ParseTrustedBundleFromFile(null));
            Assert.Throws<ArgumentException>(() => CertificateHelper.ParseTrustedBundleFromFile(string.Empty));
            Assert.Throws<ArgumentException>(() => CertificateHelper.ParseTrustedBundleFromFile("   "));
            Assert.Throws<ArgumentException>(() => CertificateHelper.ParseTrustedBundleFromFile(testFile));
        }

        [Fact]
        public void ParseTrustBundleNullResponseRaisesException()
        {
            string response = null;
            Assert.Throws<ArgumentNullException>(() => CertificateHelper.ParseTrustedBundleCerts(response));
        }

        [Fact]
        public void ParseTrustBundleEmptyResponseReturnsEmptyList()
        {
            string trustBundle = "  ";
            IEnumerable<X509Certificate2> certs = CertificateHelper.ParseTrustedBundleCerts(trustBundle);
            Assert.Empty(certs);
        }

        [Fact]
        public void ParseTrustBundleInvalidResponseReturnsEmptyList()
        {
            string trustBundle = "somewhere over the rainbow";
            IEnumerable<X509Certificate2> certs = CertificateHelper.ParseTrustedBundleCerts(trustBundle);
            Assert.Empty(certs);
        }

        [Fact]
        public void ParseTrustBundleResponseWithOneCertReturnsNonEmptyList()
        {
            string trustBundle = $"{TestCertificateHelper.CertificatePem}\n";
            IEnumerable<X509Certificate2> certs = CertificateHelper.ParseTrustedBundleCerts(trustBundle);
            Assert.Single(certs);
        }

        [Fact]
        public void ParseTrustBundleResponseWithMultipleCertReturnsNonEmptyList()
        {
            string trustBundle = $"{TestCertificateHelper.CertificatePem}\n{TestCertificateHelper.CertificatePem}";
            IEnumerable<X509Certificate2> certs = CertificateHelper.ParseTrustedBundleCerts(trustBundle);
            Assert.Equal(2, certs.Count());
        }

        [Fact]
        public void ParseCertificatesSingleShouldReturnCetificate()
        {
            IList<string> pemCerts = CertificateHelper.ParsePemCerts(TestCertificateHelper.CertificatePem);
            IEnumerable<X509Certificate2> certs = CertificateHelper.GetCertificatesFromPem(pemCerts);

            Assert.Single(certs);
        }

        [Fact]
        public void ParseCertificatesMultipleCertsShouldReturnCetificates()
        {
            IList<string> pemCerts = CertificateHelper.ParsePemCerts(TestCertificateHelper.CertificatePem + TestCertificateHelper.CertificatePem);
            IEnumerable<X509Certificate2> certs = CertificateHelper.GetCertificatesFromPem(pemCerts);

            Assert.Equal(2, certs.Count());
        }

        [Fact]
        public void ParseCertificatesWithNonCertificatesEntriesShouldReturnCetificates()
        {
            IList<string> pemCerts = CertificateHelper.ParsePemCerts(TestCertificateHelper.CertificatePem + TestCertificateHelper.CertificatePem + "test");
            IEnumerable<X509Certificate2> certs = CertificateHelper.GetCertificatesFromPem(pemCerts);

            Assert.Equal(2, certs.Count());
        }

        [Fact]
        public void ParseCertificatesNoCertificatesEntriesShouldReturnNoCetificates()
        {
            IList<string> pemCerts = CertificateHelper.ParsePemCerts("test");
            IEnumerable<X509Certificate2> certs = CertificateHelper.GetCertificatesFromPem(pemCerts);

            Assert.Empty(certs);
        }

        [Fact]
        public void ParseCertificatesResponseInvalidCertificateShouldThrow()
        {
            ServerCertificateResponse cert = new ServerCertificateResponse() { Certificate = "InvalidCert" };
            Assert.Throws<InvalidOperationException>(() => CertificateHelper.ParseCertificateResponse(cert));
        }

        [Fact]
        public void ParseCertificatesResponseInvalidKeyShouldThrow()
        {
            var response = new ServerCertificateResponse()
            {
                Certificate = TestCertificateHelper.CertificatePem,
                PrivateKey = "InvalidKey"
            };

            Assert.Throws<InvalidOperationException>(() => CertificateHelper.ParseCertificateResponse(response));
        }

        [Fact]
        public void ParseCertificatesResponseShouldReturnCert()
        {
            TestCertificateHelper.GenerateSelfSignedCert("top secret").Export(X509ContentType.Cert);
            var response = new ServerCertificateResponse()
            {
                Certificate = $"{TestCertificateHelper.CertificatePem}\n{TestCertificateHelper.CertificatePem}",
                PrivateKey = TestCertificateHelper.PrivateKeyPemPkcs8
            };
            (X509Certificate2 cert, IEnumerable<X509Certificate2> chain) = CertificateHelper.ParseCertificateResponse(response);

            var expected = new X509Certificate2(Encoding.UTF8.GetBytes(TestCertificateHelper.CertificatePem));
            Assert.Equal(expected, cert);
            Assert.True(cert.HasPrivateKey);
            Assert.Single(chain);
            Assert.Equal(expected, chain.First());
        }

        [Fact]
        public void ParseRSACertificateAndPkcs8KeyShouldReturnCertAndKey()
        {
            TestCertificateHelper.GenerateSelfSignedCert("top secret").Export(X509ContentType.Cert);
            (X509Certificate2 cert, IEnumerable<X509Certificate2> chain) = CertificateHelper.ParseCertificateAndKey(TestCertificateHelper.CertificatePem, TestCertificateHelper.PrivateKeyPemPkcs8);

            var expected = new X509Certificate2(Encoding.UTF8.GetBytes(TestCertificateHelper.CertificatePem));
            Assert.Equal(expected, cert);
            Assert.True(cert.HasPrivateKey);
            Assert.Empty(chain);
        }

        [Fact]
        public void ParseRSACertificateAndPkcs1KeyShouldReturnCertAndKey()
        {
            TestCertificateHelper.GenerateSelfSignedCert("top secret").Export(X509ContentType.Cert);
            (X509Certificate2 cert, IEnumerable<X509Certificate2> chain) = CertificateHelper.ParseCertificateAndKey(TestCertificateHelper.CertificatePem, TestCertificateHelper.PrivateKeyPemPkcs1);

            var expected = new X509Certificate2(Encoding.UTF8.GetBytes(TestCertificateHelper.CertificatePem));
            Assert.Equal(expected, cert);
            Assert.True(cert.HasPrivateKey);
            Assert.Empty(chain);
        }

        [Fact]
        public void ParseECCCertificateAndPkcs1KeyShouldReturnCertAndKey()
        {
            (X509Certificate2 cert, IEnumerable<X509Certificate2> chain) = CertificateHelper.ParseCertificateAndKey(TestCertificateHelper.ECCCertificatePem, TestCertificateHelper.ECCPrivateKeyPemPkcs1);

            Assert.True(cert.HasPrivateKey);
            Assert.Empty(chain);
        }

        [Fact]
        public void ParseECCCertificateAndPkcs8KeyShouldReturnCertAndKey()
        {
            (X509Certificate2 cert, IEnumerable<X509Certificate2> chain) = CertificateHelper.ParseCertificateAndKey(TestCertificateHelper.ECCCertificatePem, TestCertificateHelper.ECCPrivateKeyPemPkcs8);

            Assert.True(cert.HasPrivateKey);
            Assert.Empty(chain);
        }

        [Fact]
        public void ParseMultipleCertificateAndKeyShouldReturnCertAndKey()
        {
            TestCertificateHelper.GenerateSelfSignedCert("top secret").Export(X509ContentType.Cert);
            string certificate = $"{TestCertificateHelper.CertificatePem}\n{TestCertificateHelper.CertificatePem}";
            (X509Certificate2 cert, IEnumerable<X509Certificate2> chain) = CertificateHelper.ParseCertificateAndKey(certificate, TestCertificateHelper.PrivateKeyPemPkcs8);

            var expected = new X509Certificate2(Encoding.UTF8.GetBytes(TestCertificateHelper.CertificatePem));
            Assert.Equal(expected, cert);
            Assert.True(cert.HasPrivateKey);
            Assert.Single(chain);
            Assert.Equal(expected, chain.First());
        }

        [Fact]
        public void TestIfCACertificate()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            Assert.True(CertificateHelper.IsCACertificate(caCert));

            var clientCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestClient", notBefore, notAfter, false);
            Assert.False(CertificateHelper.IsCACertificate(clientCert));

            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            Assert.False(CertificateHelper.IsCACertificate(issuedClientCert));
        }

        [Fact]
        public void TestValidateCertificateWithExpiredValidityFails()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.Subtract(TimeSpan.FromDays(1));
            var clientCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestClient", notBefore, notAfter, false);
            Assert.False(CertificateHelper.ValidateClientCert(clientCert, new List<X509Certificate2>() { clientCert }, Option.None<IList<X509Certificate2>>(), Logger.Factory.CreateLogger("something")));
        }

        [Fact]
        public void TestValidateCertificateWithFutureValidityFails()
        {
            var notBefore = DateTime.Now.AddYears(1);
            var notAfter = DateTime.Now.AddYears(2);
            var clientCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestClient", notBefore, notAfter, false);

            Assert.False(CertificateHelper.ValidateClientCert(clientCert, new List<X509Certificate2>() { clientCert }, Option.None<IList<X509Certificate2>>(), Logger.Factory.CreateLogger("something")));
        }

        [Fact]
        public void TestValidateCertificateWithCAExtentionFails()
        {
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", true);

            Assert.False(CertificateHelper.ValidateClientCert(caCert, new List<X509Certificate2>() { caCert }, Option.None<IList<X509Certificate2>>(), Logger.Factory.CreateLogger("something")));
        }

        [Fact]
        public void TestValidateCertificateAndChainSucceeds()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);

            Assert.True(CertificateHelper.ValidateClientCert(issuedClientCert, new List<X509Certificate2>() { caCert }, Option.None<IList<X509Certificate2>>(), Logger.Factory.CreateLogger("something")));
        }

        /*TODO need to discuss test failure
        [Fact]
        public void TestValidateCertificateAndChainFails()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var (caCert, caKeyPair) = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var (clientCert, clientKeyPair) = TestCertificateHelper.GenerateSelfSignedCert("MyTestClient", notBefore, notAfter, false);
            var (issuedClientCert, issuedClientKeyPair) = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, caKeyPair, false);

            Assert.False(CertificateHelper.ValidateClientCert(issuedClientCert, new List<X509Certificate2>() { clientCert }, Option.None<IList<X509Certificate2>>(), Logger.Factory.CreateLogger("something")));
        }
        */

        [Fact]
        public void TestValidateTrustedCACertificateAndChainSucceeds()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> trustedCACerts = new List<X509Certificate2>() { caCert };

            Assert.True(CertificateHelper.ValidateClientCert(issuedClientCert, new List<X509Certificate2>() { caCert }, Option.Some(trustedCACerts), Logger.Factory.CreateLogger("something")));
        }

        [Fact]
        public void TestValidateTrustedCACertificateAndMistmatchChainFails()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var clientCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestClient", notBefore, notAfter, false);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> trustedCACerts = new List<X509Certificate2>() { caCert };

            Assert.False(CertificateHelper.ValidateClientCert(issuedClientCert, new List<X509Certificate2>() { clientCert }, Option.Some(trustedCACerts), Logger.Factory.CreateLogger("something")));
        }

        [Fact]
        public void TestValidateTrustedCACertificateAndEmptyChainFails()
        {
            var notBefore = DateTime.Now.Subtract(TimeSpan.FromDays(2));
            var notAfter = DateTime.Now.AddYears(1);
            var caCert = TestCertificateHelper.GenerateSelfSignedCert("MyTestCA", notBefore, notAfter, true);
            var issuedClientCert = TestCertificateHelper.GenerateCertificate("MyIssuedTestClient", notBefore, notAfter, caCert, false, null, null);
            IList<X509Certificate2> trustedCACerts = new List<X509Certificate2>() { caCert };

            Assert.False(CertificateHelper.ValidateClientCert(issuedClientCert, new List<X509Certificate2>() { }, Option.Some(trustedCACerts), Logger.Factory.CreateLogger("something")));
        }

        [Theory]
        [InlineData("", true)]
        [InlineData("1.3.6.1.5.5.7.3.2", true)]
        [InlineData("1.3.6.1.5.5.7.3.1,1.3.6.1.5.5.7.3.2", true)]
        [InlineData("2.5.29.37.0", true)]
        [InlineData("1.3.6.1.5.5.7.3.1", false)]
        [InlineData("1.3.6.1.5.5.7.3.3", false)]
        public void ValidateClientCertRequiresClientAuthWhenEkuPresent(string ekus, bool expected)
        {
            using RSA rootKey = RSA.Create(2048);
            var root = CreateTestCert("Root", null, rootKey, true);
            var leaf = CreateTestCert("device1", root, null, false, ekus.Split(',', StringSplitOptions.RemoveEmptyEntries));

            Assert.Equal(expected, CertificateHelper.ValidateClientCert(leaf, new List<X509Certificate2> { root }, Option.Some<IList<X509Certificate2>>(new List<X509Certificate2> { root }), Option.None<X509Certificate2>(), null));
        }

        [Theory]
        [InlineData("azureiot://hub.azure-devices.net/devices/edge1/modules/m1", false)]
        [InlineData("AzureIoT://hub.azure-devices.net/devices/edge1/modules/m1", false)]
        [InlineData("https://example.com/device1", true)]
        public void ValidateClientCertRejectsWorkloadIdentityUri(string uri, bool expected)
        {
            using RSA rootKey = RSA.Create(2048);
            var root = CreateTestCert("Root", null, rootKey, true);
            var leaf = CreateTestCert("device1", root, null, false, uri: uri);

            Assert.Equal(expected, CertificateHelper.ValidateClientCert(leaf, new List<X509Certificate2> { root }, Option.Some<IList<X509Certificate2>>(new List<X509Certificate2> { root }), Option.None<X509Certificate2>(), null));
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void ValidateClientCertRejectsLeafIssuedByLocalEdgeCa(bool checkLocalEdgeCa, bool expected)
        {
            using RSA rootKey = RSA.Create(2048);
            using RSA edgeCaKey = RSA.Create(2048);
            var root = CreateTestCert("Root", null, rootKey, true);
            var edgeCa = CreateTestCert("EdgeCA", root, edgeCaKey, true);
            var leaf = CreateTestCert("device1", edgeCa, null, false, new[] { "1.3.6.1.5.5.7.3.2" });
            Option<X509Certificate2> localEdgeCa = checkLocalEdgeCa ? Option.Some(edgeCa) : Option.None<X509Certificate2>();

            Assert.Equal(expected, CertificateHelper.ValidateClientCert(leaf, new List<X509Certificate2> { edgeCa, root }, Option.Some<IList<X509Certificate2>>(new List<X509Certificate2> { root }), localEdgeCa, null));
        }

        [Fact]
        public void ValidateClientCertRejectsLeafIssuedByRenewedLocalEdgeCaKey()
        {
            using RSA rootKey = RSA.Create(2048);
            using RSA edgeCaKey = RSA.Create(2048);
            var root = CreateTestCert("Root", null, rootKey, true);
            var edgeCa = CreateTestCert("EdgeCA", root, edgeCaKey, true);
            var renewedEdgeCa = CreateTestCert("EdgeCA renewed", root, edgeCaKey, true);
            var leaf = CreateTestCert("device1", renewedEdgeCa, null, false);

            Assert.False(CertificateHelper.ValidateClientCert(leaf, new List<X509Certificate2> { renewedEdgeCa, root }, Option.Some<IList<X509Certificate2>>(new List<X509Certificate2> { root }), Option.Some(edgeCa), null));
        }

        [Fact]
        public void ValidateClientCertAcceptsLeafFromIntermediateThatAlsoIssuedLocalEdgeCa()
        {
            using RSA rootKey = RSA.Create(2048);
            using RSA intermediateKey = RSA.Create(2048);
            using RSA edgeCaKey = RSA.Create(2048);
            var root = CreateTestCert("Root", null, rootKey, true);
            var intermediate = CreateTestCert("Intermediate", root, intermediateKey, true);
            var edgeCa = CreateTestCert("EdgeCA", intermediate, edgeCaKey, true);
            var leaf = CreateTestCert("device1", intermediate, null, false, new[] { "1.3.6.1.5.5.7.3.2" });

            Assert.True(CertificateHelper.ValidateClientCert(leaf, new List<X509Certificate2> { intermediate, root }, Option.Some<IList<X509Certificate2>>(new List<X509Certificate2> { root }), Option.Some(edgeCa), null));
        }

        [Fact]
        public void GetIssuingCaCertificateFindsIssuerOfServerCert()
        {
            using RSA rootKey = RSA.Create(2048);
            using RSA edgeCaKey = RSA.Create(2048);
            var root = CreateTestCert("Root", null, rootKey, true);
            var edgeCa = CreateTestCert("EdgeCA", root, edgeCaKey, true);
            var serverCert = CreateTestCert("edgehub", edgeCa, null, false, new[] { "1.3.6.1.5.5.7.3.1" });

            Assert.Equal(edgeCa.Thumbprint, CertificateHelper.GetIssuingCaCertificate(serverCert, new List<X509Certificate2> { root, edgeCa }).Map(c => c.Thumbprint).OrDefault());
            Assert.False(CertificateHelper.GetIssuingCaCertificate(serverCert, new List<X509Certificate2> { root }).HasValue);
        }

        static readonly DateTimeOffset TestCertNotBefore = DateTimeOffset.UtcNow.AddDays(-2);
        static readonly DateTimeOffset TestCertNotAfter = DateTimeOffset.UtcNow.AddYears(1);

        static X509Certificate2 CreateTestCert(string name, X509Certificate2 issuer, RSA key, bool isCA, IEnumerable<string> ekus = null, string uri = null)
        {
            using RSA ownKey = key == null ? RSA.Create(2048) : null;
            RSA subjectKey = key ?? ownKey;
            var request = new CertificateRequest($"CN={name}", subjectKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            if (isCA)
            {
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
            }
            else
            {
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            }

            if (ekus != null && ekus.Any())
            {
                var oids = new OidCollection();
                foreach (string eku in ekus)
                {
                    oids.Add(new Oid(eku));
                }

                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(oids, false));
            }

            if (uri != null)
            {
                var san = new SubjectAlternativeNameBuilder();
                san.AddUri(new Uri(uri));
                request.CertificateExtensions.Add(san.Build());
            }

            if (issuer == null)
            {
                return request.CreateSelfSigned(TestCertNotBefore, TestCertNotAfter);
            }

            request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer, true, false));
            byte[] serial = new byte[8];
            RandomNumberGenerator.Fill(serial);
            X509Certificate2 cert = request.Create(issuer, TestCertNotBefore, TestCertNotAfter, serial);
            return isCA ? cert.CopyWithPrivateKey(subjectKey) : cert;
        }

        [Fact]
        public void ValidatesCertificateThumbprintBySha1()
        {
            var certificate = new X509Certificate2(Encoding.ASCII.GetBytes(TestCertificateHelper.CertificatePem));
            var thumbprints = new[] { "abcdeae53da1f86112acb008cac657b8dd259e76", TestCertificateHelper.CertificateThumbprintSha1 };

            Assert.True(CertificateHelper.ValidateCertificateThumbprint(certificate, thumbprints));
        }

        [Fact]
        public void InvalidatesCertificateThumbprintBySha1()
        {
            var certificate = new X509Certificate2(Encoding.ASCII.GetBytes(TestCertificateHelper.CertificatePem));
            var thumbprints = new[] { "abcdeae53da1f86112acb008cac657b8dd259e76", "1234567890a1f86112acb008cac657b8dd259e76" };

            Assert.False(CertificateHelper.ValidateCertificateThumbprint(certificate, thumbprints));
        }

        [Fact]
        public void ValidatesCertificateThumbprintBySha256()
        {
            var certificate = new X509Certificate2(Encoding.ASCII.GetBytes(TestCertificateHelper.CertificatePem));
            var thumbprints = new[] { "1826331953f481879eec6730c565e8849360a9d3b9d230071da29e3fe9751071", TestCertificateHelper.CertificateThumbprintSha256 };

            Assert.True(CertificateHelper.ValidateCertificateThumbprint(certificate, thumbprints));
        }

        [Fact]
        public void InvalidatesCertificateThumbprintBySha256()
        {
            var certificate = new X509Certificate2(Encoding.ASCII.GetBytes(TestCertificateHelper.CertificatePem));
            var thumbprints = new[] { "abcdef1953f481879eec6730c565e8849360a9d3b9d230071da29e3fe9751071", "1234567893f481879eec6730c565e8849360a9d3b9d230071da29e3fe9751071" };

            Assert.False(CertificateHelper.ValidateCertificateThumbprint(certificate, thumbprints));
        }

        static void AssertCommonName(X500DistinguishedName subject, string commonName, bool expected)
        {
            using (ECDsa key = ECDsa.Create())
            {
                var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
                using (X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)))
                {
                    Assert.Equal(expected, CertificateHelper.ValidateCommonName(certificate, commonName));
                }
            }
        }

        static void WriteSubjectAttribute(AsnWriter writer, string oid, string value)
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(oid);
                writer.WriteCharacterString(UniversalTagNumber.UTF8String, value);
            }
        }
    }
}
