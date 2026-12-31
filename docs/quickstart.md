# C# Developer Quick Start

Practical recipes for using `ForceSdr` inside a `.NET 10` (`net10.0`) application. Each section stands on its own — pick only the layer you need.

> Looking for the standalone `force-sdr` binary or `stdio` JSON-RPC sidecar instead? See the [CLI section in README.md](../README.md#force-sdr-cli--stdio-sidecar).

---

## 1. Installation

`ForceSdr` has **zero third-party runtime dependencies** and targets `net10.0`.

**From [NuGet.org](https://www.nuget.org/packages/ForceSdr) (currently in preview):**

```sh
dotnet add package ForceSdr --prerelease
```

**From a local `.nupkg` (or GitHub Release download):**

```sh
dotnet pack src/ForceSdr/ForceSdr.csproj -c Release -o ./artifacts/nupkg
dotnet add package ForceSdr --source ./artifacts/nupkg
```

**From source (`<ProjectReference>`):**

```xml
<ItemGroup>
  <ProjectReference Include="..\force-sdr-dotnet\src\ForceSdr\ForceSdr.csproj" />
</ItemGroup>
```

---

## 2. Registry & `sfdx-project.json` Presets

Create a `RegistryAccess` once and reuse it across resolvers, `ComponentSet`, converters, and `MetadataApiClient`:

```csharp
using ForceSdr.Registry;

// Default embedded registry (API 68.0 baseline, upstream SDR 13.18.0)
var registry = new RegistryAccess();

// Or automatically load GA sourceBehaviorOptions presets from the nearest sfdx-project.json
var projectRegistry = RegistryAccess.FromProjectDirectory(projectRoot);

// Or enable GA decomposition presets explicitly
var presetRegistry = RegistryAccess.WithPresets(
    "decomposeCustomLabels",
    "decomposePermissionSet");

// Look up metadata type definitions
MetadataType apexClass = registry.GetTypeByName("ApexClass");
if (registry.TryGetTypeByName("CustomField", out MetadataType? customField))
{
    Console.WriteLine($"{customField.Name} (parent: {customField.ParentId})");
}
```

---

## 3. Resolving Source Files (with `.forceignore`)

`ComponentSet.FromSource` walks one or more package directories and honors `.forceignore` automatically:

```csharp
using ForceSdr.Collections;
using ForceSdr.Registry;
using ForceSdr.Resolve;

var registry = RegistryAccess.FromProjectDirectory(projectRoot);
ComponentSet components = ComponentSet.FromSource(new FromSourceOptions
{
    FsPaths = [Path.Combine(projectRoot, "force-app")],
    Registry = registry,
    UseFsForceIgnore = true
});

foreach (SourceComponent component in components.GetSourceComponents())
{
    Console.WriteLine($"{component.Type.Name}: {component.FullName}");
}
```

---

## 4. Manifests (`package.xml` & Destructive Changes)

Generate `package.xml` from source components or load an existing manifest (optionally matching it against local source paths):

```csharp
using ForceSdr.Collections;

// Generate package.xml (defaults to API 68.0)
components.ApiVersion = "68.0"; // optional override; SourceApiVersion takes precedence
string packageXml = components.GetPackageXml();
File.WriteAllText("manifest/package.xml", packageXml);

// Emit destructiveChangesPost.xml if the set contains destructive entries
string destructiveXml = components.GetPackageXml(
    indentation: 4,
    destructiveType: DestructiveChangesType.Post);

// Load an existing package.xml and resolve matching local source files
ComponentSet fromManifest = ComponentSet.FromManifest(new FromManifestOptions
{
    ManifestPath = "manifest/package.xml",
    ResolveSourcePaths = ["force-app"],
    Registry = registry
});
```

---

## 5. Converting Source ↔ Metadata API

### Source → Metadata API (ZIP file or in-memory buffer)

```csharp
using ForceSdr.Convert;
using ForceSdr.Resolve;

var converter = new MetadataConverter(registry);

// Write a deployable ZIP archive to disk
ConvertResult zipFile = converter.Convert(
    components,
    MetadataFormat.Metadata,
    new ConvertOutputOptions
    {
        Type = ConvertOutputType.Zip,
        OutputZipPath = "artifacts/deploy.zip"
    });

// Or keep it entirely in memory (omit OutputZipPath and OutputDirectory)
ConvertResult inMemoryZip = converter.Convert(
    components,
    MetadataFormat.Metadata,
    new ConvertOutputOptions { Type = ConvertOutputType.Zip });

byte[]? zipBytes = inMemoryZip.ZipBuffer;
```

### Metadata API → Source (new directory or in-place merge)

```csharp
// Extract/convert into a fresh directory
converter.Convert(
    mdapiComponents,
    MetadataFormat.Source,
    new ConvertOutputOptions
    {
        Type = ConvertOutputType.Directory,
        OutputDirectory = "output/source"
    });

// Or merge in-place into existing split package directories (preserves untouched
// CustomLabels, multi-fragment Profile entries, and parent CustomObject XML)
ComponentSet localSet = ComponentSet.FromSource(new FromSourceOptions
{
    FsPaths = ["force-app"],
    Registry = registry
});

converter.Convert(
    mdapiComponents,
    MetadataFormat.Source,
    new ConvertOutputOptions
    {
        Type = ConvertOutputType.Merge,
        MergeWith = localSet,
        DefaultDirectory = "force-app"
    });
```

---

## 6. Calling Salesforce Metadata API (`MetadataApiClient`)

`ForceSdr` stays decoupled from OAuth and CLI token storage. Pass any instance URL and token (static or refreshable delegate) through `StaticMetadataConnection` or your own `IMetadataConnection`.

### Connection & shared `HttpClient`

```csharp
using ForceSdr.Client;

var instanceUrl = new Uri("https://example.my.salesforce.com");

// Option A: Static access token (e.g., from an environment variable)
string accessToken = Environment.GetEnvironmentVariable("SF_ACCESS_TOKEN")
    ?? throw new InvalidOperationException("Set SF_ACCESS_TOKEN.");

var connection = new StaticMetadataConnection(instanceUrl, accessToken, apiVersion: "68.0");

// Option B: Refreshable async token delegate
var refreshableConnection = new StaticMetadataConnection(
    instanceUrl,
    tokenProvider: async ct => await myTokenStore.GetFreshAccessTokenAsync(ct),
    apiVersion: "68.0");

// Reuse your app's HttpClient (e.g., from IHttpClientFactory).
// Passing an HttpClient means ForceSdr does NOT dispose it when the client is disposed.
using var client = new MetadataApiClient(refreshableConnection, httpClient, registry);
```

### List metadata

`ListMetadataAsync` automatically batches queries into Salesforce's 3-query-per-call limit:

```csharp
IReadOnlyList<FileProperties> items = await client.ListMetadataAsync([
    new ListMetadataQuery("ApexClass"),
    new ListMetadataQuery("ApexTrigger"),
    new ListMetadataQuery("CustomObject"),
    new ListMetadataQuery("ReportFolder")
]);
```

### Deploy (SOAP or multipart REST) with progress & diagnostics

```csharp
var progress = new Progress<DeployStatus>(status =>
    Console.WriteLine($"[{status.Status}] {status.NumberComponentsDeployed}/{status.NumberComponentsTotal}"));

DeployOperationResult deployResult = await client.DeployAsync(
    components,
    new DeployOptions
    {
        CheckOnly = true,
        UseRest = true, // multipart REST deploy; omit/false for SOAP
        TestLevel = TestLevel.NoTestRun
    },
    progress: progress,
    cancellationToken: cancellationToken);

// Inspect per-file results (Created / Changed / Deleted / Failed)
foreach (FileResponse file in deployResult.GetFileResponses(projectRoot))
{
    Console.WriteLine($"{file.State}: {file.Type} {file.FullName} ({file.FilePath})");
}

// Inspect structured compiler/LWC/Aura failure diagnostics
foreach (ComponentDiagnostic diagnostic in deployResult.GetDiagnostics())
{
    Console.WriteLine($"{diagnostic.ProblemType}: {diagnostic.Error} @ {diagnostic.FilePath}");
}
```

### Retrieve directly into Source format (with in-place merge)

```csharp
RetrieveOperationResult retrieveResult = await client.RetrieveToDirectoryAsync(
    components,
    outputDirectory: Path.Combine(projectRoot, "force-app"),
    format: MetadataFormat.Source,
    cancellationToken: cancellationToken,
    merge: true);

foreach (FileResponse file in retrieveResult.GetFileResponses())
{
    Console.WriteLine($"{file.State}: {file.Type} {file.FullName}");
}
```

> **API version guards:** `TestLevel.RunRelevantTests` requires API `>= 66.0`, and JWT access tokens over SOAP require API `>= 68.0`.

---

## 7. Native-AOT & Trimming

`ForceSdr` is marked `<IsAotCompatible>true</IsAotCompatible>` and `<EnableTrimAnalyzer>true</EnableTrimAnalyzer>`, using `System.Text.Json` source generators with zero reflection. You can reference it directly from `<PublishAot>true</PublishAot>` or trimmed `.NET 10` apps without extra linker roots or suppression warnings.
