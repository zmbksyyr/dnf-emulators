using System;

using System.Collections.Generic;

using System.Globalization;

using System.Text.RegularExpressions;



namespace PvfLib;



public class StackableItemFile : PvfModelBase

{

	public string Name { get; set; }



	public string Explain { get; set; }



	public string FlavorText { get; set; }



	public int Grade { get; set; } = -1;



	public int Rarity { get; set; } = -1;



	public int MinimumLevel { get; set; } = -1;



	public int MaximumLevel { get; set; } = -1;



	public string StackableType { get; set; }



	public List<string> AvatarEmblemTargetTypes { get; set; } = new List<string>();



	public List<string> UsableEquipTypes { get; set; } = new List<string>();



	public List<AvatarSelectAbilityChangeEntry> AvatarSelectAbilityChanges { get; set; } = new List<AvatarSelectAbilityChangeEntry>();



	public bool HasAvatarSelectAbilityChange => AvatarSelectAbilityChanges.Count > 0;



	public byte AvatarEmblemSocketType { get; set; }



	public List<int> DyeInfo { get; set; } = new List<int>();



	public int DyeId { get; set; } = -1;



	public bool HasDyeInfo => DyeId > 0;



	public int SubType { get; set; } = -1;



	public string AttachType { get; set; }



	public string ItemGroupName { get; set; }



	public string ItemCategory { get; set; }



	public int StackLimit { get; set; } = -1;



	public int TotalUsableCount { get; set; } = -1;



	public int Price { get; set; } = -1;



	public int AddPrice { get; set; }



	public int Value { get; set; } = -1;



	public int Weight { get; set; } = -1;



	public int LotteryUseCost { get; set; }



	public int LotteryUseNeedItemId { get; set; }



	public int LotteryUseNeedItemCount { get; set; }



	public int CoolTime { get; set; } = -1;



	public string CooltimeGroup { get; set; }



	public bool HasCooltimeMaintenance { get; set; }



	public bool HasEffectMaintenance { get; set; }



	public int StatChangeDurationMilliseconds { get; set; } = -1;



	public string StatChangeDurationTarget { get; set; }



	public string Icon { get; set; }



	public string FieldImage { get; set; }



	public string IconMark { get; set; }



	public string MoveWav { get; set; }



	public string UsableJob { get; set; }



	public string SuitableJob { get; set; }



	public string ImpossibleContents { get; set; }



	public List<string> ImpossibleContentItems { get; set; } = new List<string>();



	public int ExpirationDate { get; set; } = -1;



	public int UsablePeriod { get; set; } = -1;



	public int TradeLimit { get; set; } = -1;



	public string DailyPurchaseLimitScope { get; set; }



	public int DailyPurchaseLimitCount { get; set; } = -1;



	public bool ResetDailyPurchaseItem { get; set; }



	public int PortableDisjoint { get; set; } = -1;



	public string ExpertJobOnlyType { get; set; }



	public int ExpertJobOnlyLevel { get; set; } = -1;



	public int AlchemistExtractionIndex { get; set; } = -1;



	public int EnchanterExtractionIndex { get; set; } = -1;



	public int DollControllerExtractionIndex { get; set; } = -1;



	public int EnchantIndex { get; set; } = -1;



	public int Type { get; set; } = -1;



	public ThreeChronicleEnchantInfo ThreeChronicleEnchant { get; set; }



	public List<int> EnchantTable { get; set; } = new List<int>();



	public string ActionTypeName { get; set; }



	public List<int> ActionTypeParams { get; set; } = new List<int>();



	public List<int> RarityPossibleExplain { get; set; } = new List<int>();



	public UpgradeLimitCubeInfo UpgradeLimitCube { get; set; }



	public EquipmentUpgradeTicketInfo EquipmentReinforcementTicket { get; set; }



	public EquipmentUpgradeTicketInfo EquipmentAmplifyReinforcementTicket { get; set; }



	public EquipmentUpgradeTicketInfo EquipmentSeparateReinforcementTicket { get; set; }



	public EnchantRandomUpgradeInfo EnchantRandomUpgrade { get; set; }



	public List<AmplificationRandomValueEntry> AmplificationRandomValues { get; set; } = new List<AmplificationRandomValueEntry>();



	public List<int> CheckUsableItemLevels { get; set; } = new List<int>();



	public int CheckUsableItemLevelMin

	{

		get

		{

			if (CheckUsableItemLevels.Count <= 0)

			{

				return -1;

			}

			return CheckUsableItemLevels[0];

		}

	}



	public int CheckUsableItemLevelMax

	{

		get

		{

			if (CheckUsableItemLevels.Count <= 1)

			{

				return -1;

			}

			return CheckUsableItemLevels[1];

		}

	}



	public string BoosterInfo { get; set; }



	public int BoosterCategoryNum { get; set; } = -1;



	public int BoosterSelectionNum { get; set; } = -1;



	public string BoosterSelectCategory { get; set; }



	public string BoosterCategoryName { get; set; }



	public List<BoosterRewardEntry> BoosterRewards { get; set; } = new List<BoosterRewardEntry>();



	public List<BoosterRewardEntry> BoosterSelectionRewards { get; set; } = new List<BoosterRewardEntry>();



	public int EmancipateTicket { get; set; } = -1;



	public EquipmentLevelEmancipateInfo EquipmentLevelEmancipate { get; set; }



	public int EmancipateGradeMax { get; set; } = -1;



	public int EmancipateAmplifyMax { get; set; } = -1;



	public int EmancipateGenuineGradeMax { get; set; } = -1;



	public string Equipment { get; set; }



	public string StringData { get; set; }



	public List<string> StringDataItems { get; set; } = new List<string>();



	public string IntData { get; set; }



	public string PackageData { get; set; }



	public List<BoosterRewardEntry> PackageRewards { get; set; } = new List<BoosterRewardEntry>();



	public List<BoosterRewardEntry> RandomBoxRewards { get; set; } = new List<BoosterRewardEntry>();



	public List<BoosterRewardEntry> LegacyRewards { get; set; } = new List<BoosterRewardEntry>();



	public List<BoosterRewardEntry> UpgradableLegacyRewards { get; set; } = new List<BoosterRewardEntry>();



	public List<RandomBoxRemovalItemEntry> RandomBoxRemovalItems { get; set; } = new List<RandomBoxRemovalItemEntry>();



	public string OutputItem { get; set; }



	public string InputItem { get; set; }



	public string NeedSkill { get; set; }



	public string NeedMaterial { get; set; }



	public int MonsterCardId { get; set; } = -1;



	public List<int> MonsterCardIds { get; set; } = new List<int>();



	public int MonsterCardBind { get; set; } = -1;



	public List<int> TargetItemIds { get; set; } = new List<int>();



	public List<int> BeadLimitedUsableItemIds { get; set; } = new List<int>();



	public int PhysicalAttack { get; set; }



	public int MagicalAttack { get; set; }



	public int PhysicalDefense { get; set; }



	public int MagicalDefense { get; set; }



	public List<StackableStatusIncreaseEntry> StatusIncreases { get; set; } = new List<StackableStatusIncreaseEntry>();



	public List<StackableStatusIncreaseEntry> GuardianGemEnchantEntries { get; set; } = new List<StackableStatusIncreaseEntry>();



	public static StackableItemFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new StackableItemFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		StackableItemFile stackableItemFile = new StackableItemFile

		{

			Root = scriptNode,

			Content = content

		};

		foreach (ScriptNode child2 in scriptNode.Children)

		{

			string text = ((child2.DataItems.Count > 0) ? child2.GetFirstDataContent(content).Trim() : "");

			string text2 = child2.Tag.ToLowerInvariant();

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

						stackableItemFile.Name = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'i':

					if (text2 == "icon")

					{

						stackableItemFile.Icon = text;

					}

					break;

				case 't':

					if (text2 == "type")

					{

						stackableItemFile.Type = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 7:

				switch (text2[1])

				{

				case 'x':

					if (text2 == "explain")

					{

						stackableItemFile.Explain = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'n':

					if (text2 == "enchant")

					{

						stackableItemFile.GuardianGemEnchantEntries.AddRange(a(child2, content));

					}

					break;

				}

				break;

			case 11:

				switch (text2[3])

				{

				case 'v':

					if (text2 == "flavor text")

					{

						stackableItemFile.FlavorText = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'a':

					if (text2 == "attach type")

					{

						stackableItemFile.AttachType = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'c':

					if (text2 == "stack limit")

					{

						stackableItemFile.StackLimit = PvfModelBase.ParseInt(text);

					}

					break;

				case 'l':

					if (text2 == "field image")

					{

						stackableItemFile.FieldImage = text;

					}

					break;

				case 'i':

					if (!(text2 == "action type"))

					{

						if (text2 == "string data")

						{

							stackableItemFile.StringData = text;

							stackableItemFile.StringDataItems = D(child2, content);

						}

					}

					else

					{

						b(child2, content, stackableItemFile);

					}

					break;

				case 'p':

					if (text2 == "output item")

					{

						stackableItemFile.OutputItem = text;

					}

					break;

				}

				break;

			case 5:

				switch (text2[0])

				{

				case 'g':

					if (text2 == "grade")

					{

						stackableItemFile.Grade = PvfModelBase.ParseInt(text);

					}

					break;

				case 'p':

					if (text2 == "price")

					{

						stackableItemFile.Price = PvfModelBase.ParseInt(text);

					}

					break;

				case 'v':

					if (text2 == "value")

					{

						stackableItemFile.Value = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 6:

				switch (text2[0])

				{

				case 'r':

					if (text2 == "rarity")

					{

						stackableItemFile.Rarity = PvfModelBase.ParseInt(text);

					}

					break;

				case 'w':

					if (text2 == "weight")

					{

						stackableItemFile.Weight = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 13:

				switch (text2[1])

				{

				case 'i':

					if (text2 == "minimum level")

					{

						stackableItemFile.MinimumLevel = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "maximum level")

					{

						stackableItemFile.MaximumLevel = PvfModelBase.ParseInt(text);

					}

					break;

				case 't':

					if (text2 == "item category")

					{

						stackableItemFile.ItemCategory = PvfModelBase.StripBacktick(text);

					}

					break;

				case 's':

					if (text2 == "usable period")

					{

						stackableItemFile.UsablePeriod = PvfModelBase.ParseInt(text);

					}

					break;

				case 'n':

					if (!(text2 == "enchant index"))

					{

						if (text2 == "enchant table")

						{

							stackableItemFile.EnchantTable = i(child2, content);

						}

					}

					else

					{

						stackableItemFile.EnchantIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'e':

					if (text2 == "need material")

					{

						stackableItemFile.NeedMaterial = text;

					}

					break;

				}

				break;

			case 14:

				switch (text2[2])

				{

				case 'a':

					if (text2 == "stackable type")

					{

						stackableItemFile.StackableType = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'o':

					if (text2 == "cooltime group")

					{

						stackableItemFile.CooltimeGroup = text;

					}

					break;

				case 'p':

					if (text2 == "expertjob only")

					{

						a(child2, content, stackableItemFile);

					}

					break;

				case 'h':

					if (text2 == "3choro enchant")

					{

						stackableItemFile.ThreeChronicleEnchant = A(scriptNode, child2, content);

					}

					break;

				case 'c':

					if (text2 == "enchant random")

					{

						stackableItemFile.EnchantRandomUpgrade = f(child2, content);

					}

					break;

				case 'r':

					if (text2 == "target item id")

					{

						stackableItemFile.TargetItemIds = E(child2, content);

					}

					break;

				case 'g':

					if (text2 == "magical attack")

					{

						stackableItemFile.MagicalAttack = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 25:

				switch (text2[0])

				{

				case 'a':

					if (text2 == "avatar emblem target type")

					{

						stackableItemFile.AvatarEmblemTargetTypes = D(child2, content);

						stackableItemFile.AvatarEmblemSocketType = A(stackableItemFile.AvatarEmblemTargetTypes);

					}

					break;

				case 'r':

					if (text2 == "reset daily purchase item")

					{

						stackableItemFile.ResetDailyPurchaseItem = true;

					}

					break;

				}

				break;

			case 8:

				switch (text2[0])

				{

				case 'd':

					if (text2 == "dye info")

					{

						A(child2, content, stackableItemFile);

					}

					break;

				case 's':

					if (text2 == "sub type")

					{

						stackableItemFile.SubType = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "move wav")

					{

						stackableItemFile.MoveWav = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'i':

					if (text2 == "int data")

					{

						stackableItemFile.IntData = text;

					}

					break;

				}

				break;

			case 17:

				switch (text2[0])

				{

				case 'u':

					if (text2 == "usable equip type")

					{

						stackableItemFile.UsableEquipTypes = D(child2, content);

					}

					break;

				case 'p':

					if (text2 == "portable disjoint")

					{

						stackableItemFile.PortableDisjoint = PvfModelBase.ParseInt(text);

					}

					break;

				case 'e':

					if (text2 == "emancipate ticket")

					{

						stackableItemFile.EmancipateTicket = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 15:

				switch (text2[1])

				{

				case 't':

					if (text2 == "item group name")

					{

						stackableItemFile.ItemGroupName = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'x':

					if (text2 == "expiration date")

					{

						stackableItemFile.ExpirationDate = PvfModelBase.ParseInt(text);

					}

					break;

				case 'r':

					if (text2 == "trade limit max")

					{

						stackableItemFile.TradeLimit = PvfModelBase.ParseInt(text);

					}

					break;

				case 'o':

					if (text2 == "monster card id")

					{

						stackableItemFile.MonsterCardIds = E(child2, content);

						stackableItemFile.MonsterCardId = A(stackableItemFile.MonsterCardIds, PvfModelBase.ParseInt(text));

					}

					break;

				case 'h':

					if (text2 == "physical attack")

					{

						stackableItemFile.PhysicalAttack = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "magical defense")

					{

						stackableItemFile.MagicalDefense = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 18:

				switch (text2[0])

				{

				case 't':

					if (text2 == "total usable count")

					{

						stackableItemFile.TotalUsableCount = PvfModelBase.ParseInt(text);

					}

					break;

				case 'e':

					if (text2 == "effect maintenance")

					{

						stackableItemFile.HasEffectMaintenance = true;

					}

					break;

				}

				break;

			case 9:

				switch (text2[0])

				{

				case 'a':

					if (text2 == "add price")

					{

						stackableItemFile.AddPrice = PvfModelBase.ParseInt(text);

					}

					break;

				case 'c':

					if (text2 == "cool time")

					{

						stackableItemFile.CoolTime = PvfModelBase.ParseInt(text);

					}

					break;

				case 'i':

					if (text2 == "icon mark")

					{

						stackableItemFile.IconMark = text;

					}

					break;

				case 'e':

					if (text2 == "equipment")

					{

						stackableItemFile.Equipment = text;

					}

					break;

				}

				break;

			case 16:

				switch (text2[0])

				{

				case 'l':

					if (text2 == "lottery use cost")

					{

						stackableItemFile.LotteryUseCost = Math.Max(0, PvfModelBase.ParseInt(text));

					}

					break;

				case 'm':

					if (text2 == "monstercard bind")

					{

						stackableItemFile.MonsterCardBind = PvfModelBase.ParseInt(text);

					}

					break;

				case 'p':

					if (text2 == "physical defense")

					{

						stackableItemFile.PhysicalDefense = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 21:

				switch (text2[8])

				{

				case 'u':

					if (text2 == "lottery use need item")

					{

						List<int> list = b(text);

						if (list.Count >= 2)

						{

							stackableItemFile.LotteryUseNeedItemId = Math.Max(0, list[0]);

							stackableItemFile.LotteryUseNeedItemCount = Math.Max(0, list[1]);

						}

					}

					break;

				case 's':

					if (text2 == "booster selection num")

					{

						stackableItemFile.BoosterSelectionNum = PvfModelBase.ParseInt(text);

					}

					break;

				case 'c':

					if (text2 == "booster category name")

					{

						stackableItemFile.BoosterCategoryName = text;

					}

					break;

				}

				break;

			case 20:

				switch (text2[0])

				{

				case 'c':

					if (text2 == "cooltime maintenance")

					{

						stackableItemFile.HasCooltimeMaintenance = true;

					}

					break;

				case 's':

					if (text2 == "stat change duration")

					{

						A(text, stackableItemFile);

					}

					break;

				case 'd':

					if (text2 == "daily purchase limit")

					{

						B(child2, content, stackableItemFile);

					}

					break;

				case 'a':

					if (text2 == "alchemist extraction")

					{

						stackableItemFile.AlchemistExtractionIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'e':

					if (!(text2 == "enchanter extraction"))

					{

						if (text2 == "emancipate grade max")

						{

							stackableItemFile.EmancipateGradeMax = PvfModelBase.ParseInt(text);

						}

					}

					else

					{

						stackableItemFile.EnchanterExtractionIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'b':

					if (text2 == "booster category num")

					{

						stackableItemFile.BoosterCategoryNum = PvfModelBase.ParseInt(text);

					}

					break;

				case 'i':

					if (text2 == "increase status type")

					{

						stackableItemFile.StatusIncreases.AddRange(A(child2, content));

					}

					break;

				}

				break;

			case 10:

				switch (text2[0])

				{

				case 'u':

					if (text2 == "usable job")

					{

						stackableItemFile.UsableJob = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'i':

					if (text2 == "input item")

					{

						stackableItemFile.InputItem = text;

					}

					break;

				case 'n':

					if (text2 == "need skill")

					{

						stackableItemFile.NeedSkill = text;

					}

					break;

				}

				break;

			case 12:

				switch (text2[0])

				{

				case 's':

					if (text2 == "suitable job")

					{

						stackableItemFile.SuitableJob = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'b':

					if (text2 == "booster info")

					{

						stackableItemFile.BoosterInfo = text;

					}

					break;

				case 'p':

					if (text2 == "package data" && !string.IsNullOrWhiteSpace(text))

					{

						stackableItemFile.PackageData = (string.IsNullOrWhiteSpace(stackableItemFile.PackageData) ? text : (stackableItemFile.PackageData + " " + text));

					}

					break;

				}

				break;

			case 26:

				switch (text2[0])

				{

				case 'd':

					if (text2 == "doll_controller extraction")

					{

						stackableItemFile.DollControllerExtractionIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "amplification random value")

					{

						stackableItemFile.AmplificationRandomValues = g(child2, content);

					}

					break;

				case 'e':

					if (text2 == "equipment level emancipate")

					{

						stackableItemFile.EquipmentLevelEmancipate = h(child2, content);

					}

					break;

				}

				break;

			case 23:

				switch (text2[0])

				{

				case 'r':

					if (text2 == "rarity possible explain")

					{

						stackableItemFile.RarityPossibleExplain = E(child2, content);

					}

					break;

				case 'u':

					if (text2 == "upgrade limit cube info")

					{

						stackableItemFile.UpgradeLimitCube = e(child2, content);

					}

					break;

				case 'b':

					if (text2 == "booster select category")

					{

						stackableItemFile.BoosterSelectCategory = text;

					}

					break;

				}

				break;

			case 22:

				switch (text2[0])

				{

				case 'c':

					if (text2 == "check usable itemlevel")

					{

						stackableItemFile.CheckUsableItemLevels = E(child2, content);

					}

					break;

				case 'e':

					if (text2 == "emancipate amplify max")

					{

						stackableItemFile.EmancipateAmplifyMax = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 28:

				if (text2 == "avatar select ability change")

				{

					stackableItemFile.AvatarSelectAbilityChanges = d(child2, content);

				}

				break;

			case 19:

				if (text2 == "impossible contents")

				{

					stackableItemFile.ImpossibleContents = text;

					stackableItemFile.ImpossibleContentItems = D(child2, content);

				}

				break;

			case 30:

				if (text2 == "equipment reinforcement ticket")

				{

					stackableItemFile.EquipmentReinforcementTicket = F(child2, content);

				}

				break;

			case 38:

				if (text2 == "equipment amplify reinforcement ticket")

				{

					stackableItemFile.EquipmentAmplifyReinforcementTicket = F(child2, content);

				}

				break;

			case 39:

				if (text2 == "equipment separate reinforcement ticket")

				{

					stackableItemFile.EquipmentSeparateReinforcementTicket = F(child2, content);

				}

				break;

			case 27:

				if (text2 == "emancipate genuinegrade max")

				{

					stackableItemFile.EmancipateGenuineGradeMax = PvfModelBase.ParseInt(text);

				}

				break;

			case 24:

				if (text2 == "bead limited usable item")

				{

					stackableItemFile.BeadLimitedUsableItemIds = E(child2, content);

				}

				break;

			}

		}

		stackableItemFile.BoosterRewards = B(scriptNode.GetChild("booster info"), content);

		stackableItemFile.BoosterSelectionRewards = A(scriptNode.GetChildren("booster select category"), content);

		stackableItemFile.PackageRewards = A(scriptNode.GetChildren("package data"), scriptNode.GetChildren("package data include usable period"), content);

		stackableItemFile.LegacyRewards = B(stackableItemFile.IntData);

		stackableItemFile.UpgradableLegacyRewards = a(stackableItemFile.IntData);

		ScriptNode child = scriptNode.GetChild("RANDOMBOX");

		stackableItemFile.RandomBoxRewards = b(child, content);

		stackableItemFile.RandomBoxRemovalItems = C(child?.GetChild("sealing removal item"), content);

		if (stackableItemFile.DyeInfo.Count == 0)

		{

			A(A(content, "dye info"), stackableItemFile);

		}

		return stackableItemFile;

	}



	private static void A(ScriptNode P_0, string P_1, StackableItemFile P_2)

	{

		A(E(P_0, P_1), P_2);

	}



	private static void A(List<int> P_0, StackableItemFile P_1)

	{

		if (P_1 != null && P_0 != null && P_0.Count != 0)

		{

			P_1.DyeInfo = P_0;

			P_1.DyeId = P_0[0];

		}

	}



	private static List<int> A(string P_0, string P_1)

	{

		if (string.IsNullOrWhiteSpace(P_0) || string.IsNullOrWhiteSpace(P_1))

		{

			return new List<int>();

		}

		string pattern = "\\[" + Regex.Escape(P_1) + "\\](?<body>.*?)\\[/" + Regex.Escape(P_1) + "\\]";

		Match match = Regex.Match(P_0, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);

		if (!match.Success)

		{

			return new List<int>();

		}

		return b(match.Groups["body"].Value);

	}



	private static void A(string P_0, StackableItemFile P_1)

	{

		if (P_1 != null && !string.IsNullOrWhiteSpace(P_0))

		{

			string[] array = P_0.Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

			if (array.Length != 0 && int.TryParse(array[0], out var result))

			{

				P_1.StatChangeDurationMilliseconds = result;

				P_1.StatChangeDurationTarget = ((array.Length > 1) ? PvfModelBase.StripBacktick(array[1]) : string.Empty);

			}

		}

	}



	private static List<StackableStatusIncreaseEntry> A(ScriptNode P_0, string P_1)

	{

		List<StackableStatusIncreaseEntry> list = new List<StackableStatusIncreaseEntry>();

		if (P_0 == null || P_0.Children.Count != 0)

		{

			return list;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			Match match = Regex.Match(dataItem.GetContent(P_1) ?? string.Empty, "^\\s*`?\\[(?<type>[^\\]\\r\\n]+)\\]`?(?<values>(?:\\s+-?\\d+)*)\\s*$");

			if (match.Success)

			{

				list.Add(new StackableStatusIncreaseEntry

				{

					EffectType = match.Groups["type"].Value.Trim(),

					Values = b(match.Groups["values"].Value)

				});

			}

		}

		return list;

	}



	private static List<StackableStatusIncreaseEntry> a(ScriptNode P_0, string P_1)

	{

		List<StackableStatusIncreaseEntry> list = new List<StackableStatusIncreaseEntry>();

		if (P_0 == null || P_0.Children == null)

		{

			return list;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			string text = A(child.Tag);

			if (!string.IsNullOrWhiteSpace(text))

			{

				list.Add(new StackableStatusIncreaseEntry

				{

					EffectType = text,

					Values = E(child, P_1)

				});

			}

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			Match match = Regex.Match(dataItem.GetContent(P_1) ?? string.Empty, "^\\s*`?\\[(?<type>[^\\]\\r\\n]+)\\]`?(?<values>(?:\\s+-?\\d+)*)\\s*$");

			if (match.Success)

			{

				string text2 = A(match.Groups["type"].Value);

				if (!string.IsNullOrWhiteSpace(text2))

				{

					list.Add(new StackableStatusIncreaseEntry

					{

						EffectType = text2,

						Values = b(match.Groups["values"].Value)

					});

				}

			}

		}

		return list;

	}



	private static string A(string P_0)

	{

		string text = PvfModelBase.StripBacktick(P_0 ?? string.Empty).Trim();

		if (text.Length >= 2 && text[0] == '[' && text[text.Length - 1] == ']')

		{

			text = text.Substring(1, text.Length - 2).Trim();

		}

		return text;

	}



	private static List<BoosterRewardEntry> B(ScriptNode P_0, string P_1)

	{

		List<BoosterRewardEntry> list = new List<BoosterRewardEntry>();

		if (P_0 == null)

		{

			return list;

		}

		int num = 0;

		foreach (ScriptNode child in P_0.Children)

		{

			num++;

			A(child, P_1, child.Tag, num, list, true);

		}

		return list;

	}



	private static List<BoosterRewardEntry> A(List<ScriptNode> P_0, string P_1)

	{

		List<BoosterRewardEntry> list = new List<BoosterRewardEntry>();

		if (P_0 == null)

		{

			return list;

		}

		int num = 0;

		foreach (ScriptNode item in P_0)

		{

			num++;

			foreach (ScriptNode child in item.Children)

			{

				A(child, P_1, child.Tag, num, list, false);

			}

		}

		return list;

	}



	private static List<BoosterRewardEntry> A(List<ScriptNode> P_0, List<ScriptNode> P_1, string P_2)

	{

		List<BoosterRewardEntry> list = new List<BoosterRewardEntry>();

		foreach (ScriptNode item in P_0 ?? new List<ScriptNode>())

		{

			List<int> list2 = b(item.GetContent(P_2));

			for (int i = 0; i + 1 < list2.Count; i += 2)

			{

				A(list, list2[i], list2[i + 1], 0);

			}

		}

		foreach (ScriptNode item2 in P_1 ?? new List<ScriptNode>())

		{

			List<int> list3 = b(item2.GetContent(P_2));

			for (int j = 0; j + 2 < list3.Count; j += 3)

			{

				A(list, list3[j], list3[j + 1], list3[j + 2]);

			}

		}

		return list;

	}



	private static void A(List<BoosterRewardEntry> P_0, int P_1, int P_2, int P_3)

	{

		if (P_1 > 0)

		{

			P_0.Add(new BoosterRewardEntry

			{

				RewardKind = "package",

				Group = 0,

				ItemId = P_1,

				Count = Math.Max(1, P_2),

				UsablePeriodDays = Math.Max(0, P_3)

			});

		}

	}



	private static List<BoosterRewardEntry> a(string P_0)

	{

		List<BoosterRewardEntry> list = new List<BoosterRewardEntry>();

		List<int> list2 = b(P_0);

		for (int i = 0; i + 2 < list2.Count; i += 3)

		{

			if (list2[i] >= 0)

			{

				list.Add(new BoosterRewardEntry

				{

					RewardKind = "upgradable legacy",

					Group = 0,

					ItemId = list2[i],

					Weight = Math.Max(0, list2[i + 1]),

					Count = Math.Max(1, list2[i + 2])

				});

			}

		}

		return list;

	}



	private static List<BoosterRewardEntry> B(string P_0)

	{

		List<BoosterRewardEntry> list = new List<BoosterRewardEntry>();

		List<int> list2 = b(P_0);

		for (int i = 0; i + 1 < list2.Count; i += 2)

		{

			if (list2[i] >= 0)

			{

				list.Add(new BoosterRewardEntry

				{

					RewardKind = "legacy",

					Group = 0,

					ItemId = list2[i],

					Weight = Math.Max(0, list2[i + 1]),

					Count = 1

				});

			}

		}

		return list;

	}



	private static List<BoosterRewardEntry> b(ScriptNode P_0, string P_1)

	{

		List<BoosterRewardEntry> list = new List<BoosterRewardEntry>();

		if (P_0 == null)

		{

			return list;

		}

		int num = 0;

		foreach (ScriptNode child in P_0.GetChildren("int data"))

		{

			num++;

			int count = list.Count;

			List<int> list2 = new List<int>();

			foreach (ScriptDataItem dataItem in child.DataItems)

			{

				list2.AddRange(b(dataItem.GetContent(P_1)));

			}

			if (list2.Count >= 7)

			{

				for (int i = 3; i + 3 < list2.Count; i += 4)

				{

					if (list2[i] > 0)

					{

						list.Add(new BoosterRewardEntry

						{

							RewardKind = "randombox",

							Group = num,

							ItemId = list2[i],

							Weight = Math.Max(0, list2[i + 1]),

							Count = Math.Max(1, list2[i + 2])

						});

					}

				}

			}

			if (list.Count == count && list2.Count >= 2 && list2[0] > 0)

			{

				list.Add(new BoosterRewardEntry

				{

					RewardKind = "randombox",

					Group = num,

					ItemId = list2[0],

					Weight = 10000,

					Count = Math.Max(1, list2[1])

				});

			}

		}

		return list;

	}



	private static List<RandomBoxRemovalItemEntry> C(ScriptNode P_0, string P_1)

	{

		List<RandomBoxRemovalItemEntry> list = new List<RandomBoxRemovalItemEntry>();

		if (P_0 == null)

		{

			return list;

		}

		List<int> list2 = new List<int>();

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			list2.AddRange(b(dataItem.GetContent(P_1)));

		}

		int num = 0;

		if (list2.Count >= 1 && list2.Count == 1 + list2[0] * 2)

		{

			num = 1;

		}

		for (int i = num; i + 1 < list2.Count; i += 2)

		{

			list.Add(new RandomBoxRemovalItemEntry

			{

				ItemId = list2[i],

				Count = Math.Max(0, list2[i + 1])

			});

		}

		return list;

	}



	private static void A(ScriptNode P_0, string P_1, string P_2, int P_3, List<BoosterRewardEntry> P_4, bool P_5)

	{

		if (P_0 == null)

		{

			return;

		}

		string text = c(P_0, P_1);

		if (P_5 && string.Equals(P_2, "charactor", StringComparison.OrdinalIgnoreCase))

		{

			A(P_0, P_1, P_2, P_3, text, P_4);

			{

				foreach (ScriptNode child in P_0.Children)

				{

					A(child, P_1, child.Tag, P_3, P_4, P_5);

				}

				return;

			}

		}

		List<int> list = new List<int>();

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			list.AddRange(b(dataItem.GetContent(P_1)));

		}

		if (P_5)

		{

			A(list, P_2, P_3, P_4);

		}

		else

		{

			a(list, P_2, P_3, P_4);

		}

		foreach (ScriptNode child2 in P_0.Children)

		{

			A(child2, P_1, child2.Tag, P_3, P_4, P_5);

		}

	}



	private static void A(List<int> P_0, string P_1, int P_2, List<BoosterRewardEntry> P_3)

	{

		if (P_0 == null || P_0.Count == 0)

		{

			return;

		}

		if ((string.Equals(P_1, "avatar", StringComparison.OrdinalIgnoreCase) || string.Equals(P_1, "special avatar", StringComparison.OrdinalIgnoreCase)) && P_0.Count >= 6 && (P_0.Count - 1) % 5 == 0)

		{

			int drawCount = Math.Max(1, P_0[0]);

			for (int i = 1; i + 4 < P_0.Count; i += 5)

			{

				if (P_0[i] > 0)

				{

					P_3.Add(new BoosterRewardEntry

					{

						RewardKind = P_1,

						Group = P_2,

						DrawCount = drawCount,

						ItemId = P_0[i],

						Weight = Math.Max(0, P_0[i + 1]),

						Count = Math.Max(1, P_0[i + 2])

					});

				}

			}

			return;

		}

		if (string.Equals(P_1, "broadcast", StringComparison.OrdinalIgnoreCase) && P_0.Count >= 5 && (P_0.Count - 1) % 4 == 0)

		{

			A(P_0, 1, 4, Math.Max(1, P_0[0]), P_1, P_2, P_3);

			return;

		}

		int drawCount2 = 1;

		int num = 0;

		if (P_0.Count >= 4 && (P_0.Count - 1) % 3 == 0)

		{

			drawCount2 = Math.Max(1, P_0[0]);

			num = 1;

		}

		for (int j = num; j + 2 < P_0.Count; j += 3)

		{

			if (P_0[j] > 0)

			{

				P_3.Add(new BoosterRewardEntry

				{

					RewardKind = P_1,

					Group = P_2,

					DrawCount = drawCount2,

					ItemId = P_0[j],

					Weight = Math.Max(0, P_0[j + 1]),

					Count = Math.Max(1, P_0[j + 2])

				});

			}

		}

	}



	private static void a(List<int> P_0, string P_1, int P_2, List<BoosterRewardEntry> P_3)

	{

		if (P_0 == null || P_0.Count == 0)

		{

			return;

		}

		if (string.Equals(P_1, "avatar", StringComparison.OrdinalIgnoreCase) && P_0.Count % 4 == 0)

		{

			for (int i = 0; i + 3 < P_0.Count; i += 4)

			{

				if (P_0[i] > 0)

				{

					P_3.Add(new BoosterRewardEntry

					{

						RewardKind = P_1,

						Group = P_2,

						ItemId = P_0[i],

						Count = Math.Max(1, P_0[i + 1])

					});

				}

			}

		}

		else if (string.Equals(P_1, "default select", StringComparison.OrdinalIgnoreCase))

		{

			int num = Math.Min(Math.Max(0, P_0[0]), P_0.Count - 1);

			for (int j = 0; j < num; j++)

			{

				int num2 = P_0[j + 1];

				if (num2 > 0)

				{

					P_3.Add(new BoosterRewardEntry

					{

						RewardKind = P_1,

						Group = P_2,

						ItemId = num2,

						Count = 1

					});

				}

			}

		}

		else

		{

			if (string.Equals(P_1, "random probability", StringComparison.OrdinalIgnoreCase) || P_1.StartsWith("booster equipment ", StringComparison.OrdinalIgnoreCase))

			{

				return;

			}

			bool flag = P_0.Count % 2 == 1;

			int num3 = (flag ? P_0[0] : P_2);

			for (int k = (flag ? 1 : 0); k + 1 < P_0.Count; k += 2)

			{

				if (P_0[k] > 0)

				{

					P_3.Add(new BoosterRewardEntry

					{

						RewardKind = P_1,

						Group = num3,

						ItemId = P_0[k],

						Count = Math.Max(1, P_0[k + 1])

					});

				}

			}

		}

	}



	private static void A(List<int> P_0, int P_1, int P_2, int P_3, string P_4, int P_5, List<BoosterRewardEntry> P_6)

	{

		for (int i = P_1; i + 2 < P_0.Count; i += P_2)

		{

			if (P_0[i] > 0)

			{

				P_6.Add(new BoosterRewardEntry

				{

					RewardKind = P_4,

					Group = P_5,

					DrawCount = P_3,

					ItemId = P_0[i],

					Weight = Math.Max(0, P_0[i + 1]),

					Count = Math.Max(1, P_0[i + 2])

				});

			}

		}

	}



	private static void A(ScriptNode P_0, string P_1, string P_2, int P_3, string P_4, List<BoosterRewardEntry> P_5)

	{

		List<decimal> list = new List<decimal>();

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			foreach (Match item in Regex.Matches(dataItem.GetContent(P_1) ?? string.Empty, "-?\\d+(?:\\.\\d+)?"))

			{

				if (decimal.TryParse(item.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var result))

				{

					list.Add(result);

				}

			}

		}

		if (list.Count < 3 || list.Count % 3 != 0)

		{

			return;

		}

		int num = 0;

		for (int i = 4; i + 1 < list.Count; i += 3)

		{

			int val = (decimal.GetBits(list[i])[3] >> 16) & 0x7F;

			num = Math.Max(num, val);

		}

		decimal num2 = 1m;

		for (int j = 0; j < num; j++)

		{

			num2 *= 10m;

		}

		int drawCount = Math.Max(1, decimal.ToInt32(decimal.Truncate(list[0])));

		for (int k = 3; k + 2 < list.Count; k += 3)

		{

			int num3 = decimal.ToInt32(decimal.Truncate(list[k]));

			if (num3 > 0)

			{

				P_5.Add(new BoosterRewardEntry

				{

					RewardKind = P_2,

					CharacterJobLabel = P_4,

					Group = P_3,

					DrawCount = drawCount,

					ItemId = num3,

					Weight = Math.Max(0, decimal.ToInt32(list[k + 1] * num2)),

					Count = Math.Max(1, decimal.ToInt32(decimal.Truncate(list[k + 2])))

				});

			}

		}

	}



	private static string c(ScriptNode P_0, string P_1)

	{

		if (P_0 == null || !string.Equals(P_0.Tag, "charactor", StringComparison.OrdinalIgnoreCase))

		{

			return null;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			Match match = Regex.Match(dataItem.GetContent(P_1) ?? string.Empty, "`?\\[(?<job>[^\\]]+)\\]`?");

			if (match.Success)

			{

				return match.Groups["job"].Value.Trim();

			}

		}

		return null;

	}



	private static List<int> b(string P_0)

	{

		List<int> list = new List<int>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return list;

		}

		foreach (Match item in Regex.Matches(P_0, "-?\\d+"))

		{

			if (int.TryParse(item.Value, out var result))

			{

				list.Add(result);

			}

		}

		return list;

	}



	private static List<string> D(ScriptNode P_0, string P_1)

	{

		List<string> list = new List<string>();

		if (P_0 == null || P_0.DataItems == null)

		{

			return list;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string text = dataItem.GetContent(P_1).Trim();

			MatchCollection matchCollection = Regex.Matches(text, "`([^`]*)`");

			if (matchCollection.Count > 0)

			{

				foreach (Match item in matchCollection)

				{

					string text2 = item.Groups[1].Value.Trim();

					if (!string.IsNullOrWhiteSpace(text2))

					{

						list.Add(text2);

					}

				}

			}

			else

			{

				string text3 = PvfModelBase.StripBacktick(text);

				if (!string.IsNullOrWhiteSpace(text3))

				{

					list.Add(text3);

				}

			}

		}

		return list;

	}



	private static void a(ScriptNode P_0, string P_1, StackableItemFile P_2)

	{

		if (P_0 != null && P_2 != null)

		{

			string firstDataContent = P_0.GetFirstDataContent(P_1);

			Match match = Regex.Match(firstDataContent ?? string.Empty, "`([^`]*)`");

			List<int> list = b(firstDataContent);

			if (match.Success)

			{

				P_2.ExpertJobOnlyType = match.Groups[1].Value.Trim();

			}

			if (list.Count > 0)

			{

				P_2.ExpertJobOnlyLevel = list[0];

			}

		}

	}



	private static void B(ScriptNode P_0, string P_1, StackableItemFile P_2)

	{

		if (P_0 != null && P_2 != null)

		{

			string firstDataContent = P_0.GetFirstDataContent(P_1);

			Match match = Regex.Match(firstDataContent ?? string.Empty, "`([^`]*)`");

			List<int> list = b(firstDataContent);

			if (match.Success)

			{

				P_2.DailyPurchaseLimitScope = match.Groups[1].Value.Trim();

			}

			if (list.Count > 0)

			{

				P_2.DailyPurchaseLimitCount = list[0];

			}

		}

	}



	private static List<AvatarSelectAbilityChangeEntry> d(ScriptNode P_0, string P_1)

	{

		List<AvatarSelectAbilityChangeEntry> list = new List<AvatarSelectAbilityChangeEntry>();

		if (P_0 == null || P_0.DataItems == null)

		{

			return list;

		}

		string text = null;

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string obj = dataItem.GetContent(P_1) ?? string.Empty;

			List<string> list2 = C(obj);

			List<int> list3 = b(obj);

			if (list3.Count == 0)

			{

				if (list2.Count > 0)

				{

					text = list2[0];

				}

			}

			else

			{

				list.Add(new AvatarSelectAbilityChangeEntry

				{

					SourceScope = ((list2.Count > 1) ? list2[0] : text),

					TargetScope = ((list2.Count > 1) ? list2[1] : ((list2.Count > 0) ? list2[0] : null)),

					AvatarGrade = list3[0],

					Param = ((list3.Count > 1) ? list3[1] : (-1))

				});

			}

		}

		return list;

	}



	private static List<string> C(string P_0)

	{

		List<string> list = new List<string>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return list;

		}

		foreach (Match item in Regex.Matches(P_0, "`?\\[(?<scope>[^\\]]+)\\]`?"))

		{

			string text = item.Groups["scope"].Value.Trim();

			if (!string.IsNullOrWhiteSpace(text))

			{

				list.Add("[" + text + "]");

			}

		}

		return list;

	}



	private static byte A(IEnumerable<string> P_0)

	{

		byte b = 0;

		if (P_0 == null)

		{

			return b;

		}

		foreach (string item in P_0)

		{

			b |= c(item);

		}

		return b;

	}



	private static byte c(string P_0)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return 0;

		}

		Match match = Regex.Match(P_0, "\\[\\s*([ABCDSM])\\s+socket\\s*\\]", RegexOptions.IgnoreCase);

		if (!match.Success || match.Groups.Count < 2)

		{

			return 0;

		}

		return char.ToUpperInvariant(match.Groups[1].Value[0]) switch

		{

			'A' => (byte)1,

			'B' => (byte)2,

			'C' => (byte)4,

			'D' => (byte)8,

			'S' => (byte)16,

			'M' => (byte)239,

			_ => (byte)0,

		};

	}



	private static List<int> E(ScriptNode P_0, string P_1)

	{

		return PvfScriptValueReader.a(P_0, P_1);

	}



	private static int A(List<int> P_0, int P_1)

	{

		if (P_0 != null)

		{

			foreach (int item in P_0)

			{

				if (item > 0)

				{

					return item;

				}

			}

		}

		return P_1;

	}



	private static UpgradeLimitCubeInfo e(ScriptNode P_0, string P_1)

	{

		if (P_0 == null)

		{

			return null;

		}

		UpgradeLimitCubeInfo upgradeLimitCubeInfo = new UpgradeLimitCubeInfo();

		if (!A(P_0.GetChild("A condition item"), P_1, true, upgradeLimitCubeInfo.ConditionItems) || !A(P_0.GetChild("B condition item"), P_1, false, upgradeLimitCubeInfo.AdditionalMaterials))

		{

			return null;

		}

		List<int> list = PvfScriptValueReader.a(P_0.GetChild("result item"), P_1);

		if (list.Count == 0 || list.Count % 3 != 0)

		{

			return null;

		}

		for (int i = 0; i < list.Count; i += 3)

		{

			int num = list[i];

			int num2 = list[i + 1];

			int num3 = list[i + 2];

			if (num <= 0 || num2 <= 0 || num2 > 32767 || num3 <= 0)

			{

				return null;

			}

			upgradeLimitCubeInfo.Results.Add(new LimitedCubeResultEntry

			{

				ItemId = num,

				ResultValue = (short)num2,

				Weight = num3

			});

		}

		return upgradeLimitCubeInfo;

	}



	private static bool A(ScriptNode P_0, string P_1, bool P_2, ICollection<LimitedCubeItemRequirement> P_3)

	{

		List<int> list = PvfScriptValueReader.a(P_0, P_1);

		if ((P_2 && list.Count == 0) || list.Count % 2 != 0)

		{

			return false;

		}

		for (int i = 0; i < list.Count; i += 2)

		{

			if (list[i] <= 0 || list[i + 1] <= 0)

			{

				return false;

			}

			P_3.Add(new LimitedCubeItemRequirement

			{

				ItemId = list[i],

				Count = list[i + 1]

			});

		}

		return true;

	}



	private static void b(ScriptNode P_0, string P_1, StackableItemFile P_2)

	{

		if (P_0 == null || P_0.DataItems == null || P_2 == null)

		{

			return;

		}

		bool flag = false;

		P_2.ActionTypeParams.Clear();

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string content = dataItem.GetContent(P_1);

			if (!flag)

			{

				Match match = Regex.Match(content, "`([^`]*)`");

				if (!match.Success)

				{

					continue;

				}

				P_2.ActionTypeName = match.Groups[1].Value.Trim();

				foreach (int item in b(content.Substring(match.Index + match.Length)))

				{

					P_2.ActionTypeParams.Add(item);

				}

				flag = true;

				continue;

			}

			foreach (int item2 in b(content))

			{

				P_2.ActionTypeParams.Add(item2);

			}

		}

	}



	private static EquipmentUpgradeTicketInfo F(ScriptNode P_0, string P_1)

	{

		EquipmentUpgradeTicketInfo equipmentUpgradeTicketInfo = new EquipmentUpgradeTicketInfo();

		if (P_0 == null || P_0.DataItems == null)

		{

			return equipmentUpgradeTicketInfo;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string content = dataItem.GetContent(P_1);

			Match match = Regex.Match(content, "`([^`]*)`");

			if (match.Success)

			{

				A(equipmentUpgradeTicketInfo, b(content.Substring(0, match.Index)));

				equipmentUpgradeTicketInfo.ApplyMode = match.Groups[1].Value.Trim();

				List<int> list = b(content.Substring(match.Index + match.Length));

				if (list.Count > 0)

				{

					equipmentUpgradeTicketInfo.ApplyValue = list[0];

				}

				if (list.Count > 1)

				{

					equipmentUpgradeTicketInfo.ExtraValues.AddRange(list.GetRange(1, list.Count - 1));

				}

				continue;

			}

			List<int> list2 = b(content);

			if (list2.Count >= 2 && equipmentUpgradeTicketInfo.TargetLevel < 0)

			{

				equipmentUpgradeTicketInfo.TargetLevel = list2[0];

				equipmentUpgradeTicketInfo.SuccessRatePercent = list2[1];

				if (list2.Count > 2)

				{

					equipmentUpgradeTicketInfo.ExtraValues.AddRange(list2.GetRange(2, list2.Count - 2));

				}

			}

			else if (list2.Count > 0)

			{

				equipmentUpgradeTicketInfo.ExtraValues.AddRange(list2);

			}

		}

		return equipmentUpgradeTicketInfo;

	}



	private static void A(EquipmentUpgradeTicketInfo P_0, List<int> P_1)

	{

		if (P_0 == null || P_1 == null || P_1.Count == 0)

		{

			return;

		}

		if (P_1.Count >= 2 && P_0.TargetLevel < 0)

		{

			P_0.TargetLevel = P_1[0];

			P_0.SuccessRatePercent = P_1[1];

			if (P_1.Count > 2)

			{

				P_0.ExtraValues.AddRange(P_1.GetRange(2, P_1.Count - 2));

			}

		}

		else

		{

			P_0.ExtraValues.AddRange(P_1);

		}

	}



	private static EnchantRandomUpgradeInfo f(ScriptNode P_0, string P_1)

	{

		EnchantRandomUpgradeInfo enchantRandomUpgradeInfo = new EnchantRandomUpgradeInfo();

		if (P_0 == null)

		{

			return enchantRandomUpgradeInfo;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			if (!(text == "er_grade"))

			{

				if (!(text == "er_slot"))

				{

					if (!(text == "er_seal"))

					{

						if (text == "er_enchant")

						{

							enchantRandomUpgradeInfo.EnchantEntries = G(child, P_1);

						}

					}

					else

					{

						enchantRandomUpgradeInfo.SealRestriction = H(child, P_1);

					}

				}

				else

				{

					enchantRandomUpgradeInfo.SlotRestriction = H(child, P_1);

				}

			}

			else

			{

				enchantRandomUpgradeInfo.RarityRestrictions = E(child, P_1);

			}

		}

		return enchantRandomUpgradeInfo;

	}



	private static ThreeChronicleEnchantInfo A(ScriptNode P_0, ScriptNode P_1, string P_2)

	{

		ThreeChronicleEnchantInfo threeChronicleEnchantInfo = new ThreeChronicleEnchantInfo();

		if (P_1 == null)

		{

			return threeChronicleEnchantInfo;

		}

		ScriptNode scriptNode = P_1.GetChild("probability") ?? P_0?.GetChild("probability");

		if (scriptNode != null)

		{

			threeChronicleEnchantInfo.Probabilities = E(scriptNode, P_2);

		}

		List<ScriptNode> list = new List<ScriptNode>();

		list.AddRange(P_1.GetChildren("check"));

		if (P_0 != null)

		{

			foreach (ScriptNode child in P_0.GetChildren("check"))

			{

				if (!list.Contains(child))

				{

					list.Add(child);

				}

			}

		}

		if (list.Count == 0)

		{

			return threeChronicleEnchantInfo;

		}

		foreach (ScriptNode item2 in list)

		{

			ThreeChronicleEnchantCheck threeChronicleEnchantCheck = new ThreeChronicleEnchantCheck();

			foreach (ScriptDataItem dataItem in item2.DataItems)

			{

				string text = dataItem.GetContent(P_2).Trim();

				MatchCollection matchCollection = Regex.Matches(text, "-?\\d+");

				foreach (Match item3 in matchCollection)

				{

					if (int.TryParse(item3.Value, out var result))

					{

						threeChronicleEnchantCheck.Values.Add(result);

					}

				}

				Match match = Regex.Match(text, "`(?<type>[^`]+)`");

				if (match.Success && threeChronicleEnchantCheck.EquipmentType == null)

				{

					threeChronicleEnchantCheck.EquipmentType = match.Groups["type"].Value.Trim();

				}

				else if (matchCollection.Count == 0)

				{

					string text2 = PvfModelBase.StripBacktick(text);

					if (!string.IsNullOrWhiteSpace(text2) && threeChronicleEnchantCheck.EquipmentType == null)

					{

						threeChronicleEnchantCheck.EquipmentType = text2.Trim();

					}

				}

			}

			foreach (ScriptNode child2 in item2.GetChildren("skill"))

			{

				if (child2.DataItems.Count == 0)

				{

					continue;

				}

				string text3 = string.Empty;

				foreach (ScriptDataItem dataItem2 in child2.DataItems)

				{

					text3 = text3 + " " + dataItem2.GetContent(P_2).Trim();

				}

				Match match2 = Regex.Match(text3, "^\\s*(?<optionNo>-?\\d+)\\s+`?\\[(?<job>[^\\]]+)\\]`?\\s+(?<skillId>-?\\d+)", RegexOptions.IgnoreCase);

				if (match2.Success && int.TryParse(match2.Groups["optionNo"].Value, out var result2) && result2 >= 0 && int.TryParse(match2.Groups["skillId"].Value, out var result3))

				{

					ThreeChronicleSkillOption item = new ThreeChronicleSkillOption

					{

						OptionNo = result2,

						Job = "[" + match2.Groups["job"].Value.Trim().ToLowerInvariant() + "]",

						SkillId = result3

					};

					threeChronicleEnchantCheck.Skills.Add(item);

					threeChronicleEnchantInfo.Skills.Add(item);

				}

			}

			threeChronicleEnchantInfo.Checks.Add(threeChronicleEnchantCheck);

		}

		return threeChronicleEnchantInfo;

	}



	private static List<EnchantRandomUpgradeEntry> G(ScriptNode P_0, string P_1)

	{

		List<EnchantRandomUpgradeEntry> list = new List<EnchantRandomUpgradeEntry>();

		List<int> list2 = E(P_0, P_1);

		int num = 0;

		if (list2.Count > 0 && list2.Count == 1 + list2[0] * 2)

		{

			num = 1;

		}

		for (int i = num; i + 1 < list2.Count; i += 2)

		{

			list.Add(new EnchantRandomUpgradeEntry

			{

				TargetLevel = list2[i],

				SuccessWeight = list2[i + 1]

			});

		}

		return list;

	}



	private static List<AmplificationRandomValueEntry> g(ScriptNode P_0, string P_1)

	{

		List<AmplificationRandomValueEntry> list = new List<AmplificationRandomValueEntry>();

		List<int> list2 = E(P_0, P_1);

		for (int i = 0; i + 1 < list2.Count; i += 2)

		{

			if (list2[i] >= 0 && list2[i + 1] > 0)

			{

				list.Add(new AmplificationRandomValueEntry

				{

					UpgradeLevel = list2[i],

					Weight = list2[i + 1]

				});

			}

		}

		return list;

	}



	private static int H(ScriptNode P_0, string P_1)

	{

		List<int> list = E(P_0, P_1);

		if (list.Count <= 0)

		{

			return -1;

		}

		return list[0];

	}



	private static EquipmentLevelEmancipateInfo h(ScriptNode P_0, string P_1)

	{

		EquipmentLevelEmancipateInfo equipmentLevelEmancipateInfo = new EquipmentLevelEmancipateInfo();

		if (P_0 == null)

		{

			return equipmentLevelEmancipateInfo;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			if (!(text == "probability"))

			{

				if (!(text == "equipment upgrade level"))

				{

					if (!(text == "equipment condition"))

					{

						if (text == "ignore index")

						{

							equipmentLevelEmancipateInfo.IgnoreIndexes = E(child, P_1);

						}

					}

					else

					{

						equipmentLevelEmancipateInfo.Condition = I(child, P_1);

					}

				}

				else

				{

					equipmentLevelEmancipateInfo.UpgradeLevel = H(child, P_1);

				}

			}

			else

			{

				List<int> list = E(child, P_1);

				for (int i = 0; i + 1 < list.Count; i += 2)

				{

					equipmentLevelEmancipateInfo.Probabilities.Add(new EquipmentLevelEmancipateProbability

					{

						MaximumLevel = list[i],

						Weight = list[i + 1]

					});

				}

			}

		}

		return equipmentLevelEmancipateInfo;

	}



	private static EquipmentLevelEmancipateCondition I(ScriptNode P_0, string P_1)

	{

		EquipmentLevelEmancipateCondition equipmentLevelEmancipateCondition = new EquipmentLevelEmancipateCondition();

		if (P_0 == null)

		{

			return equipmentLevelEmancipateCondition;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			if (!(text == "rarity"))

			{

				if (!(text == "minimum level"))

				{

					if (text == "maximum level")

					{

						equipmentLevelEmancipateCondition.MaximumLevel = H(child, P_1);

					}

				}

				else

				{

					equipmentLevelEmancipateCondition.MinimumLevel = H(child, P_1);

				}

			}

			else

			{

				equipmentLevelEmancipateCondition.Rarities = E(child, P_1);

			}

		}

		if (equipmentLevelEmancipateCondition.MaximumLevel < 0)

		{

			equipmentLevelEmancipateCondition.MaximumLevel = a(P_0.GetContent(P_1), "maximum level");

		}

		return equipmentLevelEmancipateCondition;

	}



	private static int a(string P_0, string P_1)

	{

		if (string.IsNullOrWhiteSpace(P_0) || string.IsNullOrWhiteSpace(P_1))

		{

			return -1;

		}

		Match match = Regex.Match(P_0, "(?im)^\\s*\\[" + Regex.Escape(P_1) + "\\]\\s*\\r?\\n\\s*(?<value>-?\\d+)");

		if (!match.Success || !int.TryParse(match.Groups["value"].Value, out var result))

		{

			return -1;

		}

		return result;

	}



	private static List<int> i(ScriptNode P_0, string P_1)

	{

		List<int> list = new List<int>();

		if (P_0 == null)

		{

			return list;

		}

		foreach (ScriptNode child in P_0.GetChildren("enchant index"))

		{

			int num = PvfModelBase.ParseInt(child.GetFirstDataContent(P_1));

			if (num >= 0 && !list.Contains(num))

			{

				list.Add(num);

			}

		}

		return list;

	}

}

