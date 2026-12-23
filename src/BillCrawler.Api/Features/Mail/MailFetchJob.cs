using BillCrawler.Core.Features.Mail;
using BillCrawler.Core.Shared.Storage;
using BillCrawler.Infrastructure.Portals;
using Fetch = BillCrawler.Core.Features.Mail.FetchInvoices.FetchInvoices;
using Process = BillCrawler.Core.Features.Documents.ProcessDocuments.ProcessDocuments;

namespace BillCrawler.Api.Features.Mail;

public enum MailFetchJobState
{
    Running,
    Completed,
    Cancelled,
    Failed,
}

/// <summary>Where the background fetch stands. The browser polls it.</summary>
/// <param name="Since">Where the run started; mails are scanned oldest first from here.</param>
/// <param name="ScannedThrough">Received time of the last mail looked at: how far the run has come.</param>
/// <param name="Progress">0–1, the share of the time span from <paramref name="Since"/> to the start of the run that is scanned. Mail is not spread evenly, so it is an estimate.</param>
/// <param name="Phase"><c>fetching</c>, <c>portals</c> (invoices linked in the new mails, e.g. Paddle) or <c>processing</c>.</param>
/// <param name="FromPortals">Invoices the login-free portals downloaded for the new mails.</param>
/// <param name="CollectRuleId">Set when the run only scans the mails of one collect rule's sender.</param>
public sealed record MailFetchJobStatus(
    MailFetchJobState State,
    string Phase,
    bool NewMailOnly,
    DateTimeOffset? Since,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    int Scanned,
    int Saved,
    int AlreadyStored,
    DateTimeOffset? ScannedThrough,
    double Progress,
    string? Error,
    int SkippedInFolders = 0,
    int FromPortals = 0,
    string? CollectRuleId = null);

/// <summary>
/// Runs a mail fetch in the background, batch after batch until the mailbox is scanned through, then processes the
/// new documents. One run per mailbox at a time, also across processes (<see cref="IMailFetchLock"/>, so a CLI fetch
/// blocks it too). It keeps going when the browser goes away and stops with the host.
/// </summary>
public sealed class MailFetchJob(
    IServiceProvider services,
    IMailFetchLock fetchLock,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<MailFetchJob> logger)
{
    private const int BatchSize = 500;

    private readonly Lock _lock = new();
    private MailFetchJobStatus? _status;
    private CancellationTokenSource? _cancel;

    public MailFetchJobStatus? Status
    {
        get { lock (_lock) return _status; }
    }

    /// <summary>Starts a run; throws <see cref="MailFetchRunningException"/> while one is running here or in the CLI.</summary>
    /// <param name="since">Null: new mail since the last fetch (with a collect rule: the default look-back).</param>
    /// <param name="collectRuleId">Only the mails from this collect rule's sender or domain.</param>
    public MailFetchJobStatus Start(DateTimeOffset? since, string? collectRuleId = null)
    {
        lock (_lock)
        {
            if (_status is { State: MailFetchJobState.Running })
                throw new MailFetchRunningException();
            var held = fetchLock.TryAcquire() ?? throw new MailFetchRunningException();
            _cancel?.Dispose();
            _cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
            _status = new MailFetchJobStatus(MailFetchJobState.Running, "fetching", since is null && collectRuleId is null, since, time.GetUtcNow(),
                null, 0, 0, 0, null, 0, null, CollectRuleId: collectRuleId);
            var ct = _cancel.Token;
            _ = Task.Run(async () =>
            {
                using (held)
                    await RunAsync(since, collectRuleId, ct);
            }, CancellationToken.None);
            return _status;
        }
    }

    public MailFetchJobStatus? Cancel()
    {
        lock (_lock)
        {
            _cancel?.Cancel();
            return _status;
        }
    }

    private async Task RunAsync(DateTimeOffset? since, string? collectRuleId, CancellationToken ct)
    {
        var fetch = services.GetRequiredService<Fetch.Handler>();
        int scanned = 0, saved = 0, known = 0, skipped = 0;
        var stored = new List<SourceInfo>();
        try
        {
            var from = since;
            for (;;)
            {
                var progress = new SyncProgress<Fetch.Progress>(p =>
                {
                    Update(s => s with
                    {
                        Scanned = scanned + p.Scanned,
                        Saved = saved + p.Saved,
                        AlreadyStored = known + p.AlreadyStored,
                        SkippedInFolders = skipped + p.SkippedInFolders,
                        ScannedThrough = p.ScannedThrough ?? s.ScannedThrough,
                        Progress = Estimate(s, p.ScannedThrough),
                    });
                });
                var result = await fetch.HandleAsync(new Fetch.Command(from, BatchSize, CollectRuleId: collectRuleId), progress, ct);
                scanned += result.Scanned;
                saved += result.Saved;
                known += result.AlreadyStored;
                skipped += result.SkippedInFolders;
                stored.AddRange(result.Mails.Select(m => m.Stored).OfType<SourceInfo>());
                // The first batch of "new mail" tells where it started.
                Update(s => s with { Since = s.Since ?? result.Since });
                if (!result.More || result.ScannedThrough is null)
                    break;
                from = result.ScannedThrough;
            }

            if (stored.Count > 0)
            {
                Update(s => s with { Phase = "portals", Progress = 1 });
                var fromPortals = await services.GetRequiredService<PlaywrightPortalRunner>().RunForMailsAsync(stored, ct);
                Update(s => s with { FromPortals = fromPortals });
            }

            Update(s => s with { Phase = "processing", Progress = 1 });
            await services.GetRequiredService<Process.Handler>().HandleAsync(new Process.Command(), ct);
            Finish(MailFetchJobState.Completed, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Finish(MailFetchJobState.Cancelled, null);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Mail fetch failed");
            Finish(MailFetchJobState.Failed, e.Message);
        }
    }

    private void Finish(MailFetchJobState state, string? error) =>
        Update(s => s with { State = state, FinishedAt = time.GetUtcNow(), Error = error });

    private void Update(Func<MailFetchJobStatus, MailFetchJobStatus> change)
    {
        lock (_lock)
            _status = change(_status!);
    }

    private static double Estimate(MailFetchJobStatus s, DateTimeOffset? through)
    {
        if (s.Since is not { } since || through is not { } t)
            return s.Progress;
        var span = (s.StartedAt - since).TotalSeconds;
        return span <= 0 ? s.Progress : Math.Clamp((t - since).TotalSeconds / span, 0, 0.99);
    }

    /// <summary>Reports on the calling thread (unlike <see cref="Progress{T}"/>), so the figures are never behind.</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
