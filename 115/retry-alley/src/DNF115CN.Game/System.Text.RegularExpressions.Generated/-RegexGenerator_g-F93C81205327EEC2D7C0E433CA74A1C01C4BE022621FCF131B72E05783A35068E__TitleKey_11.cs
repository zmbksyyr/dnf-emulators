using System.CodeDom.Compiler;

namespace System.Text.RegularExpressions.Generated;

[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
internal sealed class _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__TitleKey_11 : Regex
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
				if (num <= inputSpan.Length - 4)
				{
					int num2 = inputSpan.Slice(num).IndexOfAny(_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_indexOfAnyStrings_OrdinalIgnoreCase_9CA5FAE88575040E124DA441B9102E3B8B0EC1BBE9FE5CFB84CD142F054B1A0D);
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
				ReadOnlySpan<char> readOnlySpan = inputSpan.Slice(num);
				if (readOnlySpan.IsEmpty)
				{
					return false;
				}
				switch (readOnlySpan[0])
				{
				case 'T':
				case 't':
					if ((uint)readOnlySpan.Length < 5u || !readOnlySpan.Slice(1).StartsWith("itle".AsSpan(), StringComparison.OrdinalIgnoreCase))
					{
						return false;
					}
					num += 5;
					readOnlySpan = inputSpan.Slice(num);
					break;
				case 'N':
				case 'n':
					if ((uint)readOnlySpan.Length < 4u || !readOnlySpan.Slice(1).StartsWith("ame".AsSpan(), StringComparison.OrdinalIgnoreCase))
					{
						return false;
					}
					num += 4;
					readOnlySpan = inputSpan.Slice(num);
					break;
				default:
					return false;
				}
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

	internal static readonly _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__TitleKey_11 Instance = new _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__TitleKey_11();

	private _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__TitleKey_11()
	{
		pattern = "title|name";
		roptions = RegexOptions.IgnoreCase;
		Regex.ValidateMatchTimeout(_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout);
		internalMatchTimeout = _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout;
		factory = new RunnerFactory();
		capsize = 1;
	}
}
