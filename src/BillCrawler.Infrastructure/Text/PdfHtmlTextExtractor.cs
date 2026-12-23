using System.Net;
using System.Text;
using BillCrawler.Core.Shared.EInvoices;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Core.Shared.Text;
using HtmlAgilityPack;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace BillCrawler.Infrastructure.Text;

/// <summary>
/// Text extraction with PdfPig (PDF text layer and embedded ZUGFeRD / Factur-X XML) and HtmlAgilityPack (mail bodies, web pages).
/// </summary>
public sealed class PdfHtmlTextExtractor : ITextExtractor
{
    /// <summary>Below this many letters or digits a PDF is treated as a scan without a text layer.</summary>
    private const int MinimumTextCharacters = 40;

    public async Task<ExtractedDocument> ExtractAsync(CollectedDocument document, CancellationToken ct = default)
    {
        switch (document.Kind)
        {
            case DocumentKind.Pdf:
                return ExtractPdf(await File.ReadAllBytesAsync(document.FilePath, ct));
            case DocumentKind.EInvoiceXml:
                return new ExtractedDocument("", NeedsOcr: false, EmbeddedInvoiceXml: await File.ReadAllTextAsync(document.FilePath, ct));
            case DocumentKind.Html:
            case DocumentKind.MailBody:
                return new ExtractedDocument(TextNormalizer.Normalize(HtmlToText(await File.ReadAllTextAsync(document.FilePath, ct))), NeedsOcr: false);
            case DocumentKind.Image:
                // TODO: OCR (e.g. Tesseract) so scans get a text layer the deterministic parser can use.
                return new ExtractedDocument("", NeedsOcr: true);
            default:
                return document.ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                    ? new ExtractedDocument(TextNormalizer.Normalize(await File.ReadAllTextAsync(document.FilePath, ct)), NeedsOcr: false)
                    : new ExtractedDocument("", NeedsOcr: false);
        }
    }

    public static ExtractedDocument ExtractPdf(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);

        var sb = new StringBuilder();
        foreach (var page in doc.GetPages())
        {
            sb.AppendLine(ContentOrderTextExtractor.GetText(page));
            sb.AppendLine();
        }
        var text = TextNormalizer.Normalize(sb.ToString());

        return new ExtractedDocument(text, text.Count(char.IsLetterOrDigit) < MinimumTextCharacters, EmbeddedInvoiceXml(doc));
    }

    /// <summary>ZUGFeRD 2.x / Factur-X / XRechnung hybrid PDFs (PDF/A-3) carry the invoice XML as an embedded file.</summary>
    private static string? EmbeddedInvoiceXml(PdfDocument doc)
    {
        if (!doc.Advanced.TryGetEmbeddedFiles(out var files))
            return null;

        var xmlFiles = files.Where(f => f.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).ToList();
        var file = xmlFiles.FirstOrDefault(f => EInvoiceXmlReader.KnownEmbeddedFileNames.Contains(f.Name, StringComparer.OrdinalIgnoreCase))
                   ?? xmlFiles.FirstOrDefault();
        return file is null ? null : Encoding.UTF8.GetString(file.Bytes.ToArray());
    }

    public static string HtmlToText(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        foreach (var node in doc.DocumentNode.SelectNodes("//script|//style|//head")?.ToList() ?? [])
            node.Remove();

        var sb = new StringBuilder();
        Walk(doc.DocumentNode, sb);
        return WebUtility.HtmlDecode(sb.ToString());

        static void Walk(HtmlNode node, StringBuilder sb)
        {
            if (node.NodeType == HtmlNodeType.Text)
            {
                sb.Append(node.InnerText);
                return;
            }
            var isBlock = node.Name is "p" or "div" or "br" or "tr" or "li" or "table" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
            var isCell = node.Name is "td" or "th";
            foreach (var child in node.ChildNodes)
                Walk(child, sb);
            if (isBlock)
                sb.AppendLine();
            else if (isCell)
                sb.Append("  ");
        }
    }
}
