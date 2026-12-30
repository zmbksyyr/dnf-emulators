using System.CodeDom.Compiler;
using System.Runtime.CompilerServices;

namespace System.Text.RegularExpressions.Generated;

[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
internal sealed class _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__EventTitleKey_9 : Regex
{
	private sealed class RunnerFactory : RegexRunnerFactory
	{
		private sealed class Runner : RegexRunner
		{
			protected override void Scan(ReadOnlySpan<char> inputSpan)
			{
				while (TryFindNextPossibleStartingPosition(inputSpan) && !TryMatchAtCurrentPosition(inputSpan) && runtextpos != inputSpan.Length)
				{
					runtextpos++;
					if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
					{
						CheckTimeout();
					}
				}
			}

			private bool TryFindNextPossibleStartingPosition(ReadOnlySpan<char> inputSpan)
			{
				int num = runtextpos;
				if (num <= inputSpan.Length - 9)
				{
					int num2 = inputSpan.Slice(num).IndexOfAny(_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_indexOfAnyStrings_OrdinalIgnoreCase_991E2D4788927E8D4386E8123634E8E03D074997D42A5CEB17E5A4C72AAAF5B2);
					if (num2 >= 0)
					{
						runtextpos = num + num2;
						return true;
					}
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
				int num8 = 0;
				int num9 = 0;
				ReadOnlySpan<char> span = inputSpan.Slice(num);
				int num10 = 0;
				int num11 = num;
				int capturePosition = Crawlpos();
				if ((uint)span.Length < 5u || !span.StartsWith("event".AsSpan(), StringComparison.OrdinalIgnoreCase))
				{
					goto IL_0187;
				}
				num += 5;
				span = inputSpan.Slice(num);
				num6 = num;
				int num12 = span.IndexOf('\n');
				if (num12 < 0)
				{
					num12 = span.Length;
				}
				span = span.Slice(num12);
				num += num12;
				num7 = num;
				while (true)
				{
					num4 = Crawlpos();
					num2 = num;
					if (!span.IsEmpty)
					{
						char c = span[0];
						if ((uint)c <= 84u)
						{
							if (c == 'N')
							{
								goto IL_010a;
							}
							if (c != 'T')
							{
								goto IL_009a;
							}
						}
						else
						{
							if (c == 'n')
							{
								goto IL_010a;
							}
							if (c != 't')
							{
								goto IL_009a;
							}
						}
						if ((uint)span.Length >= 5u && span.Slice(1).StartsWith("itle".AsSpan(), StringComparison.OrdinalIgnoreCase))
						{
							num += 5;
							span = inputSpan.Slice(num);
							goto IL_0179;
						}
					}
					goto IL_009a;
					IL_0179:
					Capture(1, num2, num);
					break;
					IL_010a:
					if ((uint)span.Length < 4u || !span.Slice(1).StartsWith("ame".AsSpan(), StringComparison.OrdinalIgnoreCase))
					{
						goto IL_009a;
					}
					num += 4;
					span = inputSpan.Slice(num);
					goto IL_0179;
					IL_009a:
					UncaptureUntil(num4);
					if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
					{
						CheckTimeout();
					}
					if (num6 < num7)
					{
						num = --num7;
						span = inputSpan.Slice(num);
						continue;
					}
					goto IL_0187;
				}
				goto IL_0326;
				IL_0187:
				num = num11;
				span = inputSpan.Slice(num);
				UncaptureUntil(capturePosition);
				num3 = num;
				if (span.IsEmpty)
				{
					UncaptureUntil(0);
					return false;
				}
				switch (span[0])
				{
				case 'N':
				case 'n':
					if ((uint)span.Length < 4u || !span.Slice(1).StartsWith("ame".AsSpan(), StringComparison.OrdinalIgnoreCase))
					{
						UncaptureUntil(0);
						return false;
					}
					num += 4;
					span = inputSpan.Slice(num);
					break;
				case 'T':
				case 't':
					if ((uint)span.Length < 5u || !span.Slice(1).StartsWith("itle".AsSpan(), StringComparison.OrdinalIgnoreCase))
					{
						UncaptureUntil(0);
						return false;
					}
					num += 5;
					span = inputSpan.Slice(num);
					break;
				default:
					UncaptureUntil(0);
					return false;
				}
				Capture(2, num3, num);
				num8 = num;
				int num13 = span.IndexOf('\n');
				if (num13 < 0)
				{
					num13 = span.Length;
				}
				span = span.Slice(num13);
				num += num13;
				num9 = num;
				while (true)
				{
					num5 = Crawlpos();
					if ((uint)span.Length >= 5u && span.StartsWith("event".AsSpan(), StringComparison.OrdinalIgnoreCase))
					{
						break;
					}
					UncaptureUntil(num5);
					if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
					{
						CheckTimeout();
					}
					if (num8 >= num9 || (num9 = inputSpan.Slice(num8, num9 - num8).LastIndexOfAny('E', 'e')) < 0)
					{
						UncaptureUntil(0);
						return false;
					}
					num9 += num8;
					num = num9;
					span = inputSpan.Slice(num);
				}
				num += 5;
				span = inputSpan.Slice(num);
				goto IL_0326;
				IL_0326:
				runtextpos = num;
				Capture(0, start, num);
				return true;
				[MethodImpl(MethodImplOptions.AggressiveInlining)]
				void UncaptureUntil(int num14)
				{
					while (Crawlpos() > num14)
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

	internal static readonly _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__EventTitleKey_9 Instance = new _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__EventTitleKey_9();

	private _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__EventTitleKey_9()
	{
		pattern = "event.*(name|title)|(name|title).*event";
		roptions = RegexOptions.IgnoreCase;
		Regex.ValidateMatchTimeout(_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout);
		internalMatchTimeout = _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout;
		factory = new RunnerFactory();
		capsize = 3;
	}
}
