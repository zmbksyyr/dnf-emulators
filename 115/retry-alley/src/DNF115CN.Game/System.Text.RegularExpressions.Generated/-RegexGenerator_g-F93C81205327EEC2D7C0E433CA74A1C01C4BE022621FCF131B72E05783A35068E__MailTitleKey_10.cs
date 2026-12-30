using System.CodeDom.Compiler;

namespace System.Text.RegularExpressions.Generated;

[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
internal sealed class _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__MailTitleKey_10 : Regex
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
					int num2 = inputSpan.Slice(num).IndexOfAny(_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_indexOfString_mail_OrdinalIgnoreCase);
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
				ReadOnlySpan<char> span = inputSpan.Slice(num);
				if ((uint)span.Length < 4u || !span.StartsWith("mail".AsSpan(), StringComparison.OrdinalIgnoreCase))
				{
					return false;
				}
				num += 4;
				span = inputSpan.Slice(num);
				num2 = num;
				int num4 = span.IndexOf('\n');
				if (num4 < 0)
				{
					num4 = span.Length;
				}
				span = span.Slice(num4);
				num += num4;
				num3 = num;
				while ((uint)span.Length < 5u || !span.StartsWith("title".AsSpan(), StringComparison.OrdinalIgnoreCase))
				{
					if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
					{
						CheckTimeout();
					}
					if (num2 >= num3 || (num3 = inputSpan.Slice(num2, num3 - num2).LastIndexOfAny('T', 't')) < 0)
					{
						return false;
					}
					num3 += num2;
					num = num3;
					span = inputSpan.Slice(num);
				}
				Capture(0, start, runtextpos = num + 5);
				return true;
			}
		}

		protected override RegexRunner CreateInstance()
		{
			return new Runner();
		}
	}

	internal static readonly _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__MailTitleKey_10 Instance = new _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__MailTitleKey_10();

	private _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__MailTitleKey_10()
	{
		pattern = "mail.*title";
		roptions = RegexOptions.IgnoreCase;
		Regex.ValidateMatchTimeout(_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout);
		internalMatchTimeout = _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout;
		factory = new RunnerFactory();
		capsize = 1;
	}
}
