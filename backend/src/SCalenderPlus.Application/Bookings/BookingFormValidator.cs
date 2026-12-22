using System.Globalization;
using System.Net.Mail;
using System.Text.Json;
using NodaTime.Text;
using PhoneNumbers;
using SCalenderPlus.Core.Bookings;

namespace SCalenderPlus.Application.Bookings;

/// <summary>
/// Checks and normalizes a guest's answers against the page's form. Collects every problem:
/// <c>answers.{key}</c>, for addresses <c>answers.{key}.{part}</c>. Answers to unknown keys are ignored (the form
/// may have changed since the guest loaded it), and so are answers to fields that are hidden or whose condition
/// does not hold: the guest did not see them.
/// </summary>
public static class BookingFormValidator
{
    private const string RequiredMessage = "This field is required.";
    private const string VatIdMessage = "Use a VAT id with country prefix, like ATU12345678.";
    internal const string UploadAgainMessage = "The upload is no longer available. Upload the file again.";
    private const int AddressPartMaxLength = 200;

    public static (BookingAnswers Answers, IReadOnlyDictionary<string, string> Errors) Validate(
        BookingForm form,
        IReadOnlyDictionary<string, JsonElement> answers,
        string? defaultCountry,
        IReadOnlyDictionary<string, BookingFile>? uploads = null,
        int maxFiles = 0)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(answers);
        var items = new List<BookingAnswer>();
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var selected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in form.Visible().Fields)
        {
            // The select comes first, so its answer is known; one that was not asked has none.
            if (field.ShowIf is { } condition
                && !(selected.TryGetValue(condition.Field, out var choice) && condition.Options.Contains(choice, StringComparer.Ordinal)))
            {
                continue;
            }

            var path = $"answers.{field.Key}";
            var given = answers.TryGetValue(field.Key, out var element) ? element : default;
            if (field.Type is BookingFieldType.Address or BookingFieldType.BillingAddress)
            {
                if (Address(field, given, path, errors) is { } address)
                {
                    items.Add(new BookingAnswer(field.Key, field.Type, field.Label, Lines(address), address));
                }

                continue;
            }

            if (field.Type == BookingFieldType.Checkbox)
            {
                var ticked = given.ValueKind == JsonValueKind.True;
                if (field.Required && !ticked)
                {
                    errors[path] = RequiredMessage;
                }

                items.Add(new BookingAnswer(field.Key, field.Type, field.Label, ticked ? "true" : "false"));
                continue;
            }

            if (field.Type == BookingFieldType.File)
            {
                if (Files(field, given, path, uploads, maxFiles, errors) is { Count: > 0 } files)
                {
                    items.Add(new BookingAnswer(field.Key, field.Type, field.Label, string.Join(", ", files.Select(f => f.Name)), Files: files));
                }

                continue;
            }

            var text = Text(given)?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                if (given.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String))
                {
                    errors[path] = "Use a text value.";
                }
                else if (field.Required)
                {
                    errors[path] = RequiredMessage;
                }

                continue;
            }

            if (field.Type == BookingFieldType.Select)
            {
                // Sent by key; stored with the label managers know.
                if (field.Options?.FirstOrDefault(o => o.Key == text) is { } option)
                {
                    selected[field.Key] = option.Key;
                    items.Add(new BookingAnswer(field.Key, field.Type, field.Label, option.Label));
                }
                else
                {
                    errors[path] = "Pick one of the options.";
                }

                continue;
            }

            var (value, error) = Normalize(field, text, defaultCountry);
            if (error is not null)
            {
                errors[path] = error;
            }
            else
            {
                items.Add(new BookingAnswer(field.Key, field.Type, field.Label, value!));
            }
        }

        return (new BookingAnswers(items), errors);
    }

    /// <summary>An address with a dotted domain (no display name, no quoting).</summary>
    public static bool IsEmail(string value) =>
        value.Length <= Booking.EmailMaxLength
        && !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '"' or '<' or '>' or '(' or ')' or ',' or ';')
        && MailAddress.TryCreate(value, out var parsed)
        && string.Equals(parsed.Address, value, StringComparison.Ordinal)
        && Uri.CheckHostName(parsed.Host) == UriHostNameType.Dns
        && parsed.Host.LastIndexOf('.') is > 0 and var dot
        && dot < parsed.Host.Length - 2;

    /// <summary>The number in E.164, or null; <paramref name="defaultCountry"/> applies to numbers without <c>+</c>.</summary>
    public static string? NormalizePhone(string value, string? defaultCountry)
    {
        var util = PhoneNumberUtil.GetInstance();
        try
        {
            // 00 is the usual international prefix, but only resolved with a region.
            var number = util.Parse(defaultCountry is null && value.StartsWith("00", StringComparison.Ordinal) ? "+" + value[2..] : value, defaultCountry);
            return util.IsValidNumber(number) && !number.HasExtension ? util.Format(number, PhoneNumberFormat.E164) : null;
        }
        catch (NumberParseException)
        {
            return null;
        }
    }

    /// <summary>The upload tokens of an answer; null when it is no list of texts.</summary>
    internal static IReadOnlyList<string>? FileTokens(JsonElement given) => given.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => [],
        JsonValueKind.Array when given.EnumerateArray().All(t => t.ValueKind == JsonValueKind.String) => [.. given.EnumerateArray().Select(t => t.GetString()!)],
        _ => null,
    };

    private static List<BookingAnswerFile> Files(BookingField field, JsonElement given, string path, IReadOnlyDictionary<string, BookingFile>? uploads, int maxFiles, Dictionary<string, string> errors)
    {
        var tokens = FileTokens(given);
        var files = (tokens ?? []).Select(t => uploads?.GetValueOrDefault(t)).ToList();
        if (tokens is null)
        {
            errors[path] = "Use a list of upload tokens.";
        }
        else if (tokens.Count == 0 && field.Required)
        {
            errors[path] = RequiredMessage;
        }
        else if (tokens.Count > maxFiles)
        {
            errors[path] = $"At most {maxFiles} files.";
        }
        else if (files.Any(f => f is null || f.FieldKey != field.Key) || tokens.Distinct(StringComparer.Ordinal).Count() < tokens.Count)
        {
            errors[path] = UploadAgainMessage;
        }

        return errors.ContainsKey(path) ? [] : [.. files.Select(f => new BookingAnswerFile(f!.Id, f.Name, f.Size))];
    }

    private static (string? Value, string? Error) Normalize(BookingField field, string text, string? defaultCountry)
    {
        switch (field.Type)
        {
            case BookingFieldType.Text:
            case BookingFieldType.TextArea:
                var max = Math.Min(field.MaxLength ?? int.MaxValue, BookingField.LengthLimit(field.Type));
                return text.Length > max ? (null, $"At most {max} characters.")
                    : text.Length < field.MinLength ? (null, $"At least {field.MinLength} characters.")
                    : field.Type == BookingFieldType.Text && text.Any(char.IsControl) ? (null, "Use a single line of text.")
                    : field.Pattern is not null && BookingField.TryPattern(field.Pattern)?.IsMatch(text) != true ? (null, field.PatternMessage ?? "This does not have the expected format.")
                    : (text, null);
            case BookingFieldType.Email:
                return IsEmail(text) ? (text, null) : (null, "Use an email address like name@example.com.");
            case BookingFieldType.Phone:
                return text.Length <= 40 && NormalizePhone(text, defaultCountry) is { } phone
                    ? (phone, null)
                    : (null, "Use a phone number with country code, like +43 1 234567.");
            case BookingFieldType.Number:
                if (text.Length > 30 || !decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                {
                    return (null, "Use a number.");
                }

                return number < field.Min || number > field.Max
                    ? (null, Range(field))
                    : (number.ToString(CultureInfo.InvariantCulture), null);
            case BookingFieldType.Date:
                return LocalDatePattern.Iso.Parse(text) is { Success: true, Value: var date } ? (LocalDatePattern.Iso.Format(date), null) : (null, "Use a date like 2026-11-02.");
            case BookingFieldType.VatId:
                return PostalFormats.NormalizeVatId(text) is { } vatId ? (vatId, null) : (null, VatIdMessage);
            case BookingFieldType.Url:
                return text.Length <= 2000 && Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                    ? (text, null)
                    : (null, "Use an address starting with https://.");
            default:
                throw new ArgumentOutOfRangeException(nameof(field), field.Type, "Unknown field type.");
        }
    }

    private static string Range(BookingField field) => (field.Min, field.Max) switch
    {
        ({ } min, { } max) => string.Create(CultureInfo.InvariantCulture, $"Use a number from {min} to {max}."),
        ({ } min, null) => string.Create(CultureInfo.InvariantCulture, $"Use a number of at least {min}."),
        _ => string.Create(CultureInfo.InvariantCulture, $"Use a number of at most {field.Max}."),
    };

    /// <summary>The address, or null when it is left out (allowed unless required) or invalid (then with errors).</summary>
    private static BookingAddress? Address(BookingField field, JsonElement given, string path, Dictionary<string, string> errors)
    {
        if (given.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))
        {
            errors[path] = "Use an address object.";
            return null;
        }

        string? Part(string name) =>
            given.ValueKind == JsonValueKind.Object && given.TryGetProperty(name, out var part) && Text(part)?.Trim() is { Length: > 0 } value ? value : null;

        var billing = field.Type == BookingFieldType.BillingAddress;
        var (street, line2, postalCode, city) = (Part("street"), Part("line2"), Part("postalCode"), Part("city"));
        var (region, country) = (Part("region"), Part("country")?.ToUpperInvariant());
        var (name, company, vatId) = billing ? (Part("name"), Part("company"), Part("vatId")) : (null, null, null);

        // The country is preselected, so on its own it does not count as an answer.
        if (!field.Required && new[] { street, line2, postalCode, city, region, name, company, vatId }.All(p => p is null))
        {
            return null;
        }

        var before = errors.Count;
        void Require(string part, string? value)
        {
            if (value is null)
            {
                errors[$"{path}.{part}"] = RequiredMessage;
            }
        }

        Require("street", street);
        Require("city", city);
        Require("country", country);
        if (billing && company is null)
        {
            Require("name", name);
        }

        if (country is not null && !PostalFormats.Countries.Contains(country))
        {
            errors[$"{path}.country"] = "Pick a country.";
        }
        else if (country is not null && postalCode is null && PostalFormats.NeedsPostalCode(country))
        {
            errors[$"{path}.postalCode"] = RequiredMessage;
        }
        else if (country is not null && postalCode is not null)
        {
            postalCode = postalCode.ToUpperInvariant();
            if (!PostalFormats.IsPostalCode(country, postalCode))
            {
                errors[$"{path}.postalCode"] = "This is not a postal code of the country.";
            }
        }

        if (vatId is not null)
        {
            vatId = PostalFormats.NormalizeVatId(vatId);
            if (vatId is null)
            {
                errors[$"{path}.vatId"] = VatIdMessage;
            }
        }

        foreach (var (part, value) in new[] { ("street", street), ("line2", line2), ("postalCode", postalCode), ("city", city), ("region", region), ("name", name), ("company", company) })
        {
            var limit = part == "postalCode" ? 16 : AddressPartMaxLength;
            if (value?.Length > limit)
            {
                errors[$"{path}.{part}"] = $"At most {limit} characters.";
            }
            else if (value?.Any(char.IsControl) == true)
            {
                errors[$"{path}.{part}"] = "Use a single line of text.";
            }
        }

        return errors.Count > before ? null : new BookingAddress(street!, postalCode ?? string.Empty, city!, country!, line2, region, name, company, vatId);
    }

    private static string Lines(BookingAddress address) => string.Join('\n', new[]
    {
        address.Company,
        address.Name,
        address.Street,
        address.Line2,
        $"{address.PostalCode} {address.City}".Trim(),
        address.Region,
        address.Country,
        address.VatId,
    }.Where(line => !string.IsNullOrEmpty(line)));

    private static string? Text(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetRawText(),
        _ => null,
    };
}
