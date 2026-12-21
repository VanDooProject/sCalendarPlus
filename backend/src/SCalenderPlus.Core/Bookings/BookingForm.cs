using System.Text.RegularExpressions;

namespace SCalenderPlus.Core.Bookings;

/// <summary>What a form field asks for; decides control and validation. Stored by <see cref="BookingFieldTypes">name</see>.</summary>
public enum BookingFieldType
{
    Text,
    TextArea,
    Email,
    Phone,
    Address,

    /// <summary>An address with a recipient name, optional company and VAT id.</summary>
    BillingAddress,
    Number,
    Date,
    Url,
    Select,

    /// <summary>Required = must be ticked (consent).</summary>
    Checkbox,
}

/// <summary>API and storage names of <see cref="BookingFieldType"/>.</summary>
public static class BookingFieldTypes
{
    private static readonly Dictionary<BookingFieldType, string> _names = new()
    {
        [BookingFieldType.Text] = "text",
        [BookingFieldType.TextArea] = "textarea",
        [BookingFieldType.Email] = "email",
        [BookingFieldType.Phone] = "phone",
        [BookingFieldType.Address] = "address",
        [BookingFieldType.BillingAddress] = "billing_address",
        [BookingFieldType.Number] = "number",
        [BookingFieldType.Date] = "date",
        [BookingFieldType.Url] = "url",
        [BookingFieldType.Select] = "select",
        [BookingFieldType.Checkbox] = "checkbox",
    };

    private static readonly Dictionary<string, BookingFieldType> _types = _names.ToDictionary(n => n.Value, n => n.Key, StringComparer.Ordinal);

    public static IEnumerable<string> Names => _names.Values;

    public static string Format(BookingFieldType type) => _names[type];

    public static bool TryParse(string? name, out BookingFieldType type)
    {
        type = default;
        return name is not null && _types.TryGetValue(name, out type);
    }
}

/// <summary>A field of the page's form (the guest's name is always asked and not listed).</summary>
/// <param name="Key">Stable name of the answer, unique in the form.</param>
/// <param name="MinLength">Text and textarea.</param>
/// <param name="MaxLength">Text and textarea.</param>
/// <param name="Min">Number.</param>
/// <param name="Max">Number.</param>
/// <param name="Options">Select: the choices.</param>
public sealed partial record BookingField(
    string Key,
    BookingFieldType Type,
    string Label,
    bool Required = false,
    string? Help = null,
    int? MinLength = null,
    int? MaxLength = null,
    decimal? Min = null,
    decimal? Max = null,
    IReadOnlyList<string>? Options = null)
{
    public const int KeyMaxLength = 40;
    public const int LabelMaxLength = 300;
    public const int HelpMaxLength = 500;
    public const int TextMaxLength = 500;
    public const int TextAreaMaxLength = 5000;
    public const int MaxOptions = 50;
    public const int OptionMaxLength = 200;

    /// <summary>The longest answer of text fields whatever <see cref="MaxLength"/> says.</summary>
    public static int LengthLimit(BookingFieldType type) => type == BookingFieldType.TextArea ? TextAreaMaxLength : TextMaxLength;

    public static bool IsValidKey(string? key) => key is { Length: > 0 and <= KeyMaxLength } && KeyPattern().IsMatch(key);

    [GeneratedRegex("^[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}

public sealed record BookingForm(IReadOnlyList<BookingField> Fields)
{
    public const int MaxFields = 40;

    public static BookingForm Empty { get; } = new([]);
}

/// <summary>An answered address; <see cref="Name"/>, <see cref="Company"/> and <see cref="VatId"/> only for billing addresses.</summary>
/// <param name="Country">ISO 3166-1 alpha-2.</param>
public sealed record BookingAddress(
    string Street,
    string PostalCode,
    string City,
    string Country,
    string? Line2 = null,
    string? Region = null,
    string? Name = null,
    string? Company = null,
    string? VatId = null);

/// <summary>
/// An answer with the field's type and label at booking time, so later changes of the form don't affect it.
/// </summary>
/// <param name="Text">The normalized value: phone in E.164, date ISO, checkbox <c>true</c>/<c>false</c>, addresses as lines.</param>
public sealed record BookingAnswer(string Key, BookingFieldType Type, string Label, string Text, BookingAddress? Address = null);

public sealed record BookingAnswers(IReadOnlyList<BookingAnswer> Items)
{
    public static BookingAnswers Empty { get; } = new([]);
}
