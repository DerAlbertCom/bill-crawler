namespace BillCrawler.Infrastructure.Portals;

/// <summary>
/// Asks a person for a one-time code (SMS, authenticator app) while a portal login waits.
/// The CLI asks on the console; the web host will ask in the UI.
/// </summary>
public interface ISecondFactorPrompt
{
    /// <param name="portal">Portal name, e.g. <c>congstar</c>.</param>
    /// <param name="message">What the portal said, e.g. where the SMS was sent.</param>
    Task<string> AskForCodeAsync(string portal, string message, CancellationToken ct);
}

/// <summary>Thrown when a login needs a second factor and nobody can enter it.</summary>
public sealed class SecondFactorRequiredException(string portal)
    : InvalidOperationException($"{portal}: the login needs a one-time code (e.g. SMS). Run `portals run {portal}` or `portals record {portal}` interactively.")
{
    public string Portal { get; } = portal;
}

/// <summary>Default for hosts without a person at hand.</summary>
public sealed class UnavailableSecondFactorPrompt : ISecondFactorPrompt
{
    public Task<string> AskForCodeAsync(string portal, string message, CancellationToken ct) =>
        throw new SecondFactorRequiredException(portal);
}
