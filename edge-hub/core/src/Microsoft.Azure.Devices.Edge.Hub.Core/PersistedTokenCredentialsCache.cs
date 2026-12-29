// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Core
{
    using System;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Storage;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Json;
    using Microsoft.Extensions.Logging;
    using Newtonsoft.Json;

    public class PersistedTokenCredentialsCache : ICredentialsCache
    {
        const int VerifiedSchemaVersion = 2;
        readonly IKeyValueStore<string, string> encryptedStore;

        public PersistedTokenCredentialsCache(IKeyValueStore<string, string> encryptedStore)
        {
            this.encryptedStore = Preconditions.CheckNotNull(encryptedStore, nameof(encryptedStore));
        }

        public async Task Add(IClientCredentials clientCredentials)
        {
            if (clientCredentials is ITokenCredentials tokenCredentials)
            {
                string targetId = tokenCredentials.Identity.Id;
                Option<string> authChainToPersist = tokenCredentials.AuthChain;

                if (authChainToPersist.HasValue)
                {
                    if (!AuthChainHelpers.TryParseAuthChain(authChainToPersist.OrDefault(), out string[] authChainIds))
                    {
                        Events.InvalidAuthChain(tokenCredentials.Identity.Id);
                        return;
                    }

                    targetId = authChainIds[0];

                    // Normalize direct singleton or canonical self-$edgeHub chains to chainless direct records.
                    if ((authChainIds.Length == 1 && string.Equals(targetId, tokenCredentials.Identity.Id, StringComparison.Ordinal))
                        || AuthChainHelpers.IsSelfEdgeHubAuthChain(tokenCredentials.Identity.Id, authChainIds))
                    {
                        authChainToPersist = Option.None<string>();
                    }
                }

                bool hasVerifiedProvenance = !(tokenCredentials is TokenCredentials tc) || tc.HasVerifiedProvenance;
                int schemaVersion = hasVerifiedProvenance ? VerifiedSchemaVersion : 1;

                try
                {
                    var tokenCredentialsData = new TokenCredentialsData(
                        tokenCredentials.Token,
                        tokenCredentials.IsUpdatable,
                        authChainToPersist,
                        schemaVersion,
                        tokenCredentials.Identity.Id);
                    string tokenCredentialsString = JsonConvert.SerializeObject(tokenCredentialsData);
                    await this.encryptedStore.Put(targetId, tokenCredentialsString);
                    Events.Stored(clientCredentials.Identity.Id);
                }
                catch (Exception e)
                {
                    Events.ErrorStoring(e, clientCredentials.Identity.Id);
                }
            }
        }

        public async Task<Option<IClientCredentials>> Get(IIdentity identity)
        {
            Option<string> tokenCredentialsDataOption = await this.encryptedStore.Get(identity.Id);
            return tokenCredentialsDataOption.FlatMap(
                t =>
                {
                    Events.Retrieved(identity.Id);
                    try
                    {
                        if (TryParseTokenCredentialsData(identity, t, out Option<IClientCredentials> parsed))
                        {
                            return parsed;
                        }

                        // Legacy raw SAS string: lacks validation provenance, so mark unverified
                        // to prevent TokenCacheAuthenticator from trusting it without fresh validation.
                        return Option.Some(new TokenCredentials(identity, t, string.Empty, Option.None<string>(), Option.None<string>(), false, false) as IClientCredentials);
                    }
                    catch (Exception e)
                    {
                        Events.ErrorGetting(e, identity.Id);
                        return Option.None<IClientCredentials>();
                    }
                });
        }

        static bool TryParseTokenCredentialsData(IIdentity lookupIdentity, string json, out Option<IClientCredentials> result)
        {
            TokenCredentialsData tokenCredentialsData;
            try
            {
                tokenCredentialsData = json.FromJson<TokenCredentialsData>();
            }
            catch (Exception e)
            {
                Events.ErrorParsingData(lookupIdentity.Id, e);
                result = Option.None<IClientCredentials>();
                return false;
            }

            if (tokenCredentialsData == null || string.IsNullOrWhiteSpace(tokenCredentialsData.Token))
            {
                result = Option.None<IClientCredentials>();
                return true;
            }

            if (tokenCredentialsData.SchemaVersion != 1 && tokenCredentialsData.SchemaVersion != VerifiedSchemaVersion)
            {
                Events.InvalidAuthChain(lookupIdentity.Id);
                result = Option.None<IClientCredentials>();
                return true;
            }

            bool isVerifiedSchema = tokenCredentialsData.SchemaVersion == VerifiedSchemaVersion
                && !string.IsNullOrWhiteSpace(tokenCredentialsData.CredentialIdentityId);

            if (tokenCredentialsData.AuthChain.HasValue)
            {
                if (!AuthChainHelpers.TryParseAuthChain(tokenCredentialsData.AuthChain.OrDefault(), out string[] authChainIds)
                    || !string.Equals(authChainIds[0], lookupIdentity.Id, StringComparison.Ordinal))
                {
                    Events.InvalidAuthChain(lookupIdentity.Id);
                    result = Option.None<IClientCredentials>();
                    return true;
                }

                if (isVerifiedSchema)
                {
                    if (!TryReconstructIdentity(lookupIdentity, tokenCredentialsData.CredentialIdentityId, out IIdentity storedIdentity))
                    {
                        Events.InvalidAuthChain(lookupIdentity.Id);
                        result = Option.None<IClientCredentials>();
                        return true;
                    }

                    bool isSelfDirect = (authChainIds.Length == 1 && string.Equals(storedIdentity.Id, lookupIdentity.Id, StringComparison.Ordinal))
                        || AuthChainHelpers.IsSelfEdgeHubAuthChain(storedIdentity.Id, authChainIds);

                    if (!isSelfDirect && authChainIds.Length >= 2 && string.Equals(authChainIds[0], authChainIds[authChainIds.Length - 1], StringComparison.Ordinal))
                    {
                        Events.InvalidAuthChain(lookupIdentity.Id);
                        result = Option.None<IClientCredentials>();
                        return true;
                    }

                    Option<string> normalizedChain = isSelfDirect
                        ? Option.None<string>()
                        : tokenCredentialsData.AuthChain;
                    result = Option.Some(new TokenCredentials(storedIdentity, tokenCredentialsData.Token, string.Empty, Option.None<string>(), normalizedChain, tokenCredentialsData.IsUpdatable, true) as IClientCredentials);
                    return true;
                }

                // Legacy v1 JSON record (no verified provenance): normalize direct singleton or
                // canonical self-$edgeHub chains, and reconstruct the actor identity for delegated chains
                // so Scope reauthentication can cryptographically revalidate without trusting it offline.
                if (authChainIds.Length == 1 || AuthChainHelpers.IsSelfEdgeHubAuthChain(lookupIdentity.Id, authChainIds))
                {
                    result = Option.Some(new TokenCredentials(lookupIdentity, tokenCredentialsData.Token, string.Empty, Option.None<string>(), Option.None<string>(), tokenCredentialsData.IsUpdatable, false) as IClientCredentials);
                    return true;
                }

                string actorDeviceId = authChainIds[authChainIds.Length - 1];
                if (string.Equals(authChainIds[0], actorDeviceId, StringComparison.Ordinal)
                    || !TryReconstructIdentity(lookupIdentity, $"{actorDeviceId}/{Constants.EdgeHubModuleId}", out IIdentity actorIdentity))
                {
                    Events.InvalidAuthChain(lookupIdentity.Id);
                    result = Option.None<IClientCredentials>();
                    return true;
                }

                result = Option.Some(new TokenCredentials(actorIdentity, tokenCredentialsData.Token, string.Empty, Option.None<string>(), tokenCredentialsData.AuthChain, tokenCredentialsData.IsUpdatable, false) as IClientCredentials);
                return true;
            }

            if (isVerifiedSchema)
            {
                if (!string.Equals(tokenCredentialsData.CredentialIdentityId, lookupIdentity.Id, StringComparison.Ordinal))
                {
                    Events.InvalidAuthChain(lookupIdentity.Id);
                    result = Option.None<IClientCredentials>();
                    return true;
                }

                result = Option.Some(new TokenCredentials(lookupIdentity, tokenCredentialsData.Token, string.Empty, Option.None<string>(), Option.None<string>(), tokenCredentialsData.IsUpdatable, true) as IClientCredentials);
                return true;
            }

            // Legacy v1 chainless JSON record: cannot be trusted as pre-validated by TokenCacheAuthenticator.
            result = Option.Some(new TokenCredentials(lookupIdentity, tokenCredentialsData.Token, string.Empty, Option.None<string>(), Option.None<string>(), tokenCredentialsData.IsUpdatable, false) as IClientCredentials);
            return true;
        }

        static bool TryReconstructIdentity(IIdentity lookupIdentity, string credentialIdentityId, out IIdentity identity)
        {
            identity = null;
            if (string.IsNullOrWhiteSpace(credentialIdentityId))
            {
                return false;
            }

            if (string.Equals(lookupIdentity.Id, credentialIdentityId, StringComparison.Ordinal))
            {
                identity = lookupIdentity;
                return true;
            }

            string hostName = string.IsNullOrWhiteSpace(lookupIdentity.IotHubHostname) ? "unknown" : lookupIdentity.IotHubHostname;
            string[] parts = credentialIdentityId.Split('/');
            if (parts.Length == 1 && !string.IsNullOrWhiteSpace(parts[0]))
            {
                identity = new DeviceIdentity(hostName, parts[0]);
                return true;
            }

            if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[0]) && !string.IsNullOrWhiteSpace(parts[1]))
            {
                identity = new ModuleIdentity(hostName, parts[0], parts[1]);
                return true;
            }

            return false;
        }

        static class Events
        {
            const int IdStart = HubCoreEventIds.TokenCredentialsStore;
            static readonly ILogger Log = Logger.Factory.CreateLogger<PersistedTokenCredentialsCache>();

            enum EventIds
            {
                ErrorStoring = IdStart,
                ErrorRetrieving,
                Retrieved,
                Stored,
                ErrorParsingData,
                InvalidAuthChain
            }

            public static void Stored(string id)
            {
                Log.LogDebug((int)EventIds.Stored, $"Stored token for - {id}");
            }

            public static void ErrorStoring(Exception ex, string id)
            {
                Log.LogWarning((int)EventIds.ErrorStoring, ex, $"Error storing token for - {id}");
            }

            public static void Retrieved(string id)
            {
                Log.LogDebug((int)EventIds.Retrieved, $"Retrieved token data for - {id}");
            }

            public static void ErrorGetting(Exception ex, string id)
            {
                Log.LogWarning((int)EventIds.ErrorRetrieving, ex, $"Error storing token for - {id}");
            }

            public static void ErrorParsingData(string id, Exception ex)
            {
                Log.LogDebug((int)EventIds.ErrorParsingData, ex, $"Error parsing persisted token credentials data for {id}, treating it as the token string instead.");
            }

            public static void InvalidAuthChain(string id)
            {
                Log.LogWarning((int)EventIds.InvalidAuthChain, $"Ignored persisted token credentials with invalid or mismatched auth-chain for {id}");
            }
        }

        class TokenCredentialsData
        {
            [JsonConstructor]
            public TokenCredentialsData(string token, bool isUpdatable, string authChain, int? schemaVersion = null, string credentialIdentityId = null)
            {
                this.Token = token;
                this.IsUpdatable = isUpdatable;
                this.AuthChain = Option.Maybe(authChain);
                this.SchemaVersion = schemaVersion ?? 1;
                this.CredentialIdentityId = credentialIdentityId;
            }

            public TokenCredentialsData(string token, bool isUpdatable, Option<string> authChain, int schemaVersion, string credentialIdentityId)
            {
                this.Token = token;
                this.IsUpdatable = isUpdatable;
                this.AuthChain = authChain;
                this.SchemaVersion = schemaVersion;
                this.CredentialIdentityId = credentialIdentityId;
            }

            [JsonProperty("isUpdatable")]
            public bool IsUpdatable { get; }

            [JsonProperty("token")]
            public string Token { get; }

            [JsonConverter(typeof(OptionConverter<string>))]
            [JsonProperty(PropertyName = "authChain")]
            public Option<string> AuthChain { get; }

            [JsonProperty("schemaVersion")]
            public int SchemaVersion { get; }

            [JsonProperty("credentialIdentityId")]
            public string CredentialIdentityId { get; }
        }
    }
}
