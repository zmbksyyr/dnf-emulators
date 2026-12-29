using System.CodeDom.Compiler;

namespace System.Text.RegularExpressions.Generated;

[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
internal sealed class _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__NotTitleText_7 : Regex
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
				if ((uint)num < (uint)inputSpan.Length)
				{
					int num2 = inputSpan.Slice(num).IndexOfNonAsciiOrAny_168CAD7EB51BD101D2D624E411365054C647EACA8318D72006F27588E42C0F20();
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
				ReadOnlySpan<char> span = inputSpan.Slice(num);
				int num2 = num;
				uint num3;
				if (!span.IsEmpty && (int)((uint)(-2145386032 << (int)(short)(num3 = (ushort)(span[0] - 37))) & (num3 - 32)) < 0)
				{
					num++;
					span = inputSpan.Slice(num);
				}
				else
				{
					num = num2;
					span = inputSpan.Slice(num);
					if ((uint)span.Length >= 2u && span[0] == '第' && char.IsDigit(span[1]))
					{
						num += 2;
						span = inputSpan.Slice(num);
					}
					else
					{
						num = num2;
						span = inputSpan.Slice(num);
						int i;
						for (i = 0; (uint)i < (uint)span.Length && char.IsDigit(span[i]); i++)
						{
						}
						if (i != 0)
						{
							span = span.Slice(i);
							num += i;
							if (!span.IsEmpty && span[0] == '次')
							{
								num++;
								span = inputSpan.Slice(num);
								goto IL_01d2;
							}
						}
						num = num2;
						span = inputSpan.Slice(num);
						int j;
						for (j = 0; (uint)j < (uint)span.Length && char.IsDigit(span[j]); j++)
						{
						}
						if (j != 0)
						{
							span = span.Slice(j);
							num += j;
							if (!span.IsEmpty && span[0] == '周')
							{
								num++;
								span = inputSpan.Slice(num);
								goto IL_01d2;
							}
						}
						num = num2;
						span = inputSpan.Slice(num);
						if (span.StartsWith("(男)".AsSpan()))
						{
							num += 3;
							span = inputSpan.Slice(num);
						}
						else
						{
							num = num2;
							span = inputSpan.Slice(num);
							if (!span.StartsWith("(女)".AsSpan()))
							{
								return false;
							}
							num += 3;
							span = inputSpan.Slice(num);
						}
					}
				}
				goto IL_01d2;
				IL_01d2:
				runtextpos = num;
				Capture(0, start, num);
				return true;
			}
		}

		protected override RegexRunner CreateInstance()
		{
			return new Runner();
		}
	}

	internal static readonly _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__NotTitleText_7 Instance = new _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__NotTitleText_7();

	private _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__NotTitleText_7()
	{
		pattern = "[%@/=<>]|第\\d|\\d+次|\\d+周|\\(男\\)|\\(女\\)";
		roptions = RegexOptions.None;
		Regex.ValidateMatchTimeout(_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout);
		internalMatchTimeout = _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout;
		factory = new RunnerFactory();
		capsize = 1;
	}
}
