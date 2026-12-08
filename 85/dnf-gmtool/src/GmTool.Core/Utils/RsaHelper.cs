using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace GmTool.Core.Utils
{
    /// <summary>
    /// Pure .NET 3.5 PEM parser + PKCS#1 v1.5 public/private DNF login token generator.
    /// Includes a minimal BigInteger ModPow for PKCS#1 private-key raw encryption on .NET 3.5.
    /// </summary>
    public static class RsaHelper
    {
        public static string EncryptTokenWithPublicKey(int uid, string publicKeyPem)
        {
            string hex = string.Format(
                "{0:x8}010101010101010101010101010101010101010101010101010101010101010155914510010403030101",
                uid);
            // Match login.py: struct.pack('H', int(data[i:i+2], 16)) -> 2-byte little-endian per byte (84 bytes)
            byte[] payload = new byte[hex.Length];
            for (int i = 0; i < hex.Length / 2; i++)
            {
                byte b = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                payload[i * 2] = b;
                payload[i * 2 + 1] = 0;
            }

            RSAParameters rsaParams = ParsePublicKeyPem(publicKeyPem);
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.ImportParameters(rsaParams);
                byte[] encrypted = rsa.Encrypt(payload, false);
                return Convert.ToBase64String(encrypted);
            }
        }

        public static string EncryptTokenWithPrivateKey(int uid, string privateKeyPem)
        {
            string hex = string.Format(
                "{0:x8}010101010101010101010101010101010101010101010101010101010101010155914510010403030101",
                uid);
            byte[] payload = StringHelper.FromHex(hex);
            RSAParameters rsaParams = ParsePrivateKeyPem(privateKeyPem);
            int k = rsaParams.Modulus.Length;
            if (payload.Length > k - 11)
            {
                throw new InvalidOperationException("私钥长度不足，无法生成登录 token");
            }

            byte[] padded = new byte[k];
            padded[0] = 0x00;
            padded[1] = 0x01;
            int ffLen = k - payload.Length - 3;
            for (int i = 0; i < ffLen; i++) padded[2 + i] = 0xFF;
            padded[2 + ffLen] = 0x00;
            Buffer.BlockCopy(payload, 0, padded, 3 + ffLen, payload.Length);

            BigUInt m = BigUInt.FromBigEndian(padded);
            BigUInt d = BigUInt.FromBigEndian(rsaParams.D);
            BigUInt n = BigUInt.FromBigEndian(rsaParams.Modulus);
            BigUInt c = BigUInt.ModPow(m, d, n);
            byte[] encrypted = c.ToBigEndianFixed(k);
            return Convert.ToBase64String(encrypted);
        }

        public static RSAParameters ParsePublicKeyPem(string pem)
        {
            byte[] der = DecodePemBlock(pem, "PUBLIC KEY");
            using (var ms = new MemoryStream(der))
            using (var br = new BinaryReader(ms))
            {
                ExpectTag(br, 0x30); // SEQUENCE
                ReadDerLength(br);

                // AlgorithmIdentifier SEQUENCE (skip)
                ExpectTag(br, 0x30);
                int algLen = ReadDerLength(br);
                br.ReadBytes(algLen);

                // BIT STRING
                ExpectTag(br, 0x03);
                int bitLen = ReadDerLength(br);
                byte unusedBits = br.ReadByte();
                byte[] inner = br.ReadBytes(bitLen - 1);

                using (var ms2 = new MemoryStream(inner))
                using (var br2 = new BinaryReader(ms2))
                {
                    ExpectTag(br2, 0x30);
                    ReadDerLength(br2);
                    byte[] modulus = ReadDerInteger(br2);
                    byte[] exponent = ReadDerInteger(br2);
                    return new RSAParameters
                    {
                        Modulus = TrimLeadingZeros(modulus),
                        Exponent = TrimLeadingZeros(exponent)
                    };
                }
            }
        }

        public static RSAParameters ParsePrivateKeyPem(string pem)
        {
            byte[] der = DecodePemBlock(pem, "RSA PRIVATE KEY");
            using (var ms = new MemoryStream(der))
            using (var br = new BinaryReader(ms))
            {
                ExpectTag(br, 0x30);
                ReadDerLength(br);
                ReadDerInteger(br); // version
                byte[] n = TrimLeadingZeros(ReadDerInteger(br));
                byte[] e = TrimLeadingZeros(ReadDerInteger(br));
                byte[] d = TrimLeadingZeros(ReadDerInteger(br));
                byte[] p = TrimLeadingZeros(ReadDerInteger(br));
                byte[] q = TrimLeadingZeros(ReadDerInteger(br));
                byte[] dp = TrimLeadingZeros(ReadDerInteger(br));
                byte[] dq = TrimLeadingZeros(ReadDerInteger(br));
                byte[] iq = TrimLeadingZeros(ReadDerInteger(br));

                int half = n.Length / 2;
                return new RSAParameters
                {
                    Modulus = n,
                    Exponent = e,
                    D = PadLeft(d, n.Length),
                    P = PadLeft(p, half),
                    Q = PadLeft(q, half),
                    DP = PadLeft(dp, half),
                    DQ = PadLeft(dq, half),
                    InverseQ = PadLeft(iq, half)
                };
            }
        }

        private static byte[] DecodePemBlock(string pem, string label)
        {
            if (string.IsNullOrEmpty(pem)) throw new InvalidDataException("PEM 密钥为空");
            string header = "-----BEGIN " + label + "-----";
            string footer = "-----END " + label + "-----";
            int s = pem.IndexOf(header, StringComparison.Ordinal);
            if (s < 0) throw new InvalidDataException("缺少 PEM 头: " + header);
            s += header.Length;
            int e = pem.IndexOf(footer, s, StringComparison.Ordinal);
            if (e < 0) throw new InvalidDataException("缺少 PEM 尾: " + footer);
            string b64 = pem.Substring(s, e - s).Replace("\r", "").Replace("\n", "").Replace(" ", "").Trim();
            return Convert.FromBase64String(b64);
        }

        private static void ExpectTag(BinaryReader br, byte expected)
        {
            byte tag = br.ReadByte();
            if (tag != expected) throw new InvalidDataException(string.Format("ASN.1 tag 0x{0:X2} != 0x{1:X2}", tag, expected));
        }

        private static int ReadDerLength(BinaryReader br)
        {
            int b = br.ReadByte();
            if ((b & 0x80) == 0) return b;
            int count = b & 0x7F;
            int len = 0;
            for (int i = 0; i < count; i++)
            {
                len = (len << 8) | br.ReadByte();
            }
            return len;
        }

        private static byte[] ReadDerInteger(BinaryReader br)
        {
            ExpectTag(br, 0x02);
            int len = ReadDerLength(br);
            return br.ReadBytes(len);
        }

        private static byte[] TrimLeadingZeros(byte[] bytes)
        {
            int idx = 0;
            while (idx < bytes.Length - 1 && bytes[idx] == 0) idx++;
            if (idx == 0) return bytes;
            byte[] res = new byte[bytes.Length - idx];
            Buffer.BlockCopy(bytes, idx, res, 0, res.Length);
            return res;
        }

        private static byte[] PadLeft(byte[] bytes, int targetLen)
        {
            if (bytes.Length == targetLen) return bytes;
            if (bytes.Length > targetLen) return TrimLeadingZeros(bytes);
            byte[] res = new byte[targetLen];
            Buffer.BlockCopy(bytes, 0, res, targetLen - bytes.Length, bytes.Length);
            return res;
        }

        /// <summary>
        /// Minimal unsigned big-integer (base 2^32, little-endian limbs) for RSA ModPow on .NET 3.5.
        /// </summary>
        private sealed class BigUInt
        {
            private readonly uint[] _limbs; // length >= 1, normalized

            private BigUInt(uint[] limbs)
            {
                int n = limbs.Length;
                while (n > 1 && limbs[n - 1] == 0) n--;
                if (n == limbs.Length) _limbs = limbs;
                else
                {
                    _limbs = new uint[n];
                    Array.Copy(limbs, _limbs, n);
                }
            }

            public static readonly BigUInt One = new BigUInt(new uint[] { 1 });

            public static BigUInt FromBigEndian(byte[] be)
            {
                if (be == null || be.Length == 0) return new BigUInt(new uint[] { 0 });
                int limbCount = (be.Length + 3) / 4;
                uint[] limbs = new uint[limbCount];
                for (int i = 0; i < be.Length; i++)
                {
                    int rev = be.Length - 1 - i;
                    limbs[rev >> 2] |= (uint)be[i] << ((rev & 3) * 8);
                }
                return new BigUInt(limbs);
            }

            public byte[] ToBigEndianFixed(int byteLen)
            {
                byte[] res = new byte[byteLen];
                for (int i = 0; i < byteLen; i++)
                {
                    int rev = byteLen - 1 - i;
                    int limbIdx = rev >> 2;
                    uint limb = limbIdx < _limbs.Length ? _limbs[limbIdx] : 0;
                    res[i] = (byte)((limb >> ((rev & 3) * 8)) & 0xFF);
                }
                return res;
            }

            public static BigUInt ModPow(BigUInt value, BigUInt exp, BigUInt mod)
            {
                BigUInt result = One;
                BigUInt baseVal = Mod(value, mod);
                int totalBits = exp.BitLength();
                for (int i = 0; i < totalBits; i++)
                {
                    if (exp.GetBit(i))
                    {
                        result = Mod(Multiply(result, baseVal), mod);
                    }
                    baseVal = Mod(Multiply(baseVal, baseVal), mod);
                }
                return result;
            }

            private int BitLength()
            {
                uint top = _limbs[_limbs.Length - 1];
                int bits = (_limbs.Length - 1) * 32;
                while (top != 0)
                {
                    bits++;
                    top >>= 1;
                }
                return bits;
            }

            private bool GetBit(int bitIndex)
            {
                int limbIdx = bitIndex >> 5;
                if (limbIdx >= _limbs.Length) return false;
                return ((_limbs[limbIdx] >> (bitIndex & 31)) & 1) != 0;
            }

            private static BigUInt Multiply(BigUInt a, BigUInt b)
            {
                uint[] res = new uint[a._limbs.Length + b._limbs.Length];
                for (int i = 0; i < a._limbs.Length; i++)
                {
                    ulong carry = 0;
                    ulong ai = a._limbs[i];
                    for (int j = 0; j < b._limbs.Length; j++)
                    {
                        ulong prod = ai * b._limbs[j] + res[i + j] + carry;
                        res[i + j] = (uint)prod;
                        carry = prod >> 32;
                    }
                    res[i + b._limbs.Length] += (uint)carry;
                }
                return new BigUInt(res);
            }

            private static int Compare(BigUInt a, BigUInt b)
            {
                if (a._limbs.Length != b._limbs.Length)
                    return a._limbs.Length < b._limbs.Length ? -1 : 1;
                for (int i = a._limbs.Length - 1; i >= 0; i--)
                {
                    if (a._limbs[i] != b._limbs[i])
                        return a._limbs[i] < b._limbs[i] ? -1 : 1;
                }
                return 0;
            }

            private static BigUInt Subtract(BigUInt a, BigUInt b)
            {
                uint[] res = new uint[a._limbs.Length];
                long borrow = 0;
                for (int i = 0; i < a._limbs.Length; i++)
                {
                    long av = a._limbs[i];
                    long bv = i < b._limbs.Length ? b._limbs[i] : 0;
                    long diff = av - bv - borrow;
                    if (diff < 0)
                    {
                        diff += 0x100000000L;
                        borrow = 1;
                    }
                    else
                    {
                        borrow = 0;
                    }
                    res[i] = (uint)diff;
                }
                return new BigUInt(res);
            }

            private static BigUInt ShiftLeftOneAndSetBit(BigUInt a, bool bit)
            {
                int n = a._limbs.Length;
                uint[] res = new uint[n + 1];
                uint carry = bit ? 1u : 0u;
                for (int i = 0; i < n; i++)
                {
                    uint v = a._limbs[i];
                    res[i] = (v << 1) | carry;
                    carry = v >> 31;
                }
                res[n] = carry;
                return new BigUInt(res);
            }

            private static BigUInt Mod(BigUInt a, BigUInt m)
            {
                if (Compare(a, m) < 0) return a;
                BigUInt rem = new BigUInt(new uint[] { 0 });
                int bits = a.BitLength();
                for (int i = bits - 1; i >= 0; i--)
                {
                    rem = ShiftLeftOneAndSetBit(rem, a.GetBit(i));
                    if (Compare(rem, m) >= 0)
                    {
                        rem = Subtract(rem, m);
                    }
                }
                return rem;
            }
        }
    }
}
