using System;
using System.Text;

namespace DNF115CN.Protocol.Channel;

public static class ChannelScriptText
{
	private static readonly Encoding WireEncoding = CodePagesEncodingProvider.Instance.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

	public static byte[] Encode(string text)
	{
		return WireEncoding.GetBytes(text);
	}

	public static string Decode(ReadOnlySpan<byte> bytes)
	{
		return WireEncoding.GetString(bytes);
	}
}
