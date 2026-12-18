using System;

using System.Collections.Generic;

using System.Linq;

using System.Text.RegularExpressions;



namespace PvfLib;



public class MapFile : PvfModelBase

{

	private static readonly Regex BacktickStringRx = new Regex("`([^`]+)`", RegexOptions.Compiled);



	private static readonly Regex AniReferenceRx = new Regex("`[^`]+\\.ani`", RegexOptions.IgnoreCase | RegexOptions.Compiled);



	private static readonly Regex InlineHellPartyRx = new Regex("`?\\[hellparty\\]`?(?<body>.*?)`?\\[/hellparty\\]`?", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline);



	private static readonly Regex SpecialPassiveTokenRx = new Regex("`[^`]*`|\\S+", RegexOptions.Compiled);



	public string MapName { get; set; }



	public int[] PlayerNumber { get; set; }



	public int[] PvpStartArea { get; set; }



	public int DungeonId { get; set; } = -1;



	public string Type { get; set; }



	public string Greed { get; set; }



	public List<string> Tiles { get; set; } = new List<string>();



	public int FarSightScroll { get; set; } = -1;



	public int MiddleSightScroll { get; set; } = -1;



	public int NearSightScroll { get; set; } = -1;



	public List<MapBackgroundAnimation> BackgroundAnimations { get; set; } = new List<MapBackgroundAnimation>();



	public int[] PathgatePos { get; set; }



	public List<string> Sounds { get; set; } = new List<string>();



	public int AnimationObjectCount { get; set; } = -1;



	public int PassiveObjectCount { get; set; } = -1;



	public List<PassiveObjectInfo> PassiveObjects { get; set; } = new List<PassiveObjectInfo>();



	public int SpecialPassiveObjectCount { get; set; } = -1;



	public List<SpecialPassiveObjectInfo> SpecialPassiveObjects { get; set; } = new List<SpecialPassiveObjectInfo>();



	public int MonsterCount { get; set; } = -1;



	public List<MonsterInfo> Monsters { get; set; } = new List<MonsterInfo>();



	public List<MonsterInfo> MonsterConditionMonsters { get; set; } = new List<MonsterInfo>();



	public List<MonsterInfo> ConditionalSummonMonsters { get; set; } = new List<MonsterInfo>();



	public int EventMonsterPositionCount { get; set; } = -1;



	public List<EventMonsterPositionInfo> EventMonsterPositions { get; set; } = new List<EventMonsterPositionInfo>();



	public int NpcCount { get; set; } = -1;



	public List<MapNpcInfo> Npcs { get; set; } = new List<MapNpcInfo>();



	public string MonsterSpecificAI { get; set; }



	public string Buff { get; set; }



	public List<AICharacterInfo> AICharacters { get; set; } = new List<AICharacterInfo>();



	public List<TournamentEnemyInfo> TournamentEnemyCandidates { get; set; } = new List<TournamentEnemyInfo>();



	public List<TournamentStartAreaInfo> TournamentStartAreas { get; set; } = new List<TournamentStartAreaInfo>();



	public bool TournamentDefinitionMalformed { get; set; }



	public int FixChampion { get; set; } = -1;



	public int HeroesModeMapIndex { get; set; } = -1;



	public int BackgroundCorrection { get; set; } = -1;



	public int BackgroundPosValue { get; set; } = -1;



	public int ForegroundPatternAlpha { get; set; } = -1;



	public int ApcRandomPoint { get; set; } = -1;



	public int MonsterLock { get; set; } = -1;



	public int DrawMonsterCount { get; set; } = -1;



	public int SortBottom { get; set; } = -1;



	public int AddGravity { get; set; } = -1;



	public int JumpPowerRate { get; set; } = -1;



	public bool BlockUseStackableItem { get; set; }



	public bool BlockUseActiveSkill { get; set; }



	public bool VisibleOnDungeonClear { get; set; }



	public bool LoopYAxis { get; set; }



	public bool AllDeadCasePassable { get; set; }



	public bool DisableItemEscapeStuck { get; set; }



	public bool DisableCharacterEscapeStuck { get; set; }



	public bool CannotUseCoinMap { get; set; }



	public bool NoRevivalTimerLimit { get; set; }



	public bool IgnoreDiehard { get; set; }



	public bool DisableRebirth { get; set; }



	public bool PreservePlayerCorpse { get; set; }



	public bool CannotUseResolutionChangeZoom { get; set; }



	public bool CenterFixedCamera { get; set; }



	public bool ForceDrawPattern { get; set; }



	public bool IsRevival { get; set; }



	public bool IsMoiveEnd { get; set; }



	public bool QuestStartMap { get; set; }



	public bool HideMonster { get; set; }



	public bool ShowDust { get; set; }



	public int[] DungeonStartArea { get; set; }



	public int[] ScreenPos { get; set; }



	public int[] MonsterTeam { get; set; }



	public int[] PvpPracticeStartArea { get; set; }



	public int[] VirtualMovableArea { get; set; }



	public int[] TownMovableArea { get; set; }



	public int[] PathgateObject { get; set; }



	public string OpeningBgm { get; set; }



	public string MapLoadingImagePath { get; set; }



	public string BasicAction { get; set; }



	public string MapDialog { get; set; }



	public string Dust { get; set; }



	public string AbsoluteStartPath { get; set; }



	public string MonsterCondition { get; set; }



	public string MonsterSpawnPos { get; set; }



	public string BloodMonster { get; set; }



	public string BloodPhaseTime { get; set; }



	public string UltimateMonster { get; set; }



	public string UltimatePhaseTime { get; set; }



	public string Darkness { get; set; }



	public string StaticPlayerStartPos { get; set; }



	public string BeltScrollMap { get; set; }



	public string MoveLayeredMap { get; set; }



	public string CustomizedScreenEdge { get; set; }



	public string ExtendedTile { get; set; }



	public string ScrollAnimation { get; set; }



	public string ConditionalSummonMonster { get; set; }



	public string MapOverMoveAni { get; set; }



	public string CameraForceMove { get; set; }



	public string CameraEdgeException { get; set; }



	public string ReviveWithDlg { get; set; }



	public string ZoneDefence { get; set; }



	public string TournamentEnemies { get; set; }



	public string TournamentStartArea { get; set; }



	public string BeforeRenderingInfo { get; set; }



	public string TimeLine { get; set; }



	public string SummonStartArea { get; set; }



	public string MapFrame { get; set; }



	public string TileOption { get; set; }



	public string BackgroundEffect { get; set; }



	public string BlockEffect { get; set; }



	public string Item { get; set; }



	public string Quest { get; set; }



	public string ApcCreateCondition { get; set; }



	public string MapAnimation { get; set; }



	public string RevivalMap { get; set; }



	public string BlockPath { get; set; }



	public static MapFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new MapFile

			{

				Content = (content ?? string.Empty),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		MapFile mapFile = new MapFile

		{

			Root = scriptNode,

			Content = content

		};

		foreach (ScriptNode child in scriptNode.Children)

		{

			string text = ((child.DataItems.Count > 0) ? child.GetFirstDataContent(content).Trim() : string.Empty);

			string text2 = child.Tag.ToLowerInvariant();

			if (text2 == null)

			{

				continue;

			}

			switch (text2.Length)

			{

			case 8:

				switch (text2[0])

				{

				case 'm':

					if (text2 == "map name")

					{

						mapFile.MapName = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'd':

					if (text2 == "darkness")

					{

						mapFile.Darkness = text;

					}

					break;

				}

				break;

			case 13:

				switch (text2[0])

				{

				case 'p':

					if (text2 == "player number")

					{

						mapFile.PlayerNumber = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'b':

					if (text2 == "blood monster")

					{

						mapFile.BloodMonster = text;

					}

					break;

				case 'e':

					if (text2 == "extended tile")

					{

						mapFile.ExtendedTile = text;

					}

					break;

				case 'm':

					if (text2 == "map animation")

					{

						mapFile.MapAnimation = text;

					}

					break;

				}

				break;

			case 14:

				switch (text2[2])

				{

				case 'p':

					if (text2 == "pvp start area")

					{

						mapFile.PvpStartArea = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 's':

					if (text2 == "passive object")

					{

						mapFile.PassiveObjectCount = A(text, 4);

						mapFile.PassiveObjects = c(text);

					}

					break;

				case 'c':

					if (text2 == "background pos")

					{

						mapFile.BackgroundPosValue = PvfModelBase.ParseInt(text);

					}

					break;

				case 'n':

					if (text2 == "ignore diehard")

					{

						mapFile.IgnoreDiehard = true;

					}

					break;

				}

				break;

			case 7:

				switch (text2[0])

				{

				case 'd':

					if (text2 == "dungeon")

					{

						mapFile.DungeonId = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "monster")

					{

						mapFile.Monsters = b(text);

						mapFile.MonsterCount = mapFile.Monsters.Count;

					}

					break;

				}

				break;

			case 4:

				switch (text2[2])

				{

				case 'p':

					if (text2 == "type")

					{

						mapFile.Type = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'l':

					if (text2 == "tile")

					{

						mapFile.Tiles.AddRange(A(text));

					}

					break;

				case 'f':

					if (text2 == "buff")

					{

						mapFile.Buff = text;

					}

					break;

				case 's':

					if (text2 == "dust")

					{

						mapFile.Dust = text;

					}

					break;

				case 'e':

					if (text2 == "item")

					{

						mapFile.Item = text;

					}

					break;

				}

				break;

			case 5:

				switch (text2[0])

				{

				case 'g':

					if (text2 == "greed")

					{

						mapFile.Greed = PvfModelBase.StripBacktick(text);

					}

					break;

				case 's':

					if (text2 == "sound")

					{

						mapFile.Sounds.AddRange(A(text));

					}

					break;

				case 'q':

					if (text2 == "quest")

					{

						mapFile.Quest = text;

					}

					break;

				}

				break;

			case 16:

				switch (text2[0])

				{

				case 'f':

					if (text2 == "far sight scroll")

					{

						mapFile.FarSightScroll = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "apc random point")

					{

						mapFile.ApcRandomPoint = PvfModelBase.ParseInt(text);

					}

					break;

				case 'b':

					if (text2 == "blood phase time")

					{

						mapFile.BloodPhaseTime = text;

					}

					break;

				case 'u':

					if (text2 == "ultimate monster")

					{

						mapFile.UltimateMonster = text;

					}

					break;

				case 'm':

					if (text2 == "move layered map")

					{

						mapFile.MoveLayeredMap = text;

					}

					break;

				case 's':

					if (text2 == "scroll animation")

					{

						mapFile.ScrollAnimation = text;

					}

					break;

				}

				break;

			case 19:

				switch (text2[1])

				{

				case 'i':

					if (text2 == "middle sight scroll")

					{

						mapFile.MiddleSightScroll = PvfModelBase.ParseInt(text);

					}

					break;

				case 'o':

					if (text2 == "monster specific ai")

					{

						mapFile.MonsterSpecificAI = text;

					}

					break;

				case 'a':

					if (text2 == "cannot use coin map")

					{

						mapFile.CannotUseCoinMap = true;

					}

					break;

				case 'e':

					if (text2 == "center fixed camera")

					{

						mapFile.CenterFixedCamera = true;

					}

					break;

				case 'b':

					if (text2 == "absolute start path")

					{

						mapFile.AbsoluteStartPath = text;

					}

					break;

				case 'l':

					if (text2 == "ultimate phase time")

					{

						mapFile.UltimatePhaseTime = text;

					}

					break;

				}

				break;

			case 17:

				switch (text2[8])

				{

				case 'h':

					if (text2 == "near sight scroll")

					{

						mapFile.NearSightScroll = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "town movable area")

					{

						mapFile.TownMovableArea = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'c':

					if (text2 == "monster condition")

					{

						mapFile.MonsterCondition = text;

						mapFile.MonsterConditionMonsters = b(text);

					}

					break;

				case 's':

					if (text2 == "monster spawn pos")

					{

						mapFile.MonsterSpawnPos = text;

					}

					break;

				case ' ':

					if (text2 == "map over move ani")

					{

						mapFile.MapOverMoveAni = text;

					}

					break;

				case 'o':

					if (text2 == "camera force move")

					{

						mapFile.CameraForceMove = text;

					}

					break;

				case 't':

					if (text2 == "summon start area")

					{

						mapFile.SummonStartArea = text;

					}

					break;

				case 'n':

					if (text2 == "background effect")

					{

						mapFile.BackgroundEffect = text;

					}

					break;

				}

				break;

			case 20:

				switch (text2[0])

				{

				case 'b':

					if (text2 == "background animation")

					{

						mapFile.BackgroundAnimations.AddRange(A(child, content));

					}

					break;

				case 'v':

					if (text2 == "virtual movable area")

					{

						mapFile.VirtualMovableArea = PvfModelBase.ParseIntArray(a(child, content));

					}

					break;

				case 'a':

					if (text2 == "apc create condition")

					{

						mapFile.ApcCreateCondition = text;

					}

					break;

				}

				break;

			case 12:

				switch (text2[0])

				{

				case 'p':

					if (text2 == "pathgate pos")

					{

						mapFile.PathgatePos = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'a':

					if (text2 == "ai character")

					{

						mapFile.AICharacters = B(text);

					}

					break;

				case 'f':

					if (text2 == "fix champion")

					{

						mapFile.FixChampion = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (!(text2 == "monster lock"))

					{

						if (text2 == "monster team")

						{

							mapFile.MonsterTeam = PvfModelBase.ParseIntArray(text);

						}

					}

					else

					{

						mapFile.MonsterLock = PvfModelBase.ParseInt(text);

					}

					break;

				case 'i':

					if (text2 == "is moive end")

					{

						mapFile.IsMoiveEnd = true;

					}

					break;

				case 'h':

					if (text2 == "hide monster")

					{

						mapFile.HideMonster = true;

					}

					break;

				case 'b':

					if (!(text2 == "basic action"))

					{

						if (text2 == "block effect")

						{

							mapFile.BlockEffect = text;

						}

					}

					else

					{

						mapFile.BasicAction = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'z':

					if (text2 == "zone defence")

					{

						mapFile.ZoneDefence = text;

					}

					break;

				}

				break;

			case 9:

				switch (text2[0])

				{

				case 'a':

					if (text2 == "animation")

					{

						mapFile.AnimationObjectCount = a(text);

					}

					break;

				case 's':

					if (text2 == "show dust")

					{

						mapFile.ShowDust = true;

					}

					break;

				case 't':

					if (text2 == "time line")

					{

						mapFile.TimeLine = text;

					}

					break;

				case 'm':

					if (text2 == "map frame")

					{

						mapFile.MapFrame = text;

					}

					break;

				}

				break;

			case 22:

				switch (text2[0])

				{

				case 's':

					if (text2 == "special passive object")

					{

						mapFile.SpecialPassiveObjectCount = A(text, 4);

						mapFile.SpecialPassiveObjects = E(text);

					}

					break;

				case 'e':

					if (text2 == "event monster position")

					{

						mapFile.EventMonsterPositionCount = A(text, 3);

						mapFile.EventMonsterPositions = D(text);

					}

					break;

				case 'b':

					if (text2 == "block use active skill")

					{

						mapFile.BlockUseActiveSkill = true;

					}

					break;

				case 'a':

					if (text2 == "all dead case passable")

					{

						mapFile.AllDeadCasePassable = true;

					}

					break;

				case 'n':

					if (text2 == "no revival timer limit")

					{

						mapFile.NoRevivalTimerLimit = true;

					}

					break;

				case 'p':

					if (text2 == "preserve player corpse")

					{

						mapFile.PreservePlayerCorpse = true;

					}

					break;

				case 'm':

					if (text2 == "map loading image path")

					{

						mapFile.MapLoadingImagePath = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'c':

					if (text2 == "customized screen edge")

					{

						mapFile.CustomizedScreenEdge = text;

					}

					break;

				}

				break;

			case 21:

				switch (text2[2])

				{

				case 'r':

					if (text2 == "heroes mode map index")

					{

						mapFile.HeroesModeMapIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'c':

					if (text2 == "background correction")

					{

						mapFile.BackgroundCorrection = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "camera edge exception")

					{

						mapFile.CameraEdgeException = text;

					}

					break;

				case 'u':

					if (text2 == "tournament start area")

					{

						mapFile.TournamentStartArea = text;

						if (A(text, out List<TournamentStartAreaInfo> collection2))

						{

							mapFile.TournamentStartAreas.AddRange(collection2);

						}

						else

						{

							mapFile.TournamentDefinitionMalformed = true;

						}

					}

					break;

				case 'f':

					if (text2 == "before rendering info")

					{

						mapFile.BeforeRenderingInfo = text;

					}

					break;

				}

				break;

			case 24:

				switch (text2[0])

				{

				case 'f':

					if (text2 == "foreground pattern alpha")

					{

						mapFile.ForegroundPatternAlpha = PvfModelBase.ParseInt(text);

					}

					break;

				case 'b':

					if (text2 == "block use stackable item")

					{

						mapFile.BlockUseStackableItem = true;

					}

					break;

				case 'v':

					if (text2 == "visible on dungeon clear")

					{

						mapFile.VisibleOnDungeonClear = true;

					}

					break;

				}

				break;

			case 18:

				switch (text2[2])

				{

				case 'a':

					if (text2 == "draw monster count")

					{

						mapFile.DrawMonsterCount = PvfModelBase.ParseInt(text);

					}

					break;

				case 'r':

					if (text2 == "force draw pattern")

					{

						mapFile.ForceDrawPattern = true;

					}

					break;

				case 'n':

					if (text2 == "dungeon start area")

					{

						mapFile.DungeonStartArea = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'u':

					if (text2 == "tournament enemies")

					{

						mapFile.TournamentEnemies = text;

						if (A(text, out List<TournamentEnemyInfo> collection))

						{

							mapFile.TournamentEnemyCandidates.AddRange(collection);

						}

						else

						{

							mapFile.TournamentDefinitionMalformed = true;

						}

					}

					break;

				}

				break;

			case 11:

				switch (text2[0])

				{

				case 's':

					if (text2 == "sort bottom")

					{

						mapFile.SortBottom = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "add gravity")

					{

						mapFile.AddGravity = PvfModelBase.ParseInt(text);

					}

					break;

				case 'l':

					if (text2 == "loop y axis")

					{

						mapFile.LoopYAxis = true;

					}

					break;

				case 'o':

					if (text2 == "opening bgm")

					{

						mapFile.OpeningBgm = text;

					}

					break;

				case 't':

					if (text2 == "tile option")

					{

						mapFile.TileOption = text;

					}

					break;

				case 'r':

					if (text2 == "revival map")

					{

						mapFile.RevivalMap = text;

					}

					break;

				}

				break;

			case 15:

				switch (text2[0])

				{

				case 'j':

					if (text2 == "jump power rate")

					{

						mapFile.JumpPowerRate = PvfModelBase.ParseInt(text);

					}

					break;

				case 'd':

					if (text2 == "disable rebirth")

					{

						mapFile.DisableRebirth = true;

					}

					break;

				case 'q':

					if (text2 == "quest start map")

					{

						mapFile.QuestStartMap = true;

					}

					break;

				case 'p':

					if (text2 == "pathgate object")

					{

						mapFile.PathgateObject = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'b':

					if (text2 == "belt scroll map")

					{

						mapFile.BeltScrollMap = text;

					}

					break;

				case 'r':

					if (text2 == "revive with dlg")

					{

						mapFile.ReviveWithDlg = text;

					}

					break;

				}

				break;

			case 10:

				switch (text2[0])

				{

				case 'i':

					if (text2 == "is revival")

					{

						mapFile.IsRevival = true;

					}

					break;

				case 's':

					if (text2 == "screen pos")

					{

						mapFile.ScreenPos = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'm':

					if (text2 == "map dialog")

					{

						mapFile.MapDialog = text;

					}

					break;

				case 'b':

					if (text2 == "block path")

					{

						mapFile.BlockPath = text;

					}

					break;

				}

				break;

			case 23:

				switch (text2[0])

				{

				case 'p':

					if (text2 == "pvp practice start area")

					{

						mapFile.PvpPracticeStartArea = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 's':

					if (text2 == "static player start pos")

					{

						mapFile.StaticPlayerStartPos = text;

					}

					break;

				}

				break;

			case 3:

				if (text2 == "npc")

				{

					string text3 = a(child, content);

					mapFile.NpcCount = A(text3, 4);

					mapFile.Npcs = d(text3);

				}

				break;

			case 25:

				if (text2 == "disable item escape stuck")

				{

					mapFile.DisableItemEscapeStuck = true;

				}

				break;

			case 30:

				if (text2 == "disable character escape stuck")

				{

					mapFile.DisableCharacterEscapeStuck = true;

				}

				break;

			case 33:

				if (text2 == "cannot use resolution change zoom")

				{

					mapFile.CannotUseResolutionChangeZoom = true;

				}

				break;

			case 26:

				if (text2 == "conditional summon monster")

				{

					mapFile.ConditionalSummonMonster = text;

					mapFile.ConditionalSummonMonsters = C(text);

				}

				break;

			}

		}

		return mapFile;

	}



	private static List<MapBackgroundAnimation> A(ScriptNode P_0, string P_1)

	{

		List<MapBackgroundAnimation> list = new List<MapBackgroundAnimation>();

		foreach (ScriptNode child4 in P_0.GetChildren("ani info"))

		{

			MapBackgroundAnimation mapBackgroundAnimation = new MapBackgroundAnimation();

			ScriptNode child = child4.GetChild("filename");

			ScriptNode child2 = child4.GetChild("layer");

			ScriptNode child3 = child4.GetChild("order");

			if (child != null)

			{

				mapBackgroundAnimation.Filename = PvfModelBase.StripBacktick(child.GetFirstDataContent(P_1));

			}

			if (child2 != null)

			{

				mapBackgroundAnimation.Layer = PvfModelBase.StripBacktick(child2.GetFirstDataContent(P_1));

			}

			if (child3 != null)

			{

				mapBackgroundAnimation.Order = PvfModelBase.StripBacktick(child3.GetFirstDataContent(P_1));

			}

			list.Add(mapBackgroundAnimation);

		}

		return list;

	}



	private static List<string> A(string P_0)

	{

		List<string> list = new List<string>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return list;

		}

		foreach (Match item in BacktickStringRx.Matches(P_0))

		{

			list.Add(item.Groups[1].Value);

		}

		return list;

	}



	private static int a(string P_0)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return -1;

		}

		return AniReferenceRx.Matches(P_0).Count;

	}



	private static int A(string P_0, int P_1)

	{

		if (string.IsNullOrWhiteSpace(P_0) || P_1 <= 0)

		{

			return -1;

		}

		int[] array = PvfModelBase.ParseIntArray(P_0);

		if (array.Length == 0)

		{

			return -1;

		}

		return array.Length / P_1;

	}



	private static string a(ScriptNode P_0, string P_1)

	{

		return string.Join(" ", from scriptDataItem in P_0.DataItems

			select scriptDataItem.GetContent(P_1).Trim() into value

			where !string.IsNullOrWhiteSpace(value)

			select value);

	}



	private static List<AICharacterInfo> B(string P_0)

	{

		List<AICharacterInfo> list = new List<AICharacterInfo>();

		string[] array = Regex.Split(P_0.Trim(), "\\s+");

		int num = 0;

		int result;

		while (num < array.Length && int.TryParse(array[num], out result))

		{

			AICharacterInfo aICharacterInfo = new AICharacterInfo

			{

				Code = result

			};

			if (num + 1 < array.Length && int.TryParse(array[num + 1], out var result2))

			{

				aICharacterInfo.X = result2;

			}

			if (num + 2 < array.Length && int.TryParse(array[num + 2], out var result3))

			{

				aICharacterInfo.Y = result3;

			}

			if (num + 3 < array.Length && int.TryParse(array[num + 3], out var result4))

			{

				aICharacterInfo.Direction = result4;

			}

			num += 4;

			if (num < array.Length)

			{

				string text = PvfModelBase.StripBacktick(array[num]).ToLowerInvariant();

				if (text == "[character]")

				{

					aICharacterInfo.Faction = ApcFaction.Character;

				}

				else if (text == "[monster]")

				{

					aICharacterInfo.Faction = ApcFaction.Monster;

				}

				else if (text == "[neutral]")

				{

					aICharacterInfo.Faction = ApcFaction.Neutral;

				}

				num++;

			}

			if (num < array.Length)

			{

				string text2 = PvfModelBase.StripBacktick(array[num]).ToLowerInvariant();

				if (text2 == "[normal]")

				{

					aICharacterInfo.AIType = ApcAIType.Normal;

				}

				else if (text2 == "[champion]")

				{

					aICharacterInfo.AIType = ApcAIType.Champion;

				}

				else if (text2 == "[boss]")

				{

					aICharacterInfo.AIType = ApcAIType.Boss;

				}

				num++;

			}

			for (int i = 0; i < 2; i++)

			{

				if (num >= array.Length)

				{

					break;

				}

				if (!int.TryParse(array[num], out var _))

				{

					break;

				}

				num++;

			}

			list.Add(aICharacterInfo);

		}

		return list;

	}



	private static List<MonsterInfo> b(string P_0)

	{

		List<MonsterInfo> list = new List<MonsterInfo>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return list;

		}

		string[] array = P_0.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

		int num2;

		for (int i = 0; i + 9 < array.Length; i += num2)

		{

			int num = i + 9;

			string text = PvfModelBase.StripBacktick(array[num]);

			int? npcId = null;

			bool flag = false;

			while (true)

			{

				if (string.Equals(text, "[NPC]", StringComparison.OrdinalIgnoreCase) || string.Equals(text, "NPC", StringComparison.OrdinalIgnoreCase))

				{

					if (num + 2 >= array.Length)

					{

						flag = true;

						break;

					}

					npcId = F(array[num + 1]);

					num += 2;

					text = PvfModelBase.StripBacktick(array[num]);

					continue;

				}

				if (!string.Equals(text, "[dummy]", StringComparison.OrdinalIgnoreCase) && !string.Equals(text, "dummy", StringComparison.OrdinalIgnoreCase))

				{

					break;

				}

				num++;

				if (num >= array.Length)

				{

					flag = true;

					break;

				}

				text = PvfModelBase.StripBacktick(array[num]);

			}

			if (flag)

			{

				break;

			}

			num2 = num - i + 1;

			list.Add(new MonsterInfo

			{

				MonsterId = F(array[i]),

				NpcId = npcId,

				Lv = F(array[i + 1]),

				AutoLv = F(array[i + 2]),

				X = F(array[i + 3]),

				Y = F(array[i + 4]),

				Z = F(array[i + 5]),

				RandomDropCnt = F(array[i + 6]),

				SpecifyDropCnt = F(array[i + 7]),

				Fixed = PvfModelBase.StripBacktick(array[i + 8]),

				Type = f(text)

			});

		}

		return list;

	}



	private static List<MonsterInfo> C(string P_0)

	{

		List<MonsterInfo> list = new List<MonsterInfo>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return list;

		}

		string[] array = P_0.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

		bool flag;

		for (int i = 0; i + 9 < array.Length; i += (flag ? 13 : 10))

		{

			flag = i + 12 < array.Length && int.TryParse(array[i + 10], out var result) && int.TryParse(array[i + 11], out result) && int.TryParse(array[i + 12], out result);

			list.Add(new MonsterInfo

			{

				MonsterId = F(array[i]),

				Lv = F(array[i + 1]),

				AutoLv = F(array[i + 2]),

				ConditionalParam0 = F(array[i + 3]),

				ConditionalParam1 = F(array[i + 4]),

				ConditionalParam2 = F(array[i + 5]),

				X = (flag ? F(array[i + 10]) : F(array[i + 3])),

				Y = (flag ? F(array[i + 11]) : F(array[i + 4])),

				Z = (flag ? F(array[i + 12]) : F(array[i + 5])),

				RandomDropCnt = F(array[i + 6]),

				SpecifyDropCnt = F(array[i + 7]),

				Fixed = PvfModelBase.StripBacktick(array[i + 8]),

				Type = f(PvfModelBase.StripBacktick(array[i + 9]))

			});

		}

		return list;

	}



	private static List<PassiveObjectInfo> c(string P_0)

	{

		List<PassiveObjectInfo> list = new List<PassiveObjectInfo>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return list;

		}

		int[] array = PvfModelBase.ParseIntArray(P_0);

		for (int i = 0; i + 3 < array.Length; i += 4)

		{

			list.Add(new PassiveObjectInfo

			{

				ObjectCode = array[i],

				X = array[i + 1],

				Y = array[i + 2],

				Flags = array[i + 3]

			});

		}

		return list;

	}



	private static List<EventMonsterPositionInfo> D(string P_0)

	{

		List<EventMonsterPositionInfo> list = new List<EventMonsterPositionInfo>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return list;

		}

		int[] array = PvfModelBase.ParseIntArray(P_0);

		for (int i = 0; i + 2 < array.Length; i += 3)

		{

			list.Add(new EventMonsterPositionInfo

			{

				X = array[i],

				Y = array[i + 1],

				Z = array[i + 2]

			});

		}

		return list;

	}



	private static List<MapNpcInfo> d(string P_0)

	{

		List<MapNpcInfo> list = new List<MapNpcInfo>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return list;

		}

		string[] array = P_0.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

		if (array.Length % 5 != 0)

		{

			return list;

		}

		for (int i = 0; i < array.Length; i += 5)

		{

			if (!int.TryParse(array[i], out var result) || !int.TryParse(array[i + 2], out var result2) || !int.TryParse(array[i + 3], out var result3) || !int.TryParse(array[i + 4], out var result4))

			{

				list.Clear();

				return list;

			}

			list.Add(new MapNpcInfo

			{

				NpcId = result,

				Direction = PvfModelBase.StripBacktick(array[i + 1]),

				X = result2,

				Y = result3,

				Flags = result4

			});

		}

		return list;

	}



	private static bool A(string P_0, out List<TournamentEnemyInfo> P_1)

	{

		P_1 = new List<TournamentEnemyInfo>();

		if (!A(P_0, out List<string> list) || list.Count < 5)

		{

			return false;

		}

		if (!int.TryParse(list[0], out var result) || result <= 0)

		{

			return false;

		}

		string text = PvfModelBase.StripBacktick(list[1]).Trim();

		bool flag = string.Equals(text, "[apc]", StringComparison.OrdinalIgnoreCase);

		if (!flag && !string.Equals(text, "[monster]", StringComparison.OrdinalIgnoreCase))

		{

			return false;

		}

		if ((list.Count - 2) % 3 != 0)

		{

			return false;

		}

		for (int i = 2; i < list.Count; i += 3)

		{

			if (!int.TryParse(list[i], out var result2) || !int.TryParse(list[i + 1], out var result3))

			{

				P_1.Clear();

				return false;

			}

			string text2 = PvfModelBase.StripBacktick(list[i + 2]).Trim();

			if (string.IsNullOrEmpty(text2))

			{

				P_1.Clear();

				return false;

			}

			P_1.Add(new TournamentEnemyInfo

			{

				PartyCount = result,

				IsApc = flag,

				Code = result2,

				Strength = result3,

				Name = text2

			});

		}

		return P_1.Count > 0;

	}



	private static bool A(string P_0, out List<TournamentStartAreaInfo> P_1)

	{

		P_1 = new List<TournamentStartAreaInfo>();

		if (!A(P_0, out List<string> list) || list.Count == 0 || list.Count % 4 != 0)

		{

			return false;

		}

		for (int i = 0; i < list.Count; i += 4)

		{

			if (!int.TryParse(list[i], out var result) || !int.TryParse(list[i + 1], out var result2) || !int.TryParse(list[i + 2], out var result3) || !int.TryParse(list[i + 3], out var result4) || result <= 0)

			{

				P_1.Clear();

				return false;

			}

			P_1.Add(new TournamentStartAreaInfo

			{

				PartyCount = result,

				X = result2,

				Y = result3,

				Direction = result4

			});

		}

		return P_1.Count > 0;

	}



	private static bool A(string P_0, out List<string> P_1)

	{

		P_1 = new List<string>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return false;

		}

		foreach (Match item in SpecialPassiveTokenRx.Matches(P_0))

		{

			P_1.Add(item.Value);

		}

		return P_1.Count > 0;

	}



	private static List<SpecialPassiveObjectInfo> E(string P_0)

	{

		List<SpecialPassiveObjectInfo> list = new List<SpecialPassiveObjectInfo>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return list;

		}

		Match match = InlineHellPartyRx.Match(P_0);

		string text = (match.Success ? P_0.Substring(0, match.Index) : P_0);

		if (!A(text, list))

		{

			int[] array = PvfModelBase.ParseIntArray(text);

			for (int i = 0; i + 3 < array.Length; i += 4)

			{

				list.Add(new SpecialPassiveObjectInfo

				{

					ObjectCode = array[i],

					X = array[i + 1],

					Y = array[i + 2],

					Flags = array[i + 3]

				});

			}

		}

		if (match.Success && list.Count > 0)

		{

			List<HellPartyMapEntry> list2 = e(match.Groups["body"].Value);

			if (list2.Count > 0)

			{

				list[list.Count - 1].HellPartyEntries.AddRange(list2);

			}

		}

		return list;

	}



	private static bool A(string P_0, List<SpecialPassiveObjectInfo> P_1)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return false;

		}

		MatchCollection matchCollection = SpecialPassiveTokenRx.Matches(P_0);

		if (matchCollection.Count < 5)

		{

			return false;

		}

		List<string> list = new List<string>(matchCollection.Count);

		foreach (Match item in matchCollection)

		{

			list.Add(item.Value);

		}

		List<SpecialPassiveObjectInfo> list2 = new List<SpecialPassiveObjectInfo>();

		int num = 0;

		while (num < list.Count)

		{

			if (num + 4 >= list.Count || !int.TryParse(list[num], out var result) || !int.TryParse(list[num + 1], out var result2) || !int.TryParse(list[num + 2], out var result3) || !int.TryParse(list[num + 3], out var result4) || !int.TryParse(list[num + 4], out var result5) || result5 < 0)

			{

				return false;

			}

			SpecialPassiveObjectInfo specialPassiveObjectInfo = new SpecialPassiveObjectInfo

			{

				ObjectCode = result,

				X = result2,

				Y = result3,

				Flags = result4

			};

			num += 5;

			if (result5 > (list.Count - num) / 6)

			{

				return false;

			}

			for (int i = 0; i < result5; i++)

			{

				if (num >= list.Count)

				{

					break;

				}

				string text = PvfModelBase.StripBacktick(list[num]);

				if (string.IsNullOrEmpty(text) || text[0] != '[')

				{

					return false;

				}

				if (num + 5 >= list.Count || !int.TryParse(list[num + 1], out var result6) || !int.TryParse(list[num + 2], out var result7) || !int.TryParse(list[num + 3], out var result8) || !int.TryParse(list[num + 4], out var result9) || !int.TryParse(list[num + 5], out var result10))

				{

					return false;

				}

				specialPassiveObjectInfo.Spawns.Add(new SpecialPassiveObjectSpawnInfo

				{

					Kind = text,

					Code = result6,

					Level = result7,

					Param0 = result8,

					Param1 = result9,

					Param2 = result10

				});

				num += 6;

			}

			list2.Add(specialPassiveObjectInfo);

		}

		if (list2.Count == 0 || num != list.Count)

		{

			return false;

		}

		P_1.AddRange(list2);

		return true;

	}



	private static List<HellPartyMapEntry> e(string P_0)

	{

		List<HellPartyMapEntry> list = new List<HellPartyMapEntry>();

		int[] array = PvfModelBase.ParseIntArray(P_0);

		for (int i = 0; i + 2 < array.Length; i += 3)

		{

			list.Add(new HellPartyMapEntry

			{

				GroupId = array[i],

				Rate = array[i + 1],

				Order = array[i + 2]

			});

		}

		return list;

	}



	private static int? F(string P_0)

	{

		if (!int.TryParse(P_0, out var result))

		{

			return null;

		}

		return result;

	}



	private static MonsterType f(string P_0)

	{

		if (P_0 != null)

		{

			switch (P_0.Length)

			{

			case 8:

			{

				char c = P_0[0];

				if (c != '[')

				{

					if (c != 'c' || !(P_0 == "champion"))

					{

						break;

					}

					goto IL_018e;

				}

				if (!(P_0 == "[normal]"))

				{

					break;

				}

				goto IL_0188;

			}

			case 6:

			{

				char c = P_0[0];

				if (c != '[')

				{

					if (c != 'n' || !(P_0 == "normal"))

					{

						break;

					}

					goto IL_0188;

				}

				if (!(P_0 == "[boss]"))

				{

					break;

				}

				goto IL_019a;

			}

			case 10:

				if (!(P_0 == "[champion]"))

				{

					break;

				}

				goto IL_018e;

			case 16:

				if (!(P_0 == "[super champion]"))

				{

					break;

				}

				goto IL_0194;

			case 14:

				if (!(P_0 == "super champion"))

				{

					break;

				}

				goto IL_0194;

			case 4:

				{

					if (!(P_0 == "boss"))

					{

						break;

					}

					goto IL_019a;

				}

				IL_0194:

				return MonsterType.SuperChampion;

				IL_0188:

				return MonsterType.Normal;

				IL_018e:

				return MonsterType.Champion;

				IL_019a:

				return MonsterType.Boss;

			}

		}

		return MonsterType.MaxValue;

	}

}

