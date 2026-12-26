using MailKit.Net.Imap;
using MailKit.Security;
using Torii.Api.Models;

namespace Torii.Api.Services.InboundMail;

/// <summary>Opens an authenticated IMAP connection to a mailbox.</summary>
public sealed class ImapConnector(MailSecretProtector secrets, MicrosoftTokenClient microsoft)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>Connected and authenticated client; the caller disposes it (and disconnects).</summary>
    public async Task<ImapClient> ConnectAsync(InboundMailbox mailbox, CancellationToken ct)
    {
        if (mailbox.ProtectedSecret is null)
            throw new InvalidOperationException("No password / client secret is set.");
        var secret = secrets.Unprotect(mailbox.ProtectedSecret);

        var client = new ImapClient { Timeout = (int)Timeout.TotalMilliseconds };
        try
        {
            var options = mailbox.Security switch
            {
                MailSecurity.SSL_ON_CONNECT => SecureSocketOptions.SslOnConnect,
                MailSecurity.START_TLS => SecureSocketOptions.StartTls,
                _ => SecureSocketOptions.None,
            };
            await client.ConnectAsync(mailbox.Host, mailbox.Port, options, ct);

            if (mailbox.AuthMethod == MailAuthMethod.MICROSOFT_OAUTH2)
            {
                var token = await microsoft.GetImapTokenAsync(mailbox.MicrosoftTenantId!, mailbox.ClientId!, secret, ct);
                await client.AuthenticateAsync(new SaslMechanismOAuth2(mailbox.Username, token), ct);
            }
            else
            {
                await client.AuthenticateAsync(mailbox.Username, secret, ct);
            }
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
