# force-sdr-dotnet (`ForceSdr`)

A Native-AOT-friendly C#/.NET port of Salesforce's [`@salesforce/source-deploy-retrieve`](https://github.com/forcedotcom/source-deploy-retrieve) (upstream baseline: `13.18.0`, Apache-2.0 registry data embedded).

## Goals

- **Zero Node.js or third-party runtime dependencies** — pure `.NET 10 LTS` (`net10.0`) BCL library with an **API `68.0`** baseline (caller-configurable; no legacy `58.0` fallback).
- **Standalone Native-AOT sidecar (`src/ForceSdr.Cli`, planned)** — single `force-sdr` CLI / stdio JSON-RPC binary so Node, Electron, Python, Go, and CI tools can use `ForceSdr` locally without Node's SDR package tree or a `.NET` runtime.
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
│   ├── Resolve/                # (planned) SourceComponent, .forceignore, source adapters
│   ├── Collections/            # (planned) ComponentSet, package.xml read/write
│   ├── Convert/                # (planned) Source <-> MDAPI & ZIP transformers
│   └── Client/                 # (planned) Metadata API SOAP client (HttpClient)
├── src/ForceSdr.Cli/           # (planned) Standalone Native-AOT CLI & stdio JSON-RPC sidecar
├── tests/ForceSdr.Tests/       # xUnit test suite
└── parity/                     # Node SDR parity harness & snapshots
```

## Prerequisites

Install the **.NET 10 SDK** (or update `<TargetFramework>` in `Directory.Build.props` to match an installed SDK):

```sh
brew install --cask dotnet-sdk
dotnet --list-sdks
```

## Build & Test

```sh
dotnet build ForceSdr.sln
dotnet test ForceSdr.sln
```
