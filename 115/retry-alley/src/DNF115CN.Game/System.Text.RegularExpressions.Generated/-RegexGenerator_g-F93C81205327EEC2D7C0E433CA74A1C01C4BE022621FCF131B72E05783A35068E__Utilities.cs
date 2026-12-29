using System.Buffers;
using System.CodeDom.Compiler;
using System.Runtime.CompilerServices;

namespace System.Text.RegularExpressions.Generated;

[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
internal static class _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities
{
	internal static readonly TimeSpan s_defaultTimeout = ((AppContext.GetData("REGEX_DEFAULT_MATCH_TIMEOUT") is TimeSpan timeSpan) ? timeSpan : Regex.InfiniteMatchTimeout);

	internal static readonly bool s_hasTimeout = s_defaultTimeout != Regex.InfiniteMatchTimeout;

	internal static readonly SearchValues<char> s_asciiWordChars = SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz".AsSpan());

	internal static readonly SearchValues<char> s_ascii_FFFFFFFFDF7E008CFEFFFFFFFFFFFFFF = SearchValues.Create("\0\u0001\u0002\u0003\u0004\u0005\u0006\a\b\t\n\v\f\r\u000e\u000f\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001a\u001b\u001c\u001d\u001e\u001f !\"#$&')*+,-.:;?ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~\u007f".AsSpan());

	internal static readonly SearchValues<string> s_indexOfAnyStrings_OrdinalIgnoreCase_991E2D4788927E8D4386E8123634E8E03D074997D42A5CEB17E5A4C72AAAF5B2;

	internal static readonly SearchValues<string> s_indexOfAnyStrings_OrdinalIgnoreCase_9CA5FAE88575040E124DA441B9102E3B8B0EC1BBE9FE5CFB84CD142F054B1A0D;

	internal static readonly SearchValues<string> s_indexOfString_mail_OrdinalIgnoreCase;

	internal static readonly SearchValues<char> s_nonAscii_E6A812006023DEAC09D744B08997B90EE4708F05E2C24B0E6CC61DD6572AB763;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	internal static int IndexOfNonAsciiOrAny_168CAD7EB51BD101D2D624E411365054C647EACA8318D72006F27588E42C0F20(this ReadOnlySpan<char> span)
	{
		int num = span.IndexOfAnyExcept(s_ascii_FFFFFFFFDF7E008CFEFFFFFFFFFFFFFF);
		if ((uint)num < (uint)span.Length)
		{
			if (char.IsAscii(span[num]))
			{
				return num;
			}
			do
			{
				char c;
				if (((c = span[num]) < '\u0080') ? ((byte)("\0\0脠珿\u0001\0\0\0"[(int)c >> 4] & (1 << (c & 0xF))) != 0) : RegexRunner.CharInClass(c, "\0\f\u0002%&()/0<?@A第笭\t\t"))
				{
					return num;
				}
				num++;
			}
			while ((uint)num < (uint)span.Length);
		}
		return -1;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	internal static void StackPush(ref int[] stack, ref int pos, int arg0, int arg1)
	{
		int[] array = stack;
		int num = pos;
		if ((uint)(num + 1) < (uint)array.Length)
		{
			array[num] = arg0;
			array[num + 1] = arg1;
			pos += 2;
		}
		else
		{
			WithResize(ref stack, ref pos, arg0, arg1);
		}
		[MethodImpl(MethodImplOptions.NoInlining)]
		static void WithResize(ref int[] reference, ref int reference2, int arg2, int arg3)
		{
			Array.Resize(ref reference, (reference2 + 1) * 2);
			StackPush(ref reference, ref reference2, arg2, arg3);
		}
	}

	static _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities()
	{
		InlineArray3<string> buffer = default(InlineArray3<string>);
		buffer[0] = "event";
		buffer[1] = "name";
		buffer[2] = "title";
		s_indexOfAnyStrings_OrdinalIgnoreCase_991E2D4788927E8D4386E8123634E8E03D074997D42A5CEB17E5A4C72AAAF5B2 = SearchValues.Create(buffer, StringComparison.OrdinalIgnoreCase);
		InlineArray2<string> buffer2 = default(InlineArray2<string>);
		buffer2[0] = "title";
		buffer2[1] = "name";
		s_indexOfAnyStrings_OrdinalIgnoreCase_9CA5FAE88575040E124DA441B9102E3B8B0EC1BBE9FE5CFB84CD142F054B1A0D = SearchValues.Create(buffer2, StringComparison.OrdinalIgnoreCase);
		s_indexOfString_mail_OrdinalIgnoreCase = SearchValues.Create(new ReadOnlySpan<string>("mail"), StringComparison.OrdinalIgnoreCase);
		s_nonAscii_E6A812006023DEAC09D744B08997B90EE4708F05E2C24B0E6CC61DD6572AB763 = SearchValues.Create("\")>]”》」】）".AsSpan());
	}
}
