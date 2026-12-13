namespace Torii.Api.Exceptions;

/// <summary>The mail server could not be reached or refused the sign-in (HTTP 502).</summary>
public sealed class MailboxConnectionException(string message, Exception? innerException = null)
    : ToriiException(message, innerException)
{
    public override int StatusCode => StatusCodes.Status502BadGateway;
    public override string Title => "Mailbox connection failed";
}
