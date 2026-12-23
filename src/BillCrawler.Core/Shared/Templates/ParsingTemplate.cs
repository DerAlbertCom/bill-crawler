using System.Text.Json.Serialization;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Shared.Templates;

/// <summary>
/// A deterministic parsing instruction for one invoice layout (usually one vendor).
/// Generated once by an AI, reviewed if wanted, then applied without any AI call.
/// </summary>
public sealed class ParsingTemplate
{
    /// <summary>Stable id, also the file name in the template store, e.g. <c>telekom-mobilfunk</c>.</summary>
    public string Id { get; set; } = "";

    public string VendorName { get; set; } = "";

    public int Version { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Who wrote it, e.g. <c>ai:anthropic/claude-opus-5-5</c> or <c>manual</c>.</summary>
    public string CreatedBy { get; set; } = "";

    /// <summary>The document the template was learned from (store id), for review and regression tests.</summary>
    public string? LearnedFrom { get; set; }

    /// <summary>What the documents of this layout are; null means <see cref="Storage.DocumentType.Invoice"/>.</summary>
    public DocumentType? DocumentType { get; set; }

    public TemplateMatch Match { get; set; } = new();

    public TemplateFields Fields { get; set; } = new();
}

/// <summary>Decides whether a template applies to a document.</summary>
public sealed class TemplateMatch
{
    /// <summary>Every one of these strings must appear in the text (case-insensitive), e.g. company name and VAT id.</summary>
    public List<string> RequiredText { get; set; } = [];

    /// <summary>Optional: the sender's mail domain must be one of these (e.g. <c>telekom.de</c>). Empty matches any sender.</summary>
    public List<string> SenderDomains { get; set; } = [];
}

public sealed class TemplateFields
{
    /// <summary>
    /// Optional: reads the vendor from the text, for layouts that many vendors share (payment receipts from PayPal,
    /// Stripe, app stores). Without it, or when it does not match, the template's <see cref="ParsingTemplate.VendorName"/> is used.
    /// </summary>
    public FieldRule? VendorName { get; set; }

    public FieldRule? InvoiceNumber { get; set; }
    public FieldRule? InvoiceDate { get; set; }
    public FieldRule? DueDate { get; set; }
    public FieldRule? NetAmount { get; set; }
    public FieldRule? TaxAmount { get; set; }
    public FieldRule? GrossAmount { get; set; }
    public FieldRule? Currency { get; set; }
    public FieldRule? CustomerNumber { get; set; }

    [JsonIgnore]
    public IEnumerable<(string Name, FieldRule? Rule)> All =>
    [
        (nameof(VendorName), VendorName),
        (nameof(InvoiceNumber), InvoiceNumber),
        (nameof(InvoiceDate), InvoiceDate),
        (nameof(DueDate), DueDate),
        (nameof(NetAmount), NetAmount),
        (nameof(TaxAmount), TaxAmount),
        (nameof(GrossAmount), GrossAmount),
        (nameof(Currency), Currency),
        (nameof(CustomerNumber), CustomerNumber),
    ];
}

[JsonConverter(typeof(JsonStringEnumConverter<FieldType>))]
public enum FieldType
{
    Text,
    Date,
    Decimal,
}

[JsonConverter(typeof(JsonStringEnumConverter<FieldPick>))]
public enum FieldPick
{
    First,
    Last,
}

/// <summary>How to read one field: a regex with a named group <c>value</c>, or a constant.</summary>
public sealed class FieldRule
{
    /// <summary>.NET regex, evaluated with IgnoreCase and Multiline. Must contain the named group <c>(?&lt;value&gt;...)</c>.</summary>
    public string? Pattern { get; set; }

    /// <summary>Fixed value used instead of a pattern, e.g. <c>EUR</c> for the currency.</summary>
    public string? Constant { get; set; }

    public FieldType Type { get; set; } = FieldType.Text;

    /// <summary>For dates: .NET format such as <c>dd.MM.yyyy</c> or <c>d. MMMM yyyy</c>.</summary>
    public string? DateFormat { get; set; }

    /// <summary>Culture for dates and decimals, e.g. <c>de-DE</c> (1.234,56) or <c>en-US</c> (1,234.56).</summary>
    public string? Culture { get; set; }

    /// <summary>Which match to use when the pattern matches more than once.</summary>
    public FieldPick Pick { get; set; } = FieldPick.First;
}
