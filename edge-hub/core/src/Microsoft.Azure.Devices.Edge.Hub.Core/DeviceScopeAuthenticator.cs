// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Core
{
    using System;
    using System.Linq;
    using System.Threading.Tasks;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Device;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity.Service;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Extensions.Logging;

    public abstract class DeviceScopeAuthenticator<T> : IAuthenticator
        where T : IClientCredentials
    {
        readonly IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache;
        readonly IAuthenticator underlyingAuthenticator;
        readonly bool allowDeviceAuthForModule;
        readonly bool syncServiceIdentityOnFailure;
        readonly bool nestedEdgeEnabled;

        protected DeviceScopeAuthenticator(
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache,
            IAuthenticator underlyingAuthenticator,
            bool allowDeviceAuthForModule,
            bool syncServiceIdentityOnFailure,
            bool nestedEdgeEnabled)
        {
            this.underlyingAuthenticator = Preconditions.CheckNotNull(underlyingAuthenticator, nameof(underlyingAuthenticator));
            this.deviceScopeIdentitiesCache = Preconditions.CheckNotNull(deviceScopeIdentitiesCache, nameof(deviceScopeIdentitiesCache));
            this.allowDeviceAuthForModule = allowDeviceAuthForModule;
            this.syncServiceIdentityOnFailure = syncServiceIdentityOnFailure;
            this.nestedEdgeEnabled = nestedEdgeEnabled;
        }

        public async Task<bool> AuthenticateAsync(IClientCredentials clientCredentials)
        {
            if (!(clientCredentials is T tCredentials))
            {
                return false;
            }

            (bool isAuthenticated, bool shouldFallback) = await this.AuthenticateInternalAsync(tCredentials, false);
            Events.AuthenticatedInScope(clientCredentials.Identity, isAuthenticated);
            if (!isAuthenticated && shouldFallback)
            {
                isAuthenticated = await this.underlyingAuthenticator.AuthenticateAsync(GetFallbackCredentials(clientCredentials));
            }

            return isAuthenticated;
        }

        public async Task<bool> ReauthenticateAsync(IClientCredentials clientCredentials)
        {
            if (!(clientCredentials is T tCredentials))
            {
                return false;
            }

            (bool isAuthenticated, bool shouldFallback) = await this.AuthenticateInternalAsync(tCredentials, true);
            Events.ReauthenticatedInScope(clientCredentials.Identity, isAuthenticated);
            if (!isAuthenticated && shouldFallback)
            {
                Events.ServiceIdentityNotFound(tCredentials.Identity);
                isAuthenticated = await this.underlyingAuthenticator.ReauthenticateAsync(GetFallbackCredentials(clientCredentials));
            }

            return isAuthenticated;
        }

        static IClientCredentials GetFallbackCredentials(IClientCredentials clientCredentials)
        {
            // Fallback authenticators (CloudTokenAuthenticator / TokenCacheAuthenticator) validate only direct
            // chainless credentials. DeviceScopeAuthenticator reaches fallback only after direct singleton/self
            // validation or after authoritative delegated ancestry has already been verified, so stripping AuthChain
            // lets the fallback verify the credential principal's own token directly. Mark skipCacheWrite so
            // TokenCacheAuthenticator does not clobber the actor's direct protocol credential slot (Authenticator
            // caches the original credential with its full AuthChain if verification succeeds).
            if (!clientCredentials.AuthChain.HasValue || !(clientCredentials is ITokenCredentials tokenCredentials))
            {
                return clientCredentials;
            }

            bool hasVerifiedProvenance = !(tokenCredentials is TokenCredentials tc) || tc.HasVerifiedProvenance;
            return new TokenCredentials(
                tokenCredentials.Identity,
                tokenCredentials.Token,
                tokenCredentials.ProductInfo,
                tokenCredentials.ModelId,
                Option.None<string>(),
                tokenCredentials.IsUpdatable,
                hasVerifiedProvenance,
                skipCacheWrite: true);
        }

        protected abstract bool AreInputCredentialsValid(T credentials);

        protected abstract bool ValidateWithServiceIdentity(ServiceIdentity serviceIdentity, T credentials);

        async Task<(bool isAuthenticated, bool shouldFallback)> AuthenticateInternalAsync(T tCredentials, bool reauthenticating)
        {
            try
            {
                if (!this.AreInputCredentialsValid(tCredentials))
                {
                    Events.InputCredentialsNotValid(tCredentials.Identity);
                    return (false, false);
                }

                bool syncServiceIdentity = this.syncServiceIdentityOnFailure && !reauthenticating;
                bool isAuthenticated = false;
                bool valueFound = false;

                if (tCredentials.AuthChain.HasValue)
                {
                    if (!AuthChainHelpers.TryParseAuthChain(tCredentials.AuthChain.OrDefault(), out string[] authChainIds))
                    {
                        Events.InputCredentialsNotValid(tCredentials.Identity);
                        return (false, false);
                    }

                    if (authChainIds.Length == 1)
                    {
                        // Preserve direct singleton device credentials and canonical first-hop HTTP
                        // $edgeHub scope requests (where the singleton names the caller's own device).
                        bool isDirectSingleton = string.Equals(authChainIds[0], tCredentials.Identity.Id, StringComparison.Ordinal)
                            || (tCredentials.Identity is IModuleIdentity edgeHubModule
                                && string.Equals(edgeHubModule.ModuleId, Constants.EdgeHubModuleId, StringComparison.Ordinal)
                                && string.Equals(authChainIds[0], edgeHubModule.DeviceId, StringComparison.Ordinal));
                        if (!isDirectSingleton)
                        {
                            Events.InputCredentialsNotValid(tCredentials.Identity);
                            return (false, false);
                        }

                        (isAuthenticated, valueFound) = await this.AuthenticateDirectAsync(tCredentials, syncServiceIdentity);
                        return (isAuthenticated, !valueFound);
                    }

                    if (AuthChainHelpers.IsSelfEdgeHubAuthChain(tCredentials.Identity.Id, authChainIds))
                    {
                        // Canonical self-$edgeHub chain proves the module directly, even when nesting is disabled.
                        (isAuthenticated, valueFound) = await this.AuthenticateDirectAsync(tCredentials, syncServiceIdentity);
                        return (isAuthenticated, !valueFound);
                    }

                    if (!this.nestedEdgeEnabled)
                    {
                        Events.InputCredentialsNotValid(tCredentials.Identity);
                        return (false, false);
                    }

                    string authTarget = authChainIds[0];
                    string actorDeviceId = authChainIds[authChainIds.Length - 1];
                    (isAuthenticated, valueFound) = await this.AuthenticateWithAuthChain(tCredentials, authTarget, actorDeviceId, syncServiceIdentity);

                    // Fallback is only allowed when authoritative ancestry was verified and only the
                    // actor's own service identity was absent from the local scope cache.
                    return (isAuthenticated, !valueFound);
                }

                // Default scenario where the credential is for the target identity
                (isAuthenticated, valueFound) = await this.AuthenticateDirectAsync(tCredentials, syncServiceIdentity);

                // In the return value, the first flag indicates if the authentication succeeded.
                // The second flag indicates whether the authenticator should fall back to the underlying authenticator. This is done if
                // the ServiceIdentity was not found (which means the device/module is not in scope).
                return (isAuthenticated, !valueFound);
            }
            catch (Exception e)
            {
                Events.ErrorAuthenticating(e, tCredentials, reauthenticating);
                return (false, !tCredentials.AuthChain.HasValue);
            }
        }

        async Task<(bool isAuthenticated, bool serviceIdentityFound)> AuthenticateDirectAsync(T tCredentials, bool syncServiceIdentity)
        {
            (bool isAuthenticated, bool valueFound) = await this.AuthenticateWithServiceIdentity(tCredentials, tCredentials.Identity.Id, syncServiceIdentity);

            if (!isAuthenticated && this.allowDeviceAuthForModule && tCredentials.Identity is IModuleIdentity moduleIdentity)
            {
                // The module could have used the Device key to sign its token
                Events.AuthenticatingWithDeviceIdentity(moduleIdentity);
                (isAuthenticated, valueFound) = await this.AuthenticateWithServiceIdentity(tCredentials, moduleIdentity.DeviceId, syncServiceIdentity);
            }

            return (isAuthenticated, valueFound);
        }

        async Task<(bool isAuthenticated, bool serviceIdentityFound)> AuthenticateWithAuthChain(T credentials, string authTarget, string actorDeviceId, bool syncServiceIdentity)
        {
            string actorEdgeHubId = actorDeviceId + $"/{Constants.EdgeHubModuleId}";
            if (!string.Equals(credentials.Identity.Id, actorEdgeHubId, StringComparison.Ordinal))
            {
                Events.UnauthorizedAuthChain(actorDeviceId, authTarget, credentials.AuthChain.OrDefault());
                return (false, true);
            }

            // For nested Edge, we need to check that we have
            // a valid authchain for the target identity
            Option<string> authChain = await this.deviceScopeIdentitiesCache.GetAuthChain(authTarget);
            if (!authChain.HasValue && syncServiceIdentity)
            {
                // The auth-target might be a new device that was recently added, and our
                // cache might not have it yet. Try refreshing the target identity to see
                // if we can get it from upstream.
                Events.NoAuthChainResyncing(authTarget, actorDeviceId);
                await this.deviceScopeIdentitiesCache.RefreshServiceIdentityOnBehalfOf(authTarget, actorDeviceId);
                authChain = await this.deviceScopeIdentitiesCache.GetAuthChain(authTarget);
            }

            if (!authChain.HasValue)
            {
                // Still don't have a valid auth-chain for the target, it must be
                // out of scope, so deny terminally without falling back to direct cloud auth.
                Events.NoAuthChain(authTarget);
                return (false, true);
            }

            // Check that the actor is strictly authorized as an ancestor of the target
            if (!AuthChainHelpers.ValidateDelegatedAuthChain(actorDeviceId, authTarget, authChain.OrDefault()))
            {
                // We found the target identity in our cache, but can't proceed with auth
                Events.UnauthorizedAuthChain(actorDeviceId, authTarget, authChain.OrDefault());
                return (false, true);
            }

            // Check credentials against the acting EdgeHub
            return await this.AuthenticateWithServiceIdentity(credentials, actorEdgeHubId, syncServiceIdentity);
        }

        async Task<(bool isAuthenticated, bool serviceIdentityFound)> AuthenticateWithServiceIdentity(T credentials, string serviceIdentityId, bool syncServiceIdentity)
        {
            Option<ServiceIdentity> serviceIdentity = await this.deviceScopeIdentitiesCache.GetServiceIdentity(serviceIdentityId);
            (bool isAuthenticated, bool serviceIdentityFound) = serviceIdentity.Map(s => (this.ValidateWithServiceIdentity(s, credentials), true)).GetOrElse((false, false));

            if (!isAuthenticated && (!serviceIdentityFound || syncServiceIdentity))
            {
                Events.ResyncingServiceIdentity(credentials.Identity, serviceIdentityId, serviceIdentityFound);
                await this.deviceScopeIdentitiesCache.RefreshServiceIdentity(serviceIdentityId);
                serviceIdentity = await this.deviceScopeIdentitiesCache.GetServiceIdentity(serviceIdentityId);

                if (!serviceIdentity.HasValue)
                {
                    // Identity still doesn't exist, this can happen if the identity
                    // is newly added and we couldn't refresh the individual identity
                    // because we don't know where it resides in the nested hierarchy.
                    // In this case our only recourse is to refresh the whole cache
                    // and hope the identity shows up.
                    this.deviceScopeIdentitiesCache.InitiateCacheRefresh();
                    await this.deviceScopeIdentitiesCache.WaitForCacheRefresh(TimeSpan.FromSeconds(100));
                    serviceIdentity = await this.deviceScopeIdentitiesCache.GetServiceIdentity(serviceIdentityId);
                }

                (isAuthenticated, serviceIdentityFound) = serviceIdentity.Map(s => (this.ValidateWithServiceIdentity(s, credentials), true)).GetOrElse((false, false));
            }

            return (isAuthenticated, serviceIdentityFound);
        }

        static class Events
        {
            const int IdStart = HubCoreEventIds.DeviceScopeAuthenticator;
            static readonly ILogger Log = Logger.Factory.CreateLogger<DeviceScopeAuthenticator<T>>();

            enum EventIds
            {
                ErrorAuthenticating = IdStart,
                ServiceIdentityNotFound,
                NoAuthChain,
                AuthenticatedInScope,
                InputCredentialsNotValid,
                ResyncingServiceIdentity,
                NoAuthChainResyncing,
                AuthenticatingWithDeviceIdentity
            }

            public static void ErrorAuthenticating(Exception exception, IClientCredentials credentials, bool reauthenticating)
            {
                string operation = reauthenticating ? "reauthenticating" : "authenticating";
                Log.LogWarning((int)EventIds.ErrorAuthenticating, exception, $"Error {operation} credentials for {credentials.Identity.Id}");
            }

            public static void ServiceIdentityNotFound(IIdentity identity)
            {
                Log.LogDebug((int)EventIds.ServiceIdentityNotFound, $"Service identity for {identity.Id} not found. Using underlying authenticator to authenticate");
            }

            public static void NoAuthChain(string id)
            {
                Log.LogDebug((int)EventIds.NoAuthChain, $"Could not get valid auth-chain for service identity {id}");
            }

            public static void UnauthorizedAuthChain(string actorId, string targetId, string authChain)
            {
                Log.LogDebug((int)EventIds.NoAuthChain, $"{actorId} not authorized to act OnBehalfOf {targetId}, auth-chain: {authChain}");
            }

            public static void AuthenticatedInScope(IIdentity identity, bool isAuthenticated)
            {
                string authenticated = isAuthenticated ? "authenticated" : "not authenticated";
                Log.LogInformation((int)EventIds.AuthenticatedInScope, $"Client {identity.Id} in device scope {authenticated} locally.");
            }

            public static void ReauthenticatedInScope(IIdentity identity, bool isAuthenticated)
            {
                string authenticated = isAuthenticated ? "reauthenticated" : "not reauthenticated";
                Log.LogDebug((int)EventIds.AuthenticatedInScope, $"Client {identity.Id} in device scope {authenticated} locally.");
            }

            public static void InputCredentialsNotValid(IIdentity identity)
            {
                Log.LogInformation((int)EventIds.InputCredentialsNotValid, $"Credentials for client {identity.Id} are not valid.");
            }

            public static void ResyncingServiceIdentity(IIdentity identity, string serviceIdentityId, bool identityFound)
            {
                Log.LogInformation((int)EventIds.ResyncingServiceIdentity, $"Unable to authenticate client {identity.Id} with cached service identity {serviceIdentityId} (Found: {identityFound}). Resyncing service identity...");
            }

            public static void NoAuthChainResyncing(string authTarget, string actorDevice)
            {
                Log.LogInformation((int)EventIds.NoAuthChainResyncing, $"No cached auth-chain when authenticating {actorDevice} OnBehalfOf {authTarget}. Resyncing service identity...");
            }

            public static void AuthenticatingWithDeviceIdentity(IModuleIdentity moduleIdentity)
            {
                Log.LogInformation((int)EventIds.AuthenticatingWithDeviceIdentity, $"Unable to authenticate client {moduleIdentity.Id} with module credentials. Attempting to authenticate using device {moduleIdentity.DeviceId} credentials.");
            }
        }
    }
}
