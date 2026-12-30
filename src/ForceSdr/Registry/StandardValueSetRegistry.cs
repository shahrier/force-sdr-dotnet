using System.Text.Json.Serialization;

namespace ForceSdr.Registry;

/// <summary>
/// StandardValueSet metadata reference data loaded from <c>stdValueSetRegistry.json</c>.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StandardValueSetRegistry
{
    [JsonPropertyName("fullnames")]
    public required IReadOnlyList<string> FullNames { get; init; }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="fullName"/> is a registered standard value set name.
    /// </summary>
    public bool Contains(string fullName, StringComparison comparison = StringComparison.Ordinal)
    {
        ArgumentNullException.ThrowIfNull(fullName);

        foreach (string entry in FullNames)
        {
            if (string.Equals(entry, fullName, comparison))
            {
                return true;
            }
        }

        return false;
    }
}
