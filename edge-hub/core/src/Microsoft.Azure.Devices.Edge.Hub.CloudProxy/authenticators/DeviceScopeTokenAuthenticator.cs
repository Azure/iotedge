// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.CloudProxy.Authenticators
{
    using System;
    using System.Net;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Device;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity.Service;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Extensions.Logging;

    public class DeviceScopeTokenAuthenticator : DeviceScopeAuthenticator<ITokenCredentials>
    {
        readonly string iothubHostName;
        readonly string edgeHubHostName;

        public DeviceScopeTokenAuthenticator(
            IDeviceScopeIdentitiesCache deviceScopeIdentitiesCache,
            string iothubHostName,
            string edgeHubHostName,
            IAuthenticator underlyingAuthenticator,
            bool allowDeviceAuthForModule,
            bool syncServiceIdentityOnFailure,
            bool nestedEdgeEnabled = true)
            : base(deviceScopeIdentitiesCache, underlyingAuthenticator, allowDeviceAuthForModule, syncServiceIdentityOnFailure, nestedEdgeEnabled)
        {
            this.iothubHostName = Preconditions.CheckNonWhiteSpace(iothubHostName, nameof(iothubHostName));
            this.edgeHubHostName = Preconditions.CheckNotNull(edgeHubHostName, nameof(edgeHubHostName));
        }

        protected override bool AreInputCredentialsValid(ITokenCredentials credentials)
        {
            if (!this.TryGetSharedAccessSignature(credentials.Token, credentials.Identity, out SharedAccessSignature sharedAccessSignature))
            {
                return false;
            }

            // Delegated auth-chains must always present a canonical $edgeHub module SAS audience
            // (never a bare gateway device token), including before any fallback to TokenCacheAuthenticator.
            if (credentials.AuthChain.HasValue
                && AuthChainHelpers.TryParseAuthChain(credentials.AuthChain.OrDefault(), out string[] authChainIds)
                && authChainIds.Length >= 2
                && !AuthChainHelpers.IsSelfEdgeHubAuthChain(credentials.Identity.Id, authChainIds))
            {
                string actorEdgeHubId = $"{authChainIds[authChainIds.Length - 1]}/{Constants.EdgeHubModuleId}";
                if (!string.Equals(credentials.Identity.Id, actorEdgeHubId, StringComparison.Ordinal)
                    || !this.ValidateAudience(sharedAccessSignature.Audience, credentials.Identity, true))
                {
                    return false;
                }
            }

            return true;
        }

        protected override bool ValidateWithServiceIdentity(ServiceIdentity serviceIdentity, ITokenCredentials credentials)
        {
            if (!this.TryGetSharedAccessSignature(credentials.Token, credentials.Identity, out SharedAccessSignature sharedAccessSignature))
            {
                return false;
            }

            bool isDelegated = credentials.AuthChain.Exists(
                ac => AuthChainHelpers.TryParseAuthChain(ac, out string[] ids)
                    && ids.Length >= 2
                    && !AuthChainHelpers.IsSelfEdgeHubAuthChain(credentials.Identity.Id, ids));

            if (!IsServiceIdentityAuthorizedForCredential(serviceIdentity, credentials.Identity, isDelegated))
            {
                Events.IdMismatch(serviceIdentity.Id, credentials.Identity, credentials.Identity.Id);
                return false;
            }

            return this.ValidateCredentials(sharedAccessSignature, serviceIdentity, credentials.Identity, isDelegated);
        }

        internal static bool TryValidateDirectAudience(string audience, IIdentity identity, string iotHubHostName, string edgeHubHostName)
        {
            if (!TryParseAudience(audience, out string hostName, out string deviceId, out Option<string> moduleId))
            {
                return false;
            }

            if (!ValidateAudienceIdsInternal(deviceId, moduleId, identity, false))
            {
                return false;
            }

            return !string.IsNullOrWhiteSpace(hostName)
                && (string.Equals(iotHubHostName, hostName, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(edgeHubHostName) && string.Equals(edgeHubHostName, hostName, StringComparison.OrdinalIgnoreCase)));
        }

        internal (string hostName, string deviceId, Option<string> moduleId) ParseAudience(string audience)
        {
            Preconditions.CheckNonWhiteSpace(audience, nameof(audience));

            if (!TryParseAudience(audience, out string hostName, out string deviceId, out Option<string> moduleId))
            {
                throw new ArgumentException($"Invalid audience: {audience}");
            }

            return (hostName, deviceId, moduleId);
        }

        internal bool ValidateAudienceIds(string audienceDeviceId, Option<string> audienceModuleId, IIdentity identity) =>
            this.ValidateAudienceIds(audienceDeviceId, audienceModuleId, identity, false);

        internal bool ValidateAudience(string audience, IIdentity identity) =>
            this.ValidateAudience(audience, identity, false);

        static bool TryParseAudience(string audience, out string hostName, out string deviceId, out Option<string> moduleId)
        {
            hostName = string.Empty;
            deviceId = string.Empty;
            moduleId = Option.None<string>();

            if (string.IsNullOrWhiteSpace(audience))
            {
                return false;
            }

            string decodedAudience = WebUtility.UrlDecode(audience.Trim());

            // The audience must be in one of the canonical IoT Hub resource URI formats:
            // {HostName}/devices/{deviceId}/modules/{moduleId}
            // {HostName}/devices/{deviceId}
            string[] parts = decodedAudience.Split('/');
            if (parts.Length == 3 && string.Equals(parts[1], "devices", StringComparison.OrdinalIgnoreCase))
            {
                hostName = parts[0];
                deviceId = WebUtility.UrlDecode(parts[2]);
                return !string.IsNullOrWhiteSpace(hostName) && !string.IsNullOrWhiteSpace(deviceId);
            }
            else if (parts.Length == 5
                && string.Equals(parts[1], "devices", StringComparison.OrdinalIgnoreCase)
                && string.Equals(parts[3], "modules", StringComparison.OrdinalIgnoreCase))
            {
                hostName = parts[0];
                deviceId = WebUtility.UrlDecode(parts[2]);
                string parsedModuleId = WebUtility.UrlDecode(parts[4]);
                if (string.IsNullOrWhiteSpace(hostName) || string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(parsedModuleId))
                {
                    return false;
                }

                moduleId = Option.Some(parsedModuleId);
                return true;
            }

            return false;
        }

        static bool IsServiceIdentityAuthorizedForCredential(ServiceIdentity serviceIdentity, IIdentity credentialIdentity, bool isDelegated)
        {
            if (string.Equals(serviceIdentity.Id, credentialIdentity.Id, StringComparison.Ordinal))
            {
                return true;
            }

            // Direct module authentication may use its own host device key when allowDeviceAuthForModule is enabled.
            return !isDelegated
                && credentialIdentity is IModuleIdentity moduleIdentity
                && !serviceIdentity.IsModule
                && string.Equals(serviceIdentity.DeviceId, moduleIdentity.DeviceId, StringComparison.Ordinal);
        }

        static bool ValidateAudienceIdsInternal(string audienceDeviceId, Option<string> audienceModuleId, IIdentity identity, bool requireModuleAudience)
        {
            if (identity == null)
            {
                return false;
            }

            if (requireModuleAudience && !audienceModuleId.HasValue)
            {
                return false;
            }

            if (!audienceModuleId.HasValue)
            {
                if (identity is IDeviceIdentity deviceIdentity)
                {
                    return string.Equals(deviceIdentity.DeviceId, audienceDeviceId, StringComparison.OrdinalIgnoreCase);
                }

                if (identity is IModuleIdentity moduleIdentity)
                {
                    return string.Equals(moduleIdentity.DeviceId, audienceDeviceId, StringComparison.OrdinalIgnoreCase);
                }

                return string.Equals(identity.Id, audienceDeviceId, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                string moduleId = audienceModuleId.Expect(() => new InvalidOperationException());
                if (identity is IModuleIdentity moduleIdentity)
                {
                    return string.Equals(moduleIdentity.DeviceId, audienceDeviceId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(moduleIdentity.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase);
                }

                if (identity is IDeviceIdentity)
                {
                    return false;
                }

                return string.Equals(identity.Id, $"{audienceDeviceId}/{moduleId}", StringComparison.OrdinalIgnoreCase);
            }
        }

        bool ValidateAudienceIds(string audienceDeviceId, Option<string> audienceModuleId, IIdentity identity, bool requireModuleAudience)
        {
            string audienceId = audienceModuleId.Map(m => $"{audienceDeviceId}/{m}").GetOrElse(audienceDeviceId);

            if (requireModuleAudience && !audienceModuleId.HasValue)
            {
                Events.InvalidAudience(audienceId, identity);
                return false;
            }

            // Token is for a device
            // According to https://docs.microsoft.com/en-us/azure/iot-hub/iot-hub-devguide-security#security-token-structure
            // URL-encoded-resourceURI should be in lowercase.
            if (!audienceModuleId.HasValue)
            {
                if (identity is IDeviceIdentity deviceIdentity && !string.Equals(deviceIdentity.DeviceId, audienceDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    Events.IdMismatch(audienceId, identity, deviceIdentity.DeviceId);
                    return false;
                }
                else if (identity is IModuleIdentity moduleIdentity && !string.Equals(moduleIdentity.DeviceId, audienceDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    Events.IdMismatch(audienceId, identity, moduleIdentity.DeviceId);
                    return false;
                }
                else if (!(identity is IDeviceIdentity) && !(identity is IModuleIdentity) && !string.Equals(identity.Id, audienceDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    Events.IdMismatch(audienceId, identity, identity.Id);
                    return false;
                }
            }
            else
            {
                // Token is for a module
                string moduleId = audienceModuleId.Expect(() => new InvalidOperationException());

                if (identity is IModuleIdentity moduleIdentity)
                {
                    if (!string.Equals(moduleIdentity.DeviceId, audienceDeviceId, StringComparison.OrdinalIgnoreCase))
                    {
                        Events.IdMismatch(audienceId, identity, moduleIdentity.DeviceId);
                        return false;
                    }
                    else if (!string.Equals(moduleIdentity.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase))
                    {
                        Events.IdMismatch(audienceId, identity, moduleIdentity.ModuleId);
                        return false;
                    }
                }
                else if (identity is IDeviceIdentity || !string.Equals(identity.Id, audienceId, StringComparison.OrdinalIgnoreCase))
                {
                    Events.InvalidAudience(audienceId, identity);
                    return false;
                }
            }

            return true;
        }

        bool ValidateAudience(string audience, IIdentity identity, bool requireModuleAudience)
        {
            string hostName;
            string deviceId;
            Option<string> moduleId;

            try
            {
                (hostName, deviceId, moduleId) = this.ParseAudience(audience);
            }
            catch
            {
                Events.InvalidAudience(audience, identity);
                return false;
            }

            // We need to check the audience against the target identity
            if (!this.ValidateAudienceIds(deviceId, moduleId, identity, requireModuleAudience))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(hostName) ||
                !(string.Equals(this.iothubHostName, hostName, StringComparison.OrdinalIgnoreCase) || string.Equals(this.edgeHubHostName, hostName, StringComparison.OrdinalIgnoreCase)))
            {
                Events.InvalidHostName(identity.Id, hostName, this.iothubHostName, this.edgeHubHostName);
                return false;
            }

            return true;
        }

        bool TryGetSharedAccessSignature(string token, IIdentity identity, out SharedAccessSignature sharedAccessSignature)
        {
            try
            {
                sharedAccessSignature = SharedAccessSignature.Parse(this.iothubHostName, token);
                return true;
            }
            catch (Exception e)
            {
                Events.ErrorParsingToken(identity, e);
                sharedAccessSignature = null;
                return false;
            }
        }

        bool ValidateCredentials(SharedAccessSignature sharedAccessSignature, ServiceIdentity serviceIdentity, IIdentity identity, bool requireModuleAudience) =>
            this.ValidateTokenWithSecurityIdentity(sharedAccessSignature, serviceIdentity) &&
            this.ValidateAudience(sharedAccessSignature.Audience, identity, requireModuleAudience) &&
            this.ValidateExpiry(sharedAccessSignature, identity);

        bool ValidateExpiry(SharedAccessSignature sharedAccessSignature, IIdentity identity)
        {
            if (sharedAccessSignature.IsExpired())
            {
                Events.TokenExpired(identity);
                return false;
            }

            return true;
        }

        bool ValidateTokenWithSecurityIdentity(SharedAccessSignature sharedAccessSignature, ServiceIdentity serviceIdentity)
        {
            if (serviceIdentity.Authentication.Type != ServiceAuthenticationType.SymmetricKey)
            {
                Events.InvalidServiceIdentityType(serviceIdentity);
                return false;
            }

            if (serviceIdentity.Status != ServiceIdentityStatus.Enabled)
            {
                Events.ServiceIdentityNotEnabled(serviceIdentity);
                return false;
            }

            return serviceIdentity.Authentication.SymmetricKey.Map(
                    s =>
                    {
                        var rule = new SharedAccessSignatureAuthorizationRule
                        {
                            PrimaryKey = s.PrimaryKey,
                            SecondaryKey = s.SecondaryKey
                        };

                        try
                        {
                            sharedAccessSignature.Authenticate(rule);
                            return true;
                        }
                        catch (UnauthorizedAccessException e)
                        {
                            Events.KeysMismatch(serviceIdentity.Id, e);
                            return false;
                        }
                    })
                .GetOrElse(() => throw new InvalidOperationException($"Unable to validate token because the service identity has empty symmetric keys"));
        }

        static class Events
        {
            const int IdStart = CloudProxyEventIds.TokenCredentialsAuthenticator;
            static readonly ILogger Log = Logger.Factory.CreateLogger<DeviceScopeTokenAuthenticator>();

            enum EventIds
            {
                InvalidHostName = IdStart,
                InvalidAudience,
                IdMismatch,
                KeysMismatch,
                InvalidServiceIdentityType,
                ServiceIdentityNotEnabled,
                TokenExpired,
                ErrorParsingToken
            }

            public static void InvalidHostName(string id, string hostName, string iotHubHostName, string edgeHubHostName)
            {
                Log.LogWarning((int)EventIds.InvalidHostName, $"Error authenticating token for {id} because the audience hostname {hostName} does not match IoTHub hostname {iotHubHostName} or the EdgeHub hostname {edgeHubHostName}.");
            }

            public static void InvalidAudience(string audience, IIdentity identity)
            {
                Log.LogWarning((int)EventIds.InvalidAudience, $"Error authenticating token for {identity.Id} because the audience {audience} is invalid.");
            }

            public static void IdMismatch(string audienceId, IIdentity identity, string deviceId)
            {
                Log.LogWarning((int)EventIds.IdMismatch, $"Error authenticating token for {identity.Id} because the deviceId {deviceId} in the identity does not match the audienceId {audienceId}.");
            }

            public static void KeysMismatch(string id, Exception exception)
            {
                Log.LogWarning((int)EventIds.KeysMismatch, $"Error authenticating token for {id} because the token did not match the primary or the secondary key. Error - {exception.Message}");
            }

            public static void InvalidServiceIdentityType(ServiceIdentity serviceIdentity)
            {
                Log.LogWarning((int)EventIds.InvalidServiceIdentityType, $"Error authenticating token for {serviceIdentity.Id} because the service identity authentication type is unexpected - {serviceIdentity.Authentication.Type}");
            }

            public static void ServiceIdentityNotEnabled(ServiceIdentity serviceIdentity)
            {
                Log.LogWarning((int)EventIds.ServiceIdentityNotEnabled, $"Error authenticating token for {serviceIdentity.Id} because the service identity is not enabled");
            }

            public static void TokenExpired(IIdentity identity)
            {
                Log.LogWarning((int)EventIds.TokenExpired, $"Error authenticating token for {identity.Id} because the token has expired.");
            }

            public static void ErrorParsingToken(IIdentity identity, Exception exception)
            {
                Log.LogInformation((int)EventIds.ErrorParsingToken, $"Error authenticating token for {identity.Id} because the token is expired or could not be parsed");
                Log.LogDebug((int)EventIds.ErrorParsingToken, exception, $"Error parsing token for {identity.Id}");
            }
        }
    }
}
