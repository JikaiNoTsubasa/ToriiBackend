using System.Security.Cryptography;
using System.Text;

namespace Torii.Api.Models;

/// <summary>
/// Platform-wide ticket reference <c>TKYY-XXXX-XXXX</c>: <c>YY</c> = last two digits of the UTC
/// year of creation, then 8 random characters of the Crockford base32 alphabet (no I, L, O, U),
/// grouped by 4. The random part is not sequential, so it does not reveal the platform's ticket
/// volume. Input is normalized before lookup: case-insensitive, dashes and the <c>TK</c> prefix
/// optional (the year is required), and in the random part O reads as 0, I and L as 1.
/// </summary>
public static class TicketReferences
{
    /// <summary>Length of a formatted reference (column size).</summary>
    public const int Length = 14;

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private const int RandomLength = 8;

    /// <summary>A new random reference for a ticket created at <paramref name="createdAtUtc"/>.</summary>
    public static string Generate(DateTime createdAtUtc)
    {
        Span<char> random = stackalloc char[RandomLength];
        for (var i = 0; i < RandomLength; i++)
            random[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return Format(createdAtUtc.Year % 100, random);
    }

    /// <summary>
    /// Normalizes a typed reference (<c>tk26-7k4p9qxm</c>, <c>267K4P9QXM</c>…) to its formatted
    /// form; false when it cannot be a reference.
    /// </summary>
    public static bool TryNormalize(string? input, out string reference)
    {
        reference = "";
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var compact = new StringBuilder();
        foreach (var c in input.Trim().ToUpperInvariant())
            if (c != '-' && !char.IsWhiteSpace(c))
                compact.Append(c);
        var value = compact.ToString();
        if (value.StartsWith("TK", StringComparison.Ordinal))
            value = value[2..];
        if (value.Length != 2 + RandomLength || !char.IsAsciiDigit(value[0]) || !char.IsAsciiDigit(value[1]))
            return false;

        Span<char> random = stackalloc char[RandomLength];
        for (var i = 0; i < RandomLength; i++)
        {
            var c = value[2 + i] switch
            {
                'O' => '0',
                'I' or 'L' => '1',
                var other => other,
            };
            if (!Alphabet.Contains(c))
                return false;
            random[i] = c;
        }

        reference = Format((value[0] - '0') * 10 + (value[1] - '0'), random);
        return true;
    }

    private static string Format(int year, ReadOnlySpan<char> random)
        => $"TK{year:00}-{random[..4]}-{random[4..]}";
}
