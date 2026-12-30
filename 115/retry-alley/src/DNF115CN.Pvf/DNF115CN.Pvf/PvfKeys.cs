using System;
using System.Security.Cryptography;

namespace DNF115CN.Pvf;

public static class PvfKeys
{
	public const string Aes256KeyHex = "2baf484f5ac39c33b924124591d142a77995426521929a6b243d5014518abe86";

	public const string Aes256KeySha256 = "ed7ef05fe114a88cd6402a85e3fa4a87033a460285edf752a99749a5b143a342";

	public const int Aes256KeyLength = 32;

	private static readonly byte[] Key = LoadVerifiedKey();

	public static byte[] Aes256Key => (byte[])Key.Clone();

	private static byte[] LoadVerifiedKey()
	{
		byte[] array = Convert.FromHexString("2baf484f5ac39c33b924124591d142a77995426521929a6b243d5014518abe86");
		if (array.Length != 32)
		{
			throw new InvalidOperationException($"PVF 密钥必须是 {32} 字节，实际 {array.Length}。");
		}
		string text = Convert.ToHexString(SHA256.HashData(array));
		if (!string.Equals(text, "ed7ef05fe114a88cd6402a85e3fa4a87033a460285edf752a99749a5b143a342", StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidOperationException($"PVF 密钥 SHA-256 不符：期望 {"ed7ef05fe114a88cd6402a85e3fa4a87033a460285edf752a99749a5b143a342"}，实际 {text.ToLowerInvariant()}。");
		}
		return array;
	}
}
