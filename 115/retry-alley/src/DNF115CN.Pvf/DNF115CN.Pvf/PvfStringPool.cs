using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;

namespace DNF115CN.Pvf;

public sealed class PvfStringPool
{
	private readonly byte[] _ansi;

	private readonly byte[] _unicode;

	public int AnsiLength => _ansi.Length;

	public int UnicodeLength => _unicode.Length;

	public PvfStringPool(byte[] ansi, byte[] unicode)
	{
		_ansi = ansi ?? Array.Empty<byte>();
		_unicode = unicode ?? Array.Empty<byte>();
	}

	public string Resolve(int encodedOffset)
	{
		if (encodedOffset < 0)
		{
			return string.Empty;
		}
		if ((encodedOffset & 1) != 1)
		{
			return ReadAnsi(_ansi, encodedOffset >> 1);
		}
		return ReadUnicode(_unicode, (encodedOffset >> 1) * 2);
	}

	public bool TryCopyChars(int encodedOffset, Span<char> destination, out int length)
	{
		length = 0;
		if (encodedOffset < 0)
		{
			return true;
		}
		if ((encodedOffset & 1) != 1)
		{
			return TryCopyAnsi(_ansi, encodedOffset >> 1, destination, out length);
		}
		return TryCopyUnicode(_unicode, (encodedOffset >> 1) * 2, destination, out length);
	}

	private static bool TryCopyAnsi(byte[] pool, int start, Span<char> destination, out int length)
	{
		length = 0;
		if (start < 0 || start >= pool.Length)
		{
			return true;
		}
		int num = Array.IndexOf(pool, (byte)0, start);
		if (num < 0)
		{
			return true;
		}
		Span<byte> span = pool.AsSpan(start, num - start);
		if (span.IsEmpty)
		{
			return true;
		}
		if (span.Length > destination.Length)
		{
			return false;
		}
		int bytesRead;
		int charsWritten;
		switch (Utf8.ToUtf16(span, destination, out bytesRead, out charsWritten, replaceInvalidSequences: false))
		{
		case OperationStatus.Done:
			length = charsWritten;
			return true;
		case OperationStatus.DestinationTooSmall:
			return false;
		default:
			length = Encoding.Latin1.GetChars(span, destination);
			return true;
		}
	}

	private static bool TryCopyUnicode(byte[] pool, int start, Span<char> destination, out int length)
	{
		length = 0;
		if (start < 0 || start >= pool.Length)
		{
			return true;
		}
		int i;
		for (i = start; i + 1 < pool.Length && (pool[i] != 0 || pool[i + 1] != 0); i += 2)
		{
		}
		if (i <= start)
		{
			return true;
		}
		int num = (i - start) / 2;
		if (num > destination.Length)
		{
			return false;
		}
		MemoryMarshal.Cast<byte, char>(pool.AsSpan(start, num * 2)).CopyTo(destination);
		length = num;
		return true;
	}

	private static string ReadAnsi(byte[] pool, int start)
	{
		if (start < 0 || start >= pool.Length)
		{
			return string.Empty;
		}
		int num = Array.IndexOf(pool, (byte)0, start);
		if (num < 0)
		{
			return string.Empty;
		}
		Span<byte> span = pool.AsSpan(start, num - start);
		if (span.IsEmpty)
		{
			return string.Empty;
		}
		try
		{
			return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(span);
		}
		catch (DecoderFallbackException)
		{
			return Encoding.Latin1.GetString(span);
		}
	}

	private static string ReadUnicode(byte[] pool, int start)
	{
		if (start < 0 || start >= pool.Length)
		{
			return string.Empty;
		}
		int i;
		for (i = start; i + 1 < pool.Length && (pool[i] != 0 || pool[i + 1] != 0); i += 2)
		{
		}
		if (i > start)
		{
			return Encoding.Unicode.GetString(pool.AsSpan(start, i - start));
		}
		return string.Empty;
	}
}
