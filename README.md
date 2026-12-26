# bill-crawler

Collects invoices on its own from Office 365 mailboxes, web portals (Playwright) and manual imports. It parses them **without AI at runtime**:

1. **E-invoices** (ZUGFeRD, Factur-X, XRechnung; CII or UBL) are read from their XML directly.
2. **Every other invoice** (PDF, mail body, HTML) is parsed with a **deterministic template** per vendor layout.
3. **Missing templates** are written once by an AI (Claude, or any OpenAI-compatible provider such as
   OpenRouter, OpenAI or OpenCode). A template is kept only after it reproduces the AI's own extraction.

Stack: .NET 11 (Core, Infrastructure, CLI, minimal API), Angular 22, Microsoft Graph, Playwright, PdfPig.
See [docs/architecture.md](docs/architecture.md) for the vertical-slice layout.

## Quick start

```bash
dotnet build
dotnet test

# CLI
dotnet run --project src/BillCrawler.Cli -- --help
dotnet run --project src/BillCrawler.Cli -- documents import invoice.pdf --sender billing@vendor.de
dotnet run --project src/BillCrawler.Cli -- documents process
dotnet run --project src/BillCrawler.Cli -- documents text "<document-id>"          # the text templates see
dotnet run --project src/BillCrawler.Cli -- documents list
dotnet run --project src/BillCrawler.Cli -- documents export 2026 --output ~/invoices   # the year's invoices as PDF
dotnet run --project src/BillCrawler.Cli -- templates learn "<document-id>"     # calls the AI
```

All data (documents, templates, mailbox sign-in) lives in one folder shared by CLI and API:
`~/.local/share/bill-crawler` on Linux, `%LOCALAPPDATA%\bill-crawler` on Windows. Override it with
`Storage:DataDirectory` (e.g. `BILLCRAWLER_Storage__DataDirectory=/srv/bill-crawler`).

`documents export` takes the year from the invoice date and writes
`{year}/{month}/{vendor}-{year}-{month}-{day}-{invoice no.}.pdf`, or with `--vendor-first`
`{vendor}/{year}/{vendor}-{year}-{month}-{day}-{invoice no.}.pdf`, with names that are valid on Windows, macOS and Linux
(`NoNumber` without an invoice number, `-2` for a different file of the same name). It copies the original PDF; an invoice
that only exists as a mail is printed to PDF, loading its images from the web unless `--no-images` is given. An e-invoice XML
delivered next to the PDF is copied too; one inside the PDF stays there. An e-invoice that only
exists as XML is exported as XML and PDF: the PDF inside the XML, or a plain invoice page made from its data. Documents
that were not parsed are left out. A second run keeps existing files; `--overwrite` writes them again.

Office 365: see [docs/setup-office365.md](docs/setup-office365.md), then `mail login` and `mail fetch`.
`mail fetch` picks up new mail since the last fetch; `mail fetch --since 2024-01-01` also collects older mail.
Mails in Deleted Items and Junk are skipped; change that with `Mail:SkipFolders` (e.g. `[]` to include them).

### Web UI

```bash
./dev.sh                                       # starts both, Ctrl+C stops both
```

Or each on its own:

```bash
dotnet run --project src/BillCrawler.Api      # http://localhost:5278, OpenAPI at /openapi/v1.json in Development
cd web && npm install && npx ng serve          # http://localhost:4200, proxies /api to the API
```

## AI configuration

| Setting | Default | |
|---|---|---|
| `Ai:Provider` | `Anthropic` | `Anthropic` or `OpenAICompatible` |
| `Ai:Model` | `claude-opus-5-5` | e.g. `anthropic/claude-opus-5-5` on OpenRouter |
| `Ai:BaseUrl` | | `https://openrouter.ai/api/v1`, `https://opencode.ai/zen/v1`, empty = OpenAI |
| `Ai:ApiKey` | | required for `OpenAICompatible`; optional for Anthropic |
| `Ai:Effort` | `high` | Anthropic thinking effort |

For Claude on your own machine, `ant auth login` (browser sign-in to the Claude Console) is enough. Otherwise set
`ANTHROPIC_API_KEY`. Put keys in user secrets (`dotnet user-secrets set "Ai:ApiKey" "…"` in `src/BillCrawler.Cli`)
or in environment variables (`BILLCRAWLER_Ai__ApiKey`), never in `appsettings.json`.

Template learning sends the invoice text to the configured provider.

## Portals (Playwright)

Portal crawlers implement `IPortalCrawler` in `src/BillCrawler.Infrastructure/Portals`. Pages see a desktop Chrome (full Chromium in its new headless mode, a Chrome user agent, no automation marks),
since bot checks such as Akamai's turn the headless shell away. The first run installs
the Chromium that matches the Playwright version on its own; to do it ahead of time:

```bash
pwsh src/BillCrawler.Cli/bin/Debug/net11.0/playwright.ps1 install chromium
```

Credentials go in user secrets (`dotnet user-secrets set "Portals:congstar:Username" "…"` and `…:Password` in
`src/BillCrawler.Cli`) or `BILLCRAWLER_Portals__congstar__Username`. The browser session is kept per portal in
`{data}/auth/portal-{name}.json`, so a login (and any second factor) is not needed on every run.

```bash
dotnet run --project src/BillCrawler.Cli -- portals list
dotnet run --project src/BillCrawler.Cli -- portals record congstar          # visible browser, traffic to {data}/portals/recordings/*.har
dotnet run --project src/BillCrawler.Cli -- portals run congstar --since 2026-01-01 --headed --verbose
```

A downloaded PDF is filed under the stored mail that announced it (sender in the portal's vendor domain, received
from one day before to seven days after the invoice date), so mail and PDF are one entry. Without such a mail it is
stored as its own `portal@{domain}` item.

`portals record` is for writing a new crawler: log in by hand, open the invoice list, download one invoice, close the
window. The HAR shows the requests the crawler has to repeat. It holds session cookies and personal data: keep it local.

| Portal | Notes |
|---|---|
| `paddle` | No login. Paddle mails ("Your Sizzy invoice") link to an invoice page on `my.paddle.com` without a PDF; the crawler opens the link of each stored Paddle mail and prints the page to PDF (headless only), filed under that mail. Runs on its own for each new Paddle mail a mail fetch stores (web UI and `mail fetch`); `portals run paddle` catches up older mails. |
| `easypark` | No login. EasyPark mails ("Your EasyPark receipt") carry no attachment, only a link straight to the receipt PDF on `epic-api.easyparksystem.net`; the crawler downloads it for each stored EasyPark mail and files it under that mail. Like Paddle it runs on its own for each new EasyPark mail a mail fetch stores; `portals run easypark` catches up older mails. |
| `bipandgo` | Bip&Go, the French motorway toll tag. Its mails ("Votre nouvelle facture Bip&Go est disponible") carry no PDF. Logs in at `auth.bipandgo.com` (e-mail or customer number and password, no second factor) and reads the table "Mes factures" at `account.bipandgo.com/mon_compte/factures/`, which has a PDF link per invoice. Each PDF is filed under its mail, otherwise stored as a `portal@bipandgo.com` item. If an invoice comes with further files (foreign tolls under "Factures comprises"), only the main PDF is downloaded and a warning is logged. Credentials: `Portals:bipandgo:Username` / `…:Password`. |
| `ewe-go` | Invoice mails ("Ihre EWE Go Ladetarif-Rechnung") carry neither PDF nor link. Logs in via the form at `portal.ewe-go.de` (AWS Cognito, no second factor), takes the Bearer token from the portal's own calls and reads its GraphQL API (`api-portal.ewe-go.de/v1`: `contract.invoices`, then `invoiceDocument` for a presigned S3 link to the PDF). Each PDF is filed under the mail whose subject names its billing month (`"Juni, 2026"`). Credentials: `Portals:ewe-go:Username` / `…:Password`. |
| `ghost` | Ghost(Pro) hosting. Ghost sends no invoice mails; the invoices are only in the site's Ghost Admin (Settings → Ghost(Pro) → Billing history). Logs in via the Ghost Admin API (`POST /ghost/api/admin/session/`); a new device has to enter the 6-digit code Ghost mails to the owner ("770718 is your Ghost sign in verification code"). The crawler waits up to 3 minutes for that mail in the connected mailbox (`mail login`) and takes the code from it; only without mailbox access or mail it asks on the console. The session lasts six months. Then it takes a billing token from `/ghost/api/admin/identities/?audience=billing`, reads the history from `billing.ghost.org/api/get-invoices` and gets each PDF from its Stripe hosted invoice page. Stored as `portal@ghost.org` items. The billing app returns the latest 100 invoices only. Config: `Portals:ghost:SiteUrl` (e.g. `https://my-blog.ghost.io`) and the owner's `Portals:ghost:Username` / `…:Password`. |
| `tesla` | Tesla account at `www.tesla.com/teslaaccount`, no invoice mails. **Premium Connectivity** (and FSD subscription) invoices come from the account's JSON API (`oxp-bff-api/user-orders` for the cars, `ownership/oxp-bff-api/documents?rn=` for the list, `ownership/invoice/{id}` for each PDF). **Supercharger** invoices are not in the account: export them in the Tesla app, which mails "Ihre Ladegebühr-Abrechnungen sind abrufbereit" with a link valid for 72 hours; after `mail fetch`, `portals run tesla` follows the link of each such mail of the last 72 hours, downloads the ZIP (`invoices/api/charging/download-invoices`) and stores each PDF in it (one per charging session) on its own, dated by its "Rechnungsdatum". **Tesla Shop** orders (accessories, spare parts) have their invoices at `shop.tesla.com`; the crawler signs in there with the account's session and downloads them from the order history. Invoices of **service visits** are only in the Tesla app: save them there and use `documents import`. All Tesla invoices are stored as `portal@tesla.com` items. The login at `auth.tesla.com` wants an hCaptcha and the authenticator-app code, so it needs you at a visible browser: `portals run tesla --headed` (or `portals record tesla`) fills e-mail and password, you solve the captcha and enter the code. The session lasts about two days; within that, headless runs (also from the web UI) need no login. hCaptcha's [accessibility cookie](https://www.hcaptcha.com/accessibility) helps with the captcha: open the link from its mail with `portals record tesla --url "<link>"`, set the cookie, then log in in the same window. Config: `Portals:tesla:Username` / `…:Password`. |
| `youtube` | YouTube Premium and Premium Lite, billed by Google. Reads the activity list of Google Payments (`pay.google.com/gp/w/home/activity`), opens each YouTube row with "Premium" in its name and downloads its "Download tax invoice" PDF; other Google purchases are skipped. Logs in to Google with e-mail, password and the code of the authenticator app, which is asked for on the console or in the web UI (a passkey or phone prompt is passed over with "Try another way"); the session is kept, so most runs need no code. If Google shows a captcha or refuses the browser, log in once with `portals record youtube`. Credentials: `Portals:youtube:Username` / `…:Password`. Without a matching mail from `youtube.com`, invoices are stored as `portal@youtube.com` items, under Google's transaction id. |
| `spiegel` | SPIEGEL-Verlag subscriptions (SPIEGEL+), no invoice mails. Logs in at `login.spiegel.de` (e-mail and password, no second factor; the session is kept) and reads the customer account `gruppenkonto.spiegel.de`: each subscription under "Abonnements", past ones included, has a table of invoices with PDF links. Stored as `portal@spiegel.de` items under the invoice number; `documents process` joins PayPal's receipt for the same payment. Credentials: `Portals:spiegel:Username` / `…:Password`. |
| `ksta` | Kölner Stadt-Anzeiger (DuMont), digital subscriptions (KStA PLUS). Logs in with e-mail and password at `www.ksta.de/account` (no second factor; the session is kept) and reads the account's JSON API (`/api/plenigo/customer/invoices` for the list, `/invoice/{id}` for each PDF, as base64). The API refuses several requests at once (HTTP 429), so the crawler pauses a second between them. Stored as `portal@ksta.de` items under the invoice number; `documents process` joins PayPal's receipt ("M. DuMont Schauberg"). Print subscriptions are in another portal (`service-ksta.dumont.de`) and not covered. Credentials: `Portals:ksta:Username` / `…:Password`. |
| `leo` | LEO Pur, the ad-free subscription of `dict.leo.org`. The renewal mail ("LEO Pur renewal (order number: …)") has only the terms attached. Logs in with e-mail and password (no second factor; the session is kept for a year), reads the payments from the account's XML API (`/api/v2/myleo/edit.php`) and gets each PDF from `printBill.pdf`. Each PDF is filed under its renewal mail. Credentials: `Portals:leo:Username` / `…:Password`. |
| `microsoft365` | Microsoft 365 invoices from the admin center (Billing, "Bills & payments"), which Microsoft does not mail in every case. Covers active billing accounts under the Microsoft Customer Agreement; older accounts get their PDFs by mail. Logs in at `login.microsoftonline.com` with e-mail and password, then shows the number to type into the Microsoft Authenticator app (console or web UI) and waits for the approval; without such a request it asks for the app's one-time code. Reads Azure's billing API with the token of the billing page. Cancelled invoices (`_Void`) and their credit notes (`_CreditNote`) are downloaded too. A PDF whose e-invoice (XML) came by mail from `pageroonline.com` is filed under that mail; since November 2026 only the XML is the valid tax invoice. The session file gives access to the admin account: better use an account that only has the "Billing reader" role. Credentials: `Portals:microsoft365:Username` / `…:Password`. |
| `congstar` | No public API; invoice mails carry no PDF. Logs in via the browser form at `sso.congstar.de` (Keycloak), with an SMS code asked on the console, then reads the site's JSON API (`/customer-bills-api/v2/bills`, `/v2/pdf/{id}`). The session lasts about an hour, so most runs need a new SMS code. |
