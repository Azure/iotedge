// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Util.Test.Edged
{
    using System;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Util.Edged;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common.WorkloadTestServer;
    using Xunit;

    [Unit]
    public class WorkloadClientTest : IClassFixture<WorkloadFixture>
    {
        const string ModuleId = "testModule";
        const string ModulegenerationId = "1";
        const string Iv = "7826a0b7e6de4a84bd39c8e69c46d2a6";
        readonly Uri serverUri;

        public WorkloadClientTest(WorkloadFixture workloadFixture)
        {
            this.serverUri = new Uri(workloadFixture.ServiceUrl);
        }

        [Fact]
        public void VersioningTest()
        {
            string workloadApiVersion = "2018-06-28";
            string workloadClientApiVersion = "2018-06-28";

            var client = new WorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId).GetVersionedWorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId);
            Assert.True(client is Util.Edged.Version_2018_06_28.WorkloadClient);

            workloadApiVersion = "2018-06-28";
            workloadClientApiVersion = "2019-01-30";

            client = new WorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId).GetVersionedWorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId);
            Assert.True(client is Util.Edged.Version_2018_06_28.WorkloadClient);

            workloadApiVersion = "2019-01-30";
            workloadClientApiVersion = "2018-06-28";

            client = new WorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId).GetVersionedWorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId);
            Assert.True(client is Util.Edged.Version_2018_06_28.WorkloadClient);

            workloadApiVersion = "2019-01-30";
            workloadClientApiVersion = "2019-01-30";

            client = new WorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId).GetVersionedWorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId);
            Assert.True(client is Util.Edged.Version_2019_01_30.WorkloadClient);
        }

        [Theory]
        [InlineData("2018-06-28", "2018-06-28")]
        [InlineData("2018-06-28", "2019-01-30")]
        [InlineData("2019-01-30", "2018-06-28")]
        [InlineData("2019-01-30", "2019-01-30")]
        public void InstantiateInvalidArgumentsShouldThrow(string workloadApiVersion, string workloadClientApiVersion)
        {
            Assert.Throws<ArgumentNullException>(() => new WorkloadClient(null, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId));
            Assert.Throws<ArgumentException>(() => new WorkloadClient(this.serverUri, null, workloadClientApiVersion, ModuleId, ModulegenerationId));
            Assert.Throws<ArgumentException>(() => new WorkloadClient(this.serverUri, string.Empty, workloadClientApiVersion, ModuleId, ModulegenerationId));
            Assert.Throws<ArgumentException>(() => new WorkloadClient(this.serverUri, workloadApiVersion, null, ModuleId, ModulegenerationId));
            Assert.Throws<ArgumentException>(() => new WorkloadClient(this.serverUri, workloadApiVersion, string.Empty, ModuleId, ModulegenerationId));
            Assert.Throws<ArgumentException>(() => new WorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, string.Empty, ModulegenerationId));
            Assert.Throws<ArgumentException>(() => new WorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, string.Empty));
        }

        [Theory]
        [InlineData("2018-06-28")]
        [InlineData("2019-01-30")]
        [InlineData("2020-07-07")]
        public async Task CreateServerCertificateAsyncRejectsHttp(string apiVersion)
        {
            var workloadClient = new WorkloadClient(this.serverUri, apiVersion, apiVersion, ModuleId, ModulegenerationId);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => workloadClient.CreateServerCertificateAsync("hostname", DateTime.UtcNow.AddDays(1)));
            Assert.Contains("unix:// or https://", error.Message);
        }

        [Theory]
        [InlineData("2018-06-28", "2018-06-28")]
        [InlineData("2018-06-28", "2019-01-30")]
        [InlineData("2019-01-30", "2018-06-28")]
        [InlineData("2019-01-30", "2019-01-30")]
        public async Task EncryptShouldReturnEncryptedTest(string workloadApiVersion, string workloadClientApiVersion)
        {
            var workloadClient = new WorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId);
            string response = await workloadClient.EncryptAsync(Iv, "text");

            string encrypted = Iv + "text";
            Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes(encrypted)), response);
        }

        [Theory]
        [InlineData("2018-06-28", "2018-06-28")]
        [InlineData("2018-06-28", "2019-01-30")]
        [InlineData("2019-01-30", "2018-06-28")]
        [InlineData("2019-01-30", "2019-01-30")]
        public async Task DecryptShouldReturnEncryptedTest(string workloadApiVersion, string workloadClientApiVersion)
        {
            var workloadClient = new WorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId);
            string response = await workloadClient.DecryptAsync(Iv, Convert.ToBase64String(Encoding.UTF8.GetBytes("text")));

            string expected = Iv + "text";
            Assert.Equal(expected, response);
        }

        [Theory]
        [InlineData("2018-06-28", "2018-06-28")]
        [InlineData("2018-06-28", "2019-01-30")]
        [InlineData("2019-01-30", "2018-06-28")]
        [InlineData("2019-01-30", "2019-01-30")]
        public async Task SignAsync(string workloadApiVersion, string workloadClientApiVersion)
        {
            string payload = "some text";
            var data = Encoding.UTF8.GetBytes(payload);
            var workload = new WorkloadClient(this.serverUri, workloadApiVersion, workloadClientApiVersion, ModuleId, ModulegenerationId);

            string response = await workload.SignAsync("key", "HMACSHA256", payload);

            string expected;
            using (var algorithm = new HMACSHA256(Encoding.UTF8.GetBytes("key")))
            {
                expected = Convert.ToBase64String(algorithm.ComputeHash(data));
            }

            Assert.Equal(expected, response);
        }

        [Theory]
        [InlineData("2018-06-28", "http")]
        [InlineData("2019-01-30", "HTTP")]
        [InlineData("2020-07-07", "http")]
        [InlineData("2020-07-07", "ftp")]
        public async Task GetTrustBundleAsyncRejectsInsecureOrUnsupportedScheme(string apiVersion, string scheme)
        {
            var workloadUri = new UriBuilder(this.serverUri) { Scheme = scheme }.Uri;
            var workloadClient = new WorkloadClient(workloadUri, apiVersion, apiVersion, ModuleId, ModulegenerationId);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => workloadClient.GetTrustBundleAsync());
            Assert.Contains("unix:// or https://", error.Message);
        }

        [Fact]
        public async Task ManifestTrustBundleRequestRejectsHttp()
        {
            var client = new Util.Edged.Version_2020_07_07.WorkloadClient(this.serverUri, ApiVersion.Version20200707, ModuleId, ModulegenerationId);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetManifestTrustBundleAsync());
            Assert.Contains("unix:// or https://", error.Message);
        }

        [Theory]
        [InlineData("unix:///var/run/iotedge/workload.sock")]
        [InlineData("HTTPS://localhost")]
        public void WorkloadCertificateClientAcceptsSecureTransport(string workloadUri)
        {
            using HttpClient client = HttpClientHelper.GetWorkloadCertificateClient(new Uri(workloadUri));
            Assert.NotNull(client);
        }

        [Fact]
        public async Task ExecuteTimeoutTest_Version_2018_06_28()
        {
            // Arrange
            var client = new Util.Edged.Version_2018_06_28.WorkloadClient(this.serverUri, ApiVersion.Version20180628, "m1", Guid.NewGuid().ToString(), Option.Some(TimeSpan.FromSeconds(10)));

            async Task<int> LongOperation()
            {
                await Task.Delay(TimeSpan.FromHours(1));
                return 10;
            }

            // Act
            Task assertTask = Assert.ThrowsAsync<TimeoutException>(() => client.Execute<int>(LongOperation, "Dummy"));
            Task delayTask = Task.Delay(TimeSpan.FromSeconds(20));

            Task completedTask = await Task.WhenAny(assertTask, delayTask);
            Assert.Equal(assertTask, completedTask);
        }

        [Fact]
        public async Task ExecuteTimeoutTest_Version_2019_01_30()
        {
            // Arrange
            var client = new Util.Edged.Version_2019_01_30.WorkloadClient(this.serverUri, ApiVersion.Version20190130, "m1", Guid.NewGuid().ToString(), Option.Some(TimeSpan.FromSeconds(10)));

            async Task<int> LongOperation()
            {
                await Task.Delay(TimeSpan.FromHours(1));
                return 10;
            }

            // Act
            Task assertTask = Assert.ThrowsAsync<TimeoutException>(() => client.Execute<int>(LongOperation, "Dummy"));
            Task delayTask = Task.Delay(TimeSpan.FromSeconds(20));

            Task completedTask = await Task.WhenAny(assertTask, delayTask);
            Assert.Equal(assertTask, completedTask);
        }
    }
}
