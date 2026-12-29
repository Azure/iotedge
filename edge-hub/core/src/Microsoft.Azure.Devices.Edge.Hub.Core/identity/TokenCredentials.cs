// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Hub.Core.Identity
{
    using Microsoft.Azure.Devices.Edge.Util;

    public class TokenCredentials : ITokenCredentials
    {
        public TokenCredentials(IIdentity identity, string token, string productInfo, Option<string> modelId, Option<string> authChain, bool updatable)
            : this(identity, token, productInfo, modelId, authChain, updatable, true, false)
        {
        }

        public TokenCredentials(IIdentity identity, string token, string productInfo, Option<string> modelId, Option<string> authChain, bool updatable, bool hasVerifiedProvenance)
            : this(identity, token, productInfo, modelId, authChain, updatable, hasVerifiedProvenance, false)
        {
        }

        public TokenCredentials(IIdentity identity, string token, string productInfo, Option<string> modelId, Option<string> authChain, bool updatable, bool hasVerifiedProvenance, bool skipCacheWrite)
        {
            this.Identity = Preconditions.CheckNotNull(identity, nameof(identity));
            this.Token = Preconditions.CheckNonWhiteSpace(token, nameof(token));
            this.AuthenticationType = AuthenticationType.Token;
            this.ProductInfo = productInfo ?? string.Empty;
            this.ModelId = modelId;
            this.AuthChain = authChain;
            this.IsUpdatable = updatable;
            this.HasVerifiedProvenance = hasVerifiedProvenance;
            this.SkipCacheWrite = skipCacheWrite;
        }

        public IIdentity Identity { get; }

        public string Token { get; }

        public bool IsUpdatable { get; }

        public bool HasVerifiedProvenance { get; }

        public bool SkipCacheWrite { get; }

        public AuthenticationType AuthenticationType { get; }

        public string ProductInfo { get; }

        public Option<string> ModelId { get; }

        public Option<string> AuthChain { get; }
    }
}
