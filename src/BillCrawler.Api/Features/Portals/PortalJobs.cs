using BillCrawler.Core.Shared.Storage;
using BillCrawler.Infrastructure.Portals;
using Process = BillCrawler.Core.Features.Documents.ProcessDocuments.ProcessDocuments;

namespace BillCrawler.Api.Features.Portals;

public enum PortalJobState
{
    Running,
    /// <summary>The login waits for a one-time code (SMS); the UI asks the user and posts it.</summary>
    WaitingForCode,
    Completed,
    Cancelled,
    Failed,
}

/// <summary>Where a portal run stands. The browser polls it.</summary>
/// <param name="LoginOnly">Only log in and keep the session, download nothing.</param>
/// <param name="Phase"><c>login</c>, <c>downloading</c> or <c>processing</c>.</param>
/// <param name="CodePrompt">What the portal said when it asked for the code, e.g. where the SMS went.</param>
/// <param name="Notice">What the user has to do elsewhere while the run waits, e.g. the number to type into an authenticator app.</param>
public sealed record PortalJobStatus(
    string Portal,
    PortalJobState State,
    string Phase,
    bool LoginOnly,
    DateTimeOffset? Since,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    int Saved,
    string? CodePrompt,
    string? Error,
    string? Notice = null);

/// <param name="NeedsLogin">False when the portal's invoices open without an account (links in the vendor's mails).</param>
/// <param name="MailsWithoutInvoice">Stored mails from the vendor (last year) without an invoice file and not marked
/// "not an invoice": the invoice is still on the portal. Always 0 for portals that store invoices apart from mails.</param>
/// <param name="OldestMailWithoutInvoice">Received date of the oldest of them, to fetch from.</param>
public sealed record PortalInfo(
    string Name,
    bool HasCredentials,
    DateTimeOffset? SessionSavedAt,
    PortalJobStatus? Job,
    int MailsWithoutInvoice = 0,
    DateTimeOffset? OldestMailWithoutInvoice = null,
    bool NeedsLogin = true);

public sealed class PortalJobRunningException(string portal) : InvalidOperationException($"{portal}: a run is already going on.");

/// <summary>
/// Runs portal logins and downloads in the background, one run per portal, headless. When a login needs a one-time
/// code, the run waits (<see cref="PortalJobState.WaitingForCode"/>) until the user posts it from the UI, for up to
/// <see cref="CodeTimeout"/>. It is the API's <see cref="ISecondFactorPrompt"/>.
/// </summary>
public sealed class PortalJobs(
    IServiceProvider services,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<PortalJobs> logger) : ISecondFactorPrompt
{
    public static readonly TimeSpan CodeTimeout = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Run> _runs = new(StringComparer.OrdinalIgnoreCase);

    private sealed class Run(PortalJobStatus status, CancellationTokenSource cancel)
    {
        public PortalJobStatus Status = status;
        public readonly CancellationTokenSource Cancel = cancel;
        public TaskCompletionSource<string>? Code;
    }

    private PlaywrightPortalRunner Runner => services.GetRequiredService<PlaywrightPortalRunner>();

    public async Task<IReadOnlyList<PortalInfo>> ListAsync(CancellationToken ct)
    {
        var runner = Runner;
        var store = services.GetRequiredService<IDocumentStore>();
        var recent = await store.ListAsync(time.GetUtcNow().AddYears(-1), null, ct).ToListAsync(ct);

        var result = new List<PortalInfo>();
        foreach (var portal in runner.Portals)
        {
            var pending = new List<SourceInfo>();
            foreach (var mail in await runner.MailsWaitingForInvoiceAsync(portal, recent, ct))
            {
                var files = recent.Where(d => SourceInfo.GroupIdOf(d.Source) == SourceInfo.GroupIdOf(mail));
                var marked = false;
                foreach (var file in files)
                    marked |= (await store.GetResultAsync(file, ct))?.Status == ProcessingStatus.NotInvoice;
                if (!marked)
                    pending.Add(mail);
            }
            result.Add(new PortalInfo(portal, runner.HasCredentials(portal), runner.SessionSavedAt(portal), Status(portal),
                pending.Count, pending.FirstOrDefault()?.ReceivedAt, runner.NeedsLogin(portal)));
        }
        return result;
    }

    public PortalJobStatus? Status(string portal)
    {
        lock (_lock)
            return _runs.GetValueOrDefault(portal)?.Status;
    }

    public PortalJobStatus Start(string portal, bool loginOnly, DateTimeOffset? since)
    {
        var name = Runner.Portals.FirstOrDefault(p => p.Equals(portal, StringComparison.OrdinalIgnoreCase))
                   ?? throw new KeyNotFoundException($"Unknown portal '{portal}'.");
        lock (_lock)
        {
            if (_runs.TryGetValue(name, out var current) && current.Status.State is PortalJobState.Running or PortalJobState.WaitingForCode)
                throw new PortalJobRunningException(name);
            current?.Cancel.Dispose();

            var from = loginOnly ? (DateTimeOffset?)null : since ?? time.GetUtcNow().AddDays(-90);
            var run = new Run(
                new PortalJobStatus(name, PortalJobState.Running, "login", loginOnly, from, time.GetUtcNow(), null, 0, null, null),
                CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping));
            _runs[name] = run;
            var ct = run.Cancel.Token;
            _ = Task.Run(() => RunAsync(name, loginOnly, from, ct), CancellationToken.None);
            return run.Status;
        }
    }

    public PortalJobStatus? Cancel(string portal)
    {
        lock (_lock)
        {
            if (!_runs.TryGetValue(portal, out var run))
                return null;
            run.Cancel.Cancel();
            run.Code?.TrySetCanceled();
            return run.Status;
        }
    }

    /// <summary>Hands the code the user typed to the waiting login.</summary>
    public PortalJobStatus SubmitCode(string portal, string code)
    {
        lock (_lock)
        {
            if (!_runs.TryGetValue(portal, out var run) || run.Status.State != PortalJobState.WaitingForCode || run.Code is null)
                throw new InvalidOperationException($"{portal}: no login is waiting for a code.");
            run.Code.TrySetResult(code);
            run.Code = null;
            run.Status = run.Status with { State = PortalJobState.Running, CodePrompt = null };
            return run.Status;
        }
    }

    async Task<string> ISecondFactorPrompt.AskForCodeAsync(string portal, string message, CancellationToken ct)
    {
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (!_runs.TryGetValue(portal, out var run) || run.Status.State is not (PortalJobState.Running or PortalJobState.WaitingForCode))
                throw new SecondFactorRequiredException(portal);
            run.Code = code;
            run.Status = run.Status with { State = PortalJobState.WaitingForCode, CodePrompt = message };
        }

        try
        {
            return await code.Task.WaitAsync(CodeTimeout, time, ct);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException($"{portal}: no code entered within {CodeTimeout.TotalMinutes:0} minutes.");
        }
    }

    Task ISecondFactorPrompt.ShowAsync(string portal, string? message, CancellationToken ct)
    {
        Update(portal, s => s with { Notice = message });
        return Task.CompletedTask;
    }

    private async Task RunAsync(string portal, bool loginOnly, DateTimeOffset? since, CancellationToken ct)
    {
        try
        {
            if (loginOnly)
            {
                await Runner.LoginAsync(portal, headless: true, ct);
            }
            else
            {
                Update(portal, s => s with { Phase = "downloading" });
                var saved = await Runner.RunAsync(portal, since!.Value, headless: true, ct);
                Update(portal, s => s with { Saved = saved, Phase = "processing" });
                if (saved > 0)
                    await services.GetRequiredService<Process.Handler>().HandleAsync(new Process.Command(), ct);
            }
            Finish(portal, PortalJobState.Completed, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Finish(portal, PortalJobState.Cancelled, null);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Portal {Portal} failed", portal);
            Finish(portal, PortalJobState.Failed, e.Message);
        }
    }

    private void Finish(string portal, PortalJobState state, string? error) =>
        Update(portal, s => s with { State = state, FinishedAt = time.GetUtcNow(), CodePrompt = null, Notice = null, Error = error });

    private void Update(string portal, Func<PortalJobStatus, PortalJobStatus> change)
    {
        lock (_lock)
        {
            if (_runs.TryGetValue(portal, out var run))
                run.Status = change(run.Status);
        }
    }
}
