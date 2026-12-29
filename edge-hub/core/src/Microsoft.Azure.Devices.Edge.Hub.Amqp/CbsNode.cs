// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Amqp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Azure.Amqp;
    using Microsoft.Azure.Amqp.Framing;
    using Microsoft.Azure.Devices.Common;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Azure.Devices.Edge.Util.Concurrency;
    using Microsoft.Extensions.Logging;
    using CoreConstants = Microsoft.Azure.Devices.Edge.Hub.Core.Constants;

    /// <summary>
    /// This class is used to get tokens from the Client on the CBS link. It generates
    /// an identity from the received token and authenticates it.
    /// </summary>
    class CbsNode : ICbsNode, IAmqpAuthenticator
    {
        static readonly List<UriPathTemplate> ResourceTemplates = new List<UriPathTemplate>
        {
            Templates.DeviceResourceTemplate,
            Templates.ModuleResourceTemplate
        };

        readonly object sendingLinkSyncLock = new object();
        readonly object receivingLinkSyncLock = new object();
        readonly AsyncLock identitySyncLock = new AsyncLock();
        readonly AsyncLock tokenPublishLock = new AsyncLock();
        readonly IClientCredentialsFactory clientCredentialsFactory;
        readonly IAuthenticator authenticator;
        readonly string iotHubHostName;
        readonly ICredentialsCache credentialsCache;
        readonly ConcurrentDictionary<string, ClientToken> clientTokens = new ConcurrentDictionary<string, ClientToken>();
        readonly ConcurrentDictionary<string, AuthenticatedBinding> authenticatedClients = new ConcurrentDictionary<string, AuthenticatedBinding>();
        readonly ConcurrentDictionary<string, string> lastPublishedTokens = new ConcurrentDictionary<string, string>();
        bool disposed;

        ISendingAmqpLink sendingLink;
        IReceivingAmqpLink receivingLink;
        int deliveryCount;

        public CbsNode(IClientCredentialsFactory identityFactory, string iotHubHostName, IAuthenticator authenticator, ICredentialsCache credentialsCache)
        {
            this.clientCredentialsFactory = identityFactory;
            this.iotHubHostName = iotHubHostName;
            this.authenticator = authenticator;
            this.credentialsCache = credentialsCache;
        }

        public void RegisterLink(IAmqpLink link)
        {
            if (link.IsReceiver)
            {
                lock (this.receivingLinkSyncLock)
                {
                    this.receivingLink = (EdgeReceivingAmqpLink)link;
                    this.receivingLink.RegisterMessageListener(this.OnMessageReceived);
                }
            }
            else
            {
                lock (this.sendingLinkSyncLock)
                {
                    this.sendingLink = (EdgeSendingAmqpLink)link;
                }
            }

            Events.LinkRegistered(link);
        }

        public async Task<bool> AuthenticateAsync(string id, Option<string> modelId, Option<string> authChain)
        {
            try
            {
                // Validate full target identity against any supplied auth-chain BEFORE token lookup or cache shortcuts.
                if (!AuthChainHelpers.TryValidateTargetAuthChain(id, authChain, out Option<string> actorDeviceId))
                {
                    return false;
                }

                // Lock the auth-state check and the auth call to avoid redundant calls into the authenticator.
                using (await this.identitySyncLock.LockAsync())
                {
                    if (!actorDeviceId.HasValue)
                    {
                        // Direct connection (omitted chain, matching singleton, or canonical self-$edgeHub).
                        if (this.clientTokens.TryGetValue(id, out ClientToken directToken))
                        {
                            return await this.AuthenticateCandidateAsync(id, directToken, modelId, Option.None<string>());
                        }

                        return false;
                    }

                    // Delegated multi-hop connection: when an actor EdgeHub token is staged, authenticate
                    // explicitly as delegated proof (never falling back from a failed actor proof).
                    // When only the target's own token is staged (direct client decorated with matching
                    // transport metadata), verify it strictly as independent direct proof without delegation metadata.
                    string actorId = $"{actorDeviceId.OrDefault()}/{CoreConstants.EdgeHubModuleId}";
                    if (this.clientTokens.TryGetValue(actorId, out ClientToken actorToken))
                    {
                        return await this.AuthenticateCandidateAsync(id, actorToken, modelId, authChain);
                    }

                    if (this.clientTokens.TryGetValue(id, out ClientToken targetToken))
                    {
                        return await this.AuthenticateCandidateAsync(id, targetToken, modelId, Option.None<string>());
                    }

                    return false;
                }
            }
            catch (Exception e)
            {
                Events.ErrorAuthenticatingIdentity(id, e);
                return false;
            }
        }

        public void Dispose()
        {
            this.Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!this.disposed)
            {
                this.disposed = true;
            }
        }

        internal static (string token, string audience) ValidateAndParseMessage(string iotHubHostName, AmqpMessage message)
        {
            string type = message.ApplicationProperties.Map[CbsConstants.PutToken.Type] as string;
            if (!CbsConstants.SupportedTokenTypes.Any(t => string.Equals(type, t, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Cbs message missing Type property");
            }

            if (string.IsNullOrEmpty(message.ApplicationProperties.Map[CbsConstants.PutToken.Audience] as string))
            {
                throw new InvalidOperationException("Cbs message missing audience property");
            }

            if (!(message.ApplicationProperties.Map[CbsConstants.Operation] is string operation)
                || !operation.Equals(CbsConstants.PutToken.OperationValue, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Cbs message missing operation value {CbsConstants.PutToken.OperationValue}");
            }

            string token = message.ValueBody.Value as string;
            if (string.IsNullOrEmpty(token))
            {
                throw new InvalidOperationException("Cbs message does not contain a valid token");
            }

            try
            {
                SharedAccessSignature sharedAccessSignature = SharedAccessSignature.Parse(iotHubHostName, token);
                return (token, sharedAccessSignature.Audience);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException("Cbs message does not contain a valid token", e);
            }
        }

        internal static (string deviceId, string moduleId) ParseIds(string audience)
        {
            string decodedAudience = WebUtility.UrlDecode(audience);
            string audienceUri = decodedAudience.StartsWith("amqps://", StringComparison.CurrentCultureIgnoreCase) ? decodedAudience : "amqps://" + decodedAudience;

            foreach (UriPathTemplate template in ResourceTemplates)
            {
                (bool success, IList<KeyValuePair<string, string>> boundVariables) = template.Match(new Uri(audienceUri));
                if (success)
                {
                    IDictionary<string, string> boundVariablesDictionary = boundVariables.ToDictionary();
                    string deviceId = boundVariablesDictionary[Templates.DeviceIdTemplateParameterName];
                    string moduleId = boundVariablesDictionary.ContainsKey(Templates.ModuleIdTemplateParameterName)
                        ? boundVariablesDictionary[Templates.ModuleIdTemplateParameterName]
                        : null;
                    return (deviceId, moduleId);
                }
            }

            throw new InvalidOperationException($"Matching template not found for audience {audienceUri}");
        }

        internal async Task<(AmqpResponseStatusCode, string)> UpdateCbsToken(AmqpMessage message)
        {
            ClientToken clientToken;

            try
            {
                clientToken = this.GetClientToken(message);
            }
            catch (Exception e) when (!ExceptionEx.IsFatal(e))
            {
                Events.ErrorGettingIdentity(e);
                return (AmqpResponseStatusCode.BadRequest, e.Message);
            }

            bool isNewClient = !this.clientTokens.ContainsKey(clientToken.Id);

            // Insert/update the staged tokens with the new value
            this.clientTokens[clientToken.Id] = clientToken;

            bool published = await this.PublishLatestTokenIfProvenAsync(clientToken.Id);
            if (!published && !isNewClient)
            {
                Events.CbsTokenNotUpdated(clientToken.Id);
            }

            return (AmqpResponseStatusCode.OK, AmqpResponseStatusCode.OK.ToString());
        }

        async Task<bool> AuthenticateCandidateAsync(string targetId, ClientToken clientToken, Option<string> modelId, Option<string> effectiveAuthChain)
        {
            var requestedBinding = new AuthenticatedBinding(clientToken.Id, effectiveAuthChain, clientToken.Token);
            if (this.authenticatedClients.TryGetValue(targetId, out AuthenticatedBinding existingBinding)
                && existingBinding.Equals(requestedBinding))
            {
                // We've already authenticated this exact (target, token-owner, auth-chain, token) binding.
                return true;
            }

            IClientCredentials clientCredentials = this.clientCredentialsFactory.GetWithSasToken(
                clientToken.DeviceId,
                clientToken.ModuleId.OrDefault(),
                string.Empty,
                clientToken.Token,
                true,
                modelId,
                effectiveAuthChain);

            if (await this.authenticator.AuthenticateAsync(clientCredentials))
            {
                this.authenticatedClients[targetId] = requestedBinding;
                this.lastPublishedTokens[clientToken.Id] = clientToken.Token;

                // If a newer renewal arrived via UpdateCbsToken while initial proof was in flight, publish it now.
                await this.PublishLatestTokenIfProvenAsync(clientToken.Id);
                return true;
            }

            return false;
        }

        async Task<bool> PublishLatestTokenIfProvenAsync(string tokenOwnerId)
        {
            using (await this.tokenPublishLock.LockAsync())
            {
                if (!this.IsProvenTokenOwner(tokenOwnerId)
                    || !this.clientTokens.TryGetValue(tokenOwnerId, out ClientToken latestToken))
                {
                    return false;
                }

                if (this.lastPublishedTokens.TryGetValue(tokenOwnerId, out string lastPublishedToken)
                    && string.Equals(lastPublishedToken, latestToken.Token, StringComparison.Ordinal))
                {
                    return true;
                }

                IClientCredentials clientCredentials = this.clientCredentialsFactory.GetWithSasToken(
                    latestToken.DeviceId,
                    latestToken.ModuleId.OrDefault(),
                    string.Empty,
                    latestToken.Token,
                    true,
                    Option.None<string>(),
                    Option.None<string>());

                // CBS renewals are staged without re-running full signature verification on the wire;
                // mark them unverified so TokenCacheAuthenticator does not treat them as pre-validated offline proof.
                IClientCredentials renewalCredentials = clientCredentials is TokenCredentials tc
                    ? new TokenCredentials(tc.Identity, tc.Token, tc.ProductInfo, tc.ModelId, tc.AuthChain, tc.IsUpdatable, false)
                    : clientCredentials;

                await this.credentialsCache.Add(renewalCredentials);
                this.lastPublishedTokens[tokenOwnerId] = latestToken.Token;
                Events.CbsTokenUpdated(tokenOwnerId);
                return true;
            }
        }

        bool IsProvenTokenOwner(string tokenOwnerId) =>
            this.authenticatedClients.Values.Any(b => string.Equals(b.TokenOwnerId, tokenOwnerId, StringComparison.Ordinal));

        internal ClientToken GetClientToken(AmqpMessage message)
        {
            (string token, string audience) = ValidateAndParseMessage(this.iotHubHostName, message);
            (string deviceId, string moduleId) = ParseIds(audience);
            return new ClientToken(deviceId, Option.Maybe(moduleId), token);
        }

        internal ArraySegment<byte> GetDeliveryTag()
        {
            int deliveryId = Interlocked.Increment(ref this.deliveryCount);
            return new ArraySegment<byte>(BitConverter.GetBytes(deliveryId));
        }

        static AmqpMessage GetAmqpResponse(AmqpMessage requestMessage, AmqpResponseStatusCode statusCode, string statusDescription)
        {
            AmqpMessage response = AmqpMessage.Create();
            response.Properties.CorrelationId = requestMessage.Properties.MessageId;
            response.ApplicationProperties = new ApplicationProperties();
            response.ApplicationProperties.Map[CbsConstants.PutToken.StatusCode] = (int)statusCode;
            response.ApplicationProperties.Map[CbsConstants.PutToken.StatusDescription] = statusDescription;
            return response;
        }

        async void OnMessageReceived(AmqpMessage message)
        {
            Events.NewTokenReceived();
            try
            {
                await this.HandleTokenUpdate(message);
            }
            catch (Exception ex)
            {
                Events.ErrorHandlingTokenUpdate(ex);
            }
        }

        async Task HandleTokenUpdate(AmqpMessage message)
        {
            try
            {
                this.receivingLink.DisposeMessage(message, AmqpConstants.AcceptedOutcome, true, message.Batchable);
                (AmqpResponseStatusCode statusCode, string description) = await this.UpdateCbsToken(message);
                await this.SendResponseAsync(message, statusCode, description);
            }
            catch (Exception e)
            {
                await this.SendResponseAsync(message, AmqpResponseStatusCode.InternalServerError, e.Message);
                Events.ErrorUpdatingToken(e);
            }
        }

        Task SendResponseAsync(AmqpMessage requestMessage, AmqpResponseStatusCode statusCode, string statusDescription)
        {
            try
            {
                AmqpMessage response = GetAmqpResponse(requestMessage, statusCode, statusDescription);
                return this.sendingLink?.SendMessageAsync(response, this.GetDeliveryTag(), AmqpConstants.NullBinary, AmqpConstants.DefaultTimeout) ?? Task.CompletedTask;
            }
            catch (Exception e)
            {
                Events.ErrorSendingResponse(e);
                return Task.CompletedTask;
            }
        }

        internal class ClientToken
        {
            public ClientToken(string deviceId, Option<string> moduleId, string token)
            {
                this.DeviceId = deviceId;
                this.ModuleId = moduleId;
                this.Token = token;
            }

            public string Id => this.ModuleId.Map(m => $"{this.DeviceId}/{m}").GetOrElse(this.DeviceId);

            public string DeviceId { get; }

            public Option<string> ModuleId { get; }

            public string Token { get; }
        }

        sealed class AuthenticatedBinding : IEquatable<AuthenticatedBinding>
        {
            public AuthenticatedBinding(string tokenOwnerId, Option<string> authChain, string token)
            {
                this.TokenOwnerId = Preconditions.CheckNonWhiteSpace(tokenOwnerId, nameof(tokenOwnerId));
                this.AuthChain = authChain;
                this.Token = Preconditions.CheckNonWhiteSpace(token, nameof(token));
            }

            public string TokenOwnerId { get; }

            public Option<string> AuthChain { get; }

            public string Token { get; }

            public bool Equals(AuthenticatedBinding other)
            {
                if (other == null)
                {
                    return false;
                }

                return string.Equals(this.TokenOwnerId, other.TokenOwnerId, StringComparison.Ordinal)
                    && string.Equals(this.Token, other.Token, StringComparison.Ordinal)
                    && this.AuthChain.HasValue == other.AuthChain.HasValue
                    && (!this.AuthChain.HasValue || string.Equals(this.AuthChain.OrDefault(), other.AuthChain.OrDefault(), StringComparison.Ordinal));
            }

            public override bool Equals(object obj) => this.Equals(obj as AuthenticatedBinding);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = StringComparer.Ordinal.GetHashCode(this.TokenOwnerId);
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(this.Token);
                    if (this.AuthChain.HasValue)
                    {
                        hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(this.AuthChain.OrDefault());
                    }

                    return hash;
                }
            }
        }

        static class Events
        {
            const int IdStart = AmqpEventIds.CbsNode;
            static readonly ILogger Log = Logger.Factory.CreateLogger<CbsNode>();

            enum EventIds
            {
                LinkRegistered = IdStart,
                TokenReceived,
                ErrorUpdatingToken,
                ErrorGettingIdentity,
                TokenUpdated,
                ErrorSendingResponse,
                ErrorHandlingTokenUpdate,
                CbsTokenNotUpdated
            }

            public static void LinkRegistered(IAmqpLink link)
            {
                Log.LogDebug((int)EventIds.LinkRegistered, "Cbs {0} link registered".FormatInvariant(link.IsReceiver ? "receiver" : "sender"));
            }

            public static void NewTokenReceived()
            {
                Log.LogInformation((int)EventIds.TokenReceived, "New token received on the Cbs link");
            }

            public static void ErrorUpdatingToken(Exception exception)
            {
                Log.LogWarning((int)EventIds.ErrorUpdatingToken, exception, "Error updating token received on the Cbs link");
            }

            public static void ErrorGettingIdentity(Exception exception)
            {
                Log.LogWarning((int)EventIds.ErrorGettingIdentity, exception, "Error getting identity from the token received on the Cbs link");
            }

            public static void ErrorAuthenticatingIdentity(string id, Exception e)
            {
                Log.LogWarning((int)EventIds.ErrorGettingIdentity, e, $"Error authenticating token received on the Cbs link for {id}");
            }

            public static void CbsTokenUpdated(string id)
            {
                Log.LogInformation((int)EventIds.TokenUpdated, $"Token updated for {id}");
            }

            public static void ErrorSendingResponse(Exception exception)
            {
                Log.LogWarning((int)EventIds.ErrorSendingResponse, exception, "Error sending response message");
            }

            public static void ErrorHandlingTokenUpdate(Exception exception)
            {
                Log.LogWarning((int)EventIds.ErrorHandlingTokenUpdate, exception, "Error handling token update");
            }

            public static void CbsTokenNotUpdated(string id)
            {
                Log.LogDebug((int)EventIds.CbsTokenNotUpdated, $"Got a new token for an unauthenticated identity {id}, not updating credentials cache");
            }
        }
    }
}
