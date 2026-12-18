

namespace PvfLib;



public class MissionFile : PvfModelBase

{

	public string Grade { get; set; }



	public string RankRange { get; set; }



	public string NameText { get; set; }



	public string CondText { get; set; }



	public string Condition { get; set; }



	public int ExpRatio { get; set; } = -1;



	public string RewardVictoryEmblem { get; set; }



	public string RewardItem { get; set; }



	public static MissionFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new MissionFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		MissionFile missionFile = new MissionFile

		{

			Root = scriptNode,

			Content = content

		};

		foreach (ScriptNode child in scriptNode.Children)

		{

			string text = ((child.DataItems.Count > 0) ? child.GetFirstDataContent(content).Trim() : "");

			string text2 = child.Tag.ToLowerInvariant();

			if (text2 == null)

			{

				continue;

			}

			switch (text2.Length)

			{

			case 9:

				switch (text2[0])

				{

				case 'n':

					if (text2 == "name_text")

					{

						missionFile.NameText = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'c':

					if (!(text2 == "cond_text"))

					{

						if (text2 == "condition")

						{

							missionFile.Condition = text;

						}

					}

					else

					{

						missionFile.CondText = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'e':

					if (text2 == "exp_ratio")

					{

						missionFile.ExpRatio = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 5:

				if (text2 == "grade")

				{

					missionFile.Grade = text;

				}

				break;

			case 10:

				if (text2 == "rank range")

				{

					missionFile.RankRange = text;

				}

				break;

			case 21:

				if (text2 == "reward victory emblem")

				{

					missionFile.RewardVictoryEmblem = text;

				}

				break;

			case 11:

				if (text2 == "reward item")

				{

					missionFile.RewardItem = text;

				}

				break;

			}

		}

		return missionFile;

	}

}

