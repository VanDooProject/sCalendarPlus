using System.Buffers.Binary;
using System.Text;
using SCalendarPlus.Core.Branding;

namespace SCalendarPlus.Core.Tests.Branding;

public sealed class BrandTests
{
    [Theory]
    [InlineData("#1a73e8", true)]
    [InlineData("#ABCDEF", true)]
    [InlineData("1a73e8", false)]
    [InlineData("#1a73e", false)]
    [InlineData("#1a73e8;", false)]
    [InlineData("#1a73e8\n", false)]
    [InlineData("red", false)]
    [InlineData(null, false)]
    public void Colors_are_six_hex_digits(string? color, bool valid) => Assert.Equal(valid, Brand.IsValidColor(color));

    [Theory]
    [InlineData("#000000", "#ffffff")]
    [InlineData("#2563eb", "#ffffff")]
    [InlineData("#ffffff", "#000000")]
    [InlineData("#ffd400", "#000000")]
    [InlineData("#00ff00", "#000000")]
    public void Text_on_a_color_is_readable(string color, string text) => Assert.Equal(text, Brand.TextOn(color));

    [Fact]
    public void Png_size_is_read_from_the_header()
    {
        byte[] png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, 1, 0x2c, 0, 0, 0, 0x64, 8, 6, 0, 0, 0, 1, 2, 3, 4];

        Assert.Equal(new LogoImage(LogoImage.Png, 300, 100), LogoImage.Read(png));
        Assert.Null(LogoImage.Read(png.AsSpan(0, 24)));
    }

    [Fact]
    public void WebP_size_is_read_from_all_three_formats()
    {
        Assert.Equal(new LogoImage(LogoImage.WebP, 300, 100), LogoImage.Read(WebP("VP8X", [0, 0, 0, 0, 0x2b, 1, 0, 99, 0, 0])));

        var lossless = new byte[10];
        lossless[0] = 0x2f;
        BinaryPrimitives.WriteUInt32LittleEndian(lossless.AsSpan(1), 299u | (99u << 14));
        Assert.Equal(new LogoImage(LogoImage.WebP, 300, 100), LogoImage.Read(WebP("VP8L", lossless)));

        Assert.Equal(new LogoImage(LogoImage.WebP, 300, 100), LogoImage.Read(WebP("VP8 ", [0, 0, 0, 0x9d, 0x01, 0x2a, 0x2c, 1, 100, 0])));
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>")]
    [InlineData("GIF89a..................................")]
    [InlineData("RIFF....WAVEfmt ....................")]
    [InlineData("")]
    public void Everything_else_is_refused(string content) => Assert.Null(LogoImage.Read(Encoding.ASCII.GetBytes(content)));

    private static byte[] WebP(string chunk, byte[] body) =>
        [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, .. Encoding.ASCII.GetBytes(chunk), 0, 0, 0, 0, .. body];
}
