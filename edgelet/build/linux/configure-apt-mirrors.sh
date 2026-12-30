#!/bin/sh

set -eu

apt_dir="${1:-/etc/apt}"
set --

for mirror in UBUNTU_ARCHIVE_URI UBUNTU_PORTS_URI DEBIAN_ARCHIVE_URI DEBIAN_SECURITY_URI; do
    case "$mirror" in
        UBUNTU_ARCHIVE_URI)
            uri="${UBUNTU_ARCHIVE_URI:-}"
            sources='archive\.ubuntu\.com/ubuntu security\.ubuntu\.com/ubuntu'
            ;;
        UBUNTU_PORTS_URI)
            uri="${UBUNTU_PORTS_URI:-}"
            sources='ports\.ubuntu\.com/ubuntu-ports'
            ;;
        DEBIAN_ARCHIVE_URI)
            uri="${DEBIAN_ARCHIVE_URI:-}"
            sources='deb\.debian\.org/debian'
            ;;
        DEBIAN_SECURITY_URI)
            uri="${DEBIAN_SECURITY_URI:-}"
            sources='deb\.debian\.org/debian-security security\.debian\.org/debian-security'
            ;;
    esac
    [ -n "$uri" ] || continue
    case "$uri" in
        http://*|https://*) ;;
        *) echo "$mirror must be an HTTP or HTTPS repository URI" >&2; exit 1 ;;
    esac
    case "${uri#*://}" in
        ''|/*) echo "$mirror must include a hostname" >&2; exit 1 ;;
    esac
    case "$uri" in
        *[!a-zA-Z0-9:/._~%-]*)
            echo "$mirror contains unsupported URI characters" >&2
            exit 1
            ;;
    esac
    case "$uri" in
        https://*)
            ca_bundle=/etc/ssl/certs/ca-certificates.crt
            if [ ! -f "$ca_bundle" ] || [ ! -r "$ca_bundle" ] || [ ! -s "$ca_bundle" ] ||
                ! grep -q '^-----BEGIN CERTIFICATE-----' "$ca_bundle" ||
                ! grep -q '^-----END CERTIFICATE-----' "$ca_bundle"; then
                echo "$mirror uses HTTPS; provision a readable PEM CA bundle at $ca_bundle before APT bootstrap (in the build image or mounted by the caller)." >&2
                exit 1
            fi
            ;;
    esac
    uri="${uri%/}"
    for source in $sources; do
        set -- "$@" -e "/^[[:space:]]*#/!s@https?://$source/?([[:space:]]|$)@$uri/\\1@g"
    done
    echo "Using $mirror=$uri"
done

[ "$#" -gt 0 ] || exit 0

for file in "$apt_dir/sources.list" "$apt_dir"/sources.list.d/*.list "$apt_dir"/sources.list.d/*.sources; do
    [ -f "$file" ] || continue
    sed -i -E "$@" "$file"
done
