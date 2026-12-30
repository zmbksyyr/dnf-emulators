using System.CodeDom.Compiler;
using System.Runtime.CompilerServices;

namespace System.Text.RegularExpressions.Generated;

[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
internal sealed class _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__MailDelivered_13 : Regex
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
				if (num <= inputSpan.Length - 7 && num == 0)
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
				int num8 = 0;
				int num9 = 0;
				int num10 = 0;
				int num11 = 0;
				int num12 = 0;
				int num13 = 0;
				int num14 = 0;
				int num15 = 0;
				int num16 = 0;
				int num17 = 0;
				int num18 = 0;
				int num19 = 0;
				int num20 = 0;
				int num21 = 0;
				int num22 = 0;
				int num23 = 0;
				int num24 = 0;
				int pos = 0;
				ReadOnlySpan<char> span = inputSpan.Slice(num);
				if (num != 0)
				{
					UncaptureUntil(0);
					return false;
				}
				num8 = num;
				char c;
				if (!span.IsEmpty && (((c = span[0]) < '\u0080') ? ((byte)("\0\0Ąက\0ࠀ\0\0"[(int)c >> 4] & (1 << (c & 0xF))) != 0) : RegexRunner.CharInClass(c, "\0\u0012\0\"#()<=[\\“”《》「」【】（）")))
				{
					span = span.Slice(1);
					num++;
				}
				num9 = num;
				while (true)
				{
					num3 = Crawlpos();
					num10 = num;
					int i;
					for (i = 0; (uint)i < (uint)span.Length && char.IsWhiteSpace(span[i]); i++)
					{
					}
					span = span.Slice(i);
					num += i;
					num11 = num;
					while (true)
					{
						num4 = Crawlpos();
						num2 = num;
						if ((uint)span.Length >= 2u && !(((c = span[0]) < '\u0080') ? (("\uffff\uffffﷻ뿿\uffff\udfff\uffff\uffff"[(int)c >> 4] & (1 << (c & 0xF))) == 0) : (!RegexRunner.CharInClass(c, "\u0001\u0012\0\"#)*>?]^”„》「」『】〒）＊"))) && !(((c = span[1]) < '\u0080') ? (("\uffff\uffffﷻ뿿\uffff\udfff\uffff\uffff"[(int)c >> 4] & (1 << (c & 0xF))) == 0) : (!RegexRunner.CharInClass(c, "\u0001\u0012\0\"#)*>?]^”„》「」『】〒）＊"))))
						{
							num += 2;
							span = inputSpan.Slice(num);
							num19 = 0;
							num20 = num;
							while (true)
							{
								num18 = Crawlpos();
								Capture(1, num2, num);
								num12 = num;
								int j;
								for (j = 0; (uint)j < (uint)span.Length && char.IsWhiteSpace(span[j]); j++)
								{
								}
								span = span.Slice(j);
								num += j;
								num13 = num;
								while (true)
								{
									num5 = Crawlpos();
									num14 = num;
									if (!span.IsEmpty && (((c = span[0]) < '\u0080') ? ((byte)("\0\0Ȅ䀀\0\u2000\0\0"[(int)c >> 4] & (1 << (c & 0xF))) != 0) : RegexRunner.CharInClass(c, "\0\u0012\0\"#)*>?]^”„》「」『】〒）＊")))
									{
										span = span.Slice(1);
										num++;
									}
									num15 = num;
									while (true)
									{
										num6 = Crawlpos();
										num16 = num;
										int k;
										for (k = 0; (uint)k < (uint)span.Length && char.IsWhiteSpace(span[k]); k++)
										{
										}
										span = span.Slice(k);
										num += k;
										num17 = num;
										while (true)
										{
											num7 = Crawlpos();
											num21 = 0;
											while (true)
											{
												_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.StackPush(ref runstack, ref pos, Crawlpos(), num);
												num21++;
												if (!span.StartsWith("活动".AsSpan()))
												{
													goto IL_04a3;
												}
												num += 2;
												span = inputSpan.Slice(num);
												if (num21 == 0)
												{
													continue;
												}
												goto IL_04dd;
												IL_04dd:
												num22 = 0;
												while (true)
												{
													_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.StackPush(ref runstack, ref pos, Crawlpos(), num);
													num22++;
													if (!span.IsEmpty && span[0] == '第')
													{
														num++;
														span = inputSpan.Slice(num);
														int l;
														for (l = 0; (uint)l < (uint)span.Length && char.IsDigit(span[l]); l++)
														{
														}
														if (l != 0)
														{
															span = span.Slice(l);
															num += l;
															if (!span.IsEmpty && span[0] == '天')
															{
																num++;
																span = inputSpan.Slice(num);
																if (num22 == 0)
																{
																	continue;
																}
																goto IL_05c9;
															}
														}
													}
													goto IL_058f;
													IL_05c9:
													num23 = 0;
													while (true)
													{
														_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.StackPush(ref runstack, ref pos, Crawlpos(), num);
														num23++;
														if (!span.StartsWith("任务".AsSpan()))
														{
															goto IL_060d;
														}
														num += 2;
														span = inputSpan.Slice(num);
														if (num23 == 0)
														{
															continue;
														}
														goto IL_0647;
														IL_0647:
														num24 = 0;
														while (true)
														{
															_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.StackPush(ref runstack, ref pos, Crawlpos(), num);
															num24++;
															if (!span.IsEmpty)
															{
																switch (span[0])
																{
																case '尊':
																	if (!span.Slice(1).StartsWith("享礼遇".AsSpan()))
																	{
																		break;
																	}
																	num += 4;
																	span = inputSpan.Slice(num);
																	goto IL_06dd;
																case '礼':
																	if ((uint)span.Length < 2u || span[1] != '遇')
																	{
																		break;
																	}
																	num += 2;
																	span = inputSpan.Slice(num);
																	goto IL_06dd;
																}
															}
															goto IL_06e6;
															IL_0720:
															if (span.StartsWith("奖励已送达".AsSpan()))
															{
																Capture(0, start, runtextpos = num + 5);
																return true;
															}
															goto IL_06e6;
															IL_06dd:
															if (num24 == 0)
															{
																continue;
															}
															goto IL_0720;
															IL_06e6:
															if (--num24 < 0)
															{
																break;
															}
															num = runstack[--pos];
															UncaptureUntil(runstack[--pos]);
															span = inputSpan.Slice(num);
															goto IL_0720;
														}
														goto IL_060d;
														IL_060d:
														if (--num23 < 0)
														{
															break;
														}
														num = runstack[--pos];
														UncaptureUntil(runstack[--pos]);
														span = inputSpan.Slice(num);
														goto IL_0647;
													}
													goto IL_058f;
													IL_058f:
													if (--num22 < 0)
													{
														break;
													}
													num = runstack[--pos];
													UncaptureUntil(runstack[--pos]);
													span = inputSpan.Slice(num);
													goto IL_05c9;
												}
												goto IL_04a3;
												IL_04a3:
												if (--num21 < 0)
												{
													break;
												}
												num = runstack[--pos];
												UncaptureUntil(runstack[--pos]);
												span = inputSpan.Slice(num);
												goto IL_04dd;
											}
											UncaptureUntil(num7);
											if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
											{
												CheckTimeout();
											}
											if (num16 >= num17)
											{
												break;
											}
											num = --num17;
											span = inputSpan.Slice(num);
										}
										UncaptureUntil(num6);
										if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
										{
											CheckTimeout();
										}
										if (num14 >= num15)
										{
											break;
										}
										num = --num15;
										span = inputSpan.Slice(num);
									}
									UncaptureUntil(num5);
									if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
									{
										CheckTimeout();
									}
									if (num12 >= num13)
									{
										break;
									}
									num = --num13;
									span = inputSpan.Slice(num);
								}
								UncaptureUntil(num18);
								if (num19 >= 28)
								{
									break;
								}
								num19++;
								if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
								{
									CheckTimeout();
								}
								num = num20;
								span = inputSpan.Slice(num);
								if (span.IsEmpty || (((c = span[0]) < '\u0080') ? (("\uffff\uffffﷻ뿿\uffff\udfff\uffff\uffff"[(int)c >> 4] & (1 << (c & 0xF))) == 0) : (!RegexRunner.CharInClass(c, "\u0001\u0012\0\"#)*>?]^”„》「」『】〒）＊"))))
								{
									break;
								}
								num++;
								span = inputSpan.Slice(num);
								num20 = num;
							}
						}
						UncaptureUntil(num4);
						if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
						{
							CheckTimeout();
						}
						if (num10 >= num11 || (num11 = inputSpan.Slice(num10, num11 - num10).LastIndexOfAnyExcept(_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_nonAscii_E6A812006023DEAC09D744B08997B90EE4708F05E2C24B0E6CC61DD6572AB763)) < 0)
						{
							break;
						}
						num11 += num10;
						num = num11;
						span = inputSpan.Slice(num);
					}
					UncaptureUntil(num3);
					if (_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_hasTimeout)
					{
						CheckTimeout();
					}
					if (num8 >= num9)
					{
						break;
					}
					num = --num9;
					span = inputSpan.Slice(num);
				}
				UncaptureUntil(0);
				return false;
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

	internal static readonly _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__MailDelivered_13 Instance = new _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__MailDelivered_13();

	private _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__MailDelivered_13()
	{
		pattern = "^[\\[<【《“\"「(（]?\\s*([^\\]>】》”\"」)）]{2,30}?)\\s*[\\]>】》”\"」)）]?\\s*(?:活动)?(?:第\\d+天)?(?:任务)?(?:尊享礼遇|礼遇)?奖励已送达";
		roptions = RegexOptions.None;
		Regex.ValidateMatchTimeout(_003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout);
		internalMatchTimeout = _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Utilities.s_defaultTimeout;
		factory = new RunnerFactory();
		capsize = 2;
	}
}
