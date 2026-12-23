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
dotnet run --project src/BillCrawler.Cli -- templates learn "<document-id>"     # calls the AI
```

All data (documents, templates, mailbox sign-in) lives in one folder shared by CLI and API:
`~/.local/share/bill-crawler` on Linux, `%LOCALAPPDATA%\bill-crawler` on Windows. Override it with
`Storage:DataDirectory` (e.g. `BILLCRAWLER_Storage__DataDirectory=/srv/bill-crawler`).

Office 365: see [docs/setup-office365.md](docs/setup-office365.md), then `mail login` and `mail fetch`.
`mail fetch` picks up new mail since the last fetch; `mail fetch --since 2024-01-01` also collects older mail.
Mails in Deleted Items and Junk are skipped; change that with `Mail:SkipFolders` (e.g. `[]` to include them).

### Web UI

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

Portal crawlers implement `IPortalCrawler` in `src/BillCrawler.Infrastructure/Portals`. Install the browser once:

```bash
pwsh src/BillCrawler.Cli/bin/Debug/net11.0/playwright.ps1 install chromium
```
