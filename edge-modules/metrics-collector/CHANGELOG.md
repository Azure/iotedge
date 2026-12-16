# 2.0.6 (2026-12-15)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 2.0.5 (2026-12-03)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

## Bug fixes
Validate Azure Monitor ingestion destinations for the cloud selected by `AzureDomain` ([3a2f77e](https://github.com/Azure/iotedge/commit/3a2f77ef58cd480bb77b1e1355e48d63ac3ae583)). `DataCollectionEndpoint` must use HTTPS and an official Azure Monitor ingestion host. Custom gateway URLs and IP address destinations are no longer accepted. For Private Link, use the service-provided Data Collection Endpoint URL with private DNS.

# 2.0.4 (2026-10-30)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 2.0.3 (2026-10-29)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 2.0.2 (2026-10-29)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 2.0.1 (2026-10-27)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 2.0.0 (2026-09-15)

## Breaking change: migrated to the Azure Monitor Logs Ingestion API

The Azure Monitor HTTP Data Collector API (and the OMS agent certificate-registration protocol this module previously used) was deprecated on 14 September 2026. The `AzureMonitor` upload target now uses the [Logs Ingestion API](https://learn.microsoft.com/azure/azure-monitor/logs/logs-ingestion-api-overview) instead:
* Removed `LogAnalyticsWorkspaceId` / `LogAnalyticsSharedKey` settings and the certificate-registration/mTLS upload path.
* Added `DataCollectionEndpoint`, `DataCollectionRuleId`, and `DataCollectionStreamName` settings, pointing at a Data Collection Endpoint and Data Collection Rule.
* Added Microsoft Entra ID authentication via an explicit `ChainedTokenCredential` (certificate, client secret, workload identity federation, managed identity), configured through the standard `AZURE_*` environment variables.
* The custom table schema now uses `TimeGenerated` directly and removes the unused `Computer` column. Existing `Origin`, `Namespace`, `Name`, `Value`, `Tags`, and `ResourceId` fields are retained for query continuity.
* See [README.md](src/README.md) for setup and configuration details.

The `IotMessage` upload target is not impacted by this change, and will continue to work without modifications.

# 1.3.2 (2026-09-09)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.3.1 (2026-08-12)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.3.0 (2026-07-21)

## What's new in 1.3?

The Metrics Collector 1.3 module has been upgraded from .NET 8 to .NET 10. Its functionality remains unchanged and it will work in IoT Edge 1.5 LTS and 1.6 LTS environments. Changes include:
* Update from .NET 8 to .NET 10 ( [0e32eab](https://github.com/Azure/iotedge/commit/0e32eab34acd76c53655469a7ee6fbdea59787c1) )
* Upgrade IoT SDK dependencies ( [36d6c42](https://github.com/Azure/iotedge/commit/36d6c426bb66d17e18619432b58496b407bff0bf) )

# 1.2.40 (2026-07-17)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.39 (2026-06-25)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.38 (2026-06-12)

This release supercedes v1.2.37. It syncs to a newer commit in 'main' that contains important changes to our test pipelines. There are no changes to the Metrics Collector product code.

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.37 (2026-06-10)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.36 (2026-05-13)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.35 (2026-04-16)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.34 (2026-04-15)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.33 (2026-03-11)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.32 (2026-02-11)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.31 (2026-01-31)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.30 (2026-01-28)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.29 (2026-01-14)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.28 (2025-12-11)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.27 (2025-11-11)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.26 (2025-10-15)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.25 (2025-10-09)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.24 (2025-09-10)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.23 (2025-08-06)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.22 (2025-07-22)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.21 (2025-07-16)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.20 (2025-07-09)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.19 (2025-06-21)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.18 (2025-05-19)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.17 (2025-03-12)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.16 (2025-02-15)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.15 (2025-02-12)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.14 (2025-01-27)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.13 (2024-11-13)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.12 (2024-11-12)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.11 (2024-10-09)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.10 (2024-09-11)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.9 (2024-09-07)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.8 (2024-08-28)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.7 (2024-07-23)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.6 (2024-07-10)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.5 (2024-07-06)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.4 (2024-06-21)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.3 (2024-05-30)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.2 (2024-05-25)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.1 (2024-05-15)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.2.0 (2024-05-01)

## What's new in 1.2?

The Metrics Collector 1.2 module has been upgraded from .NET 6 to .NET 8. Its functionality remains unchanged and it will work seamlessly in IoT Edge 1.4 LTS or 1.5 LTS environments. Users can confidently update Metrics Collector 1.1 in their IoT Edge deployments to the new 1.2 version. Changes include (see [7508ffc](https://github.com/Azure/iotedge/commit/7508ffc6ab9f4d52a3243d0cdce1e52cdfd29912)):
* Update the base image from .NET 6 to .NET 8
* Recompile for .NET 8
* Upgrade the IoT device SDK to a version that is consistent with the latest (1.5) version of IoT Edge

# 1.1.24 (2024-04-10)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.23 (2024-03-15)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.22 (2024-02-14)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.21 (2024-01-27)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.20 (2024-01-27)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.19 (2024-01-11)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.18 (2024-01-10)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.17 (2023-12-01)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.16 (2023-11-15)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.15 (2023-10-25)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.14 (2023-10-13)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.13 (2023-10-11)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.12 (2023-09-29)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.11 (2023-09-13)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.10 (2023-08-09)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.9 (2023-08-08)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.8 (2023-07-11)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.7 (2023-06-23)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.6 (2023-06-15)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.5 (2023-06-14)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.4 (2023-05-26)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.3 (2023-05-02)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

## Bug Fixes
* Patch vulnerabilities in Metrics Collector dependencies ( [558ba1e6a](https://github.com/Azure/iotedge/commit/558ba1e6a98eabca0919484003108a8b8b04e9e6) )
* Update version of Azure IoT SDK to fix a memory leak ( [3839c69db](https://github.com/Azure/iotedge/commit/3839c69dbacf25cdf804758aa74dedfbc550566f) )

# 1.1.2 (2023-02-14)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.1 (2023-01-18)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.1.0 (2023-01-05)

## What's new in 1.1?

The Metrics Collector 1.1 module is a refresh to align with the latest (1.4) version of IoT Edge. Its functionality remains unchanged. Users can confidently update Metrics Collector 1.0 in their IoT Edge deployments to the new 1.1 version. Changes include (see [71584c0](https://github.com/Azure/iotedge/commit/71584c0270b5456e20e27d6af447496c5a215d29)):
* Update from .NET Core 3.1 to .NET 6.0
* Move arm32v7/arm64v8 Docker images from Ubuntu to Alpine to be consistent with the amd64 image and to reduce image size
* Upgrade the IoT device SDK to a version that is consistent with the latest (1.4) version of IoT Edge

## Upgrade notes

Starting with the Metrics Collector 1.1 release, Windows Docker images are no longer provided.

## Bug Fixes
* Update Newtonsoft.Json dependency to 13.0.2 ( [4dca27b](https://github.com/Azure/iotedge/commit/4dca27be61f40b7b7944ecb4a38e3cd5f8f2867f) )

# 1.0.12 (2022-12-13)

The following Docker images were updated because their base images changed:
* azureiotedge-metrics-collector

# 1.0.11 (2022-11-08)
### Bug Fixes
* Replace instances of Console.WriteLine with standard logging pattern [e33191b](https://github.com/Azure/iotedge/commit/e33191b775523bed32e30a34cc8f4bbb257dfe02)

# 1.0.10 (2022-09-13)

### Bug Fixes
* Fix bug where failing connection to Edge Hub blocks independent AzureMonitor upload path [14c78fe](https://github.com/Azure/iotedge/commit/14c78fea9de250ef54ef6129e36f55587726dd46)
* Update SharpZipLib and Newtonsoft.Json to patch security vulnerability [1b483e4](https://github.com/Azure/iotedge/commit/1b483e4f114593b9cb40be65598c83bea6811444)
* Update base image to include .NET security fixes from [.NET Core 3.1.28 - August 9, 2022](https://github.com/dotnet/core/blob/main/release-notes/3.1/3.1.28/3.1.28.md)

# 1.0.9 (2022-07-13)

### Bug Fixes
* Update base image to include .NET reliability and non-security fixes from [.NET Core 3.1.27 - July 12, 2022](https://github.com/dotnet/core/blob/main/release-notes/3.1/3.1.27/3.1.27.md)
* Update base image to include .NET security fixes from [.NET Core 3.1.26 - June 14, 2022](https://github.com/dotnet/core/blob/main/release-notes/3.1/3.1.26/3.1.26.md)
* Fix configuration key for the 'AddIdentityTags' experimental feature flag [d89dfe5](https://github.com/Azure/iotedge/commit/d89dfe5815905942bea500888ff361d2ed308313)

# 1.0.8 (2022-05-24)

### Bug Fixes
- Update Base Images to address Microsoft .NET Security Updates for [CVE-2022-23267](https://msrc.microsoft.com/update-guide/vulnerability/CVE-2022-23267), [CVE-2022-29117](https://github.com/dotnet/announcements/issues/220), [CVE-2022-29145](https://msrc.microsoft.com/update-guide/vulnerability/CVE-2022-29145), OpenSSL vulnerability [USN-5402-1](https://ubuntu.com/security/notices/USN-5402-1), curl vulnerability [USN-5412-1](https://ubuntu.com/security/notices/USN-5412-1), and OpenLDAP Vulnerability [USN-5424-1](https://ubuntu.com/security/notices/USN-5424-1)
- Experimental feature to [support scraping of 3rd party containers that provide prometheus metrics without iot edge specific tags](https://feedback.azure.com/d365community/idea/c5cdb9ba-398a-ec11-a81b-0022484bfd94). [Special thanks to user "alaendle" for reporting the issue, creating the user voice feedback, and contributing a potential solution.]

# 1.0.7 (2022-04-27)

### Bug Fixes
- Update Base Images to address gzip vulnerability [CVE-2022-1271](https://ubuntu.com/security/CVE-2022-1271)

# 1.0.6 (2022-03-15)

### Bug Fixes
- Update Base Images for a Security Patch [.NET Core 3.1.23 - March 8, 2022](https://github.com/dotnet/core/blob/main/release-notes/3.1/3.1.23/3.1.23.md)

# 1.0.5 (2022-03-08)

### Bug Fixes
- Update references to default branch [7e50406](https://github.com/Azure/iotedge/commit/7e504060261634582434c394639b738f620015e3)
- Dotnet runtime security patch [patch](https://hub.docker.com/_/microsoft-dotnet-runtime)

# 1.0.4 (2022-02-11)

### Bug Fixes
- Use stable tags in our Windows Docker images [0ac3602](https://github.com/Azure/iotedge/commit/0ac3602f2fa5dd08b20826f68394a59f9434a691)

# 1.0.3 (2022-01-28)

### Bug Fixes
- Simplify the process of building arm images by removing intermediate steps [5a793bf](https://github.com/Azure/iotedge/commit/5a793bf02bc2701efb101da3a578f5583f34ccce)
- Rebuild Docker images to get security updates in base images (specifically, the [December .NET Core 3.1 update](https://github.com/dotnet/core/blob/main/release-notes/3.1/3.1.22/3.1.22.md?WT.mc_id=dotnet-35129-website)) [7b689b3](https://github.com/Azure/iotedge/commit/7b689b3d58f2b732f7ff5138ba36c9c331449322)
  - _Note_: Only Linux images were updated for this release. Windows images were overlooked, but will be updated in the next release.

# 1.0.2 (2021-10-22)

### Bug Fixes

- Bug Fix: Filtering metrics does not work if endpoint is specified [p6dab495](https://github.com/Azure/iotedge/commit/6dab4953de62ecfb1c410c9ed9faf16ce5470212)
- Update Base Images for Security Patch. [75bb5ea](https://github.com/Azure/iotedge/commit/75bb5eabb8c243d56ad3477b79b429060c7cb2d3)
- Bumped versions of Microsoft.Extensions.* dependencies [842c8c3](https://github.com/Azure/iotedge/commit/842c8c3d56e7ebc77aefd25a40bc38ffa96ba118)

# 1.0.1 (2021-07-13)

### Bug Fixes

- Add configuration for iothub reconnect frequency and azure domain. Fix edge case with hub resource id log filter. [057da6a](https://github.com/Azure/iotedge/commit/057da6a80bd844c99d64ea56afd433a3a9daf7f6)

# 1.0.0 (2021-06-03)

Initial release of the Metrics Collector module
