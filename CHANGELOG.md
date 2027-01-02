# Changelog

All notable changes to `ForceSdr` (`force-sdr-dotnet`) are documented in this file.

## [0.1.1] - 2027-01-01

### Fixed
- **Bidirectional destructive/constructive reclassification (`ComponentSet`):** Moving a `SourceComponent` between `Pre`, `Post`, and constructive sets now removes stale entries from both `_destructiveComponents` and `_manifestComponents`, and keeps synthetic manifest stubs scoped to non-`SourceComponent` entries.
- **Fail-closed ZIP and path validation:**
  - `ZipTreeContainer` now throws `TypeInferenceException` on `..` segments, leading `/` or `\`, drive-letter prefixes, and null bytes (`\0`), preserving the raw archive entry name in `ex.Path`.
  - `MetadataApiClient.ExtractMetadataZipSafely`, `StaticResourceMetadataTransformer`, and `MetadataConverter.NormalizeRelativeEntryPath` now explicitly reject null bytes (`\0`), leading `/`, drive-letter prefixes (`:`), and `..` segments instead of trimming or relying only on downstream checks.

### Changed
- **Documentation:** Streamlined `README.md` (scoped `.NET 10 SDK` prerequisites to source builds and added *Why This Project Exists*), which also updates the README embedded in the NuGet package.
- **CI/CD:** Upgraded GitHub Actions workflows to Node 24-native major versions (`actions/checkout@v7`, `actions/setup-dotnet@v6`, `actions/upload-artifact@v7`, `actions/download-artifact@v8`, `softprops/action-gh-release@v3`).

## [0.1.0] - 2026-12-31

### Added
- **5-layer zero-dependency `.NET 10` library (`ForceSdr`):**
  - Layer 1 (`Registry`): embedded `metadataRegistry.json` / `stdValueSetRegistry.json` (upstream SDR `13.18.0`), thread-safe `RegistryAccess`, and GA `sourceBehaviorOptions` presets (`decomposeCustomLabels` / `Beta2`, `decomposePermissionSet` / `Beta2`).
  - Layer 2 (`Resolve`): `MetadataResolver`, `SourceComponent`, `.forceignore`, `FileSystem`/`Virtual`/`Zip` trees, and 7 core adapters (`StaticResource`, decomposed `CustomObject`, Platform Event `__e`, URL-escaped `Layout`, `UIBundle`).
  - Layer 3 (`Collections`): `ComponentSet`, `PackageManifest`, `ManifestResolver`, API `68.0` baseline, and destructive changes (`Pre`/`Post`).
  - Layer 4 (`Convert`): bidirectional Source ↔ MDAPI conversion (directory, ZIP, in-memory buffer, in-place `Merge`), 8 transformers (including multi-fragment `Profile` and GA presets), and `fast-xml-builder`-compatible XML serialization.
  - Layer 5 (`Client`): Metadata API SOAP 1.1 + multipart REST deploy client with automatic HTTP gzip decompression, `FileResponseBuilder`, diagnostics, token redaction, retries, `RunRelevantTests >= 66.0`, and JWT SOAP `>= 68.0` guards.
- **Standalone Native-AOT binary (`ForceSdr.Cli` / `force-sdr`):** one-shot `--json` commands (`registry`, `resolve`, `manifest`, `convert`, `client list/deploy/quick-deploy/cancel-deploy/retrieve`) and concurrent `id`-multiplexed `stdio` JSON-RPC sidecar with shared keep-alive HTTP client.
- **Cross-platform CI & Releases:** Linux (`linux-x64`), macOS (`osx-arm64`), and Windows (`win-x64`) Native-AOT builds plus NuGet.org Trusted Publishing (`ForceSdr` + `.snupkg` symbols + XML docs + SourceLink).
