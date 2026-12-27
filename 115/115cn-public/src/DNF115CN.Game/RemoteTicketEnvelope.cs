using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Accounts;

namespace DNF115CN.Game.Protocol.Handlers;

// Compatibility envelope emitted by the proven native runtime. Both its password
// field and its signing key contain a short-lived bearer ticket, never a password
// or the server's long-lived local-login key. Redemption remains atomic in the
// normal one-time-ticket branch of Cn115LoginHandler.
public static class RemoteTicketEnvelope
{
    public static string Unwrap(AccountService accounts, string material, DateTimeOffset now)
    {
        string? token = Candidate(material);
        if (token == null || material.Length == 32)
            return material;
        var session = accounts.FindSession(token);
        return session != null && session.ExpiresAt >= now && SignedFor(material, session, now)
            ? session.Token : material;
    }

    // A lookup hint only. No caller may authenticate an envelope from its payload alone.
    internal static string? Candidate(string material)
    {
        if (material.Length == 32 && material.All(Uri.IsHexDigit))
            return material;
        if (material.Length > 1023 || material.Count(c => c == '.') != 2)
            return null;
        try
        {
            string payload = material.Split('.')[1];
            byte[] bytes = Convert.FromBase64String(payload.Replace('-', '+').Replace('_', '/')
                + new string('=', (4 - payload.Length % 4) % 4));
            using JsonDocument document = JsonDocument.Parse(bytes);
            if (!document.RootElement.TryGetProperty("password", out JsonElement field)
                || field.ValueKind != JsonValueKind.String)
                return null;
            string ticket = field.GetString()!;
            return ticket.Length == 32 && ticket.All(Uri.IsHexDigit) ? ticket : null;
        }
        catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static bool SignedFor(string material, DNF115CN.Persistence.Model.LoginSessionRecord session, DateTimeOffset now) =>
        LocalLoginJwt.TryRead(material, Encoding.UTF8.GetBytes(session.Token), now, out var credentials)
        && credentials?.Account == session.AccountName && credentials.Password == session.Token;
}
