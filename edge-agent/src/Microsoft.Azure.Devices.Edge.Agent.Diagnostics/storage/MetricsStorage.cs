// Copyright (c) Microsoft. All rights reserved.

namespace Microsoft.Azure.Devices.Edge.Agent.Diagnostics.Storage
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Runtime.CompilerServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Storage;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Extensions.Logging;

    public class MetricsStorage : IMetricsStorage
    {
        readonly ISequentialStore<IEnumerable<Metric>> dataStore;
        readonly TimeSpan maxMetricAge;
        readonly HashSet<long> offsetsReturned = new HashSet<long>();

        static readonly ILogger Log = Logger.Factory.CreateLogger<MetricsStorage>();

        public MetricsStorage(ISequentialStore<IEnumerable<Metric>> sequentialStore, TimeSpan maxMetricAge)
        {
            this.dataStore = Preconditions.CheckNotNull(sequentialStore, nameof(sequentialStore));
            this.maxMetricAge = Preconditions.CheckNotNull(maxMetricAge, nameof(maxMetricAge));
        }

        public Task StoreMetricsAsync(IEnumerable<Metric> metrics)
        {
            // A failed scrape (e.g. a module endpoint that can't be reached) yields no metrics.
            // Don't store an empty batch: there is nothing to upload and it has no timestamp to age out by.
            List<Metric> metricsList = metrics?.ToList() ?? new List<Metric>();
            if (metricsList.Count == 0)
            {
                Log.LogDebug("No metrics scraped, skipping store");
                return Task.CompletedTask;
            }

            return this.dataStore.Append(metricsList);
        }

        public async Task<IEnumerable<Metric>> GetAllMetricsAsync()
        {
            // Note: async/await is needed b/c ToListAsync returns ValueTask instead of Task.
            return await this.GetAllMetricsInternal().ToListAsync();
        }

        async IAsyncEnumerable<Metric> GetAllMetricsInternal([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            HashSet<long> maxAgeEntriesToRemove = new HashSet<long>();
            DateTime cutoff = DateTime.UtcNow - this.maxMetricAge;

            foreach ((long offset, IEnumerable<Metric> metrics) in await this.dataStore.GetBatch(0, 1000, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // This makes the assumption that metrics are stored in batches with matching timestamps.
                // This is the case b/c the metrics are stored immediately after being scraped.
                Metric firstMetric = metrics?.FirstOrDefault();
                if (firstMetric == null)
                {
                    // Older versions stored an empty batch after a failed scrape. It holds nothing to
                    // upload, so drop it instead of letting it break every later upload.
                    Log.LogInformation("Deleted empty internal telemetry batch");
                    maxAgeEntriesToRemove.Add(offset);
                }
                else if (firstMetric.TimeGeneratedUtc < cutoff)
                {
                    Log.LogInformation($"Deleted internal telemetry from {firstMetric.TimeGeneratedUtc} because it exceeded the max age of {this.maxMetricAge}");
                    maxAgeEntriesToRemove.Add(offset);
                }
                else
                {
                    this.offsetsReturned.Add(offset);
                    foreach (var metric in metrics)
                    {
                        yield return metric;
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            // remove metrics past ttl
            await this.RemoveOffsets(maxAgeEntriesToRemove);
        }

        public Task RemoveAllReturnedMetricsAsync()
        {
            return this.RemoveOffsets(this.offsetsReturned);
        }

        async Task RemoveOffsets(HashSet<long> entriesToRemove)
        {
            bool notLast = false;
            do
            {
                // Only delete entries in entriesToRemove. Also remove from entriesToRemove.
                Task<bool> ShouldRemove(long offset, object _)
                {
                    return Task.FromResult(entriesToRemove.Remove(offset));
                }

                notLast = await this.dataStore.RemoveFirst(ShouldRemove);
            }
            while (notLast);
        }
    }
}
