// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.Azure.Devices.Edge.Agent.Diagnostics.Test
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Agent.Diagnostics.Storage;
    using Microsoft.Azure.Devices.Edge.Storage;
    using Microsoft.Azure.Devices.Edge.Util.Test.Common;
    using Xunit;

    [Unit]
    public class MetricsStorageTest
    {
        [Fact]
        public async Task EmptyBatchIsNotStored()
        {
            ISequentialStore<IEnumerable<Metric>> store = await GetStore();
            var storage = new MetricsStorage(store, TimeSpan.FromDays(1));

            await storage.StoreMetricsAsync(Enumerable.Empty<Metric>());
            await storage.StoreMetricsAsync(new[] { NewMetric("metric_1", 1) });

            IEnumerable<(long, IEnumerable<Metric>)> batches = await store.GetBatch(0, 10, CancellationToken.None);
            Assert.Single(batches);
            Assert.Single(batches.Single().Item2);
        }

        [Fact]
        public async Task EmptyBatchAlreadyInStoreIsSkippedAndRemoved()
        {
            ISequentialStore<IEnumerable<Metric>> store = await GetStore();

            // Simulate a store written by a version that appended empty batches after a failed scrape.
            await store.Append(new List<Metric>());
            await store.Append(new List<Metric> { NewMetric("metric_1", 1), NewMetric("metric_2", 2) });
            await store.Append(new List<Metric>());

            var storage = new MetricsStorage(store, TimeSpan.FromDays(1));

            List<Metric> returned = (await storage.GetAllMetricsAsync()).ToList();
            Assert.Equal(new[] { "metric_1", "metric_2" }, returned.Select(m => m.Name));

            // The leading empty batch is removed. The trailing one can't be removed before the real batch
            // ahead of it (the store only removes from the head), so it is just skipped for now.
            List<(long, IEnumerable<Metric>)> remaining = (await store.GetBatch(0, 10, CancellationToken.None)).ToList();
            Assert.Equal(2, remaining.Count);
            Assert.Equal(2, remaining[0].Item2.Count());

            // Once the real batch is uploaded and removed, the next read drops the trailing empty batch too.
            await storage.RemoveAllReturnedMetricsAsync();
            Assert.Empty(await storage.GetAllMetricsAsync());
            Assert.Empty(await store.GetBatch(0, 10, CancellationToken.None));
        }

        static Task<ISequentialStore<IEnumerable<Metric>>> GetStore() =>
            new StoreProvider(new InMemoryDbStoreProvider()).GetSequentialStore<IEnumerable<Metric>>("metrics");

        static Metric NewMetric(string name, double value) =>
            new Metric(DateTime.UtcNow, name, value, new Dictionary<string, string> { { "module_name", "edgeHub" } });
    }
}
