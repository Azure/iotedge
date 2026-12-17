// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Core.Test
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity.Service;
    using Microsoft.Azure.Devices.Edge.Storage;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Microsoft.Azure.Devices.Routing.Core.Query.Builtins;
    using Moq;
    using Newtonsoft.Json;
    using Xunit;

    [Unit]
    public class DeviceScopeIdentitiesCacheTest
    {
        [Fact]
        public async Task InitializeFromStoreTest()
        {
            // Arrange
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.Setup(i => i.HasNext).Returns(true);
            iterator.Setup(i => i.GetNext()).ThrowsAsync(new InvalidOperationException("Some error"));
            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentitiesIterator()).Returns(iterator.Object);

            var store = GetEntityStore("cache");
            var serviceAuthentication = new ServiceAuthentication(ServiceAuthenticationType.None);
            var si1 = new ServiceIdentity("d1", "1234", Enumerable.Empty<string>(), serviceAuthentication, ServiceIdentityStatus.Enabled);
            var si2 = new ServiceIdentity("d2", "m1", "e1", Enumerable.Empty<string>(), "2345", Enumerable.Empty<string>(), serviceAuthentication, ServiceIdentityStatus.Enabled);
            var storedSi1 = new DeviceScopeIdentitiesCache.StoredServiceIdentity(si1);
            await store.Put(si1.Id, storedSi1.ToJson());
            var storedSi2 = new DeviceScopeIdentitiesCache.StoredServiceIdentity(si2);
            await store.Put(si2.Id, storedSi2.ToJson());

            // Act
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("deviceId"), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));
            Option<ServiceIdentity> receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1");
            Option<ServiceIdentity> receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m1");

            // Assert
            Assert.True(si1.Equals(receivedServiceIdentity1.OrDefault()));
            Assert.True(si2.Equals(receivedServiceIdentity2.OrDefault()));
        }

        [Fact]
        public async Task RefreshCacheTest()
        {
            // Arrange
            var store = GetEntityStore("cache");
            var serviceAuthentication = new ServiceAuthentication(ServiceAuthenticationType.None);
            Func<ServiceIdentity> si1 = () => new ServiceIdentity("d1", "1234", Enumerable.Empty<string>(), serviceAuthentication, ServiceIdentityStatus.Enabled);
            Func<ServiceIdentity> si2 = () => new ServiceIdentity("d2", "m1", "e1", Enumerable.Empty<string>(), "2345", Enumerable.Empty<string>(), serviceAuthentication, ServiceIdentityStatus.Enabled);
            Func<ServiceIdentity> si3 = () => new ServiceIdentity("d3", "5678", Enumerable.Empty<string>(), serviceAuthentication, ServiceIdentityStatus.Enabled);
            Func<ServiceIdentity> si4 = () => new ServiceIdentity("d2", "m4", "e1", Enumerable.Empty<string>(), "9898", Enumerable.Empty<string>(), serviceAuthentication, ServiceIdentityStatus.Enabled);

            var iterator1 = new Mock<IServiceIdentitiesIterator>();
            iterator1.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(true)
                .Returns(false);
            iterator1.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1(),
                        si2()
                    })
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si3(),
                        si4()
                    });

            var iterator2 = new Mock<IServiceIdentitiesIterator>();
            iterator2.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator2.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1(),
                        si2(),
                        si3()
                    });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.SetupSequence(s => s.GetServiceIdentitiesIterator())
                .Returns(iterator1.Object)
                .Returns(iterator2.Object);
            var updatedIdentities = new List<ServiceIdentity>();
            var removedIdentities = new List<string>();
            IList<string> entireCache = new List<string>();

            // Act
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d1"), serviceProxy.Object, store, TimeSpan.FromMinutes(60), TimeSpan.FromSeconds(3));
            deviceScopeIdentitiesCache.ServiceIdentityUpdated += (sender, identity) => updatedIdentities.Add(identity);
            deviceScopeIdentitiesCache.ServiceIdentityRemoved += (sender, s) => removedIdentities.Add(s);
            deviceScopeIdentitiesCache.ServiceIdentitiesUpdated += (sender, serviceIdentities) => entireCache = serviceIdentities;

            // Wait for refresh to complete
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));
            Option<ServiceIdentity> receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1");
            Option<ServiceIdentity> receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m1");
            Option<ServiceIdentity> receivedServiceIdentity3 = await deviceScopeIdentitiesCache.GetServiceIdentity("d3");
            Option<ServiceIdentity> receivedServiceIdentity4 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m4");

            // Assert
            Assert.Equal(si1(), receivedServiceIdentity1.OrDefault());
            Assert.Equal(si2(), receivedServiceIdentity2.OrDefault());
            Assert.Equal(si3(), receivedServiceIdentity3.OrDefault());
            Assert.Equal(si4(), receivedServiceIdentity4.OrDefault());

            // Wait for another refresh cycle to complete, delay more than refreshDelay to make sure refresh is initiated
            await Task.Delay(TimeSpan.FromSeconds(4));
            deviceScopeIdentitiesCache.InitiateCacheRefresh();
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));

            receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1");
            receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m1");
            receivedServiceIdentity3 = await deviceScopeIdentitiesCache.GetServiceIdentity("d3");
            receivedServiceIdentity4 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m4");

            // Assert
            Assert.Equal(si1(), receivedServiceIdentity1.OrDefault());
            Assert.Equal(si2(), receivedServiceIdentity2.OrDefault());
            Assert.Equal(si3(), receivedServiceIdentity3.OrDefault());
            Assert.False(receivedServiceIdentity4.HasValue);
            Assert.Equal(3, entireCache.Count);

            Assert.Contains(si1().Id, entireCache);
            Assert.Contains(si2().Id, entireCache);
            Assert.Contains(si3().Id, entireCache);
        }

        [Fact(Skip = "Consistently flakey test - bug logged")]
        public async Task RefreshCacheWithRefreshRequestTest()
        {
            // Arrange
            var store = GetEntityStore("cache");
            var serviceAuthentication = new ServiceAuthentication(ServiceAuthenticationType.None);
            Func<ServiceIdentity> si1 = () => new ServiceIdentity("d1", "1234", Enumerable.Empty<string>(), serviceAuthentication, ServiceIdentityStatus.Enabled);
            Func<ServiceIdentity> si2 = () => new ServiceIdentity("d2", "m1", "e1", Enumerable.Empty<string>(), "2345", Enumerable.Empty<string>(), serviceAuthentication, ServiceIdentityStatus.Enabled);
            Func<ServiceIdentity> si3 = () => new ServiceIdentity("d3", "5678", Enumerable.Empty<string>(), serviceAuthentication, ServiceIdentityStatus.Enabled);
            Func<ServiceIdentity> si4 = () => new ServiceIdentity("d2", "m4", "e1", Enumerable.Empty<string>(), "9898", Enumerable.Empty<string>(), serviceAuthentication, ServiceIdentityStatus.Enabled);

            var iterator1 = new Mock<IServiceIdentitiesIterator>();
            iterator1.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(true)
                .Returns(false);
            iterator1.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1(),
                        si2()
                    })
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si3(),
                        si4()
                    });

            var iterator2 = new Mock<IServiceIdentitiesIterator>();
            iterator2.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator2.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1(),
                        si2(),
                        si3()
                    });

            var iterator3 = new Mock<IServiceIdentitiesIterator>();
            iterator3.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator3.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1(),
                        si2()
                    });

            var iterator4 = new Mock<IServiceIdentitiesIterator>();
            iterator4.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator4.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si3(),
                        si4()
                    });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.SetupSequence(s => s.GetServiceIdentitiesIterator())
                .Returns(iterator1.Object)
                .Returns(iterator2.Object)
                .Returns(iterator3.Object)
                .Returns(iterator4.Object);
            var updatedIdentities = new List<ServiceIdentity>();
            var removedIdentities = new List<string>();
            IList<string> entireCache = new List<string>();

            // Act
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d1"), serviceProxy.Object, store, TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(0));
            deviceScopeIdentitiesCache.ServiceIdentityUpdated += (sender, identity) => updatedIdentities.Add(identity);
            deviceScopeIdentitiesCache.ServiceIdentityRemoved += (sender, s) => removedIdentities.Add(s);
            deviceScopeIdentitiesCache.ServiceIdentitiesUpdated += (sender, serviceIdentities) => entireCache = serviceIdentities;

            // Wait for refresh to complete
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));

            Option<ServiceIdentity> receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1");
            Option<ServiceIdentity> receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m1");
            Option<ServiceIdentity> receivedServiceIdentity3 = await deviceScopeIdentitiesCache.GetServiceIdentity("d3");
            Option<ServiceIdentity> receivedServiceIdentity4 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m4");

            // Assert
            Assert.True(si1().Equals(receivedServiceIdentity1.OrDefault()));
            Assert.True(si2().Equals(receivedServiceIdentity2.OrDefault()));
            Assert.True(si3().Equals(receivedServiceIdentity3.OrDefault()));
            Assert.True(si4().Equals(receivedServiceIdentity4.OrDefault()));

            Assert.Empty(updatedIdentities);
            Assert.Empty(removedIdentities);

            Assert.Equal(4, entireCache.Count);
            Assert.Contains(si1().Id, entireCache);
            Assert.Contains(si2().Id, entireCache);
            Assert.Contains(si3().Id, entireCache);
            Assert.Contains(si4().Id, entireCache);

            // Act - Signal refresh cache multiple times. It should get picked up twice.
            deviceScopeIdentitiesCache.InitiateCacheRefresh();
            deviceScopeIdentitiesCache.InitiateCacheRefresh();
            deviceScopeIdentitiesCache.InitiateCacheRefresh();
            deviceScopeIdentitiesCache.InitiateCacheRefresh();

            // Wait for the 2 refresh cycles to complete, this time because of the refresh request
            await Task.Delay(TimeSpan.FromSeconds(5));
            receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1");
            receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m1");
            receivedServiceIdentity3 = await deviceScopeIdentitiesCache.GetServiceIdentity("d3");
            receivedServiceIdentity4 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m4");

            // Assert
            Assert.True(si1().Equals(receivedServiceIdentity1.OrDefault()));
            Assert.True(si2().Equals(receivedServiceIdentity2.OrDefault()));
            Assert.False(receivedServiceIdentity3.HasValue);
            Assert.False(receivedServiceIdentity4.HasValue);

            Assert.Empty(updatedIdentities);
            Assert.Equal(2, removedIdentities.Count);
            Assert.Contains("d2/m4", removedIdentities);
            Assert.Contains("d3", removedIdentities);
            Assert.Contains("d1", removedIdentities);
            Assert.Contains("d2/m1", removedIdentities);

            // Wait for another refresh cycle to complete, this time because timeout
            await Task.Delay(TimeSpan.FromSeconds(8));
            receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1");
            receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m1");
            receivedServiceIdentity3 = await deviceScopeIdentitiesCache.GetServiceIdentity("d3");
            receivedServiceIdentity4 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m4");

            // Assert
            Assert.True(si3().Equals(receivedServiceIdentity3.OrDefault()));
            Assert.True(si4().Equals(receivedServiceIdentity4.OrDefault()));
            Assert.False(receivedServiceIdentity1.HasValue);
            Assert.False(receivedServiceIdentity2.HasValue);

            Assert.Equal(2, entireCache.Count);
            Assert.Contains(si3().Id, entireCache);
            Assert.Contains(si4().Id, entireCache);

            Assert.Empty(updatedIdentities);
            Assert.Equal(4, removedIdentities.Count);
            Assert.Contains("d2/m1", removedIdentities);
            Assert.Contains("d1", removedIdentities);
        }

        [Fact]
        public async Task RefreshServiceIdentityTest_Device()
        {
            // Arrange
            var store = GetEntityStore("cache");
            var serviceAuthenticationNone = new ServiceAuthentication(ServiceAuthenticationType.None);
            var serviceAuthenticationSas = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));

            var si1_initial = new ServiceIdentity("d1", "1234", Enumerable.Empty<string>(), serviceAuthenticationNone, ServiceIdentityStatus.Enabled);
            var si1_updated = new ServiceIdentity("d1", "1234", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Enabled);
            var si2 = new ServiceIdentity("d2", "5678", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Enabled);

            var iterator1 = new Mock<IServiceIdentitiesIterator>();
            iterator1.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator1.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1_initial,
                        si2
                    });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentitiesIterator())
                .Returns(iterator1.Object);
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == "d1"), It.IsAny<string>())).ReturnsAsync(Option.Some(si1_updated));
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == "d2"), It.IsAny<string>())).ReturnsAsync(Option.None<ServiceIdentity>());

            var updatedIdentities = new List<ServiceIdentity>();
            var removedIdentities = new List<string>();
            IList<string> entireCache = new List<string>();

            // Act
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d1"), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));
            deviceScopeIdentitiesCache.ServiceIdentityUpdated += (sender, identity) => updatedIdentities.Add(identity);
            deviceScopeIdentitiesCache.ServiceIdentityRemoved += (sender, s) => removedIdentities.Add(s);
            deviceScopeIdentitiesCache.ServiceIdentitiesUpdated += (sender, serviceIdentities) => entireCache = serviceIdentities;

            // Wait for refresh to complete
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));
            Option<ServiceIdentity> receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1");
            Option<ServiceIdentity> receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2");

            // Assert
            Assert.True(si1_initial.Equals(receivedServiceIdentity1.OrDefault()));
            Assert.True(si2.Equals(receivedServiceIdentity2.OrDefault()));

            // Update the identities
            await deviceScopeIdentitiesCache.RefreshServiceIdentity("d1");
            await deviceScopeIdentitiesCache.RefreshServiceIdentity("d2");

            receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1");
            receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2");

            // Assert
            Assert.True(si1_updated.Equals(receivedServiceIdentity1.OrDefault()));
            Assert.False(receivedServiceIdentity2.HasValue);
            Assert.Single(removedIdentities);
            Assert.Equal("d2", removedIdentities[0]);
            Assert.Single(updatedIdentities);
            Assert.Equal("d1", updatedIdentities[0].Id);
            Assert.Equal(1, entireCache.Count);
            Assert.Contains(si1_updated.Id, entireCache);
        }

        [Fact]
        public async Task RefreshServiceIdentityTest_List()
        {
            // Arrange
            var store = GetEntityStore("cache");
            var serviceAuthenticationNone = new ServiceAuthentication(ServiceAuthenticationType.None);
            var serviceAuthenticationSas = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));

            var si1_initial = new ServiceIdentity("d1", "1234", Enumerable.Empty<string>(), serviceAuthenticationNone, ServiceIdentityStatus.Enabled);
            var si1_updated = new ServiceIdentity("d1", "1234", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Enabled);
            var si2 = new ServiceIdentity("d2", "5678", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Enabled);

            var iterator1 = new Mock<IServiceIdentitiesIterator>();
            iterator1.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator1.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1_initial,
                        si2
                    });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentitiesIterator())
                .Returns(iterator1.Object);
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == "d1"), It.IsAny<string>())).ReturnsAsync(Option.Some(si1_updated));
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == "d2"), It.IsAny<string>())).ReturnsAsync(Option.None<ServiceIdentity>());
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == "d3"), It.IsAny<string>())).ReturnsAsync(Option.None<ServiceIdentity>());

            var updatedIdentities = new List<ServiceIdentity>();
            var removedIdentities = new List<string>();
            IList<string> entireCache = new List<string>();

            // Act
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d1"), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));
            deviceScopeIdentitiesCache.ServiceIdentityUpdated += (sender, identity) => updatedIdentities.Add(identity);
            deviceScopeIdentitiesCache.ServiceIdentityRemoved += (sender, s) => removedIdentities.Add(s);
            deviceScopeIdentitiesCache.ServiceIdentitiesUpdated += (sender, serviceIdentities) => entireCache = serviceIdentities;

            // Wait for refresh to complete
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));
            Option<ServiceIdentity> receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1");
            Option<ServiceIdentity> receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2");
            Option<ServiceIdentity> receivedServiceIdentity3 = await deviceScopeIdentitiesCache.GetServiceIdentity("d3");

            // Assert
            Assert.True(si1_initial.Equals(receivedServiceIdentity1.OrDefault()));
            Assert.True(si2.Equals(receivedServiceIdentity2.OrDefault()));
            Assert.False(receivedServiceIdentity3.HasValue);

            // Update the identities
            await deviceScopeIdentitiesCache.RefreshServiceIdentities(new[] { "d1", "d2", "d3" });

            receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1");
            receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2");
            receivedServiceIdentity3 = await deviceScopeIdentitiesCache.GetServiceIdentity("d3");

            // Assert
            Assert.True(si1_updated.Equals(receivedServiceIdentity1.OrDefault()));
            Assert.False(receivedServiceIdentity2.HasValue);
            Assert.False(receivedServiceIdentity3.HasValue);
            Assert.Single(removedIdentities);
            Assert.Equal("d2", removedIdentities[0]);
            Assert.Single(updatedIdentities);
            Assert.Equal("d1", updatedIdentities[0].Id);
            Assert.Equal(1, entireCache.Count);
            Assert.Contains(si1_updated.Id, entireCache);
        }

        [Fact]
        public async Task RefreshServiceIdentityTest_Module()
        {
            // Arrange
            var store = GetEntityStore("cache");
            var serviceAuthenticationNone = new ServiceAuthentication(ServiceAuthenticationType.None);
            var serviceAuthenticationSas = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));

            var device = new ServiceIdentity("d1", "1234", new[] { Constants.IotEdgeIdentityCapability }, serviceAuthenticationNone, ServiceIdentityStatus.Enabled);
            var si1_initial = new ServiceIdentity("d1", "m1", "e1", Enumerable.Empty<string>(), "1234", Enumerable.Empty<string>(), serviceAuthenticationNone, ServiceIdentityStatus.Enabled);
            var si1_updated = new ServiceIdentity("d1", "m1", "e1", Enumerable.Empty<string>(), "1234", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Enabled);
            var si2 = new ServiceIdentity("d2", "m2", "e1", Enumerable.Empty<string>(), "5678", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Enabled);

            var iterator1 = new Mock<IServiceIdentitiesIterator>();
            iterator1.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator1.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        device,
                        si1_initial,
                        si2
                    });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentitiesIterator())
                .Returns(iterator1.Object);
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == "d1"), It.Is<string>(id => id == "m1"), It.IsAny<string>())).ReturnsAsync((Option.Some(si1_updated), Option.None<ServiceIdentity>()));
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == "d2"), It.Is<string>(id => id == "m2"), It.IsAny<string>())).ReturnsAsync((Option.None<ServiceIdentity>(), Option.None<ServiceIdentity>()));

            var updatedIdentities = new List<ServiceIdentity>();
            var removedIdentities = new List<string>();
            IList<string> entireCache = new List<string>();

            // Act
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d1"), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));
            deviceScopeIdentitiesCache.ServiceIdentityUpdated += (sender, identity) => updatedIdentities.Add(identity);
            deviceScopeIdentitiesCache.ServiceIdentityRemoved += (sender, s) => removedIdentities.Add(s);
            deviceScopeIdentitiesCache.ServiceIdentitiesUpdated += (sender, serviceIdentities) => entireCache = serviceIdentities;

            // Wait for refresh to complete
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));
            Option<ServiceIdentity> receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1/m1");
            Option<ServiceIdentity> receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m2");

            // Assert
            Assert.True(si1_initial.Equals(receivedServiceIdentity1.OrDefault()));
            Assert.True(si2.Equals(receivedServiceIdentity2.OrDefault()));

            // Update the identities
            await deviceScopeIdentitiesCache.RefreshServiceIdentity("d1/m1");
            await deviceScopeIdentitiesCache.RefreshServiceIdentity("d2/m2");

            receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1/m1");
            receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m2");

            // Assert
            Assert.True(si1_updated.Equals(receivedServiceIdentity1.OrDefault()));
            Assert.False(receivedServiceIdentity2.HasValue);
            Assert.Single(removedIdentities);
            Assert.Equal("d2/m2", removedIdentities[0]);
            Assert.Single(updatedIdentities);
            Assert.Equal("d1/m1", updatedIdentities[0].Id);
            Assert.Equal(2, entireCache.Count);
            Assert.Contains(si1_updated.Id, entireCache);
        }

        [Fact]
        public async Task GetServiceIdentityTest_Device()
        {
            // Arrange
            var store = GetEntityStore("cache");
            var serviceAuthenticationNone = new ServiceAuthentication(ServiceAuthenticationType.None);
            var serviceAuthenticationSas = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));

            var si1_initial = new ServiceIdentity("d1", "1234", Enumerable.Empty<string>(), serviceAuthenticationNone, ServiceIdentityStatus.Enabled);
            var si1_updated = new ServiceIdentity("d1", "1234", Enumerable.Empty<string>(), serviceAuthenticationNone, ServiceIdentityStatus.Disabled);
            var si2 = new ServiceIdentity("d2", "5678", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Enabled);
            var si3 = new ServiceIdentity("d3", "0987", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Enabled);

            var iterator1 = new Mock<IServiceIdentitiesIterator>();
            iterator1.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator1.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1_initial,
                        si2
                    });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentitiesIterator())
                .Returns(iterator1.Object);
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == "d1"), It.IsAny<string>())).ReturnsAsync(Option.Some(si1_updated));
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == "d2"), It.IsAny<string>())).ReturnsAsync(Option.None<ServiceIdentity>());
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == "d3"), It.IsAny<string>())).ReturnsAsync(Option.Some(si3));

            var updatedIdentities = new List<ServiceIdentity>();
            var removedIdentities = new List<string>();

            // Act
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d1"), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));
            deviceScopeIdentitiesCache.ServiceIdentityUpdated += (sender, identity) => updatedIdentities.Add(identity);
            deviceScopeIdentitiesCache.ServiceIdentityRemoved += (sender, s) => removedIdentities.Add(s);

            // Wait for refresh to complete
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));

            Option<ServiceIdentity> receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1");
            Option<ServiceIdentity> receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2");
            Option<ServiceIdentity> receivedServiceIdentity3 = await deviceScopeIdentitiesCache.GetServiceIdentity("d3");

            // Assert
            Assert.True(si1_initial.Equals(receivedServiceIdentity1.OrDefault()));
            Assert.True(si2.Equals(receivedServiceIdentity2.OrDefault()));
            Assert.False(receivedServiceIdentity3.HasValue);
        }

        [Fact]
        public async Task GetServiceIdentityTest_Module()
        {
            // Arrange
            var store = GetEntityStore("cache");
            var serviceAuthenticationNone = new ServiceAuthentication(ServiceAuthenticationType.None);
            var serviceAuthenticationSas = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));

            var device = new ServiceIdentity("d1", "1234", new[] { Constants.IotEdgeIdentityCapability }, serviceAuthenticationNone, ServiceIdentityStatus.Enabled);
            var si1_initial = new ServiceIdentity("d1", "m1", "e1", Enumerable.Empty<string>(), "1234", Enumerable.Empty<string>(), serviceAuthenticationNone, ServiceIdentityStatus.Enabled);
            var si1_updated = new ServiceIdentity("d1", "m1", "e1", Enumerable.Empty<string>(), "1234", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Disabled);
            var si2 = new ServiceIdentity("d2", "m2", "e1", Enumerable.Empty<string>(), "5678", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Enabled);
            var si3 = new ServiceIdentity("d3", "m3", "e1", Enumerable.Empty<string>(), "0987", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Enabled);

            var iterator1 = new Mock<IServiceIdentitiesIterator>();
            iterator1.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator1.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        device,
                        si1_initial,
                        si2
                    });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentitiesIterator())
                .Returns(iterator1.Object);
            serviceProxy.Setup(s => s.GetServiceIdentity("d1", "m1", It.IsAny<string>())).ReturnsAsync((Option.Some(si1_updated), Option.None<ServiceIdentity>()));
            serviceProxy.Setup(s => s.GetServiceIdentity("d2", "m2", It.IsAny<string>())).ReturnsAsync((Option.None<ServiceIdentity>(), Option.None<ServiceIdentity>()));
            serviceProxy.Setup(s => s.GetServiceIdentity("d3", "m3", It.IsAny<string>())).ReturnsAsync((Option.Some(si3), Option.None<ServiceIdentity>()));

            var updatedIdentities = new List<ServiceIdentity>();
            var removedIdentities = new List<string>();

            // Act
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d1"), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));
            deviceScopeIdentitiesCache.ServiceIdentityUpdated += (sender, identity) => updatedIdentities.Add(identity);
            deviceScopeIdentitiesCache.ServiceIdentityRemoved += (sender, s) => removedIdentities.Add(s);

            // Wait for refresh to complete
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));

            Option<ServiceIdentity> receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity("d1/m1");
            Option<ServiceIdentity> receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity("d2/m2");
            Option<ServiceIdentity> receivedServiceIdentity3 = await deviceScopeIdentitiesCache.GetServiceIdentity("d3/m3");

            // Assert
            Assert.True(si1_initial.Equals(receivedServiceIdentity1.OrDefault()));
            Assert.True(si2.Equals(receivedServiceIdentity2.OrDefault()));
            Assert.False(receivedServiceIdentity3.HasValue);
        }

        [Fact]
        public async Task GetServiceIdentityFromServiceTest()
        {
            // Arrange
            var store = GetEntityStore("cache");
            var serviceAuthenticationNone = new ServiceAuthentication(ServiceAuthenticationType.None);
            var serviceAuthenticationSas = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));

            var si_device = new ServiceIdentity("d2", "1234", Enumerable.Empty<string>(), serviceAuthenticationNone, ServiceIdentityStatus.Enabled);
            var si_module = new ServiceIdentity("d1", "m1", "e1", Enumerable.Empty<string>(), "1234", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Disabled);

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentity("d2", It.IsAny<string>())).ReturnsAsync(Option.Some(si_device));
            serviceProxy.Setup(s => s.GetServiceIdentity("d1", "m1", It.IsAny<string>())).ReturnsAsync((Option.Some(si_module), Option.None<ServiceIdentity>()));

            string edgeDeviceId = "deviceId";
            DeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree(edgeDeviceId), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act
            Option<ServiceIdentity> deviceServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentityFromService("d2", edgeDeviceId);
            Option<ServiceIdentity> moduleServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentityFromService("d1/m1", edgeDeviceId);

            // Assert
            Assert.True(deviceServiceIdentity.HasValue);
            Assert.True(si_device.Equals(deviceServiceIdentity.OrDefault()));
            Assert.True(moduleServiceIdentity.HasValue);
            Assert.True(si_module.Equals(moduleServiceIdentity.OrDefault()));
        }

        [Fact]
        public async Task GetAuthChainTest()
        {
            // Arrange
            var store = GetEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string parentEdgeId = "parentEdge";
            string childEdgeId = "childEdge";
            string leafId = "leaf";
            var parentEdge = new ServiceIdentity(parentEdgeId, "1234", edgeCapability, serviceAuth, ServiceIdentityStatus.Enabled);
            var childEdge = new ServiceIdentity(childEdgeId, "1234", edgeCapability, serviceAuth, ServiceIdentityStatus.Enabled);
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);
            string authChain = leafId + ";" + childEdgeId + ";" + parentEdgeId;

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();
            serviceIdentityHierarchy.Setup(s => s.Get(parentEdgeId)).ReturnsAsync(Option.Some(parentEdge));
            serviceIdentityHierarchy.Setup(s => s.Get(childEdgeId)).ReturnsAsync(Option.Some(childEdge));
            serviceIdentityHierarchy.Setup(s => s.Get(leafId)).ReturnsAsync(Option.Some(leaf));
            serviceIdentityHierarchy.Setup(s => s.GetAuthChain(leafId)).ReturnsAsync(Option.Some(authChain));
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns(parentEdgeId);

            var identitiesIterator = new Mock<IServiceIdentitiesIterator>();
            identitiesIterator.Setup(i => i.HasNext).Returns(false);
            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentitiesIterator()).Returns(identitiesIterator.Object);

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act
            Option<string> authChainActual = await deviceScopeIdentitiesCache.GetAuthChain(leafId);

            // Assert
            Assert.True(authChainActual.Contains(authChain));
        }

        [Fact]
        public async Task RefreshAuthChainTest()
        {
            // Arrange
            var store = GetEntityStore("cache");
            var serviceAuthenticationNone = new ServiceAuthentication(ServiceAuthenticationType.None);

            string id1 = "d1";
            string id2 = "d2";
            string id3 = "d3";
            var si1_initial = new ServiceIdentity(id1, null, "d1_scope", Enumerable.Empty<string>(), "1234", new List<string>() { Constants.IotEdgeIdentityCapability }, serviceAuthenticationNone, ServiceIdentityStatus.Enabled);
            var si1_updated = new ServiceIdentity(id1, null, "d1_scope", Enumerable.Empty<string>(), "1234", new List<string>() { Constants.IotEdgeIdentityCapability }, serviceAuthenticationNone, ServiceIdentityStatus.Disabled);
            var si2 = new ServiceIdentity(id2, null, "d2_scope", new List<string>() { "d1_scope" }, "1234", new List<string>() { Constants.IotEdgeIdentityCapability }, serviceAuthenticationNone, ServiceIdentityStatus.Enabled);
            var si3 = new ServiceIdentity(id3, null, null, new List<string>() { "d2_scope" }, "1234", Enumerable.Empty<string>(), serviceAuthenticationNone, ServiceIdentityStatus.Enabled);

            var iterator1 = new Mock<IServiceIdentitiesIterator>();
            iterator1.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator1.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1_initial,
                        si2,
                        si3
                    });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentitiesIterator())
                .Returns(iterator1.Object);

            var updatedIdentities = new List<ServiceIdentity>();
            var removedIdentities = new List<string>();
            IList<string> entireCache = new List<string>();

            // Act
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d1"), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));
            deviceScopeIdentitiesCache.ServiceIdentityUpdated += (sender, identity) => updatedIdentities.Add(identity);
            deviceScopeIdentitiesCache.ServiceIdentityRemoved += (sender, s) => removedIdentities.Add(s);
            deviceScopeIdentitiesCache.ServiceIdentitiesUpdated += (sender, serviceIdentities) => entireCache = serviceIdentities;

            // Wait for initial refresh to complete
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));

            // Setup updated response
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == id1), It.IsAny<string>())).ReturnsAsync(Option.Some(si1_updated));
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == id2), It.IsAny<string>())).ReturnsAsync(Option.None<ServiceIdentity>());
            serviceProxy.Setup(s => s.GetServiceIdentity(It.Is<string>(id => id == id3), It.IsAny<string>())).ReturnsAsync(Option.None<ServiceIdentity>());

            // Refresh the authchain
            await deviceScopeIdentitiesCache.RefreshAuthChain($"{id3};{id2};{id1}");

            Option<ServiceIdentity> receivedServiceIdentity1 = await deviceScopeIdentitiesCache.GetServiceIdentity(id1);
            Option<ServiceIdentity> receivedServiceIdentity2 = await deviceScopeIdentitiesCache.GetServiceIdentity(id2);
            Option<ServiceIdentity> receivedServiceIdentity3 = await deviceScopeIdentitiesCache.GetServiceIdentity(id3);
            Option<string> authchain2 = await deviceScopeIdentitiesCache.GetAuthChain(id2);
            Option<string> authchain3 = await deviceScopeIdentitiesCache.GetAuthChain(id3);

            // Assert
            Assert.True(si1_updated.Equals(receivedServiceIdentity1.OrDefault()));
            Assert.False(receivedServiceIdentity2.HasValue);
            Assert.False(receivedServiceIdentity3.HasValue);
            Assert.False(authchain2.HasValue);
            Assert.False(authchain3.HasValue);
            Assert.Equal(1, entireCache.Count);
            Assert.Contains(si1_updated.Id, entireCache);
        }

        [Fact]
        public async Task RefreshIdentityNegativeCachingTest()
        {
            // Arrange
            int refreshDelaySec = 10;
            var store = GetEntityStore("cache");
            var serviceAuthenticationNone = new ServiceAuthentication(ServiceAuthenticationType.None);
            var serviceAuthenticationSas = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));

            string id1 = "d1";
            var si1_initial = new ServiceIdentity(id1, null, "d1_scope", Enumerable.Empty<string>(), "1234", new List<string>() { Constants.IotEdgeIdentityCapability }, serviceAuthenticationSas, ServiceIdentityStatus.Enabled);
            var si1_updated = new ServiceIdentity(id1, null, "d1_scope", Enumerable.Empty<string>(), "4321", new List<string>() { Constants.IotEdgeIdentityCapability }, serviceAuthenticationNone, ServiceIdentityStatus.Disabled);

            var iterator1 = new Mock<IServiceIdentitiesIterator>();
            iterator1.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator1.SetupSequence(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1_initial,
                    });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentitiesIterator())
                .Returns(iterator1.Object);
            serviceProxy.SetupSequence(s => s.GetServiceIdentity(It.Is<string>(id => id == id1), It.IsAny<string>()))
                .ReturnsAsync(Option.Some(si1_initial))
                .ReturnsAsync(Option.Some(si1_updated));

            // Act
            var updatedIdentities = new List<ServiceIdentity>();
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d1"), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(refreshDelaySec));
            deviceScopeIdentitiesCache.ServiceIdentityUpdated += (sender, identity) => updatedIdentities.Add(identity);
            // Wait for initial refresh to complete
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromSeconds(refreshDelaySec - 1));

            // Refresh the identity to trigger the delay
            await deviceScopeIdentitiesCache.RefreshServiceIdentity(id1);
            Option<ServiceIdentity> initialServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentity(id1);

            // Wait for delay to expire and try again
            await Task.Delay(TimeSpan.FromSeconds(refreshDelaySec + 1));
            await deviceScopeIdentitiesCache.RefreshServiceIdentity(id1);
            var updatedServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentity(id1);

            // Should be the same as initial value, as was still in the delay period
            Assert.Equal(si1_initial, initialServiceIdentity.OrDefault());
            Assert.Equal(si1_updated, updatedServiceIdentity.OrDefault());
        }

        [Fact]
        public async Task RefreshCacheNegativeCachingTest()
        {
            // Arrange
            int refreshDelaySec = 10;
            var store = GetEntityStore("cache");
            var serviceAuthenticationNone = new ServiceAuthentication(ServiceAuthenticationType.None);
            var serviceAuthenticationSas = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));

            string id1 = "d1";
            var si1_initial = new ServiceIdentity(id1, null, "d1_scope", Enumerable.Empty<string>(), "1234", new List<string>() { Constants.IotEdgeIdentityCapability }, serviceAuthenticationSas, ServiceIdentityStatus.Enabled);
            var si1_updated = new ServiceIdentity(id1, null, "d1_scope", Enumerable.Empty<string>(), "4321", new List<string>() { Constants.IotEdgeIdentityCapability }, serviceAuthenticationNone, ServiceIdentityStatus.Disabled);

            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator.Setup(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1_initial,
                    });

            var iterator_updated = new Mock<IServiceIdentitiesIterator>();
            iterator_updated.SetupSequence(i => i.HasNext)
                .Returns(true)
                .Returns(false);
            iterator_updated.Setup(i => i.GetNext())
                .ReturnsAsync(
                    new List<ServiceIdentity>
                    {
                        si1_updated,
                    });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.SetupSequence(s => s.GetServiceIdentitiesIterator())
                .Returns(iterator.Object)
                .Returns(iterator_updated.Object);

            // Act
            var updatedIdentities = new List<ServiceIdentity>();
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d1"), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(refreshDelaySec));
            deviceScopeIdentitiesCache.ServiceIdentityUpdated += (sender, identity) => updatedIdentities.Add(identity);

            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));
            Option<ServiceIdentity> duringDelayReceivedServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentity(id1);

            // Wait for delay to expire and try again
            await Task.Delay(TimeSpan.FromSeconds(refreshDelaySec + 1));
            deviceScopeIdentitiesCache.InitiateCacheRefresh();
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromMinutes(1));
            var afterDelayReceivedServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentity(id1);

            Assert.Equal(si1_initial, duringDelayReceivedServiceIdentity.OrDefault());
            Assert.Equal(si1_updated, afterDelayReceivedServiceIdentity.OrDefault());
        }

        [Fact]
        public async Task RefreshCacheCycle_EmptyStore_ShouldRetry()
        {
            // Arrange
            var store = GetEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string leafId = "leaf";
            string leaf2Id = "leaf2";
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);
            var leaf2 = new ServiceIdentity(leaf2Id, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();
            serviceIdentityHierarchy.SetupSequence(s => s.Get(leafId))
                .ReturnsAsync(Option.None<ServiceIdentity>())
                .ReturnsAsync(Option.Some(leaf))
                .ReturnsAsync(Option.Some(leaf));
            serviceIdentityHierarchy.Setup(s => s.GetAllIds()).ReturnsAsync(new List<string>());
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns("edge");

            var failingServiceIdentityIterator = new Mock<IServiceIdentitiesIterator>();
            failingServiceIdentityIterator.Setup(s => s.HasNext).Returns(true);
            failingServiceIdentityIterator.Setup(s => s.GetNext())
                .ThrowsAsync(new Exception());

            var serviceIdentityIterator = new Mock<IServiceIdentitiesIterator>();
            serviceIdentityIterator.SetupSequence(s => s.HasNext)
                .Returns(true)
                .Returns(false);
            serviceIdentityIterator.Setup(s => s.GetNext())
                .ReturnsAsync(new List<ServiceIdentity>() { leaf, new ServiceIdentity("edge", "1234", edgeCapability, serviceAuth, ServiceIdentityStatus.Enabled) });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.SetupSequence(s => s.GetServiceIdentitiesIterator())
                .Returns(failingServiceIdentityIterator.Object)
                .Returns(failingServiceIdentityIterator.Object)
                .Returns(serviceIdentityIterator.Object);
            serviceProxy.Setup(s => s.GetServiceIdentity(leaf2Id, It.IsAny<string>())).ReturnsAsync(Option.Some(leaf2));

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0), TimeSpan.FromSeconds(0));

            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromSeconds(20));

            // Act
            var leaf1ServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentity(leafId);
            // after cache cycle was initialized should allow refresh single identity
            await deviceScopeIdentitiesCache.RefreshServiceIdentity(leaf2Id);

            // Assert
            Assert.Equal(ServiceIdentityStatus.Enabled, leaf1ServiceIdentity.OrDefault().Status);
            Assert.Equal(leaf, leaf1ServiceIdentity.OrDefault());
            serviceIdentityHierarchy.VerifyAll();
            serviceProxy.Verify(s => s.GetServiceIdentity(leafId, It.IsAny<string>()), Times.Never);
            serviceProxy.Verify(s => s.GetServiceIdentity(leaf2Id, It.IsAny<string>()), Times.Once);
            serviceProxy.Verify(s => s.GetServiceIdentitiesIterator(), Times.Exactly(3));
        }

        [Fact]
        public async Task ReadFromCache_WithEmptyEdgeDeviceScope_ShouldRestore()
        {
            // Arrange
            string edgeDeviceId = "edge";
            string leafId = "leaf1";
            var store = await GetEntityStoreVersion1_1("cache", edgeDeviceId, leafId);

            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(ServiceAuthenticationType.None);

            string deviceScope = "ms-azure-iot-edge://edge-1234";
            var leaf = new ServiceIdentity(leafId, null, deviceScope, new List<string> { deviceScope }, "12345", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);
            var module = new ServiceIdentity(edgeDeviceId, "m1", null, new List<string> { }, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);

            var serviceIdentityIterator = new Mock<IServiceIdentitiesIterator>();
            serviceIdentityIterator.Setup(s => s.HasNext)
                .Returns(false);

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree(edgeDeviceId), Mock.Of<IServiceProxy>(), store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0), TimeSpan.FromSeconds(0));

            // Act
            var leaf1ServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentity(leafId);
            var moduleServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentity(module.Id);

            // Assert
            Assert.Equal(leaf, leaf1ServiceIdentity.OrDefault());
            Assert.Equal(module, moduleServiceIdentity.OrDefault());
        }

        [Fact]
        public async Task RefreshCacheCycle_PopulatedStore_ShouldNotRetry()
        {
            // Arrange
            var store = await GetPopulatedEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string leafId = "leaf";
            string leaf2Id = "leaf2";
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);
            var leaf2 = new ServiceIdentity(leaf2Id, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();
            serviceIdentityHierarchy.SetupSequence(s => s.Get(leafId))
                .ReturnsAsync(Option.None<ServiceIdentity>())
                .ReturnsAsync(Option.Some(leaf));
            serviceIdentityHierarchy.SetupSequence(s => s.Get(leaf2Id))
                .ReturnsAsync(Option.None<ServiceIdentity>())
                .ReturnsAsync(Option.Some(leaf2));
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns("edge");

            var failingServiceIdentityIterator = new Mock<IServiceIdentitiesIterator>();
            failingServiceIdentityIterator.Setup(s => s.HasNext).Returns(true);
            failingServiceIdentityIterator.Setup(s => s.GetNext())
                .ThrowsAsync(new Exception());

            var serviceIdentityIterator = new Mock<IServiceIdentitiesIterator>();
            serviceIdentityIterator.Setup(s => s.HasNext)
                .Returns(true);
            serviceIdentityIterator.Setup(s => s.GetNext())
                .ReturnsAsync(new List<ServiceIdentity>() { leaf });

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.SetupSequence(s => s.GetServiceIdentitiesIterator())
                .Returns(failingServiceIdentityIterator.Object)
                .Returns(serviceIdentityIterator.Object);
            serviceProxy.Setup(s => s.GetServiceIdentity(leaf2Id, It.IsAny<string>())).ReturnsAsync(Option.Some(leaf2));

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act
            await deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromSeconds(5));

            // after cache cycle was initialized should allow refresh single identity
            await deviceScopeIdentitiesCache.RefreshServiceIdentity(leafId);
            var leaf1ServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentity(leafId);
            // after cache cycle was initialized should allow refresh single identity
            await deviceScopeIdentitiesCache.RefreshServiceIdentity(leaf2Id);

            // Assert
            Assert.Equal(ServiceIdentityStatus.Enabled, leaf1ServiceIdentity.OrDefault().Status);
            Assert.Equal(leaf, leaf1ServiceIdentity.OrDefault());
            serviceIdentityHierarchy.VerifyAll();
            serviceProxy.Verify(s => s.GetServiceIdentity(leafId, It.IsAny<string>()), Times.Once);
            serviceProxy.Verify(s => s.GetServiceIdentity(leaf2Id, It.IsAny<string>()), Times.Once);
            serviceProxy.Verify(s => s.GetServiceIdentitiesIterator(), Times.Once);
            serviceIdentityIterator.Verify(s => s.HasNext, Times.Never);
        }

        [Fact]
        public async Task RefreshServiceIdentityState_FromService_WithCacheNotInitiliazed_ShouldNotRefresh()
        {
            // Arrange
            var store = GetEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string leafId = "leaf";
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Disabled);
            var updatedLeaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();
            serviceIdentityHierarchy.SetupSequence(s => s.Get(leafId))
                .ReturnsAsync(Option.Some(leaf))
                .ReturnsAsync(Option.Some(updatedLeaf));
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns("edge");

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentity(leafId, It.IsAny<string>())).ReturnsAsync(Option.Some(updatedLeaf));

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act
            await deviceScopeIdentitiesCache.RefreshServiceIdentity(leafId);
            var updatedServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentity(leafId);

            // Assert
            Assert.Equal(ServiceIdentityStatus.Disabled, updatedServiceIdentity.OrDefault().Status);
            Assert.Equal(leaf, updatedServiceIdentity.OrDefault());
            Assert.NotEqual(updatedLeaf, updatedServiceIdentity.OrDefault());
            serviceIdentityHierarchy.VerifyAll();
            serviceProxy.Verify(s => s.GetServiceIdentity(leafId, It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task RefreshServiceIdentityState_FromService_WithCacheInitiliazed_ShouldRefresh()
        {
            // Arrange
            var store = await GetPopulatedEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string leafId = "leaf";
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Disabled);
            var updatedLeaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();
            serviceIdentityHierarchy.SetupSequence(s => s.Get(leafId))
                .ReturnsAsync(Option.Some(leaf))
                .ReturnsAsync(Option.Some(updatedLeaf));
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns("edge");

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentity(leafId, It.IsAny<string>())).ReturnsAsync(Option.Some(updatedLeaf));

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act
            await deviceScopeIdentitiesCache.RefreshServiceIdentity(leafId);
            var updatedServiceIdentity = await deviceScopeIdentitiesCache.GetServiceIdentity(leafId);

            // Assert
            Assert.Equal(ServiceIdentityStatus.Enabled, updatedServiceIdentity.OrDefault().Status);
            Assert.Equal(updatedLeaf, updatedServiceIdentity.OrDefault());
            Assert.NotEqual(leaf, updatedServiceIdentity.OrDefault());
            serviceIdentityHierarchy.VerifyAll();
            serviceProxy.Verify(s => s.GetServiceIdentity(leafId, It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task VerifyServiceIdentityState_FromService_WithException()
        {
            // Arrange
            var store = await GetPopulatedEntityStore("cache");

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentity("d2", It.IsAny<string>())).ThrowsAsync(new DeviceInvalidStateException("Device is out of scope."));
            serviceProxy.Setup(s => s.GetServiceIdentity("d2", "m1", It.IsAny<string>())).ThrowsAsync(new DeviceInvalidStateException("Device is out of scope."));

            DeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("deviceId"), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));

            // Act
            var deviceInvalidStateException = await Assert.ThrowsAsync<DeviceInvalidStateException>(() => deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState("d2", false, true));
            var moduleInvalidStateException = await Assert.ThrowsAsync<DeviceInvalidStateException>(() => deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState("d2/m1", false, true));

            // Assert
            Assert.Contains("Device is out of scope.", deviceInvalidStateException.Message);
            Assert.Contains("Device is out of scope.", moduleInvalidStateException.Message);
            serviceProxy.VerifyAll();
        }

        [Fact]
        public async Task VerifyServiceIdentityState_FromService_WithDisabled()
        {
            // Arrange
            var store = await GetPopulatedEntityStore("cache");
            var serviceAuthenticationNone = new ServiceAuthentication(ServiceAuthenticationType.None);
            var serviceAuthenticationSas = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));

            var si_device = new ServiceIdentity("d2", "1234", new List<string>() { Constants.IotEdgeIdentityCapability }, serviceAuthenticationNone, ServiceIdentityStatus.Disabled);
            var si_module = new ServiceIdentity("d2", "m1", "e1", Enumerable.Empty<string>(), "2345", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Disabled);

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentity("d2", It.IsAny<string>())).ReturnsAsync(Option.Some(si_device));
            serviceProxy.Setup(s => s.GetServiceIdentity("d2", "m1", It.IsAny<string>())).ReturnsAsync((Option.Some(si_module), Option.None<ServiceIdentity>()));

            DeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d2"), serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));

            // Act
            var deviceInvalidStateException = await Assert.ThrowsAsync<DeviceInvalidStateException>(() => deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState("d2", false, true));
            var moduleInvalidStateException = await Assert.ThrowsAsync<DeviceInvalidStateException>(() => deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState("d2/m1", false, true));

            // Assert
            Assert.Contains("Device is disabled.", deviceInvalidStateException.Message);
            Assert.Contains("Device is disabled.", moduleInvalidStateException.Message);
            serviceProxy.VerifyAll();
        }

        [Fact]
        public async Task VerifyServiceIdentityState_FromService_WithRemovedFromScopeTest()
        {
            // Arrange
            var refreshDelay = TimeSpan.FromSeconds(2);
            var store = await GetPopulatedEntityStore("cache");
            var serviceAuthenticationSas = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));

            var si_device = new ServiceIdentity("d2", "1234", new List<string>() { Constants.IotEdgeIdentityCapability }, serviceAuthenticationSas, ServiceIdentityStatus.Enabled);
            var si_module = new ServiceIdentity("d2", "m1", "e1", Enumerable.Empty<string>(), "1234", Enumerable.Empty<string>(), serviceAuthenticationSas, ServiceIdentityStatus.Enabled);

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentity("d2", It.IsAny<string>())).ReturnsAsync(Option.Some(si_device));
            serviceProxy.Setup(s => s.GetServiceIdentity("d2", "m1", It.IsAny<string>())).ReturnsAsync((Option.Some(si_module), Option.None<ServiceIdentity>()));

            DeviceScopeIdentitiesCache deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("d2"), serviceProxy.Object, store, TimeSpan.FromHours(1), refreshDelay);

            await deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState("d2", false, true);
            await deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState("d2/m1", false, true);

            serviceProxy.Setup(s => s.GetServiceIdentity("d2", It.IsAny<string>())).ThrowsAsync(new DeviceInvalidStateException("Device is out of scope."));
            serviceProxy.Setup(s => s.GetServiceIdentity("d2", "m1", It.IsAny<string>())).ThrowsAsync(new DeviceInvalidStateException("Device is out of scope."));

            await deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState("d2", false, true);
            await deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState("d2/m1", false, true);

            // Act
            await Task.Delay(refreshDelay + TimeSpan.FromSeconds(5));
            var deviceInvalidStateException = await Assert.ThrowsAsync<DeviceInvalidStateException>(() => deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState("d2", false, true));
            var moduleInvalidStateException = await Assert.ThrowsAsync<DeviceInvalidStateException>(() => deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState("d2/m1", false, true));

            // Assert
            Assert.Contains("Device is out of scope.", deviceInvalidStateException.Message);
            Assert.Contains("Device is out of scope.", moduleInvalidStateException.Message);
            serviceProxy.VerifyAll();
        }

        [Fact]
        public async Task VerifyServiceIdentityAuthChain_Enabled_ShouldSucceed()
        {
            // Arrange
            var store = GetEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string parentEdgeId = "parentEdge";
            string childEdgeId = "childEdge";
            string leafId = "leaf";
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);
            string authChain = leafId + ";" + childEdgeId + ";" + parentEdgeId;

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();
            serviceIdentityHierarchy.Setup(s => s.Get(leafId)).ReturnsAsync(Option.Some(leaf));
            serviceIdentityHierarchy.Setup(s => s.TryGetAuthChain(leafId)).ReturnsAsync(Try.Success(authChain));
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns(parentEdgeId);

            var identitiesIterator = new Mock<IServiceIdentitiesIterator>();
            identitiesIterator.Setup(i => i.HasNext).Returns(false);
            var serviceProxy = new Mock<IServiceProxy>();

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act
            var authChainActual = await deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState(leafId, true, false);

            // Assert
            Assert.Equal(authChain, authChainActual);
            serviceIdentityHierarchy.VerifyAll();
            serviceProxy.VerifyAll();
        }

        [Fact]
        public async Task VerifyServiceIdentityAuthChain_Enabled_DisabledAfterRefresh_ShouldThrow()
        {
            // Arrange
            var store = await GetPopulatedEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string parentEdgeId = "parentEdge";
            string childEdgeId = "childEdge";
            string leafId = "leaf";
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);
            var updatedLeaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Disabled);
            string authChain = leafId + ";" + childEdgeId + ";" + parentEdgeId;

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();

            serviceIdentityHierarchy.SetupSequence(s => s.Get(leafId))
                .ReturnsAsync(Option.Some(leaf))
                .ReturnsAsync(Option.Some(updatedLeaf));
            serviceIdentityHierarchy.Setup(s => s.TryGetAuthChain(leafId)).ReturnsAsync(Try.Success(authChain));
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns(parentEdgeId);

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentity(leafId, It.Is<string>(id => id == childEdgeId))).ReturnsAsync(Option.Some(updatedLeaf));

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act / Assert
            var ex = await Assert.ThrowsAsync<DeviceInvalidStateException>(() => deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState(leafId, true, true));
            Assert.Contains("Device is disabled.", ex.Message);
            serviceIdentityHierarchy.VerifyAll();
            serviceProxy.VerifyAll();
        }

        [Fact]
        public async Task VerifyServiceIdentityAuthChain_Disabled_ShouldThrow()
        {
            // Arrange
            var store = GetEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string parentEdgeId = "parentEdge";
            string childEdgeId = "childEdge";
            string leafId = "leaf";
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Disabled);
            string authChain = leafId + ";" + childEdgeId + ";" + parentEdgeId;

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();
            serviceIdentityHierarchy.Setup(s => s.Get(leafId)).ReturnsAsync(Option.Some(leaf));
            serviceIdentityHierarchy.Setup(s => s.TryGetAuthChain(leafId)).ReturnsAsync(Try.Success(authChain));
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns(parentEdgeId);

            var serviceProxy = new Mock<IServiceProxy>();

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act / Assert
            var ex = await Assert.ThrowsAsync<DeviceInvalidStateException>(() => deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState(leafId, true, false));
            Assert.Contains("Device is disabled.", ex.Message);
            serviceIdentityHierarchy.VerifyAll();
            serviceProxy.VerifyAll();
        }

        [Fact]
        public async Task VerifyServiceIdentityAuthChain_Disabled_EnabledAfterRefresh_ShouldSucceed()
        {
            // Arrange
            var store = await GetPopulatedEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string parentEdgeId = "parentEdge";
            string childEdgeId = "childEdge";
            string leafId = "leaf";
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Disabled);
            var updatedLeaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);
            string authChain = leafId + ";" + childEdgeId + ";" + parentEdgeId;

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();
            serviceIdentityHierarchy.SetupSequence(s => s.Get(leafId))
                .ReturnsAsync(Option.Some(leaf))
                .ReturnsAsync(Option.Some(updatedLeaf));
            serviceIdentityHierarchy.Setup(s => s.TryGetAuthChain(leafId)).ReturnsAsync(Try.Success(authChain));
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns(parentEdgeId);

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentity(leafId, It.Is<string>(id => id == childEdgeId))).ReturnsAsync(Option.Some(updatedLeaf));

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act
            var authChainActual = await deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState(leafId, true, true);

            // Assert
            Assert.Equal(authChain, authChainActual);
            serviceIdentityHierarchy.VerifyAll();
            serviceProxy.VerifyAll();
        }

        [Fact]
        public async Task VerifyServiceIdentityAuthChain_Disabled_EnabledAfterRefresh_ObBehalfOfEdgeDevice_ShouldSucceed()
        {
            // Arrange
            var store = await GetPopulatedEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string leafId = "leaf";
            string edgeDeviceId = "edgeDeviceId";
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Disabled);
            var updatedLeaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);
            string authChain = leafId;

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();
            serviceIdentityHierarchy.SetupSequence(s => s.Get(leafId))
                .ReturnsAsync(Option.Some(leaf))
                .ReturnsAsync(Option.Some(updatedLeaf));
            serviceIdentityHierarchy.Setup(s => s.TryGetAuthChain(leafId)).ReturnsAsync(Try.Success(authChain));
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns(edgeDeviceId);

            var serviceProxy = new Mock<IServiceProxy>();
            serviceProxy.Setup(s => s.GetServiceIdentity(leafId, It.Is<string>(id => id == edgeDeviceId))).ReturnsAsync(Option.Some(updatedLeaf));

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act
            var authChainActual = await deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState(leafId, true, true);

            // Assert
            Assert.Equal(authChain, authChainActual);
            serviceIdentityHierarchy.VerifyAll();
            serviceProxy.VerifyAll();
        }

        [Fact]
        public async Task VerifyServiceIdentityAuthChain_NoAuthChain_ShouldThrow()
        {
            // Arrange
            var store = GetEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string parentEdgeId = "parentEdge";
            string childEdgeId = "childEdge";
            string leafId = "leaf";
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);
            string authChain = leafId + ";" + childEdgeId + ";" + parentEdgeId;

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns(parentEdgeId);

            var leafInHierarchy = Option.None<ServiceIdentity>();
            serviceIdentityHierarchy.Setup(s => s.TryGetAuthChain(leafId)).ReturnsAsync(Try<string>.Failure(new DeviceInvalidStateException("Device is out of scope.")));

            var serviceProxy = new Mock<IServiceProxy>();

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act / Assert
            var ex = await Assert.ThrowsAsync<DeviceInvalidStateException>(() => deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState(leafId, true, false));
            Assert.Contains("Device is out of scope.", ex.Message);
            serviceIdentityHierarchy.VerifyAll();
            serviceProxy.VerifyAll();
        }

        [Fact]
        public async Task VerifyServiceIdentityAuthChain_Enabled_NoAuthChainAfterRefresh_ShouldThrow()
        {
            // Arrange
            var store = await GetPopulatedEntityStore("cache");
            List<string> edgeCapability = new List<string>() { Constants.IotEdgeIdentityCapability };
            var serviceAuth = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            string parentEdgeId = "parentEdge";
            string childEdgeId = "childEdge";
            string leafId = "leaf";
            var leaf = new ServiceIdentity(leafId, "1234", Enumerable.Empty<string>(), serviceAuth, ServiceIdentityStatus.Enabled);
            string authChain = leafId + ";" + childEdgeId + ";" + parentEdgeId;

            var serviceIdentityHierarchy = new Mock<IServiceIdentityHierarchy>();

            var leafInHierarchy = Option.Some(leaf);
            serviceIdentityHierarchy.Setup(s => s.Get(leafId)).ReturnsAsync(leafInHierarchy);
            serviceIdentityHierarchy.SetupSequence(s => s.TryGetAuthChain(leafId)).ReturnsAsync(Try.Success(authChain)).ReturnsAsync(Try<string>.Failure(new DeviceInvalidStateException("Device is out of scope.")));
            serviceIdentityHierarchy.Setup(s => s.GetActorDeviceId()).Returns(parentEdgeId);

            var serviceProxy = new Mock<IServiceProxy>();

            var deviceScopeIdentitiesCache = await DeviceScopeIdentitiesCache.Create(serviceIdentityHierarchy.Object, serviceProxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromSeconds(0));

            // Act / Assert
            var ex = await Assert.ThrowsAsync<DeviceInvalidStateException>(() => deviceScopeIdentitiesCache.VerifyServiceIdentityAuthChainState(leafId, true, true));
            Assert.Contains("Device is out of scope.", ex.Message);
            serviceIdentityHierarchy.VerifyAll();
            serviceProxy.VerifyAll();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RefreshModuleAfterEmptyScopePreservesParentAsync(bool includeParent)
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var parent = new ServiceIdentity("edge", null, "scope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, ServiceIdentityStatus.Enabled);
            var module = new ServiceIdentity("edge", "m1", null, Enumerable.Empty<string>(), "2345", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var bootstrap = new ServiceIdentity("edge", Constants.EdgeHubModuleId, null, Enumerable.Empty<string>(), "3456", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var tree = new ServiceIdentityTree("edge");
            await tree.AddOrUpdate(bootstrap);
            var store = GetEntityStore("cache");
            await store.Put(bootstrap.Id, new DeviceScopeIdentitiesCache.StoredServiceIdentity(bootstrap).ToJson());
            var iterator = new Mock<IServiceIdentitiesIterator>(MockBehavior.Strict);
            iterator.Setup(i => i.HasNext).Returns(false);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("edge", "m1", "edge"))
                .ReturnsAsync((Option.Some(module), includeParent ? Option.Some(parent) : Option.None<ServiceIdentity>()));
            if (!includeParent)
            {
                proxy.Setup(p => p.GetServiceIdentity("edge", "edge")).ReturnsAsync(Option.None<ServiceIdentity>());
            }

            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(tree, proxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));
            Assert.False((await cache.GetServiceIdentity("edge")).HasValue);

            await cache.RefreshServiceIdentity(module.Id);

            Assert.Equal(module, (await cache.GetServiceIdentity(module.Id)).OrDefault());
            Assert.True((await store.Get(module.Id)).HasValue);
            if (includeParent)
            {
                Assert.Equal(parent, (await cache.GetServiceIdentity(parent.Id)).OrDefault());
                Assert.True((await store.Get(parent.Id)).HasValue);
                Assert.Equal("edge/m1;edge", (await cache.GetAuthChain(module.Id)).OrDefault());
                Assert.Equal("edge/m1;edge", await cache.VerifyServiceIdentityAuthChainState(module.Id, true, false));
                Assert.Equal("edge/m1;edge", await cache.VerifyServiceIdentityAuthChainState(module.Id, true, true));
            }
            else
            {
                Assert.False((await cache.GetServiceIdentity(parent.Id)).HasValue);
                Assert.False((await cache.GetAuthChain(module.Id)).HasValue);
                await Assert.ThrowsAsync<DeviceInvalidStateException>(() => cache.VerifyServiceIdentityAuthChainState(module.Id, true, false));
                await Assert.ThrowsAsync<DeviceInvalidStateException>(() => cache.VerifyServiceIdentityAuthChainState(module.Id, true, true));
            }

            proxy.Verify(p => p.GetServiceIdentity("edge", "m1", "edge"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentitiesIterator(), Times.Once);
            iterator.VerifyGet(i => i.HasNext, Times.AtLeastOnce);
            proxy.Verify(p => p.GetServiceIdentity("edge", "edge"), includeParent ? Times.Never() : Times.Once());
        }

        [Fact]
        public async Task RefreshModulePreservesDisabledParentAsync()
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var parent = new ServiceIdentity("edge", null, "scope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, ServiceIdentityStatus.Disabled);
            var module = new ServiceIdentity("edge", "m1", null, Enumerable.Empty<string>(), "2345", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.Setup(i => i.HasNext).Returns(false);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("edge", "m1", "edge")).ReturnsAsync((Option.Some(module), Option.Some(parent)));
            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("edge"), proxy.Object, await GetPopulatedEntityStore("cache"), TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            await cache.RefreshServiceIdentity(module.Id);

            Assert.Equal(parent, (await cache.GetServiceIdentity(parent.Id)).OrDefault());
            Assert.Equal(module, (await cache.GetServiceIdentity(module.Id)).OrDefault());
            Assert.False((await cache.GetAuthChain(module.Id)).HasValue);
            proxy.Verify(p => p.GetServiceIdentity("edge", "m1", "edge"), Times.Once);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task StaleModuleLookupDoesNotUndoConcurrentParentChangeAsync(bool removeParent)
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var enabledParent = new ServiceIdentity("edge", null, "scope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, ServiceIdentityStatus.Enabled);
            var disabledParent = new ServiceIdentity("edge", null, "scope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, ServiceIdentityStatus.Disabled);
            var module = new ServiceIdentity("edge", "m1", null, Enumerable.Empty<string>(), "2345", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.Setup(i => i.HasNext).Returns(false);
            var moduleRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var moduleResponse = new TaskCompletionSource<(Option<ServiceIdentity>, Option<ServiceIdentity>)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("edge", "m1", "edge"))
                .Callback(() => moduleRequested.SetResult(true))
                .Returns(moduleResponse.Task);
            proxy.Setup(p => p.GetServiceIdentity("edge", "edge")).ReturnsAsync(removeParent ? Option.None<ServiceIdentity>() : Option.Some(disabledParent));
            var store = await GetPopulatedEntityStore("cache");
            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("edge"), proxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            Task moduleRefresh = cache.RefreshServiceIdentity(module.Id);
            await moduleRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await cache.RefreshServiceIdentity(disabledParent.Id);
            moduleResponse.SetResult((Option.Some(module), Option.Some(enabledParent)));
            await moduleRefresh;

            if (removeParent)
            {
                Assert.False((await cache.GetServiceIdentity("edge")).HasValue);
                Assert.False((await store.Get("edge")).HasValue);
            }
            else
            {
                Assert.Equal(disabledParent, (await cache.GetServiceIdentity(disabledParent.Id)).OrDefault());
                var storedParent = JsonConvert.DeserializeObject<DeviceScopeIdentitiesCache.StoredServiceIdentity>((await store.Get(disabledParent.Id)).OrDefault());
                Assert.Equal(disabledParent, storedParent.ServiceIdentity.OrDefault());
            }

            Assert.Equal(module, (await cache.GetServiceIdentity(module.Id)).OrDefault());
            Assert.False((await cache.GetAuthChain(module.Id)).HasValue);
            proxy.Verify(p => p.GetServiceIdentity("edge", "m1", "edge"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity("edge", "edge"), Times.Exactly(removeParent ? 2 : 1));
        }

        [Fact]
        public async Task RefreshModuleKeepsCachedNonEdgeParentAttachedAsync()
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var edge = new ServiceIdentity("edge", null, "edgeScope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, ServiceIdentityStatus.Enabled);
            var device = new ServiceIdentity("d1", null, null, new[] { "edgeScope" }, "2345", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var returnedDevice = new ServiceIdentity("d1", null, null, new[] { "edgeScope" }, "3456", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var module = new ServiceIdentity("d1", "m1", null, Enumerable.Empty<string>(), "4567", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.SetupSequence(i => i.HasNext).Returns(true).Returns(false);
            iterator.Setup(i => i.GetNext()).ReturnsAsync(new[] { edge, device, module });
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("d1", "m1", "edge")).ReturnsAsync((Option.Some(module), Option.Some(returnedDevice)));
            var store = GetEntityStore("cache");
            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("edge"), proxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));
            Assert.Equal("d1/m1;d1;edge", (await cache.GetAuthChain(module.Id)).OrDefault());

            await cache.RefreshServiceIdentity(module.Id);

            Assert.Equal(device, (await cache.GetServiceIdentity(device.Id)).OrDefault());
            var storedParent = JsonConvert.DeserializeObject<DeviceScopeIdentitiesCache.StoredServiceIdentity>((await store.Get(device.Id)).OrDefault());
            Assert.Equal(device, storedParent.ServiceIdentity.OrDefault());
            Assert.Equal("d1/m1;d1;edge", (await cache.GetAuthChain(module.Id)).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity("d1", "m1", "edge"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task RefreshLeafAfterEmptyScopeRecoversGatewayAsync()
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var gateway = new ServiceIdentity("edge", null, "scope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, ServiceIdentityStatus.Enabled);
            var leaf = new ServiceIdentity("leaf", null, null, new[] { "scope" }, "2345", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var iterator = new Mock<IServiceIdentitiesIterator>(MockBehavior.Strict);
            iterator.Setup(i => i.HasNext).Returns(false);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("leaf", "edge")).ReturnsAsync(Option.Some(leaf));
            proxy.Setup(p => p.GetServiceIdentity("edge", "edge")).ReturnsAsync(Option.Some(gateway));
            var store = await GetPopulatedEntityStore("cache");
            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("edge"), proxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));
            Assert.False((await cache.GetServiceIdentity("edge")).HasValue);

            await cache.RefreshServiceIdentity(leaf.Id);

            Assert.Equal(leaf, (await cache.GetServiceIdentity(leaf.Id)).OrDefault());
            Assert.Equal(gateway, (await cache.GetServiceIdentity(gateway.Id)).OrDefault());
            Assert.Equal(gateway, JsonConvert.DeserializeObject<DeviceScopeIdentitiesCache.StoredServiceIdentity>((await store.Get(gateway.Id)).OrDefault()).ServiceIdentity.OrDefault());
            Assert.Equal("leaf;edge", (await cache.GetAuthChain(leaf.Id)).OrDefault());
            Assert.Equal("leaf;edge", await cache.VerifyServiceIdentityAuthChainState(leaf.Id, true, true));
            proxy.Verify(p => p.GetServiceIdentity("leaf", "edge"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity("edge", "edge"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentitiesIterator(), Times.Once);
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("disabled")]
        [InlineData("no-scope")]
        [InlineData("wrong-id")]
        [InlineData("not-edge")]
        [InlineData("transient-error")]
        [InlineData("out-of-scope")]
        public async Task RefreshLeafRejectsInvalidGatewayAndThrottlesRecoveryAsync(string parentCase)
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var gateway = new ServiceIdentity(
                parentCase == "wrong-id" ? "other" : "edge",
                null,
                parentCase == "no-scope" ? null : "scope",
                Enumerable.Empty<string>(),
                "1234",
                parentCase == "not-edge" ? Enumerable.Empty<string>() : new[] { Constants.IotEdgeIdentityCapability },
                authentication,
                parentCase == "disabled" ? ServiceIdentityStatus.Disabled : ServiceIdentityStatus.Enabled);
            var leaf = new ServiceIdentity("leaf", null, null, new[] { "scope" }, "2345", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var sibling = new ServiceIdentity("sibling", null, null, new[] { "scope" }, "3456", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.Setup(i => i.HasNext).Returns(false);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("leaf", "edge")).ReturnsAsync(Option.Some(leaf));
            proxy.Setup(p => p.GetServiceIdentity("sibling", "edge")).ReturnsAsync(Option.Some(sibling));
            if (parentCase == "transient-error")
            {
                proxy.Setup(p => p.GetServiceIdentity("edge", "edge")).ThrowsAsync(new TimeoutException("Parent lookup timed out"));
            }
            else if (parentCase == "out-of-scope")
            {
                proxy.Setup(p => p.GetServiceIdentity("edge", "edge")).ThrowsAsync(new DeviceInvalidStateException("Parent is out of scope"));
            }
            else
            {
                proxy.Setup(p => p.GetServiceIdentity("edge", "edge")).ReturnsAsync(parentCase == "missing" ? Option.None<ServiceIdentity>() : Option.Some(gateway));
            }

            var store = await GetPopulatedEntityStore("cache");
            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("edge"), proxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            await cache.RefreshServiceIdentity(leaf.Id);
            await cache.RefreshServiceIdentity(sibling.Id);

            Assert.Equal(leaf, (await cache.GetServiceIdentity(leaf.Id)).OrDefault());
            Assert.Equal(sibling, (await cache.GetServiceIdentity(sibling.Id)).OrDefault());
            Assert.True((await store.Get(leaf.Id)).HasValue);
            Assert.False((await store.Get("edge")).HasValue);
            Assert.False((await cache.GetServiceIdentity("edge")).HasValue);
            Assert.False((await cache.GetAuthChain(leaf.Id)).HasValue);
            await Assert.ThrowsAsync<DeviceInvalidStateException>(() => cache.VerifyServiceIdentityAuthChainState(leaf.Id, true, true));
            proxy.Verify(p => p.GetServiceIdentity("edge", "edge"), Times.Once);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ConcurrentLeafRefreshesShareGatewayLookupAsync(bool includeParent)
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var gateway = new ServiceIdentity("edge", null, "scope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, ServiceIdentityStatus.Enabled);
            var leaf = new ServiceIdentity("leaf", null, null, new[] { "scope" }, "2345", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var sibling = new ServiceIdentity("sibling", null, null, new[] { "scope" }, "3456", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var response = new TaskCompletionSource<Option<ServiceIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.Setup(i => i.HasNext).Returns(false);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("leaf", "edge")).ReturnsAsync(Option.Some(leaf));
            proxy.Setup(p => p.GetServiceIdentity("sibling", "edge")).ReturnsAsync(Option.Some(sibling));
            proxy.Setup(p => p.GetServiceIdentity("edge", "edge")).Callback(() => requested.SetResult(true)).Returns(response.Task);
            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("edge"), proxy.Object, await GetPopulatedEntityStore("cache"), TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            Task first = cache.RefreshServiceIdentity(leaf.Id);
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Task second = cache.RefreshServiceIdentity(sibling.Id);
            response.SetResult(includeParent ? Option.Some(gateway) : Option.None<ServiceIdentity>());
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(includeParent, (await cache.GetAuthChain(leaf.Id)).HasValue);
            Assert.Equal(includeParent, (await cache.GetAuthChain(sibling.Id)).HasValue);
            proxy.Verify(p => p.GetServiceIdentity("edge", "edge"), Times.Once);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task LeafGatewayRecoveryDoesNotUndoConcurrentParentChangeAsync(bool removeParent)
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var gateway = new ServiceIdentity("edge", null, "scope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, ServiceIdentityStatus.Enabled);
            var disabledGateway = new ServiceIdentity("edge", null, "scope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, ServiceIdentityStatus.Disabled);
            var leaf = new ServiceIdentity("leaf", null, null, new[] { "scope" }, "2345", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var response = new TaskCompletionSource<Option<ServiceIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.Setup(i => i.HasNext).Returns(false);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("leaf", "edge")).ReturnsAsync(Option.Some(leaf));
            proxy.SetupSequence(p => p.GetServiceIdentity("edge", "edge"))
                .Returns(() =>
                {
                    requested.SetResult(true);
                    return response.Task;
                })
                .ReturnsAsync(removeParent ? Option.None<ServiceIdentity>() : Option.Some(disabledGateway));
            var store = await GetPopulatedEntityStore("cache");
            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("edge"), proxy.Object, store, TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            Task leafRefresh = cache.RefreshServiceIdentity(leaf.Id);
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await cache.RefreshServiceIdentity("edge");
            response.SetResult(Option.Some(gateway));
            await leafRefresh.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(leaf, (await cache.GetServiceIdentity(leaf.Id)).OrDefault());
            Assert.False((await cache.GetAuthChain(leaf.Id)).HasValue);
            if (removeParent)
            {
                Assert.False((await cache.GetServiceIdentity("edge")).HasValue);
                Assert.False((await store.Get("edge")).HasValue);
            }
            else
            {
                Assert.Equal(disabledGateway, (await cache.GetServiceIdentity("edge")).OrDefault());
                Assert.Equal(disabledGateway, JsonConvert.DeserializeObject<DeviceScopeIdentitiesCache.StoredServiceIdentity>((await store.Get("edge")).OrDefault()).ServiceIdentity.OrDefault());
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task LeafRefreshDoesNotReplaceCachedGatewayAsync(bool disabled)
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var gateway = new ServiceIdentity("edge", null, "scope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, disabled ? ServiceIdentityStatus.Disabled : ServiceIdentityStatus.Enabled);
            var leaf = new ServiceIdentity("leaf", null, null, new[] { "scope" }, "2345", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.SetupSequence(i => i.HasNext).Returns(true).Returns(false);
            iterator.Setup(i => i.GetNext()).ReturnsAsync(new[] { gateway });
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("leaf", "edge")).ReturnsAsync(Option.Some(leaf));
            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("edge"), proxy.Object, GetEntityStore("cache"), TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            await cache.RefreshServiceIdentity(leaf.Id);

            Assert.Equal(gateway, (await cache.GetServiceIdentity("edge")).OrDefault());
            Assert.Equal(!disabled, (await cache.GetAuthChain(leaf.Id)).HasValue);
            proxy.Verify(p => p.GetServiceIdentity("edge", "edge"), Times.Never);
        }

        [Fact]
        public async Task LeafRefreshWithCachedGatewayDoesNotWaitForRecoveryAsync()
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var gateway = new ServiceIdentity("edge", null, "scope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, ServiceIdentityStatus.Enabled);
            var leaf = new ServiceIdentity("leaf", null, null, new[] { "scope" }, "2345", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var sibling = new ServiceIdentity("sibling", null, null, new[] { "scope" }, "3456", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var response = new TaskCompletionSource<Option<ServiceIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.Setup(i => i.HasNext).Returns(false);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("leaf", "edge")).ReturnsAsync(Option.Some(leaf));
            proxy.Setup(p => p.GetServiceIdentity("sibling", "edge")).ReturnsAsync(Option.Some(sibling));
            proxy.SetupSequence(p => p.GetServiceIdentity("edge", "edge"))
                .Returns(() =>
                {
                    requested.SetResult(true);
                    return response.Task;
                })
                .ReturnsAsync(Option.Some(gateway));
            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("edge"), proxy.Object, await GetPopulatedEntityStore("cache"), TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            Task first = cache.RefreshServiceIdentity(leaf.Id);
            try
            {
                await requested.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await cache.RefreshServiceIdentity("edge");
                await cache.RefreshServiceIdentity(sibling.Id).WaitAsync(TimeSpan.FromSeconds(10));

                Assert.False(response.Task.IsCompleted);
                Assert.Equal("sibling;edge", (await cache.GetAuthChain(sibling.Id)).OrDefault());
                proxy.Verify(p => p.GetServiceIdentity("edge", "edge"), Times.Exactly(2));
            }
            finally
            {
                response.TrySetResult(Option.Some(gateway));
                await first.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("disabled")]
        [InlineData("out-of-scope")]
        public async Task LeafRefreshDoesNotFetchGatewayWithoutValidLeafAsync(string leafCase)
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var leaf = new ServiceIdentity("leaf", null, null, new[] { "scope" }, "2345", Enumerable.Empty<string>(), authentication, leafCase == "disabled" ? ServiceIdentityStatus.Disabled : ServiceIdentityStatus.Enabled);
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.Setup(i => i.HasNext).Returns(false);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            if (leafCase == "out-of-scope")
            {
                proxy.Setup(p => p.GetServiceIdentity("leaf", "edge")).ThrowsAsync(new DeviceInvalidStateException("Leaf is out of scope"));
            }
            else
            {
                proxy.Setup(p => p.GetServiceIdentity("leaf", "edge")).ReturnsAsync(leafCase == "missing" ? Option.None<ServiceIdentity>() : Option.Some(leaf));
            }

            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("edge"), proxy.Object, await GetPopulatedEntityStore("cache"), TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            await cache.RefreshServiceIdentity("leaf");
            await cache.RefreshServiceIdentity("leaf");

            Assert.Equal(leafCase != "missing" && leafCase != "out-of-scope", (await cache.GetServiceIdentity("leaf")).HasValue);
            Assert.False((await cache.GetAuthChain("leaf")).HasValue);
            proxy.Verify(p => p.GetServiceIdentity("edge", "edge"), Times.Never);
        }

        [Fact]
        public async Task LeafGatewayRecoveryRetriesAfterCooldownAsync()
        {
            var authentication = new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey()));
            var gateway = new ServiceIdentity("edge", null, "scope", Enumerable.Empty<string>(), "1234", new[] { Constants.IotEdgeIdentityCapability }, authentication, ServiceIdentityStatus.Enabled);
            var leaf = new ServiceIdentity("leaf", null, null, new[] { "scope" }, "2345", Enumerable.Empty<string>(), authentication, ServiceIdentityStatus.Enabled);
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.Setup(i => i.HasNext).Returns(false);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("leaf", "edge")).ReturnsAsync(Option.Some(leaf));
            proxy.SetupSequence(p => p.GetServiceIdentity("edge", "edge"))
                .ReturnsAsync(Option.None<ServiceIdentity>())
                .ReturnsAsync(Option.Some(gateway));
            TimeSpan refreshDelay = TimeSpan.FromMilliseconds(50);
            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("edge"), proxy.Object, await GetPopulatedEntityStore("cache"), TimeSpan.FromHours(1), refreshDelay);
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            await cache.RefreshServiceIdentity(leaf.Id);
            Assert.False((await cache.GetAuthChain(leaf.Id)).HasValue);
            await Task.Delay(refreshDelay + TimeSpan.FromMilliseconds(50));
            await cache.RefreshServiceIdentity(leaf.Id);

            Assert.Equal("leaf;edge", (await cache.GetAuthChain(leaf.Id)).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity("edge", "edge"), Times.Exactly(2));
        }

        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, false)]
        [InlineData(true, true, false)]
        [InlineData(true, false, true)]
        public async Task NestedRecoveryReusesCachedIdentitiesAsync(bool cacheRoot, bool cacheGateway, bool cacheLeaf)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            ServiceIdentity nested = CreateRecoveryIdentity("nested", "gateway-scope");
            ServiceIdentity leaf = CreateRecoveryIdentity("leaf", "nested-scope", false);
            var initial = new List<ServiceIdentity>();
            if (cacheRoot)
            {
                initial.Add(root);
            }

            if (cacheGateway)
            {
                initial.Add(gateway);
            }

            if (cacheLeaf)
            {
                initial.Add(leaf);
            }

            var (cache, proxy, store) = await CreateRecoveryCacheAsync(initial);
            var calls = new List<string>();
            foreach ((ServiceIdentity identity, string parent) in new[] { (root, "root"), (gateway, "root"), (nested, "gateway"), (leaf, "nested") })
            {
                proxy.Setup(p => p.GetServiceIdentity(identity.Id, parent)).Returns(async () =>
                {
                    Assert.True((await cache.GetAuthChain(parent)).HasValue);
                    calls.Add(identity.Id);
                    return Option.Some(identity);
                });
            }

            await cache.RefreshMissingAuthChainAsync("leaf;nested;gateway");

            Assert.Equal("leaf;nested;gateway;root", (await cache.GetAuthChain("leaf")).OrDefault());
            Assert.Equal(new[] { root, gateway, nested, leaf }.Where(i => !initial.Contains(i)).Select(i => i.Id), calls);
            Assert.Equal(nested, JsonConvert.DeserializeObject<DeviceScopeIdentitiesCache.StoredServiceIdentity>((await store.Get("nested")).OrDefault()).ServiceIdentity.OrDefault());
            int callsBefore = calls.Count;
            await cache.RefreshMissingAuthChainAsync("leaf;nested;gateway");
            Assert.Equal(callsBefore, calls.Count);
            proxy.Verify(p => p.GetServiceIdentitiesIterator(), Times.Once);
        }

        [Fact]
        public async Task NestedRecoveryUsesNearestCachedAnchorWhenHintsOmitItsAncestorsAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            ServiceIdentity nested = CreateRecoveryIdentity("nested", "gateway-scope");
            ServiceIdentity leaf = CreateRecoveryIdentity("leaf", "nested-scope", false);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root, gateway, nested });
            proxy.Setup(p => p.GetServiceIdentity("leaf", "nested")).ReturnsAsync(Option.Some(leaf));

            await cache.RefreshMissingAuthChainAsync("leaf;nested");

            Assert.Equal("leaf;nested;gateway;root", (await cache.GetAuthChain("leaf")).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity("leaf", "nested"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity(It.Is<string>(id => id != "leaf"), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task NestedRecoveryRepairsAncestorsDuringCachedLeafCooldownAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            ServiceIdentity leaf = CreateRecoveryIdentity("leaf", "gateway-scope", false);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root, gateway });
            proxy.Setup(p => p.GetServiceIdentity("leaf", "gateway")).ReturnsAsync(Option.Some(leaf));
            proxy.SetupSequence(p => p.GetServiceIdentity("gateway", "root"))
                .ReturnsAsync(Option.None<ServiceIdentity>())
                .ReturnsAsync(Option.Some(gateway));
            await cache.RefreshServiceIdentityOnBehalfOf("leaf", "gateway");
            await cache.RefreshServiceIdentityOnBehalfOf("gateway", "root");
            Assert.False((await cache.GetAuthChain("leaf")).HasValue);

            await cache.RefreshMissingAuthChainAsync("leaf;gateway");

            Assert.Equal("leaf;gateway;root", (await cache.GetAuthChain("leaf")).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity("leaf", "gateway"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity("gateway", "root"), Times.Exactly(2));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task NestedRecoveryReattachesCachedModuleWithoutRefreshingItAsync(bool edgeOwner)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity owner = CreateRecoveryIdentity("owner", "root-scope", edgeOwner);
            var module = new ServiceIdentity(owner.Id, "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), owner.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, store) = await CreateRecoveryCacheAsync(new[] { root, module });
            proxy.Setup(p => p.GetServiceIdentity(owner.Id, "root")).ReturnsAsync(Option.Some(owner));

            Assert.False((await cache.GetAuthChain(module.Id)).HasValue);
            await cache.RefreshMissingAuthChainAsync("owner/m1;owner");
            await cache.RefreshMissingAuthChainAsync("owner/m1;owner");

            Assert.Equal("owner/m1;owner;root", (await cache.GetAuthChain(module.Id)).OrDefault());
            Assert.Equal(owner, JsonConvert.DeserializeObject<DeviceScopeIdentitiesCache.StoredServiceIdentity>((await store.Get(owner.Id)).OrDefault()).ServiceIdentity.OrDefault());
            proxy.Verify(p => p.GetServiceIdentity(owner.Id, "root"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task NestedRecoveryRepairsOwnerDuringCachedModuleCooldownAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity owner = CreateRecoveryIdentity("owner", "root-scope", false);
            var module = new ServiceIdentity(owner.Id, "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), owner.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root, owner });
            proxy.Setup(p => p.GetServiceIdentity(owner.Id, "m1", "root")).ReturnsAsync((Option.Some(module), Option.Some(owner)));
            proxy.SetupSequence(p => p.GetServiceIdentity(owner.Id, "root"))
                .ReturnsAsync(Option.None<ServiceIdentity>())
                .ReturnsAsync(Option.Some(owner));
            await cache.RefreshServiceIdentityOnBehalfOf(module.Id, "root");
            await cache.RefreshServiceIdentityOnBehalfOf(owner.Id, "root");
            Assert.False((await cache.GetAuthChain(module.Id)).HasValue);

            await cache.RefreshMissingAuthChainAsync("owner/m1;owner");

            Assert.Equal("owner/m1;owner;root", (await cache.GetAuthChain(module.Id)).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity(owner.Id, "m1", "root"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity(owner.Id, "root"), Times.Exactly(2));
        }

        [Theory]
        [InlineData("disabled")]
        [InlineData("wrong-scope")]
        [InlineData("wrong-id")]
        [InlineData("module")]
        public async Task NestedModuleOwnerRecoveryRejectsInvalidIdentityAsync(string failure)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity owner = CreateRecoveryIdentity(
                failure == "wrong-id" ? "other" : "owner",
                failure == "wrong-scope" ? "other-scope" : "root-scope",
                false,
                failure == "disabled" ? ServiceIdentityStatus.Disabled : ServiceIdentityStatus.Enabled);
            var module = new ServiceIdentity("owner", "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), owner.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, store) = await CreateRecoveryCacheAsync(new[] { root, module });
            proxy.Setup(p => p.GetServiceIdentity("owner", "root")).ReturnsAsync(Option.Some(failure == "module" ? module : owner));

            await cache.RefreshMissingAuthChainAsync("owner/m1;owner");
            await cache.RefreshMissingAuthChainAsync("owner/m1;owner");

            Assert.False((await cache.GetServiceIdentity("owner")).HasValue);
            Assert.False((await store.Get("owner")).HasValue);
            Assert.False((await cache.GetServiceIdentity("other")).HasValue);
            Assert.False((await cache.GetAuthChain(module.Id)).HasValue);
            Assert.Equal(module, (await cache.GetServiceIdentity(module.Id)).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity("owner", "root"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task NestedModuleRecoveryRejectsNonEdgeIntermediateAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity intermediate = CreateRecoveryIdentity("intermediate", "root-scope", false);
            var module = new ServiceIdentity("owner", "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), root.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root, module });
            proxy.Setup(p => p.GetServiceIdentity(intermediate.Id, "root")).ReturnsAsync(Option.Some(intermediate));

            await cache.RefreshMissingAuthChainAsync("owner/m1;owner;intermediate");

            Assert.False((await cache.GetServiceIdentity(intermediate.Id)).HasValue);
            Assert.False((await cache.GetAuthChain(module.Id)).HasValue);
            proxy.Verify(p => p.GetServiceIdentity(intermediate.Id, "root"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity("owner", It.IsAny<string>()), Times.Never);
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task NestedRecoveryPreservesNormalTargetRefreshForStaleScopeAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            ServiceIdentity staleLeaf = CreateRecoveryIdentity("leaf", "old-scope", false);
            ServiceIdentity leaf = CreateRecoveryIdentity("leaf", "gateway-scope", false);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root, gateway, staleLeaf });
            proxy.Setup(p => p.GetServiceIdentity("leaf", "gateway")).ReturnsAsync(Option.Some(leaf));

            await cache.RefreshMissingAuthChainAsync("leaf;gateway");

            Assert.Equal("leaf;gateway;root", (await cache.GetAuthChain("leaf")).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity("leaf", "gateway"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity("gateway", "root"), Times.Never);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task NestedModuleRecoveryFetchesOwnerOnlyWhenOmittedAsync(bool edgeOwner)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity owner = CreateRecoveryIdentity("gateway", "root-scope", edgeOwner);
            var module = new ServiceIdentity(owner.Id, "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), owner.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root });
            proxy.Setup(p => p.GetServiceIdentity(owner.Id, "m1", "root")).ReturnsAsync((Option.Some(module), Option.None<ServiceIdentity>()));
            proxy.Setup(p => p.GetServiceIdentity(owner.Id, "root")).ReturnsAsync(Option.Some(owner));

            await cache.RefreshMissingAuthChainAsync(module.Id + ";" + owner.Id);

            Assert.Equal("gateway/m1;gateway;root", (await cache.GetAuthChain(module.Id)).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity(owner.Id, "m1", "root"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity(owner.Id, "root"), Times.Once);
        }

        [Fact]
        public async Task NestedRecoveryReusesModuleOwnerResponseAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            ServiceIdentity nested = CreateRecoveryIdentity("nested", "gateway-scope");
            var module = new ServiceIdentity("nested", "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), nested.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root, gateway });
            proxy.Setup(p => p.GetServiceIdentity("nested", "m1", "gateway")).ReturnsAsync((Option.Some(module), Option.Some(nested)));

            await cache.RefreshMissingAuthChainAsync("nested/m1;nested;gateway");

            Assert.Equal("nested/m1;nested;gateway;root", (await cache.GetAuthChain(module.Id)).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity("nested", "m1", "gateway"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("disabled")]
        [InlineData("wrong-scope")]
        [InlineData("wrong-id")]
        [InlineData("not-edge")]
        [InlineData("timeout")]
        [InlineData("out-of-scope")]
        public async Task NestedRecoveryRejectsInvalidGatewayAndPreservesCachedLeafAsync(string failure)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity leaf = CreateRecoveryIdentity("leaf", "gateway-scope", false);
            ServiceIdentity gateway = CreateRecoveryIdentity(
                failure == "wrong-id" ? "other" : "gateway",
                failure == "wrong-scope" ? "other-scope" : "root-scope",
                failure != "not-edge",
                failure == "disabled" ? ServiceIdentityStatus.Disabled : ServiceIdentityStatus.Enabled);
            var (cache, proxy, store) = await CreateRecoveryCacheAsync(new[] { root, leaf });
            if (failure == "timeout")
            {
                proxy.Setup(p => p.GetServiceIdentity("gateway", "root")).ThrowsAsync(new TimeoutException("IoT Hub is unreachable"));
            }
            else if (failure == "out-of-scope")
            {
                proxy.Setup(p => p.GetServiceIdentity("gateway", "root")).ThrowsAsync(new DeviceInvalidStateException("Gateway is out of scope"));
            }
            else
            {
                proxy.Setup(p => p.GetServiceIdentity("gateway", "root")).ReturnsAsync(failure == "missing" ? Option.None<ServiceIdentity>() : Option.Some(gateway));
            }

            await cache.RefreshMissingAuthChainAsync("leaf;gateway");
            await cache.RefreshMissingAuthChainAsync("sibling;gateway");

            Assert.Equal(leaf, (await cache.GetServiceIdentity("leaf")).OrDefault());
            Assert.True((await store.Get("leaf")).HasValue);
            Assert.False((await cache.GetServiceIdentity("gateway")).HasValue);
            Assert.False((await cache.GetAuthChain("leaf")).HasValue);
            proxy.Verify(p => p.GetServiceIdentity("gateway", "root"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity("leaf", It.IsAny<string>()), Times.Never);
            proxy.Verify(p => p.GetServiceIdentity("sibling", It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task NestedRecoveryDoesNotReplaceDisabledCachedGatewayAsync(bool disableRoot)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root", status: disableRoot ? ServiceIdentityStatus.Disabled : ServiceIdentityStatus.Enabled);
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope", status: disableRoot ? ServiceIdentityStatus.Enabled : ServiceIdentityStatus.Disabled);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root, gateway });

            await cache.RefreshMissingAuthChainAsync("leaf;gateway");

            Assert.False((await cache.GetAuthChain("leaf")).HasValue);
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task NestedRecoveryStopsAtCachedDisabledGatewayAsync(bool isModule, bool cacheRoot)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope", status: ServiceIdentityStatus.Disabled);
            var module = new ServiceIdentity("gateway", "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), gateway.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(cacheRoot ? new[] { root, gateway } : new[] { gateway });
            proxy.Setup(p => p.GetServiceIdentity("root", "root")).ReturnsAsync(Option.Some(root));
            proxy.Setup(p => p.GetServiceIdentity("gateway", "m1", "root")).ReturnsAsync((Option.Some(module), Option.Some(gateway)));
            string targetId = isModule ? module.Id : "leaf";

            await cache.RefreshMissingAuthChainAsync(targetId + ";gateway");

            Assert.Equal(gateway, (await cache.GetServiceIdentity("gateway")).OrDefault());
            Assert.False((await cache.GetAuthChain(targetId)).HasValue);
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ConcurrentNestedRecoverySharesGatewayLookupAsync(bool found)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            ServiceIdentity leaf = CreateRecoveryIdentity("leaf", "gateway-scope", false);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root, leaf });
            var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var response = new TaskCompletionSource<Option<ServiceIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
            proxy.Setup(p => p.GetServiceIdentity("gateway", "root")).Callback(() => requested.SetResult(true)).Returns(response.Task);

            Task first = cache.RefreshMissingAuthChainAsync("leaf;gateway");
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Task second = cache.RefreshMissingAuthChainAsync("leaf;gateway");
            response.SetResult(found ? Option.Some(gateway) : Option.None<ServiceIdentity>());
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(found, (await cache.GetAuthChain("leaf")).HasValue);
            proxy.Verify(p => p.GetServiceIdentity("gateway", "root"), Times.Once);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task NestedRecoveryDoesNotUndoConcurrentGatewayChangeAsync(bool remove)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            ServiceIdentity disabled = CreateRecoveryIdentity("gateway", "root-scope", status: ServiceIdentityStatus.Disabled);
            ServiceIdentity leaf = CreateRecoveryIdentity("leaf", "gateway-scope", false);
            var (cache, proxy, store) = await CreateRecoveryCacheAsync(new[] { root, leaf });
            var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var response = new TaskCompletionSource<Option<ServiceIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
            proxy.SetupSequence(p => p.GetServiceIdentity("gateway", "root"))
                .Returns(() =>
                {
                    requested.SetResult(true);
                    return response.Task;
                })
                .ReturnsAsync(remove ? Option.None<ServiceIdentity>() : Option.Some(disabled));

            Task recovery = cache.RefreshMissingAuthChainAsync("leaf;gateway");
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await cache.RefreshServiceIdentityOnBehalfOf("gateway", "root");
            response.SetResult(Option.Some(gateway));
            await recovery.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.False((await cache.GetAuthChain("leaf")).HasValue);
            Assert.Equal(remove ? Option.None<ServiceIdentity>() : Option.Some(disabled), await cache.GetServiceIdentity("gateway"));
            Assert.Equal(!remove, (await store.Get("gateway")).HasValue);
        }

        [Fact]
        public async Task StaleModuleCleanupPreservesNewOwnerRecoveryAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity owner = CreateRecoveryIdentity("gateway", "root-scope");
            var firstModule = new ServiceIdentity(owner.Id, "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), owner.Authentication, ServiceIdentityStatus.Enabled);
            var secondModule = new ServiceIdentity(owner.Id, "m2", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), owner.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, store) = await CreateRecoveryCacheAsync(new[] { root });
            var firstRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstResponse = new TaskCompletionSource<(Option<ServiceIdentity>, Option<ServiceIdentity>)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondResponse = new TaskCompletionSource<(Option<ServiceIdentity>, Option<ServiceIdentity>)>(TaskCreationOptions.RunContinuationsAsynchronously);
            proxy.Setup(p => p.GetServiceIdentity("gateway", "m1", "root")).Callback(() => firstRequested.SetResult(true)).Returns(firstResponse.Task);
            proxy.Setup(p => p.GetServiceIdentity("gateway", "m2", "root")).Callback(() => secondRequested.SetResult(true)).Returns(secondResponse.Task);
            proxy.Setup(p => p.GetServiceIdentity("gateway", "root")).ReturnsAsync(Option.None<ServiceIdentity>());

            Task firstRefresh = cache.RefreshServiceIdentityOnBehalfOf(firstModule.Id, "root");
            Task secondRefresh = Task.CompletedTask;
            try
            {
                await firstRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await cache.RefreshServiceIdentityOnBehalfOf(owner.Id, "root");
                secondRefresh = cache.RefreshServiceIdentityOnBehalfOf(secondModule.Id, "root");
                await secondRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));

                firstResponse.SetResult((Option.Some(firstModule), Option.Some(owner)));
                await firstRefresh.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.False((await cache.GetServiceIdentity(owner.Id)).HasValue);
                Assert.False((await store.Get(owner.Id)).HasValue);

                secondResponse.SetResult((Option.Some(secondModule), Option.Some(owner)));
                await secondRefresh.WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Equal(owner, (await cache.GetServiceIdentity(owner.Id)).OrDefault());
                Assert.True((await store.Get(owner.Id)).HasValue);
                Assert.Equal("gateway/m1;gateway;root", (await cache.GetAuthChain(firstModule.Id)).OrDefault());
                Assert.Equal("gateway/m2;gateway;root", (await cache.GetAuthChain(secondModule.Id)).OrDefault());
                proxy.Verify(p => p.GetServiceIdentity("gateway", "root"), Times.Once);
            }
            finally
            {
                firstResponse.TrySetResult((Option.None<ServiceIdentity>(), Option.None<ServiceIdentity>()));
                secondResponse.TrySetResult((Option.None<ServiceIdentity>(), Option.None<ServiceIdentity>()));
                await Task.WhenAll(firstRefresh, secondRefresh).WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ConcurrentModuleLookupsShareOwnerRecoveryAsync(bool failedLookupCompletesFirst)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity owner = CreateRecoveryIdentity("gateway", "root-scope");
            var module = new ServiceIdentity(owner.Id, "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), owner.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, store) = await CreateRecoveryCacheAsync(new[] { root });
            var firstRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var successfulResponse = new TaskCompletionSource<(Option<ServiceIdentity>, Option<ServiceIdentity>)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var failedResponse = new TaskCompletionSource<(Option<ServiceIdentity>, Option<ServiceIdentity>)>(TaskCreationOptions.RunContinuationsAsynchronously);
            proxy.Setup(p => p.GetServiceIdentity("gateway", "m1", "root")).Callback(() => firstRequested.SetResult(true)).Returns(successfulResponse.Task);
            proxy.Setup(p => p.GetServiceIdentity("gateway", "m2", "root")).Callback(() => secondRequested.SetResult(true)).Returns(failedResponse.Task);

            Task successfulRefresh = cache.RefreshServiceIdentityOnBehalfOf(module.Id, "root");
            Task failedRefresh = cache.RefreshServiceIdentityOnBehalfOf("gateway/m2", "root");
            try
            {
                await Task.WhenAll(firstRequested.Task, secondRequested.Task).WaitAsync(TimeSpan.FromSeconds(10));
                if (!failedLookupCompletesFirst)
                {
                    successfulResponse.SetResult((Option.Some(module), Option.Some(owner)));
                    await successfulRefresh.WaitAsync(TimeSpan.FromSeconds(10));
                }

                failedResponse.SetException(new TimeoutException("Competing module lookup timed out"));
                await failedRefresh.WaitAsync(TimeSpan.FromSeconds(10));
                if (failedLookupCompletesFirst)
                {
                    successfulResponse.SetResult((Option.Some(module), Option.Some(owner)));
                }

                await successfulRefresh.WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Equal(owner, (await cache.GetServiceIdentity(owner.Id)).OrDefault());
                Assert.Equal(owner, JsonConvert.DeserializeObject<DeviceScopeIdentitiesCache.StoredServiceIdentity>((await store.Get(owner.Id)).OrDefault()).ServiceIdentity.OrDefault());
                Assert.Equal(module, (await cache.GetServiceIdentity(module.Id)).OrDefault());
                Assert.Equal("gateway/m1;gateway;root", (await cache.GetAuthChain(module.Id)).OrDefault());
                Assert.False((await cache.GetServiceIdentity("gateway/m2")).HasValue);
                proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
                proxy.Verify(p => p.GetServiceIdentity("gateway", "m1", "root"), Times.Once);
                proxy.Verify(p => p.GetServiceIdentity("gateway", "m2", "root"), Times.Once);
            }
            finally
            {
                successfulResponse.TrySetResult((Option.None<ServiceIdentity>(), Option.None<ServiceIdentity>()));
                failedResponse.TrySetResult((Option.None<ServiceIdentity>(), Option.None<ServiceIdentity>()));
                await Task.WhenAll(successfulRefresh, failedRefresh).WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        [Fact]
        public async Task NestedModuleRecoveryDoesNotUndoOwnerRemovalAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            var module = new ServiceIdentity("gateway", "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), gateway.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root });
            var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var response = new TaskCompletionSource<(Option<ServiceIdentity>, Option<ServiceIdentity>)>(TaskCreationOptions.RunContinuationsAsynchronously);
            proxy.Setup(p => p.GetServiceIdentity("gateway", "m1", "root")).Callback(() => requested.SetResult(true)).Returns(response.Task);
            proxy.Setup(p => p.GetServiceIdentity("gateway", "root")).ReturnsAsync(Option.None<ServiceIdentity>());

            Task recovery = cache.RefreshMissingAuthChainAsync("gateway/m1;gateway");
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await cache.RefreshServiceIdentityOnBehalfOf("gateway", "root");
            response.SetResult((Option.Some(module), Option.Some(gateway)));
            await recovery.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.False((await cache.GetServiceIdentity("gateway")).HasValue);
            Assert.False((await cache.GetAuthChain(module.Id)).HasValue);
        }

        [Fact]
        public async Task NestedRecoveryRetriesAfterCooldownWithoutRepeatingGatewayForRejectedLeafAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            TimeSpan cooldown = TimeSpan.FromMilliseconds(50);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root }, cooldown);
            proxy.SetupSequence(p => p.GetServiceIdentity("gateway", "root"))
                .ThrowsAsync(new TimeoutException("Offline"))
                .ReturnsAsync(Option.Some(gateway));
            proxy.Setup(p => p.GetServiceIdentity("leaf", "gateway")).ThrowsAsync(new DeviceInvalidStateException("Leaf is out of scope"));

            await cache.RefreshMissingAuthChainAsync("leaf;gateway");
            Assert.False((await cache.GetServiceIdentity("gateway")).HasValue);
            await Task.Delay(cooldown + TimeSpan.FromMilliseconds(50));
            await cache.RefreshMissingAuthChainAsync("leaf;gateway");
            await cache.RefreshMissingAuthChainAsync("leaf;gateway");

            Assert.Equal(gateway, (await cache.GetServiceIdentity("gateway")).OrDefault());
            Assert.False((await cache.GetAuthChain("leaf")).HasValue);
            proxy.Verify(p => p.GetServiceIdentity("gateway", "root"), Times.Exactly(2));
            proxy.Verify(p => p.GetServiceIdentity("leaf", "gateway"), Times.Exactly(2));
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task NestedRecoveryAllowsFiveGatewaysAndTargetAsync(bool isModule, bool includesLocalEdge)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity g1 = CreateRecoveryIdentity("g1", "root-scope");
            ServiceIdentity g2 = CreateRecoveryIdentity("g2", "g1-scope");
            ServiceIdentity g3 = CreateRecoveryIdentity("g3", "g2-scope");
            ServiceIdentity g4 = CreateRecoveryIdentity("g4", "g3-scope");
            ServiceIdentity target = isModule
                ? new ServiceIdentity("g4", "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), g4.Authentication, ServiceIdentityStatus.Enabled)
                : CreateRecoveryIdentity("leaf", "g4-scope", false);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root });
            foreach ((ServiceIdentity gateway, string parent) in new[] { (g1, "root"), (g2, "g1"), (g3, "g2") })
            {
                proxy.Setup(p => p.GetServiceIdentity(gateway.Id, parent)).ReturnsAsync(Option.Some(gateway));
            }

            if (isModule)
            {
                proxy.Setup(p => p.GetServiceIdentity("g4", "m1", "g3")).ReturnsAsync((Option.Some(target), Option.Some(g4)));
            }
            else
            {
                proxy.Setup(p => p.GetServiceIdentity("g4", "g3")).ReturnsAsync(Option.Some(g4));
                proxy.Setup(p => p.GetServiceIdentity("leaf", "g4")).ReturnsAsync(Option.Some(target));
            }

            string hints = target.Id + ";g4;g3;g2;g1";
            await cache.RefreshMissingAuthChainAsync(hints + (includesLocalEdge ? ";root" : string.Empty));

            Assert.Equal(hints + ";root", (await cache.GetAuthChain(target.Id)).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>()), Times.Exactly(isModule ? 3 : 5));
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), isModule ? Times.Once() : Times.Never());
        }

        [Theory]
        [InlineData("leaf;gateway;gateway", false)]
        [InlineData("leaf;;gateway", false)]
        [InlineData("leaf;root;gateway", false)]
        [InlineData("leaf;g1;g2;g3;g4;g5", false)]
        [InlineData("leaf;g1;g2;g3;g4;g5;root", false)]
        [InlineData("g1/m1;g1;g2;g3;g4;g5", false)]
        [InlineData("g1/m1;g1;g2;g3;g4;g5;root", false)]
        [InlineData("leaf;gateway/module", false)]
        [InlineData("leaf/module/invalid;gateway", false)]
        [InlineData("/m1;gateway", false)]
        [InlineData("gateway/;gateway", false)]
        [InlineData("gateway/ ;gateway", false)]
        [InlineData("gateway/m1;gateway", true)]
        public async Task NestedRecoveryRejectsMalformedHintsWithoutLookupsAsync(string authChain, bool targetIsEdgeDevice)
        {
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(Array.Empty<ServiceIdentity>());
            IList<string> initialIds = await cache.GetAllIds();

            await cache.RefreshMissingAuthChainAsync(authChain, targetIsEdgeDevice);

            Assert.Equal(initialIds, await cache.GetAllIds());
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task NestedRecoveryValidatesEdgeTargetAndNotifiesSubscribersAsync(bool matchesParent)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", matchesParent ? "root-scope" : "other-scope");
            var (cache, proxy, store) = await CreateRecoveryCacheAsync(new[] { root });
            proxy.Setup(p => p.GetServiceIdentity("gateway", "root")).ReturnsAsync(Option.Some(gateway));
            var notifications = new List<IList<string>>();
            cache.ServiceIdentitiesUpdated += (_, ids) => notifications.Add(ids);

            await cache.RefreshMissingAuthChainAsync("gateway;root", true);
            await cache.RefreshMissingAuthChainAsync("gateway;root", true);

            Assert.Equal(matchesParent ? Option.Some(gateway) : Option.None<ServiceIdentity>(), await cache.GetServiceIdentity("gateway"));
            Assert.Equal(matchesParent ? Option.Some("gateway;root") : Option.None<string>(), await cache.GetAuthChain("gateway"));
            Assert.Equal(matchesParent, (await store.Get("gateway")).HasValue);
            Assert.Equal(2, notifications.Count);
            Assert.All(notifications, ids => Assert.Equal(matchesParent, ids.Contains("gateway")));
            proxy.Verify(p => p.GetServiceIdentity("gateway", "root"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity("root", "root"), Times.Never);
        }

        [Fact]
        public async Task NestedRecoveryWaitsForInitialScopeAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            var scopeRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var scopeResponse = new TaskCompletionSource<IEnumerable<ServiceIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var iterator = new Mock<IServiceIdentitiesIterator>(MockBehavior.Strict);
            iterator.SetupSequence(i => i.HasNext).Returns(true).Returns(false);
            iterator.Setup(i => i.GetNext()).Callback(() => scopeRequested.SetResult(true)).Returns(scopeResponse.Task);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            proxy.Setup(p => p.GetServiceIdentity("gateway", "root")).ReturnsAsync(Option.Some(gateway));
            var cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree("root"), proxy.Object, GetEntityStore("cache"), TimeSpan.FromHours(1), TimeSpan.FromMinutes(2));
            try
            {
                await scopeRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));

                await cache.RefreshMissingAuthChainAsync("gateway;root", true);

                Assert.Empty(await cache.GetAllIds());
                proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            }
            finally
            {
                scopeResponse.TrySetResult(new[] { root });
                await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));
            }

            await cache.RefreshMissingAuthChainAsync("gateway;root", true);

            Assert.Equal("gateway;root", (await cache.GetAuthChain("gateway")).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity("gateway", "root"), Times.Once);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task NestedRecoveryPreservesCacheAfterHierarchyFailureAsync(bool subscribe)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity leaf = CreateRecoveryIdentity("leaf", "gateway-scope", false);
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            var tree = new ServiceIdentityTree("root");
            var hierarchy = CreateRecoveryHierarchy(tree);
            var (cache, proxy, store) = await CreateRecoveryCacheAsync(new[] { root, leaf }, hierarchy: hierarchy.Object);
            bool failNextRead = true;
            hierarchy.Setup(h => h.Get("gateway")).Returns(() =>
            {
                if (failNextRead)
                {
                    failNextRead = false;
                    return Task.FromException<Option<ServiceIdentity>>(new InvalidOperationException("Hierarchy is temporarily unavailable"));
                }

                return tree.Get("gateway");
            });
            proxy.Setup(p => p.GetServiceIdentity("gateway", "root")).ReturnsAsync(Option.Some(gateway));
            var notifications = new List<IList<string>>();
            if (subscribe)
            {
                cache.ServiceIdentitiesUpdated += (_, ids) => notifications.Add(ids);
            }

            await cache.RefreshMissingAuthChainAsync("leaf;gateway");

            Assert.Equal(leaf, (await cache.GetServiceIdentity("leaf")).OrDefault());
            Assert.True((await store.Get("leaf")).HasValue);
            Assert.False((await cache.GetAuthChain("leaf")).HasValue);
            Assert.Equal(subscribe ? 1 : 0, notifications.Count);
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), It.IsAny<string>()), Times.Never);

            await cache.RefreshMissingAuthChainAsync("leaf;gateway");

            Assert.Equal("leaf;gateway;root", (await cache.GetAuthChain("leaf")).OrDefault());
            Assert.Equal(subscribe ? 2 : 0, notifications.Count);
            Assert.All(notifications, ids => Assert.Contains("leaf", ids));
            proxy.Verify(p => p.GetServiceIdentity("gateway", "root"), Times.Once);
        }

        [Fact]
        public async Task NestedRecoveryPropagatesFatalFailureAndCompletesCleanupAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            var (cache, proxy, store) = await CreateRecoveryCacheAsync(new[] { root });
            var failure = new OutOfMemoryException("Simulated fatal gateway lookup failure");
            proxy.Setup(p => p.GetServiceIdentity("gateway", "root")).ThrowsAsync(failure);
            var notifications = new List<IList<string>>();
            cache.ServiceIdentitiesUpdated += (_, ids) => notifications.Add(ids);

            var thrown = await Assert.ThrowsAsync<OutOfMemoryException>(() => cache.RefreshMissingAuthChainAsync("gateway;root", true));
            await cache.RefreshMissingAuthChainAsync("gateway;root", true).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Same(failure, thrown);
            Assert.Equal(root, (await cache.GetServiceIdentity("root")).OrDefault());
            Assert.False((await cache.GetServiceIdentity("gateway")).HasValue);
            Assert.False((await store.Get("gateway")).HasValue);
            Assert.Equal(2, notifications.Count);
            Assert.All(notifications, ids => Assert.Equal(new[] { "root" }, ids));
            proxy.Verify(p => p.GetServiceIdentity("gateway", "root"), Times.Once);
        }

        [Fact]
        public async Task NestedRecoveryReusesGatewayCachedBeforeRecoveryStartsAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            var tree = new ServiceIdentityTree("root");
            var hierarchy = CreateRecoveryHierarchy(tree);
            var (cache, proxy, store) = await CreateRecoveryCacheAsync(new[] { root }, hierarchy: hierarchy.Object);
            var missingGatewayObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumeRecovery = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            hierarchy.Setup(h => h.Contains("gateway")).Returns(async () =>
            {
                bool present = await tree.Contains("gateway");
                if (!present)
                {
                    missingGatewayObserved.TrySetResult(true);
                    await resumeRecovery.Task;
                }

                return present;
            });
            proxy.Setup(p => p.GetServiceIdentity("gateway", "root")).ReturnsAsync(Option.Some(gateway));

            Task recovery = cache.RefreshMissingAuthChainAsync("gateway;root", true);
            try
            {
                await missingGatewayObserved.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await cache.RefreshServiceIdentity("gateway");
            }
            finally
            {
                resumeRecovery.TrySetResult(true);
                await recovery.WaitAsync(TimeSpan.FromSeconds(10));
            }

            Assert.Equal(gateway, (await cache.GetServiceIdentity("gateway")).OrDefault());
            Assert.True((await store.Get("gateway")).HasValue);
            Assert.Equal("gateway;root", (await cache.GetAuthChain("gateway")).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity("gateway", "root"), Times.Once);
        }

        [Fact]
        public async Task NestedRecoveryAtCapacityPreservesActiveCooldownsAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { root });
            proxy.Setup(p => p.GetServiceIdentity(It.IsAny<string>(), "root")).ReturnsAsync(Option.None<ServiceIdentity>());
            for (int i = 0; i < 1000; ++i)
            {
                await cache.RefreshMissingAuthChainAsync($"gateway-{i};root", true);
            }

            await cache.RefreshMissingAuthChainAsync("overflow;root", true);
            await cache.RefreshMissingAuthChainAsync("gateway-0;root", true);

            Assert.Equal(root, (await cache.GetServiceIdentity("root")).OrDefault());
            Assert.False((await cache.GetServiceIdentity("overflow")).HasValue);
            proxy.Verify(p => p.GetServiceIdentity(It.IsAny<string>(), "root"), Times.Exactly(1000));
            proxy.Verify(p => p.GetServiceIdentity("gateway-0", "root"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity("overflow", "root"), Times.Never);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RefreshCacheMissingLocalIdentityPreservesCachedIdentitiesAsync(bool includeLeaf)
        {
            var edge = ServiceIdentityTreeTest.CreateServiceIdentity("edge", null, "scope", null, true);
            var leaf = ServiceIdentityTreeTest.CreateServiceIdentity("leaf", null, null, "scope", false);
            var store = GetEntityStore("cache");
            await store.Put(edge.Id, new DeviceScopeIdentitiesCache.StoredServiceIdentity(edge).ToJson());
            await store.Put(leaf.Id, new DeviceScopeIdentitiesCache.StoredServiceIdentity(leaf).ToJson());
            var iterator = new Mock<IServiceIdentitiesIterator>(MockBehavior.Strict);
            iterator.SetupSequence(i => i.HasNext).Returns(true).Returns(false);
            iterator.Setup(i => i.GetNext()).ReturnsAsync(includeLeaf ? new[] { leaf } : Array.Empty<ServiceIdentity>());
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            var cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree(edge.Id), proxy.Object, store, TimeSpan.FromHours(1), TimeSpan.Zero);
            var removed = new List<string>();
            cache.ServiceIdentityRemoved += (_, id) => removed.Add(id);

            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            Assert.Equal(edge, (await cache.GetServiceIdentity(edge.Id)).OrDefault());
            Assert.Equal(leaf, (await cache.GetServiceIdentity(leaf.Id)).OrDefault());
            Assert.True((await store.Get(edge.Id)).HasValue);
            Assert.True((await store.Get(leaf.Id)).HasValue);
            Assert.Empty(removed);
        }

        [Fact]
        public async Task RefreshCacheRetriesIncompleteInitialScopeAsync()
        {
            var edge = ServiceIdentityTreeTest.CreateServiceIdentity("edge", null, "scope", null, true);
            var leaf = ServiceIdentityTreeTest.CreateServiceIdentity("leaf", null, null, "scope", false);
            var incompleteIterator = new Mock<IServiceIdentitiesIterator>(MockBehavior.Strict);
            incompleteIterator.SetupSequence(i => i.HasNext).Returns(true).Returns(false);
            incompleteIterator.Setup(i => i.GetNext()).ReturnsAsync(new[] { leaf });
            var completeIterator = new Mock<IServiceIdentitiesIterator>(MockBehavior.Strict);
            completeIterator.SetupSequence(i => i.HasNext).Returns(true).Returns(false);
            completeIterator.Setup(i => i.GetNext()).ReturnsAsync(new[] { edge, leaf });
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.SetupSequence(p => p.GetServiceIdentitiesIterator()).Returns(incompleteIterator.Object).Returns(completeIterator.Object);
            var cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree(edge.Id), proxy.Object, GetEntityStore("cache"), TimeSpan.FromHours(1), TimeSpan.Zero, TimeSpan.Zero);

            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            Assert.Equal(edge, (await cache.GetServiceIdentity(edge.Id)).OrDefault());
            Assert.Equal("leaf;edge", (await cache.GetAuthChain(leaf.Id)).OrDefault());
            proxy.Verify(p => p.GetServiceIdentitiesIterator(), Times.Exactly(2));
        }

        [Fact]
        public async Task RefreshCacheProcessingFailureSkipsRemovalsAsync()
        {
            var edge = ServiceIdentityTreeTest.CreateServiceIdentity("edge", null, "scope", null, true);
            var leaf = ServiceIdentityTreeTest.CreateServiceIdentity("leaf", null, null, "scope", false);
            var failingLeaf = ServiceIdentityTreeTest.CreateServiceIdentity("failingLeaf", null, null, "scope", false);
            var updatedLeaf = new ServiceIdentity(failingLeaf.Id, null, null, new[] { "scope" }, "updated", Enumerable.Empty<string>(), failingLeaf.Authentication, ServiceIdentityStatus.Enabled);
            var store = GetEntityStore("cache");
            foreach (ServiceIdentity identity in new[] { edge, leaf, failingLeaf })
            {
                await store.Put(identity.Id, new DeviceScopeIdentitiesCache.StoredServiceIdentity(identity).ToJson());
            }

            var tree = new ServiceIdentityTree(edge.Id);
            var hierarchy = new Mock<IServiceIdentityHierarchy>(MockBehavior.Strict);
            hierarchy.Setup(h => h.GetActorDeviceId()).Returns(edge.Id);
            hierarchy.Setup(h => h.Get(It.IsAny<string>())).Returns((string id) => tree.Get(id));
            hierarchy.Setup(h => h.GetAllIds()).Returns(() => tree.GetAllIds());
            hierarchy.Setup(h => h.Remove(It.IsAny<string>())).Returns((string id) => tree.Remove(id));
            bool failProcessing = true;
            hierarchy.Setup(h => h.AddOrUpdate(It.IsAny<ServiceIdentity>()))
                .Returns((ServiceIdentity identity) => failProcessing && ReferenceEquals(identity, updatedLeaf)
                    ? Task.FromException<bool>(new InvalidOperationException("Identity processing failed"))
                    : tree.AddOrUpdate(identity));
            var failedIterator = new Mock<IServiceIdentitiesIterator>(MockBehavior.Strict);
            failedIterator.SetupSequence(i => i.HasNext).Returns(true).Returns(false);
            failedIterator.Setup(i => i.GetNext()).ReturnsAsync(new[] { edge, updatedLeaf });
            var successfulIterator = new Mock<IServiceIdentitiesIterator>(MockBehavior.Strict);
            successfulIterator.SetupSequence(i => i.HasNext).Returns(true).Returns(false);
            successfulIterator.Setup(i => i.GetNext()).ReturnsAsync(new[] { edge, updatedLeaf });
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.SetupSequence(p => p.GetServiceIdentitiesIterator()).Returns(failedIterator.Object).Returns(successfulIterator.Object);
            var cache = await DeviceScopeIdentitiesCache.Create(hierarchy.Object, proxy.Object, store, TimeSpan.FromHours(1), TimeSpan.Zero);

            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            Assert.Equal(leaf, (await cache.GetServiceIdentity(leaf.Id)).OrDefault());
            Assert.Equal(failingLeaf, (await cache.GetServiceIdentity(failingLeaf.Id)).OrDefault());
            Assert.True((await store.Get(leaf.Id)).HasValue);
            Assert.True((await store.Get(failingLeaf.Id)).HasValue);
            hierarchy.Verify(h => h.Remove(It.IsAny<string>()), Times.Never);

            failProcessing = false;
            cache.InitiateCacheRefresh();
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            Assert.False((await cache.GetServiceIdentity(leaf.Id)).HasValue);
            Assert.False((await store.Get(leaf.Id)).HasValue);
            Assert.Equal(updatedLeaf, (await cache.GetServiceIdentity(failingLeaf.Id)).OrDefault());
            hierarchy.Verify(h => h.Remove(leaf.Id), Times.Once);
        }

        [Fact]
        public async Task RefreshCacheChecksLocalIdentityAfterAllPagesAsync()
        {
            var edge = ServiceIdentityTreeTest.CreateServiceIdentity("edge", null, "scope", null, true);
            var staleLeaf = ServiceIdentityTreeTest.CreateServiceIdentity("stale", null, null, "scope", false);
            var leaf = ServiceIdentityTreeTest.CreateServiceIdentity("leaf", null, null, "scope", false);
            var store = GetEntityStore("cache");
            await store.Put(edge.Id, new DeviceScopeIdentitiesCache.StoredServiceIdentity(edge).ToJson());
            await store.Put(staleLeaf.Id, new DeviceScopeIdentitiesCache.StoredServiceIdentity(staleLeaf).ToJson());
            var iterator = new Mock<IServiceIdentitiesIterator>(MockBehavior.Strict);
            iterator.SetupSequence(i => i.HasNext).Returns(true).Returns(true).Returns(false);
            iterator.SetupSequence(i => i.GetNext()).ReturnsAsync(new[] { leaf }).ReturnsAsync(new[] { edge });
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            var cache = await DeviceScopeIdentitiesCache.Create(new ServiceIdentityTree(edge.Id), proxy.Object, store, TimeSpan.FromHours(1), TimeSpan.Zero);

            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));

            Assert.Equal(edge, (await cache.GetServiceIdentity(edge.Id)).OrDefault());
            Assert.Equal(leaf, (await cache.GetServiceIdentity(leaf.Id)).OrDefault());
            Assert.False((await cache.GetServiceIdentity(staleLeaf.Id)).HasValue);
            Assert.False((await store.Get(staleLeaf.Id)).HasValue);
            Assert.Equal("leaf;edge", (await cache.GetAuthChain(leaf.Id)).OrDefault());
        }

        [Theory]
        [InlineData(true, null)]
        [InlineData(true, Constants.EdgeHubModuleId)]
        [InlineData(false, "m1")]
        public async Task RefreshChildEdgeOrModuleRecoversMissingLocalGatewayAsync(bool edgeOwner, string moduleId)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity owner = CreateRecoveryIdentity(edgeOwner ? "child" : "leaf", "root-scope", edgeOwner);
            ServiceIdentity identity = moduleId == null
                ? owner
                : new ServiceIdentity(owner.Id, moduleId, null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), owner.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, store) = await CreateRecoveryCacheAsync(Array.Empty<ServiceIdentity>());
            if (identity.IsModule)
            {
                proxy.Setup(p => p.GetServiceIdentity(owner.Id, moduleId, "root")).ReturnsAsync((Option.Some(identity), Option.Some(owner)));
            }
            else
            {
                proxy.Setup(p => p.GetServiceIdentity(owner.Id, "root")).ReturnsAsync(Option.Some(identity));
            }

            proxy.Setup(p => p.GetServiceIdentity("root", "root")).ReturnsAsync(Option.Some(root));

            await cache.RefreshServiceIdentity(identity.Id);

            Assert.Equal(identity, (await cache.GetServiceIdentity(identity.Id)).OrDefault());
            Assert.Equal(root, (await cache.GetServiceIdentity("root")).OrDefault());
            Assert.Equal(root, JsonConvert.DeserializeObject<DeviceScopeIdentitiesCache.StoredServiceIdentity>((await store.Get("root")).OrDefault()).ServiceIdentity.OrDefault());
            string expectedChain = (identity.IsModule ? identity.Id + ";" : string.Empty) + owner.Id + ";root";
            Assert.Equal(expectedChain, (await cache.GetAuthChain(identity.Id)).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity("root", "root"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentitiesIterator(), Times.Once);
        }

        [Fact]
        public async Task RefreshNestedLeafRecoversLocalGatewayWithoutMatchingItsImmediateParentScopeAsync()
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity gateway = CreateRecoveryIdentity("gateway", "root-scope");
            ServiceIdentity leaf = CreateRecoveryIdentity("leaf", "gateway-scope", false);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(new[] { gateway });
            proxy.Setup(p => p.GetServiceIdentity("leaf", "root")).ReturnsAsync(Option.Some(leaf));
            proxy.Setup(p => p.GetServiceIdentity("root", "root")).ReturnsAsync(Option.Some(root));

            await cache.RefreshServiceIdentity("leaf");

            Assert.Equal("leaf;gateway;root", (await cache.GetAuthChain("leaf")).OrDefault());
            proxy.Verify(p => p.GetServiceIdentity("root", "root"), Times.Once);
            proxy.Verify(p => p.GetServiceIdentity("gateway", It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task DifferentIdentityRefreshesShareLocalGatewayRecoveryAsync(bool found)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity child = CreateRecoveryIdentity("child", "root-scope");
            ServiceIdentity owner = CreateRecoveryIdentity("leaf", "root-scope", false);
            ServiceIdentity sibling = CreateRecoveryIdentity("sibling", "root-scope", false);
            var module = new ServiceIdentity("leaf", "m1", null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), owner.Authentication, ServiceIdentityStatus.Enabled);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(Array.Empty<ServiceIdentity>());
            var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var response = new TaskCompletionSource<Option<ServiceIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
            proxy.Setup(p => p.GetServiceIdentity("child", "root")).ReturnsAsync(Option.Some(child));
            proxy.Setup(p => p.GetServiceIdentity("leaf", "m1", "root")).ReturnsAsync((Option.Some(module), Option.Some(owner)));
            proxy.Setup(p => p.GetServiceIdentity("sibling", "root")).ReturnsAsync(Option.Some(sibling));
            proxy.Setup(p => p.GetServiceIdentity("root", "root")).Callback(() => requested.SetResult(true)).Returns(response.Task);

            Task first = cache.RefreshServiceIdentity("child");
            try
            {
                await requested.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Task second = cache.RefreshServiceIdentity(module.Id);
                response.SetResult(found ? Option.Some(root) : Option.None<ServiceIdentity>());
                await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
                await cache.RefreshServiceIdentity("sibling");

                Assert.Equal(found, (await cache.GetAuthChain("child")).HasValue);
                Assert.Equal(found, (await cache.GetAuthChain(module.Id)).HasValue);
                Assert.Equal(found, (await cache.GetAuthChain("sibling")).HasValue);
                Assert.Equal(module, (await cache.GetServiceIdentity(module.Id)).OrDefault());
                proxy.Verify(p => p.GetServiceIdentity("root", "root"), Times.Once);
            }
            finally
            {
                response.TrySetResult(Option.None<ServiceIdentity>());
                await first.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        [Theory]
        [InlineData(null)]
        [InlineData("unrelated-scope")]
        public async Task LocalGatewayRecoveryDoesNotAuthorizeIdentityWithoutMatchingAncestryAsync(string parentScope)
        {
            ServiceIdentity root = CreateRecoveryIdentity("root");
            ServiceIdentity leaf = CreateRecoveryIdentity("leaf", parentScope, false);
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(Array.Empty<ServiceIdentity>());
            proxy.Setup(p => p.GetServiceIdentity("leaf", "root")).ReturnsAsync(Option.Some(leaf));
            proxy.Setup(p => p.GetServiceIdentity("root", "root")).ReturnsAsync(Option.Some(root));

            await cache.RefreshServiceIdentity("leaf");

            Assert.Equal(root, (await cache.GetServiceIdentity("root")).OrDefault());
            Assert.Equal(leaf, (await cache.GetServiceIdentity("leaf")).OrDefault());
            Assert.False((await cache.GetAuthChain("leaf")).HasValue);
            await Assert.ThrowsAsync<DeviceInvalidStateException>(() => cache.VerifyServiceIdentityAuthChainState("leaf", true, false));
            proxy.Verify(p => p.GetServiceIdentity("root", "root"), Times.Once);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RefreshDisabledChildEdgeOrModuleDoesNotRecoverLocalGatewayAsync(bool module)
        {
            ServiceIdentity owner = CreateRecoveryIdentity("child", "root-scope", true, module ? ServiceIdentityStatus.Enabled : ServiceIdentityStatus.Disabled);
            ServiceIdentity identity = module
                ? new ServiceIdentity(owner.Id, Constants.EdgeHubModuleId, null, Enumerable.Empty<string>(), "1", Enumerable.Empty<string>(), owner.Authentication, ServiceIdentityStatus.Disabled)
                : owner;
            var (cache, proxy, _) = await CreateRecoveryCacheAsync(Array.Empty<ServiceIdentity>());
            if (module)
            {
                proxy.Setup(p => p.GetServiceIdentity(owner.Id, Constants.EdgeHubModuleId, "root")).ReturnsAsync((Option.Some(identity), Option.Some(owner)));
            }
            else
            {
                proxy.Setup(p => p.GetServiceIdentity(owner.Id, "root")).ReturnsAsync(Option.Some(identity));
            }

            await cache.RefreshServiceIdentity(identity.Id);

            Assert.Equal(identity, (await cache.GetServiceIdentity(identity.Id)).OrDefault());
            Assert.False((await cache.GetAuthChain(identity.Id)).HasValue);
            proxy.Verify(p => p.GetServiceIdentity("root", "root"), Times.Never);
        }

        static ServiceIdentity CreateRecoveryIdentity(string id, string parentScope = null, bool edge = true, ServiceIdentityStatus status = ServiceIdentityStatus.Enabled) =>
            new ServiceIdentity(id, null, edge ? id + "-scope" : null, parentScope == null ? Array.Empty<string>() : new[] { parentScope }, "1", edge ? new[] { Constants.IotEdgeIdentityCapability } : Array.Empty<string>(), new ServiceAuthentication(new SymmetricKeyAuthentication(GetKey(), GetKey())), status);

        static Mock<IServiceIdentityHierarchy> CreateRecoveryHierarchy(ServiceIdentityTree tree)
        {
            var hierarchy = new Mock<IServiceIdentityHierarchy>(MockBehavior.Strict);
            hierarchy.Setup(h => h.GetActorDeviceId()).Returns(tree.GetActorDeviceId());
            hierarchy.Setup(h => h.AddOrUpdate(It.IsAny<ServiceIdentity>())).Returns((ServiceIdentity identity) => tree.AddOrUpdate(identity));
            hierarchy.Setup(h => h.Remove(It.IsAny<string>())).Returns((string id) => tree.Remove(id));
            hierarchy.Setup(h => h.Get(It.IsAny<string>())).Returns((string id) => tree.Get(id));
            hierarchy.Setup(h => h.Contains(It.IsAny<string>())).Returns((string id) => tree.Contains(id));
            hierarchy.Setup(h => h.GetAllIds()).Returns(() => tree.GetAllIds());
            hierarchy.Setup(h => h.GetAuthChain(It.IsAny<string>())).Returns((string id) => tree.GetAuthChain(id));
            return hierarchy;
        }

        static async Task<(DeviceScopeIdentitiesCache Cache, Mock<IServiceProxy> Proxy, IEntityStore<string, string> Store)> CreateRecoveryCacheAsync(IEnumerable<ServiceIdentity> initial, TimeSpan? cooldown = null, IServiceIdentityHierarchy hierarchy = null)
        {
            var iterator = new Mock<IServiceIdentitiesIterator>();
            iterator.SetupSequence(i => i.HasNext).Returns(true).Returns(false);
            iterator.Setup(i => i.GetNext()).ReturnsAsync(initial);
            var proxy = new Mock<IServiceProxy>(MockBehavior.Strict);
            proxy.Setup(p => p.GetServiceIdentitiesIterator()).Returns(iterator.Object);
            var store = await GetPopulatedEntityStore("nested-recovery");
            DeviceScopeIdentitiesCache cache = await DeviceScopeIdentitiesCache.Create(hierarchy ?? new ServiceIdentityTree("root"), proxy.Object, store, TimeSpan.FromHours(1), cooldown ?? TimeSpan.FromMinutes(2));
            await cache.WaitForCacheRefresh(TimeSpan.FromSeconds(10));
            return (cache, proxy, store);
        }

        static string GetKey() => Convert.ToBase64String(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString()));

        static IEntityStore<string, string> GetEntityStore(string entityName)
            => new EntityStore<string, string>(new KeyValueStoreMapper<string, byte[], string, byte[]>(new InMemoryDbStore(), new BytesMapper<string>(), new BytesMapper<string>()), entityName);

        static async Task<IEntityStore<string, string>> GetPopulatedEntityStore(string entityName)
        {
            var store = GetEntityStore(entityName);
            var serviceAuthentication = new ServiceAuthentication(ServiceAuthenticationType.None);
            var si1 = new ServiceIdentity("d1", "1234", Enumerable.Empty<string>(), serviceAuthentication, ServiceIdentityStatus.Enabled);
            var storedSi1 = new DeviceScopeIdentitiesCache.StoredServiceIdentity(si1);
            await store.Put(si1.Id, storedSi1.ToJson());

            return store;
        }

        static async Task<IEntityStore<string, string>> GetEntityStoreVersion1_1(string entityName, string edgeDeviceId, string leafId)
        {
            var store = GetEntityStore(entityName);
            string storedEdge = "{\"serviceIdentity\":{\"deviceId\":\"" + edgeDeviceId + "\",\"moduleId\":null,\"capabilities\":[\"iotEdge\"],\"authentication\":{\"type\":\"None\",\"symmetricKey\":null,\"x509Thumbprint\":null},\"status\":\"enabled\",\"generationId\":\"1234\"},\"id\":\"d1\",\"timestamp\":\"2021-04-14T22:24:52.1985176Z\"}";
            await store.Put(edgeDeviceId, storedEdge);

            string storedModule = "{\"serviceIdentity\":{\"deviceId\":\"" + edgeDeviceId + "\",\"moduleId\":\"m1\",\"capabilities\":[],\"authentication\":{\"type\":\"None\",\"symmetricKey\":null,\"x509Thumbprint\":null},\"status\":\"enabled\",\"generationId\":\"1234\"},\"id\":\"d1\",\"timestamp\":\"2021-04-14T22:24:52.1985176Z\"}";
            await store.Put($"{edgeDeviceId}/m1", storedModule);

            string storedLeaf = "{\"serviceIdentity\":{\"deviceId\":\"" + leafId + "\",\"moduleId\":null,\"capabilities\":[],\"authentication\":{\"type\":\"None\",\"symmetricKey\":null,\"x509Thumbprint\":null},\"status\":\"enabled\",\"generationId\":\"12345\"},\"id\":\"d1\",\"timestamp\":\"2021-04-14T22:24:52.1985176Z\"}";
            await store.Put(leafId, storedLeaf);

            return store;
        }
    }
}
