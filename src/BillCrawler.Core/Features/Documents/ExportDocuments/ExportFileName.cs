using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BillCrawler.Core.Shared.Storage;

namespace BillCrawler.Core.Features.Documents.ExportDocuments;

/// <summary>
/// <c>{year}/{month}/{vendor}-{year}-{month}-{day}-{invoice no.}.pdf</c>, or in a folder per vendor and year
/// (<c>{vendor}/{year}/…</c>) instead of year and month. Valid on Windows, macOS and Linux.
/// </summary>
public static partial class ExportFileName
{
    public const string NoNumber = "NoNumber";

    // File systems allow 255 bytes or characters per name; the date, "-", a suffix and ".pdf" need some of them.
    private const int MaxVendorBytes = 120, MaxNumberBytes = 80;

    /// <param name="invoice">Needs a date.</param>
    /// <param name="copy">1 for the first file of this name, then 2, 3, …</param>
    /// <returns>Relative path with <c>/</c>.</returns>
    public static string For(InvoiceData invoice, int copy = 1, bool vendorFirst = false)
    {
        var date = invoice.InvoiceDate ?? throw new ArgumentException("The invoice has no date.", nameof(invoice));
        var vendor = Clean(invoice.VendorName, MaxVendorBytes) is { Length: > 0 } v ? v : "Unknown";
        if (ReservedName().IsMatch(vendor))
            vendor = "_" + vendor;
        var number = Clean(invoice.InvoiceNumber, MaxNumberBytes) is { Length: > 0 } n ? n : NoNumber;
        // Windows drops dots and spaces at the end of a folder name.
        var folder = vendorFirst ? string.Create(CultureInfo.InvariantCulture, $"{vendor.TrimEnd(' ', '.')}/{date:yyyy}") : date.ToString("yyyy'/'MM", CultureInfo.InvariantCulture);
        var suffix = copy > 1 ? $"-{copy}" : "";
        return string.Create(CultureInfo.InvariantCulture, $"{folder}/{vendor}-{date:yyyy-MM-dd}-{number}{suffix}.pdf");
    }

    private static string Clean(string? text, int maxBytes)
    {
        var result = new StringBuilder();
        var bytes = 0;
        foreach (var rune in Whitespace().Replace(text ?? "", " ").TrimStart(' ', '.').Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            // Control and invisible characters (e.g. text direction marks) say nothing in a file name.
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format)
                continue;
            var safe = rune.Value is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' || rune == Rune.ReplacementChar ? new Rune('_') : rune;
            if ((bytes += safe.Utf8SequenceLength) > maxBytes)
                break;
            result.Append(safe);
        }
        // "GmbH &..." is a name the vendor's receipt cut off; the dot of "e. V." belongs to the name.
        var name = result.ToString().Trim();
        return name.EndsWith("..", StringComparison.Ordinal) ? name.TrimEnd(' ', '.') : name;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>Device names Windows reserves, also with an extension (<c>con.txt</c>).</summary>
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\s*(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedName();
}
