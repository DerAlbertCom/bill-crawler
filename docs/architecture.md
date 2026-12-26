# Architecture

bill-crawler uses **vertical slices** for the business logic, with external systems kept behind ports.

```
src/
  BillCrawler.Core/            business logic, no external packages (only .NET + Microsoft.Extensions abstractions)
    Features/
      Mail/                    MailContracts.cs (ports IMailboxClient, IMailboxLogin)
        Login/                 Login.Handler
        FetchInvoices/         FetchInvoices.Command / Result / Handler / InvoiceMailRules (resumable, see below)
      Documents/
        ListDocuments/  ImportDocument/  ProcessDocuments/
        ShowText/              a document's text as templates see it (`documents text`)
        ExportDocuments/       a year's invoices as PDF files (CLI)
        SearchDocuments/       one row per mail, filters, server-side paging (web UI)
        MarkNotInvoice/  MarkInvoice/  user decisions, MarkNotInvoice can save a rule
      Rules/
        AddRule/  ListRules/  UpdateRule/  DeleteRule/                              not-an-invoice rules
        AddCollectRule/  ListCollectRules/  UpdateCollectRule/  DeleteCollectRule/  collect rules
      Templates/
        LearnTemplate/         handler + prompt/schema + verification loop
        ListTemplates/
    Shared/                    the shared kernel used by several slices
      Storage/                 domain records, IDocumentStore
      Templates/               ParsingTemplate, TemplateEngine (deterministic), ITemplateStore
      EInvoices/               EInvoiceXmlReader (CII + UBL via System.Xml.Linq)
      Text/                    ITextExtractor, TextNormalizer
      Pdf/                     IHtmlPdfPrinter
      Ai/                      IAiClient (provider-neutral)
      Classification/          MailConditions, NotInvoiceRule (+ NotInvoiceMarking), CollectRule and their stores
  BillCrawler.Infrastructure/  adapters to external systems and libraries
    Mail/                      GraphMailboxClient (Office 365 via Microsoft Graph)
    Ai/                        AnthropicAiClient (Claude), OpenAiCompatibleAiClient (OpenAI, OpenRouter, OpenCode)
    Text/                      PdfHtmlTextExtractor (PdfPig, HtmlAgilityPack)
    Pdf/                       PlaywrightHtmlPdfPrinter (mail HTML to PDF with Chromium, scripts off)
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
 web portals ────────┼─► data/documents/… ─► text extraction ─┤
 manual import ───────┘                          └─ text ── matching template? ─► TemplateEngine ─► Parsed / ParseFailed
                                                                     │ no
                                                                     └─► NeedsTemplate ──► LearnTemplate ──► data/templates/*.json
```

1. **Structured data first.** ZUGFeRD / Factur-X PDFs embed CII XML, XRechnung arrives as CII or UBL XML.
   These are read directly. No template or AI is involved.
2. **Deterministic templates.** Every other document is reduced to normalized text, and the matching templates
   (anchor texts + optional sender domain) extract the fields with regexes. They are tried best first (most anchors);
   the first that reads every required field wins, so a vendor-wide template cannot hide a fitting layout template.
   A layout that many vendors share (PayPal, Stripe, app-store receipts) gets one template whose `vendorName` rule
   reads the merchant from the text.
3. **AI only to write templates.** For a document without a template, `LearnTemplate` sends the text to the AI.
   The AI returns the extracted values *and* a template. The template engine then runs that template on the same
   text. Only a template that reproduces the AI's values is saved; otherwise the differences go back to the AI
   (up to 3 attempts). After that, every invoice of that layout is parsed without AI.

4. **Not an invoice.** Keyword matching also picks up newsletters, shipping receipts and reminders. The user marks
   such a mail as `NotInvoice` (all its files). Optionally that also saves a rule (sender address, sender domain incl.
   subdomains, and/or subject text; all set conditions must match), which is applied right away to stored mails
   that have no invoice yet and from then on during processing. A rule is checked after e-invoice detection and
   template matching, so ZUGFeRD / XRechnung and documents a template matches always count as invoices; a rule for a
   sender that sends both newsletters and invoices only catches the newsletters. Rules can also be added and edited on
   the Rules page (a dialog) or with `rules edit`. An edit keeps the rule's id; the files only that rule had marked go
   back to `New` and the changed rule marks what it matches now. The user's own decision (`mark` in the result: `NotInvoice` or
   `Invoice`) is kept across reprocessing and wins over rules. Deleting a rule resets the files it marked to `New`.

5. **Collect rules and document types.** Some vendors send no invoice but an overview of charges with a PDF and a
   total (Q-Park: "Übersicht der Parkvorgänge November 2026" with "Monatliche Übersicht.pdf"). No invoice keyword
   matches it, so the mail was never collected. A collect rule (`rules/collect.json`, `rules collect add`, Rules page)
   has the not-an-invoice rule's conditions and makes a matching mail a candidate. It needs a sender or a sender domain:
   a subject text alone would act as a global keyword. A rule cannot be made from the mail itself, since that mail was
   never stored; a fetch for the rule (`mail fetch --rule <id> --since <date>`, "Fetch older mails" on the Rules page)
   collects the older ones. Such documents are handled like invoices (status,
   amounts, totals), but carry a `documentType` in the parsed result: `Invoice` (null), `Receipt` or `Statement`. It
   comes from the template, which gets it when it is learned: the AI classifies the document, and a collect rule
   with a document type passes it to the AI as a note. A statement is not necessarily an invoice that allows deducting
   VAT, so the document list labels it.

6. **Fetching mail.** Mails are scanned oldest first. `{data}/state/mail-fetch.{mailbox}.json` keeps the point up to which the
   mailbox has been scanned without a gap; "fetch new mail" continues from there (the first time
   `Mail:DefaultLookbackDays` back). A fetch with a start date also collects older mail; it moves the mark only when
   it starts inside the already scanned range, so no gap is hidden. A run stops after `MaxMessages` with `more: true`
   and `scannedThrough`; the CLI prints how to continue.
   Progress is saved every 50 mails, so a cancelled run does not start over.
   **Header first.** Whether a mail is a candidate is decided from the listing alone: keywords in subject and
   preview, collect rules on sender and subject, and keywords in the attachment names, which Graph returns with each
   page (`$expand=attachments($select=…)`, no content). Only candidates are downloaded. Every Graph page costs about a
   second whatever its size, so pages hold 500 mails (one month, 1,161 mails: 27 s before with 50 per page and an
   attachment request per mail, 6 s now).
   **One sender.** A fetch for a collect rule (`FetchInvoices.Command.CollectRuleId`) searches the mailbox for the
   rule's sender or domain (Graph `$search` with KQL `from:… AND received>=…`; a search cannot be sorted, so the hits
   are sorted oldest first in the client) and checks the sender again. It never moves the "scanned through" mark.
   Mails in `Mail:SkipFolders` (Graph well-known names, default `deleteditems` and `junkemail`) are not collected;
   Sent Items and drafts never are. Each stored mail records its folder's display name (`source.folder` in
   `meta.json`); when a fetch passes a mail that is already stored, it fills in or updates the folder.
   In the API a fetch is a background job (`MailFetchJob`, `POST /api/mail/fetch/job`, `GET` for status, `…/cancel`):
   it runs the batches until done, then processes, and the web UI polls it for a progress bar and a time estimate.
   Only one fetch per mailbox runs at a time, across CLI and API: both take `{data}/state/mail-fetch.{mailbox}.lock`
   (an OS file lock, dropped when the process ends); a second start gets 409.

7. **Web portals.** Some vendors only announce an invoice by mail and keep the PDF in their customer area
   (congstar: "Deine congstar Rechnung" with an app link). A portal crawler (`IPortalCrawler`, Playwright) logs in
   and downloads the PDFs. Decisions:
   - **Prefer the portal's own JSON API over clicking through pages.** Log in with the browser, then call the
     requests the website makes (congstar: `/customer-bills-api/v2/bills`, `/v2/pdf/{id}`) in the same browser
     context. `portals record <name>` records the traffic of a manual session to a HAR file to find them.
   - **Second factor on demand.** A login that asks for a one-time code (SMS) asks `ISecondFactorPrompt`: the CLI on
     the console, the API through the web UI (the run waits in `WaitingForCode`, up to 5 minutes). The browser
     session is kept per portal (`{data}/auth/portal-{name}.json`), so a code is needed only when it has run out.
   - **One entry per invoice.** A downloaded PDF is added to the stored mail that announced it (sender in the
     vendor's domain incl. subdomains, received 1 day before to 7 days after the invoice date, closest wins;
     `NotificationMailMatcher`). Each added file keeps its `origin` (`portal:{name}:{invoice-id}`) in `meta.json`,
     so a rerun adds nothing. Without such a mail the PDF is stored as its own `portal@{domain}` item.
     A crawler that knows the announcing mail better than the date window names it in `PortalDownload.Mail`: EWE Go
     (`api-portal.ewe-go.de` GraphQL) has no invoice date in its API and sends the mail up to eight days after the
     billing month, so `EweGoCrawler` picks the mail by the month in its subject and skips invoices whose origin is
     already stored.
   - **Portals without login.** Some vendors link a public invoice in their mail: a page without PDF (Paddle:
     `my.paddle.com/receipt/…`) or the PDF itself (EasyPark: `epic-api.easyparksystem.net/…/receipt.pdf`). Such a
     crawler derives from `MailLinkCrawler` (`NeedsLogin = false`): it finds the link in each stored vendor mail without
     a file from the portal yet, then prints the page to PDF with Chromium (Paddle) or downloads the PDF (EasyPark), and
     names that mail in `PortalDownload.Mail`, so the PDF lands in exactly that mail.
     These need no person at hand, so a mail fetch runs them right away for the mails it has just stored
     (`PlaywrightPortalRunner.RunForMailsAsync`, phase `portals` of the API's fetch job, and after `mail fetch` in
     the CLI), only for mails from the portal's vendor domain. A failing portal is logged and does not fail the fetch.
   - **Portals with login run manually, for now.** Portal runs are started on demand (Portals page or `portals run`), separate from
     the mail fetch. The documents page only shows a hint when a vendor's mail has no invoice file yet. Mails that
     no run can add a file to do not count: all mails of a portal with `FilesUnderVendorMails = false` (Tesla, Spiegel,
     KStA), and a second mail linking an invoice that is already stored (EasyPark). Running the
     portals after a mail fetch or on a schedule may come later (see open points); `PortalJobs` can be started from
     there.

8. **Payment receipts joined into the invoice.** A payment provider's receipt (PayPal: "Beleg für Ihre Zahlung an
   Paddle.net") and the merchant's invoice describe the same payment. After processing, `PaymentReceiptMatcher` pairs
   a parsed receipt from `paypal.de`/`paypal.com` with a parsed invoice of the same gross amount and currency, dated at
   most 3 days apart, whose sender domain or vendor name holds a word of the receipt's merchant (`Paddle.net` →
   `paddle`). The receipt's `meta.json` then gets `source.joinedTo` = the invoice's group id: search shows it as a file
   of the invoice entry ("from service@paypal.de") and counts the amount once. Each invoice takes one receipt.

## Web UI

- **Last 30 days** (`/documents`): the mails received in the last 30 days, with fetch, process and import actions.
- **Search** (`/documents/search`): all documents; words, status, received date range and source, kept in the URL.
- **Mail** (`/mail`): fetch new mail, older mail from a date, or a collect rule's sender only (`/mail?rule={id}`), with
  the progress of the running fetch. "Last 30 days" keeps "Fetch new mail" as a shortcut.
- **Rules** (`/rules`): collect rules and not-an-invoice rules, added and edited in a dialog; per collect rule
  "Fetch older mails" (opens `/mail?rule={id}`).
- **Portals** (`/portals`): per portal the login state, the mails without invoice file, "Log in" and "Fetch invoices"
  (background runs in the API, `PortalJobs`, `/api/portals/{name}/job`), and the one-time code box when a login asks
  for one.

Both pages call `GET /api/documents/search`, which groups files per mail, filters, and returns one page plus the
status counts and gross totals of all matches. The file store reads only the month folders inside a date range;
a text search reads all `meta.json`/`result.json` files on each request.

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
  rules/collect.json           collect rules: mails to collect although no invoice keyword matches
  auth/graph-auth-record.json  Office 365 account record (tokens are in the MSAL cache)
  auth/portal-{name}.json      a portal's browser session (cookies), kept between runs
  portals/recordings/*.har     `portals record` traffic: holds session cookies, keep local, delete when done
  state/mail-fetch.{mailbox}.json   how far the mailbox has been scanned ("scannedThrough")
  state/mail-fetch.{mailbox}.lock   held while a fetch of that mailbox runs
```

## Open points

- OCR for scans (images and image-only PDFs, status `NeedsOcr`), e.g. Tesseract in Infrastructure.
- More portal crawlers (`IPortalCrawler` implementations; congstar and EWE Go so far).
- Running the portals automatically after a mail fetch or on a time-based schedule (deferred: manual for now).
- Links in mail bodies ("download your invoice") → follow them with Playwright (done for Paddle and EasyPark; more vendors as
  crawlers).
- Statements and single receipts of the same period count twice when a vendor sends both; a join like the PayPal
  receipt's could absorb the receipts into the statement. A billing period (`PeriodStart`/`PeriodEnd`) on the parsed
  result would help there.
- Undoing a wrong receipt join from the UI (for now: remove `joinedTo` from the receipt's `meta.json`).
- Rendering mails and web pages to archive PDFs.
- A database (e.g. SQLite) as an index instead of reading all JSON files per search, once there are tens of
  thousands of documents.
