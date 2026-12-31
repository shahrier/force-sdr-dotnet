# force-sdr-dotnet (`ForceSdr`)

[![CI](https://img.shields.io/github/actions/workflow/status/shahrier/force-sdr-dotnet/ci.yml?branch=main&label=CI)](https://github.com/shahrier/force-sdr-dotnet/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/ForceSdr?label=NuGet)](https://www.nuget.org/packages/ForceSdr)
[![License](https://img.shields.io/github/license/shahrier/force-sdr-dotnet)](https://github.com/shahrier/force-sdr-dotnet/blob/main/LICENSE)

A Native-AOT-friendly C#/.NET 10 port of Salesforce's [`@salesforce/source-deploy-retrieve`](https://github.com/forcedotcom/source-deploy-retrieve) (upstream baseline: `13.18.0`, Apache-2.0 registry data embedded).

- **Target framework:** `.NET 10 LTS` (`net10.0`)
- **Salesforce API baseline:** `68.0` (Winter '27, caller-configurable; no legacy `58.0` fallback)
- **Runtime dependencies:** **Zero** third-party packages in `src/ForceSdr` and `src/ForceSdr.Cli`
- **License:** [Apache-2.0](https://github.com/shahrier/force-sdr-dotnet/blob/main/LICENSE)

## Why ForceSdr?

- **Pure `.NET 10` BCL library** — embed directly in .NET tools, CI pipelines, and services without Node.js or npm's dependency tree.
- **Standalone Native-AOT sidecar (`force-sdr`)** — single executable supporting one-shot `--json` commands and persistent newline-delimited JSON-RPC (`force-sdr stdio`) so Node, Electron, Python, Go, and CI tools can reuse one fast local process with no `.NET` runtime required.
- **AOT & trim safe** — `<IsAotCompatible>true</IsAotCompatible>`, `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>`, and `System.Text.Json` source generation throughout (no reflection).
- **Safe by default** — DTD-prohibited XML parsing, path-traversal / zip-slip containment checks, token redaction in error messages, and `--access-token-env` / `--access-token-stdin` auth (never argv).
- **Parity tested** — automated test suite verified against snapshots generated from official Node `@salesforce/source-deploy-retrieve@13.18.0` in [`parity/`](https://github.com/shahrier/force-sdr-dotnet/blob/main/parity/README.md).

## What's Implemented (`v0.1.0`)

1. **Registry (`ForceSdr.Registry`)** — embedded `metadataRegistry.json` and `stdValueSetRegistry.json`, `RegistryAccess`, `StandardValueSetRegistry`, and GA `sourceBehaviorOptions` decomposition presets (`decomposeCustomLabels` / `decomposeCustomLabelsBeta2` and `decomposePermissionSet` / `decomposePermissionSetBeta2`).
2. **Resolve (`ForceSdr.Resolve`)** — `MetadataResolver`, `SourceComponent`, `ForceIgnore` (`.forceignore`), `ITreeContainer` (`FileSystem`, `Virtual`, `Zip`), and 7 core adapters (including `StaticResource`, decomposed `CustomObject`, Platform Event `__e`, URL-escaped `Layout` filenames, and `UIBundle`).
3. **Collections (`ForceSdr.Collections`)** — `ComponentSet`, `PackageManifest` (`package.xml` / `destructiveChanges*.xml`), `ManifestResolver`, URL-encoded/decoded key matching, wildcard filtering, and API `68.0` version-gated rules.
4. **Convert (`ForceSdr.Convert`)** — bidirectional Source ↔ Metadata API conversion to directory, `ZipArchive`/in-memory buffer, or in-place `ConvertOutputType.Merge`, with 8 transformers (`Default`, `Decomposed`, `NonDecomposed`, `StaticResource`, `UiBundle`, `Profile` multi-fragment merge, `DecomposedLabels`, `DecomposedPermissionSet`).
5. **Client (`ForceSdr.Client`)** — minimal Metadata API SOAP 1.1 + multipart REST deploy client over `HttpClient` (`ListMetadataAsync`, `DeployAsync` SOAP/REST, `CancelDeployAsync`, `DeployRecentValidationAsync`, `RetrieveAsync`, `RetrieveToDirectoryAsync` with `merge: true`, `FileResponseBuilder`, transient retry backoff, `RunRelevantTests >= 66.0`, and JWT SOAP `>= 68.0` guards).
6. **Companion Binary (`ForceSdr.Cli`)** — Native-AOT `force-sdr` CLI (`registry`, `resolve`, `manifest`, `convert`, `client`, and `stdio` JSON-RPC).

### Deferred / Out of Scope for `v0.1.0`

- **Specialty adapters & transformers:** `DigitalExperience`, `Enrichment`, `ComputeApp` *(the API `68.0` manifest version floor is implemented)*, `D360`, and `PartialDecomposed`.
- **Legacy/beta-only registry presets:** `decomposeCustomLabelsBeta`, `decomposePermissionSetBeta`, `decomposeExternalServiceRegistrationBeta`, `decomposeSharingRulesBeta`, and `decomposeWorkflowBeta` *(GA presets `decomposeCustomLabels` / `Beta2` and `decomposePermissionSet` / `Beta2` are implemented)*.
- **Intentional design boundaries:** decoupled from OAuth/org-alias storage (`IMetadataConnection` instead of `@salesforce/core`), no `SourceTracking`, and no `ComponentSet.FromConnection` builder sugar yet (callers compose `ListMetadataAsync` + `ComponentSet` directly).

## Quick Start

Install from [NuGet.org](https://www.nuget.org/packages/ForceSdr) or reference [ForceSdr.csproj](https://github.com/shahrier/force-sdr-dotnet/blob/main/src/ForceSdr/ForceSdr.csproj) directly:

```sh
dotnet add package ForceSdr
```

```csharp
using ForceSdr.Collections;
using ForceSdr.Registry;

var registry = RegistryAccess.FromProjectDirectory(".");
ComponentSet components = ComponentSet.FromSource(new FromSourceOptions
{
    FsPaths = ["force-app"],
    Registry = registry
});
string packageXml = components.GetPackageXml(); // API 68.0 baseline
```

For full C# app recipes (presets, `.forceignore`, manifests, Source ↔ MDAPI conversion, in-place merge, `MetadataApiClient` SOAP/REST deploys, refreshable tokens, `IHttpClientFactory`, progress, and diagnostics), see **[docs/quickstart.md](https://github.com/shahrier/force-sdr-dotnet/blob/main/docs/quickstart.md)**.

## `force-sdr` CLI & `stdio` Sidecar

One-shot commands emit JSON on stdout (errors as JSON on stderr):

```sh
force-sdr --version
force-sdr registry lookup ApexClass
force-sdr resolve force-app --expand-children --relative-to .
force-sdr manifest generate force-app --api-version 68.0 --preset decomposeCustomLabels
force-sdr convert force-app --format metadata --output-zip deploy.zip

# Metadata API client (pass tokens via env var or stdin — never argv)
export SF_INSTANCE_URL="https://example.my.salesforce.com"
export SF_ACCESS_TOKEN="<token>"
force-sdr client list --type ApexClass --type ReportFolder
force-sdr client deploy force-app --check-only --rest
force-sdr client quick-deploy --validation-id 0Af... [--rest]
force-sdr client cancel-deploy --deploy-id 0Af...
force-sdr client retrieve --output-dir force-app --include ApexClass:AccountService --merge
```

Persistent `stdio` mode multiplexes concurrent requests by `id` over a single shared keep-alive HTTP client with automatic gzip decompression. Write newline-delimited JSON-RPC requests on stdin and read one JSON response line per `id` on stdout:

```json
{"id":"1","method":"version"}
{"id":"2","method":"registry.lookup","params":{"name":"CustomLabels","presets":["decomposeCustomLabels"]}}
{"id":"3","method":"shutdown"}
```

Supported RPC methods: `version`, `registry.lookup`, `registry.suffix`, `registry.standardValueSets`, `resolve`, `manifest.generate`, `manifest.parse`, `convert`, `client.list`, `client.deploy`, `client.quickDeploy`, `client.cancelDeploy`, `client.retrieve`, and `shutdown`.

## Benchmarks

Measured against Node `@salesforce/source-deploy-retrieve@13.18.0` / `jsforce` on a Salesforce API `68.0` sandbox using a single multiplexed `force-sdr stdio` worker (gzip + HTTP keep-alive):

| Workload | `force-sdr` | Node SDR / `jsforce` | Speedup |
| --- | ---: | ---: | ---: |
| `listMetadata` (`ApexClass`, 9,241 items) | `940 ms` | `6,243 ms` | **6.64× faster** |
| Warm sequential `listMetadata` (7 types, 14,646 items) | `5,017 ms` | `9,633 ms` | **1.92× faster** |
| Concurrent 12-type burst (11,288 items) | `1,686 ms` | `2,363 ms` | **1.40× faster** |
| Parallel dual-side retrieve (161 files × 2) | `9,172 ms` | `10,390 ms` | **1.13× faster** |
| Multi-type MDAPI ZIP convert (21 components, 161 files) | `91.2 ms` | `125.7 ms` | **1.38× faster** |

## Prerequisites

Install the **.NET 10 SDK** from https://dotnet.microsoft.com/download/dotnet/10.0 (on macOS, Microsoft's official `.pkg` or cask produces portable Native-AOT binaries):

```sh
brew install --cask dotnet-sdk@10
dotnet --list-sdks
```

On Linux, Native-AOT publishing also requires `clang` and `zlib1g-dev`.

## Build, Test, Pack & Native-AOT Publish

```sh
dotnet build ForceSdr.sln -c Release
dotnet test ForceSdr.sln -c Release --no-build
dotnet pack src/ForceSdr/ForceSdr.csproj -c Release --no-build -o ./artifacts/nupkg
dotnet publish src/ForceSdr.Cli/ForceSdr.Cli.csproj -c Release -r osx-arm64 -o ./artifacts/cli
```

Supported Native-AOT runtime identifiers: `osx-arm64`, `osx-x64`, `linux-x64`, `win-x64`.

## Project Layout

```text
force-sdr-dotnet/
├── .github/workflows/          # Cross-platform CI & tagged release workflows
├── Directory.Build.props       # Shared TFM, nullable, warnings-as-errors, v0.1.0 metadata
├── ForceSdr.sln                # Solution file
├── ARCHITECTURE.md             # 5-layer design, API baseline, & milestones
├── LICENSE                     # Apache-2.0 license
├── docs/
│   └── quickstart.md           # Recipe-based C# developer guide
├── src/ForceSdr/               # Core library (zero third-party runtime dependencies)
│   ├── Registry/               # Layer 1: embedded registries, presets, RegistryJsonContext
│   ├── Resolve/                # Layer 2: SourceComponent, ForceIgnore, MetadataResolver, 7 adapters
│   ├── Collections/            # Layer 3: ComponentSet, PackageManifest, ManifestResolver
│   ├── Convert/                # Layer 4: MetadataConverter, 8 transformers, ZIP/dir/merge output
│   └── Client/                 # Layer 5: SOAP + REST Metadata API client, FileResponseBuilder
├── src/ForceSdr.Cli/           # Standalone Native-AOT CLI & stdio JSON-RPC sidecar
├── tests/ForceSdr.Tests/       # xUnit unit & parity test suite
└── parity/                     # Node SDR parity harness & snapshots
```

See [ARCHITECTURE.md](https://github.com/shahrier/force-sdr-dotnet/blob/main/ARCHITECTURE.md) for the full design and [parity/README.md](https://github.com/shahrier/force-sdr-dotnet/blob/main/parity/README.md) for regenerating upstream SDR snapshots.
