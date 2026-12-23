using System.Text.Json.Serialization;

namespace BillCrawler.Core.Shared.Storage;

/// <summary>What kind of file a collected document is.</summary>
public enum DocumentKind
{
    Pdf,
    Image,
    MailBody,
    Html,
    /// <summary>A structured e-invoice (XRechnung / ZUGFeRD / Factur-X XML, CII or UBL).</summary>
    EInvoiceXml,
    Unknown,
}

/// <summary>Where a document came from (mailbox, web portal, provider API).</summary>
/// <param name="Folder">The mailbox folder the mail was in when last seen (display name, e.g. "Posteingang").</param>
/// <param name="JoinedTo">Group id (<see cref="GroupIdOf"/>) of another item this one belongs to, e.g. a PayPal receipt
/// joined into the vendor's invoice mail. The two show as one entry and are counted once.</param>
public sealed record SourceInfo(
    string SourceType,
    string SourceId,
    string? Sender,
    string? Subject,
    DateTimeOffset? ReceivedAt,
    string? Folder = null,
    string? JoinedTo = null)
{
    /// <summary>Same for all files of one source item (e.g. a mail with its attachments and body).</summary>
    public static string GroupIdOf(SourceInfo source) => $"{source.SourceType}:{source.SourceId}";

    /// <summary>The entry the item shows under: the item it was joined to, otherwise its own group.</summary>
    public static string EntryIdOf(SourceInfo source) => source.JoinedTo ?? GroupIdOf(source);
}

/// <summary>A file a source has collected and the store has saved.</summary>
public sealed record CollectedDocument(
    string Id,
    string FilePath,
    string FileName,
    string ContentType,
    DocumentKind Kind,
    SourceInfo Source,
    string? Origin = null)
{
    public static DocumentKind KindFromFileName(string fileName, string? contentType = null)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => DocumentKind.Pdf,
            ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff" or ".webp" => DocumentKind.Image,
            ".html" or ".htm" => DocumentKind.Html,
            ".xml" => DocumentKind.EInvoiceXml,
            _ when contentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true => DocumentKind.Image,
            _ when string.Equals(contentType, "application/pdf", StringComparison.OrdinalIgnoreCase) => DocumentKind.Pdf,
            _ => DocumentKind.Unknown,
        };
    }
}

/// <summary>
/// What a parsed document is. All of them are handled like invoices (amounts, totals, search); the type tells them
/// apart, e.g. for bookkeeping, where a statement is not necessarily an invoice that allows deducting VAT.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DocumentType>))]
public enum DocumentType
{
    /// <summary>An invoice or credit note.</summary>
    Invoice,
    /// <summary>A receipt for a payment (PayPal, app store, small receipts).</summary>
    Receipt,
    /// <summary>An overview of charges over a period, e.g. a monthly list of parking sessions with a total.</summary>
    Statement,
}

/// <summary>The structured result of parsing an invoice.</summary>
public sealed record InvoiceData
{
    public string? VendorName { get; init; }
    public string? InvoiceNumber { get; init; }
    public DateOnly? InvoiceDate { get; init; }
    public DateOnly? DueDate { get; init; }
    public decimal? NetAmount { get; init; }
    public decimal? TaxAmount { get; init; }
    public decimal? GrossAmount { get; init; }
    public string? Currency { get; init; }
    public string? CustomerNumber { get; init; }

    /// <summary>Null for results from before document types existed and for templates without one: an invoice.</summary>
    public DocumentType? DocumentType { get; init; }

    /// <summary>Where the values came from: <c>template:{id}</c>, <c>e-invoice:cii</c> or <c>e-invoice:ubl</c>.</summary>
    public string? Origin { get; init; }
}

public enum ProcessingStatus
{
    /// <summary>Collected, not processed yet.</summary>
    New,
    /// <summary>A template matched and all required fields were parsed.</summary>
    Parsed,
    /// <summary>No template matches this document; one must be learned.</summary>
    NeedsTemplate,
    /// <summary>The document has no text layer (scan); OCR is required.</summary>
    NeedsOcr,
    /// <summary>A template matched but required fields could not be parsed.</summary>
    ParseFailed,
    /// <summary>Not parsed itself, but another file of the same source item (e.g. the mail's PDF) provided the invoice.</summary>
    Covered,
    /// <summary>Not an invoice (newsletter, shipping notice, …): marked by the user or by a not-an-invoice rule.</summary>
    NotInvoice,
}

/// <summary>A decision the user made about a source item; processing keeps it.</summary>
public enum UserMark
{
    /// <summary>The user said the item is not an invoice. Processing leaves it alone.</summary>
    NotInvoice,
    /// <summary>The user said the item is an invoice: not-an-invoice rules don't apply to it.</summary>
    Invoice,
}

/// <summary>Processing state stored next to a document.</summary>
/// <param name="RuleId">The not-an-invoice rule that set <see cref="ProcessingStatus.NotInvoice"/>.</param>
/// <param name="Mark">The user's own decision, kept across reprocessing.</param>
public sealed record ProcessingResult(
    ProcessingStatus Status,
    string? TemplateId,
    InvoiceData? Invoice,
    IReadOnlyList<string> Messages,
    DateTimeOffset ProcessedAt,
    string? RuleId = null,
    UserMark? Mark = null);
