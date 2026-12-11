#!/bin/sh

# Runs inside the Alpine builder container, not on the host.
set -eu

ARCH="$1"
BUILD_PATH="$2"
CARGOFLAGS="$3"
BUILD_CONFIGURATION="$4"

case "$ARCH" in
    amd64|x86_64)
        APK_ARCH=x86_64
        RUST_TARGET=x86_64-unknown-linux-musl
        CLANG_TARGET=x86_64-alpine-linux-musl
        ;;
    arm32v7|armv7l)
        APK_ARCH=armv7
        RUST_TARGET=armv7-unknown-linux-musleabihf
        CLANG_TARGET=armv7-alpine-linux-musleabihf
        ;;
    arm64v8|aarch64)
        APK_ARCH=aarch64
        RUST_TARGET=aarch64-unknown-linux-musl
        CLANG_TARGET=aarch64-alpine-linux-musl
        ;;
    *)
        echo "Unsupported architecture '$ARCH'" >&2
        exit 1
        ;;
esac

case "$BUILD_CONFIGURATION" in
    release) MAKE_TARGET=release ;;
    debug) MAKE_TARGET=all ;;
    *)
        echo "Unsupported configuration '$BUILD_CONFIGURATION'" >&2
        exit 1
        ;;
esac

apk add --no-cache alpine-keys build-base clang curl git lld llvm openssl-dev pkgconf

SYSROOT=/opt/target
mkdir -p "$SYSROOT/etc/apk/keys"
cp /etc/apk/repositories "$SYSROOT/etc/apk/"
cp /usr/share/apk/keys/"$APK_ARCH"/* "$SYSROOT/etc/apk/keys/"

# Install target libraries and GCC startup objects without executing foreign binaries.
apk --root "$SYSROOT" --arch "$APK_ARCH" --initdb --no-scripts --no-cache \
    add gcc musl-dev openssl-dev

cat > /usr/local/bin/target-cc <<EOF
#!/bin/sh
exec clang --target=$CLANG_TARGET --sysroot=$SYSROOT --gcc-toolchain=$SYSROOT/usr -fuse-ld=lld "\$@"
EOF
chmod +x /usr/local/bin/target-cc

TARGET_ENV=$(printf '%s' "$RUST_TARGET" | tr 'a-z-' 'A-Z_')
CC_ENV=$(printf '%s' "$RUST_TARGET" | tr '-' '_')
export "CARGO_TARGET_${TARGET_ENV}_LINKER=/usr/local/bin/target-cc"
export "CC_${CC_ENV}=/usr/local/bin/target-cc"
export "AR_${CC_ENV}=llvm-ar"
export OPENSSL_LIB_DIR="$SYSROOT/usr/lib"
export OPENSSL_INCLUDE_DIR="$SYSROOT/usr/include"
export OPENSSL_NO_VENDOR=1
export RUSTFLAGS="${RUSTFLAGS:-} -C target-feature=-crt-static"

curl --proto '=https' --tlsv1.2 -sSf https://sh.rustup.rs | \
    sh -s -- -y --profile minimal --default-toolchain none
. "$HOME/.cargo/env"

cd "/project/$BUILD_PATH"
rustup target add "$RUST_TARGET"
make "$MAKE_TARGET" \
    "CARGOFLAGS=$CARGOFLAGS --target $RUST_TARGET" \
    "TARGET=target/$RUST_TARGET/$BUILD_CONFIGURATION" \
    STRIP_COMMAND=llvm-strip
