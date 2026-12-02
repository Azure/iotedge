// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Core.Test
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity.Service;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Xunit;

    [Unit]
    public class ServiceIdentityTreeTest
    {
        // Test data hierarchy
        //            root
        //             /\
        //            /  \
        //           /    \
        //          /      \
        //      e1_L1      e2_L1
        //       /\          /\
        //      /  \        /  \
        //     /    \      /    \
        //  e1_L2 e2_L2 e3_L2  e4_L2
        //    |      |     |     |
        //  leaf1  mod1  leaf2  mod2
        readonly ServiceIdentity root = CreateServiceIdentity("root", null, "rootScope", null, true);
        readonly ServiceIdentity e1_L1 = CreateServiceIdentity("e1_L1", null, "e1_L1_scope", "rootScope", true);
        readonly ServiceIdentity e2_L1 = CreateServiceIdentity("e2_L1", null, "e2_L1_scope", "rootScope", true);
        readonly ServiceIdentity e1_L2 = CreateServiceIdentity("e1_L2", null, "e1_L2_scope", "e1_L1_scope", true);
        readonly ServiceIdentity e2_L2 = CreateServiceIdentity("e2_L2", null, "e2_L2_scope", "e1_L1_scope", true);
        readonly ServiceIdentity e3_L2 = CreateServiceIdentity("e3_L2", null, "e3_L2_scope", "e2_L1_scope", true);
        readonly ServiceIdentity e4_L2 = CreateServiceIdentity("e4_L2", null, "e4_L2_scope", "e2_L1_scope", true);
        readonly ServiceIdentity leaf1 = CreateServiceIdentity("leaf1", null, null, "e1_L2_scope", false);
        readonly ServiceIdentity leaf2 = CreateServiceIdentity("leaf2", null, null, "e3_L2_scope", false);
        readonly ServiceIdentity mod1 = CreateServiceIdentity("e2_L2", "mod1", null, null, false);
        readonly ServiceIdentity mod2 = CreateServiceIdentity("e4_L2", "mod2", null, null, false);

        internal static ServiceIdentity CreateServiceIdentity(string deviceId, string moduleId, string deviceScope, string parentScope, bool isEdge, bool isEnabled = true)
        {
            List<string> capabilities = new List<string>();

            if (isEdge)
            {
                capabilities.Add(Constants.IotEdgeIdentityCapability);
            }

            return new ServiceIdentity(
                deviceId,
                moduleId,
                deviceScope,
                parentScope == null ? new List<string>() : new List<string>() { parentScope },
                "1234",
                capabilities,
                new ServiceAuthentication(ServiceAuthenticationType.None),
                isEnabled ? ServiceIdentityStatus.Enabled : ServiceIdentityStatus.Disabled);
        }

        internal ServiceIdentityTree SetupTree()
        {
            var tree = new ServiceIdentityTree(this.root.Id);
            tree.AddOrUpdate(this.root).Wait();
            tree.AddOrUpdate(this.e1_L1).Wait();
            tree.AddOrUpdate(this.e2_L1).Wait();
            tree.AddOrUpdate(this.e1_L2).Wait();
            tree.AddOrUpdate(this.e2_L2).Wait();
            tree.AddOrUpdate(this.e3_L2).Wait();
            tree.AddOrUpdate(this.e4_L2).Wait();
            tree.AddOrUpdate(this.leaf1).Wait();
            tree.AddOrUpdate(this.leaf2).Wait();
            tree.AddOrUpdate(this.mod1).Wait();
            tree.AddOrUpdate(this.mod2).Wait();

            return tree;
        }

        internal void CheckValidAuthChains(ServiceIdentityTree tree)
        {
            // Check leaf1
            Option<string> authChainActual = tree.GetAuthChain(this.leaf1.Id).Result;
            string leaf1_authchain_expected =
                this.leaf1.Id + ";" +
                this.e1_L2.Id + ";" +
                this.e1_L1.Id + ";" +
                this.root.Id;
            Assert.True(authChainActual.Contains(leaf1_authchain_expected));

            // Check leaf2
            authChainActual = tree.GetAuthChain(this.leaf2.Id).Result;
            string leaf2_authchain_expected =
                this.leaf2.Id + ";" +
                this.e3_L2.Id + ";" +
                this.e2_L1.Id + ";" +
                this.root.Id;
            Assert.True(authChainActual.Contains(leaf2_authchain_expected));

            // Check mod1
            authChainActual = tree.GetAuthChain(this.mod1.Id).Result;
            string mod1_authchain_expected =
                this.mod1.Id + ";" +
                this.e2_L2.Id + ";" +
                this.e1_L1.Id + ";" +
                this.root.Id;
            Assert.True(authChainActual.Contains(mod1_authchain_expected));

            // Check mod2
            authChainActual = tree.GetAuthChain(this.mod2.Id).Result;
            string mod2_authchain_expected =
                this.mod2.Id + ";" +
                this.e4_L2.Id + ";" +
                this.e2_L1.Id + ";" +
                this.root.Id;
            Assert.True(authChainActual.Contains(mod2_authchain_expected));
        }

        [Fact]
        public void GetAuthChain_Test()
        {
            // Setup our tree
            ServiceIdentityTree tree = this.SetupTree();

            // Check for valid auth chains
            this.CheckValidAuthChains(tree);

            // Check non-existent auth chain
            Assert.False(tree.GetAuthChain("nonexistent").Result.HasValue);

            // Insert an orphaned node and check for its invalid auth chain
            ServiceIdentity orphan = CreateServiceIdentity("orphan", null, null, null, false);
            tree.AddOrUpdate(orphan).Wait();
            Assert.False(tree.GetAuthChain(orphan.Id).Result.HasValue);
        }

        [Fact]
        public async Task TryGetAuthChain_Test()
        {
            // Setup our tree
            ServiceIdentityTree tree = this.SetupTree();

            // Check for valid auth chains
            this.CheckValidAuthChains(tree);

            // Check non-existent auth chain
            var authChainTry = await tree.TryGetAuthChain("nonexistent");
            Assert.Throws<DeviceInvalidStateException>(() => authChainTry.Value);

            // Insert an orphaned node and check for its invalid auth chain
            ServiceIdentity orphan = CreateServiceIdentity("orphan", null, null, null, false);
            tree.AddOrUpdate(orphan).Wait();
            authChainTry = await tree.TryGetAuthChain(orphan.Id);
            Assert.Throws<DeviceInvalidStateException>(() => authChainTry.Value);
        }

        [Fact]
        public void GetAuthChain_DisabledDevice_Test()
        {
            ServiceIdentityTree tree = this.SetupTree();

            // Add another branch with a disabled Edge
            ServiceIdentity edge_L2 = CreateServiceIdentity("edge_L2", null, "edge_L2_scope", "e1_L1_scope", true, false);
            ServiceIdentity leaf = CreateServiceIdentity("leaf", null, null, "edge_L2_scope", false);

            tree.AddOrUpdate(edge_L2).Wait();
            tree.AddOrUpdate(leaf).Wait();

            // Act
            Option<string> authChain = tree.GetAuthChain(leaf.Id).Result;

            // Assert
            Assert.False(authChain.HasValue);
        }

        [Fact]
        public async Task TryGetAuthChain_DisabledDevice_Test()
        {
            ServiceIdentityTree tree = this.SetupTree();

            // Add another branch with a disabled Edge
            ServiceIdentity edge_L2 = CreateServiceIdentity("edge_L2", null, "edge_L2_scope", "e1_L1_scope", true, false);
            ServiceIdentity leaf = CreateServiceIdentity("leaf", null, null, "edge_L2_scope", false);
            var expectedAuthChain = "leaf;edge_L2;e1_L1;root";

            tree.AddOrUpdate(edge_L2).Wait();
            tree.AddOrUpdate(leaf).Wait();

            // Act
            var authChain = await tree.TryGetAuthChain(leaf.Id);

            // Assert
            Assert.True(authChain.Success);
            Assert.Equal(expectedAuthChain, authChain.Value);
        }

        [Fact]
        public void Insertion_OutOfOrder_Test()
        {
            var tree = new ServiceIdentityTree(this.root.Id);

            // Insert L2 identities
            tree.AddOrUpdate(this.e1_L2).Wait();
            tree.AddOrUpdate(this.e2_L2).Wait();
            tree.AddOrUpdate(this.e3_L2).Wait();
            tree.AddOrUpdate(this.e4_L2).Wait();

            // Should have no valid auth chains
            Assert.False(tree.GetAuthChain(this.e1_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e2_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e3_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e4_L2.Id).Result.HasValue);

            // Insert L1 identities
            tree.AddOrUpdate(this.e1_L1).Wait();
            tree.AddOrUpdate(this.e2_L1).Wait();

            // Should have no valid auth chains
            Assert.False(tree.GetAuthChain(this.e1_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e2_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e3_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e4_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e1_L1.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e2_L1.Id).Result.HasValue);

            // Insert leaf identities
            tree.AddOrUpdate(this.leaf1).Wait();
            tree.AddOrUpdate(this.leaf2).Wait();
            tree.AddOrUpdate(this.mod1).Wait();
            tree.AddOrUpdate(this.mod2).Wait();

            // Should have no valid auth chains
            Assert.False(tree.GetAuthChain(this.e1_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e2_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e3_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e4_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e1_L1.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e2_L1.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.leaf1.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.leaf2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.mod1.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.mod2.Id).Result.HasValue);

            // Insert root
            tree.AddOrUpdate(this.root).Wait();

            // All auth chains should now be valid because root is available
            this.CheckValidAuthChains(tree);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task InsertDeviceReattachesCachedModulesAsync(bool isEdgeDevice, bool restoreRemovedParent)
        {
            var tree = new ServiceIdentityTree(this.root.Id);
            var device = CreateServiceIdentity("device", null, isEdgeDevice ? "deviceScope" : null, "rootScope", isEdgeDevice);
            var module = CreateServiceIdentity(device.Id, "module", null, null, false);
            await tree.AddOrUpdate(this.root);

            if (restoreRemovedParent)
            {
                await tree.AddOrUpdate(device);
            }

            await tree.AddOrUpdate(module);
            if (restoreRemovedParent)
            {
                Assert.Equal("device/module;device;root", (await tree.GetAuthChain(module.Id)).OrDefault());
                await tree.Remove(device.Id);
            }

            Assert.False((await tree.GetAuthChain(module.Id)).HasValue);

            await tree.AddOrUpdate(device);

            Assert.Equal("device/module;device;root", (await tree.GetAuthChain(module.Id)).OrDefault());
            Assert.False(await tree.AddOrUpdate(module));
            Assert.Equal("device/module;device;root", (await tree.GetAuthChain(module.Id)).OrDefault());
        }

        [Fact]
        public void Update_NotChanged_Test()
        {
            ServiceIdentityTree tree = this.SetupTree();

            ServiceIdentity updated = CreateServiceIdentity("e2_L2", null, "e2_L2_scope", "e1_L1_scope", true);
            ServiceIdentity root = CreateServiceIdentity("root", null, "rootScope", null, true);
            // Re-insert the same node, nothing should have changed
            tree.AddOrUpdate(updated).Wait();
            tree.AddOrUpdate(root).Wait();
            this.CheckValidAuthChains(tree);

            Option<ServiceIdentity> roundTripIdentity = tree.Get(this.e2_L2.Id).Result;
            Option<ServiceIdentity> roundTripRoot = tree.Get(this.root.Id).Result;
            Assert.True(roundTripIdentity.HasValue);
            Assert.True(ReferenceEquals(roundTripIdentity.OrDefault(), this.e2_L2));
            Assert.False(ReferenceEquals(roundTripIdentity.OrDefault(), updated));
            Assert.True(roundTripRoot.HasValue);
            Assert.True(ReferenceEquals(roundTripRoot.OrDefault(), this.root));
            Assert.False(ReferenceEquals(roundTripRoot.OrDefault(), root));
        }

        [Fact]
        public void Update_Test()
        {
            ServiceIdentityTree tree = this.SetupTree();

            // Re-insert the same node, nothing should have changed
            tree.AddOrUpdate(this.e2_L2).Wait();
            this.CheckValidAuthChains(tree);

            // Re-parent e3_L2 from e2_L1 to e1_L1
            ServiceIdentity updatedIdentity = CreateServiceIdentity(
                this.e3_L2.DeviceId,
                null,
                this.e3_L2.DeviceScope.Expect(() => new InvalidOperationException()),
                this.e1_L1.DeviceScope.Expect(() => new InvalidOperationException()),
                true);

            tree.AddOrUpdate(updatedIdentity).Wait();

            // Equality check
            Option<ServiceIdentity> roundTripIdentity = tree.Get(updatedIdentity.Id).Result;
            Assert.True(roundTripIdentity.Contains(updatedIdentity));

            // The child of e3_L2, leaf2, should also go through a different path for authchain now
            Option<string> authChainActual = tree.GetAuthChain(this.leaf2.Id).Result;
            string leaf2_authchain_expected =
                this.leaf2.Id + ";" +
                this.e3_L2.Id + ";" +
                this.e1_L1.Id + ";" +
                this.root.Id;
            Assert.True(authChainActual.Contains(leaf2_authchain_expected));
        }

        [Fact]
        public void Remove_Test()
        {
            ServiceIdentityTree tree = this.SetupTree();

            // Delete a node
            tree.Remove(this.e2_L1.Id).Wait();

            // Auth-chains for everything in its subtree should be invalidated
            Assert.False(tree.GetAuthChain(this.e2_L1.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e3_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.e4_L2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.leaf2.Id).Result.HasValue);
            Assert.False(tree.GetAuthChain(this.mod2.Id).Result.HasValue);

            // Delete the rest of the subtree
            tree.Remove(this.e3_L2.Id).Wait();
            tree.Remove(this.e4_L2.Id).Wait();
            tree.Remove(this.leaf2.Id).Wait();
            tree.Remove(this.mod2.Id).Wait();

            // Nothing under e2_L1 should remain
            Assert.False(tree.Get(this.e2_L1.Id).Result.HasValue);
            Assert.False(tree.Get(this.e3_L2.Id).Result.HasValue);
            Assert.False(tree.Get(this.e4_L2.Id).Result.HasValue);
            Assert.False(tree.Get(this.leaf2.Id).Result.HasValue);
            Assert.False(tree.Get(this.mod2.Id).Result.HasValue);
        }

        [Fact]
        public void MaxDepth_test()
        {
            ServiceIdentityTree tree = this.SetupTree();

            // Create an orphaned chain
            ServiceIdentity e1_L3 = CreateServiceIdentity("e1_L3", null, "e1_L3_scope", null, true);
            ServiceIdentity e1_L4 = CreateServiceIdentity("e1_L4", null, "e1_L4_scope", "e1_L3_scope", true);
            ServiceIdentity e1_L5 = CreateServiceIdentity("e1_L5", null, "e1_L5_scope", "e1_L4_scope", true);
            tree.AddOrUpdate(e1_L3).Wait();
            tree.AddOrUpdate(e1_L4).Wait();
            tree.AddOrUpdate(e1_L5).Wait();

            // Merge this chain into the main tree, this exceeds the maximum depth,
            // and e1_L5 should have no valid auth chain
            e1_L3 = CreateServiceIdentity("e1_L3", null, "e1_L3_scope", "e1_L2_scope", true);
            tree.AddOrUpdate(e1_L3).Wait();
            Assert.False(tree.GetAuthChain(e1_L5.Id).Result.HasValue);

            // Try explicitly adding yet another layer with an Edge device, this shouldn't yield a valid chain
            tree.AddOrUpdate(e1_L5).Wait();
            Assert.False(tree.GetAuthChain(e1_L5.Id).Result.HasValue);

            // But we should still be able to add a leaf device
            ServiceIdentity leaf = CreateServiceIdentity("leaf", null, null, "e1_L4_scope", false);
            tree.AddOrUpdate(leaf).Wait();

            Option<string> authChainActual = tree.GetAuthChain(leaf.Id).Result;
            string leaf_authchain_expected =
                leaf.Id + ";" +
                e1_L4.Id + ";" +
                e1_L3.Id + ";" +
                this.e1_L2.Id + ";" +
                this.e1_L1.Id + ";" +
                this.root.Id;
            Assert.True(authChainActual.Contains(leaf_authchain_expected));
        }

        [Fact]
        public async Task GetAllIdsTest()
        {
            // Arrage
            ServiceIdentityTree tree = this.SetupTree();
            IList<string> identitiesExpected = new List<string>() { this.root.Id, this.e1_L1.Id, this.e1_L2.Id, this.e2_L1.Id, this.e2_L2.Id, this.e3_L2.Id, this.e4_L2.Id, this.leaf1.Id, this.leaf2.Id, this.mod1.Id, this.mod2.Id };

            // Act
            IList<string> identities = await tree.GetAllIds();

            // Assert
            Assert.Equal(11, identities.Count);
            foreach (string id in identitiesExpected)
            {
                Assert.Contains(id, identities);
            }
        }
    }
}
