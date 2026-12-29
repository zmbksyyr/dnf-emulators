using System.CodeDom.Compiler;
using System.Runtime.CompilerServices;

namespace System.Text.RegularExpressions.Generated;

[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
internal sealed class _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__ChannelLine_2 : Regex
{
	private sealed class RunnerFactory : RegexRunnerFactory
	{
		private sealed class Runner : RegexRunner
		{
			protected override void Scan(ReadOnlySpan<char> inputSpan)
			{
				if (TryFindNextPossibleStartingPosition(inputSpan) && !TryMatchAtCurrentPosition(inputSpan))
				{
					runtextpos = inputSpan.Length;
				}
			}

			private bool TryFindNextPossibleStartingPosition(ReadOnlySpan<char> inputSpan)
			{
				int num = runtextpos;
				if (num <= inputSpan.Length - 12 && num == 0)
				{
					return true;
				}
				runtextpos = inputSpan.Length;
				return false;
			}

			private bool TryMatchAtCurrentPosition(ReadOnlySpan<char> inputSpan)
			{
				int num = runtextpos;
				int start = num;
				int num2 = 0;
				int num3 = 0;
				int num4 = 0;
				int num5 = 0;
				int num6 = 0;
				int num7 = 0;
				ReadOnlySpan<char> span = inputSpan.Slice(num);
				if (num != 0)
				{
					UncaptureUntil(0);
					return false;
				}
				int i;
				for (i = 0; (uint)i < (uint)span.Length && char.IsWhiteSpace(span[i]); i++)
				{
				}
				span = span.Slice(i);
				num += i;
				num2 = num;
				int j;
				for (j = 0; (uint)j < (uint)span.Length && char.IsDigit(span[j]); j++)
				{
				}
				if (j == 0)
				{
					UncaptureUntil(0);
					return false;
				}
				span = span.Slice(j);
				num += j;
				Capture(1, num2, num);
				int k;
				for (k = 0; (uint)k < (uint)span.Length && char.IsWhiteSpace(span[k]); k++)
				{
				}
				if (k == 0)
				{
					UncaptureUntil(0);
					return false;
				}
				span = span.Slice(k);
				num += k;
				if (span.IsEmpty || span[0] != '`')
				{
					UncaptureUntil(0);
					return false;
				}
				int num8 = span.Slice(1).IndexOf('`');
				if (num8 < 0)
				{
					num8 = span.Length - 1;
				}
				span = span.Slice(num8);
				num += num8;
				if ((uint)span.Length < 2u || span[1] != '`')
				{
					UncaptureUntil(0);
					return false;
				}
				num += 2;
				span = inputSpan.Slice(num);
				int l;
				for (l = 0; (uint)l < (uint)span.Length && char.IsWhiteSpace(span[l]); l++)
				{
				}
				if (l == 0)
				{
					UncaptureUntil(0);
					return false;
				}
				span = span.Slice(l);
				num += l;
				num3 = num;
				int m;
				for (m = 0; (uint)m < (uint)span.Length && char.IsDigit(span[m]); m++)
				{
				}
				if (m == 0)
				{
					UncaptureUntil(0);
					return false;
				}
				span = span.Slice(m);
				num += m;
				Capture(2, num3, num);
				int n;
				for (n = 0; (uint)n < (uint)span.Length && char.IsWhiteSpace(span[n]); n++)
				{
				}
				if (n == 0)
				{
					UncaptureUntil(0);
					return false;
				}
				span = span.Slice(n);
				num += n;
				if (span.IsEmpty || span[0] != '`')
				{
					UncaptureUntil(0);
					return false;
				}
				num++;
				span = inputSpan.Slice(num);
				num4 = num;
				if (span.IsEmpty || span[0] != '[')
				{
					UncaptureUntil(0);
					return false;
				}
				num++;
				span = inputSpan.Slice(num);
				num6 = num;
				int num9 = span.IndexOf('`');
				if (num9 < 0)
				{
					num9 = span.Length;
				}
				if (num9 == 0)
				{
					UncaptureUntil(0);
					return false;
				}
				span = span.Slice(num9);
				num += num9;
				num7 = num;
				num6++;
				while (true)
				{
					num5 = Crawlpos();
					if (!span.IsEmpty && span[0] == ']')
					{
						num++;
						span = inputSpan.Slice(num);
						Capture(3, num4, num);
						if (!span.IsEmpty && span[0] == '`')
						{
							int num10 = num;
							if ((uint)span.Length >= 2u && char.IsWhiteSpace(span[1]))
							{
								num += 2;
								span = inputSpan.Slice(num);
								break;
							}
							num = num10;
							span = inputSpan.Slice(num);
							if (2 >= span.Length && (1 >= span.Length || span[1] == '\n'))
							{
								num++;
								span = inputSpan.Slice(num);
								break;
							}
						}
					}
					UncaptureUntil(num5);
					if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
					{
						CheckTimeout();
					}
					if (num6 >= num7 || (num7 = inputSpan.Slice(num6, num7 - num6).LastIndexOf(']')) < 0)
					{
						UncaptureUntil(0);
						return false;
					}
					num7 += num6;
					num = num7;
					span = inputSpan.Slice(num);
				}
				runtextpos = num;
				Capture(0, start, num);
				return true;
				[MethodImpl(MethodImplOptions.AggressiveInlining)]
				void UncaptureUntil(int capturePosition)
				{
					while (Crawlpos() > capturePosition)
					{
						Uncapture();
					}
				}
			}
		}

		protected override RegexRunner CreateInstance()
		{
			return new Runner();
		}
	}

	internal static readonly _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__ChannelLine_2 Instance = new _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__ChannelLine_2();

	private _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__ChannelLine_2()
	{
		pattern = "^\\s*(\\d+)\\s+`[^`]*`\\s+(\\d+)\\s+`(\\[[^`]+\\])`(?:\\s|$)";
		roptions = RegexOptions.None;
		Regex.ValidateMatchTimeout(_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout);
		internalMatchTimeout = _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout;
		factory = new RunnerFactory();
		capsize = 4;
	}
}
