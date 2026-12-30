using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;

namespace ForceSdr.Resolve;

/// <summary>
/// Evaluates Salesforce <c>.forceignore</c> rules using gitignore-compatible matching semantics.
/// Mirrors <c>ForceIgnore</c> from <c>@salesforce/source-deploy-retrieve</c>.
/// </summary>
public sealed class ForceIgnore
{
    public const string FileName = ".forceignore";

    /// <summary>
    /// Built-in default ignore entries prepended to every loaded <c>.forceignore</c> file, matching upstream SDR.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultIgnorePatterns =
    [
        "**/*.dup",
        "**/.*",
        "!.sf",
        "**/.sf/**",
        "!**/.sf/orgs",
        "!**/.sf/orgs/**",
        "**/.sf/orgs/*/**",
        "!**/.sf/orgs/*/remoteMetadata",
        "!**/.sf/orgs/*/remoteMetadata/**",
        "**/package2-descriptor.json",
        "**/package2-manifest.json",
    ];

    /// <summary>
    /// A <see cref="ForceIgnore"/> instance that accepts all paths.
    /// </summary>
    public static ForceIgnore Empty { get; } = new(null, []);

    private readonly string? _rootDirectory;
    private readonly IgnoreRule[] _rules;
    private readonly ConcurrentDictionary<string, bool> _directoryVerdictCache = new(StringComparer.Ordinal);

    private ForceIgnore(string? rootDirectory, IgnoreRule[] rules)
    {
        _rootDirectory = rootDirectory;
        _rules = rules;
    }

    /// <summary>
    /// Parses a <c>.forceignore</c> file from disk, prepending <see cref="DefaultIgnorePatterns"/>.
    /// Returns <see cref="Empty"/> if the file cannot be read.
    /// </summary>
    public static ForceIgnore FromFile(string forceIgnorePath)
    {
        ArgumentNullException.ThrowIfNull(forceIgnorePath);

        try
        {
            if (!File.Exists(forceIgnorePath))
            {
                return Empty;
            }

            string contents = File.ReadAllText(forceIgnorePath, Encoding.UTF8);
            string fullPath = Path.GetFullPath(forceIgnorePath);
            string dir = Path.GetDirectoryName(fullPath) ?? string.Empty;
            return FromContent(dir, contents);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }

    /// <summary>
    /// Parses <c>.forceignore</c> rule text rooted at <paramref name="rootDirectory"/>, prepending <see cref="DefaultIgnorePatterns"/>.
    /// </summary>
    public static ForceIgnore FromContent(string rootDirectory, string content)
    {
        ArgumentNullException.ThrowIfNull(rootDirectory);
        ArgumentNullException.ThrowIfNull(content);

        var rules = new List<IgnoreRule>(DefaultIgnorePatterns.Count + 16);
        foreach (string pattern in DefaultIgnorePatterns)
        {
            if (TryCompileRule(pattern, out IgnoreRule? rule))
            {
                rules.Add(rule);
            }
        }

        foreach (string line in content.Split(["\r\n", "\n", "\r"], StringSplitOptions.None))
        {
            if (TryCompileRule(line, out IgnoreRule? rule))
            {
                rules.Add(rule);
            }
        }

        string normalizedRoot = Path.GetFullPath(rootDirectory);
        return new ForceIgnore(normalizedRoot, [.. rules]);
    }

    /// <summary>
    /// Walks upward from <paramref name="seedPath"/> looking for <c>.forceignore</c>.
    /// Returns <see cref="Empty"/> if none is found.
    /// </summary>
    public static ForceIgnore FindAndCreate(string seedPath)
    {
        ArgumentNullException.ThrowIfNull(seedPath);

        string fullSeed = Path.GetFullPath(seedPath);
        string? currentDir = Directory.Exists(fullSeed) ? fullSeed : Path.GetDirectoryName(fullSeed);

        while (!string.IsNullOrEmpty(currentDir))
        {
            string candidate = Path.Combine(currentDir, FileName);
            if (File.Exists(candidate))
            {
                return FromFile(candidate);
            }

            string? parent = Path.GetDirectoryName(currentDir);
            if (parent == currentDir)
            {
                break;
            }

            currentDir = parent;
        }

        return Empty;
    }

    public bool Denies(string fsPath, bool? isDirectory = null)
    {
        if (_rootDirectory is null || _rules.Length == 0 || string.IsNullOrEmpty(fsPath))
        {
            return false;
        }

        string absolutePath = Path.IsPathRooted(fsPath)
            ? Path.GetFullPath(fsPath)
            : Path.GetFullPath(fsPath, _rootDirectory);

        string relative = Path.GetRelativePath(_rootDirectory, absolutePath);
        if (relative == "." || relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            return false;
        }

        string posixRelative = MetadataPath.NormalizeToPosix(relative).TrimEnd('/');
        if (string.IsNullOrEmpty(posixRelative))
        {
            return false;
        }

        // First check whether any ancestor directory is ignored; gitignore does not re-include files beneath an ignored dir.
        int slashIndex = posixRelative.IndexOf('/');
        while (slashIndex >= 0)
        {
            string ancestor = posixRelative[..slashIndex];
            if (_directoryVerdictCache.GetOrAdd(
                ancestor,
                static (path, self) => self.EvaluateRules(path, isDirectory: true),
                this))
            {
                return true;
            }

            slashIndex = posixRelative.IndexOf('/', slashIndex + 1);
        }

        if (EvaluateRules(posixRelative, isDirectory: false))
        {
            return true;
        }

        bool couldBeDir = isDirectory ?? !File.Exists(absolutePath);
        return couldBeDir && EvaluateRules(posixRelative, isDirectory: true);
    }

    public bool Accepts(string fsPath, bool? isDirectory = null) =>
        !Denies(fsPath, isDirectory);

    private bool EvaluateRules(string posixPath, bool isDirectory)
    {
        bool ignored = false;
        foreach (IgnoreRule rule in _rules)
        {
            if (rule.DirectoryOnly && !isDirectory)
            {
                continue;
            }

            if (rule.Regex.IsMatch(posixPath))
            {
                ignored = !rule.Negated;
            }
        }

        return ignored;
    }

    private static bool TryCompileRule(string rawLine, [NotNullWhen(true)] out IgnoreRule? rule)
    {
        rule = null;
        if (string.IsNullOrEmpty(rawLine))
        {
            return false;
        }

        string line = TrimUnescapedTrailingSpaces(rawLine);
        if (line.Length == 0 || line[0] == '#')
        {
            return false;
        }

        bool negated = false;
        if (line[0] == '!')
        {
            negated = true;
            line = line[1..];
        }

        // Check interior '/' before stripping unescaped trailing spaces so patterns like "temp/   "
        // stay anchored to the root directory, matching node-ignore behavior.
        string rawAfterNegation = negated ? rawLine[1..] : rawLine;
        string rawAfterLeadingSlash = rawAfterNegation.StartsWith('/') ? rawAfterNegation[1..] : rawAfterNegation;
        int firstSlash = rawAfterLeadingSlash.IndexOf('/');
        bool anchored = rawAfterNegation.StartsWith('/')
            || (firstSlash >= 0 && firstSlash < rawAfterLeadingSlash.Length - 1);

        if (line.Length == 0)
        {
            return false;
        }

        bool directoryOnly = false;
        if (line.EndsWith('/'))
        {
            directoryOnly = true;
            line = line.TrimEnd('/');
        }

        if (line.Length == 0)
        {
            return false;
        }

        if (line.StartsWith('/'))
        {
            anchored = true;
            line = line[1..];
        }

        if (line.Length == 0)
        {
            return false;
        }

        string regexPattern = GlobToRegex(line, anchored);
        rule = new IgnoreRule(
            new Regex(regexPattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking),
            negated,
            directoryOnly);
        return true;
    }

    private static string TrimUnescapedTrailingSpaces(string line)
    {
        int end = line.Length;
        while (end > 0 && line[end - 1] == ' ')
        {
            int backslashes = 0;
            int idx = end - 2;
            while (idx >= 0 && line[idx] == '\\')
            {
                backslashes++;
                idx--;
            }

            if (backslashes % 2 == 1)
            {
                break;
            }

            end--;
        }

        return line[..end];
    }

    private static string GlobToRegex(string pattern, bool anchored)
    {
        var sb = new StringBuilder();
        sb.Append(anchored ? "^" : "(?:^|/)");

        int i = 0;
        while (i < pattern.Length)
        {
            char c = pattern[i];
            if (c == '\\' && i + 1 < pattern.Length)
            {
                sb.Append(Regex.Escape(pattern[i + 1].ToString()));
                i += 2;
                continue;
            }

            if (c == '*')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    // Double asterisk: match across directory boundaries.
                    bool atStartOrSlash = i == 0 || pattern[i - 1] == '/';
                    bool followedBySlash = i + 2 < pattern.Length && pattern[i + 2] == '/';
                    bool atEnd = i + 2 == pattern.Length;

                    if (atStartOrSlash && followedBySlash)
                    {
                        sb.Append("(?:.*/)?");
                        i += 3;
                        continue;
                    }

                    if (atStartOrSlash && atEnd)
                    {
                        sb.Append(".*");
                        i += 2;
                        continue;
                    }

                    sb.Append(".*");
                    i += 2;
                    continue;
                }

                sb.Append("[^/]*");
                i++;
                continue;
            }

            if (c == '?')
            {
                sb.Append("[^/]");
                i++;
                continue;
            }

            if (c == '[')
            {
                int close = FindClosingBracket(pattern, i + 1);
                if (close > i + 1)
                {
                    string inner = pattern[(i + 1)..close];
                    if (inner.StartsWith('!') || inner.StartsWith('^'))
                    {
                        sb.Append("[^");
                        sb.Append(inner[1..]);
                        sb.Append(']');
                    }
                    else
                    {
                        sb.Append('[');
                        sb.Append(inner);
                        sb.Append(']');
                    }

                    i = close + 1;
                    continue;
                }
            }

            sb.Append(Regex.Escape(c.ToString()));
            i++;
        }

        sb.Append('$');
        return sb.ToString();
    }

    private static int FindClosingBracket(string pattern, int start)
    {
        int i = start;
        if (i < pattern.Length && pattern[i] is '!' or '^')
        {
            i++;
        }

        if (i < pattern.Length && pattern[i] == ']')
        {
            i++;
        }

        while (i < pattern.Length)
        {
            if (pattern[i] == '\\' && i + 1 < pattern.Length)
            {
                i += 2;
                continue;
            }

            if (pattern[i] == ']')
            {
                return i;
            }

            i++;
        }

        return -1;
    }

    private sealed record IgnoreRule(Regex Regex, bool Negated, bool DirectoryOnly);
}
