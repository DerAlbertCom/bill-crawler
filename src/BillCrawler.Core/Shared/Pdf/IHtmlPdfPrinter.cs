namespace BillCrawler.Core.Shared.Pdf;

/// <summary>Turns HTML (mail bodies) into PDF.</summary>
public interface IHtmlPdfPrinter
{
    /// <summary>Starts a session for any number of documents; starting is slow, printing is not.</summary>
    Task<IHtmlPdfSession> StartAsync(bool loadImages, CancellationToken ct);
}

public interface IHtmlPdfSession : IAsyncDisposable
{
    Task<byte[]> PrintAsync(string html, CancellationToken ct);
}
