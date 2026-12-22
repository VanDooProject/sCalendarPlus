using System.Buffers.Binary;

namespace SCalenderPlus.Core.Branding;

/// <summary>
/// What an uploaded logo is, read from its own bytes and never from what the client says. Only PNG and WebP: they
/// cannot carry scripts, unlike SVG.
/// </summary>
public sealed record LogoImage(string ContentType, int Width, int Height)
{
    public const int MaxBytes = 256 * 1024;

    /// <summary>Longest side in pixels.</summary>
    public const int MaxSide = 2000;

    public const string Png = "image/png";
    public const string WebP = "image/webp";

    /// <summary>Null when it is neither, or its header is broken.</summary>
    public static LogoImage? Read(ReadOnlySpan<byte> data)
    {
        // Signature, then the IHDR chunk: length, type, width, height.
        if (data.Length >= 33 && IsPng(data))
        {
            return Of(Png, BinaryPrimitives.ReadUInt32BigEndian(data[16..]), BinaryPrimitives.ReadUInt32BigEndian(data[20..]));
        }

        if (data.Length < 30 || !data.StartsWith("RIFF"u8) || !data[8..].StartsWith("WEBP"u8))
        {
            return null;
        }

        var chunk = data[12..16];
        var body = data[20..];
        if (chunk.SequenceEqual("VP8X"u8))
        {
            return Of(WebP, 1 + UInt24(body[4..]), 1 + UInt24(body[7..]));
        }

        if (chunk.SequenceEqual("VP8L"u8) && body[0] == 0x2f)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(body[1..]);
            return Of(WebP, 1 + (bits & 0x3fff), 1 + ((bits >> 14) & 0x3fff));
        }

        return chunk.SequenceEqual("VP8 "u8) && body[3..].StartsWith((ReadOnlySpan<byte>)[0x9d, 0x01, 0x2a])
            ? Of(WebP, (uint)BinaryPrimitives.ReadUInt16LittleEndian(body[6..]) & 0x3fff, (uint)BinaryPrimitives.ReadUInt16LittleEndian(body[8..]) & 0x3fff)
            : null;
    }

    private static bool IsPng(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]) && data[12..].StartsWith("IHDR"u8);

    private static uint UInt24(ReadOnlySpan<byte> data) => data[0] | ((uint)data[1] << 8) | ((uint)data[2] << 16);

    private static LogoImage? Of(string type, uint width, uint height) =>
        width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue ? new(type, (int)width, (int)height) : null;
}
