using System;
using System.Text;

namespace DNF115CN.Protocol;

public static class Hex
{
	public static string Of(ReadOnlySpan<byte> data)
	{
		return Convert.ToHexString(data);
	}

	public static string Dump(ReadOnlySpan<byte> data, int maxBytes = 4096)
	{
		ReadOnlySpan<byte> readOnlySpan = ((data.Length <= maxBytes) ? data : data.Slice(0, maxBytes));
		StringBuilder stringBuilder = new StringBuilder();
		for (int i = 0; i < readOnlySpan.Length; i += 16)
		{
			ReadOnlySpan<byte> readOnlySpan2 = readOnlySpan.Slice(i, Math.Min(16, readOnlySpan.Length - i));
			stringBuilder.Append(i.ToString("X6")).Append("  ");
			for (int j = 0; j < 16; j++)
			{
				if (j < readOnlySpan2.Length)
				{
					stringBuilder.Append(readOnlySpan2[j].ToString("X2")).Append(' ');
				}
				else
				{
					stringBuilder.Append("   ");
				}
				if (j == 7)
				{
					stringBuilder.Append(' ');
				}
			}
			stringBuilder.Append(" |");
			ReadOnlySpan<byte> readOnlySpan3 = readOnlySpan2;
			for (int k = 0; k < readOnlySpan3.Length; k++)
			{
				byte b = readOnlySpan3[k];
				stringBuilder.Append((char)((b >= 32 && b < 127) ? b : 46));
			}
			stringBuilder.Append('|').AppendLine();
		}
		if (data.Length > readOnlySpan.Length)
		{
			stringBuilder.Append("... (+").Append(data.Length - readOnlySpan.Length).AppendLine(" bytes)");
		}
		return stringBuilder.ToString();
	}

	public static byte[] Parse(string text)
	{
		StringBuilder stringBuilder = new StringBuilder(text.Length);
		foreach (char c in text)
		{
			if (Uri.IsHexDigit(c))
			{
				stringBuilder.Append(c);
			}
		}
		return Convert.FromHexString(stringBuilder.ToString());
	}
}
