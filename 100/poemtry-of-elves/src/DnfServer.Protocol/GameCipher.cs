// Game packet cipher. The game wire can run in plaintext (pass-through)
// or encrypted (CAST-128, keyed per session via the op1 handshake).
// Plaintext is the starting point; the encrypted mode is wired in once
// the op1 key exchange is ported.

namespace DnfServer.Protocol;

public interface IGameCipher
{
    byte[] Encrypt(byte[] plaintext);
    byte[] Decrypt(byte[] ciphertext);
}

public sealed class PlaintextGameCipher : IGameCipher
{
    public byte[] Encrypt(byte[] plaintext) => plaintext;
    public byte[] Decrypt(byte[] ciphertext) => ciphertext;
}
