using System.Text.Json.Serialization;

namespace Torii.Api.Services.InboundMail;

/// <summary>
/// Gets an access token for Exchange Online IMAP with the OAuth2 client credentials flow
/// (Microsoft 365 no longer accepts passwords). The app registration needs the
/// <c>IMAP.AccessAsApp</c> application permission and an Exchange service principal with access
/// to the mailbox.
/// </summary>
public sealed class MicrosoftTokenClient(HttpClient http)
{
    private const string Scope = "https://outlook.office365.com/.default";

    public async Task<string> GetImapTokenAsync(string tenantId, string clientId, string clientSecret, CancellationToken ct)
    {
        var url = $"https://login.microsoftonline.com/{Uri.EscapeDataString(tenantId)}/oauth2/v2.0/token";
        using var response = await http.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["scope"] = Scope,
            ["grant_type"] = "client_credentials",
        }), ct);

        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(ct);
        if (!response.IsSuccessStatusCode || string.IsNullOrEmpty(token?.AccessToken))
            throw new InvalidOperationException(
                $"Microsoft sign-in failed ({(int)response.StatusCode}): {token?.ErrorDescription ?? token?.Error ?? "no token"}");
        return token.AccessToken;
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("error_description")] string? ErrorDescription);
}
