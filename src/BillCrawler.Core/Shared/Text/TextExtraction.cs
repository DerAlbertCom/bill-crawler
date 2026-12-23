using System.Text;
using System.Text.RegularExpressions;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Shared.Text;

/// <param name="Text">Normalized plain text (see <see cref="TextNormalizer"/>).</param>
/// <param name="NeedsOcr">The document is a scan without a text layer.</param>
/// <param name="EmbeddedInvoiceXml">Structured e-invoice XML embedded in the document (ZUGFeRD / Factur-X), or the document itself when it is XML.</param>
public sealed record ExtractedDocument(string Text, bool NeedsOcr, string? EmbeddedInvoiceXml = null);

/// <summary>Port: turns a stored document into text. Implemented in Infrastructure (PDF and HTML libraries).</summary>
public interface ITextExtractor
{
    Task<ExtractedDocument> ExtractAsync(CollectedDocument document, CancellationToken ct = default);
}

/// <summary>
/// The one normalization every extractor applies. The AI learner and the template engine both see exactly this
/// text, so a template learned from one invoice applies to every later invoice of the same layout.
/// </summary>
public static partial class TextNormalizer
{
    /// <summary>
    /// Trims lines, collapses runs of spaces and tabs, and drops repeated blank lines. Other control characters
    /// (e.g. U+0000 from a PDF glyph without a Unicode mapping) become spaces: invisible, they would break regexes.
    /// </summary>
    public static string Normalize(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\u00A0', ' ');
        text = ControlChars().Replace(text, " ");
        var lines = text.Split('\n');
        var sb = new StringBuilder();
        var lastBlank = true;
        foreach (var raw in lines)
        {
            var line = Spaces().Replace(raw, " ").Trim();
            if (line.Length == 0)
            {
                if (!lastBlank)
                    sb.Append('\n');
                lastBlank = true;
                continue;
            }
            sb.Append(line).Append('\n');
            lastBlank = false;
        }
        return sb.ToString().Trim();
    }

    [GeneratedRegex(@"[ \t\f\v]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[\p{Cc}-[\n\t]]")]
    private static partial Regex ControlChars();
}
