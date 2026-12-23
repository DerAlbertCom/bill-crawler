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
public sealed record SourceInfo(
    string SourceType,
    string SourceId,
    string? Sender,
    string? Subject,
    DateTimeOffset? ReceivedAt);

/// <summary>A file a source has collected and the store has saved.</summary>
public sealed record CollectedDocument(
    string Id,
    string FilePath,
    string FileName,
    string ContentType,
    DocumentKind Kind,
    SourceInfo Source)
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
}

/// <summary>Processing state stored next to a document.</summary>
public sealed record ProcessingResult(
    ProcessingStatus Status,
    string? TemplateId,
    InvoiceData? Invoice,
    IReadOnlyList<string> Messages,
    DateTimeOffset ProcessedAt);
