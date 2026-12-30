using System.CodeDom.Compiler;

namespace System.Text.RegularExpressions.Generated;

[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
internal sealed class _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__NotTitleKey_8 : Regex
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
				if (num <= inputSpan.Length - 3)
				{
					ReadOnlySpan<char> readOnlySpan = inputSpan.Slice(num);
					for (int i = 0; i < readOnlySpan.Length; i++)
					{
						if (readOnlySpan[i] != '\n')
						{
							runtextpos = num + i;
							return true;
						}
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
				ReadOnlySpan<char> span = inputSpan.Slice(num);
				int num7 = num6;
				int num8 = num;
				if (num == 0 && (uint)span.Length >= 9u && span.StartsWith("chn_name_".AsSpan(), StringComparison.OrdinalIgnoreCase))
				{
					num += 9;
					span = inputSpan.Slice(num);
				}
				else
				{
					num = num8;
					span = inputSpan.Slice(num);
					if ((uint)span.Length < 7u || !span.StartsWith("synergy".AsSpan(), StringComparison.OrdinalIgnoreCase))
					{
						num = num8;
						span = inputSpan.Slice(num);
						if ((uint)span.Length >= 2u && span.StartsWith("di".AsSpan(), StringComparison.OrdinalIgnoreCase) && (uint)span.Length >= 3u)
						{
							char c = span[2];
							if ((uint)c <= 67u)
							{
								if (c == 'A')
								{
									goto IL_0131;
								}
								if (c == 'C')
								{
									goto IL_0104;
								}
							}
							else
							{
								if (c == 'a')
								{
									goto IL_0131;
								}
								if (c == 'c')
								{
									goto IL_0104;
								}
							}
						}
						goto IL_0168;
					}
					num += 7;
					span = inputSpan.Slice(num);
				}
				goto IL_0535;
				IL_0168:
				num = num8;
				span = inputSpan.Slice(num);
				if ((uint)span.Length >= 5u && span.StartsWith("tech_".AsSpan(), StringComparison.OrdinalIgnoreCase))
				{
					num += 5;
					span = inputSpan.Slice(num);
					goto IL_0535;
				}
				num = num8;
				span = inputSpan.Slice(num);
				if (!span.IsEmpty && (span[0] | 0x20) == 109 && (uint)span.Length >= 2u)
				{
					char c = span[1];
					if ((uint)c <= 79u)
					{
						if (c == 'I')
						{
							goto IL_020c;
						}
						if (c == 'O')
						{
							goto IL_0243;
						}
					}
					else
					{
						if (c == 'i')
						{
							goto IL_020c;
						}
						if (c == 'o')
						{
							goto IL_0243;
						}
					}
				}
				goto IL_027a;
				IL_027a:
				num = num8;
				span = inputSpan.Slice(num);
				if ((uint)span.Length >= 3u && span.StartsWith("npc".AsSpan(), StringComparison.OrdinalIgnoreCase))
				{
					num += 3;
					span = inputSpan.Slice(num);
				}
				else
				{
					num = num8;
					span = inputSpan.Slice(num);
					if ((uint)span.Length >= 4u && span.StartsWith("boss".AsSpan(), StringComparison.OrdinalIgnoreCase))
					{
						num += 4;
						span = inputSpan.Slice(num);
					}
					else
					{
						num = num8;
						span = inputSpan.Slice(num);
						if ((uint)span.Length >= 4u && span.StartsWith("hint".AsSpan(), StringComparison.OrdinalIgnoreCase))
						{
							num += 4;
							span = inputSpan.Slice(num);
						}
						else
						{
							num = num8;
							span = inputSpan.Slice(num);
							if ((uint)span.Length >= 7u && span.StartsWith("explain".AsSpan(), StringComparison.OrdinalIgnoreCase))
							{
								num += 7;
								span = inputSpan.Slice(num);
							}
							else
							{
								num = num8;
								span = inputSpan.Slice(num);
								if ((uint)span.Length >= 4u && span.StartsWith("desc".AsSpan(), StringComparison.OrdinalIgnoreCase))
								{
									num += 4;
									span = inputSpan.Slice(num);
								}
								else
								{
									num = num8;
									span = inputSpan.Slice(num);
									if (num != 0)
									{
										return false;
									}
									int num9 = num;
									if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
									{
										CheckTimeout();
									}
									int num10 = num6;
									num2 = num;
									int num11 = span.IndexOf('\n');
									if (num11 < 0)
									{
										num11 = span.Length;
									}
									span = span.Slice(num11);
									num += num11;
									num3 = num;
									while (true)
									{
										if ((uint)span.Length < 5u || !span.StartsWith("event".AsSpan(), StringComparison.OrdinalIgnoreCase))
										{
											if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
											{
												CheckTimeout();
											}
											if (num2 >= num3 || (num3 = inputSpan.Slice(num2, num3 - num2).LastIndexOfAny('E', 'e')) < 0)
											{
												break;
											}
											num3 += num2;
											num = num3;
											span = inputSpan.Slice(num);
											continue;
										}
										num6 = num10;
										return false;
									}
									num = num9;
									span = inputSpan.Slice(num);
									num4 = num;
									int num12 = span.IndexOf('\n');
									if (num12 < 0)
									{
										num12 = span.Length;
									}
									span = span.Slice(num12);
									num += num12;
									num5 = num;
									while ((uint)span.Length < 5u || !span.StartsWith("_name".AsSpan(), StringComparison.OrdinalIgnoreCase) || 6 < span.Length || (5 < span.Length && span[5] != '\n'))
									{
										if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
										{
											CheckTimeout();
										}
										if (num4 >= num5 || (num5 = inputSpan.Slice(num4, num5 - num4).LastIndexOf('_')) < 0)
										{
											return false;
										}
										num5 += num4;
										num = num5;
										span = inputSpan.Slice(num);
									}
									num += 5;
									span = inputSpan.Slice(num);
								}
							}
						}
					}
				}
				goto IL_0535;
				IL_0535:
				num6 = num7;
				runtextpos = num;
				Capture(0, start, num);
				return true;
				IL_020c:
				if ((uint)span.Length < 7u || !span.Slice(2).StartsWith("ssion".AsSpan(), StringComparison.OrdinalIgnoreCase))
				{
					goto IL_027a;
				}
				num += 7;
				span = inputSpan.Slice(num);
				goto IL_0535;
				IL_0131:
				if ((uint)span.Length < 6u || !span.Slice(3).StartsWith("log".AsSpan(), StringComparison.OrdinalIgnoreCase))
				{
					goto IL_0168;
				}
				num += 6;
				span = inputSpan.Slice(num);
				goto IL_0535;
				IL_0243:
				if ((uint)span.Length < 7u || !span.Slice(2).StartsWith("nster".AsSpan(), StringComparison.OrdinalIgnoreCase))
				{
					goto IL_027a;
				}
				num += 7;
				span = inputSpan.Slice(num);
				goto IL_0535;
				IL_0104:
				if ((uint)span.Length < 4u || (span[3] | 0x20) != 101)
				{
					goto IL_0168;
				}
				num += 4;
				span = inputSpan.Slice(num);
				goto IL_0535;
			}
		}

		protected override RegexRunner CreateInstance()
		{
			return new Runner();
		}
	}

	internal static readonly _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__NotTitleKey_8 Instance = new _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__NotTitleKey_8();

	private _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__NotTitleKey_8()
	{
		pattern = "^chn_name_|synergy|dice|dialog|tech_|mission|monster|npc|boss|hint|explain|desc|^(?!.*event).*_name$";
		roptions = RegexOptions.IgnoreCase;
		Regex.ValidateMatchTimeout(_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout);
		internalMatchTimeout = _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout;
		factory = new RunnerFactory();
		capsize = 1;
	}
}
