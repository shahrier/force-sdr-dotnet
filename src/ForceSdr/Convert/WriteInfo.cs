using System.Text;

namespace ForceSdr.Convert;

/// <summary>
/// Represents a single converted output file and a lazy factory for its byte stream.
/// </summary>
public sealed record WriteInfo(string OutputPath, Func<Stream> OpenSource)
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static WriteInfo FromBytes(string outputPath, byte[] bytes) =>
        new(outputPath, () => new MemoryStream(bytes, writable: false));

    public static WriteInfo FromUtf8(string outputPath, string text)
    {
        byte[] bytes = Utf8NoBom.GetBytes(text);
        return FromBytes(outputPath, bytes);
    }
}
