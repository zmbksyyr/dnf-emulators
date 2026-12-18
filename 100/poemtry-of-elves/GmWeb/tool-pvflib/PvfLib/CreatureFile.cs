using System.Collections.Generic;



namespace PvfLib;



public class CreatureFile : PvfModelBase

{

	public string Name { get; set; }



	public string Layer { get; set; }



	public int[] Width { get; set; }



	public int FloatingHeight { get; set; } = -1;



	public int CharacterSpan { get; set; } = -1;



	public int DirectionCorrect { get; set; } = -1;



	public int Gravity { get; set; } = -1;



	public int StartLevel { get; set; } = -1;



	public int PermissionLevel { get; set; } = -1;



	public int MaxLevel { get; set; } = -1;



	public int ParentMaxLevel { get; set; } = -1;



	public string MoveSpeed { get; set; }



	public string BasicMotion { get; set; }



	public string ResponseMotion { get; set; }



	public string WalkMotion { get; set; }



	public string RunMotion { get; set; }



	public List<string> SkillInfos { get; set; } = new List<string>();



	public List<string> SkillRecoveryTimes { get; set; } = new List<string>();



	public List<string> SkillMotions { get; set; } = new List<string>();



	public List<string> SkillMps { get; set; } = new List<string>();



	public List<string> SkillTypes { get; set; } = new List<string>();



	public List<string> AttackInfos { get; set; } = new List<string>();



	public List<string> SkillNames { get; set; } = new List<string>();



	public List<string> SkillExplains { get; set; } = new List<string>();



	public string EvolutionQuest { get; set; }



	public string EvolutionCreatureId { get; set; }



	public int EvolutionLevel { get; set; } = -1;



	public string ArtifactSlot { get; set; }



	public int RevisionX { get; set; } = -1;



	public int RevisionY { get; set; } = -1;



	public int DefaultRandomMotionRate { get; set; } = -1;



	public int LearnOverskillLevel { get; set; } = -1;



	public int Piercing { get; set; } = -1;



	public static CreatureFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new CreatureFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		CreatureFile creatureFile = new CreatureFile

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

			case 5:

				switch (text2[0])

				{

				case 'l':

					if (text2 == "layer")

					{

						creatureFile.Layer = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'w':

					if (text2 == "width")

					{

						creatureFile.Width = PvfModelBase.ParseIntPair(text);

					}

					break;

				}

				break;

			case 15:

				switch (text2[10])

				{

				case 'e':

					if (text2 == "floating height")

					{

						creatureFile.FloatingHeight = PvfModelBase.ParseInt(text);

					}

					break;

				case 'o':

					if (text2 == "response motion")

					{

						creatureFile.ResponseMotion = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'q':

					if (text2 == "evolution quest")

					{

						creatureFile.EvolutionQuest = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'l':

					if (text2 == "evolution level")

					{

						creatureFile.EvolutionLevel = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 11:

				switch (text2[0])

				{

				case 's':

					if (text2 == "start level")

					{

						creatureFile.StartLevel = PvfModelBase.ParseInt(text);

					}

					break;

				case 'w':

					if (text2 == "walk motion")

					{

						creatureFile.WalkMotion = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'a':

					if (text2 == "attack info")

					{

						creatureFile.AttackInfos.Add(text);

					}

					break;

				}

				break;

			case 16:

				switch (text2[1])

				{

				case 'e':

					if (text2 == "permission level")

					{

						creatureFile.PermissionLevel = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "parent max level")

					{

						creatureFile.ParentMaxLevel = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 10:

				switch (text2[8])

				{

				case 'e':

					if (text2 == "move speed")

					{

						creatureFile.MoveSpeed = text;

					}

					break;

				case 'o':

					if (text2 == "run motion")

					{

						creatureFile.RunMotion = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'f':

					if (text2 == "skill info")

					{

						creatureFile.SkillInfos.Add(text);

					}

					break;

				case 'p':

					if (text2 == "skill type")

					{

						creatureFile.SkillTypes.Add(text);

					}

					break;

				case 'm':

					if (text2 == "skill name")

					{

						creatureFile.SkillNames.Add(PvfModelBase.StripBacktick(text));

					}

					break;

				case ' ':

					if (!(text2 == "revision x"))

					{

						if (text2 == "revision y")

						{

							creatureFile.RevisionY = PvfModelBase.ParseInt(text);

						}

					}

					else

					{

						creatureFile.RevisionX = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 12:

				switch (text2[0])

				{

				case 'b':

					if (text2 == "basic motion")

					{

						creatureFile.BasicMotion = PvfModelBase.StripBacktick(text);

					}

					break;

				case 's':

					if (text2 == "skill motion")

					{

						creatureFile.SkillMotions.Add(text);

					}

					break;

				}

				break;

			case 8:

				switch (text2[0])

				{

				case 's':

					if (text2 == "skill mp")

					{

						creatureFile.SkillMps.Add(text);

					}

					break;

				case 'p':

					if (text2 == "piercing")

					{

						creatureFile.Piercing = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 13:

				switch (text2[0])

				{

				case 's':

					if (text2 == "skill explain")

					{

						creatureFile.SkillExplains.Add(PvfModelBase.StripBacktick(text));

					}

					break;

				case 'a':

					if (text2 == "artifact slot")

					{

						creatureFile.ArtifactSlot = text;

					}

					break;

				}

				break;

			case 21:

				switch (text2[0])

				{

				case 'e':

					if (text2 == "evolution creature id")

					{

						creatureFile.EvolutionCreatureId = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'l':

					if (text2 == "learn overskill level")

					{

						creatureFile.LearnOverskillLevel = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 4:

				if (text2 == "name")

				{

					creatureFile.Name = PvfModelBase.StripBacktick(text);

				}

				break;

			case 14:

				if (text2 == "character span")

				{

					creatureFile.CharacterSpan = PvfModelBase.ParseInt(text);

				}

				break;

			case 17:

				if (text2 == "direction correct")

				{

					creatureFile.DirectionCorrect = PvfModelBase.ParseInt(text);

				}

				break;

			case 7:

				if (text2 == "gravity")

				{

					creatureFile.Gravity = PvfModelBase.ParseInt(text);

				}

				break;

			case 9:

				if (text2 == "max level")

				{

					creatureFile.MaxLevel = PvfModelBase.ParseInt(text);

				}

				break;

			case 19:

				if (text2 == "skill recovery time")

				{

					creatureFile.SkillRecoveryTimes.Add(text);

				}

				break;

			case 26:

				if (text2 == "default random motion rate")

				{

					creatureFile.DefaultRandomMotionRate = PvfModelBase.ParseInt(text);

				}

				break;

			}

		}

		return creatureFile;

	}

}

