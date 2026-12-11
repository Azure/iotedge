#!/bin/bash

set -euo pipefail

DIR=$(cd "$(dirname "$0")" && pwd)
BUILD_REPOSITORY_LOCALPATH=$(realpath "${BUILD_REPOSITORY_LOCALPATH:-$DIR/../..}")
IMAGE=api-proxy-module:latest
ARCH=$(uname -m)

usage()
{
    echo "Usage: $(basename "$0") [-i IMAGE] [-t amd64|arm32v7|aarch64]"
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        -i|--image) IMAGE="$2"; shift 2 ;;
        -t|--target-arch) ARCH="$2"; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) usage >&2; exit 1 ;;
    esac
done

case "$ARCH" in
    amd64|x86_64) PLATFORM=linux/amd64; DOCKER_ARCH=amd64 ;;
    arm32v7|armv7l) PLATFORM=linux/arm/v7; DOCKER_ARCH=arm ;;
    arm64v8|aarch64) PLATFORM=linux/arm64; DOCKER_ARCH=arm64 ;;
    *) echo "Unsupported architecture '$ARCH'" >&2; exit 1 ;;
esac

BUILD_DIR=$(mktemp -d)
trap 'rm -rf "$BUILD_DIR"' EXIT

"$BUILD_REPOSITORY_LOCALPATH/scripts/linux/buildAPIProxy.sh" \
    --target-arch "$ARCH" --bin-dir "$BUILD_DIR"

APP_DIR="$BUILD_DIR/publish/api-proxy-module"
docker build --platform "$PLATFORM" \
    --tag "$IMAGE" \
    --file "$APP_DIR/docker/linux/Dockerfile" \
    --build-arg "TARGETARCH=$DOCKER_ARCH" \
    "$APP_DIR"
