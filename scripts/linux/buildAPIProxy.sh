#!/bin/bash
###############################################################################
# This script builds and stages the api-proxy-module and its Dockerfile.
###############################################################################

set -euo pipefail

###############################################################################
# Define Environment Variables
###############################################################################
# Get directory of running script
ARCH=$(uname -m)
DIR=$(cd "$(dirname "$0")" && pwd)
TARGET=
SCRIPT_NAME=$(basename "$0")
PROJECT=
DOCKERFILE=
BUILD_BINARIESDIRECTORY=
PUBLISH_DIR=
BUILD_REPOSITORY_LOCALPATH=$(realpath "${BUILD_REPOSITORY_LOCALPATH:-$DIR/../..}")
API_PROXY_DIR=${BUILD_REPOSITORY_LOCALPATH}/edge-modules/api-proxy-module
BUILD_CONFIGURATION="release"

###############################################################################
# Function to obtain the underlying architecture and check if supported
###############################################################################
check_arch()
{
    case "$ARCH" in
        'amd64'|'x86_64')  ARCH='amd64' ;;
        'arm32v7'|'armv7l') ARCH='arm32v7' ;;
        'arm64v8'|'aarch64') ARCH='arm64v8' ;;
        *) echo "Unsupported architecture '$ARCH'" && exit 1 ;;
    esac
}

###############################################################################
# Print usage information pertaining to this script and exit
###############################################################################
function usage()
{
    echo "$SCRIPT_NAME [options]"
    echo ''
    echo 'options'
    echo ' -h,  --help              Print this help and exit.'
    echo ' -t,  --target-arch       Target architecture: amd64|arm32v7|aarch64'
    echo ' -P,  --project           Project name'
    echo ' -c,  --configuration     release or debug'
    echo ' --bin-dir                Output directory'
    exit 1;
}

print_help_and_exit()
{
    echo "Run $SCRIPT_NAME --help for more information."
    exit 1
}

print_args()
{
    echo "Project:      $API_PROXY_DIR"
    echo "Arch:         $ARCH"
    echo "Target:       $TARGET"
    echo "Dockerfile:   $DOCKERFILE"
    echo "Output:       $PUBLISH_DIR"
    echo
}


###############################################################################
# Obtain and validate the options supported by this script
###############################################################################
process_args()
{
    save_next_arg=0
    for arg in "$@"
    do
        if [[ ${save_next_arg} -eq 1 ]]; then
            ARCH="$arg"
            check_arch
            save_next_arg=0
        elif [[ ${save_next_arg} -eq 2 ]]; then
            PROJECT="$arg"
            save_next_arg=0
        elif [[ ${save_next_arg} -eq 3 ]]; then
            BUILD_CONFIGURATION="$arg"
            save_next_arg=0
        elif [[ ${save_next_arg} -eq 4 ]]; then
            BUILD_BINARIESDIRECTORY="$arg"
            save_next_arg=0
        else
            case "$arg" in
                "-h" | "--help" ) usage;;
                "-t" | "--target-arch" ) save_next_arg=1;;
                "-P" | "--project" ) save_next_arg=2;;
                "-c" | "--configuration" ) save_next_arg=3;;
                "--bin-dir" ) save_next_arg=4;;
                * ) usage;;
            esac
        fi
    done

    case ${ARCH} in
        amd64) TARGET="x86_64-unknown-linux-musl"; DOCKER_ARCH=amd64;;
        arm32v7) TARGET="armv7-unknown-linux-musleabihf"; DOCKER_ARCH=arm;;
        arm64v8) TARGET="aarch64-unknown-linux-musl"; DOCKER_ARCH=arm64;;
    esac

    PROJECT=${PROJECT:-api-proxy-module}

    BUILD_BINARIESDIRECTORY=${BUILD_BINARIESDIRECTORY:-$BUILD_REPOSITORY_LOCALPATH}
    PUBLISH_DIR=${BUILD_BINARIESDIRECTORY}/publish

    if [[ ! -d ${BUILD_BINARIESDIRECTORY} ]]; then
        mkdir "${BUILD_BINARIESDIRECTORY}"
    fi

    DOCKER_DIR=${API_PROXY_DIR}/docker
    if [[ -z ${DOCKER_DIR} ]] || [[ ! -d ${DOCKER_DIR} ]]; then
        echo "No docker directory for $PROJECT at $MODULES_DIR"
        print_help_and_exit
    fi

    DOCKERFILE="$DOCKER_DIR/linux/Dockerfile"
    if [[ ! -f ${DOCKERFILE} ]]; then
        echo "No Dockerfile at $DOCKERFILE"
        print_help_and_exit
    fi

    if [[ ${BUILD_CONFIGURATION,,} == "release" ]]; then
        BUILD_CONFIGURATION='release'
    else
        BUILD_CONFIGURATION='debug'
    fi
}

###############################################################################
# Build project and publish result
###############################################################################
build_project()
{
    local DOCKER_IMAGE
    DOCKER_IMAGE=$(awk '$1 == "FROM" { print $2; exit }' "$DOCKERFILE")
    execute docker run --rm \
        --platform linux/amd64 \
        --user root \
        -e USER=root \
        -v "$BUILD_REPOSITORY_LOCALPATH:/project" \
        -i \
        "$DOCKER_IMAGE" \
        sh /project/scripts/linux/build-rust-alpine.sh \
        "$ARCH" edge-modules/api-proxy-module "${CARGOFLAGS:-}" "$BUILD_CONFIGURATION"

    execute cd "$API_PROXY_DIR"
    # prepare docker folder
    local EXE_DOCKER_DIR="$PUBLISH_DIR/$PROJECT/docker/linux"
    local EXE_DIR="$PUBLISH_DIR/$PROJECT/$DOCKER_ARCH"
    execute mkdir -p "$EXE_DOCKER_DIR"
    execute mkdir -p "$EXE_DIR"

    # copy Dockerfile to publish folder for given arch
    local EXE_DOCKERFILE="$EXE_DOCKER_DIR/Dockerfile"
    execute cp "$DOCKERFILE" "$EXE_DOCKERFILE"

    # copy binaries to publish folder
    execute cp "$API_PROXY_DIR/target/$TARGET/$BUILD_CONFIGURATION/$PROJECT" "$EXE_DIR/"

    # copy template files
    execute cp -r "$API_PROXY_DIR/templates" "$EXE_DIR/"
}

###############################################################################
# Print given command and execute it
###############################################################################
execute()
{
    echo "\$ $*"
    "$@"
    echo
}
check_arch
process_args "$@"

print_args
build_project
