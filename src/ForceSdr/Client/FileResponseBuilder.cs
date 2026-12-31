using System.Text.RegularExpressions;
using ForceSdr.Collections;
using ForceSdr.Resolve;

namespace ForceSdr.Client;

/// <summary>
/// Builds structured <see cref="FileResponse"/> records from deploy and retrieve results.
/// Mirrors <c>deployMessages.ts</c>, <c>metadataApiDeploy.ts</c>, and <c>metadataApiRetrieve.ts</c>
/// from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public static partial class FileResponseBuilder
{
    private const string UiBundleResourceType = "UIBundleResource";
    private const string UiBundleType = "UIBundle";
    private const string LwcType = "LightningComponentBundle";
    private const string DocumentType = "Document";
    private const string EmailTemplateFolderType = "EmailTemplateFolder";
    private const string EmailFolderType = "EmailFolder";
    private const string GlobalValueSetType = "GlobalValueSet";
    private const string GvsSuffix = "__gvs";

    private static readonly HashSet<string> ManifestFiles = new(StringComparer.Ordinal)
    {
        "package.xml",
        "destructiveChanges.xml",
        "destructiveChangesPost.xml",
        "destructiveChangesPre.xml"
    };

    [GeneratedRegex(@"markup://[a-z0-9_|]+:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LwcMarkupPrefixRegex();

    [GeneratedRegex(@".+'(.+)'.+'(.+)'", RegexOptions.CultureInvariant)]
    private static partial Regex RetrieveMessageComponentRegex();

    public static DeployMessage SanitizeDeployMessage(DeployMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (string.IsNullOrEmpty(message.ComponentType))
        {
            if (ManifestFiles.Contains(message.FullName))
            {
                return message with { ComponentType = string.Empty };
            }

            throw new MetadataApiException(
                $"Missing componentType in deploy message {message.FullName} {message.FileName}");
        }

        string componentType = message.ComponentType;
        string fullName = message.FullName;

        // MDAPI error messages report "FooSettings" while SDR recognizes "Settings".
        if (componentType.EndsWith("Settings", StringComparison.Ordinal)
            && message.FileName.EndsWith(".settings", StringComparison.Ordinal))
        {
            return message with { ComponentType = "Settings" };
        }

        if (string.Equals(componentType, LwcType, StringComparison.Ordinal))
        {
            string cleaned = LwcMarkupPrefixRegex().Replace(fullName, string.Empty);
            return message with { FullName = cleaned };
        }

        if (string.Equals(componentType, DocumentType, StringComparison.Ordinal))
        {
            string normalized = fullName.Replace('\\', '/');
            int slash = normalized.LastIndexOf('/');
            string dir = slash >= 0 ? normalized[..slash] : string.Empty;
            string file = slash >= 0 ? normalized[(slash + 1)..] : normalized;
            string baseName = MetadataPath.BaseName(file);
            string stripped = dir.Length > 0 ? $"{dir}/{baseName}" : baseName;
            return message with { FullName = stripped };
        }

        if (string.Equals(componentType, EmailTemplateFolderType, StringComparison.Ordinal))
        {
            return message with { ComponentType = EmailFolderType };
        }

        return message;
    }

    public static ComponentStatus GetState(DeployMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Created)
        {
            return ComponentStatus.Created;
        }

        if (message.Deleted)
        {
            return ComponentStatus.Deleted;
        }

        if (message.Changed)
        {
            return ComponentStatus.Changed;
        }

        return !message.Success ? ComponentStatus.Failed : ComponentStatus.Unchanged;
    }

    public static bool IsUiBundleInternalPath(string resourceFullName) =>
        resourceFullName.EndsWith("webapplicationcontentindex.json", StringComparison.Ordinal)
        || resourceFullName.Contains("languageSettings", StringComparison.Ordinal)
        || resourceFullName.Contains("/languages/", StringComparison.Ordinal);

    public static IReadOnlyList<FileResponse> BuildDeployFileResponses(
        DeployStatus status,
        ComponentSet? components = null,
        string? projectDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(status);

        List<FileResponse> raw = components is null
            ? BuildDeployResponsesWithoutComponentSet(status)
            : BuildDeployResponsesFromComponentSet(status, components, projectDirectory);

        var seen = new HashSet<FileResponse>();
        var deduped = new List<FileResponse>(raw.Count);
        foreach (FileResponse response in raw)
        {
            if (seen.Add(response))
            {
                deduped.Add(response);
            }
        }

        return deduped;
    }

    public static IReadOnlyList<FileResponse> BuildRetrieveFileResponses(
        RetrieveStatus status,
        ComponentSet? retrievedComponents = null,
        ComponentSet? localComponents = null)
    {
        ArgumentNullException.ThrowIfNull(status);

        var responses = new List<FileResponse>();

        foreach (RetrieveMessage message in status.Messages)
        {
            Match match = RetrieveMessageComponentRegex().Match(message.Problem);
            if (match.Success)
            {
                responses.Add(new FileResponse(
                    FullName: match.Groups[2].Value,
                    Type: match.Groups[1].Value,
                    State: ComponentStatus.Failed,
                    Error: message.Problem,
                    ProblemType: "Error"));
            }
            else
            {
                responses.Add(new FileResponse(
                    FullName: string.Empty,
                    Type: string.Empty,
                    State: ComponentStatus.Failed,
                    Error: message.Problem,
                    ProblemType: "Error"));
            }
        }

        if (retrievedComponents is not null)
        {
            // Only source-backed local components count as Changed; manifest-only requests report Created.
            HashSet<string>? localSourceKeys = localComponents is null
                ? null
                : new HashSet<string>(
                    localComponents.GetSourceComponents().Select(c => ToKey(c.Type.Name, c.FullName)),
                    StringComparer.Ordinal);

            foreach (SourceComponent component in retrievedComponents.GetSourceComponents())
            {
                ComponentStatus state = localSourceKeys is not null
                    && localSourceKeys.Contains(ToKey(component.Type.Name, component.FullName))
                    ? ComponentStatus.Changed
                    : ComponentStatus.Created;

                if (ShouldWalkContentForRetrieve(component))
                {
                    foreach (string filePath in component.WalkContent())
                    {
                        responses.Add(new FileResponse(component.FullName, component.Type.Name, state, filePath));
                    }
                }

                if (!string.IsNullOrEmpty(component.Xml))
                {
                    responses.Add(new FileResponse(component.FullName, component.Type.Name, state, component.Xml));
                }
            }
        }

        return responses;
    }

    private static List<FileResponse> BuildDeployResponsesWithoutComponentSet(DeployStatus status)
    {
        DeployDetails? details = status.Details;
        if (details is null)
        {
            return [];
        }

        var responses = new List<FileResponse>();
        foreach (DeployMessage msg in details.ComponentSuccesses.Concat(details.ComponentFailures))
        {
            if (string.Equals(msg.FullName, "package.xml", StringComparison.Ordinal))
            {
                continue;
            }

            ComponentStatus state = GetState(msg);
            string filePath = StripZipPrefix(msg.FileName);
            if (state == ComponentStatus.Failed)
            {
                responses.Add(new FileResponse(
                    FullName: msg.FullName,
                    Type: msg.ComponentType ?? string.Empty,
                    State: state,
                    FilePath: filePath,
                    Error: msg.Problem,
                    ProblemType: msg.ProblemType,
                    LineNumber: msg.LineNumber,
                    ColumnNumber: msg.ColumnNumber));
            }
            else
            {
                responses.Add(new FileResponse(
                    FullName: msg.FullName,
                    Type: msg.ComponentType ?? string.Empty,
                    State: state,
                    FilePath: filePath));
            }
        }

        return responses;
    }

    private static List<FileResponse> BuildDeployResponsesFromComponentSet(
        DeployStatus status,
        ComponentSet components,
        string? projectDirectory)
    {
        Dictionary<string, List<DeployMessage>> messageMap = GroupDeployMessages(status);
        RekeyGvsSuffixMessages(messageMap, components);

        var responses = new List<FileResponse>();
        foreach (SourceComponent deployedComponent in components.GetSourceComponents())
        {
            if (string.Equals(deployedComponent.Type.Name, UiBundleType, StringComparison.Ordinal)
                && !string.IsNullOrEmpty(deployedComponent.Content)
                && HasUiBundleResourceMessages(messageMap, deployedComponent.FullName))
            {
                AddUiBundleResponses(responses, messageMap, deployedComponent, projectDirectory);
                continue;
            }

            string key = ToKey(deployedComponent.Type.Name, deployedComponent.FullName);
            if (!messageMap.TryGetValue(key, out List<DeployMessage>? componentMessages))
            {
                componentMessages = FindDeleteMessagesByFullNameSuffix(messageMap, deployedComponent, components);
            }

            if (componentMessages is not null)
            {
                AddComponentResponses(responses, deployedComponent, componentMessages, projectDirectory);
            }

            if (deployedComponent.Type.Children is not null)
            {
                foreach (SourceComponent child in deployedComponent.GetChildren())
                {
                    string childKey = ToKey(child.Type.Name, child.FullName);
                    if (messageMap.TryGetValue(childKey, out List<DeployMessage>? childMessages))
                    {
                        AddComponentResponses(responses, child, childMessages, projectDirectory);
                    }
                }
            }
        }

        AddDeleteNotFoundResponses(responses, messageMap, components);
        return responses;
    }

    private static Dictionary<string, List<DeployMessage>> GroupDeployMessages(DeployStatus status)
    {
        var messageMap = new Dictionary<string, List<DeployMessage>>(StringComparer.Ordinal);
        var failedKeys = new HashSet<string>(StringComparer.Ordinal);

        DeployDetails? details = status.Details;
        if (details is null)
        {
            return messageMap;
        }

        foreach (DeployMessage failure in details.ComponentFailures)
        {
            if (string.Equals(failure.FullName, "package.xml", StringComparison.Ordinal))
            {
                continue;
            }

            DeployMessage sanitized = SanitizeDeployMessage(failure);
            string key = ToKey(sanitized.ComponentType!, sanitized.FullName);
            if (!messageMap.TryGetValue(key, out List<DeployMessage>? list))
            {
                list = [];
                messageMap[key] = list;
            }

            list.Add(sanitized);
            failedKeys.Add(key);
        }

        foreach (DeployMessage success in details.ComponentSuccesses)
        {
            if (string.Equals(success.FullName, "package.xml", StringComparison.Ordinal))
            {
                continue;
            }

            DeployMessage sanitized = SanitizeDeployMessage(success);
            string key = ToKey(sanitized.ComponentType!, sanitized.FullName);
            // Ensure successes aren't reported if there is already a failure for the same component (e.g. LWC).
            if (!failedKeys.Contains(key))
            {
                messageMap[key] = [sanitized];
            }
        }

        return messageMap;
    }

    private static void RekeyGvsSuffixMessages(
        Dictionary<string, List<DeployMessage>> messageMap,
        ComponentSet components)
    {
        string prefix = $"{GlobalValueSetType}#";
        var renames = new List<(string OldKey, string NewKey, List<DeployMessage> Messages)>();

        foreach ((string key, List<DeployMessage> msgs) in messageMap)
        {
            if (!key.StartsWith(prefix, StringComparison.Ordinal) || !key.EndsWith(GvsSuffix, StringComparison.Ordinal))
            {
                continue;
            }

            string fullName = key[prefix.Length..^GvsSuffix.Length];
            string localKey = ToKey(GlobalValueSetType, fullName);
            if (messageMap.ContainsKey(localKey))
            {
                continue;
            }

            bool hasLocal = components.GetComponentFilenames(new MetadataMember(fullName, GlobalValueSetType)).Count > 0;
            bool hasLocalWithSuffix = components.GetComponentFilenames(new MetadataMember($"{fullName}{GvsSuffix}", GlobalValueSetType)).Count > 0;
            if (!hasLocal || hasLocalWithSuffix)
            {
                continue;
            }

            renames.Add((key, localKey, msgs));
        }

        foreach ((string oldKey, string newKey, List<DeployMessage> msgs) in renames)
        {
            messageMap[newKey] = msgs;
            messageMap.Remove(oldKey);
        }
    }

    private static bool HasUiBundleResourceMessages(
        Dictionary<string, List<DeployMessage>> messageMap,
        string appFullName)
    {
        string prefix = $"{UiBundleResourceType}#{appFullName}/";
        return messageMap.Keys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal));
    }

    private static void AddUiBundleResponses(
        List<FileResponse> responses,
        Dictionary<string, List<DeployMessage>> messageMap,
        SourceComponent deployedComponent,
        string? projectDirectory)
    {
        string resourcePrefix = $"{UiBundleResourceType}#{deployedComponent.FullName}/";
        string bundlePrefix = $"{deployedComponent.FullName}/";

        foreach ((string key, List<DeployMessage> msgs) in messageMap)
        {
            if (!key.StartsWith(resourcePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (DeployMessage msg in msgs)
            {
                if (IsUiBundleInternalPath(msg.FullName))
                {
                    continue;
                }

                ComponentStatus state = GetState(msg);
                string rel = msg.FullName.StartsWith(bundlePrefix, StringComparison.Ordinal)
                    ? msg.FullName[bundlePrefix.Length..]
                    : msg.FullName;
                string filePath = ResolveProjectPath(
                    Path.Combine(deployedComponent.Content!, rel.Replace('/', Path.DirectorySeparatorChar)),
                    projectDirectory);

                if (state == ComponentStatus.Failed)
                {
                    ComponentDiagnostic diag = DeployDiagnosticParser.Parse(deployedComponent, msg);
                    responses.Add(new FileResponse(
                        deployedComponent.FullName,
                        deployedComponent.Type.Name,
                        state,
                        filePath,
                        diag.Error,
                        diag.ProblemType,
                        diag.LineNumber,
                        diag.ColumnNumber));
                }
                else
                {
                    responses.Add(new FileResponse(
                        deployedComponent.FullName,
                        deployedComponent.Type.Name,
                        state,
                        filePath));
                }
            }
        }

        string bundleKey = ToKey(deployedComponent.Type.Name, deployedComponent.FullName);
        if (!string.IsNullOrEmpty(deployedComponent.Xml)
            && messageMap.TryGetValue(bundleKey, out List<DeployMessage>? bundleMsgs)
            && bundleMsgs.Count > 0)
        {
            ComponentStatus bundleState = GetState(bundleMsgs[0]);
            if (bundleState != ComponentStatus.Failed)
            {
                responses.Add(new FileResponse(
                    deployedComponent.FullName,
                    deployedComponent.Type.Name,
                    bundleState,
                    ResolveProjectPath(deployedComponent.Xml, projectDirectory)));
            }
        }
    }

    private static void AddComponentResponses(
        List<FileResponse> responses,
        SourceComponent component,
        List<DeployMessage> messages,
        string? projectDirectory)
    {
        foreach (DeployMessage message in messages)
        {
            ComponentStatus state = GetState(message);
            if (state == ComponentStatus.Failed)
            {
                ComponentDiagnostic diag = DeployDiagnosticParser.Parse(component, message);
                responses.Add(new FileResponse(
                    component.FullName,
                    component.Type.Name,
                    state,
                    diag.FilePath is null ? null : ResolveProjectPath(diag.FilePath, projectDirectory),
                    diag.Error,
                    diag.ProblemType,
                    diag.LineNumber,
                    diag.ColumnNumber));
                continue;
            }

            if (ShouldWalkContentForDeploy(component))
            {
                foreach (string filePath in component.WalkContent())
                {
                    responses.Add(new FileResponse(
                        component.FullName,
                        component.Type.Name,
                        state,
                        ResolveProjectPath(filePath, projectDirectory)));
                }
            }

            if (!string.IsNullOrEmpty(component.Xml))
            {
                responses.Add(new FileResponse(
                    component.FullName,
                    component.Type.Name,
                    state,
                    ResolveProjectPath(component.Xml, projectDirectory)));
            }
        }
    }

    private static List<DeployMessage>? FindDeleteMessagesByFullNameSuffix(
        Dictionary<string, List<DeployMessage>> messageMap,
        SourceComponent component,
        ComponentSet components)
    {
        if (string.IsNullOrEmpty(component.Type.FolderType))
        {
            return null;
        }

        string prefix = $"{component.Type.Name}#";
        foreach ((string key, List<DeployMessage> msgs) in messageMap)
        {
            if (!key.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            string messageFullName = key[prefix.Length..];
            if (component.FullName.EndsWith($"/{messageFullName}", StringComparison.Ordinal)
                && msgs.Any(m => m.Deleted)
                && components.GetComponentFilenames(new MetadataMember(messageFullName, component.Type.Name)).Count == 0)
            {
                return msgs;
            }
        }

        return null;
    }

    private static void AddDeleteNotFoundResponses(
        List<FileResponse> responses,
        Dictionary<string, List<DeployMessage>> messageMap,
        ComponentSet components)
    {
        foreach ((string key, List<DeployMessage> msgs) in messageMap)
        {
            if (!key.Contains("destructiveChanges", StringComparison.Ordinal) || !key.EndsWith(".xml", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (DeployMessage msg in msgs)
            {
                if (!IsComponentNotFoundWarning(msg))
                {
                    continue;
                }

                string typeName = msg.ComponentType!;
                string prefix = $"No {typeName} named: ";
                string fullName = msg.Problem![prefix.Length..];
                if (fullName.EndsWith(" found", StringComparison.Ordinal))
                {
                    fullName = fullName[..^" found".Length];
                }

                IReadOnlyList<string> fileNames = components.GetComponentFilenames(
                    new MetadataMember(fullName, typeName));
                if (fileNames.Count > 0)
                {
                    foreach (string fileName in fileNames)
                    {
                        responses.Add(new FileResponse(fullName, typeName, ComponentStatus.Deleted, fileName));
                    }

                    continue;
                }

                foreach (SourceComponent component in components.GetSourceComponents())
                {
                    if (!string.Equals(component.Type.Name, typeName, StringComparison.Ordinal)
                        || !component.FullName.EndsWith($"/{fullName}", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    IReadOnlyList<string> suffixFiles = components.GetComponentFilenames(
                        new MetadataMember(component.FullName, component.Type.Name));
                    if (suffixFiles.Count > 0)
                    {
                        foreach (string fileName in suffixFiles)
                        {
                            responses.Add(new FileResponse(component.FullName, typeName, ComponentStatus.Deleted, fileName));
                        }

                        break;
                    }
                }
            }
        }
    }

    private static bool IsComponentNotFoundWarning(DeployMessage message) =>
        !string.IsNullOrEmpty(message.ComponentType)
        && string.Equals(message.ProblemType, "Warning", StringComparison.Ordinal)
        && !string.IsNullOrEmpty(message.Problem)
        && message.Problem.StartsWith($"No {message.ComponentType} named: ", StringComparison.Ordinal);

    private static bool ShouldWalkContentForDeploy(SourceComponent component) =>
        !string.IsNullOrEmpty(component.Content)
        && (component.Type.Children is null
            || component.Type.Children.Types.Values.Any(t =>
                t.UnaddressableWithoutParent == true || t.IsAddressable == false));

    private static bool ShouldWalkContentForRetrieve(SourceComponent component) =>
        component.Type.Children is null
        || component.Type.Children.Types.Values.Any(t => t.UnaddressableWithoutParent == true);

    private static string ResolveProjectPath(string filePath, string? projectDirectory)
    {
        if (string.IsNullOrEmpty(projectDirectory) || Path.IsPathRooted(filePath))
        {
            return filePath;
        }

        string cwd = Directory.GetCurrentDirectory();
        if (string.Equals(cwd, projectDirectory, StringComparison.Ordinal))
        {
            return filePath;
        }

        return Path.Combine(projectDirectory, filePath);
    }

    private static string StripZipPrefix(string fileName)
    {
        string normalized = fileName.Replace('\\', '/');
        return normalized.StartsWith("zip/", StringComparison.Ordinal)
            ? normalized["zip/".Length..]
            : fileName;
    }

    private static string ToKey(string typeName, string fullName) =>
        $"{typeName}#{fullName.Replace('\\', '/')}";
}
