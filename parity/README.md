# SDR Parity Harness

This directory runs fixtures and registry lookups through the official `@salesforce/source-deploy-retrieve` package (pinned to match `EmbeddedRegistryData.UpstreamSdrVersion`) and emits deterministic JSON snapshots consumed by `tests/ForceSdr.Tests/`.

## Setup & Regenerate Snapshots

```sh
cd parity
npm install
npm run registry
```

`npm run registry` writes `parity/snapshots/registry.json`.

## Verified Parity Areas

- `RegistryAccess` metadata type resolution, aliases, child types, suffixes, folder content types, enrichment types, and `StandardValueSet` names (Layer 1 — implemented)
- `ComponentSet` / `SourceComponent` resolution (including `.forceignore`, `UIBundle`, `StaticResource`, URL-escaped `Layout` names, and Platform Event `__e` objects) (planned)
- `package.xml` generation and parsing (planned)
- Source Format <-> MDAPI conversion and zip structure (planned)

See [../ARCHITECTURE.md](../ARCHITECTURE.md) for details.
