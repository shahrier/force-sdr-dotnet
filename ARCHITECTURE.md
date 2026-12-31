# ForceSdr Architecture & Roadmap

`ForceSdr` mirrors the 5-layer architecture of `@salesforce/source-deploy-retrieve@13.18.0`, adapted for idiomatic, Native-AOT-safe C#/.NET.

- **Target framework:** `.NET 10 LTS` (`net10.0`), zero third-party runtime dependencies in `src/ForceSdr`.
- **Salesforce API baseline:** `68.0` (Winter '27) as the caller-configurable default (no legacy `58.0` fallback).

## Layer 1 — `Registry` (`src/ForceSdr/Registry`) — Implemented

- Embeds Salesforce's open-source `metadataRegistry.json` and `stdValueSetRegistry.json` (Apache-2.0; provenance in `src/ForceSdr/Registry/Data/UPSTREAM.md`).
- Implemented:
  - `System.Text.Json` source-generated context (`RegistryJsonContext`) and immutable record models (`MetadataRegistry`, `MetadataType`, `MetadataStrategies`, `MetadataTypeChildren`, `MetadataEnrichment`, `StandardValueSetRegistry`) with `JsonUnmappedMemberHandling.Disallow`.
  - `RegistryAccess` with 1:1 parity against upstream SDR (`GetTypeByName`, `TryGetTypeByName`, `GetTypeBySuffix`, `FindType`, `GetStrictFolderTypes`, `GetFolderContentTypes`, `GetAliasTypes`, `GetEnrichmentTypes`, `GetEnrichmentType`, `GetParentType`).
  - `MissingMetadataTypeException` mirroring upstream `RegistryError`.
  - Standard Value Set lookup (`StandardValueSetRegistry.Contains`).
  - GA `sourceBehaviorOptions` decomposition presets (`RegistryPresets` / `RegistryAccess.WithPresets` / `RegistryAccess.FromProjectDirectory`): `decomposeCustomLabels` (alias: `decomposeCustomLabelsBeta2`) and `decomposePermissionSet` (alias: `decomposePermissionSetBeta2`).

## Layer 2 — `Resolve` (`src/ForceSdr/Resolve`) — Implemented

- Resolves disk directories (and later zip entries) into `SourceComponent` graphs.
- **Core types:** `SourceComponent`, `MetadataResolver`, `ForceIgnore` (`.forceignore` gitignore-style matching), `ITreeContainer` / virtual FS abstraction for fast unit testing.
- **Core adapters (7 cover standard + bundle/UI metadata):**
  1. `DefaultSourceAdapter` — single XML files (`Flow`, `PermissionSet`, `Layout`, `FlexiPage`, `CustomMetadata`, etc.).
  2. `MatchingContentSourceAdapter` — source + `-meta.xml` pairs (`ApexClass`, `ApexTrigger`, `EmailTemplate`, etc.).
  3. `BundleSourceAdapter` — multi-file bundles (`LightningComponentBundle`, `AuraDefinitionBundle`).
  4. `MixedContentSourceAdapter` — file or directory content + `-meta.xml` (`StaticResource`).
  5. `DecomposedSourceAdapter` — parent + child folders (`CustomObject`, `Workflow`, `SharingRules`, etc.).
  6. `NonDecomposedSourceAdapter` — single XML containing multiple logical components (`CustomLabels` -> `CustomLabel`).
  7. `UiBundleSourceAdapter` — `.uibundle-meta.xml` + `ui-bundle.json` (`outputDir`) + nested text/binary assets (`UIBundle`).
- Optional later adapters: `DigitalExperience` (deferred; `DecomposedPermissionSet` is supported via GA preset).

## Layer 3 — `Collections` (`src/ForceSdr/Collections`) — Implemented

- `ComponentSet` implementing set operations, source-path and manifest filtering (including `CustomLabels` → `CustomLabel` filtering), URL-encoded/decoded key matching (`DecodeableMap`), wildcard & parent membership checks, split-package multi-source retention, destructive changes (`Pre` / `Post`), and `GetComponentFilenames`.
- `PackageManifest` (`package.xml` / `destructiveChanges*.xml`) reader/writer (`ManifestResolver` + `PackageManifest.ToXml`) using DTD-prohibited `XmlReader`/`XmlWriter` + `XDocument`.
- `apiVersion` and `sourceApiVersion` support with `DefaultApiVersion = "68.0"` (caller-configurable via `ApiVersion` / `SourceApiVersion`, `package.xml`, or `sfdx-project.json`; no legacy `58.0` fallback).
- Version-gated rules matching upstream SDR `13.18.0`: `ComputeApp` bumps manifest `<version>` to at least `68.0` (with `RunRelevantTests >= 66.0` and JWT-based SOAP `>= 68.0` enforced in Layer 5).

## Layer 4 — `Convert` (`src/ForceSdr/Convert`) — Implemented

- Bidirectional Source Format <-> Metadata API (MDAPI) conversion writing to disk, into a `System.IO.Compression.ZipArchive` (or in-memory `ZipBuffer`), or in-place `ConvertOutputType.Merge` (`mergeWith`) across split package directories (including `CustomLabels` and multi-fragment `Profile` merging).
- **Implemented transformers (8):**
  1. `DefaultMetadataTransformer`
  2. `DecomposedMetadataTransformer` (`CustomObject` decomposition & recomposition)
  3. `NonDecomposedMetadataTransformer` (`CustomLabels` splitting & merging)
  4. `StaticResourceMetadataTransformer` (folder <-> zip archive handling with zip-slip guard)
  5. `UiBundleMetadataTransformer` (`ui-bundle.json` and `mcp-resources.json` validation on metadata convert)
  6. `ProfileMetadataTransformer` (`Profile` single-fragment preservation & multi-fragment merging with singleton conflict detection)
  7. `DecomposedLabelsTransformer` (`decomposeCustomLabels` GA preset)
  8. `DecomposedPermissionSetTransformer` (`decomposePermissionSet` GA preset with `objectSettings/` grouping and `standard-` prefix stripping)
- DTD-prohibited `XmlReader`/`XmlWriter` + `XDocument` XML serialization (`MetadataXmlSerializer`) with path-traversal containment checks.

## Layer 5 — `Client` (`src/ForceSdr/Client`) — Implemented

- Minimal Metadata API SOAP 1.1 + REST deploy client over `System.Net.Http.HttpClient` with DTD-prohibited `XmlReader` parsing, `System.Text.Json` source generation, and zero third-party dependencies:
  - `ListMetadataAsync` (auto-batches into Salesforce's 3-query-per-call limit)
  - `StartRetrieveAsync` / `CheckRetrieveStatusAsync` / `RetrieveAsync` / `RetrieveToDirectoryAsync` (safe ZIP extraction, MDAPI → Source conversion, and `merge: true` in-place updates)
  - `StartDeployAsync` / `CheckDeployStatusAsync` / `CancelDeployAsync` / `DeployRecentValidationAsync` / `DeployAsync` (SOAP and multipart REST deploy via `DeployOptions.UseRest`, full `DeployDetails`, `RunTestResult`, `DeployDiagnosticParser`, and `FileResponseBuilder`)
- Idiomatic .NET contracts: `async`/`await`, `CancellationToken`, `IProgress<T>`, transient retry backoff, token redaction in errors, and typed diagnostic/result records.
- Version-gated rules matching upstream SDR `13.18.0`: `RunRelevantTests >= 66.0` and JWT SOAP access tokens `>= 68.0`.
- Auth tokens are passed in via `IMetadataConnection` / `StaticMetadataConnection` (string or delegate) so `ForceSdr` stays decoupled from OAuth / `sf` CLI token storage.

## Companion Binary — `ForceSdr.Cli` (`src/ForceSdr.Cli`)

- Thin shell over `ForceSdr` compiled with `<PublishAot>true</PublishAot>` into a standalone `force-sdr` executable (`osx-arm64`, `osx-x64`, `win-x64`, `linux-x64`) with zero `.NET` runtime requirement and minimal supply-chain blast radius.
- **One-shot CLI mode (`--json` output):** `registry`, `resolve`, `manifest`, `convert`, and `client` (`list`, `deploy`, `quick-deploy`, `cancel-deploy`, `retrieve`) implemented, with repeatable `--preset <name>` support.
- **Persistent stdio mode (`force-sdr stdio`):** implemented concurrent, `id`-multiplexed newline-delimited JSON-RPC over stdin/stdout (`version`, `registry.*`, `resolve`, `manifest.*`, `convert`, `client.list`, `client.deploy`, `client.quickDeploy`, `client.cancelDeploy`, `client.retrieve`, `shutdown`) with optional `presets` array and a shared keep-alive, gzip-enabled `HttpClient` so Node/Electron apps, editors, and CI tools can reuse one long-lived sidecar process without port conflicts, firewall prompts, or bundling Node's SDR dependency tree.
- Continuous Native-AOT publish verification at every milestone catches trim/AOT issues early.

## SDR Parity Test Harness (`parity/`)

To guarantee parity with official Salesforce behavior without guessing edge cases:

1. Maintain small, deterministic SFDX and MDAPI fixture trees covering all core adapters and transformers (single XML, Apex, LWC/Aura, `StaticResource` binary/zip folder, `UIBundle`, decomposed `CustomObject` including Platform Event `__e` objects, URL-escaped `Layout` filenames, `CustomLabels`, `.forceignore`).
2. Run each fixture through:
   - Official Node `@salesforce/source-deploy-retrieve` (via scripts in `parity/`), emitting normalized JSON snapshots (resolved component IDs, file lists, `package.xml`, canonicalized XML/zip entries).
   - `ForceSdr` in `tests/ForceSdr.Tests/`.
3. Assert identical output across both implementations.

## Milestones

- **Milestone 1 (Done):** `.NET 10` setup, Layer 1 (`RegistryJsonContext`, models, `RegistryAccess`), and `parity/dump-registry.mjs` -> `parity/snapshots/registry.json` verified 1:1 in `RegistryParityTests`.
- **Milestone 2 (Done):** Layer 2 (`Resolve`) with fixture-based parity tests covering all 7 core adapters (including `UIBundle`, `StaticResource`, URL-escaped `Layout` names, and Platform Event `__e` objects), plus `src/ForceSdr.Cli` (`registry` + `resolve` commands, portable Native-AOT binary).
- **Milestone 3 (Done):** Layer 3 (`Collections` / `ComponentSet` + `PackageManifest` + `ManifestResolver` with API `68.0` baseline) + `force-sdr manifest` (`generate` / `parse`), verified 1:1 in `CollectionsParityTests`.
- **Milestone 4 (Done):** Layer 4 (`Convert` / Source <-> MDAPI + ZIP + 6 core transformers) + `force-sdr convert` and `force-sdr stdio` JSON-RPC sidecar mode, verified 1:1 in `ConvertParityTests`.
- **Milestone 5 (Done):** Layer 5 (`Client` / minimal Metadata API SOAP client over `HttpClient`, unit-tested with mock HTTP + version-gated guards for `RunRelevantTests >= 66.0` and JWT SOAP `>= 68.0`).
- **Milestone 6 (Done):** Upstream parity gaps — `FileResponseBuilder` (`GetFileResponses()` on deploy & retrieve), multipart REST Metadata deploy (`deployRest`, REST `checkDeployStatus`, REST `deployRecentValidation`), and `ConvertOutputType.Merge` / `mergeWith` across all 6 transformers and `RetrieveToDirectoryAsync` (`merge: true`). `DigitalExperience` deferred to a later release.
- **Milestone 7 (Done):** GA `sourceBehaviorOptions` decomposition presets (`decomposeCustomLabels`, `decomposePermissionSet`, plus `Beta2` aliases) and `force-sdr client` (`list`, `deploy`, `retrieve`) CLI + `stdio` JSON-RPC integration with `--preset` support.
