# force-sdr-dotnet (`ForceSdr`)

[![CI](https://img.shields.io/github/actions/workflow/status/shahrier/force-sdr-dotnet/ci.yml?branch=main&label=CI)](https://github.com/shahrier/force-sdr-dotnet/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/ForceSdr?label=NuGet)](https://www.nuget.org/packages/ForceSdr)
[![License](https://img.shields.io/github/license/shahrier/force-sdr-dotnet)](https://github.com/shahrier/force-sdr-dotnet/blob/main/LICENSE)

A Native-AOT-friendly C#/.NET 10 port of Salesforce's [`@salesforce/source-deploy-retrieve`](https://github.com/forcedotcom/source-deploy-retrieve) (baseline: `13.18.0`, API `68.0` default, Apache-2.0). Ships with **zero third-party runtime dependencies**, `System.Text.Json` source generation (`<IsAotCompatible>true</IsAotCompatible>`), DTD-prohibited XML parsing, zip-slip protection, token redaction, and snapshot parity tests in [`parity/`](https://github.com/shahrier/force-sdr-dotnet/blob/main/parity/README.md).

## Why ForceSdr?

Salesforce's official SDR library is Node.js-only. `ForceSdr` brings the same core source/MDAPI engine to `.NET 10` as a small, self-contained library and Native-AOT executable — built for developers who want a lighter runtime footprint without pulling in Node.js or the Salesforce CLI dependency tree.

- **Native `.NET 10` library with zero third-party dependencies** — embed Salesforce metadata workflows directly in C# apps, tools, and CI.
- **Single Native-AOT sidecar (`force-sdr`)** — call from Node, Electron, Python, Go, or shell scripts over CLI or concurrent `stdio` JSON-RPC with no `.NET` runtime required.
- **Focused, verifiable core** — decoupled from CLI auth/org storage (bring your own token and `HttpClient`), with behavior checked against official `@salesforce/source-deploy-retrieve` parity snapshots.

## C# Library Quick Start

Install from [NuGet.org](https://www.nuget.org/packages/ForceSdr) (`net10.0`):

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

See **[docs/quickstart.md](https://github.com/shahrier/force-sdr-dotnet/blob/main/docs/quickstart.md)** for full recipes (presets, `.forceignore`, manifests, Source ↔ MDAPI conversion, in-place merge, SOAP/REST `MetadataApiClient`, refreshable tokens, progress, and diagnostics).

## Standalone `force-sdr` Binary (No `.NET` Runtime Required)

Download a prebuilt Native-AOT executable (`osx-arm64`, `linux-x64`, `win-x64`) from [GitHub Releases](https://github.com/shahrier/force-sdr-dotnet/releases) for Node, Electron, Python, Go, or CI tools:

```sh
force-sdr --version
force-sdr resolve force-app --expand-children --relative-to .
force-sdr manifest generate force-app --api-version 68.0 --preset decomposeCustomLabels
force-sdr convert force-app --format metadata --output-zip deploy.zip

# Metadata API client (tokens via env var or stdin — never argv)
export SF_INSTANCE_URL="https://example.my.salesforce.com"
export SF_ACCESS_TOKEN="<token>"
force-sdr client list --type ApexClass --type ReportFolder
force-sdr client deploy force-app --check-only --rest
force-sdr client quick-deploy --validation-id 0Af... [--rest]
force-sdr client cancel-deploy --deploy-id 0Af...
force-sdr client retrieve --output-dir force-app --include ApexClass:AccountService --merge
```

Persistent `force-sdr stdio` mode multiplexes concurrent requests by `id` over a single keep-alive HTTP client with automatic gzip decompression:

```json
{"id":"1","method":"version"}
{"id":"2","method":"registry.lookup","params":{"name":"CustomLabels","presets":["decomposeCustomLabels"]}}
{"id":"3","method":"shutdown"}
```

RPC methods: `version`, `registry.lookup`, `registry.suffix`, `registry.standardValueSets`, `resolve`, `manifest.generate`, `manifest.parse`, `convert`, `client.list`, `client.deploy`, `client.quickDeploy`, `client.cancelDeploy`, `client.retrieve`, and `shutdown`.

## Benchmarks

Measured against Node `@salesforce/source-deploy-retrieve@13.18.0` / `jsforce` on a Salesforce API `68.0` sandbox using a single multiplexed `force-sdr stdio` worker (gzip + HTTP keep-alive):

| Workload | `force-sdr` | Node SDR / `jsforce` | Speedup |
| --- | ---: | ---: | ---: |
| `listMetadata` (`ApexClass`, 9,241 items) | `940 ms` | `6,243 ms` | **6.64× faster** |
| Warm sequential `listMetadata` (7 types, 14,646 items) | `5,017 ms` | `9,633 ms` | **1.92× faster** |
| Concurrent 12-type burst (11,288 items) | `1,686 ms` | `2,363 ms` | **1.40× faster** |
| Parallel dual-side retrieve (161 files × 2) | `9,172 ms` | `10,390 ms` | **1.13× faster** |
| Multi-type MDAPI ZIP convert (21 components, 161 files) | `91.2 ms` | `125.7 ms` | **1.38× faster** |

## Capabilities & Scope

- **Registry (`ForceSdr.Registry`):** embedded `metadataRegistry.json` / `stdValueSetRegistry.json`, `RegistryAccess`, and GA `sourceBehaviorOptions` presets (`decomposeCustomLabels` / `Beta2`, `decomposePermissionSet` / `Beta2`).
- **Resolve (`ForceSdr.Resolve`):** `MetadataResolver`, `SourceComponent`, `.forceignore`, `FileSystem`/`Virtual`/`Zip` trees, and 7 core adapters (`StaticResource`, decomposed `CustomObject`, `__e` Platform Events, URL-escaped `Layout`, `UIBundle`).
- **Collections (`ForceSdr.Collections`):** `ComponentSet`, `PackageManifest` (`package.xml` / `destructiveChanges*.xml`), `ManifestResolver`, wildcards, and API `68.0` rules.
- **Convert (`ForceSdr.Convert`):** bidirectional Source ↔ MDAPI conversion (directory, ZIP, in-memory buffer, in-place `Merge`) with 8 transformers (including multi-fragment `Profile` and GA presets).
- **Client (`ForceSdr.Client`):** SOAP 1.1 + multipart REST Metadata API client (`ListMetadataAsync`, `DeployAsync`, `CancelDeployAsync`, `DeployRecentValidationAsync`, `RetrieveToDirectoryAsync`, `FileResponseBuilder`, retries, `RunRelevantTests >= 66.0`, JWT SOAP `>= 68.0`).
- **Companion Binary (`ForceSdr.Cli`):** one-shot CLI and concurrent multiplexed `stdio` JSON-RPC sidecar.

### Out of Scope / Deferred

- **Specialty adapters & transformers:** `DigitalExperience`, `Enrichment`, `ComputeApp` *(the API `68.0` manifest version floor is implemented)*, `D360`, and `PartialDecomposed`.
- **Legacy/beta-only registry presets:** `decomposeCustomLabelsBeta`, `decomposePermissionSetBeta`, `decomposeExternalServiceRegistrationBeta`, `decomposeSharingRulesBeta`, and `decomposeWorkflowBeta`.
- **Intentional design boundaries:** decoupled from OAuth/org-alias storage (`IMetadataConnection` instead of `@salesforce/core`), no `SourceTracking`, and no `ComponentSet.FromConnection` builder sugar yet (callers compose `ListMetadataAsync` + `ComponentSet` directly).

## Developing & Building from Source

Building or contributing requires the **.NET 10 SDK** ([download](https://dotnet.microsoft.com/download/dotnet/10.0), or `brew install --cask dotnet-sdk@10` on macOS). On Linux, Native-AOT publishing also requires `clang` and `zlib1g-dev`.

```sh
dotnet build ForceSdr.sln -c Release
dotnet test ForceSdr.sln -c Release --no-build
dotnet pack src/ForceSdr/ForceSdr.csproj -c Release --no-build -o ./artifacts/nupkg
dotnet publish src/ForceSdr.Cli/ForceSdr.Cli.csproj -c Release -r osx-arm64 -o ./artifacts/cli
```

### Repository Layout

```text
force-sdr-dotnet/
├── .github/workflows/    # Cross-platform CI & tagged release workflows
├── docs/                 # C# quick-start recipes
├── parity/               # Node SDR parity harness & snapshots
├── src/
│   ├── ForceSdr/         # 5-layer zero-dependency core library
│   └── ForceSdr.Cli/     # Native-AOT CLI & multiplexed stdio sidecar
├── tests/ForceSdr.Tests/ # xUnit unit, security & parity tests
├── ARCHITECTURE.md       # Design details & API baseline
├── CHANGELOG.md          # Release history
├── Directory.Build.props # Shared TFM, version & NuGet metadata
├── ForceSdr.sln          # Solution file
└── LICENSE               # Apache-2.0 license
```

See [ARCHITECTURE.md](https://github.com/shahrier/force-sdr-dotnet/blob/main/ARCHITECTURE.md) for design details, [CHANGELOG.md](https://github.com/shahrier/force-sdr-dotnet/blob/main/CHANGELOG.md) for release history, and [parity/README.md](https://github.com/shahrier/force-sdr-dotnet/blob/main/parity/README.md) for regenerating upstream snapshots.
