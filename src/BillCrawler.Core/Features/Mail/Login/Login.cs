namespace BillCrawler.Core.Features.Mail.Login;

/// <summary>Slice: sign in to the mailbox once; the sign-in is cached by Infrastructure.</summary>
public static class Login
{
    public sealed class Handler(IMailboxLogin login) : IHandler
    {
        public Task<string> HandleAsync(Func<string, Task> showMessage, CancellationToken ct) => login.LoginAsync(showMessage, ct);
    }
}
