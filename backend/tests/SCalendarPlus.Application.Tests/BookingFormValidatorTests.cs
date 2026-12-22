using System.Text.Json;
using SCalendarPlus.Application.Bookings;
using SCalendarPlus.Core.Bookings;

namespace SCalendarPlus.Application.Tests;

/// <summary>Validation and normalization of guests' answers by field type.</summary>
public sealed class BookingFormValidatorTests
{
    [Theory]
    [InlineData("mia@example.com", true)]
    [InlineData("mia+tag@mail.example.co", true)]
    [InlineData("mia@example", false)]
    [InlineData("mia@example.c", false)]
    [InlineData("mia@@example.com", false)]
    [InlineData("Mia <mia@example.com>", false)]
    [InlineData("mia@exa mple.com", false)]
    [InlineData("mia@-example.com,eve@example.com", false)]
    [InlineData("example.com", false)]
    public void Email(string value, bool valid) => Check(BookingFieldType.Email, value, valid ? value : null);

    [Theory]
    [InlineData("+43 1 5136100", null, "+4315136100")]
    [InlineData("0043 1 5136100", null, "+4315136100")]
    [InlineData("01 5136100", "AT", "+4315136100")]
    [InlineData("(030) 901820", "DE", "+4930901820")]
    [InlineData("+49 30 901820", "AT", "+4930901820")]
    [InlineData("01 5136100", null, null)]
    [InlineData("+43 1", null, null)]
    [InlineData("123", "AT", null)]
    [InlineData("call me", "AT", null)]
    public void Phone(string value, string? country, string? expected) => Check(BookingFieldType.Phone, value, expected, country);

    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("example.com", false)]
    public void Url(string value, bool valid) => Check(BookingFieldType.Url, value, valid ? value : null);

    [Theory]
    [InlineData("2026-11-02", true)]
    [InlineData("2026-02-30", false)]
    [InlineData("02.11.2026", false)]
    public void Date(string value, bool valid) => Check(BookingFieldType.Date, value, valid ? value : null);

    [Fact]
    public void Only_fields_of_the_chosen_flow_are_asked()
    {
        var form = new BookingForm(
        [
            new("kind", BookingFieldType.Select, "Kind", Required: true, Options: Options("Private", "Company")),
            new("size", BookingFieldType.Select, "Size", Required: true, Options: Options("Small", "Large"), ShowIf: new("kind", ["company"])),
            new("contact", BookingFieldType.Email, "Contact", Required: true, ShowIf: new("size", ["large"])),
            new("old", BookingFieldType.Text, "Old", Required: true, Hidden: true),
        ]);

        // Answers of another flow (the guest changed their mind) are neither checked nor stored.
        var (answers, errors) = Validate(form, new { kind = "private", size = "large", contact = "nope", old = "x" });
        Assert.Empty(errors);
        Assert.Equal(["kind"], answers.Items.Select(a => a.Key));

        Assert.Equal(["answers.size"], Validate(form, new { kind = "company" }).Errors.Keys);
        Assert.Equal(["answers.contact"], Validate(form, new { kind = "company", size = "large" }).Errors.Keys);
        Assert.Empty(Validate(form, new { kind = "company", size = "small" }).Errors);
    }

    [Fact]
    public void Fields_that_depend_on_a_hidden_one_are_not_asked()
    {
        var form = new BookingForm(
        [
            new("kind", BookingFieldType.Select, "Kind", Options: Options("A"), Hidden: true),
            new("size", BookingFieldType.Select, "Size", Options: Options("S"), ShowIf: new("kind", ["a"])),
            new("note", BookingFieldType.Text, "Note", Required: true, ShowIf: new("size", ["s"])),
        ]);

        Assert.Empty(form.Visible().Fields);
        Assert.Empty(Validate(form, new { kind = "a", size = "s" }).Answers.Items);
    }

    [Fact]
    public void Number_has_a_range_and_may_be_a_json_number()
    {
        var field = new BookingField("n", BookingFieldType.Number, "People", Min: 1, Max: 8);
        Assert.Equal("2.5", Text(field, 2.5));
        Assert.Equal("8", Text(field, "8"));
        Assert.Null(Text(field, "9"));
        Assert.Null(Text(field, "0"));
        Assert.Null(Text(field, "two"));
    }

    [Fact]
    public void Text_has_length_limits_and_a_single_line()
    {
        var field = new BookingField("t", BookingFieldType.Text, "Topic", MinLength: 3, MaxLength: 5);
        Assert.Equal("abc", Text(field, "  abc "));
        Assert.Null(Text(field, "ab"));
        Assert.Null(Text(field, "abcdef"));
        Assert.Null(Text(field, "a\nbc"));
        Assert.Equal("a\nbc", Text(field with { Type = BookingFieldType.TextArea }, "a\nbc"));
        Assert.Null(Text(field with { MinLength = null, MaxLength = null }, new string('x', BookingField.TextMaxLength + 1)));
    }

    [Fact]
    public void Patterns_match_the_whole_answer_and_give_the_hosts_message()
    {
        var field = new BookingField("c", BookingFieldType.Text, "Customer number", Pattern: "[A-Z]{2}\\d{4}|none", PatternMessage: "Like AB1234.");
        Assert.Equal("AB1234", Text(field, "AB1234"));
        Assert.Equal("none", Text(field, "none"));
        Assert.Null(Text(field, "xAB1234"));
        Assert.Null(Text(field, "nonesense"));
        Assert.Equal("Like AB1234.", Validate(new BookingForm([field]), new { c = "1" }).Errors["answers.c"]);
    }

    [Theory]
    [InlineData("(")]
    [InlineData("a)|(b")]
    [InlineData("(?=a)b")]
    [InlineData("(a)\\1")]
    [InlineData("((a{1000}){1000}){1000}")]
    public void Broken_or_costly_patterns_are_refused(string pattern) => Assert.Null(BookingField.TryPattern(pattern));

    [Fact]
    public void Vat_ids_are_normalized()
    {
        Check(BookingFieldType.VatId, "atu 1234 5678", "ATU12345678");
        Check(BookingFieldType.VatId, "12345678", null);
    }

    [Fact]
    public void Select_takes_only_its_options()
    {
        var field = new BookingField("s", BookingFieldType.Select, "Kind", Options: Options("Online", "On site"));
        Assert.Equal("On site", Text(field, "on_site")); // sent by key, stored with its label
        Assert.Null(Text(field, "On site"));
    }

    [Fact]
    public void Required_fields_must_be_answered_and_optional_ones_may_be_left_out()
    {
        var form = new BookingForm([
            new("topic", BookingFieldType.Text, "Topic", Required: true),
            new("terms", BookingFieldType.Checkbox, "I agree", Required: true),
            new("home", BookingFieldType.Address, "Address", Required: true),
            new("note", BookingFieldType.TextArea, "Note"),
            new("invoice", BookingFieldType.BillingAddress, "Billing address"),
        ]);

        var (_, errors) = Validate(form, new { topic = " ", terms = false, note = (string?)null, invoice = new { country = "AT" } });

        Assert.Equal(["answers.home.city", "answers.home.country", "answers.home.street", "answers.terms", "answers.topic"], errors.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Unknown_answers_are_ignored_and_wrong_json_types_refused()
    {
        var form = new BookingForm([new("topic", BookingFieldType.Text, "Topic"), new("home", BookingFieldType.Address, "Address")]);

        Assert.Empty(Validate(form, new { removed = "x" }).Errors);
        Assert.Equal(["answers.home", "answers.topic"], Validate(form, new { topic = new { x = 1 }, home = "Main street" }).Errors.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("AT", "1010", true)]
    [InlineData("AT", "10100", false)]
    [InlineData("DE", "10115", true)]
    [InlineData("DE", "1010", false)]
    [InlineData("GB", "sw1a 1aa", true)]
    [InlineData("US", "94105-1234", true)]
    [InlineData("NL", "1012 AB", true)]
    [InlineData("AE", "", true)]
    [InlineData("DE", "", false)]
    [InlineData("XX", "1010", false)]
    [InlineData("DE", "10115\n", true)] // trimmed
    public void Address_checks_country_and_postal_code(string country, string postalCode, bool valid)
    {
        var field = new BookingField("a", BookingFieldType.Address, "Address", Required: true);
        var (answers, errors) = Validate(new BookingForm([field]), new { a = new { street = "Main 1", postalCode, city = "Town", country, vatId = "ignored" } });

        Assert.Equal(valid, errors.Count == 0);
        Assert.Equal(valid ? 1 : 0, answers.Items.Count);
        Assert.All(answers.Items, a => Assert.Null(a.Address!.VatId));
    }

    [Fact]
    public void Billing_address_needs_a_name_or_company_and_checks_the_vat_id()
    {
        var form = new BookingForm([new("b", BookingFieldType.BillingAddress, "Billing address", Required: true)]);
        object Address(string? name, string? company, string? vatId) => new { b = new { street = "Ring 1", postalCode = "1010", city = "Wien", country = "at", name, company, vatId } };

        Assert.Equal(["answers.b.name"], Validate(form, Address(null, null, null)).Errors.Keys);
        Assert.Equal(["answers.b.vatId"], Validate(form, Address("Mia", null, "ATU123")).Errors.Keys);

        var answer = Assert.Single(Validate(form, Address(null, "Lions GmbH", "atu 12345678")).Answers.Items);
        Assert.Equal(new BookingAddress("Ring 1", "1010", "Wien", "AT", Company: "Lions GmbH", VatId: "ATU12345678"), answer.Address);
        Assert.Equal("Lions GmbH\nRing 1\n1010 Wien\nAT\nATU12345678", answer.Text);
    }

    private static BookingOption[] Options(params string[] labels) => [.. labels.Select(l => new BookingOption(l.ToLowerInvariant().Replace(' ', '_'), l))];

    private static void Check(BookingFieldType type, string value, string? expected, string? country = null) =>
        Assert.Equal(expected, Text(new BookingField("f", type, "Field"), value, country));

    /// <summary>The normalized answer; null (with an error) when it is refused.</summary>
    private static string? Text(BookingField field, object value, string? country = null)
    {
        var (answers, errors) = Validate(new BookingForm([field]), new Dictionary<string, object> { [field.Key] = value }, country);
        Assert.Equal(errors.Count == 0 ? 1 : 0, answers.Items.Count);
        return answers.Items.SingleOrDefault()?.Text;
    }

    private static (BookingAnswers Answers, IReadOnlyDictionary<string, string> Errors) Validate(BookingForm form, object answers, string? country = null) =>
        BookingFormValidator.Validate(form, JsonSerializer.SerializeToElement(answers).EnumerateObject().ToDictionary(p => p.Name, p => p.Value), country);
}
