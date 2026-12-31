# Upstream Registry Data Provenance

The JSON registry files and license in this directory were copied verbatim from:

- **Package:** `@salesforce/source-deploy-retrieve`
- **Version:** `13.18.0`
- **Repository:** https://github.com/forcedotcom/source-deploy-retrieve
- **License:** Apache-2.0 (see [LICENSE.txt](LICENSE.txt))

Files:
- `metadataRegistry.json` (from `lib/src/registry/metadataRegistry.json`)
- `stdValueSetRegistry.json` (from `lib/src/registry/stdValueSetRegistry.json`)
- `Presets/decomposeCustomLabels.json` (from `lib/src/registry/presets/decomposeCustomLabels.json`)
- `Presets/decomposePermissionSet.json` (from `lib/src/registry/presets/decomposePermissionSet.json`)
- `LICENSE.txt` (from `LICENSE.txt`)

To refresh these files for a newer Salesforce API version, copy them from the updated `@salesforce/source-deploy-retrieve` release, update `EmbeddedRegistryData.UpstreamSdrVersion`, and run the SDR parity suite in `parity/`.
