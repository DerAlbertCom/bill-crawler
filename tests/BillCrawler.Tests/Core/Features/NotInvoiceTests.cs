using BillCrawler.Core.Features.Documents.MarkInvoice;
using BillCrawler.Core.Features.Documents.MarkNotInvoice;
using BillCrawler.Core.Features.Documents.ProcessDocuments;
using BillCrawler.Core.Features.Rules.AddRule;
using BillCrawler.Core.Features.Rules.DeleteRule;
using BillCrawler.Core.Features.Rules.UpdateRule;
using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Core.Shared.Templates;
using BillCrawler.Core.Shared.Text;
using Microsoft.Extensions.Logging.Abstractions;

namespace BillCrawler.Tests.Core.Features;

public class NotInvoiceTests
{
    private static readonly SourceInfo Newsletter = new("mail", "m-1", "lageammorgen@angebote.spiegel.de", "Die AfD will viel", DateTimeOffset.Parse("2026-12-11T08:00:00Z"));
    private static readonly SourceInfo Newsletter2 = new("mail", "m-2", "lageammorgen@angebote.spiegel.de", "Lage am Morgen", DateTimeOffset.Parse("2026-12-12T08:00:00Z"));
    private static readonly SourceInfo Abo = new("mail", "m-3", "abo@spiegel.de", "Ihre Rechnung", DateTimeOffset.Parse("2026-12-13T08:00:00Z"));

    private readonly MemoryStore _store = new();
    private readonly MemoryRules _rules = new();

    private CollectedDocument Add(SourceInfo source, string fileName, DocumentKind kind, ProcessingStatus? status = null)
    {
        var doc = new CollectedDocument($"{source.SourceId}/{fileName}", $"/data/{source.SourceId}/{fileName}", fileName, "text/html", kind, source);
        _store.Docs.Add(doc);
        if (status is { } s)
            _store.Results[doc.Id] = new ProcessingResult(s, null, null, [], DateTimeOffset.UtcNow);
        return doc;
    }

    private MarkNotInvoice.Handler MarkHandler() => new(_store, _rules, NullLogger<MarkNotInvoice.Handler>.Instance);

    private ProcessDocuments.Handler ProcessHandler() =>
        new(_store, new NoTemplates(), _rules, new FixedText(), NullLogger<ProcessDocuments.Handler>.Instance);

    [Fact]
    public async Task Marking_without_a_rule_marks_only_that_mail()
    {
        var body = Add(Newsletter, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);
        var other = Add(Newsletter2, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);

        var result = await MarkHandler().HandleAsync(new MarkNotInvoice.Command(body.Id), TestContext.Current.CancellationToken);

        result.Marked.Should().Be(1);
        result.Rule.Should().BeNull();
        _store.Results[body.Id].Mark.Should().Be(UserMark.NotInvoice);
        _store.Results[other.Id].Status.Should().Be(ProcessingStatus.NeedsTemplate);
    }

    [Fact]
    public async Task A_sender_rule_marks_other_stored_mails_but_not_parsed_ones()
    {
        var body = Add(Newsletter, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);
        var other = Add(Newsletter2, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);
        var abo = Add(Abo, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);

        var result = await MarkHandler().HandleAsync(new MarkNotInvoice.Command(body.Id, new(Sender: Newsletter.Sender)), TestContext.Current.CancellationToken);

        result.AlsoMatched.Should().Be(1);
        _rules.Rules.Should().ContainSingle();
        _store.Results[other.Id].Status.Should().Be(ProcessingStatus.NotInvoice);
        _store.Results[other.Id].RuleId.Should().Be(result.Rule!.Id);
        _store.Results[other.Id].Mark.Should().BeNull();
        _store.Results[abo.Id].Status.Should().Be(ProcessingStatus.NeedsTemplate);
    }

    [Fact]
    public async Task A_rule_that_does_not_match_the_mail_itself_is_refused()
    {
        var body = Add(Newsletter, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);
        var act = () =>
            MarkHandler().HandleAsync(new MarkNotInvoice.Command(body.Id, new(SubjectContains: "Rechnung")), TestContext.Current.CancellationToken);
        await act.Should().ThrowExactlyAsync<ArgumentException>();
        _rules.Rules.Should().BeEmpty();
    }

    [Fact]
    public void A_rule_leaves_items_with_an_invoice_or_a_user_decision_alone()
    {
        var pdf = Add(Abo, "Rechnung.pdf", DocumentKind.Pdf);
        var body = Add(Abo, "message.mail.html", DocumentKind.MailBody);
        var parsed = new ProcessingResult(ProcessingStatus.Parsed, "t", null, [], DateTimeOffset.UtcNow);
        var needs = new ProcessingResult(ProcessingStatus.NeedsTemplate, null, null, [], DateTimeOffset.UtcNow);

        NotInvoiceMarking.ToMarkByRule([(pdf, parsed), (body, needs)]).Should().BeEmpty();
        NotInvoiceMarking.ToMarkByRule([(pdf, needs with { Mark = UserMark.Invoice }), (body, null)]).Should().BeEmpty();
        NotInvoiceMarking.ToMarkByRule([(pdf, needs), (body, null)]).Should().Equal(pdf);
    }

    [Fact]
    public async Task Processing_applies_rules_to_new_mails_and_keeps_user_marks()
    {
        _rules.Rules.Add(new NotInvoiceRule("spiegel", null, "angebote.spiegel.de", null, DateTimeOffset.UtcNow, null));
        var newMail = Add(Newsletter2, "message.mail.html", DocumentKind.MailBody);
        var abo = Add(Abo, "message.mail.html", DocumentKind.MailBody);

        await ProcessHandler().HandleAsync(new ProcessDocuments.Command(), TestContext.Current.CancellationToken);

        _store.Results[newMail.Id].Status.Should().Be(ProcessingStatus.NotInvoice);
        _store.Results[newMail.Id].RuleId.Should().Be("spiegel");
        _store.Results[abo.Id].Status.Should().Be(ProcessingStatus.NeedsTemplate);
    }

    [Fact]
    public async Task Processing_marks_the_skipped_mail_body_too_so_the_whole_mail_is_not_an_invoice()
    {
        _rules.Rules.Add(new NotInvoiceRule("spiegel", null, "spiegel.de", null, DateTimeOffset.UtcNow, null));
        var pdf = Add(Newsletter, "Angebot.pdf", DocumentKind.Pdf);
        var body = Add(Newsletter, "message.mail.html", DocumentKind.MailBody);

        await ProcessHandler().HandleAsync(new ProcessDocuments.Command(), TestContext.Current.CancellationToken);

        _store.Results[pdf.Id].Status.Should().Be(ProcessingStatus.NotInvoice);
        _store.Results[body.Id].Status.Should().Be(ProcessingStatus.NotInvoice);
    }

    [Fact]
    public async Task A_sender_rule_does_not_hide_invoices_a_template_matches()
    {
        var sender = "microsoft-noreply@microsoft.com";
        _rules.Rules.Add(new NotInvoiceRule("microsoft", sender, null, null, DateTimeOffset.UtcNow, null));
        var newsletter = Add(new SourceInfo("mail", "ms-1", sender, "Neuigkeiten zu Ihrem Konto", DateTimeOffset.Parse("2026-12-14T08:00:00Z")),
            "message.mail.html", DocumentKind.MailBody);
        var invoiceSource = new SourceInfo("mail", "ms-2", sender, "Ihre Rechnung", DateTimeOffset.Parse("2026-12-15T08:00:00Z"));
        var invoice = Add(invoiceSource, "Rechnung.pdf", DocumentKind.Pdf);
        var invoiceBody = Add(invoiceSource, "message.mail.html", DocumentKind.MailBody);
        var template = new ParsingTemplate
        {
            Id = "microsoft",
            Match = new() { RequiredText = ["Microsoft Ireland"] },
            Fields = new()
            {
                InvoiceNumber = new() { Pattern = @"Rechnungsnummer:\s*(?<value>\S+)" },
                InvoiceDate = new() { Pattern = @"Datum:\s*(?<value>\S+)", Type = FieldType.Date },
                GrossAmount = new() { Pattern = @"Gesamt:\s*(?<value>\S+)", Type = FieldType.Decimal, Culture = "de-DE" },
            },
        };
        var texts = new Dictionary<string, string>
        {
            [invoice.Id] = "Microsoft Ireland\nRechnungsnummer: E0800ABC\nDatum: 15.12.2026\nGesamt: 11,90",
        };
        var handler = new ProcessDocuments.Handler(_store, new OneTemplate(template), _rules, new FixedText(texts),
            NullLogger<ProcessDocuments.Handler>.Instance);

        await handler.HandleAsync(new ProcessDocuments.Command(), TestContext.Current.CancellationToken);

        _store.Results[newsletter.Id].Status.Should().Be(ProcessingStatus.NotInvoice);
        _store.Results[invoice.Id].Status.Should().Be(ProcessingStatus.Parsed);
        _store.Results[invoice.Id].Invoice!.InvoiceNumber.Should().Be("E0800ABC");
        _store.Results[invoiceBody.Id].Status.Should().Be(ProcessingStatus.Covered);
    }

    [Fact]
    public async Task Reprocessing_keeps_both_user_decisions()
    {
        _rules.Rules.Add(new NotInvoiceRule("spiegel", null, "spiegel.de", null, DateTimeOffset.UtcNow, null));
        var marked = Add(Newsletter2, "message.mail.html", DocumentKind.MailBody);
        var abo = Add(Abo, "message.mail.html", DocumentKind.MailBody);
        await MarkHandler().HandleAsync(new MarkNotInvoice.Command(marked.Id), TestContext.Current.CancellationToken);
        await new MarkInvoice.Handler(_store).HandleAsync(new MarkInvoice.Command(abo.Id), TestContext.Current.CancellationToken);

        await ProcessHandler().HandleAsync(new ProcessDocuments.Command(Reprocess: true), TestContext.Current.CancellationToken);

        _store.Results[marked.Id].Status.Should().Be(ProcessingStatus.NotInvoice);
        _store.Results[marked.Id].Mark.Should().Be(UserMark.NotInvoice);
        _store.Results[abo.Id].Status.Should().Be(ProcessingStatus.NeedsTemplate);
        _store.Results[abo.Id].Mark.Should().Be(UserMark.Invoice);
    }

    [Fact]
    public async Task Deleting_a_rule_resets_only_what_the_rule_marked()
    {
        var first = Add(Newsletter, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);
        var second = Add(Newsletter2, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);
        var rule = (await MarkHandler().HandleAsync(new MarkNotInvoice.Command(first.Id, new(Sender: Newsletter.Sender)), TestContext.Current.CancellationToken)).Rule!;

        var result = await new DeleteRule.Handler(_rules, _store).HandleAsync(new DeleteRule.Command(rule.Id), TestContext.Current.CancellationToken);

        result.Reset.Should().Be(1);
        _store.Results[second.Id].Status.Should().Be(ProcessingStatus.New);
        _store.Results[first.Id].Mark.Should().Be(UserMark.NotInvoice);
        _rules.Rules.Should().BeEmpty();
    }

    [Fact]
    public async Task Editing_a_rule_frees_what_it_no_longer_matches_and_marks_what_it_matches_now()
    {
        var first = Add(Newsletter, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);
        var second = Add(Newsletter2, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);
        var abo = Add(Abo, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);
        var rule = (await MarkHandler().HandleAsync(new MarkNotInvoice.Command(first.Id, new(Sender: Newsletter.Sender)), TestContext.Current.CancellationToken)).Rule!;

        var result = await new UpdateRule.Handler(_rules, _store, NullLogger<UpdateRule.Handler>.Instance)
            .HandleAsync(new UpdateRule.Command(rule.Id, Sender: "abo@spiegel.de"), TestContext.Current.CancellationToken);

        _rules.Rules.Should().ContainSingle().Subject.Id.Should().Be(rule.Id);
        _rules.Rules[0].Sender.Should().Be("abo@spiegel.de");
        (result.Reset, result.Marked).Should().Be((1, 1));
        _store.Results[second.Id].Status.Should().Be(ProcessingStatus.New);
        _store.Results[abo.Id].Status.Should().Be(ProcessingStatus.NotInvoice);
        _store.Results[first.Id].Mark.Should().Be(UserMark.NotInvoice); // marked by hand, stays
    }

    [Fact]
    public async Task A_rule_added_by_hand_marks_matching_stored_mails()
    {
        var newsletter = Add(Newsletter, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);
        var abo = Add(Abo, "message.mail.html", DocumentKind.MailBody, ProcessingStatus.NeedsTemplate);

        var result = await new AddRule.Handler(_rules, _store, NullLogger<AddRule.Handler>.Instance)
            .HandleAsync(new AddRule.Command(SenderDomain: "angebote.spiegel.de"), TestContext.Current.CancellationToken);

        result.Marked.Should().Be(1);
        _store.Results[newsletter.Id].Status.Should().Be(ProcessingStatus.NotInvoice);
        _store.Results[abo.Id].Status.Should().Be(ProcessingStatus.NeedsTemplate);
    }

    [Fact]
    public async Task A_rule_cannot_be_edited_to_have_no_conditions()
    {
        _rules.Rules.Add(new NotInvoiceRule("spiegel", null, "spiegel.de", null, DateTimeOffset.UtcNow, null));

        var act = () => new UpdateRule.Handler(_rules, _store, NullLogger<UpdateRule.Handler>.Instance)
            .HandleAsync(new UpdateRule.Command("spiegel", SenderDomain: " "), TestContext.Current.CancellationToken);
        await act.Should().ThrowExactlyAsync<ArgumentException>();
    }

    private sealed class MemoryStore : IDocumentStore
    {
        public Task<SourceInfo?> GetSourceAsync(SourceInfo source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateSourceAsync(SourceInfo source, CancellationToken ct = default) => throw new NotSupportedException();

        public readonly List<CollectedDocument> Docs = [];
        public readonly Dictionary<string, ProcessingResult> Results = [];

        public bool Exists(SourceInfo source) => Docs.Any(d => d.Source == source);
        public Task<IReadOnlyList<CollectedDocument>> SaveAsync(SourceInfo source, IReadOnlyList<IncomingFile> files, CancellationToken ct = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<CollectedDocument> ListAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (var d in Docs.ToList())
                yield return d;
            await Task.CompletedTask;
        }

        public Task<CollectedDocument?> GetAsync(string id, CancellationToken ct = default) => Task.FromResult(Docs.FirstOrDefault(d => d.Id == id));

        public Task SaveResultAsync(CollectedDocument document, ProcessingResult result, CancellationToken ct = default)
        {
            Results[document.Id] = result;
            return Task.CompletedTask;
        }

        public Task<ProcessingResult?> GetResultAsync(CollectedDocument document, CancellationToken ct = default) =>
            Task.FromResult(Results.GetValueOrDefault(document.Id));
    }

    private sealed class MemoryRules : INotInvoiceRuleStore
    {
        public readonly List<NotInvoiceRule> Rules = [];
        public Task<IReadOnlyList<NotInvoiceRule>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NotInvoiceRule>>(Rules.ToList());

        public Task SaveAsync(NotInvoiceRule rule, CancellationToken ct = default)
        {
            Rules.RemoveAll(r => r.Id == rule.Id);
            Rules.Add(rule);
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => Task.FromResult(Rules.RemoveAll(r => r.Id == id) > 0);
    }

    private sealed class NoTemplates : ITemplateStore
    {
        public Task<IReadOnlyList<ParsingTemplate>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ParsingTemplate>>([]);
        public Task<ParsingTemplate?> GetAsync(string id, CancellationToken ct = default) => Task.FromResult<ParsingTemplate?>(null);
        public Task<ParsingTemplate> SaveAsync(ParsingTemplate template, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class OneTemplate(ParsingTemplate template) : ITemplateStore
    {
        public Task<IReadOnlyList<ParsingTemplate>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ParsingTemplate>>([template]);
        public Task<ParsingTemplate?> GetAsync(string id, CancellationToken ct = default) => Task.FromResult<ParsingTemplate?>(id == template.Id ? template : null);
        public Task<ParsingTemplate> SaveAsync(ParsingTemplate template, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>The text per document id; any other document reads as a newsletter.</summary>
    private sealed class FixedText(IReadOnlyDictionary<string, string>? texts = null) : ITextExtractor
    {
        public Task<ExtractedDocument> ExtractAsync(CollectedDocument document, CancellationToken ct = default) =>
            Task.FromResult(new ExtractedDocument(texts?.GetValueOrDefault(document.Id) ?? "Some newsletter text", NeedsOcr: false));
    }
}
