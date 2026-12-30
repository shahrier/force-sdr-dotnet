# SDR Parity Harness

This directory runs fixtures and registry lookups through the official `@salesforce/source-deploy-retrieve` package (pinned to match `EmbeddedRegistryData.UpstreamSdrVersion`) and emits deterministic JSON snapshots consumed by `tests/ForceSdr.Tests/`.

## Setup & Regenerate Snapshots

```sh
cd parity
npm install
npm run all
```

Individual scripts:
- `npm run registry` — writes `parity/snapshots/registry.json`
- `npm run resolve` — writes `parity/snapshots/resolve.json`
- `npm run collections` — writes `parity/snapshots/collections.json`
- `npm run convert` — writes `parity/snapshots/convert.json`

## Verified Parity Areas

- `RegistryAccess` metadata type resolution, aliases, child types, suffixes, folder content types, enrichment types, and `StandardValueSet` names (Layer 1 — implemented)
- `MetadataResolver` / `SourceComponent` resolution across all 7 core adapters (including `.forceignore`, `UIBundle`, `StaticResource`, URL-escaped `Layout` names, Platform Event `__e` objects, child-only `CustomObject`, and `CustomLabel` filtering) (Layer 2 — implemented)
- `ComponentSet`, `ManifestResolver`, `PackageManifest` (`package.xml` and `destructiveChanges*.xml`) generation and parsing (Layer 3 — implemented)
- `MetadataConverter` bidirectional Source <-> MDAPI conversion and ZIP archives (including decomposed `CustomObject`, `CustomLabels`, `StaticResource` zip/unzip, and `UIBundle`) (Layer 4 — implemented)

See [../ARCHITECTURE.md](../ARCHITECTURE.md) for details.
