# Office 365 mailbox setup

bill-crawler reads the mailbox through Microsoft Graph. This needs an app registration in Microsoft Entra ID.

## 1. Register the app

1. Open <https://entra.microsoft.com> → **Applications → App registrations → New registration**.
2. Name: `bill-crawler`. Supported account types: *Accounts in this organizational directory only*.
3. No redirect URI. Click **Register**.
4. Note the **Application (client) ID** and **Directory (tenant) ID**.

## 2a. Delegated sign-in (default, recommended for one mailbox)

The app reads mail as you, after a one-time device-code sign-in.

1. **Authentication → Advanced settings → Allow public client flows: Yes**, then save.
2. **API permissions → Add a permission → Microsoft Graph → Delegated permissions**:
   `Mail.Read` and `User.Read`. For a shared mailbox, add `Mail.Read.Shared` too.
3. Depending on tenant policy, an admin may have to **grant consent**.

Configure and sign in:

```bash
cd src/BillCrawler.Cli
dotnet user-secrets set "Mail:TenantId" "<tenant-id>"
dotnet user-secrets set "Mail:ClientId" "<client-id>"
# optional, for a shared mailbox:
dotnet user-secrets set "Mail:Mailbox" "rechnungen@example.com"
cd ../..

dotnet run --project src/BillCrawler.Cli -- mail login        # opens nothing; shows a code for microsoft.com/devicelogin
dotnet run --project src/BillCrawler.Cli -- mail fetch --dry-run
dotnet run --project src/BillCrawler.Cli -- mail fetch
```

The account record goes to `auth/graph-auth-record.json` in the data folder (`~/.local/share/bill-crawler` on
Linux), which CLI and API share, so one `mail login` serves both. The tokens go to the MSAL token cache: on Linux
it uses the keyring via libsecret when available, otherwise a plain file in the user profile.

## 2b. App-only (unattended server)

1. **Certificates & secrets → New client secret**. Note the value.
2. **API permissions → Microsoft Graph → Application permissions → `Mail.Read`**, then **Grant admin consent**.
3. **Restrict the app to the one mailbox.** Application `Mail.Read` otherwise covers every mailbox in the tenant.
   Use Exchange Online RBAC for Applications (or the older application access policy).

```bash
dotnet user-secrets set "Mail:AuthMode" "ClientSecret"
dotnet user-secrets set "Mail:ClientSecret" "<secret>"
dotnet user-secrets set "Mail:Mailbox" "rechnungen@example.com"
```

The API host (`src/BillCrawler.Api`) shares the user-secrets id `bill-crawler` with the CLI, so one set of
secrets serves both.
