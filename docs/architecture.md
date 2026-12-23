# Architecture

bill-crawler uses **vertical slices** for the business logic, with external systems kept behind ports.

```
src/
  BillCrawler.Core/            business logic, no external packages (only .NET + Microsoft.Extensions abstractions)
    Features/
      Mail/                    MailContracts.cs (ports IMailboxClient, IMailboxLogin)
        Login/                 Login.Handler
        FetchInvoices/         FetchInvoices.Command / Result / Handler / InvoiceMailRules
      Documents/
        ListDocuments/  ImportDocument/  ProcessDocuments/
        MarkNotInvoice/  MarkInvoice/  user decisions, MarkNotInvoice can save a rule
      Rules/
        ListRules/  DeleteRule/
      Templates/
        LearnTemplate/         handler + prompt/schema + verification loop
        ListTemplates/
    Shared/                    the shared kernel used by several slices
      Storage/                 domain records, IDocumentStore
      Templates/               ParsingTemplate, TemplateEngine (deterministic), ITemplateStore
      EInvoices/               EInvoiceXmlReader (CII + UBL via System.Xml.Linq)
      Text/                    ITextExtractor, TextNormalizer
      Ai/                      IAiClient (provider-neutral)
      Classification/          NotInvoiceRule, INotInvoiceRuleStore
  BillCrawler.Infrastructure/  adapters to external systems and libraries
    Mail/                      GraphMailboxClient (Office 365 via Microsoft Graph)
    Ai/                        AnthropicAiClient (Claude), OpenAiCompatibleAiClient (OpenAI, OpenRouter, OpenCode)
    Text/                      PdfHtmlTextExtractor (PdfPig, HtmlAgilityPack)
    Storage/                   file-system document and template stores
    Portals/                   Playwright portal runner + IPortalCrawler
  BillCrawler.Cli/             CLI host (System.CommandLine); Features/* mirror the Core slices
  BillCrawler.Api/             web host (ASP.NET Core minimal APIs); Features/* mirror the Core slices
web/                           Angular frontend; src/app/features/* mirror the slices
tests/BillCrawler.Tests/       unit tests for Core
```

Rules:

- **One slice = one use case.** A slice in Core holds its request, result and handler (`FetchInvoices.Command`,
  `FetchInvoices.Handler`, …). A handler implements `IHandler` and is registered by assembly scan.
- **Hosts are thin.** A CLI command (`ICliCommand`) or endpoint (`IEndpoint`) only translates input to the slice's
  request and the result to output. Both are found by assembly scan, so a new slice needs no wiring.
- **Core has no external dependencies.** Anything that talks to an outside system or wraps a third-party library
  sits in Infrastructure behind a port defined in Core.
- Slices don't call each other. What several slices need lives in `Core/Shared`.

## Processing pipeline

```
 sources                     store                  processing (no AI)                        learning (AI, on demand)
 ───────                     ─────                  ──────────────────                        ────────────────────────
 Office 365 mailbox ──┐                          ┌─ e-invoice XML? ── EInvoiceXmlReader ─► Parsed
 web portals (todo) ──┼─► data/documents/… ─► text extraction ─┤
 manual import ───────┘                          └─ text ── matching template? ─► TemplateEngine ─► Parsed / ParseFailed
                                                                     │ no
                                                                     └─► NeedsTemplate ──► LearnTemplate ──► data/templates/*.json
```

1. **Structured data first.** ZUGFeRD / Factur-X PDFs embed CII XML, XRechnung arrives as CII or UBL XML.
   These are read directly. No template or AI is involved.
2. **Deterministic templates.** Every other document is reduced to normalized text, and the best matching template
   (anchor texts + optional sender domain) extracts the fields with regexes.
3. **AI only to write templates.** For a document without a template, `LearnTemplate` sends the text to the AI.
   The AI returns the extracted values *and* a template. The template engine then runs that template on the same
   text. Only a template that reproduces the AI's values is saved; otherwise the differences go back to the AI
   (up to 3 attempts). After that, every invoice of that layout is parsed without AI.

4. **Not an invoice.** Keyword matching also picks up newsletters, shipping receipts and reminders. The user marks
   such a mail as `NotInvoice` (all its files). Optionally that also saves a rule (sender address, sender domain incl.
   subdomains, and/or subject text; all set conditions must match), which is applied right away to stored mails
   that have no invoice yet and from then on during processing. A rule is checked after e-invoice detection, so
   ZUGFeRD / XRechnung always counts as an invoice. The user's own decision (`mark` in the result: `NotInvoice` or
   `Invoice`) is kept across reprocessing and wins over rules. Deleting a rule resets the files it marked to `New`.

AI-written regexes run with a 1 s timeout. Invoice XML is parsed with DTDs prohibited.

## Data layout

```
{data}/                       ~/.local/share/bill-crawler (Linux), %LOCALAPPDATA%\bill-crawler (Windows),
                              shared by CLI and API; override with Storage:DataDirectory
  documents/{yyyy}/{MM}/{yyyyMMdd}_{sender-domain}_{hash}/
    meta.json                  source (mail, portal, import) and file list
    Rechnung_2026_11.pdf
    Rechnung_2026_11.pdf.result.json   processing status + parsed invoice
    message.mail.html          the mail body
  templates/{template-id}.json
  rules/not-invoice.json       not-an-invoice rules
  auth/graph-auth-record.json  Office 365 account record (tokens are in the MSAL cache)
```

## Open points

- OCR for scans (images and image-only PDFs, status `NeedsOcr`), e.g. Tesseract in Infrastructure.
- First portal crawlers (`IPortalCrawler` implementations).
- Links in mail bodies ("download your invoice") → follow them with Playwright.
- Rendering mails and web pages to archive PDFs.
- A database instead of the JSON files once querying gets heavier.
