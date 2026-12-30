using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ForceSdr.Registry;
using ForceSdr.Resolve;

namespace ForceSdr.Convert.Transformers;

/// <summary>
/// Metadata transformer for <c>UIBundle</c> components.
/// Validates <c>ui-bundle.json</c> and <c>mcp-resources.json</c> (when present) during Source -> Metadata conversion.
/// Mirrors <c>UiBundleMetadataTransformer</c> and <c>uiBundleValidation.ts</c> from
/// <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed partial class UiBundleMetadataTransformer(RegistryAccess registry, ConvertContext context)
    : DefaultMetadataTransformer(registry, context)
{
    private const int MaxDescriptorBytes = 102_400;
    private const int MaxRecursionDepth = 20;
    private const int MaxMcpResourcePathLength = 512;
    private const string UiBundleJsonFileName = "ui-bundle.json";
    private const string McpResourcesJsonFileName = "mcp-resources.json";

    private static readonly HashSet<string> AllowedTopLevelProperties = new(StringComparer.Ordinal)
    {
        "outputDir",
        "routing",
        "headers"
    };

    private static readonly HashSet<string> AllowedRoutingProperties = new(StringComparer.Ordinal)
    {
        "rewrites",
        "redirects",
        "fallback",
        "trailingSlash",
        "fileBasedRouting"
    };

    private static readonly HashSet<string> AllowedTrailingSlashValues = new(StringComparer.Ordinal)
    {
        "always",
        "never",
        "auto"
    };

    private static readonly HashSet<int> AllowedRedirectStatusCodes = [301, 302, 307, 308];

    private static readonly HashSet<string> AllowedMcpResourcesTopLevel = new(StringComparer.Ordinal)
    {
        "mcpResources"
    };

    [GeneratedRegex(@"(?:^|[/\\])\.\.[/\\]|(?:^|[/\\])\.\.$", RegexOptions.CultureInvariant)]
    private static partial Regex DotDotSegmentRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,79}$", RegexOptions.CultureInvariant)]
    private static partial Regex McpResourceNameRegex();

    public override IReadOnlyList<WriteInfo> ToMetadataFormat(SourceComponent component)
    {
        if (!string.IsNullOrEmpty(component.Content))
        {
            ValidateUiBundleForDeploy(component.Content, component.Tree, component.ForceIgnore);
        }

        return base.ToMetadataFormat(component);
    }

    private static void ValidateUiBundleForDeploy(string contentPath, ITreeContainer tree, ForceIgnore forceIgnore)
    {
        string descriptorPath = Path.Combine(contentPath, UiBundleJsonFileName);
        if (tree.Exists(descriptorPath) && !forceIgnore.Denies(descriptorPath, isDirectory: false))
        {
            ValidateUiBundleJson(tree.ReadFile(descriptorPath), descriptorPath, contentPath, tree);
        }

        string mcpResourcesPath = Path.Combine(contentPath, McpResourcesJsonFileName);
        if (tree.Exists(mcpResourcesPath) && !forceIgnore.Denies(mcpResourcesPath, isDirectory: false))
        {
            ValidateMcpResourcesJson(tree.ReadFile(mcpResourcesPath), mcpResourcesPath, contentPath, tree);
        }
    }

    private static void ValidateUiBundleJson(byte[] raw, string descriptorPath, string contentPath, ITreeContainer tree)
    {
        if (raw.Length == 0)
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json must not be empty ({descriptorPath}).");
        }

        if (raw.Length > MaxDescriptorBytes)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json exceeds the maximum allowed size of {MaxDescriptorBytes / 1024} KB (actual: {raw.Length / 1024.0:F1} KB).");
        }

        string trimmed = Encoding.UTF8.GetString(raw).Trim();
        if (trimmed.Length == 0)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json must not be empty or contain only whitespace ({descriptorPath}).");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(trimmed);
        }
        catch (JsonException ex)
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json is not valid JSON: {ex.Message}", ex);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidUiBundleConfigException(
                    $"ui-bundle.json must be a JSON object, but found {DescribeType(doc.RootElement)}.");
            }

            var keys = new List<string>();
            var disallowed = new List<string>();
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                keys.Add(prop.Name);
                if (!AllowedTopLevelProperties.Contains(prop.Name))
                {
                    disallowed.Add(prop.Name);
                }
            }

            if (keys.Count == 0)
            {
                throw new InvalidUiBundleConfigException("ui-bundle.json must contain at least one property.");
            }

            if (disallowed.Count > 0)
            {
                string list = string.Join(", ", disallowed.Select(k => $"'{k}'"));
                string word = disallowed.Count == 1 ? "property" : "properties";
                throw new InvalidUiBundleConfigException(
                    $"ui-bundle.json contains unknown {word}: {list}. Allowed: outputDir, routing, headers.");
            }

            string? outputDir = null;
            if (doc.RootElement.TryGetProperty("outputDir", out JsonElement outputDirEl))
            {
                outputDir = ValidateOutputDir(outputDirEl);
            }

            string? fallback = null;
            List<string>? rewriteTargets = null;
            bool hasRouting = doc.RootElement.TryGetProperty("routing", out JsonElement routingEl);
            if (hasRouting)
            {
                (fallback, rewriteTargets) = ValidateRouting(routingEl);
            }

            if (doc.RootElement.TryGetProperty("headers", out JsonElement headersEl))
            {
                ValidateHeaders(headersEl);
            }

            if (outputDir is not null || hasRouting)
            {
                ValidateFileExistence(outputDir, fallback, rewriteTargets, contentPath, tree);
            }
        }
    }

    private static string ValidateOutputDir(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json 'outputDir' must be a string (received {DescribeType(value)}).");
        }

        string raw = value.GetString() ?? string.Empty;
        string stripped = StripLeadingSlashes(raw);
        if (stripped.Length == 0)
        {
            throw new InvalidUiBundleConfigException("ui-bundle.json 'outputDir' must not be empty.");
        }

        AssertSafePath(stripped, "outputDir", isMcpResource: false);
        return stripped;
    }

    private static (string? Fallback, List<string> RewriteTargets) ValidateRouting(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json 'routing' must be an object (received {DescribeType(value)}).");
        }

        var keys = new List<string>();
        var unknown = new List<string>();
        foreach (JsonProperty prop in value.EnumerateObject())
        {
            keys.Add(prop.Name);
            if (!AllowedRoutingProperties.Contains(prop.Name))
            {
                unknown.Add(prop.Name);
            }
        }

        if (keys.Count == 0)
        {
            throw new InvalidUiBundleConfigException("ui-bundle.json 'routing' must contain at least one property.");
        }

        if (unknown.Count > 0)
        {
            string list = string.Join(", ", unknown.Select(k => $"'{k}'"));
            string word = unknown.Count == 1 ? "property" : "properties";
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json contains unknown {word}: {list}. Allowed: rewrites, redirects, fallback, trailingSlash, fileBasedRouting.");
        }

        if (value.TryGetProperty("trailingSlash", out JsonElement trailingSlashEl))
        {
            ValidateTrailingSlash(trailingSlashEl);
        }

        if (value.TryGetProperty("fileBasedRouting", out JsonElement fbrEl)
            && fbrEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json 'routing.fileBasedRouting' must be a boolean (received {DescribeType(fbrEl)}).");
        }

        string? fallback = null;
        if (value.TryGetProperty("fallback", out JsonElement fallbackEl))
        {
            fallback = ValidateFallback(fallbackEl);
        }

        var rewriteTargets = new List<string>();
        if (value.TryGetProperty("rewrites", out JsonElement rewritesEl))
        {
            ValidateRewritesList(rewritesEl, rewriteTargets);
        }

        if (value.TryGetProperty("redirects", out JsonElement redirectsEl))
        {
            ValidateRedirectsList(redirectsEl);
        }

        return (fallback, rewriteTargets);
    }

    private static void ValidateTrailingSlash(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json 'routing.trailingSlash' must be a string (received {DescribeType(value)}).");
        }

        string raw = value.GetString() ?? string.Empty;
        if (!AllowedTrailingSlashValues.Contains(raw))
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json 'routing.trailingSlash' must be one of: always, never, auto (received \"{raw}\").");
        }
    }

    private static string ValidateFallback(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json 'routing.fallback' must be a string (received {DescribeType(value)}).");
        }

        string raw = value.GetString() ?? string.Empty;
        string stripped = StripLeadingSlashes(raw);
        if (stripped.Length == 0)
        {
            throw new InvalidUiBundleConfigException("ui-bundle.json 'routing.fallback' must not be empty.");
        }

        AssertSafePath(stripped, "routing.fallback", isMcpResource: false);
        return raw;
    }

    private static void ValidateRewritesList(JsonElement value, List<string> rewriteTargets)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json 'routing.rewrites' must be an array (received {DescribeType(value)}).");
        }

        int count = value.GetArrayLength();
        if (count == 0)
        {
            throw new InvalidUiBundleConfigException("ui-bundle.json 'routing.rewrites' must contain at least one item.");
        }

        int i = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            string? target = ValidateRewriteItem(item, i);
            if (target is not null)
            {
                rewriteTargets.Add(target);
            }

            i++;
        }
    }

    private static string? ValidateRewriteItem(JsonElement item, int index)
    {
        string key = $"routing.rewrites[{index}]";
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json '{key}' must be an object (received {DescribeType(item)}).");
        }

        int propCount = 0;
        foreach (JsonProperty prop in item.EnumerateObject())
        {
            propCount++;
            if (prop.Name is not ("route" or "rewrite"))
            {
                throw new InvalidUiBundleConfigException(
                    $"ui-bundle.json '{key}' contains unknown property '{prop.Name}'. Allowed: route, rewrite.");
            }
        }

        if (propCount == 0)
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}' must contain at least one property.");
        }

        if (item.TryGetProperty("route", out JsonElement routeEl)
            && (routeEl.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(routeEl.GetString())))
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}.route' must be a non-empty string.");
        }

        if (item.TryGetProperty("rewrite", out JsonElement rewriteEl))
        {
            if (rewriteEl.ValueKind != JsonValueKind.String)
            {
                throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}.rewrite' must be a non-empty string.");
            }

            string raw = rewriteEl.GetString() ?? string.Empty;
            if (raw.Length == 0)
            {
                throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}.rewrite' must be a non-empty string.");
            }

            string stripped = StripLeadingSlashes(raw);
            if (stripped.Length == 0)
            {
                throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}.rewrite' must not be empty.");
            }

            AssertSafePath(stripped, $"{key}.rewrite", isMcpResource: false);
            return raw;
        }

        return null;
    }

    private static void ValidateRedirectsList(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json 'routing.redirects' must be an array (received {DescribeType(value)}).");
        }

        if (value.GetArrayLength() == 0)
        {
            throw new InvalidUiBundleConfigException("ui-bundle.json 'routing.redirects' must contain at least one item.");
        }

        int i = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            ValidateRedirectItem(item, i);
            i++;
        }
    }

    private static void ValidateRedirectItem(JsonElement item, int index)
    {
        string key = $"routing.redirects[{index}]";
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json '{key}' must be an object (received {DescribeType(item)}).");
        }

        int propCount = 0;
        foreach (JsonProperty prop in item.EnumerateObject())
        {
            propCount++;
            if (prop.Name is not ("route" or "redirect" or "statusCode"))
            {
                throw new InvalidUiBundleConfigException(
                    $"ui-bundle.json '{key}' contains unknown property '{prop.Name}'. Allowed: route, redirect, statusCode.");
            }
        }

        if (propCount == 0)
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}' must contain at least one property.");
        }

        if (item.TryGetProperty("route", out JsonElement routeEl)
            && (routeEl.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(routeEl.GetString())))
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}.route' must be a non-empty string.");
        }

        if (item.TryGetProperty("redirect", out JsonElement redirectEl)
            && (redirectEl.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(redirectEl.GetString())))
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}.redirect' must be a non-empty string.");
        }

        if (item.TryGetProperty("statusCode", out JsonElement statusCodeEl))
        {
            if (statusCodeEl.ValueKind != JsonValueKind.Number
                || !statusCodeEl.TryGetInt32(out int code)
                || !AllowedRedirectStatusCodes.Contains(code))
            {
                throw new InvalidUiBundleConfigException(
                    $"ui-bundle.json '{key}.statusCode' must be one of: 301, 302, 307, 308 (received \"{statusCodeEl.GetRawText()}\").");
            }
        }
    }

    private static void ValidateHeaders(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json 'headers' must be an array (received {DescribeType(value)}).");
        }

        if (value.GetArrayLength() == 0)
        {
            throw new InvalidUiBundleConfigException("ui-bundle.json 'headers' must contain at least one item.");
        }

        int i = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            ValidateHeaderItem(item, i);
            i++;
        }
    }

    private static void ValidateHeaderItem(JsonElement item, int index)
    {
        string key = $"headers[{index}]";
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json '{key}' must be an object (received {DescribeType(item)}).");
        }

        int propCount = 0;
        foreach (JsonProperty prop in item.EnumerateObject())
        {
            propCount++;
            if (prop.Name is not ("source" or "headers"))
            {
                throw new InvalidUiBundleConfigException(
                    $"ui-bundle.json '{key}' contains unknown property '{prop.Name}'. Allowed: source, headers.");
            }
        }

        if (propCount == 0)
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}' must contain at least one property.");
        }

        if (item.TryGetProperty("source", out JsonElement sourceEl)
            && (sourceEl.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(sourceEl.GetString())))
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}.source' must be a non-empty string.");
        }

        if (item.TryGetProperty("headers", out JsonElement nestedHeadersEl))
        {
            if (nestedHeadersEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidUiBundleConfigException(
                    $"ui-bundle.json '{key}.headers' must be an array (received {DescribeType(nestedHeadersEl)}).");
            }

            if (nestedHeadersEl.GetArrayLength() == 0)
            {
                throw new InvalidUiBundleConfigException(
                    $"ui-bundle.json '{key}.headers' must contain at least one item.");
            }

            int j = 0;
            foreach (JsonElement kv in nestedHeadersEl.EnumerateArray())
            {
                ValidateHeaderKeyValue(kv, index, j);
                j++;
            }
        }
    }

    private static void ValidateHeaderKeyValue(JsonElement item, int i, int j)
    {
        string key = $"headers[{i}].headers[{j}]";
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidUiBundleConfigException(
                $"ui-bundle.json '{key}' must be an object (received {DescribeType(item)}).");
        }

        int propCount = 0;
        foreach (JsonProperty prop in item.EnumerateObject())
        {
            propCount++;
            if (prop.Name is not ("key" or "value"))
            {
                throw new InvalidUiBundleConfigException(
                    $"ui-bundle.json '{key}' contains unknown property '{prop.Name}'. Allowed: key, value.");
            }
        }

        if (propCount == 0)
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}' must contain at least one property.");
        }

        if (item.TryGetProperty("key", out JsonElement keyEl)
            && (keyEl.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(keyEl.GetString())))
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}.key' must be a non-empty string.");
        }

        if (item.TryGetProperty("value", out JsonElement valueEl)
            && (valueEl.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(valueEl.GetString())))
        {
            throw new InvalidUiBundleConfigException($"ui-bundle.json '{key}.value' must be a non-empty string.");
        }
    }

    private static void ValidateFileExistence(
        string? outputDir,
        string? fallback,
        List<string>? rewriteTargets,
        string contentPath,
        ITreeContainer tree)
    {
        string basePath = contentPath;
        if (outputDir is not null)
        {
            string outputDirPath = Path.Combine(contentPath, outputDir.Replace('/', Path.DirectorySeparatorChar));
            AssertNoTraversal(outputDirPath, contentPath, "outputDir", outputDir, isMcpResource: false);

            if (Path.GetFullPath(outputDirPath) == Path.GetFullPath(contentPath))
            {
                throw new InvalidUiBundleConfigException(
                    $"ui-bundle.json 'outputDir' value \"{outputDir}\" resolves to the bundle root. It must reference a subdirectory.");
            }

            if (!tree.Exists(outputDirPath) || !tree.IsDirectory(outputDirPath))
            {
                throw new ExpectedSourceFilesException(outputDirPath, "UIBundle");
            }

            if (!HasFileUnder(tree, outputDirPath, 0))
            {
                throw new ExpectedSourceFilesException(outputDirPath, "UIBundle");
            }

            basePath = outputDirPath;
        }

        if (fallback is not null)
        {
            string stripped = StripLeadingSlashes(fallback);
            string fallbackPath = Path.Combine(basePath, stripped.Replace('/', Path.DirectorySeparatorChar));
            AssertNoTraversal(fallbackPath, basePath, "routing.fallback", fallback, isMcpResource: false);
            if (!tree.Exists(fallbackPath))
            {
                throw new ExpectedSourceFilesException(fallbackPath, "UIBundle");
            }
        }

        if (rewriteTargets is not null)
        {
            for (int i = 0; i < rewriteTargets.Count; i++)
            {
                string target = rewriteTargets[i];
                string stripped = StripLeadingSlashes(target);
                string rewritePath = Path.Combine(basePath, stripped.Replace('/', Path.DirectorySeparatorChar));
                AssertNoTraversal(rewritePath, basePath, $"routing.rewrites[{i}].rewrite", target, isMcpResource: false);
                if (!tree.Exists(rewritePath))
                {
                    throw new ExpectedSourceFilesException(rewritePath, "UIBundle");
                }
            }
        }
    }

    private static void ValidateMcpResourcesJson(byte[] raw, string descriptorPath, string contentPath, ITreeContainer tree)
    {
        if (raw.Length == 0)
        {
            throw new InvalidUiBundleConfigException(
                $"mcp-resources.json must not be empty or contain only whitespace ({descriptorPath}).");
        }

        if (raw.Length > MaxDescriptorBytes)
        {
            throw new InvalidUiBundleConfigException(
                $"mcp-resources.json exceeds the maximum allowed size of {MaxDescriptorBytes / 1024} KB (actual: {raw.Length / 1024.0:F1} KB).");
        }

        string trimmed = Encoding.UTF8.GetString(raw).Trim();
        if (trimmed.Length == 0)
        {
            throw new InvalidUiBundleConfigException(
                $"mcp-resources.json must not be empty or contain only whitespace ({descriptorPath}).");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(trimmed);
        }
        catch (JsonException ex)
        {
            throw new InvalidUiBundleConfigException($"mcp-resources.json is not valid JSON: {ex.Message}", ex);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidUiBundleConfigException(
                    $"mcp-resources.json must be a JSON object, but found {DescribeType(doc.RootElement)}.");
            }

            var disallowed = new List<string>();
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (!AllowedMcpResourcesTopLevel.Contains(prop.Name))
                {
                    disallowed.Add(prop.Name);
                }
            }

            if (disallowed.Count > 0)
            {
                string list = string.Join(", ", disallowed.Select(k => $"'{k}'"));
                string word = disallowed.Count == 1 ? "property" : "properties";
                throw new InvalidUiBundleConfigException(
                    $"mcp-resources.json contains unknown {word}: {list}. Allowed: mcpResources.");
            }

            if (!doc.RootElement.TryGetProperty("mcpResources", out JsonElement mcpResourcesEl))
            {
                throw new InvalidUiBundleConfigException("mcp-resources.json must contain 'mcpResources'.");
            }

            List<(string Name, string ResourcePath)> resources = ValidateMcpResources(mcpResourcesEl);
            ValidateMcpResourceFiles(resources, contentPath, tree);
        }
    }

    private static List<(string Name, string ResourcePath)> ValidateMcpResources(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidUiBundleConfigException(
                $"mcp-resources.json 'mcpResources' must be an array (received {DescribeType(value)}).");
        }

        if (value.GetArrayLength() == 0)
        {
            throw new InvalidUiBundleConfigException("mcp-resources.json 'mcpResources' must contain at least one item.");
        }

        var seenNames = new Dictionary<string, int>(StringComparer.Ordinal);
        var resources = new List<(string Name, string ResourcePath)>();
        int i = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            (string name, string resourcePath) = ValidateMcpResourceItem(item, i);
            if (seenNames.TryGetValue(name, out int firstIndex))
            {
                throw new InvalidUiBundleConfigException(
                    $"mcp-resources.json 'mcpResources[{i}].name' value \"{name}\" is already used by mcpResources[{firstIndex}].");
            }

            seenNames[name] = i;
            resources.Add((name, resourcePath));
            i++;
        }

        return resources;
    }

    private static (string Name, string ResourcePath) ValidateMcpResourceItem(JsonElement item, int index)
    {
        string key = $"mcpResources[{index}]";
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidUiBundleConfigException(
                $"mcp-resources.json '{key}' must be an object (received {DescribeType(item)}).");
        }

        foreach (JsonProperty prop in item.EnumerateObject())
        {
            if (prop.Name is not ("name" or "path"))
            {
                throw new InvalidUiBundleConfigException(
                    $"mcp-resources.json '{key}' contains unknown property '{prop.Name}'. Allowed: name, path.");
            }
        }

        string name = item.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String
            ? (nameEl.GetString() ?? string.Empty).Trim()
            : string.Empty;
        if (name.Length == 0)
        {
            throw new InvalidUiBundleConfigException($"mcp-resources.json '{key}.name' must be a non-empty string.");
        }

        if (!McpResourceNameRegex().IsMatch(name))
        {
            throw new InvalidUiBundleConfigException(
                $"mcp-resources.json '{key}.name' value \"{name}\" must start with a letter or digit, contain only letters, digits, '_', '.', or '-', and be at most 80 characters.");
        }

        string resourcePath = item.TryGetProperty("path", out JsonElement pathEl) && pathEl.ValueKind == JsonValueKind.String
            ? (pathEl.GetString() ?? string.Empty).Trim()
            : string.Empty;
        if (resourcePath.Length == 0)
        {
            throw new InvalidUiBundleConfigException($"mcp-resources.json '{key}.path' must be a non-empty string.");
        }

        if (resourcePath.Length > MaxMcpResourcePathLength)
        {
            throw new InvalidUiBundleConfigException(
                $"mcp-resources.json '{key}.path' must be at most {MaxMcpResourcePathLength} characters (received {resourcePath.Length}).");
        }

        var reasons = new List<string>();
        string? traversalReason = ContainsPathTraversal(resourcePath);
        if (traversalReason is not null)
        {
            reasons.Add(traversalReason);
        }

        if (resourcePath.Contains("//", StringComparison.Ordinal))
        {
            reasons.Add("consecutive slashes (//)");
        }

        if (resourcePath.Contains('#', StringComparison.Ordinal))
        {
            reasons.Add("a fragment marker (#)");
        }

        if (resourcePath.Contains(':', StringComparison.Ordinal))
        {
            reasons.Add("a colon (:)");
        }

        if (reasons.Count > 0)
        {
            throw new InvalidUiBundleConfigException(
                $"mcp-resources.json '{key}.path' value \"{resourcePath}\" contains {string.Join(", ", reasons)}. Config paths must use forward slashes.");
        }

        if (!resourcePath.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidUiBundleConfigException(
                $"mcp-resources.json '{key}.path' value \"{resourcePath}\" must reference an .html file.");
        }

        string canonical = string.Join('/', resourcePath.Split('/').Where(seg => seg != "."));
        return (name, canonical);
    }

    private static void ValidateMcpResourceFiles(
        List<(string Name, string ResourcePath)> resources,
        string contentPath,
        ITreeContainer tree)
    {
        for (int i = 0; i < resources.Count; i++)
        {
            string target = resources[i].ResourcePath;
            string fullTarget = Path.Combine(contentPath, target.Replace('/', Path.DirectorySeparatorChar));
            AssertNoTraversal(fullTarget, contentPath, $"mcpResources[{i}].path", target, isMcpResource: true);
            if (!tree.Exists(fullTarget) || tree.IsDirectory(fullTarget))
            {
                throw new ExpectedSourceFilesException(fullTarget, "UIBundle");
            }
        }
    }

    private static string StripLeadingSlashes(string value) => value.TrimStart('/');

    private static string? ContainsPathTraversal(string value)
    {
        if (DotDotSegmentRegex().IsMatch(value) || value == "..")
        {
            return "path traversal (..)";
        }

        if (value is "." or "./")
        {
            return "current directory reference (use a file path)";
        }

        if (value.StartsWith('/') || value.StartsWith('\\'))
        {
            return "absolute path";
        }

        if (value.Contains('\0', StringComparison.Ordinal))
        {
            return "null byte";
        }

        foreach (char c in value)
        {
            if (c < 0x20)
            {
                return "control character";
            }
        }

        if (value.Contains('*', StringComparison.Ordinal) || value.Contains('?', StringComparison.Ordinal))
        {
            return "glob wildcard";
        }

        if (value.Contains('\\', StringComparison.Ordinal))
        {
            return "backslash (use forward slashes)";
        }

        if (value.Contains('%', StringComparison.Ordinal))
        {
            return "percent-encoding";
        }

        return null;
    }

    private static void AssertSafePath(string value, string configKey, bool isMcpResource)
    {
        string? reason = ContainsPathTraversal(value);
        if (reason is not null)
        {
            string file = isMcpResource ? "mcp-resources.json" : "ui-bundle.json";
            throw new InvalidUiBundleConfigException(
                $"{file} '{configKey}' value \"{value}\" contains {reason}. Config paths must use forward slashes.");
        }
    }

    private static void AssertNoTraversal(
        string resolvedPath,
        string parentDir,
        string configKey,
        string rawValue,
        bool isMcpResource)
    {
        string normalizedResolved = Path.GetFullPath(resolvedPath);
        string normalizedParent = Path.GetFullPath(parentDir);
        string parentPrefix = normalizedParent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!normalizedResolved.StartsWith(parentPrefix, StringComparison.Ordinal) && normalizedResolved != normalizedParent)
        {
            string file = isMcpResource ? "mcp-resources.json" : "ui-bundle.json";
            string scope = isMcpResource ? "bundle" : "application bundle";
            throw new InvalidUiBundleConfigException(
                $"{file} '{configKey}' value \"{rawValue}\" resolves outside the {scope}. Path traversal is not allowed.");
        }
    }

    private static string DescribeType(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null => "null",
        JsonValueKind.Array => "array",
        JsonValueKind.Object => "object",
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        _ => "undefined"
    };

    private static bool HasFileUnder(ITreeContainer tree, string dirPath, int depth)
    {
        if (depth >= MaxRecursionDepth)
        {
            return false;
        }

        foreach (string entry in tree.ReadDirectory(dirPath))
        {
            string full = Path.Combine(dirPath, entry);
            if (!tree.Exists(full))
            {
                continue;
            }

            if (tree.IsDirectory(full))
            {
                if (HasFileUnder(tree, full, depth + 1))
                {
                    return true;
                }
            }
            else
            {
                return true;
            }
        }

        return false;
    }
}
