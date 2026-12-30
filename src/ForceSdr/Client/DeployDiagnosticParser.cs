using System.Globalization;
using System.Text.RegularExpressions;
using ForceSdr.Resolve;

namespace ForceSdr.Client;

/// <summary>
/// Parses Metadata API <see cref="DeployMessage"/> failures into structured <see cref="ComponentDiagnostic"/> records.
/// Mirrors <c>diagnosticUtil.ts</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public static partial class DeployDiagnosticParser
{
    private const string LwcTypeName = "LightningComponentBundle";
    private const string AuraTypeName = "AuraDefinitionBundle";

    [GeneratedRegex(@"(?:\[Line: (\d+), Col: (\d+)] )?(.*)", RegexOptions.CultureInvariant)]
    private static partial Regex LwcLocationRegex();

    [GeneratedRegex(@"(\d+),\s?(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex AuraLocationRegex();

    public static ComponentDiagnostic Parse(SourceComponent? component, DeployMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (string.IsNullOrEmpty(message.Problem))
        {
            string name = component?.FullName ?? message.FullName;
            throw new MetadataApiException(
                $"Unable to parse deploy diagnostic with empty problem for component {name}.");
        }

        string? typeName = component?.Type.Name ?? message.ComponentType;
        string problem = message.Problem;

        return typeName switch
        {
            LwcTypeName => ParseLwc(component, message, problem),
            AuraTypeName => ParseAura(component, message, problem),
            _ => ParseDefault(component, message, problem)
        };
    }

    private static ComponentDiagnostic ParseLwc(SourceComponent? component, DeployMessage message, string problem)
    {
        string? filePath = ResolveFilePath(component, message.FileName);
        Match match = LwcLocationRegex().Match(problem);
        if (match.Success
            && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int line)
            && line > 0
            && int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int col)
            && col > 0
            && match.Groups[3].Value.Length > 0)
        {
            string lwcError = match.Groups[3].Value;
            return new ComponentDiagnostic(
                Error: AppendLocation(lwcError, line, col),
                ProblemType: "Error",
                FilePath: filePath,
                LineNumber: line,
                ColumnNumber: col);
        }

        return new ComponentDiagnostic(
            Error: problem,
            ProblemType: "Error",
            FilePath: filePath);
    }

    private static ComponentDiagnostic ParseAura(SourceComponent? component, DeployMessage message, string problem)
    {
        string? filePath = ResolveFilePath(component, message.FileName);
        Match match = AuraLocationRegex().Match(problem);
        if (match.Success
            && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int line)
            && line >= 0
            && int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int col)
            && col >= 0)
        {
            return new ComponentDiagnostic(
                Error: AppendLocation(problem, line, col),
                ProblemType: "Error",
                FilePath: filePath,
                LineNumber: line,
                ColumnNumber: col);
        }

        return new ComponentDiagnostic(
            Error: problem,
            ProblemType: "Error",
            FilePath: filePath);
    }

    private static ComponentDiagnostic ParseDefault(SourceComponent? component, DeployMessage message, string problem)
    {
        string? filePath = ResolveFilePath(component, message.FileName);
        string problemType = string.IsNullOrEmpty(message.ProblemType) ? "Error" : message.ProblemType;

        if (message.LineNumber is > 0 and int line && message.ColumnNumber is > 0 and int col)
        {
            return new ComponentDiagnostic(
                Error: AppendLocation(problem, line, col),
                ProblemType: problemType,
                FilePath: filePath,
                LineNumber: line,
                ColumnNumber: col);
        }

        return new ComponentDiagnostic(
            Error: problem,
            ProblemType: problemType,
            FilePath: filePath);
    }

    private static string? ResolveFilePath(SourceComponent? component, string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return null;
        }

        if (component is null)
        {
            return fileName;
        }

        string targetBaseName = Path.GetFileName(fileName);
        foreach (string contentPath in component.WalkContent())
        {
            if (contentPath.EndsWith(targetBaseName, StringComparison.Ordinal))
            {
                return contentPath;
            }
        }

        return component.Xml;
    }

    private static string AppendLocation(string error, int line, int column) =>
        $"{error} ({line}:{column})";
}
