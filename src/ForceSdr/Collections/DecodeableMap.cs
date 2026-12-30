using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace ForceSdr.Collections;

/// <summary>
/// An insertion-ordered dictionary that matches keys both verbatim and URL-decoded.
/// Mirrors <c>DecodeableMap</c> from <c>@salesforce/source-deploy-retrieve</c> (used for
/// URL-escaped metadata names such as <c>Layout</c> filenames containing <c>%28</c>/<c>%2E</c>).
/// </summary>
internal sealed class DecodeableMap<TValue> : IEnumerable<KeyValuePair<string, TValue>>
{
    private readonly OrderedDictionary<string, TValue> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _decodedToEncoded = new(StringComparer.Ordinal);

    public int Count => _items.Count;

    public IEnumerable<TValue> Values => _items.Values;

    public bool ContainsKey(string key) =>
        GetExistingKey(key) is not null;

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out TValue value)
    {
        string? existingKey = GetExistingKey(key);
        if (existingKey is not null)
        {
            return _items.TryGetValue(existingKey, out value);
        }

        value = default;
        return false;
    }

    public TValue this[string key]
    {
        get
        {
            string? existingKey = GetExistingKey(key);
            if (existingKey is not null)
            {
                return _items[existingKey];
            }

            throw new KeyNotFoundException($"Key '{key}' was not found.");
        }
        set
        {
            string targetKey = GetExistingKey(key, recordMapping: true) ?? key;
            _items[targetKey] = value;
        }
    }

    public bool Remove(string key)
    {
        string? existingKey = GetExistingKey(key);
        return existingKey is not null && _items.Remove(existingKey);
    }

    public IEnumerator<KeyValuePair<string, TValue>> GetEnumerator() =>
        _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() =>
        GetEnumerator();

    private string? GetExistingKey(string key, bool recordMapping = false)
    {
        if (_items.ContainsKey(key))
        {
            return key;
        }

        try
        {
            string decoded = Uri.UnescapeDataString(key);
            if (!string.Equals(key, decoded, StringComparison.Ordinal))
            {
                if (recordMapping)
                {
                    _decodedToEncoded[decoded] = key;
                }

                if (_items.ContainsKey(decoded))
                {
                    return decoded;
                }
            }
            else if (_decodedToEncoded.TryGetValue(decoded, out string? encoded)
                && _items.ContainsKey(encoded))
            {
                return encoded;
            }
        }
        catch (UriFormatException)
        {
            // Ignore malformed percent-escape sequences and fall back to exact matching.
        }

        return null;
    }
}
