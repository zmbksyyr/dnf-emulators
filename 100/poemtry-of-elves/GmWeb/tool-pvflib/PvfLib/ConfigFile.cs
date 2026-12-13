

namespace PvfLib;



public class ConfigFile : PvfModelBase

{

	public string Name { get; set; }



	public string Job { get; set; }



	public string Type { get; set; }



	public string CharacterJob { get; set; }



	public string Growtype { get; set; }



	public int SkillInfoCount { get; set; }



	public int IndexCount { get; set; }



	public int PartSetInfoCount { get; set; }



	public int IndexListCount { get; set; }



	public int EventCount { get; set; }



	public int TriggerCount { get; set; }



	public int ConditionCount { get; set; }



	public int QuestCount { get; set; }



	public static ConfigFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new ConfigFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		ConfigFile configFile = new ConfigFile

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

			case 4:

				switch (text2[0])

				{

				case 'n':

					if (text2 == "name")

					{

						configFile.Name = PvfModelBase.StripBacktick(text);

					}

					break;

				case 't':

					if (text2 == "type")

					{

						configFile.Type = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 13:

				switch (text2[0])

				{

				case 'c':

					if (text2 == "character job")

					{

						configFile.CharacterJob = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'p':

					if (text2 == "part set info")

					{

						configFile.PartSetInfoCount++;

					}

					break;

				}

				break;

			case 10:

				switch (text2[0])

				{

				case 's':

					if (text2 == "skill info")

					{

						configFile.SkillInfoCount++;

					}

					break;

				case 'i':

					if (text2 == "index list")

					{

						configFile.IndexListCount++;

					}

					break;

				}

				break;

			case 5:

				switch (text2[0])

				{

				case 'i':

					if (text2 == "index")

					{

						configFile.IndexCount++;

					}

					break;

				case 'e':

					if (text2 == "event")

					{

						configFile.EventCount++;

					}

					break;

				case 'q':

					if (text2 == "quest")

					{

						configFile.QuestCount++;

					}

					break;

				}

				break;

			case 3:

				if (text2 == "job")

				{

					configFile.Job = PvfModelBase.StripBacktick(text);

				}

				break;

			case 8:

				if (text2 == "growtype")

				{

					configFile.Growtype = text;

				}

				break;

			case 7:

				if (text2 == "trigger")

				{

					configFile.TriggerCount++;

				}

				break;

			case 9:

				if (text2 == "condition")

				{

					configFile.ConditionCount++;

				}

				break;

			}

		}

		return configFile;

	}

}

