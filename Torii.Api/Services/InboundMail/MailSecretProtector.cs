using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Torii.Api.Services.InboundMail;

/// <summary>
/// Encrypts the mailbox passwords / client secrets stored in the database (ASP.NET Data
/// Protection; the key ring lives outside the database, see <c>DataProtection:KeysPath</c>).
/// </summary>
public sealed class MailSecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("Torii.InboundMailbox.Secret");

    public string Protect(string secret) => _protector.Protect(secret);

    /// <summary>Clear secret; fails with a readable message when the key ring was lost or changed.</summary>
    public string Unprotect(string protectedSecret)
    {
        try
        {
            return _protector.Unprotect(protectedSecret);
        }
        catch (CryptographicException ex)
        {
            throw new InvalidOperationException(
                "The stored secret cannot be decrypted (Data Protection keys changed): enter it again.", ex);
        }
    }
}
