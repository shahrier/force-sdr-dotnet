using System.IO.Compression;
using ForceSdr.Collections;

namespace ForceSdr.Convert;

/// <summary>
/// Output target kind for <see cref="MetadataConverter"/>.
/// </summary>
public enum ConvertOutputType
{
    Directory,
    Zip,
    Merge
}

/// <summary>
/// Configures where and how <see cref="MetadataConverter"/> writes converted files.
/// </summary>
public sealed class ConvertOutputOptions
{
    public required ConvertOutputType Type { get; init; }

    /// <summary>
    /// Target directory when <see cref="Type"/> is <see cref="ConvertOutputType.Directory"/>,
    /// or parent folder for a generated <c>.zip</c> file when <see cref="OutputZipPath"/> is omitted.
    /// </summary>
    public string? OutputDirectory { get; init; }

    /// <summary>
    /// Explicit destination file path when <see cref="Type"/> is <see cref="ConvertOutputType.Zip"/>.
    /// If omitted along with <see cref="OutputDirectory"/>, the archive is returned in <see cref="ConvertResult.ZipBuffer"/>.
    /// </summary>
    public string? OutputZipPath { get; init; }

    /// <summary>
    /// Optional package name (also populates <c>&lt;fullName&gt;</c> in generated manifests when set).
    /// </summary>
    public string? PackageName { get; init; }

    /// <summary>
    /// When <see langword="true"/> and <see cref="PackageName"/> is unset, writes into a unique
    /// <c>metadataPackage_&lt;timestamp&gt;</c> subdirectory/zip under <see cref="OutputDirectory"/>.
    /// </summary>
    public bool GenUniqueDir { get; init; }

    /// <summary>
    /// Existing local source components to merge into when <see cref="Type"/> is <see cref="ConvertOutputType.Merge"/>.
    /// </summary>
    public ComponentSet? MergeWith { get; init; }

    /// <summary>
    /// Default target directory for new components created during <see cref="ConvertOutputType.Merge"/>
    /// (falls back to <see cref="OutputDirectory"/> when omitted).
    /// </summary>
    public string? DefaultDirectory { get; init; }

    /// <summary>
    /// ZIP compression level when <see cref="Type"/> is <see cref="ConvertOutputType.Zip"/>.
    /// Defaults to <see cref="System.IO.Compression.CompressionLevel.Optimal"/> for balanced speed and size.
    /// </summary>
    public CompressionLevel CompressionLevel { get; init; } = CompressionLevel.Optimal;
}

/// <summary>
/// Result returned by <see cref="MetadataConverter"/>.
/// </summary>
public sealed record ConvertResult(
    string? PackagePath,
    byte[]? ZipBuffer,
    int ZipFileCount,
    IReadOnlyList<string> WrittenFiles);
