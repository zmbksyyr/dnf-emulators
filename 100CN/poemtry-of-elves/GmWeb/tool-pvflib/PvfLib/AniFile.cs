using System;

using System.Collections.Generic;



namespace PvfLib;



public class AniFile : PvfModelBase

{

	public int Loop { get; set; } = -1;



	public int FrameMax { get; set; } = -1;



	public int Shadow { get; set; } = -1;



	public List<AniFrame> Frames { get; set; } = new List<AniFrame>();



	public static AniFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new AniFile

			{

				Content = (content ?? string.Empty),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		AniFile aniFile = new AniFile

		{

			Root = scriptNode,

			Content = content

		};

		foreach (ScriptNode child in scriptNode.Children)

		{

			string s = ((child.DataItems.Count > 0) ? child.GetFirstDataContent(content).Trim() : string.Empty);

			string text = child.Tag.ToLowerInvariant();

			if (!(text == "loop"))

			{

				if (!(text == "frame max"))

				{

					if (text == "shadow")

					{

						aniFile.Shadow = PvfModelBase.ParseInt(s);

					}

					else if (text.StartsWith("frame", StringComparison.Ordinal))

					{

						aniFile.Frames.Add(A(child, content));

					}

				}

				else

				{

					aniFile.FrameMax = PvfModelBase.ParseInt(s);

				}

			}

			else

			{

				aniFile.Loop = PvfModelBase.ParseInt(s);

			}

		}

		return aniFile;

	}



	private static AniFrame A(ScriptNode P_0, string P_1)

	{

		AniFrame aniFrame = new AniFrame

		{

			Name = P_0.Tag

		};

		foreach (ScriptNode child in P_0.Children)

		{

			string text = ((child.DataItems.Count > 0) ? child.GetFirstDataContent(P_1).Trim() : string.Empty);

			string text2 = child.Tag.ToLowerInvariant();

			if (!(text2 == "image"))

			{

				if (!(text2 == "image pos"))

				{

					if (!(text2 == "delay"))

					{

						if (!(text2 == "rgba"))

						{

							if (!(text2 == "interpolation"))

							{

								if (text2 == "graphic effect")

								{

									aniFrame.GraphicEffect = PvfModelBase.StripBacktick(text);

								}

							}

							else

							{

								aniFrame.Interpolation = PvfModelBase.ParseInt(text);

							}

						}

						else

						{

							aniFrame.Rgba = PvfModelBase.ParseIntArray(text);

						}

					}

					else

					{

						aniFrame.Delay = PvfModelBase.ParseInt(text);

					}

				}

				else

				{

					aniFrame.ImagePos = PvfModelBase.ParseIntArray(text);

				}

			}

			else

			{

				A(text, aniFrame);

			}

		}

		return aniFrame;

	}



	private static void A(string P_0, AniFrame P_1)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return;

		}

		int num = P_0.IndexOf('`');

		int num2 = P_0.LastIndexOf('`');

		if (num >= 0 && num2 > num)

		{

			P_1.ImagePath = P_0.Substring(num + 1, num2 - num - 1);

			string text = P_0.Substring(num2 + 1).Trim();

			if (!string.IsNullOrEmpty(text))

			{

				P_1.ImageIndex = PvfModelBase.ParseInt(text);

			}

		}

		else

		{

			P_1.ImagePath = PvfModelBase.StripBacktick(P_0);

		}

	}

}

