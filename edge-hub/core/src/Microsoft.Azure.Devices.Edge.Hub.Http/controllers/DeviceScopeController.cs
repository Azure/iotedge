// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Http.Controllers
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Text;
    using System.Threading.Tasks;
    using Microsoft.AspNetCore.Mvc;
    using Microsoft.Azure.Devices.Common;
    using Microsoft.Azure.Devices.Edge.Hub.CloudProxy;
    using Microsoft.Azure.Devices.Edge.Hub.Core;
    using Microsoft.Azure.Devices.Edge.Hub.Core.Identity.Service;
    using Microsoft.Azure.Devices.Edge.Util;
    using Microsoft.Extensions.Logging;
    using Newtonsoft.Json;

    public class DeviceScopeController : Controller
    {
        static readonly string SupportedContentType = "application/json; charset=utf-8";

        readonly Task<IEdgeHub> edgeHubGetter;
        readonly Task<IHttpRequestAuthenticator> authenticatorGetter;

        public DeviceScopeController(Task<IEdgeHub> edgeHub, Task<IHttpRequestAuthenticator> authenticator)
        {
            this.edgeHubGetter = Preconditions.CheckNotNull(edgeHub, nameof(edgeHub));
            this.authenticatorGetter = Preconditions.CheckNotNull(authenticator, nameof(authenticator));
        }

        [HttpPost]
        [Route("devices/{actorDeviceId}/modules/{actorModuleId}/devicesAndModulesInTargetDeviceScope")]
        public async Task GetDevicesAndModulesInTargetDeviceScopeAsync([FromRoute] string actorDeviceId, [FromRoute] string actorModuleId, [FromBody] NestedScopeRequest request)
        {
            actorDeviceId = WebUtility.UrlDecode(Preconditions.CheckNonWhiteSpace(actorDeviceId, nameof(actorDeviceId)));
            actorModuleId = WebUtility.UrlDecode(Preconditions.CheckNonWhiteSpace(actorModuleId, nameof(actorModuleId)));

            IEdgeHub edgeHub = await this.edgeHubGetter;
            IDeviceScopeIdentitiesCache identitiesCache = edgeHub.GetDeviceScopeIdentitiesCache();
            (string _, EdgeHubScopeResult error) = await this.AuthenticateOnBehalfOfAsync(actorDeviceId, actorModuleId, request?.AuthChain, edgeHub.GetEdgeDeviceId(), identitiesCache);
            EdgeHubScopeResult result = error ?? await HandleDevicesAndModulesInTargetDeviceScopeAsync(actorDeviceId, actorModuleId, request, identitiesCache);
            await this.SendResponse(result.Status, JsonConvert.SerializeObject(result));
        }

        [HttpPost]
        [Route("devices/{actorDeviceId}/modules/{actorModuleId}/getDeviceAndModuleOnBehalfOf")]
        public async Task GetDeviceAndModuleOnBehalfOfAsync([FromRoute] string actorDeviceId, [FromRoute] string actorModuleId, [FromBody] IdentityOnBehalfOfRequest request)
        {
            actorDeviceId = WebUtility.UrlDecode(Preconditions.CheckNonWhiteSpace(actorDeviceId, nameof(actorDeviceId)));
            actorModuleId = WebUtility.UrlDecode(Preconditions.CheckNonWhiteSpace(actorModuleId, nameof(actorModuleId)));

            IEdgeHub edgeHub = await this.edgeHubGetter;
            IDeviceScopeIdentitiesCache identitiesCache = edgeHub.GetDeviceScopeIdentitiesCache();
            (string originatingEdgeDevice, EdgeHubScopeResult error) = await this.AuthenticateOnBehalfOfAsync(actorDeviceId, actorModuleId, request?.AuthChain, edgeHub.GetEdgeDeviceId(), identitiesCache);
            EdgeHubScopeResult result = error ?? await HandleGetDeviceAndModuleOnBehalfOfAsync(actorDeviceId, actorModuleId, originatingEdgeDevice, request, identitiesCache);
            await this.SendResponse(result.Status, JsonConvert.SerializeObject(result));
        }

        internal static async Task<EdgeHubScopeResult> HandleDevicesAndModulesInTargetDeviceScopeAsync(string actorDeviceId, string actorModuleId, NestedScopeRequest request, IDeviceScopeIdentitiesCache identitiesCache)
        {
            Events.ReceivedScopeRequest(actorDeviceId, actorModuleId, request);

            if (!AuthChainHelpers.TryGetTargetDeviceId(request.AuthChain, out string targetDeviceId))
            {
                return new EdgeHubScopeResultError(HttpStatusCode.BadRequest, Events.InvalidRequestAuthchain(request.AuthChain));
            }

            // Get the children of the target device and the target device itself;
            Option<string> authChainToTarget = await identitiesCache.GetAuthChain(targetDeviceId);
            (bool validationResult, string errorMsg) = ValidateAuthChainForRequestor(actorDeviceId, targetDeviceId, authChainToTarget);
            if (!validationResult)
            {
                return new EdgeHubScopeResultError(HttpStatusCode.Unauthorized, errorMsg);
            }

            IList<ServiceIdentity> identities = await identitiesCache.GetDevicesAndModulesInTargetScopeAsync(targetDeviceId);
            Option<ServiceIdentity> targetDevice = await identitiesCache.GetServiceIdentity(targetDeviceId);
            targetDevice.ForEach(d => identities.Add(d));

            // Construct the result from the identities
            Events.SendingScopeResult(targetDeviceId, identities);
            return MakeResultFromIdentities(identities);
        }

        internal static (bool result, string errorMsg) ValidateAuthChainForRequestor(string actorDeviceId, string targetDeviceId, Option<string> authChain) =>
            authChain.Match(
                ac =>
                {
                    if (!AuthChainHelpers.ValidateAuthChain(actorDeviceId, targetDeviceId, ac))
                    {
                        return (false, $"Invalid request as auth chain ({ac}) to {targetDeviceId} does not contain {actorDeviceId}");
                    }

                    return (true, string.Empty);
                },
                () =>
                {
                    Events.AuthChainToTargetNotFound(actorDeviceId, targetDeviceId);
                    return (false, $"Auth chain to target device {targetDeviceId} not found");
                });

        internal static async Task<EdgeHubScopeResult> HandleGetDeviceAndModuleOnBehalfOfAsync(string actorDeviceId, string actorModuleId, string originatingEdgeDevice, IdentityOnBehalfOfRequest request, IDeviceScopeIdentitiesCache identitiesCache)
        {
            Events.ReceivedIdentityOnBehalfOfRequest(actorDeviceId, actorModuleId, request);
            Preconditions.CheckNonWhiteSpace(request.TargetDeviceId, nameof(request.TargetDeviceId));

            bool isModule = false;
            string targetId = request.TargetDeviceId;
            if (!string.IsNullOrWhiteSpace(request.TargetModuleId))
            {
                isModule = true;
                targetId += "/" + request.TargetModuleId;
            }

            // This is invoked for refreshing an identity on-demand, so the
            // lookup is forwarded upstream before the cached chain is used.
            Option<string> authChainToTarget = await GetAuthChainInScopeAsync(targetId, originatingEdgeDevice, identitiesCache, true);

            // Check the actor in the same chain, in case the hierarchy changed
            // after the originating device was authorized.
            Option<ServiceIdentity> targetIdentity = authChainToTarget.Exists(ac => IsInScope(ac, targetId, originatingEdgeDevice, actorDeviceId))
                ? await identitiesCache.GetServiceIdentity(targetId)
                : Option.None<ServiceIdentity>();

            return await targetIdentity.Match(
                async ti =>
                {
                    var identityList = new List<ServiceIdentity>();
                    identityList.Add(ti);

                    // If the target is a module, we also need to
                    // include the parent device as well to match
                    // IoT Hub API behavior
                    if (isModule)
                    {
                        Option<ServiceIdentity> device = await identitiesCache.GetServiceIdentity(request.TargetDeviceId);
                        device.ForEach(i => identityList.Add(i));
                    }

                    Events.SendingScopeResult(targetId, identityList);
                    return MakeResultFromIdentities(identityList);
                },
                () =>
                {
                    Events.TargetNotChild(originatingEdgeDevice, targetId);
                    return Task.FromResult(new EdgeHubScopeResultError(HttpStatusCode.Unauthorized, Events.UnauthorizedActor(actorDeviceId, actorModuleId, targetId)) as EdgeHubScopeResult);
                });
        }

        // Returns the cached auth chain of an identity if it is in the scope of
        // the given Edge device. An identity cached outside that scope is first
        // refreshed where the hierarchy currently places it: refreshing it on
        // behalf of the requested scope would turn the upstream denial into a
        // removal of an identity that is still valid elsewhere.
        static async Task<Option<string>> GetAuthChainInScopeAsync(string id, string scopeDeviceId, IDeviceScopeIdentitiesCache identitiesCache, bool isLookupTarget)
        {
            Option<string> authChain = await identitiesCache.GetAuthChain(id);
            bool isCachedOutOfScope = authChain.Exists(ac => !IsInScope(ac, id, scopeDeviceId, scopeDeviceId));
            if (isCachedOutOfScope)
            {
                Option<string> currentEdgeParent = await GetEdgeParentAsync(authChain.OrDefault(), identitiesCache);
                if (!currentEdgeParent.HasValue)
                {
                    return Option.None<string>();
                }

                await identitiesCache.RefreshServiceIdentityOnBehalfOf(id, currentEdgeParent.OrDefault());
                if ((await identitiesCache.GetServiceIdentity(id)).HasValue)
                {
                    return (await identitiesCache.GetAuthChain(id)).Filter(ac => IsInScope(ac, id, scopeDeviceId, scopeDeviceId));
                }
            }

            if (isCachedOutOfScope || isLookupTarget || !authChain.HasValue)
            {
                await identitiesCache.RefreshServiceIdentityOnBehalfOf(id, scopeDeviceId);
                if (isLookupTarget && !(await identitiesCache.GetServiceIdentity(id)).HasValue)
                {
                    // Identity still doesn't exist, this can happen if the identity
                    // is newly added and we couldn't refresh the individual identity
                    // because we don't know where it resides in the nested hierarchy.
                    // In this case our only recourse is to refresh the whole cache
                    // and hope the identity shows up.
                    identitiesCache.InitiateCacheRefresh();
                    await identitiesCache.WaitForCacheRefresh(TimeSpan.FromSeconds(100));
                }

                authChain = await identitiesCache.GetAuthChain(id);
            }

            return authChain.Filter(ac => IsInScope(ac, id, scopeDeviceId, scopeDeviceId));
        }

        // Returns the closest Edge device above the identity, which is the device
        // that looks the identity up on behalf of itself when it connects.
        static async Task<Option<string>> GetEdgeParentAsync(string authChain, IDeviceScopeIdentitiesCache identitiesCache)
        {
            foreach (string id in AuthChainHelpers.GetAuthChainIds(authChain).Skip(1))
            {
                if ((await identitiesCache.GetServiceIdentity(id)).Exists(s => s.IsEdgeDevice))
                {
                    return Option.Some(id);
                }
            }

            return Option.None<string>();
        }

        // Checks that the chain starts at the identity and contains the origin,
        // with the actor at or above the origin.
        static bool IsInScope(string authChain, string id, string originatingEdgeDevice, string actorDeviceId)
        {
            string[] authChainIds = AuthChainHelpers.GetAuthChainIds(authChain);
            int originIndex = Array.IndexOf(authChainIds, originatingEdgeDevice);
            return authChainIds.Length > 0 &&
                authChainIds[0] == id &&
                originIndex >= 0 &&
                Array.IndexOf(authChainIds, actorDeviceId, originIndex) >= 0;
        }

        // Authenticates the route actor and binds the request's originating Edge
        // device to it. Only the first and last entries of the request chain are
        // used: the actor must be the sender, and the originating device must be
        // in the actor's scope in this hub's hierarchy.
        async Task<(string originatingEdgeDevice, EdgeHubScopeResult error)> AuthenticateOnBehalfOfAsync(string actorDeviceId, string actorModuleId, string requestAuthChain, string edgeDeviceId, IDeviceScopeIdentitiesCache identitiesCache)
        {
            // Only child EdgeHubs are allowed to act OnBehalfOf of devices/modules.
            if (actorModuleId != Constants.EdgeHubModuleId || actorDeviceId == edgeDeviceId)
            {
                return (null, new EdgeHubScopeResultError(HttpStatusCode.Unauthorized, Events.UnauthorizedActor(actorDeviceId, actorModuleId)));
            }

            string[] requestAuthChainIds = string.IsNullOrWhiteSpace(requestAuthChain) ? new string[0] : AuthChainHelpers.GetAuthChainIds(requestAuthChain);
            if (requestAuthChainIds.Length == 0 || requestAuthChainIds.Any(id => string.IsNullOrWhiteSpace(id) || id.Contains('/')))
            {
                return (null, new EdgeHubScopeResultError(HttpStatusCode.BadRequest, Events.InvalidRequestAuthchain(requestAuthChain)));
            }

            if (requestAuthChainIds.Last() != actorDeviceId)
            {
                Events.AuthFail_InvalidAuthChain(actorDeviceId, requestAuthChainIds[0], requestAuthChain);
                return (null, new EdgeHubScopeResultError(HttpStatusCode.Unauthorized, Events.UnauthorizedActor(actorDeviceId, actorModuleId)));
            }

            // When this hub already places the originating device under the actor,
            // authenticate with that chain to keep the existing credential policy
            // for delegated requests. The chain is built from this hub's hierarchy,
            // so request data cannot select which identity the authenticator reads
            // or caches. Otherwise first prove the actor on its own, so that the
            // origin is only looked up for an authenticated actor.
            string originatingEdgeDevice = requestAuthChainIds[0];
            Option<string> delegatedAuthChain = originatingEdgeDevice == actorDeviceId
                ? Option.None<string>()
                : await GetDelegatedAuthChainAsync(originatingEdgeDevice, actorDeviceId, identitiesCache);

            IHttpRequestAuthenticator authenticator = await this.authenticatorGetter;
            HttpAuthResult authResult = await authenticator.AuthenticateAsync(actorDeviceId, Option.Some(actorModuleId), Option.Some(delegatedAuthChain.GetOrElse(actorDeviceId)), this.HttpContext);
            if (!authResult.Authenticated)
            {
                return (null, new EdgeHubScopeResultError(HttpStatusCode.Unauthorized, authResult.ErrorMessage));
            }

            if (originatingEdgeDevice != actorDeviceId && !delegatedAuthChain.HasValue)
            {
                delegatedAuthChain = (await GetAuthChainInScopeAsync(originatingEdgeDevice, actorDeviceId, identitiesCache, false))
                    .Map(ac => GetAuthChainToActor(ac, actorDeviceId));
                if (!delegatedAuthChain.HasValue)
                {
                    Events.TargetNotChild(actorDeviceId, originatingEdgeDevice);
                    return (null, new EdgeHubScopeResultError(HttpStatusCode.Unauthorized, Events.UnauthorizedActor(actorDeviceId, actorModuleId, originatingEdgeDevice)));
                }

                // The actor alone may also be proven with its device key. Delegated
                // requests require the actor's EdgeHub credentials, so authenticate
                // again with the chain now found in this hub's hierarchy.
                authResult = await authenticator.AuthenticateAsync(actorDeviceId, Option.Some(actorModuleId), delegatedAuthChain, this.HttpContext);
                if (!authResult.Authenticated)
                {
                    return (null, new EdgeHubScopeResultError(HttpStatusCode.Unauthorized, authResult.ErrorMessage));
                }
            }

            return (originatingEdgeDevice, null);
        }

        static async Task<Option<string>> GetDelegatedAuthChainAsync(string originatingEdgeDevice, string actorDeviceId, IDeviceScopeIdentitiesCache identitiesCache) =>
            (await identitiesCache.GetAuthChain(originatingEdgeDevice))
                .Filter(ac => IsInScope(ac, originatingEdgeDevice, originatingEdgeDevice, actorDeviceId))
                .Map(ac => GetAuthChainToActor(ac, actorDeviceId));

        static string GetAuthChainToActor(string authChain, string actorDeviceId)
        {
            string[] authChainIds = AuthChainHelpers.GetAuthChainIds(authChain);
            return string.Join(";", authChainIds.Take(Array.IndexOf(authChainIds, actorDeviceId) + 1));
        }

        async Task SendResponse(HttpStatusCode status, string responseJson)
        {
            this.Response.StatusCode = (int)status;
            var resultUtf8Bytes = Encoding.UTF8.GetBytes(responseJson);

            this.Response.ContentLength = resultUtf8Bytes.Length;
            this.Response.ContentType = SupportedContentType;

            await this.Response.Body.WriteAsync(resultUtf8Bytes, 0, resultUtf8Bytes.Length);
        }

        static EdgeHubScopeResult MakeResultFromIdentities(IList<ServiceIdentity> identities)
        {
            var result = new EdgeHubScopeResultSuccess();

            foreach (ServiceIdentity identity in identities)
            {
                if (identity.IsModule)
                {
                    result.Modules.Add(identity.ToEdgeHubScopeModule());
                }
                else
                {
                    result.Devices.Add(identity.ToEdgeHubScopeDevice());
                }
            }

            return result;
        }

        static class Events
        {
            const int IdStart = HttpEventIds.DeviceScopeController;
            static readonly ILogger Log = Logger.Factory.CreateLogger<DeviceScopeController>();

            enum EventIds
            {
                ReceivedScopeRequest = IdStart,
                ReceivedIdentityOnBehalfOfRequest,
                SendingScopeResult,
                UnauthorizedActor,
                InvalidRequestAuthchain,
                AuthFail_NoHeader,
                AuthFail_BadHeader,
                AuthFail_ActorMismatch,
                AuthFail_InvalidAuthChain,
                AuthFail_InvalidRequest
            }

            public static void ReceivedScopeRequest(string actorDeviceId, string actorModuleId, NestedScopeRequest request)
            {
                Log.LogInformation((int)EventIds.ReceivedScopeRequest, $"Received get scope request: actorId: {actorDeviceId}/{actorModuleId}, authChain: {request.AuthChain}, continuationLink: {request.ContinuationLink}, pageSize: {request.PageSize}");
            }

            public static void ReceivedIdentityOnBehalfOfRequest(string actorDeviceId, string actorModuleId, IdentityOnBehalfOfRequest request)
            {
                Log.LogInformation((int)EventIds.ReceivedIdentityOnBehalfOfRequest, $"Received get scope request: actorId: {actorDeviceId}/{actorModuleId}, authChain: {request.AuthChain}, targetDevice: {request.TargetDeviceId}, targetModule: {request.TargetModuleId}");
            }

            public static void SendingScopeResult(string targetId, IList<ServiceIdentity> identities)
            {
                Log.LogInformation((int)EventIds.SendingScopeResult, $"Sending ScopeResult for {targetId}: [{string.Join(", ", identities.Select(identity => identity.Id))}]");
            }

            public static string UnauthorizedActor(string actorDeviceId, string actorModuleId, string targetId)
            {
                string msg = $"{actorDeviceId}/{actorModuleId} not authorized to get information for {targetId}";
                Log.LogError((int)EventIds.UnauthorizedActor, msg);
                return msg;
            }

            internal static string UnauthorizedActor(string actorDeviceId, string actorModuleId)
            {
                string msg = $"{actorDeviceId}/{actorModuleId} not authorized to perform on-behalf-of oprations";
                Log.LogError((int)EventIds.UnauthorizedActor, msg);
                return msg;
            }

            public static string InvalidRequestAuthchain(string authChain)
            {
                string msg = $"Invalid auth chain: {authChain}";
                Log.LogError((int)EventIds.InvalidRequestAuthchain, msg);
                return msg;
            }

            public static void AuthFail_InvalidAuthChain(string actorId, string targetId, string authChain)
            {
                Log.LogError((int)EventIds.AuthFail_InvalidAuthChain, $"Invalid auth chain, actor: {actorId}, target: {targetId}, auth chain: {authChain}");
            }

            internal static void TargetNotChild(string originatingEdgeDevice, string targetId)
            {
                Log.LogError((int)EventIds.AuthFail_InvalidRequest, $"Request to get device is invalid as {targetId} is not a child of {originatingEdgeDevice}.");
            }

            internal static void AuthChainToTargetNotFound(string originatingEdgeDevice, string targetId)
            {
                Log.LogError((int)EventIds.AuthFail_InvalidRequest, $"Request to get device {targetId} by {originatingEdgeDevice} as auth chain to {targetId} was not found.");
            }
        }
    }
}
