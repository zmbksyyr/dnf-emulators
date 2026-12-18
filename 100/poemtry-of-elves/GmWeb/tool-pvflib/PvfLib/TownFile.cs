using System;

using System.Collections.Generic;

using System.Linq;

using System.Text.RegularExpressions;



namespace PvfLib;



public class TownFile

{

	private static readonly Regex AreaLineRx = new Regex("^(\\d+)\\s+`([^`]+)`\\s*(.*)", RegexOptions.Compiled);



	private static readonly Regex MinimapRx = new Regex("`\\[minimap rect\\]`\\s+(\\d+)\\s+(\\d+)\\s+(\\d+)\\s+(\\d+)\\s+`\\[/minimap rect\\]`", RegexOptions.IgnoreCase | RegexOptions.Compiled);



	private static readonly Regex AreaTypeRx = new Regex("`\\[(normal|gate|dungeon gate)\\]`\\s*(.*)", RegexOptions.IgnoreCase | RegexOptions.Compiled);



	public string Name { get; set; }



	public string EnteringTitle { get; set; }



	public string CutsceneImage { get; set; }



	public int CutsceneImageParam { get; set; } = -1;



	public int DungeonWhatMustBeCleared { get; set; } = -1;



	public int OnlyServerParsingDungeonWhatMustBeCleared { get; set; } = -1;



	public int LimitLevel { get; set; } = -1;



	public TownPermission Permission { get; set; }



	public List<TownArea> Areas { get; set; } = new List<TownArea>();



	public static TownFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new TownFile();

		}

		return A(new ScriptParser().Parse(content), content);

	}



	private static TownFile A(ScriptNode P_0, string P_1)

	{

		TownFile townFile = new TownFile();

		foreach (ScriptNode child in P_0.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			if (text == null)

			{

				continue;

			}

			switch (text.Length)

			{

			case 4:

				switch (text[0])

				{

				case 'n':

					if (text == "name")

					{

						townFile.Name = A(child.GetFirstDataContent(P_1));

					}

					break;

				case 'a':

					if (text == "area")

					{

						townFile.Areas.Add(B(child, P_1));

					}

					break;

				}

				break;

			case 14:

				switch (text[0])

				{

				case 'e':

					if (text == "entering title")

					{

						townFile.EnteringTitle = A(child.GetFirstDataContent(P_1));

					}

					break;

				case 'c':

					if (text == "cutscene image")

					{

						A(child.GetFirstDataContent(P_1), townFile);

					}

					break;

				}

				break;

			case 28:

				if (text == "dungeon what must be cleared")

				{

					townFile.DungeonWhatMustBeCleared = A(child.GetFirstDataContent(P_1), -1);

				}

				break;

			case 48:

				if (text == "only server parsing dungeon what must be cleared")

				{

					townFile.OnlyServerParsingDungeonWhatMustBeCleared = A(child.GetFirstDataContent(P_1), -1);

				}

				break;

			case 11:

				if (text == "limit level")

				{

					townFile.LimitLevel = A(child.GetFirstDataContent(P_1), -1);

				}

				break;

			case 10:

				if (text == "permission")

				{

					townFile.Permission = a(child, P_1);

				}

				break;

			}

		}

		return townFile;

	}



	private static TownPermission a(ScriptNode P_0, string P_1)

	{

		TownPermission townPermission = new TownPermission();

		foreach (ScriptNode child in P_0.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			if (!(text == "need level"))

			{

				if (!(text == "need quest"))

				{

					if (!(text == "play movie"))

					{

						if (!(text == "exceptional character"))

						{

							continue;

						}

						townPermission.ExceptionalCharacter = A(child.GetFirstDataContent(P_1));

						foreach (ScriptNode child2 in child.Children)

						{

							string text2 = child2.Tag.ToLowerInvariant();

							if (!(text2 == "need quest"))

							{

								if (text2 == "need level")

								{

									townPermission.ExceptionalNeedLevel = A(child2.GetFirstDataContent(P_1), -1);

								}

							}

							else

							{

								townPermission.ExceptionalNeedQuest = A(child2.GetFirstDataContent(P_1), -1);

							}

						}

					}

					else

					{

						townPermission.PlayMovie = A(child.GetFirstDataContent(P_1));

					}

				}

				else

				{

					townPermission.NeedQuest = A(child.GetFirstDataContent(P_1), -1);

				}

			}

			else

			{

				townPermission.NeedLevel = A(child.GetFirstDataContent(P_1), -1);

			}

		}

		return townPermission;

	}



	private static TownArea B(ScriptNode P_0, string P_1)

	{

		TownArea townArea = new TownArea();

		ScriptNode child = P_0.GetChild("permission");

		if (child != null)

		{

			townArea.Permission = a(child, P_1);

		}

		IEnumerable<string> values = from scriptDataItem in P_0.DataItems

			select scriptDataItem.GetContent(P_1).Trim() into value

			where !string.IsNullOrWhiteSpace(value)

			select value;

		string text = string.Join(" ", values).Trim();

		if (string.IsNullOrEmpty(text))

		{

			return townArea;

		}

		Match match = AreaLineRx.Match(text);

		if (match.Success)

		{

			townArea.Id = int.Parse(match.Groups[1].Value);

			townArea.MapPath = match.Groups[2].Value;

			A(match.Groups[3].Value.Trim(), townArea);

		}

		return townArea;

	}



	private static string A(string P_0)

	{

		if (P_0 != null && P_0.Length >= 2 && P_0[0] == '`' && P_0[P_0.Length - 1] == '`')

		{

			return P_0.Substring(1, P_0.Length - 2);

		}

		return P_0;

	}



	private static int A(string P_0, int P_1)

	{

		if (!int.TryParse(P_0.Trim(), out var result))

		{

			return P_1;

		}

		return result;

	}



	private static void A(string P_0, TownFile P_1)

	{

		string[] array = P_0.Split(new char[1] { '`' }, StringSplitOptions.RemoveEmptyEntries);

		if (array.Length >= 1)

		{

			P_1.CutsceneImage = array[0].Trim();

		}

		if (array.Length >= 2 && int.TryParse(array[1].Trim(), out var result))

		{

			P_1.CutsceneImageParam = result;

		}

	}



	private static void A(string P_0, TownArea P_1)

	{

		if (!string.IsNullOrEmpty(P_0))

		{

			Match match = MinimapRx.Match(P_0);

			if (match.Success)

			{

				P_1.MinimapRect = new int[4]

				{

					int.Parse(match.Groups[1].Value),

					int.Parse(match.Groups[2].Value),

					int.Parse(match.Groups[3].Value),

					int.Parse(match.Groups[4].Value)

				};

				P_0 = P_0.Substring(match.Index + match.Length).Trim();

			}

			Match match2 = AreaTypeRx.Match(P_0);

			if (match2.Success)

			{

				P_1.AreaType = match2.Groups[1].Value.ToLowerInvariant();

				a(match2.Groups[2].Value.Trim(), P_1);

			}

		}

	}



	private static void a(string P_0, TownArea P_1)

	{

		if (!string.IsNullOrEmpty(P_0))

		{

			string[] array = P_0.Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

			if (array.Length >= 1 && int.TryParse(array[0], out var result))

			{

				P_1.LinkedId = result;

			}

			if (array.Length >= 2 && int.TryParse(array[1], out var result2))

			{

				P_1.LinkedId2 = result2;

			}

		}

	}

}

