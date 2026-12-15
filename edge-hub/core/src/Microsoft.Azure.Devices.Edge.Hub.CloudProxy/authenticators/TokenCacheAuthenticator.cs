// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Authenticators
{
    using System;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Extensions.Logging;

    public class TokenCacheAuthenticator : IAuthenticator
    {
        readonly IAuthenticator cloudAuthenticator;
        readonly ICredentialsCache credentialsCache;
        readonly string iotHubHostName;
        readonly string edgeHubHostName;

        public TokenCacheAuthenticator(IAuthenticator cloudAuthenticator, ICredentialsCache credentialsCache, string iotHubHostName)
            : this(cloudAuthenticator, credentialsCache, iotHubHostName, string.Empty)
        {
        }

        public TokenCacheAuthenticator(IAuthenticator cloudAuthenticator, ICredentialsCache credentialsCache, string iotHubHostName, string edgeHubHostName)
        {
            this.cloudAuthenticator = Preconditions.CheckNotNull(cloudAuthenticator, nameof(cloudAuthenticator));
            this.credentialsCache = Preconditions.CheckNotNull(credentialsCache, nameof(credentialsCache));
            this.iotHubHostName = Preconditions.CheckNonWhiteSpace(iotHubHostName, nameof(iotHubHostName));
            this.edgeHubHostName = Preconditions.CheckNotNull(edgeHubHostName, nameof(edgeHubHostName));
        }

        public Task<bool> AuthenticateAsync(IClientCredentials clientCredentials)
            => this.AuthenticateAsync(clientCredentials, false);

        public Task<bool> ReauthenticateAsync(IClientCredentials clientCredentials)
            => this.AuthenticateAsync(clientCredentials, true);

        async Task<bool> AuthenticateAsync(IClientCredentials clientCredentials, bool reauthenticating)
        {
            if (!(clientCredentials is ITokenCredentials tokenCredentials) || tokenCredentials.AuthChain.HasValue)
            {
                return false;
            }

            Option<IClientCredentials> validatedCredentials = await this.credentialsCache.Get(tokenCredentials.Identity);
            bool isAuthenticated = await validatedCredentials.Map(
                    v => Task.FromResult(
                        v is ITokenCredentials validatedTokenCredentials &&
                        !(validatedTokenCredentials is TokenCredentials storedToken && !storedToken.HasVerifiedProvenance) &&
                        !validatedTokenCredentials.AuthChain.HasValue &&
                        validatedTokenCredentials.Identity != null &&
                        string.Equals(validatedTokenCredentials.Identity.Id, tokenCredentials.Identity.Id, StringComparison.Ordinal) &&
                        this.IsValid(clientCredentials, validatedTokenCredentials.Token) &&
                        string.Equals(validatedTokenCredentials.Token, tokenCredentials.Token, StringComparison.Ordinal)))
                .GetOrElse(Task.FromResult(false));

            if (isAuthenticated)
            {
                Events.AuthenticatedFromCache(clientCredentials.Identity);
            }
            else
            {
                isAuthenticated = await (reauthenticating
                    ? this.cloudAuthenticator.ReauthenticateAsync(clientCredentials)
                    : this.cloudAuthenticator.AuthenticateAsync(clientCredentials));

                if (isAuthenticated && !reauthenticating && !(clientCredentials is TokenCredentials skipCheck && skipCheck.SkipCacheWrite))
                {
                    // Only initial cloud authentication verifies the token with IoT Hub.
                    // CloudTokenAuthenticator.ReauthenticateAsync checks expiry and audience only,
                    // so reauthentication must never write or promote a verified persisted cache entry.
                    // Stripped fallback probes from DeviceScopeAuthenticator also skip writing under the actor's direct slot.
                    IClientCredentials credentialsToCache = clientCredentials is TokenCredentials tc && !tc.HasVerifiedProvenance
                        ? new TokenCredentials(tc.Identity, tc.Token, tc.ProductInfo, tc.ModelId, tc.AuthChain, tc.IsUpdatable, true)
                        : clientCredentials;
                    await this.credentialsCache.Add(credentialsToCache);
                }
            }

            return isAuthenticated;
        }

        bool IsValid(IClientCredentials clientCredentials, string token)
        {
            try
            {
                SharedAccessSignature sharedAccessSignature = SharedAccessSignature.Parse(this.iotHubHostName, token);
                DateTime expiryTime = sharedAccessSignature.ExpiresOn.ToUniversalTime();
                return expiryTime > DateTime.UtcNow
                    && DeviceScopeTokenAuthenticator.TryValidateDirectAudience(
                        sharedAccessSignature.Audience,
                        clientCredentials.Identity,
                        this.iotHubHostName,
                        this.edgeHubHostName);
            }
            catch (Exception e)
            {
                Events.ErrorValidatingCachedToken(clientCredentials.Identity, e);
                return false;
            }
        }

        static class Events
        {
            const int IdStart = CloudProxyEventIds.TokenCredentialsAuthenticator;
            static readonly ILogger Log = Logger.Factory.CreateLogger<TokenCacheAuthenticator>();

            enum EventIds
            {
                AuthenticatedFromCache = IdStart,
                AuthenticatedWithCloud,
                ErrorValidatingCachedToken
            }

            public static void AuthenticatedFromCache(IIdentity identity)
            {
                Log.LogDebug((int)EventIds.AuthenticatedFromCache, $"Authenticated {identity.Id} from the cached token");
            }

            public static void AuthenticatedWithIotHub(IIdentity identity)
            {
                Log.LogDebug((int)EventIds.AuthenticatedWithCloud, $"Authenticated {identity.Id} with IotHub");
            }

            public static void ErrorValidatingCachedToken(IIdentity identity, Exception exception)
            {
                Log.LogDebug((int)EventIds.ErrorValidatingCachedToken, $"Error validating cached token for {identity.Id}: {exception.Message}");
            }
        }
    }
}
