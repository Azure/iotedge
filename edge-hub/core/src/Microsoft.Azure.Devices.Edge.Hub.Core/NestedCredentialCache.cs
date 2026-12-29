// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Core
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Concurrency;

    public class NestedCredentialsCache : ICredentialsCache
    {
        // Maps client identity -> credential used for auth
        readonly IDictionary<string, IClientCredentials> credentials = new Dictionary<string, IClientCredentials>();

        // Maps OnBehalfOf actor device -> children, e.g. edge1 -> [leaf1, edge1/$edgeAgent, ...]
        readonly IDictionary<string, HashSet<string>> onBehalfOfRelations = new Dictionary<string, HashSet<string>>();

        // Maps delegated target -> its currently active actor, so switching to direct or another actor detaches cleanly.
        readonly IDictionary<string, string> targetToActor = new Dictionary<string, string>();

        readonly ICredentialsCache underlyingCache;
        readonly AsyncLock cacheLock = new AsyncLock();

        public NestedCredentialsCache(ICredentialsCache underlyingCache)
        {
            this.underlyingCache = Preconditions.CheckNotNull(underlyingCache, nameof(underlyingCache));
        }

        public async Task Add(IClientCredentials clientCredentials)
        {
            using (await this.cacheLock.LockAsync())
            {
                // Update the in-memory relations
                IList<IClientCredentials> propagatedUpdates = this.UpdateCachedCredentials(clientCredentials);

                // Update the DB for the added credential and any propagated dependent credentials
                await this.underlyingCache.Add(clientCredentials);
                foreach (IClientCredentials updatedChild in propagatedUpdates)
                {
                    await this.underlyingCache.Add(updatedChild);
                }
            }
        }

        public async Task<Option<IClientCredentials>> Get(IIdentity identity)
        {
            using (await this.cacheLock.LockAsync())
            {
                if (!this.credentials.TryGetValue(identity.Id, out IClientCredentials clientCredentials))
                {
                    // Update the in-memory relations as we read credentials out of the DB
                    Option<IClientCredentials> underlyingStoreCredentials = await this.underlyingCache.Get(identity);
                    underlyingStoreCredentials.ForEach(creds => this.UpdateCachedCredentials(creds));
                    return underlyingStoreCredentials;
                }

                return Option.Some(clientCredentials);
            }
        }

        IList<IClientCredentials> UpdateCachedCredentials(IClientCredentials clientCredentials)
        {
            var propagatedUpdates = new List<IClientCredentials>();
            string targetId = clientCredentials.Identity.Id;
            Option<string> delegatedActorId = Option.None<string>();

            if (clientCredentials.AuthChain.HasValue)
            {
                if (!AuthChainHelpers.TryParseAuthChain(clientCredentials.AuthChain.OrDefault(), out string[] authChainIds))
                {
                    throw new ArgumentException($"Invalid auth-chain: {clientCredentials.AuthChain.OrDefault()}");
                }

                targetId = authChainIds[0];
                if (authChainIds.Length >= 2 && !AuthChainHelpers.IsSelfEdgeHubAuthChain(clientCredentials.Identity.Id, authChainIds))
                {
                    // Only EdgeHub can act OnBehalfOf another identity
                    delegatedActorId = Option.Some($"{authChainIds[authChainIds.Length - 1]}/{Constants.EdgeHubModuleId}");
                }
            }

            if (delegatedActorId.HasValue)
            {
                string actorId = delegatedActorId.OrDefault();
                this.DetachPreviousActor(targetId, actorId);

                if (!this.onBehalfOfRelations.ContainsKey(actorId))
                {
                    // Create a new OnBehalfOf mapping for this actor Edge
                    this.onBehalfOfRelations[actorId] = new HashSet<string>();
                }

                // Update our books for the new relation
                this.onBehalfOfRelations[actorId].Add(targetId);
                this.targetToActor[targetId] = actorId;
            }
            else
            {
                // Switching to direct credentials must detach any former actor so its renewals cannot overwrite this entry.
                this.DetachPreviousActor(targetId, null);

                // Propagate an actor's credential update to its dependent children only when the credential
                // targets the actor itself (not an HTTP first-hop singleton written under the actor's device ID).
                if (clientCredentials is ITokenCredentials
                    && string.Equals(targetId, clientCredentials.Identity.Id, StringComparison.Ordinal)
                    && this.onBehalfOfRelations.TryGetValue(clientCredentials.Identity.Id, out HashSet<string> onBehalfOfClients))
                {
                    // Need to update all clients that the child EdgeHub is currently acting OnBehalfOf
                    foreach (string client in onBehalfOfClients)
                    {
                        if (this.credentials.TryGetValue(client, out IClientCredentials existingClientCreds)
                            && existingClientCreds is ITokenCredentials
                            && existingClientCreds.AuthChain.HasValue)
                        {
                            IClientCredentials updatedCredentials = GetCredentialsWithOnBehalfOfUpdates(existingClientCreds, clientCredentials);
                            this.credentials[client] = updatedCredentials;
                            propagatedUpdates.Add(updatedCredentials);
                        }
                    }
                }
            }

            // Update the client credentials
            this.credentials[targetId] = clientCredentials;
            return propagatedUpdates;
        }

        void DetachPreviousActor(string targetId, string newActorId)
        {
            if (this.targetToActor.TryGetValue(targetId, out string previousActorId)
                && !string.Equals(previousActorId, newActorId, StringComparison.Ordinal))
            {
                if (this.onBehalfOfRelations.TryGetValue(previousActorId, out HashSet<string> previousClients))
                {
                    previousClients.Remove(targetId);
                    if (previousClients.Count == 0)
                    {
                        this.onBehalfOfRelations.Remove(previousActorId);
                    }
                }

                this.targetToActor.Remove(targetId);
            }
        }

        public static IClientCredentials GetCredentialsWithOnBehalfOfUpdates(IClientCredentials originalClientCreds, IClientCredentials updatedActorCreds)
        {
            if (originalClientCreds is ITokenCredentials && updatedActorCreds is ITokenCredentials)
            {
                // When a child EdgeHub has its credentials updated, every client it's
                // acting OnBehalfOf also need to have their credentials updated. The
                // result is to copy the identity and token from the new EdgeHub credentials,
                // while keeping everything else from the original client credentials.
                var updatedToken = updatedActorCreds as ITokenCredentials;
                bool hasVerifiedProvenance = !(updatedActorCreds is TokenCredentials tc) || tc.HasVerifiedProvenance;
                return new TokenCredentials(updatedToken.Identity, updatedToken.Token, originalClientCreds.ProductInfo, originalClientCreds.ModelId, originalClientCreds.AuthChain, updatedToken.IsUpdatable, hasVerifiedProvenance);
            }
            else
            {
                // Only token credentials can have OnBehalfOf updates
                throw new ArgumentException($"Credentials type mismatch, original: {originalClientCreds.GetType()}, updated: {updatedActorCreds.GetType()}");
            }
        }
    }
}
