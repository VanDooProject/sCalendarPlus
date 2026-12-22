using SCalenderPlus.Core.Bookings;

namespace SCalenderPlus.Core.Tests;

public sealed class BookingFileTypesTests
{
    [Theory]
    [InlineData("255044462D312E37", "application/pdf")]
    [InlineData("FFD8FFE000104A46", "image/jpeg")]
    [InlineData("89504E470D0A1A0A00", "image/png")]
    [InlineData("524946460000000057454250", "image/webp")]
    [InlineData("524946460000000057415645", null)] // WAVE
    [InlineData("5249464600", null)]
    [InlineData("4D5A9000", null)] // exe
    [InlineData("3C7376673E", null)] // <svg>
    [InlineData("", null)]
    public void The_content_tells_the_type(string hex, string? expected) =>
        Assert.Equal(expected, BookingFileTypes.Recognize(Convert.FromHexString(hex)));

    [Theory]
    [InlineData("Plan für Mia.pdf", "Plan für Mia.pdf")]
    [InlineData("SCAN.PDF", "SCAN.pdf")]
    [InlineData("C:\\temp\\a.pdf", "a.pdf")]
    [InlineData("../../etc/passwd", "passwd.pdf")]
    [InlineData("invoice.exe", "invoice.exe.pdf")]
    [InlineData("a\r\nb\u202Efdp.exe", "abfdp.exe.pdf")]
    [InlineData("a\"b.pdf", "ab.pdf")]
    [InlineData(".pdf", "pdf.pdf")]
    [InlineData("", "file.pdf")]
    [InlineData(null, "file.pdf")]
    public void Names_are_safe_and_fit_the_type(string? name, string expected) =>
        Assert.Equal(expected, BookingFileTypes.SafeName(name, BookingFileTypes.Pdf));

    [Fact]
    public void Long_names_are_cut_before_the_ending()
    {
        var name = BookingFileTypes.SafeName(new string('x', 195) + "😀😀.jpeg", BookingFileTypes.Jpeg);
        Assert.Equal(new string('x', 195) + ".jpeg", name);
    }
}
