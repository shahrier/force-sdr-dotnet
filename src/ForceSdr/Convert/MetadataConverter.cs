using System.IO.Compression;
using ForceSdr.Collections;
using ForceSdr.Convert.Transformers;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Convert;

/// <summary>
/// Converts Salesforce metadata components bidirectionally between Source Format and Metadata API (MDAPI) format.
/// Mirrors <c>MetadataConverter</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class MetadataConverter
{
    public const string PackageXmlFileName = "package.xml";
    public const string DestructiveChangesPreFileName = "destructiveChangesPre.xml";
    public const string DestructiveChangesPostFileName = "destructiveChangesPost.xml";
    public const string DefaultPackagePrefix = "metadataPackage";

    private readonly RegistryAccess _registry;

    public MetadataConverter(RegistryAccess? registry = null)
    {
        _registry = registry ?? new RegistryAccess();
    }

    public ConvertResult Convert(
        ComponentSet components,
        MetadataFormat targetFormat,
        ConvertOutputOptions output)
    {
        ArgumentNullException.ThrowIfNull(components);
        ArgumentNullException.ThrowIfNull(output);

        if (output.Type == ConvertOutputType.Merge && targetFormat == MetadataFormat.Metadata)
        {
            throw new ConversionException("Merge convert for metadata target format currently unsupported");
        }

        if (!string.IsNullOrEmpty(output.PackageName))
        {
            components.FullName = output.PackageName;
        }

        var context = new ConvertContext();
        var factory = new MetadataTransformerFactory(_registry, context);
        var pending = new OrderedDictionary<string, WriteInfo>(StringComparer.Ordinal);
        bool isMerge = output.Type == ConvertOutputType.Merge;

        string? defaultMergeDir = null;
        if (isMerge)
        {
            string? rawDefaultDir = output.DefaultDirectory ?? output.OutputDirectory;
            if (string.IsNullOrEmpty(rawDefaultDir))
            {
                throw new ArgumentException(
                    "DefaultDirectory or OutputDirectory must be specified when Type is Merge.",
                    nameof(output));
            }

            defaultMergeDir = Path.GetFullPath(rawDefaultDir);
        }

        if (targetFormat == MetadataFormat.Metadata)
        {
            pending[PackageXmlFileName] = WriteInfo.FromUtf8(PackageXmlFileName, components.GetPackageXml());
            foreach (DestructiveChangesType phase in components.GetTypesOfDestructiveChanges())
            {
                string fileName = phase == DestructiveChangesType.Pre
                    ? DestructiveChangesPreFileName
                    : DestructiveChangesPostFileName;
                pending[fileName] = WriteInfo.FromUtf8(fileName, components.GetPackageXml(4, phase));
            }
        }

        foreach (SourceComponent component in components.GetSourceComponents())
        {
            if (!component.IsAddressable || component.IsMarkedForDelete)
            {
                continue;
            }

            IMetadataTransformer transformer = factory.GetTransformer(component);
            if (targetFormat == MetadataFormat.Metadata)
            {
                AddWrites(pending, transformer.ToMetadataFormat(component), allowAbsolutePaths: false);
            }
            else if (isMerge)
            {
                List<SourceComponent> mergeTargets = output.MergeWith is null
                    ? []
                    : output.MergeWith.GetSourceComponents(new MetadataMember(component.FullName, component.Type.Name)).ToList();

                if (mergeTargets.Count > 0)
                {
                    foreach (SourceComponent mergeWith in mergeTargets)
                    {
                        AddWrites(pending, transformer.ToSourceFormat(component, mergeWith, output.MergeWith), allowAbsolutePaths: true);
                    }
                }
                else
                {
                    AddWrites(pending, transformer.ToSourceFormat(component, mergeWith: null, output.MergeWith), allowAbsolutePaths: true);
                }
            }
            else
            {
                AddWrites(pending, transformer.ToSourceFormat(component), allowAbsolutePaths: false);
            }
        }

        if (targetFormat == MetadataFormat.Metadata)
        {
            AddWrites(pending, DecomposedMetadataTransformer.FinalizeRecomposition(context), allowAbsolutePaths: false);
            AddWrites(pending, ProfileMetadataTransformer.FinalizeProfileMetadata(context), allowAbsolutePaths: false);
            AddWrites(pending, DecomposedLabelsTransformer.FinalizeDecomposedLabels(context), allowAbsolutePaths: false);
            AddWrites(pending, DecomposedPermissionSetTransformer.FinalizeDecomposedPermissionSets(context), allowAbsolutePaths: false);
        }
        else if (isMerge)
        {
            AddWrites(
                pending,
                NonDecomposedMetadataTransformer.FinalizeNonDecomposition(context, output.MergeWith, defaultMergeDir),
                allowAbsolutePaths: true);
            AddWrites(
                pending,
                ProfileMetadataTransformer.FinalizeProfileSourceMerge(context, defaultMergeDir!),
                allowAbsolutePaths: true);
        }
        else
        {
            AddWrites(pending, NonDecomposedMetadataTransformer.FinalizeNonDecomposition(context), allowAbsolutePaths: false);
        }

        return output.Type switch
        {
            ConvertOutputType.Zip => WriteToZip(pending, output),
            ConvertOutputType.Merge => WriteMergeToDisk(pending, defaultMergeDir!),
            _ => WriteToDirectory(pending, output)
        };
    }

    public Task<ConvertResult> ConvertAsync(
        ComponentSet components,
        MetadataFormat targetFormat,
        ConvertOutputOptions output,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Convert(components, targetFormat, output));
    }

    private static void AddWrites(
        OrderedDictionary<string, WriteInfo> pending,
        IReadOnlyList<WriteInfo> writes,
        bool allowAbsolutePaths)
    {
        foreach (WriteInfo info in writes)
        {
            if (allowAbsolutePaths && Path.IsPathRooted(info.OutputPath))
            {
                string fullPath = Path.GetFullPath(info.OutputPath);
                pending[fullPath] = info with { OutputPath = fullPath };
                continue;
            }

            string key = NormalizeRelativeEntryPath(info.OutputPath);
            pending[key] = info with { OutputPath = key };
        }
    }

    private static ConvertResult WriteMergeToDisk(
        OrderedDictionary<string, WriteInfo> pending,
        string defaultDirectory)
    {
        Directory.CreateDirectory(defaultDirectory);
        string rootFull = Path.GetFullPath(defaultDirectory);
        string rootPrefix = rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var written = new List<string>(pending.Count);

        foreach ((string entryPath, WriteInfo info) in pending)
        {
            string fullDest;
            if (Path.IsPathRooted(entryPath))
            {
                fullDest = Path.GetFullPath(entryPath);
            }
            else
            {
                fullDest = Path.GetFullPath(Path.Combine(rootFull, entryPath.Replace('/', Path.DirectorySeparatorChar)));
                if (!fullDest.StartsWith(rootPrefix, StringComparison.Ordinal))
                {
                    throw new ConversionException(
                        $"The write path '{fullDest}' resolves outside the root destination '{rootFull}'.");
                }
            }

            string? parentDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            using Stream source = info.OpenSource();
            using FileStream target = File.Create(fullDest);
            source.CopyTo(target);
            written.Add(fullDest);
        }

        return new ConvertResult(rootFull, ZipBuffer: null, written.Count, written);
    }

    private static ConvertResult WriteToZip(
        OrderedDictionary<string, WriteInfo> pending,
        ConvertOutputOptions output)
    {
        string? zipPath = ResolveZipPath(output);
        using var ms = new MemoryStream();
        var written = new List<string>(pending.Count);

        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string entryPath, WriteInfo info) in pending)
            {
                ZipArchiveEntry entry = archive.CreateEntry(entryPath, CompressionLevel.SmallestSize);
                using Stream target = entry.Open();
                using Stream source = info.OpenSource();
                source.CopyTo(target);
                written.Add(entryPath);
            }
        }

        byte[] bytes = ms.ToArray();
        if (!string.IsNullOrEmpty(zipPath))
        {
            string? dir = Path.GetDirectoryName(zipPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllBytes(zipPath, bytes);
            return new ConvertResult(zipPath, ZipBuffer: null, written.Count, written);
        }

        return new ConvertResult(PackagePath: null, bytes, written.Count, written);
    }

    private static ConvertResult WriteToDirectory(
        OrderedDictionary<string, WriteInfo> pending,
        ConvertOutputOptions output)
    {
        string packagePath = ResolveDirectoryPath(output);
        Directory.CreateDirectory(packagePath);

        string rootFull = Path.GetFullPath(packagePath);
        string rootPrefix = rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var written = new List<string>(pending.Count);

        foreach ((string entryPath, WriteInfo info) in pending)
        {
            string fullDest = Path.GetFullPath(Path.Combine(rootFull, entryPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!fullDest.StartsWith(rootPrefix, StringComparison.Ordinal))
            {
                throw new ConversionException(
                    $"The write path '{fullDest}' resolves outside the root destination '{rootFull}'.");
            }

            string? parentDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            using Stream source = info.OpenSource();
            using FileStream target = File.Create(fullDest);
            source.CopyTo(target);
            written.Add(entryPath);
        }

        return new ConvertResult(rootFull, ZipBuffer: null, written.Count, written);
    }

    private static string? ResolveZipPath(ConvertOutputOptions output)
    {
        if (!string.IsNullOrEmpty(output.OutputZipPath))
        {
            return Path.GetFullPath(output.OutputZipPath);
        }

        if (string.IsNullOrEmpty(output.OutputDirectory))
        {
            return null;
        }

        string name = !string.IsNullOrEmpty(output.PackageName)
            ? output.PackageName
            : $"{DefaultPackagePrefix}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        return Path.GetFullPath(Path.Combine(output.OutputDirectory, $"{name}.zip"));
    }

    private static string ResolveDirectoryPath(ConvertOutputOptions output)
    {
        if (string.IsNullOrEmpty(output.OutputDirectory))
        {
            throw new ArgumentException("OutputDirectory must be specified when Type is Directory.", nameof(output));
        }

        if (!string.IsNullOrEmpty(output.PackageName))
        {
            return Path.GetFullPath(Path.Combine(output.OutputDirectory, output.PackageName));
        }

        if (output.GenUniqueDir)
        {
            return Path.GetFullPath(Path.Combine(
                output.OutputDirectory,
                $"{DefaultPackagePrefix}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"));
        }

        return Path.GetFullPath(output.OutputDirectory);
    }

    private static string NormalizeRelativeEntryPath(string outputPath)
    {
        string posix = MetadataPath.NormalizeToPosix(outputPath);
        if (posix.Contains('\0', StringComparison.Ordinal)
            || posix.StartsWith('/')
            || posix.Contains(':', StringComparison.Ordinal))
        {
            throw new ConversionException(
                $"The write path '{outputPath}' contains invalid traversal segments.");
        }

        string[] segments = posix.Split('/');
        if (segments.Any(s => s == ".."))
        {
            throw new ConversionException(
                $"The write path '{outputPath}' contains invalid traversal segments.");
        }

        return posix;
    }
}
