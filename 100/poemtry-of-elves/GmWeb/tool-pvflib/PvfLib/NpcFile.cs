using System.Collections.Generic;



namespace PvfLib;



public class NpcFile : PvfModelBase

{

	public List<string> Names { get; set; } = new List<string>();



	public string Name

	{

		get

		{

			if (Names.Count <= 0)

			{

				return null;

			}

			return Names[0];

		}

	}



	public string FieldName { get; set; }



	public string Role { get; set; }



	public string FieldAnimation { get; set; }



	public int LookAround { get; set; } = -1;



	public string PopupFace { get; set; }



	public string SmallFace { get; set; }



	public string BigFace { get; set; }



	public string Img { get; set; }



	public string ClickArea { get; set; }



	public string FieldWav { get; set; }



	public string PopupWav { get; set; }



	public List<string> Dialogs { get; set; } = new List<string>();



	public string BalloonMessage { get; set; }



	public string QuestSpeech { get; set; }



	public List<string> Favors { get; set; } = new List<string>();



	public List<string> FavorDialogs { get; set; } = new List<string>();



	public List<string> Moods { get; set; } = new List<string>();



	public List<string> FavorLevels { get; set; } = new List<string>();



	public List<string> ItemInfos { get; set; } = new List<string>();



	public string PreferItem { get; set; }



	public string PreferItemGroup { get; set; }



	public string UnpreferItem { get; set; }



	public string UnpreferItemGroup { get; set; }



	public int DefaultFavor { get; set; } = -1;



	public int MaxGiftPerDay { get; set; } = -1;



	public string FieldRole { get; set; }



	public string Skill { get; set; }



	public string EquipmentList { get; set; }



	public string IntData { get; set; }



	public string StringData { get; set; }



	public static NpcFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new NpcFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		NpcFile npcFile = new NpcFile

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

						npcFile.Names.Add(PvfModelBase.StripBacktick(text));

					}

					break;

				case 'r':

					if (text2 == "role")

					{

						npcFile.Role = text;

					}

					break;

				case 'm':

					if (text2 == "mood")

					{

						npcFile.Moods.Add(text);

					}

					break;

				}

				break;

			case 10:

				switch (text2[0])

				{

				case 'f':

					if (!(text2 == "field name"))

					{

						if (text2 == "field role")

						{

							npcFile.FieldRole = text;

						}

					}

					else

					{

						npcFile.FieldName = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'p':

					if (text2 == "popup face")

					{

						npcFile.PopupFace = text;

					}

					break;

				case 's':

					if (text2 == "small face")

					{

						npcFile.SmallFace = text;

					}

					break;

				case 'c':

					if (text2 == "click area")

					{

						npcFile.ClickArea = text;

					}

					break;

				}

				break;

			case 15:

				switch (text2[0])

				{

				case 'f':

					if (text2 == "field animation")

					{

						npcFile.FieldAnimation = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'b':

					if (text2 == "balloon message")

					{

						npcFile.BalloonMessage = text;

					}

					break;

				}

				break;

			case 11:

				switch (text2[0])

				{

				case 'l':

					if (text2 == "look around")

					{

						npcFile.LookAround = PvfModelBase.ParseInt(text);

					}

					break;

				case 'f':

					if (text2 == "favor level")

					{

						npcFile.FavorLevels.Add(text);

					}

					break;

				case 'p':

					if (text2 == "prefer item")

					{

						npcFile.PreferItem = text;

					}

					break;

				case 's':

					if (text2 == "string data")

					{

						npcFile.StringData = text;

					}

					break;

				}

				break;

			case 8:

				switch (text2[0])

				{

				case 'b':

					if (text2 == "big face")

					{

						npcFile.BigFace = text;

					}

					break;

				case 'i':

					if (text2 == "int data")

					{

						npcFile.IntData = text;

					}

					break;

				}

				break;

			case 9:

				switch (text2[0])

				{

				case 'f':

					if (text2 == "field wav")

					{

						npcFile.FieldWav = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'p':

					if (text2 == "popup wav")

					{

						npcFile.PopupWav = text;

					}

					break;

				case 'i':

					if (text2 == "item info")

					{

						npcFile.ItemInfos.Add(text);

					}

					break;

				}

				break;

			case 12:

				switch (text2[0])

				{

				case 'q':

					if (text2 == "quest speech")

					{

						npcFile.QuestSpeech = text;

					}

					break;

				case 'f':

					if (text2 == "favor_dialog")

					{

						npcFile.FavorDialogs.Add(text);

					}

					break;

				}

				break;

			case 5:

				switch (text2[0])

				{

				case 'f':

					if (text2 == "favor")

					{

						npcFile.Favors.Add(text);

					}

					break;

				case 's':

					if (text2 == "skill")

					{

						npcFile.Skill = text;

					}

					break;

				}

				break;

			case 13:

				switch (text2[0])

				{

				case 'u':

					if (text2 == "unprefer item")

					{

						npcFile.UnpreferItem = text;

					}

					break;

				case 'd':

					if (text2 == "default favor")

					{

						npcFile.DefaultFavor = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 3:

				if (text2 == "img")

				{

					npcFile.Img = text;

				}

				break;

			case 6:

				if (text2 == "dialog")

				{

					npcFile.Dialogs.Add(text);

				}

				break;

			case 17:

				if (text2 == "prefer item group")

				{

					npcFile.PreferItemGroup = text;

				}

				break;

			case 19:

				if (text2 == "unprefer item group")

				{

					npcFile.UnpreferItemGroup = text;

				}

				break;

			case 16:

				if (text2 == "max gift per day")

				{

					npcFile.MaxGiftPerDay = PvfModelBase.ParseInt(text);

				}

				break;

			case 14:

				if (text2 == "equipment list")

				{

					npcFile.EquipmentList = text;

				}

				break;

			}

		}

		return npcFile;

	}

}

