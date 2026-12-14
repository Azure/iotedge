# Copyright (c) Microsoft Corporation. All rights reserved.
# Licensed under the MIT License.

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine

ARG EXE_DIR=.
ARG TARGETARCH

ENV NGINXUSER_ID=13624

WORKDIR /app

RUN adduser -Ds /bin/sh -u ${NGINXUSER_ID} nginx && \
    apk add --no-cache nginx libcap libgcc libssl3 libcrypto3 && \
    setcap 'cap_net_bind_service=+ep' /usr/sbin/nginx && \
    mkdir -p /run/nginx /var/cache/nginx && \
    touch /run/nginx/nginx.pid && \
    chown -R nginx:nginx /app /run/nginx /var/cache/nginx /var/log/nginx

COPY ${EXE_DIR}/${TARGETARCH}/api-proxy-module .
COPY ${EXE_DIR}/${TARGETARCH}/templates .

# Pipeline artifacts do not preserve executable permissions.
RUN chmod 0755 /app/api-proxy-module

USER nginx

EXPOSE 443/tcp 80/tcp 5000/tcp 11002/tcp 8000/tcp

ENTRYPOINT ["/app/api-proxy-module"]
