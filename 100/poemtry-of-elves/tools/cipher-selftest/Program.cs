// S4Cipher self-test: CAST-128 (index 1) + RC6-byte (index 2) vectors and
// round-trips, plus Twofish (index 3), Skipjack (index 5), Blowfish
// (index 7) and XOR word32 (index 10) vectors and round-trips, plus
// regression round-trips for the pre-existing ciphers
// (XTEA index 0, AES-128 index 4, Noekeon index 12) and the plaintext
// passthrough indices (9/11/13).
//
// Vector sources:
//  - CAST-128: RFC 2144 Appendix B (128-bit key vector) and the second
//    fixture from ~/workspace/user/files/dnf100-proxy/test_cast128.py
//    (key 1011...1F, two-block plaintext), which itself cites
//    DfoServer's Client100Cast128SelfTest.
//  - RC6-byte: the three "literal client register-flow encryption
//    fixture" vectors from DfoServer's Client100Rc6ByteSelfTest
//    (60-byte keys). NOTE: these are the CLIENT's byte-subkey RC6
//    variant, not textbook RC6-32/20 -- textbook RC6-32/20/b=60 was
//    validated separately in Python against the IETF
//    draft-krovetz-rc6-rc5-vectors-00 RC6-32/20/16 vector and FAILS
//    all three of these fixtures.
//  - Twofish: the four "published encryption vector" fixtures from
//    DfoServer's Client100TwofishEvidenceChecks (256-bit keys; the
//    all-zero key/plaintext -> 57FF739D... vector is the Twofish
//    paper's 256-bit test vector).
//  - Skipjack: the five NIST vectors from DfoServer's
//    Client100SkipjackSelfTest (key 00998877665544332211 ->
//    2587CAE27A12D300, etc.).
//  - Blowfish: Schneier's test vectors (zero key/plaintext ->
//    4EF997456198DD78; all-FF key/plaintext -> 51866FD5B85ECB8A).
//    The test keys below are the full 56-byte slice (repeated
//    bytes), because the schedule cycles the key: a 56-byte key
//    of all 0x00 (resp. all 0xFF) expands exactly like the
//    8-byte all-0x00 (resp. all-0xFF) key in the published
//    vector. A short key padded with zeros would NOT match.
//  - XOR word32: no published vector; hand-computed from the
//    client definition (LE u32 from key bytes [4:8) XORed into
//    every 4-byte LE word) plus a "key bytes [0:4) unused" check.
//
// Run: dotnet run -c Release   (exit 0 = all pass)

using DnfServer.Protocol.S4;

int failures = 0;

void Check(string name, bool ok)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
    if (!ok) failures++;
}

byte[] Hex(string s) => Convert.FromHexString(s);

// S4Cipher takes the full 334-byte key material; place the test key in
// the slice the algorithm under test reads.
S4Cipher WithKey(int offset, byte[] key)
{
    byte[] material = new byte[S4Cipher.KeyMaterialLength];
    key.CopyTo(material, offset);
    return new S4Cipher(material);
}

// ---- CAST-128 (opcode 1 -> index 1), key slice [16:16] ----
{
    var c = WithKey(16, Hex("0123456712345678234567893456789A"));
    byte[] pt = Hex("0123456789ABCDEF");
    byte[] want = Hex("238B4FE5847E44B2");
    Check("CAST-128 RFC2144 App.B 128-bit encrypt", c.Encrypt(1, pt).SequenceEqual(want));
    Check("CAST-128 RFC2144 App.B 128-bit decrypt", c.Decrypt(1, want).SequenceEqual(pt));

    var c2 = WithKey(16, Hex("101112131415161718191A1B1C1D1E1F"));
    byte[] pt2 = Hex("000102030405060708090A0B0C0D0E0F");
    byte[] want2 = Hex("92EA6BED9AD888FE62BD50BBBB1E02FC");
    Check("CAST-128 two-block fixture encrypt", c2.Encrypt(1, pt2).SequenceEqual(want2));
    Check("CAST-128 two-block fixture decrypt", c2.Decrypt(1, want2).SequenceEqual(pt2));

    // op1 is the real login opcode (1 % 14 == 1): same dispatch.
    Check("CAST-128 via opcode 1 == via opcode 15 (same index)", c.Encrypt(15, pt).SequenceEqual(want));
}

// ---- RC6-byte (opcode 16 -> index 2), key slice [32:60] ----
{
    (byte[] key, string pt, string ct)[] vectors =
    {
        (Enumerable.Range(0, 60).Select(i => (byte)i).ToArray(), "000102030405060708090A0B0C0D0E0F", "DF0E69BE81B41E285924C408DEF7ED0A"),
        (new byte[60], "00000000000000000000000000000000", "F3508F6BB701F5127FA007642970D2FE"),
        (Enumerable.Repeat((byte)0xFF, 60).ToArray(), "00112233445566778899AABBCCDDEEFF", "03AE0DE45783891BDD7477E4EACD9464"),
    };
    int i = 0;
    foreach (var (key, ptHex, ctHex) in vectors)
    {
        i++;
        var c = WithKey(32, key);
        byte[] pt = Hex(ptHex);
        byte[] want = Hex(ctHex);
        Check($"RC6-byte client-fixture #{i} encrypt", c.Encrypt(16, pt).SequenceEqual(want));
        Check($"RC6-byte client-fixture #{i} decrypt", c.Decrypt(16, want).SequenceEqual(pt));
    }

    // The byte-variant schedule reads only key bytes [0:32) of the
    // 60-byte slice; bytes [32:60) must not change the output.
    {
        byte[] k1 = Enumerable.Range(0, 60).Select(v => (byte)v).ToArray();
        byte[] k2 = (byte[])k1.Clone();
        for (int j = 32; j < 60; j++) k2[j] = (byte)(k2[j] ^ 0xFF);
        byte[] pt = Hex("000102030405060708090A0B0C0D0E0F");
        Check("RC6-byte key bytes 32..59 unused (client variant property)",
            WithKey(32, k1).Encrypt(16, pt).SequenceEqual(WithKey(32, k2).Encrypt(16, pt)));
    }
}

// ---- Twofish (opcode 3 -> index 3), key slice [92:32] ----
{
    (string key, string pt, string ct)[] vectors =
    {
        (new string('0', 64), new string('0', 32), "57FF739D4DC92C1BD7FC01700CC8216F"),
        (new string('0', 64), "57FF739D4DC92C1BD7FC01700CC8216F", "D43BB7556EA32E46F2A282B7D45B4E0D"),
        ("57FF739D4DC92C1BD7FC01700CC8216F" + new string('0', 32), "D43BB7556EA32E46F2A282B7D45B4E0D", "90AFE91BB288544F2C32DC239B2635E6"),
        ("0123456789ABCDEFFEDCBA987654321000112233445566778899AABBCCDDEEFF", new string('0', 32), "37527BE0052334B89F0CFCCAE87CFA20"),
    };
    int i = 0;
    foreach (var (keyHex, ptHex, ctHex) in vectors)
    {
        i++;
        var c = WithKey(92, Hex(keyHex));
        byte[] pt = Hex(ptHex);
        byte[] want = Hex(ctHex);
        Check($"Twofish published vector #{i} encrypt", c.Encrypt(3, pt).SequenceEqual(want));
        Check($"Twofish published vector #{i} decrypt", c.Decrypt(3, want).SequenceEqual(pt));
    }

    // op3 is a real index-3 opcode; op17 (17 % 14 == 3) dispatches the same.
    var c0 = WithKey(92, new byte[32]);
    Check("Twofish via opcode 3 == via opcode 17 (same index)",
        c0.Encrypt(3, new byte[16]).SequenceEqual(c0.Encrypt(17, new byte[16])));
}

// ---- Skipjack (opcode 5 -> index 5), key slice [140:10] ----
{
    (string key, string pt, string ct)[] vectors =
    {
        ("00998877665544332211", "33221100DDCCBBAA", "2587CAE27A12D300"),
        ("00000000000000000000", "0000000000000000", "AAAE8EDE6764143D"),
        ("00010203040506070809", "000102030405060708090A0B0C0D0E0F", "F62E83484FE301907C8F8223A978F60F"),
        ("FFFFFFFFFFFFFFFFFFFF", "0011223344556677", "D0C458A96225114A"),
        ("8C8D8E8F909192939495", "000102030405060708090A0B0C0D0E0F", "7945A367DC80E74A3A0508B2E79D4EBF"),
    };
    int i = 0;
    foreach (var (keyHex, ptHex, ctHex) in vectors)
    {
        i++;
        var c = WithKey(140, Hex(keyHex));
        byte[] pt = Hex(ptHex);
        byte[] want = Hex(ctHex);
        Check($"Skipjack NIST vector #{i} encrypt", c.Encrypt(5, pt).SequenceEqual(want));
        Check($"Skipjack NIST vector #{i} decrypt", c.Decrypt(5, want).SequenceEqual(pt));
    }
}

// ---- Blowfish (opcode 7 -> index 7), key slice [166:56] ----
{
    // Full 56-byte slice keys (see the header note): all-0x00 and
    // all-0xFF expand exactly like the 8-byte keys in Schneier's
    // published vectors.
    var c0 = WithKey(166, new byte[56]);
    byte[] pt0 = new byte[8];
    byte[] want0 = Hex("4EF997456198DD78");
    Check("Blowfish Schneier zero vector encrypt", c0.Encrypt(7, pt0).SequenceEqual(want0));
    Check("Blowfish Schneier zero vector decrypt", c0.Decrypt(7, want0).SequenceEqual(pt0));

    var cF = WithKey(166, Enumerable.Repeat((byte)0xFF, 56).ToArray());
    byte[] ptF = Enumerable.Repeat((byte)0xFF, 8).ToArray();
    byte[] wantF = Hex("51866FD5B85ECB8A");
    Check("Blowfish Schneier all-FF vector encrypt", cF.Encrypt(7, ptF).SequenceEqual(wantF));
    Check("Blowfish Schneier all-FF vector decrypt", cF.Decrypt(7, wantF).SequenceEqual(ptF));

    // A non-degenerate 56-byte key must change the output (guards
    // against the schedule silently ignoring part of the slice).
    byte[] k2 = Enumerable.Range(0, 56).Select(v => (byte)v).ToArray();
    Check("Blowfish 56-byte sequential key differs from zero key",
        !WithKey(166, k2).Encrypt(7, pt0).SequenceEqual(want0));
}

// ---- XOR word32 (opcode 10 -> index 10), key slice [254:8] ----
{
    // Client definition: k = LE32(key[4:8)); every 4-byte LE word
    // is XORed with k. Key bytes [0:4) are not used.
    // key = 00000000 FFFFFFFF -> k = 0xFFFFFFFF.
    var c = WithKey(254, Hex("00000000FFFFFFFF"));
    byte[] pt = Hex("00000000");
    byte[] want = Hex("FFFFFFFF");
    Check("XOR word32 hand-computed encrypt", c.Encrypt(10, pt).SequenceEqual(want));
    Check("XOR word32 hand-computed decrypt", c.Decrypt(10, want).SequenceEqual(pt));

    // pt word 0x78563412 (bytes 12 34 56 78) ^ 0xFFFFFFFF = 0x87A9CBED.
    Check("XOR word32 second word encrypt",
        c.Encrypt(10, Hex("12345678")).SequenceEqual(Hex("EDCBA987")));

    // Key bytes [0:4) must not affect the output.
    var c2 = WithKey(254, Hex("AABBCCDDFFFFFFFF"));
    Check("XOR word32 key bytes [0:4) unused",
        c2.Encrypt(10, pt).SequenceEqual(want));

    // Two-word key interpretation (alternating k0/k1) would give a
    // different second block; pin the single-word behaviour on a
    // two-block input: both blocks XOR with the same k.
    Check("XOR word32 same k on every block",
        c.Encrypt(10, Hex("0000000000000000")).SequenceEqual(Hex("FFFFFFFFFFFFFFFF")));

    // op10 is a real index-10 opcode; op24 (24 % 14 == 10) dispatches the same.
    Check("XOR via opcode 10 == via opcode 24 (same index)",
        c.Encrypt(10, pt).SequenceEqual(c.Encrypt(24, pt)));
}

// ---- 20 random round-trips per new algorithm ----
{
    var rng = new Random(20261120);
    for (int i = 0; i < 20; i++)
    {
        byte[] key = new byte[16];
        rng.NextBytes(key);
        int blocks = rng.Next(1, 9);
        byte[] pt = new byte[blocks * 8];
        rng.NextBytes(pt);
        var c = WithKey(16, key);
        byte[] ct = c.Encrypt(1, pt);
        Check($"CAST-128 round-trip #{i + 1} ({blocks} blocks)", c.Decrypt(1, ct).SequenceEqual(pt));
    }
    for (int i = 0; i < 20; i++)
    {
        byte[] key = new byte[60];
        rng.NextBytes(key);
        int blocks = rng.Next(1, 5);
        byte[] pt = new byte[blocks * 16];
        rng.NextBytes(pt);
        var c = WithKey(32, key);
        byte[] ct = c.Encrypt(16, pt);
        Check($"RC6-byte round-trip #{i + 1} ({blocks} blocks)", c.Decrypt(16, ct).SequenceEqual(pt));
    }
    for (int i = 0; i < 20; i++)
    {
        byte[] key = new byte[32];
        rng.NextBytes(key);
        int blocks = rng.Next(1, 5);
        byte[] pt = new byte[blocks * 16];
        rng.NextBytes(pt);
        var c = WithKey(92, key);
        byte[] ct = c.Encrypt(3, pt);
        Check($"Twofish round-trip #{i + 1} ({blocks} blocks)", c.Decrypt(3, ct).SequenceEqual(pt));
    }
    for (int i = 0; i < 20; i++)
    {
        byte[] key = new byte[10];
        rng.NextBytes(key);
        int blocks = rng.Next(1, 9);
        byte[] pt = new byte[blocks * 8];
        rng.NextBytes(pt);
        var c = WithKey(140, key);
        byte[] ct = c.Encrypt(5, pt);
        Check($"Skipjack round-trip #{i + 1} ({blocks} blocks)", c.Decrypt(5, ct).SequenceEqual(pt));
    }
    for (int i = 0; i < 20; i++)
    {
        byte[] key = new byte[56];
        rng.NextBytes(key);
        int blocks = rng.Next(1, 9);
        byte[] pt = new byte[blocks * 8];
        rng.NextBytes(pt);
        var c = WithKey(166, key);
        byte[] ct = c.Encrypt(7, pt);
        Check($"Blowfish round-trip #{i + 1} ({blocks} blocks)", c.Decrypt(7, ct).SequenceEqual(pt));
    }
    for (int i = 0; i < 20; i++)
    {
        byte[] key = new byte[8];
        rng.NextBytes(key);
        int blocks = rng.Next(1, 17);
        byte[] pt = new byte[blocks * 4];
        rng.NextBytes(pt);
        var c = WithKey(254, key);
        byte[] ct = c.Encrypt(10, pt);
        Check($"XOR round-trip #{i + 1} ({blocks} blocks)", c.Decrypt(10, ct).SequenceEqual(pt));
    }
}

// ---- Regression: pre-existing ciphers untouched ----
{
    var rng = new Random(7);
    byte[] material = new byte[S4Cipher.KeyMaterialLength];
    rng.NextBytes(material);
    var c = new S4Cipher(material);
    foreach (ushort op in new ushort[] { 0, 4, 12, 14, 28 })
    {
        int block = S4Cipher.AlgorithmIndex(op) switch { 0 => 8, 4 => 16, 12 => 16, _ => 8 };
        byte[] pt = new byte[block * 3];
        rng.NextBytes(pt);
        byte[] ct = c.Encrypt(op, pt);
        Check($"regression op{op} (index {S4Cipher.AlgorithmIndex(op)}) round-trip", c.Decrypt(op, ct).SequenceEqual(pt));
    }
    // Plaintext passthrough indices 9/11/13 and non-aligned bodies.
    byte[] plain = { 1, 2, 3, 4, 5 };
    Check("regression index 9 passthrough", c.Decrypt(9, plain).SequenceEqual(plain));
    Check("regression index 11 passthrough", c.Decrypt(11, plain).SequenceEqual(plain));
    Check("regression index 13 passthrough", c.Decrypt(13, plain).SequenceEqual(plain));
    byte[] odd = { 9, 8, 7, 6, 5, 4, 3 };
    Check("regression non-aligned CAST-128 passthrough", c.Decrypt(1, odd).SequenceEqual(odd));
    Check("regression non-aligned RC6-byte passthrough", c.Decrypt(16, odd).SequenceEqual(odd));
    Check("regression non-aligned Twofish passthrough", c.Decrypt(3, odd).SequenceEqual(odd));
    Check("regression non-aligned Skipjack passthrough", c.Decrypt(5, odd).SequenceEqual(odd));
    Check("regression non-aligned Blowfish passthrough", c.Decrypt(7, odd).SequenceEqual(odd));
    Check("regression non-aligned XOR passthrough", c.Decrypt(10, new byte[] { 1, 2, 3 }).SequenceEqual(new byte[] { 1, 2, 3 }));
    Check("regression empty body", c.Decrypt(1, Array.Empty<byte>()).Length == 0 && c.Encrypt(16, Array.Empty<byte>()).Length == 0);
}

Console.WriteLine(failures == 0 ? "CIPHER SELFTEST PASS" : $"CIPHER SELFTEST FAIL: {failures}");
return failures == 0 ? 0 : 1;
