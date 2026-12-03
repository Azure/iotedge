# 1.1.31 (2026-12-03)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

## Bug fixes
Update the arm32v7 and arm64v8 nginx base images to `1.30.8-trixie` ([9f26120](https://github.com/Azure/iotedge/commit/9f26120ad5d029a3c47c062abc3c484deda3ee58)). The amd64 image still uses Alpine 3.22 and picks up its patched nginx package when rebuilt.

# 1.1.30 (2026-10-30)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

## Bug fixes
Bump `bytes` dependency in /edge-modules/api-proxy-module ( [724ec5a](https://github.com/Azure/iotedge/commit/724ec5a7a03d41fca856bf6a3488bb3d194957a3) )
Bump `bytes` dependency in /edge-modules/api-proxy-module/rust-sdk/azure-iot-mqtt ( [fb5e92b](https://github.com/Azure/iotedge/commit/fb5e92badbac0f596f8775b4ae784363c534f679) )
Bump `bytes` dependency in /mqtt/mqtt3 ( [2fa0b9d](https://github.com/Azure/iotedge/commit/2fa0b9dbdf958df64a54cd67074461882a66dc21) )
Bump `bytes` dependency in /mqtt/mqtt3-fuzz ( [aa5886c](https://github.com/Azure/iotedge/commit/aa5886cfc2d702590b3786d7c9b85954011168c8) )
Bump `bytes` dependency in /mqtt/edgelet-client ( [321b740](https://github.com/Azure/iotedge/commit/321b7402d5db756b3021ec37cc7053d6056e14c0) )
Bump `rand` dependency in /mqtt/edgelet-client ( [5c5be5b](https://github.com/Azure/iotedge/commit/5c5be5b95d0b309b15d4c9b179727032a335fec4) )
Bump `openssl` dependency in /edge-modules/api-proxy-module ( [3eb672a](https://github.com/Azure/iotedge/commit/3eb672a1bbde6cf2ab11d672660bf954e2da6084) )
Bump `openssl` dependency in /edge-modules/api-proxy-module/rust-sdk/azure-iot-mqtt ( [0297479](https://github.com/Azure/iotedge/commit/029747952e28198972b33a79aa34ea52d9011272) )
Bump `openssl` dependency in /mqtt/edgelet-client ( [61513b9](https://github.com/Azure/iotedge/commit/61513b911445f91e1afd2c3e9b26448204cda69e) )

# 1.1.29 (2026-10-29)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.28 (2026-10-27)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.27 (2026-06-23)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.26 (2026-04-17)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.25 (2026-04-17)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.24 (2026-04-11)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.23 (2026-03-17)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.22 (2026-02-25)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.21 (2026-02-05)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.20 (2026-02-03)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.19 (2026-01-28)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.18 (2026-01-13)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.17 (2026-01-10)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.16 (2025-12-30)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.15 (2025-12-24)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.14 (2025-12-11)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.13 (2025-11-18)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.12 (2025-11-04)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.11 (2025-10-21)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.10 (2025-10-09)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.9 (2025-09-30)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.8 (2025-09-09)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.7 (2025-09-04)

The following Docker images were updated because their base images changed:
* azureiotedge-api-proxy

# 1.1.6 (2025-08-12)

## Bug fixes
* Mark API Proxy module's entrypoint as executable ( [c016c38](https://github.com/Azure/iotedge/commit/c016c3834c41577dec816ae1176d3abdbf00b3b4) )

# 1.1.5 (2025-07-28)

## Bug fixes
* Update base image versions to fix vulnerabilities ( [12147ce](https://github.com/Azure/iotedge/commit/12147ce7b7a26f90e39561e58542df229fd0616a) )
* Use OpenSSL library package that matches Alpine base image  ( [93b0f5c](https://github.com/Azure/iotedge/commit/93b0f5c924d507dbd17524bdc9ad0b16166066f4) )
* Trim unused libraries from ARM64 image ( [460cd5d](https://github.com/Azure/iotedge/commit/460cd5d17361114643a73a5aafe86262de34b554) )
