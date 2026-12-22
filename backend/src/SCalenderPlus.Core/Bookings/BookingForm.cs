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

    /// <summary>A VAT id with country prefix, without an address (<see cref="BillingAddress"/> has its own).</summary>
    VatId,

    /// <summary>Uploaded files, answered with the tokens of the uploads (<see cref="BookingFile"/>).</summary>
    File,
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
        [BookingFieldType.VatId] = "vat_id",
        [BookingFieldType.File] = "file",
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

/// <summary>
/// Holds when the select <paramref name="Field"/> was asked and answered with one of <paramref name="Options"/>.
/// This makes different flows through one form; conditions can build on fields that have one themselves.
/// </summary>
/// <param name="Field">Key of an earlier select.</param>
/// <param name="Options">Keys of its options, so renaming or translating one changes no flow.</param>
public sealed record BookingCondition(string Field, IReadOnlyList<string> Options);

/// <summary>A choice of a select.</summary>
/// <param name="Key">Stable name of the choice: what guests' browsers send and conditions refer to.</param>
/// <param name="Label">In the page's language.</param>
/// <param name="Translations">The label by locale.</param>
public sealed record BookingOption(string Key, string Label, IReadOnlyDictionary<string, string>? Translations = null);

/// <summary>Texts of a field in another language; null = as in the page's language.</summary>
public sealed record BookingFieldTexts(string? Label = null, string? Help = null, string? PatternMessage = null);

/// <summary>A field of the page's form (the guest's name is always asked and not listed).</summary>
/// <param name="Key">Stable name of the answer, unique in the form.</param>
/// <param name="MinLength">Text and textarea.</param>
/// <param name="MaxLength">Text and textarea.</param>
/// <param name="Min">Number.</param>
/// <param name="Max">Number.</param>
/// <param name="Options">Select: the choices.</param>
/// <param name="Hidden">Kept with its settings, but not asked.</param>
/// <param name="ShowIf">Asked only after certain answers to an earlier select; null = always.</param>
/// <param name="Translations">Label, help and pattern message by locale; the field's own ones are in the page's language.</param>
/// <param name="Pattern">Text: a regular expression the whole answer has to match (<see cref="TryPattern"/>).</param>
/// <param name="PatternMessage">What guests read when it does not; null = a general sentence.</param>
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
    IReadOnlyList<BookingOption>? Options = null,
    bool Hidden = false,
    BookingCondition? ShowIf = null,
    IReadOnlyDictionary<string, BookingFieldTexts>? Translations = null,
    string? Pattern = null,
    string? PatternMessage = null)
{
    public const int KeyMaxLength = 40;
    public const int LabelMaxLength = 300;
    public const int HelpMaxLength = 500;
    public const int TextMaxLength = 500;
    public const int TextAreaMaxLength = 5000;
    public const int PatternMaxLength = 200;
    public const int PatternMessageMaxLength = 200;
    public const int MaxOptions = 50;
    public const int OptionMaxLength = 200;

    /// <summary>The longest answer of text fields whatever <see cref="MaxLength"/> says.</summary>
    public static int LengthLimit(BookingFieldType type) => type == BookingFieldType.TextArea ? TextAreaMaxLength : TextMaxLength;

    /// <summary>
    /// The expression for whole answers, or null when it is no valid one. Hosts write it and guests feed it, so it
    /// runs without backtracking: linear time, and no look-around, back references or huge repetitions.
    /// </summary>
    public static Regex? TryPattern(string pattern)
    {
        const RegexOptions options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
        try
        {
            // On its own first: "a)|(b" is only valid inside the group.
            _ = new Regex(pattern, options, _patternTimeout);
            return new Regex($"^(?:{pattern})\\z", options, _patternTimeout);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static bool IsValidKey(string? key) => key is { Length: > 0 and <= KeyMaxLength } && KeyPattern().IsMatch(key);

    private static readonly TimeSpan _patternTimeout = TimeSpan.FromMilliseconds(100);

    [GeneratedRegex("^[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}

public sealed record BookingForm(IReadOnlyList<BookingField> Fields)
{
    public const int MaxFields = 40;

    public static BookingForm Empty { get; } = new([]);

    /// <summary>
    /// The form as guests get it: without hidden fields and without those that depend on one (their condition can
    /// never hold).
    /// </summary>
    public BookingForm Visible()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        return new BookingForm([.. Fields.Where(f => !f.Hidden && (f.ShowIf is null || keys.Contains(f.ShowIf.Field)) && keys.Add(f.Key))]);
    }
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
/// <param name="Text">The normalized value: phone in E.164, date ISO, checkbox <c>true</c>/<c>false</c>, addresses as lines, files by name.</param>
public sealed record BookingAnswer(string Key, BookingFieldType Type, string Label, string Text, BookingAddress? Address = null, IReadOnlyList<BookingAnswerFile>? Files = null);

/// <summary>An uploaded file of an answer; <paramref name="Id"/> is that of its <see cref="BookingFile"/>, which may be deleted already.</summary>
public sealed record BookingAnswerFile(Guid Id, string Name, int Size);

public sealed record BookingAnswers(IReadOnlyList<BookingAnswer> Items)
{
    public static BookingAnswers Empty { get; } = new([]);
}
