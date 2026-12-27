using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;

namespace DNF115CN.Pvf;

public sealed class PvfStringPool : IDisposable
{
	private readonly PvfPoolBuffer _ansi;

	private readonly PvfPoolBuffer _unicode;

	public int AnsiLength => _ansi.Length;

	public int UnicodeLength => _unicode.Length;

	/// <summary>Returns an independent copy for experimental archive rebuilding.</summary>
	public byte[] CopyAnsiBytes() => _ansi.Span.ToArray();

	/// <summary>Returns an independent copy for experimental archive rebuilding.</summary>
	public byte[] CopyUnicodeBytes() => _unicode.Span.ToArray();

	public PvfStringPool(byte[] ansi, byte[] unicode)
		: this(PvfPoolBuffer.FromArray(ansi), PvfPoolBuffer.FromArray(unicode))
	{
	}

	internal PvfStringPool(PvfPoolBuffer ansi, PvfPoolBuffer unicode)
	{
		_ansi = ansi ?? PvfPoolBuffer.Empty;
		_unicode = unicode ?? PvfPoolBuffer.Empty;
	}

	public string Resolve(int encodedOffset)
	{
		if (encodedOffset < 0)
		{
			return string.Empty;
		}
		if ((encodedOffset & 1) != 1)
		{
			return ReadAnsi(_ansi.Span, encodedOffset >> 1);
		}
		return ReadUnicode(_unicode.Span, (encodedOffset >> 1) * 2);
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
			return TryCopyAnsi(_ansi.Span, encodedOffset >> 1, destination, out length);
		}
		return TryCopyUnicode(_unicode.Span, (encodedOffset >> 1) * 2, destination, out length);
	}

	private static bool TryCopyAnsi(ReadOnlySpan<byte> pool, int start, Span<char> destination, out int length)
	{
		length = 0;
		if (start < 0 || start >= pool.Length)
		{
			return true;
		}
		ReadOnlySpan<byte> readOnlySpan = pool.Slice(start);
		int num = readOnlySpan.IndexOf((byte)0);
		if (num < 0)
		{
			return true;
		}
		readOnlySpan = readOnlySpan.Slice(0, num);
		if (readOnlySpan.IsEmpty)
		{
			return true;
		}
		if (readOnlySpan.Length > destination.Length)
		{
			return false;
		}
		int bytesRead;
		int charsWritten;
		switch (Utf8.ToUtf16(readOnlySpan, destination, out bytesRead, out charsWritten, replaceInvalidSequences: false))
		{
		case OperationStatus.Done:
			length = charsWritten;
			return true;
		case OperationStatus.DestinationTooSmall:
			return false;
		default:
			length = Encoding.Latin1.GetChars(readOnlySpan, destination);
			return true;
		}
	}

	private static bool TryCopyUnicode(ReadOnlySpan<byte> pool, int start, Span<char> destination, out int length)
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
		MemoryMarshal.Cast<byte, char>(pool.Slice(start, num * 2)).CopyTo(destination);
		length = num;
		return true;
	}

	private static string ReadAnsi(ReadOnlySpan<byte> pool, int start)
	{
		if (start < 0 || start >= pool.Length)
		{
			return string.Empty;
		}
		ReadOnlySpan<byte> readOnlySpan = pool.Slice(start);
		int num = readOnlySpan.IndexOf((byte)0);
		if (num < 0)
		{
			return string.Empty;
		}
		readOnlySpan = readOnlySpan.Slice(0, num);
		if (readOnlySpan.IsEmpty)
		{
			return string.Empty;
		}
		try
		{
			return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(readOnlySpan);
		}
		catch (DecoderFallbackException)
		{
			return Encoding.Latin1.GetString(readOnlySpan);
		}
	}

	private static string ReadUnicode(ReadOnlySpan<byte> pool, int start)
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
			return Encoding.Unicode.GetString(pool.Slice(start, i - start));
		}
		return string.Empty;
	}

	public void Dispose()
	{
		_ansi.Dispose();
		_unicode.Dispose();
	}
}
