# force-sdr-dotnet (`ForceSdr`)

A Native-AOT-friendly C#/.NET port of Salesforce's [`@salesforce/source-deploy-retrieve`](https://github.com/forcedotcom/source-deploy-retrieve) (upstream baseline: `13.18.0`, Apache-2.0 registry data embedded).

## Goals

- **Zero Node.js or third-party runtime dependencies** — pure `.NET 10 LTS` (`net10.0`) BCL library with an **API `68.0`** baseline (caller-configurable; no legacy `58.0` fallback).
- **Standalone Native-AOT sidecar (`src/ForceSdr.Cli`)** — single `force-sdr` CLI / stdio JSON-RPC binary so Node, Electron, Python, Go, and CI tools can use `ForceSdr` locally without Node's SDR package tree or a `.NET` runtime.
- **Native AOT & trim compatible** — `<IsAotCompatible>true</IsAotCompatible>` and `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>`, using `System.Text.Json` source generators (no reflection).
- **Fast XML & archive handling** — built on `System.Xml.Linq` / `XmlReader` and `System.IO.Compression.ZipArchive`.
- **Verified parity** — automated parity testing against official Node `@salesforce/source-deploy-retrieve` snapshots in `parity/`.

## Project Layout

```text
force-sdr-dotnet/
├── Directory.Build.props       # Shared TFM, nullable, warnings-as-errors
├── ForceSdr.sln                # Solution file
├── ARCHITECTURE.md             # 5-layer roadmap & SDR parity harness design
├── LICENSE                     # Apache-2.0 license
├── src/ForceSdr/
│   ├── ForceSdr.csproj         # Core library (embeds upstream registry JSON)
│   ├── Registry/               # Layer 1 (implemented): models, RegistryJsonContext, RegistryAccess
│   │   ├── EmbeddedRegistryData.cs
│   │   └── Data/               # metadataRegistry.json, stdValueSetRegistry.json, LICENSE.txt
│   ├── Resolve/                # Layer 2 (implemented): SourceComponent, ForceIgnore, MetadataResolver, 7 adapters
│   ├── Collections/            # Layer 3 (implemented): ComponentSet, PackageManifest, ManifestResolver
│   ├── Convert/                # Layer 4 (implemented): MetadataConverter, 8 transformers (incl. GA presets), ZIP/dir/merge output
│   └── Client/                 # Layer 5 (implemented): Metadata API SOAP + REST deploy client, FileResponse (HttpClient)
├── src/ForceSdr.Cli/           # Standalone Native-AOT CLI (registry, resolve, manifest, convert, client, stdio)
├── tests/ForceSdr.Tests/       # xUnit test suite
└── parity/                     # Node SDR parity harness & snapshots
```

## Prerequisites

Install the **.NET 10 SDK** from https://dotnet.microsoft.com/download/dotnet/10.0 (or via Homebrew cask for Microsoft's official macOS `.pkg`, which produces portable Native-AOT binaries):

```sh
brew install --cask dotnet-sdk@10
dotnet --list-sdks
```

## Build & Test

```sh
dotnet build ForceSdr.sln
dotnet test ForceSdr.sln
```
