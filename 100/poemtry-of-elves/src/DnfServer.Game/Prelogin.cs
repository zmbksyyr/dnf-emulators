// Prelogin (op1554) body parsing.
// C2S body: [u32 MidLen LE (1..30)][Mid ASCII][WebSite byte][0x40][zeros].
// The Mid is the account string the launcher sends (the typed account
// name, e.g. "dnf_60041"); "0" means "no Mid yet". It is NOT necessarily
// numeric -- the launcher passes the account name through as-is.

using DnfServer.Protocol;

namespace DnfServer.Game;

public static class Prelogin
{
    public static (string Mid, byte WebSite) Parse(byte[] body)
    {
        if (body.Length < 7)
            throw new InvalidDataException("Short prelogin body.");
        uint len = WireFrame.ReadUInt32LE(body, 0);
        if (len < 1 || len > 30 || len + 6 > body.Length)
            throw new InvalidDataException("Invalid prelogin account string length.");
        string mid = System.Text.Encoding.ASCII.GetString(body, 4, (int)len);
        foreach (char c in mid)
        {
            if (c < 0x21 || c > 0x7e)
                throw new InvalidDataException("Prelogin Mid must be printable ASCII.");
        }
        byte webSite = body[4 + (int)len];
        if (body[4 + (int)len + 1] != 0x40)
            throw new InvalidDataException("Prelogin requires the verified 64-bit client marker.");
        return (mid, webSite);
    }
}
