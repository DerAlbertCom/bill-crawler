using System.Globalization;
using System.Net;
using System.Text;

namespace BillCrawler.Core.Shared.EInvoices;

/// <summary>A plain German invoice page for an e-invoice that came without a PDF.</summary>
public static class EInvoiceHtml
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static string Render(EInvoiceDocument d)
    {
        var html = new StringBuilder();
        var title = $"{(d.IsCreditNote ? "Gutschrift" : "Rechnung")} {d.Number}";
        html.Append($"<!DOCTYPE html><html lang=\"de\"><head><meta charset=\"utf-8\"><title>{H(title)}</title><style>{Style}</style></head><body>");

        html.Append("<div class=parties>");
        Party(html, "Rechnungssteller", d.Seller);
        Party(html, "Rechnungsempfänger", d.Buyer);
        html.Append($"</div><h1>{H(title)}</h1><table class=facts>");
        Fact(html, "Datum", Date(d.Date));
        Fact(html, "Leistungsdatum", Date(d.DeliveryDate));
        Fact(html, "Abrechnungszeitraum", Period(d.PeriodStart, d.PeriodEnd));
        Fact(html, "Fällig am", Date(d.DueDate));
        Fact(html, "Bestellnummer", d.OrderNumber);
        Fact(html, "Käuferreferenz", d.BuyerReference);
        Fact(html, "Bezug auf Rechnung", d.PrecedingInvoices.Count > 0 ? string.Join(", ", d.PrecedingInvoices) : null);
        html.Append("</table>");
        foreach (var note in d.Notes)
            html.Append($"<p class=note>{H(note)}</p>");

        html.Append("<table class=lines><thead><tr><th>Pos.</th><th>Bezeichnung</th><th class=n>Menge</th><th class=n>Einzelpreis</th><th class=n>USt.</th><th class=n>Netto</th></tr></thead><tbody>");
        foreach (var line in d.Lines)
        {
            html.Append($"<tr><td>{H(line.Id)}</td><td>{H(line.Name)}");
            if (line.Description is not null && line.Description != line.Name)
                html.Append($"<div class=small>{H(line.Description)}</div>");
            if (Period(line.PeriodStart, line.PeriodEnd) is { } period)
                html.Append($"<div class=small>{H(period)}</div>");
            foreach (var a in line.Adjustments)
                html.Append($"<div class=small>{H(Label(a))}: {Money(a.Amount, d.Currency)}</div>");
            html.Append($"</td><td class=n>{H(Number(line.Quantity, "#,##0.####"))} {H(Unit(line.Unit))}</td><td class=n>{H(Number(line.Price, "#,##0.00######"))}</td>");
            html.Append($"<td class=n>{Rate(line.TaxRate)}</td><td class=n>{Money(line.Total, d.Currency)}</td></tr>");
        }
        html.Append("</tbody></table><table class=totals>");
        Total(html, "Summe der Positionen", d.LineTotal, d.Currency);
        foreach (var a in d.Adjustments)
            Total(html, Label(a), a.IsCharge || a.Amount is null ? a.Amount : a.Amount.StartsWith('-') ? a.Amount[1..] : "-" + a.Amount, d.Currency);
        Total(html, "Nettobetrag", d.NetAmount, d.Currency);
        foreach (var tax in d.Taxes)
            Total(html, $"USt. {WebUtility.HtmlDecode(Rate(tax.Rate))} auf {WebUtility.HtmlDecode(Money(tax.Base, d.Currency))}", tax.Amount, d.Currency);
        if (d.Taxes.Count != 1)
            Total(html, "Umsatzsteuer", d.TaxAmount, d.Currency);
        Total(html, "Gesamtbetrag", d.GrossAmount, d.Currency, "strong");
        if (Value(d.Prepaid) is not (null or 0))
            Total(html, "Bereits gezahlt", d.Prepaid, d.Currency);
        if (d.Payable != d.GrossAmount)
            Total(html, "Zahlbetrag", d.Payable, d.Currency, "strong");
        html.Append("</table>");

        foreach (var reason in d.Taxes.Select(t => t.ExemptionReason).OfType<string>().Distinct())
            html.Append($"<p class=note>{H(reason)}</p>");
        if (d.Payment.Count > 0)
            html.Append($"<h2>Zahlung</h2><p class=note>{string.Join("<br>", d.Payment.Select(H))}</p>");
        html.Append("<footer>Automatisch erstellte Darstellung der E-Rechnung. Maßgeblich ist die XML-Datei gleichen Namens.</footer></body></html>");
        return html.ToString();
    }

    private static void Party(StringBuilder html, string label, EInvoiceDocument.Party party)
    {
        html.Append($"<div><div class=small>{label}</div><b>{H(party.Name)}</b>");
        foreach (var line in party.Address)
            html.Append($"<br>{H(line)}");
        if (party.VatId is not null)
            html.Append($"<br>USt-IdNr./Steuernr.: {H(party.VatId)}");
        if (party.Id is not null)
            html.Append($"<br>Kennung: {H(party.Id)}");
        foreach (var line in party.Contact.Where(c => c != party.Name))
            html.Append($"<br>{H(line)}");
        html.Append("</div>");
    }

    private static void Fact(StringBuilder html, string label, string? value)
    {
        if (value is not null)
            html.Append($"<tr><td>{label}</td><td>{H(value)}</td></tr>");
    }

    private static void Total(StringBuilder html, string label, string? amount, string? currency, string css = "")
    {
        if (amount is not null)
            html.Append($"<tr class=\"{css}\"><td>{H(label)}</td><td class=n>{Money(amount, currency)}</td></tr>");
    }

    private static string Label(EInvoiceDocument.Adjustment a) => (a.IsCharge ? "Zuschlag" : "Nachlass") + (a.Reason is null ? "" : $" ({a.Reason})");
    private static string H(string? text) => WebUtility.HtmlEncode(text ?? "");
    private static decimal? Value(string? text) => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
    /// <summary>In German notation; text that is no number stays as it is.</summary>
    private static string? Number(string? text, string format) => Value(text) is { } value ? value.ToString(format, German) : text;
    private static string Money(string? amount, string? currency) => amount is null ? "" : H($"{Number(amount, "#,##0.00")} {currency}".Trim());
    private static string Rate(string? percent) => percent is null ? "" : H($"{Number(percent, "0.##")} %");
    private static string? Date(string? iso) =>
        DateOnly.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.ToString("dd.MM.yyyy", German) : iso;
    private static string? Period(string? start, string? end) => start is null && end is null ? null : $"{Date(start)} – {Date(end)}";

    /// <summary>The usual UN/ECE unit codes; others are shown as they are.</summary>
    private static string? Unit(string? code) => code switch
    {
        "C62" or "EA" or "H87" or "XPP" => "Stk.",
        "HUR" => "Std.",
        "DAY" => "Tag(e)",
        "MON" => "Monat(e)",
        "ANN" => "Jahr(e)",
        "KWH" => "kWh",
        "KGM" => "kg",
        "MTR" => "m",
        "LTR" => "l",
        "LS" => "pauschal",
        _ => code,
    };

    private const string Style = """
        body { font: 10pt/1.4 Arial, "Liberation Sans", sans-serif; color: #111; margin: 0; }
        h1 { font-size: 16pt; margin: 24pt 0 8pt; } h2 { font-size: 11pt; margin: 16pt 0 4pt; }
        .parties { display: flex; gap: 24pt; } .parties > div { flex: 1; overflow-wrap: anywhere; }
        .small, footer { font-size: 8pt; color: #555; } .note { white-space: pre-line; overflow-wrap: anywhere; }
        table { border-collapse: collapse; } td, th { padding: 3pt 8pt 3pt 0; text-align: left; vertical-align: top; }
        .lines { width: 100%; margin-top: 12pt; } .lines th { border-bottom: 1px solid #111; } .lines td { border-bottom: 1px solid #ccc; }
        .lines tr { break-inside: avoid; } .n { text-align: right !important; white-space: nowrap; }
        .totals { margin: 10pt 0 0 auto; break-inside: avoid; } .strong td { font-weight: bold; border-top: 1px solid #111; }
        footer { margin-top: 24pt; border-top: 1px solid #ccc; padding-top: 4pt; }
        """;
}
