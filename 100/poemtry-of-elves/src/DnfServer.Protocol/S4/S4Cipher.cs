// Client38 game cipher: opcode % 14 selects the native algorithm.
// Key material is 334 bytes; branches 9, 11 and 13 are Anubis, Khazad and MULTI2.
// Native vectors verify those branches and Noekeon. Captured request CRCs validate live decoding.
// Ciphertext must be block aligned; Encrypt zero-pads to the selected block size.
using System.Numerics;
using System.Security.Cryptography;

namespace DnfServer.Protocol.S4;

public sealed class S4Cipher
{
    public const int KeyMaterialLength = 334;

    private readonly byte[] _keyMaterial;

    public S4Cipher(byte[] keyMaterial)
    {
        if (keyMaterial.Length != KeyMaterialLength)
            throw new ArgumentException($"S4 key material must be exactly {KeyMaterialLength} bytes.", nameof(keyMaterial));
        _keyMaterial = keyMaterial.ToArray();
    }

    public static int AlgorithmIndex(ushort opcode) => opcode % 14;

    // Decrypt one packet body for the given opcode. Returns the plaintext
    // (which may be the input unchanged when the body is plaintext).
    public byte[] Decrypt(ushort opcode, byte[] ciphertext)
    {
        if (ciphertext.Length == 0)
            return Array.Empty<byte>();
        CipherSpec? spec = SpecFor(opcode);
        if (spec == null)
            return ciphertext; // no algorithm assigned to this index: plaintext
        if (ciphertext.Length % spec.BlockSize != 0)
            return ciphertext; // not block-aligned: plaintext passthrough
        return spec.Name switch
        {
            "XTEA" => TransformBlocks(ciphertext, spec, decrypt: true),
            "Khazad" => TransformBlocks(ciphertext, spec, decrypt: true),
            "MULTI2" => TransformBlocks(ciphertext, spec, decrypt: true),
            "Anubis" => TransformBlocks(ciphertext, spec, decrypt: true),
            "CAST-128" => TransformBlocks(ciphertext, spec, decrypt: true),
            "RC6" => TransformBlocks(ciphertext, spec, decrypt: true),
            "Twofish" => TransformBlocks(ciphertext, spec, decrypt: true),
            "AES-128" => TransformBlocks(ciphertext, spec, decrypt: true),
            "Skipjack" => TransformBlocks(ciphertext, spec, decrypt: true),
            "Blowfish" => TransformBlocks(ciphertext, spec, decrypt: true),
            "XOR" => TransformBlocks(ciphertext, spec, decrypt: true),
            "Noekeon" => TransformBlocks(ciphertext, spec, decrypt: true),
            _ => throw new NotSupportedException(
                $"S4 cipher index {AlgorithmIndex(opcode)} ({spec.Name}) not implemented; " +
                $"opcode {opcode} cannot be decrypted yet."),
        };
    }

    // Encrypt one packet body for the given opcode (zero-padded to the
    // block multiple first). All 11 algorithms are implemented;
    // S2C encryption is not wired into the send path yet -- replies currently go out as
    // plaintext until a real S4 client confirms the expected framing.
    public byte[] Encrypt(ushort opcode, byte[] plaintext)
    {
        if (plaintext.Length == 0)
            return Array.Empty<byte>();
        CipherSpec? spec = SpecFor(opcode);
        if (spec == null)
            return plaintext;
        int paddedLen = (plaintext.Length + spec.BlockSize - 1) / spec.BlockSize * spec.BlockSize;
        byte[] padded = new byte[paddedLen];
        plaintext.CopyTo(padded, 0);
        return spec.Name switch
        {
            "XTEA" => TransformBlocks(padded, spec, decrypt: false),
            "Khazad" => TransformBlocks(padded, spec, decrypt: false),
            "MULTI2" => TransformBlocks(padded, spec, decrypt: false),
            "Anubis" => TransformBlocks(padded, spec, decrypt: false),
            "CAST-128" => TransformBlocks(padded, spec, decrypt: false),
            "RC6" => TransformBlocks(padded, spec, decrypt: false),
            "Twofish" => TransformBlocks(padded, spec, decrypt: false),
            "AES-128" => TransformBlocks(padded, spec, decrypt: false),
            "Skipjack" => TransformBlocks(padded, spec, decrypt: false),
            "Blowfish" => TransformBlocks(padded, spec, decrypt: false),
            "XOR" => TransformBlocks(padded, spec, decrypt: false),
            "Noekeon" => TransformBlocks(padded, spec, decrypt: false),
            _ => throw new NotSupportedException(
                $"S4 cipher index {AlgorithmIndex(opcode)} ({spec.Name}) not implemented; " +
                $"opcode {opcode} cannot be encrypted yet."),
        };
    }

    private sealed record CipherSpec(string Name, int KeyOffset, int KeyLength, int BlockSize);

    private static CipherSpec? SpecFor(ushort opcode) => AlgorithmIndex(opcode) switch
    {
        0 => new CipherSpec("XTEA", 0, 16, 8),
        1 => new CipherSpec("CAST-128", 16, 16, 8),
        2 => new CipherSpec("RC6", 32, 60, 16),
        3 => new CipherSpec("Twofish", 92, 32, 16),
        4 => new CipherSpec("AES-128", 124, 16, 16),
        5 => new CipherSpec("Skipjack", 140, 10, 8),
        6 => new CipherSpec("XTEA", 150, 16, 8),
        7 => new CipherSpec("Blowfish", 166, 56, 8),
        8 => new CipherSpec("XTEA", 222, 16, 8),
        9 => new CipherSpec("Anubis", 238, 16, 16),
        10 => new CipherSpec("XOR", 254, 8, 4),
        11 => new CipherSpec("Khazad", 262, 16, 8),
        12 => new CipherSpec("Noekeon", 278, 16, 16),
        13 => new CipherSpec("MULTI2", 294, 40, 8),
        _ => throw new InvalidOperationException("Invalid cipher index"),
    };

    private byte[] TransformBlocks(byte[] data, CipherSpec spec, bool decrypt)
    {
        byte[] key = _keyMaterial.AsSpan(spec.KeyOffset, spec.KeyLength).ToArray();
        byte[] output = new byte[data.Length];
        if (spec.Name == "MULTI2") return new S4Multi2(key).Transform(data, decrypt);
        if (spec.Name == "Khazad") return new S4Khazad(key).Transform(data, decrypt);
        if (spec.Name == "Anubis") return new S4Anubis(key).Transform(data, decrypt);
        if (spec.Name == "AES-128")
        {
            using Aes aes = Aes.Create();
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            aes.Key = key;
            using ICryptoTransform t = decrypt ? aes.CreateDecryptor() : aes.CreateEncryptor();
            for (int off = 0; off < data.Length; off += spec.BlockSize)
                t.TransformBlock(data, off, spec.BlockSize, output, off);
            return output;
        }
        if (spec.Name == "Noekeon")
        {
            // Noekeon, 16-byte blocks, big-endian words, direct-key
            // mode (Bouncy Castle NoekeonEngine, ported verbatim).
            uint[] nkw = new uint[4];
            for (int i = 0; i < 4; i++)
                nkw[i] = ReadUInt32BE(key, i * 4);
            for (int off = 0; off < data.Length; off += 16)
            {
                uint[] state = new uint[4];
                for (int i = 0; i < 4; i++)
                    state[i] = ReadUInt32BE(data, off + i * 4);
                if (decrypt)
                    NoekeonDecrypt(state, nkw);
                else
                    NoekeonEncrypt(state, nkw);
                for (int i = 0; i < 4; i++)
                    WriteUInt32BE(output, off + i * 4, state[i]);
            }
            return output;
        }
        if (spec.Name == "CAST-128")
        {
            // CAST-128 (RFC 2144), 8-byte blocks, big-endian words.
            // 16-byte key -> 16 rounds. Key schedule produces 32
            // subkeys: sub[0..15] masking keys, sub[16..31] rotate
            // keys (only the low 5 bits are used).
            uint[] sub = Cast128ExpandKey(key);
            for (int off = 0; off < data.Length; off += 8)
            {
                uint left = ReadUInt32BE(data, off);
                uint right = ReadUInt32BE(data, off + 4);
                Cast128Crypt(ref left, ref right, sub, decrypt);
                WriteUInt32BE(output, off, right);
                WriteUInt32BE(output, off + 4, left);
            }
            return output;
        }
        if (spec.Name == "RC6")
        {
            // RC6-byte (client variant, see the header comment):
            // 16-byte blocks, little-endian words, 20 rounds,
            // 44 byte subkeys.
            byte[] sub = Rc6ByteExpandKey(key);
            for (int off = 0; off < data.Length; off += 16)
            {
                uint a = ReadUInt32LE(data, off);
                uint b = ReadUInt32LE(data, off + 4);
                uint c = ReadUInt32LE(data, off + 8);
                uint d = ReadUInt32LE(data, off + 12);
                if (decrypt)
                    Rc6ByteDecrypt(ref a, ref b, ref c, ref d, sub);
                else
                    Rc6ByteEncrypt(ref a, ref b, ref c, ref d, sub);
                WriteUInt32LE(output, off, a);
                WriteUInt32LE(output, off + 4, b);
                WriteUInt32LE(output, off + 8, c);
                WriteUInt32LE(output, off + 12, d);
            }
            return output;
        }
        if (spec.Name == "Twofish")
        {
            // Twofish (Schneier et al.), 32-byte key, 16-byte blocks,
            // little-endian words; ported from the live7
            // Client100TwofishCipher.
            uint[] sub = new uint[40];
            uint[] boxes = new uint[1024];
            TwofishExpandKey(key, sub, boxes);
            for (int off = 0; off < data.Length; off += 16)
            {
                uint a = ReadUInt32LE(data, off);
                uint b = ReadUInt32LE(data, off + 4);
                uint c = ReadUInt32LE(data, off + 8);
                uint d = ReadUInt32LE(data, off + 12);
                if (decrypt)
                    TwofishDecrypt(ref a, ref b, ref c, ref d, sub, boxes);
                else
                    TwofishEncrypt(ref a, ref b, ref c, ref d, sub, boxes);
                WriteUInt32LE(output, off, a);
                WriteUInt32LE(output, off + 4, b);
                WriteUInt32LE(output, off + 8, c);
                WriteUInt32LE(output, off + 12, d);
            }
            return output;
        }
        if (spec.Name == "Skipjack")
        {
            // Skipjack (NIST), 10-byte key, 8-byte blocks,
            // big-endian 16-bit words, 32 rounds; ported from the
            // live7 Client100SkipjackCipher.
            for (int off = 0; off < data.Length; off += 8)
            {
                int w1 = ReadUInt16BE(data, off);
                int w2 = ReadUInt16BE(data, off + 2);
                int w3 = ReadUInt16BE(data, off + 4);
                int w4 = ReadUInt16BE(data, off + 6);
                if (decrypt)
                    SkipjackDecrypt(ref w1, ref w2, ref w3, ref w4, key);
                else
                    SkipjackEncrypt(ref w1, ref w2, ref w3, ref w4, key);
                WriteUInt16BE(output, off, w1);
                WriteUInt16BE(output, off + 2, w2);
                WriteUInt16BE(output, off + 4, w3);
                WriteUInt16BE(output, off + 6, w4);
            }
            return output;
        }
        if (spec.Name == "Blowfish")
        {
            // Blowfish, 56-byte key, 8-byte blocks, big-endian
            // words, FULL key schedule (standard; see the header
            // comment for what "部分调度表" meant and why the full
            // schedule is used here). Ported from the live7
            // Client100BlowfishPartialScheduleCipher.
            uint[] p = new uint[18];
            uint[] s = new uint[1024];
            BlowfishExpandKey(key, p, s);
            for (int off = 0; off < data.Length; off += 8)
            {
                uint left = ReadUInt32BE(data, off);
                uint right = ReadUInt32BE(data, off + 4);
                if (decrypt)
                    BlowfishDecrypt(ref left, ref right, p, s);
                else
                    BlowfishEncrypt(ref left, ref right, p, s);
                WriteUInt32BE(output, off, left);
                WriteUInt32BE(output, off + 4, right);
            }
            return output;
        }
        if (spec.Name == "XOR")
        {
            // XOR word32 (client variant, proven by the real S4
            // client capture 6aa15c4a, op1256): a single
            // little-endian u32 taken from the LAST 4 bytes of
            // the 8-byte item-10 key material. NOTE: `key` here
            // is already the sliced item-10 material
            // (_keyMaterial[254:262]), so slice offset 4 IS
            // absolute offset 258. Do NOT use 258 here -- the
            // slice is only 8 bytes long and 258 is out of range
            // (that mistake silently killed the session).
            // Self-inverse, so encrypt and decrypt are the same.
            uint k = ReadUInt32LE(key, 4);
            for (int off = 0; off < data.Length; off += 4)
                WriteUInt32LE(output, off, ReadUInt32LE(data, off) ^ k);
            return output;
        }
        // XTEA, 8-byte blocks. Endianness is per-index, proven
        // by the real S4 client capture 6aa15c4a: index 0
        // (op1554) is big-endian, indices 6/8 (op8 roster) are
        // little-endian. The doc's blanket "XTEA（大端）" is
        // wrong for indices 6/8 -- LE XTEA + session key
        // [222:238] decrypts the op8 wire to FF FF 02 00.
        bool little = spec.KeyOffset != 0;
        uint[] kw = new uint[4];
        for (int i = 0; i < 4; i++)
            kw[i] = little ? ReadUInt32LE(key, i * 4) : ReadUInt32BE(key, i * 4);
        for (int off = 0; off < data.Length; off += 8)
        {
            uint v0 = little ? ReadUInt32LE(data, off) : ReadUInt32BE(data, off);
            uint v1 = little ? ReadUInt32LE(data, off + 4) : ReadUInt32BE(data, off + 4);
            if (decrypt)
                XteaDecrypt(ref v0, ref v1, kw);
            else
                XteaEncrypt(ref v0, ref v1, kw);
            if (little) WriteUInt32LE(output, off, v0); else WriteUInt32BE(output, off, v0);
            if (little) WriteUInt32LE(output, off + 4, v1); else WriteUInt32BE(output, off + 4, v1);
        }
        return output;
    }

    // CAST-128 key schedule (RFC 2144 section 2.4): 32 subkeys,
    // sub[0..15] are the masking keys Km1..Km16, sub[16..31] are
    // the rotate keys Kr1..Kr16 (only the low 5 bits are used).
    private static uint[] Cast128ExpandKey(byte[] key)
    {
        byte[] x = (byte[])key.Clone();
        byte[] z = new byte[16];
        uint[] sub = new uint[32];
        for (int i = 0; i < 32; i += 16)
        {
            Cast128Forward(x, z);
            sub[i] = Cast128Tables.S5[z[8]] ^ Cast128Tables.S6[z[9]] ^ Cast128Tables.S7[z[7]] ^ Cast128Tables.S8[z[6]] ^ Cast128Tables.S5[z[2]];
            sub[i + 1] = Cast128Tables.S5[z[10]] ^ Cast128Tables.S6[z[11]] ^ Cast128Tables.S7[z[5]] ^ Cast128Tables.S8[z[4]] ^ Cast128Tables.S6[z[6]];
            sub[i + 2] = Cast128Tables.S5[z[12]] ^ Cast128Tables.S6[z[13]] ^ Cast128Tables.S7[z[3]] ^ Cast128Tables.S8[z[2]] ^ Cast128Tables.S7[z[9]];
            sub[i + 3] = Cast128Tables.S5[z[14]] ^ Cast128Tables.S6[z[15]] ^ Cast128Tables.S7[z[1]] ^ Cast128Tables.S8[z[0]] ^ Cast128Tables.S8[z[12]];
            Cast128Reverse(x, z);
            sub[i + 4] = Cast128Tables.S5[x[3]] ^ Cast128Tables.S6[x[2]] ^ Cast128Tables.S7[x[12]] ^ Cast128Tables.S8[x[13]] ^ Cast128Tables.S5[x[8]];
            sub[i + 5] = Cast128Tables.S5[x[1]] ^ Cast128Tables.S6[x[0]] ^ Cast128Tables.S7[x[14]] ^ Cast128Tables.S8[x[15]] ^ Cast128Tables.S6[x[13]];
            sub[i + 6] = Cast128Tables.S5[x[7]] ^ Cast128Tables.S6[x[6]] ^ Cast128Tables.S7[x[8]] ^ Cast128Tables.S8[x[9]] ^ Cast128Tables.S7[x[3]];
            sub[i + 7] = Cast128Tables.S5[x[5]] ^ Cast128Tables.S6[x[4]] ^ Cast128Tables.S7[x[10]] ^ Cast128Tables.S8[x[11]] ^ Cast128Tables.S8[x[7]];
            Cast128Forward(x, z);
            sub[i + 8] = Cast128Tables.S5[z[3]] ^ Cast128Tables.S6[z[2]] ^ Cast128Tables.S7[z[12]] ^ Cast128Tables.S8[z[13]] ^ Cast128Tables.S5[z[9]];
            sub[i + 9] = Cast128Tables.S5[z[1]] ^ Cast128Tables.S6[z[0]] ^ Cast128Tables.S7[z[14]] ^ Cast128Tables.S8[z[15]] ^ Cast128Tables.S6[z[12]];
            sub[i + 10] = Cast128Tables.S5[z[7]] ^ Cast128Tables.S6[z[6]] ^ Cast128Tables.S7[z[8]] ^ Cast128Tables.S8[z[9]] ^ Cast128Tables.S7[z[2]];
            sub[i + 11] = Cast128Tables.S5[z[5]] ^ Cast128Tables.S6[z[4]] ^ Cast128Tables.S7[z[10]] ^ Cast128Tables.S8[z[11]] ^ Cast128Tables.S8[z[6]];
            Cast128Reverse(x, z);
            sub[i + 12] = Cast128Tables.S5[x[8]] ^ Cast128Tables.S6[x[9]] ^ Cast128Tables.S7[x[7]] ^ Cast128Tables.S8[x[6]] ^ Cast128Tables.S5[x[3]];
            sub[i + 13] = Cast128Tables.S5[x[10]] ^ Cast128Tables.S6[x[11]] ^ Cast128Tables.S7[x[5]] ^ Cast128Tables.S8[x[4]] ^ Cast128Tables.S6[x[7]];
            sub[i + 14] = Cast128Tables.S5[x[12]] ^ Cast128Tables.S6[x[13]] ^ Cast128Tables.S7[x[3]] ^ Cast128Tables.S8[x[2]] ^ Cast128Tables.S7[x[8]];
            sub[i + 15] = Cast128Tables.S5[x[14]] ^ Cast128Tables.S6[x[15]] ^ Cast128Tables.S7[x[1]] ^ Cast128Tables.S8[x[0]] ^ Cast128Tables.S8[x[13]];
        }
        return sub;
    }

    // RFC 2144 section 2.4: z = F(x).
    private static void Cast128Forward(byte[] x, byte[] z)
    {
        WriteUInt32BE(z, 0, ReadUInt32BE(x, 0) ^ Cast128Tables.S5[x[13]] ^ Cast128Tables.S6[x[15]] ^ Cast128Tables.S7[x[12]] ^ Cast128Tables.S8[x[14]] ^ Cast128Tables.S7[x[8]]);
        WriteUInt32BE(z, 4, ReadUInt32BE(x, 8) ^ Cast128Tables.S5[z[0]] ^ Cast128Tables.S6[z[2]] ^ Cast128Tables.S7[z[1]] ^ Cast128Tables.S8[z[3]] ^ Cast128Tables.S8[x[10]]);
        WriteUInt32BE(z, 8, ReadUInt32BE(x, 12) ^ Cast128Tables.S5[z[7]] ^ Cast128Tables.S6[z[6]] ^ Cast128Tables.S7[z[5]] ^ Cast128Tables.S8[z[4]] ^ Cast128Tables.S5[x[9]]);
        WriteUInt32BE(z, 12, ReadUInt32BE(x, 4) ^ Cast128Tables.S5[z[10]] ^ Cast128Tables.S6[z[9]] ^ Cast128Tables.S7[z[11]] ^ Cast128Tables.S8[z[8]] ^ Cast128Tables.S6[x[11]]);
    }

    // RFC 2144 section 2.4: x = G(z).
    private static void Cast128Reverse(byte[] x, byte[] z)
    {
        WriteUInt32BE(x, 0, ReadUInt32BE(z, 8) ^ Cast128Tables.S5[z[5]] ^ Cast128Tables.S6[z[7]] ^ Cast128Tables.S7[z[4]] ^ Cast128Tables.S8[z[6]] ^ Cast128Tables.S7[z[0]]);
        WriteUInt32BE(x, 4, ReadUInt32BE(z, 0) ^ Cast128Tables.S5[x[0]] ^ Cast128Tables.S6[x[2]] ^ Cast128Tables.S7[x[1]] ^ Cast128Tables.S8[x[3]] ^ Cast128Tables.S8[z[2]]);
        WriteUInt32BE(x, 8, ReadUInt32BE(z, 4) ^ Cast128Tables.S5[x[7]] ^ Cast128Tables.S6[x[6]] ^ Cast128Tables.S7[x[5]] ^ Cast128Tables.S8[x[4]] ^ Cast128Tables.S5[z[1]]);
        WriteUInt32BE(x, 12, ReadUInt32BE(z, 12) ^ Cast128Tables.S5[x[10]] ^ Cast128Tables.S6[x[9]] ^ Cast128Tables.S7[x[11]] ^ Cast128Tables.S8[x[8]] ^ Cast128Tables.S6[z[3]]);
    }

    // CAST-128 block crypt (RFC 2144 sections 2 and 2.2): 16 Feistel
    // rounds, round type cycles 1, 2, 3 (r % 3 == 0 -> Type 1,
    // == 1 -> Type 2, == 2 -> Type 3). Decryption runs the rounds
    // in reverse order. The caller writes the output as (right,
    // left) per RFC section 2 step 4.
    private static void Cast128Crypt(ref uint left, ref uint right, uint[] sub, bool decrypt)
    {
        for (int j = 0; j < 16; j++)
        {
            int r = decrypt ? 15 - j : j;
            uint t;
            uint f;
            switch (r % 3)
            {
                case 1: // Type 2: I = (Km ^ D) <<< Kr
                    t = Rotl(sub[r] ^ right, (int)(sub[16 + r] & 0x1F));
                    f = (Cast128Tables.S1[t >> 24] - Cast128Tables.S2[(t >> 16) & 0xFF] + Cast128Tables.S3[(t >> 8) & 0xFF]) ^ Cast128Tables.S4[t & 0xFF];
                    break;
                case 2: // Type 3: I = (Km - D) <<< Kr
                    t = Rotl(sub[r] - right, (int)(sub[16 + r] & 0x1F));
                    f = ((Cast128Tables.S1[t >> 24] + Cast128Tables.S2[(t >> 16) & 0xFF]) ^ Cast128Tables.S3[(t >> 8) & 0xFF]) - Cast128Tables.S4[t & 0xFF];
                    break;
                default: // Type 1: I = (Km + D) <<< Kr
                    t = Rotl(sub[r] + right, (int)(sub[16 + r] & 0x1F));
                    f = ((Cast128Tables.S1[t >> 24] ^ Cast128Tables.S2[(t >> 16) & 0xFF]) - Cast128Tables.S3[(t >> 8) & 0xFF]) + Cast128Tables.S4[t & 0xFF];
                    break;
            }
            uint newLeft = right;
            right = left ^ f;
            left = newLeft;
        }
    }

    // RC6-byte key schedule (client variant, ported from
    // Client100Rc6ByteCipher): 44 byte subkeys, sub[j] =
    // (byte)(99 - 71*j), mixed 132 times with the first 32 key
    // bytes read as 8 little-endian words. Key bytes 32..59 of
    // the 60-byte slice are not used by this schedule.
    private static byte[] Rc6ByteExpandKey(byte[] key)
    {
        byte[] sub = new byte[44];
        for (int j = 0; j < sub.Length; j++)
            sub[j] = (byte)(99 - 71 * j);
        uint[] l = new uint[8];
        for (int i = 0; i < 8; i++)
            l[i] = ReadUInt32LE(key, i * 4);
        uint a = 0;
        uint b = 0;
        int si = 0;
        int li = 0;
        for (int k = 0; k < 132; k++)
        {
            a = sub[si] = (byte)BitOperations.RotateLeft(sub[si] + a + b, 3);
            b = l[li] = BitOperations.RotateLeft(l[li] + a + b, (int)(a + b));
            si = (si + 1) % 44;
            li = (li + 1) % 8;
        }
        return sub;
    }

    // RC6-byte encryption: 20 rounds, little-endian words, byte
    // subkeys added to 32-bit words (RC6 round shape, client
    // key schedule -- see the header comment).
    private static void Rc6ByteEncrypt(ref uint a, ref uint b, ref uint c, ref uint d, byte[] sub)
    {
        b += sub[0];
        d += sub[1];
        for (int j = 1; j <= 20; j++)
        {
            uint t = BitOperations.RotateLeft(b * (2 * b + 1), 5);
            uint u = BitOperations.RotateLeft(d * (2 * d + 1), 5);
            a = BitOperations.RotateLeft(a ^ t, (int)u) + sub[j * 2];
            c = BitOperations.RotateLeft(c ^ u, (int)t) + sub[j * 2 + 1];
            (a, b, c, d) = (b, c, d, a);
        }
        a += sub[42];
        c += sub[43];
    }

    // RC6-byte decryption: exact inverse of Rc6ByteEncrypt.
    private static void Rc6ByteDecrypt(ref uint a, ref uint b, ref uint c, ref uint d, byte[] sub)
    {
        c -= sub[43];
        a -= sub[42];
        for (int j = 20; j >= 1; j--)
        {
            (a, b, c, d) = (d, a, b, c);
            uint t = BitOperations.RotateLeft(d * (2 * d + 1), 5);
            uint u = BitOperations.RotateLeft(b * (2 * b + 1), 5);
            c = BitOperations.RotateRight(c - sub[j * 2 + 1], (int)u) ^ t;
            a = BitOperations.RotateRight(a - sub[j * 2], (int)t) ^ u;
        }
        d -= sub[1];
        b -= sub[0];
    }

    // ---- Twofish (Schneier et al.) ----
    // Key schedule: 40 subkeys (h-function over the key) and four
    // 256-entry key-dependent S-boxes (h over the RS-derived S-key,
    // MDS-multiplied). Block: 16 Feistel rounds, little-endian words.
    private static void TwofishExpandKey(byte[] key, uint[] sub, uint[] boxes)
    {
        for (int i = 0; i < 20; i++)
        {
            uint a = TwofishH32((byte)(2 * i), key, 0);
            uint b = Rotl(TwofishH32((byte)(2 * i + 1), key, 4), 8);
            sub[2 * i] = a + b;
            sub[2 * i + 1] = Rotl(a + 2 * b, 9);
        }
        byte[] skey = new byte[32];
        for (int j = 0; j < 4; j++)
        {
            for (int k = 0; k < 4; k++)
            {
                byte v = 0;
                for (int l = 0; l < 8; l++)
                    v ^= TwofishGfMult(key[j * 8 + l], TwofishTables.Rs[k * 8 + l], 333);
                skey[(3 - j) * 8 + k] = v;
            }
        }
        for (int m = 0; m < 4; m++)
            for (int n = 0; n < 256; n++)
                boxes[m * 256 + n] = TwofishMds(m, TwofishH((byte)n, m, skey, 0));
    }

    private static void TwofishEncrypt(ref uint a, ref uint b, ref uint c, ref uint d, uint[] sub, uint[] boxes)
    {
        a ^= sub[0];
        b ^= sub[1];
        c ^= sub[2];
        d ^= sub[3];
        for (int j = 0; j < 16; j += 2)
        {
            TwofishRound(a, b, ref c, ref d, sub[8 + j * 2], sub[9 + j * 2], boxes);
            TwofishRound(c, d, ref a, ref b, sub[10 + j * 2], sub[11 + j * 2], boxes);
        }
        (a, b, c, d) = (c ^ sub[4], d ^ sub[5], a ^ sub[6], b ^ sub[7]);
    }

    private static void TwofishDecrypt(ref uint a, ref uint b, ref uint c, ref uint d, uint[] sub, uint[] boxes)
    {
        uint t1 = a ^ sub[4];
        uint t2 = b ^ sub[5];
        uint t3 = c ^ sub[6];
        uint t4 = d ^ sub[7];
        a = t3;
        b = t4;
        c = t1;
        d = t2;
        for (int j = 14; j >= 0; j -= 2)
        {
            TwofishRoundInverse(c, d, ref a, ref b, sub[10 + j * 2], sub[11 + j * 2], boxes);
            TwofishRoundInverse(a, b, ref c, ref d, sub[8 + j * 2], sub[9 + j * 2], boxes);
        }
        a ^= sub[0];
        b ^= sub[1];
        c ^= sub[2];
        d ^= sub[3];
    }

    private static void TwofishRound(uint a, uint b, ref uint c, ref uint d, uint k0, uint k1, uint[] boxes)
    {
        uint f0 = TwofishS(a, boxes);
        uint f1 = TwofishS(Rotl(b, 8), boxes);
        c = BitOperations.RotateRight(c ^ (f0 + f1 + k0), 1);
        d = Rotl(d, 1) ^ (f0 + 2 * f1 + k1);
    }

    private static void TwofishRoundInverse(uint a, uint b, ref uint c, ref uint d, uint k0, uint k1, uint[] boxes)
    {
        uint f0 = TwofishS(a, boxes);
        uint f1 = TwofishS(Rotl(b, 8), boxes);
        c = Rotl(c, 1) ^ (f0 + f1 + k0);
        d = BitOperations.RotateRight(d ^ (f0 + 2 * f1 + k1), 1);
    }

    private static uint TwofishS(uint x, uint[] boxes)
        => boxes[x & 0xFF] ^ boxes[256 + ((x >> 8) & 0xFF)]
            ^ boxes[512 + ((x >> 16) & 0xFF)] ^ boxes[768 + ((x >> 24) & 0xFF)];

    // h(x, column): q-permutation chain over the key bytes.
    // q-table index is 1 for the columns the standard assigns q1
    // to, 0 for q0 (same selection as the reference code).
    private static byte TwofishH(byte x, int column, byte[] key, int offset)
    {
        int k = offset + column;
        byte b = (byte)(TwofishQ((column == 0 || column == 3) ? 1 : 0, x) ^ key[24 + k]);
        b = (byte)(TwofishQ(column <= 1 ? 1 : 0, b) ^ key[16 + k]);
        b = (byte)(TwofishQ((column == 1 || column == 3) ? 1 : 0, b) ^ key[8 + k]);
        b = (byte)(TwofishQ((column == 2 || column == 3) ? 1 : 0, b) ^ key[k]);
        return TwofishQ((column == 0 || column == 2) ? 1 : 0, b);
    }

    private static uint TwofishH32(byte x, byte[] key, int offset)
        => TwofishMds(0, TwofishH(x, 0, key, offset))
            ^ TwofishMds(1, TwofishH(x, 1, key, offset))
            ^ TwofishMds(2, TwofishH(x, 2, key, offset))
            ^ TwofishMds(3, TwofishH(x, 3, key, offset));

    private static byte TwofishQ(int table, byte x) => TwofishTables.Q[table * 256 + x];

    private static uint TwofishMds(int column, byte x)
    {
        uint v = 0;
        for (int i = 0; i < 4; i++)
            v |= (uint)(TwofishGfMult(x, TwofishTables.Mds[i * 4 + column], 361) << (8 * i));
        return v;
    }

    // GF(2^8) multiply with reduction polynomial `poly`
    // (0x14D = 333 for the RS matrix, 0x169 = 361 for MDS).
    private static byte TwofishGfMult(byte a, byte b, int poly)
    {
        int result = 0;
        int x = a;
        for (int m = b; m != 0; m >>= 1)
        {
            if ((m & 1) != 0)
                result ^= x;
            x <<= 1;
            if ((x & 0x100) != 0)
                x ^= poly;
        }
        return (byte)result;
    }

    // ---- Skipjack (NIST) ----
    // 32 rounds over four big-endian 16-bit words; the G
    // permutation is a 4-step F-table chain keyed by
    // key[4*(round-1) % 10 .. +3]. Rule A in rounds 1-8/17-24,
    // Rule B in rounds 9-16/25-32.
    private static void SkipjackEncrypt(ref int w1, ref int w2, ref int w3, ref int w4, byte[] key)
    {
        for (int round = 1; round <= 32; round++)
        {
            int g = SkipjackG(w1, round, key);
            if (((round - 1) / 8 & 1) == 0)
            {
                int next1 = g ^ w4 ^ round;
                int next3 = w2;
                int next4 = w3;
                w1 = next1;
                w2 = g;
                w3 = next3;
                w4 = next4;
            }
            else
            {
                int next3 = w1 ^ w2 ^ round;
                int next1 = w4;
                int next4 = w3;
                w1 = next1;
                w2 = g;
                w3 = next3;
                w4 = next4;
            }
        }
    }

    private static void SkipjackDecrypt(ref int w1, ref int w2, ref int w3, ref int w4, byte[] key)
    {
        for (int round = 32; round >= 1; round--)
        {
            int g = SkipjackGInverse(w2, round, key);
            if (((round - 1) / 8 & 1) == 0)
            {
                int next4 = w1 ^ w2 ^ round;
                int next3 = w4;
                int next2 = w3;
                w1 = g;
                w2 = next2;
                w3 = next3;
                w4 = next4;
            }
            else
            {
                int next2 = w3 ^ g ^ round;
                int next3 = w4;
                int next4 = w1;
                w1 = g;
                w2 = next2;
                w3 = next3;
                w4 = next4;
            }
        }
    }

    private static int SkipjackG(int word, int round, byte[] key)
    {
        int k = 4 * (round - 1) % 10;
        int hi = word >> 8;
        int lo = word & 0xFF;
        int t1 = SkipjackTables.F[lo ^ key[k]] ^ hi;
        int t2 = SkipjackTables.F[t1 ^ key[(k + 1) % 10]] ^ lo;
        int t3 = SkipjackTables.F[t2 ^ key[(k + 2) % 10]] ^ t1;
        int t4 = SkipjackTables.F[t3 ^ key[(k + 3) % 10]] ^ t2;
        return (t3 << 8) | t4;
    }

    private static int SkipjackGInverse(int word, int round, byte[] key)
    {
        int k = 4 * (round - 1) % 10;
        int hi = word >> 8;
        int lo = word & 0xFF;
        int t1 = SkipjackTables.F[hi ^ key[(k + 3) % 10]] ^ lo;
        int t2 = SkipjackTables.F[t1 ^ key[(k + 2) % 10]] ^ hi;
        int t3 = SkipjackTables.F[t2 ^ key[(k + 1) % 10]] ^ t1;
        return ((SkipjackTables.F[t3 ^ key[k]] ^ t2) << 8) | t3;
    }

    // ---- Blowfish (Schneier, full key schedule) ----
    // Key schedule: P-array XORed with the key bytes read
    // big-endian and cycled, then the zero block is encrypted
    // repeatedly to fill P (18 entries) and all four S-boxes
    // (256 entries each). Block: 16 Feistel rounds, F =
    // ((S0[a] + S1[b]) ^ S2[c]) + S3[d], big-endian words.
    private static void BlowfishExpandKey(byte[] key, uint[] p, uint[] s)
    {
        for (int i = 0; i < 18; i++)
            p[i] = ReadUInt32LE(BlowfishTables.InitialState, i * 4);
        for (int j = 0; j < 1024; j++)
            s[j] = ReadUInt32LE(BlowfishTables.InitialState, (18 + j) * 4);
        int ki = 0;
        for (int k = 0; k < 18; k++)
        {
            uint v = 0;
            for (int l = 0; l < 4; l++)
            {
                v = (v << 8) | key[ki];
                ki = (ki + 1) % key.Length;
            }
            p[k] ^= v;
        }
        uint left = 0;
        uint right = 0;
        for (int m = 0; m < 9; m += 2)
        {
            BlowfishEncrypt(ref left, ref right, p, s);
            p[m] = left;
            p[m + 1] = right;
        }
        for (int n = 0; n < 4; n++)
        {
            for (int j = 0; j < 128; j += 2)
            {
                BlowfishEncrypt(ref left, ref right, p, s);
                s[n * 256 + j] = left;
                s[n * 256 + j + 1] = right;
            }
        }
    }

    private static uint BlowfishF(uint x, uint[] s)
        => ((s[x >> 24] + s[256 + ((x >> 16) & 0xFF)]) ^ s[512 + ((x >> 8) & 0xFF)]) + s[768 + (x & 0xFF)];

    private static void BlowfishEncrypt(ref uint left, ref uint right, uint[] p, uint[] s)
    {
        left ^= p[0];
        for (int i = 1; i <= 16; i += 2)
        {
            right ^= BlowfishF(left, s) ^ p[i];
            left ^= BlowfishF(right, s) ^ p[i + 1];
        }
        uint t = right ^ p[17];
        right = left;
        left = t;
    }

    private static void BlowfishDecrypt(ref uint left, ref uint right, uint[] p, uint[] s)
    {
        left ^= p[17];
        for (int i = 16; i >= 1; i -= 2)
        {
            right ^= BlowfishF(left, s) ^ p[i];
            left ^= BlowfishF(right, s) ^ p[i - 1];
        }
        uint t = right ^ p[0];
        right = left;
        left = t;
    }

    // Noekeon, direct-key mode (Bouncy Castle NoekeonEngine, ported
    // verbatim -- same round constants, Theta/Pi1/Gamma/Pi2, and the
    // Theta(K,0) decrypt-key schedule; Theta with a key is NOT
    // self-inverse, so the naive "same key, reverse rounds"
    // decryption would be wrong).
    private static readonly uint[] NoekeonRoundConstants =
    {
        0x80, 0x1b, 0x36, 0x6c, 0xd8, 0xab, 0x4d, 0x9a,
        0x2f, 0x5e, 0xbc, 0x63, 0xc6, 0x97, 0x35, 0x6a, 0xd4,
    };

    private static void NoekeonEncrypt(uint[] a, uint[] k)
    {
        for (int i = 0; i < 16; i++)
        {
            a[0] ^= NoekeonRoundConstants[i];
            NoekeonTheta(a, k);
            NoekeonPi1(a);
            NoekeonGamma(a);
            NoekeonPi2(a);
        }
        a[0] ^= NoekeonRoundConstants[16];
        NoekeonTheta(a, k);
    }

    private static void NoekeonDecrypt(uint[] a, uint[] k)
    {
        // Decrypt keys: DK = Theta(K, 0). (Bouncy Castle.)
        uint[] dk = (uint[])k.Clone();
        uint[] zero = new uint[4];
        NoekeonTheta(dk, zero);
        for (int i = 16; i > 0; i--)
        {
            NoekeonTheta(a, dk);
            a[0] ^= NoekeonRoundConstants[i];
            NoekeonPi1(a);
            NoekeonGamma(a);
            NoekeonPi2(a);
        }
        NoekeonTheta(a, dk);
        a[0] ^= NoekeonRoundConstants[0];
    }

    private static void NoekeonTheta(uint[] a, uint[] k)
    {
        uint tmp = a[0] ^ a[2];
        tmp ^= Rotl(tmp, 8) ^ Rotl(tmp, 24);
        a[1] ^= tmp;
        a[3] ^= tmp;
        for (int i = 0; i < 4; i++)
            a[i] ^= k[i];
        tmp = a[1] ^ a[3];
        tmp ^= Rotl(tmp, 8) ^ Rotl(tmp, 24);
        a[0] ^= tmp;
        a[2] ^= tmp;
    }

    private static void NoekeonPi1(uint[] a)
    {
        a[0] = Rotl(a[0], 1);
        a[2] = Rotl(a[2], 5);
        a[3] = Rotl(a[3], 2);
    }

    private static void NoekeonPi2(uint[] a)
    {
        a[0] = Rotl(a[0], 31);
        a[2] = Rotl(a[2], 27);
        a[3] = Rotl(a[3], 30);
    }

    private static void NoekeonGamma(uint[] a)
    {
        a[1] ^= ~a[3] & ~a[2];
        a[0] ^= a[2] & a[1];
        uint tmp = a[3];
        a[3] = a[0];
        a[0] = tmp;
        a[2] ^= a[0] ^ a[1] ^ a[3];
        a[1] ^= ~a[3] & ~a[2];
        a[0] ^= a[2] & a[1];
    }

    private static uint Rotl(uint x, int n) => (x << n) | (x >> (32 - n));

    private static void XteaEncrypt(ref uint v0, ref uint v1, uint[] k)
    {
        const uint delta = 0x9E3779B9;
        uint sum = 0;
        for (int i = 0; i < 32; i++)
        {
            v0 += (((v1 << 4) ^ (v1 >> 5)) + v1) ^ (sum + k[sum & 3]);
            sum += delta;
            v1 += (((v0 << 4) ^ (v0 >> 5)) + v0) ^ (sum + k[(sum >> 11) & 3]);
        }
    }

    private static void XteaDecrypt(ref uint v0, ref uint v1, uint[] k)
    {
        const uint delta = 0x9E3779B9;
        uint sum = unchecked(delta * 32);
        for (int i = 0; i < 32; i++)
        {
            v1 -= (((v0 << 4) ^ (v0 >> 5)) + v0) ^ (sum + k[(sum >> 11) & 3]);
            sum -= delta;
            v0 -= (((v1 << 4) ^ (v1 >> 5)) + v1) ^ (sum + k[sum & 3]);
        }
    }

    private static uint ReadUInt32BE(byte[] buf, int offset)
        => ((uint)buf[offset] << 24) | ((uint)buf[offset + 1] << 16)
            | ((uint)buf[offset + 2] << 8) | buf[offset + 3];

    private static void WriteUInt32BE(byte[] buf, int offset, uint value)
    {
        buf[offset] = (byte)(value >> 24);
        buf[offset + 1] = (byte)(value >> 16);
        buf[offset + 2] = (byte)(value >> 8);
        buf[offset + 3] = (byte)value;
    }

    private static uint ReadUInt32LE(byte[] buf, int offset)
        => (uint)buf[offset] | ((uint)buf[offset + 1] << 8)
            | ((uint)buf[offset + 2] << 16) | ((uint)buf[offset + 3] << 24);

    private static void WriteUInt32LE(byte[] buf, int offset, uint value)
    {
        buf[offset] = (byte)value;
        buf[offset + 1] = (byte)(value >> 8);
        buf[offset + 2] = (byte)(value >> 16);
        buf[offset + 3] = (byte)(value >> 24);
    }

    private static int ReadUInt16BE(byte[] buf, int offset)
        => (buf[offset] << 8) | buf[offset + 1];

    private static void WriteUInt16BE(byte[] buf, int offset, int value)
    {
        buf[offset] = (byte)(value >> 8);
        buf[offset + 1] = (byte)value;
    }
}






