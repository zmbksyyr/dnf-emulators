using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{

	private const uint ParadoxTownId = 238u;

	private const uint ParadoxMainAreaId = 1u;

	private const ushort ParadoxSafeX = 745;

	private const ushort ParadoxSafeY = 244;

	private const int OrdinaryMonsterBaseline = 10000;

	private long _raidBattleSequence;

	private readonly SqliteCharacterStore _characters;

	private readonly Cn115Progression _progression;

	private readonly PvfQuestRewards _rewards;

	private readonly Cn115BootstrapOptions _options;

	private readonly IProtocolLog _log;

	private readonly Cn115QuestRuntime? _runtime;

	private readonly PvfOrdinaryRewards? _ordinaryRewards;

	private readonly Cn115Inventory? _inventory;

	private readonly PvfTownCatalog? _towns;

	private readonly uint _teleportSkin;

	private readonly PvfAbyssRewards? _abyssRewards;

	private readonly Cn115WeiyangRuntime? _weiyang;

	public static readonly ushort[] OpCodes = new ushort[61]
	{
		2366, 2367, 2368, 2369, 2370, 2371, 2468, 2469, 2470, 2500,
		15, 16, 35, 36, 37, 39, 42, 43, 45, 46,
		69, 70, 71, 72, 132, 191, 33, 449, 450, 1519,
		1584, 1893, 1894, 1417, 1418, 1426, 1783, 462, 2262, 2062,
		2059, 2293, 2393, 2394, 2395, 2396, 2397, 2398, 2399, 2400,
		2406, 2420, 2433, 2434, 2302, 2303, 1944, 1945, 1895, 1896,
		1897
	};

	internal Func<GameConnectionState, ushort, ReadOnlyMemory<byte>, CancellationToken, Task<bool>>? MichaelaFieldRequest { get; set; }

	public Cn110ParadoxBattlesR26? ParadoxBattles { get; set; }

	public Cn110MercenaryGroupService? MercenaryGroup { get; set; }

	public Func<long, bool>? HasUnclaimedBufferRentalReward { get; set; }

	public Func<long, long, Cn110ParadoxCommandsR25.Command, string>? ParadoxTownBoard { get; set; }

	public Func<long, long, int?, int, int, Cn110ParadoxCommandsR25.Discovery>? ParadoxDiscover { get; set; }

	public Cn110TunerAdmission? TunerAdmission { get; set; }

	public Cn115EndkeeperOmen? EndkeeperOmen { get; set; }

	public Cn115Conquest115Preparation? Conquest115 { get; set; }

	public Cn115ArbitratorPreparation? Arbitrator { get; set; }

	public Cn115AsrahanLibraryPreparation? AsrahanLibrary { get; set; }

	public Cn115AsrahanPrePreparation? AsrahanPre { get; set; }

	public Cn115AsrahanScriptoriumPreparation? AsrahanScriptorium { get; set; }

	public Cn115AssaultPreparation? Assault { get; set; }

	public Cn115BlackPurgatoryPreparation? BlackPurgatory { get; set; }

	public Cn115BlackPurgatoryChannel? BlackPurgatoryChannel { get; set; }

	public Cn115CastlePreparation? Castle { get; set; }

	public IReadOnlyList<QuestAdventureProfile> Profiles { get; }

	public IReadOnlyList<QuestAdventureProfile> OrdinaryProfiles { get; }

	public Cn115DungeonSettlement? Settlement { get; set; }

	public Cn115ActivityEvents? WeeklyActivity { get; set; }

	public Cn115FameMaximumStore? FameMaximum { get; set; }

	public Cn115BoostUpTraining? Training { get; set; }

	public Cn115AiCompanionService? AiCompanions { get; set; }

	public Cn115DungeonLife? DungeonLife { get; set; }

	public Cn115Marriage? Marriage { get; set; }
	public Func<GameConnectionState, ushort, byte[], CancellationToken, Task>? ReleasePreviousOtherGroup { get; set; }

	public PvfOrdinaryRewards? OrdinaryRewards => _ordinaryRewards;

	public Cn115SpecEvents? SpecEvents { get; set; }

	public Cn115PassEvents? Passes { get; set; }

	public Cn115Odyssey? Odyssey { get; set; }

	public Cn115ExplorerClub? ExplorerClub { get; set; }

	public Cn115Fatigue? Fatigue { get; set; }

	public Cn110OrdinaryFatigue? OrdinaryFatigue { get; set; }

	public Cn115OrdinaryCards? OrdinaryCards { get; set; }

	public Cn110Subjugation? Subjugation { get; set; }

	public Func<uint, Cn115SpecialGroundRewards>? SeaGroundRewards { get; set; }

	public Cn110OrdinaryTournament? OrdinaryTournament { get; set; }

	public Cn115GmDropRules? GmDrops { get; set; }

	public Cn115DazzlementPreparation? Dazzlement { get; set; }

	public SemaphoreSlim? OperationGate { get; set; }

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	// A Quest == 0 profile alone is not proof of a standalone ordinary run.
	internal static bool IsOrdinarySoloRevive(QuestAdventureState run) =>
		run.OrdinaryPartyR175 == null && run.OrdinaryClock != null && run.Abyss == null &&
		Cn110OrdinaryEntriesR98.TryGetValue(run, out var entry) && entry.Mode == 0 && !entry.Practice &&
		!Cn110SpecialSharedRunsR118.TryGetValue(run, out _);

	public TimeSpan ElevatorInterval { get; set; } = TimeSpan.FromSeconds(15L);

	public Cn115GravePreparation? Grave { get; set; }

	public Cn115GriefPreparation? Grief { get; set; }

	public Cn115InflorescencePreparation? Inflorescence { get; set; }

	public Cn115LegacyHell? LegacyHell { get; set; }

	public Cn115LegionPreparation? Legions { get; set; }

	public Cn115MeisterPreparation? Meister { get; set; }

	public Cn115OculusPreparation? Oculus { get; set; }

	public Cn115OculusChannel? OculusChannel { get; set; }

	public Cn115OriginPreparation? Origin { get; set; }

	public Cn115SpecialChannelTown? SpecialChannelTown { get; set; }

	public Cn115RaidPreparation? Raids { get; set; }

	public Cn115RubyCursePreparation? RubyCurse { get; set; }

	public List<Cn115SeonPreparation> Seon { get; } = new List<Cn115SeonPreparation>();

	public Cn115SpiritHeavenPreparation? SpiritHeaven { get; set; }

	public Cn115StormPreparation? Storm { get; set; }

	public Cn115TayberrsPreparation? Tayberrs { get; set; }

	public Cn115TotalWarPreparation? TotalWar { get; set; }

	public TimeSpan TournamentRefreshInterval { get; set; } = TimeSpan.FromSeconds(1L);

	public Cn115WatcherPreparation? Watcher { get; set; }

	public Cn115Wisdom? Wisdom { get; set; }

	internal TimeSpan AiCompanionColdStartTagDoneDelay { get; set; } = TimeSpan.FromMilliseconds(1500L);

	internal async Task MoveMichaelaField(GameConnectionState c, QuestAdventureState scene, byte[] body, CancellationToken ct)
	{
		if (!scene.Loaded || body.Length != 128 || body[10] != 0)
		{
			return;
		}
		QuestAdventureRoom currentRoom = scene.CurrentRoom;
		int x = body[0];
		int y = body[1];
		int num = Array.FindIndex(scene.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
		if (num < 0 || num == scene.Room)
		{
			return;
		}
		int num2 = x - currentRoom.Map.Prefix[0];
		int num3 = y - currentRoom.Map.Prefix[1];
		(int, int, int) tuple;
		switch (num2)
		{
		case -1:
			if (num3 != 0)
			{
				goto default;
			}
			tuple = (4, 1, 0);
			break;
		case 1:
			if (num3 != 0)
			{
				goto default;
			}
			tuple = (1, 4, 1);
			break;
		case 0:
			if (num3 != -1)
			{
				if (num3 != 1)
				{
					goto default;
				}
				tuple = (8, 2, 3);
				break;
			}
			tuple = (2, 8, 2);
			break;
		default:
			tuple = (0, 0, 0);
			break;
		}
		(int, int, int) tuple2 = tuple;
		int item = tuple2.Item1;
		int item2 = tuple2.Item2;
		int item3 = tuple2.Item3;
		bool num4 = item != 0 && (currentRoom.Doors & item) != 0 && (scene.Profile.Rooms[num].Doors & item2) != 0;
		bool flag = currentRoom.WarpTargets.Any((int[] w) => w != null && w.Length == 2 && w[0] == x && w[1] == y);
		if (num4 || flag)
		{
			bool flag2 = (scene.Profile.MoveMapEvenEnemy || scene.Profile.IndividualMapMovement) | flag;
			if (RoomClear(scene) || flag2)
			{
				byte[] array = MoveMapCn115.Placement(body);
				bool flag3 = ((ReadOnlySpan<byte>)array.AsSpan()).IndexOfAnyExcept((byte)0) >= 0;
				scene.EntryDirection = (flag ? ((byte?)null) : new byte?((byte)item3));
				scene.Room = num;
				await InstallRoom(c, scene, ct, 0, null, forceFull: false, flag3 ? array : null);
			}
		}
	}

	internal static bool IsMichaelaRoomClearR32(QuestAdventureState scene)
	{
		return RoomClear(scene);
	}

	internal async Task MoveMichaelaFieldToLocationAsync(GameConnectionState c, QuestAdventureState scene, int targetRoom, CancellationToken ct)
	{
		scene.EntryDirection = 0;
		scene.Room = targetRoom;
		scene.Dead.Clear();
		await InstallRoom(c, scene, ct, 0);
	}

	internal async Task ForceClearMichaelaRouteR32Async(GameConnectionState c, QuestAdventureState scene, CancellationToken ct)
	{
		if (c.QuestAdventure == scene && scene.Loaded && !scene.Clear && RoomClear(scene))
		{
			scene.ClearedPhysicalRooms.Add(scene.Room);
			await TryClear(c, scene, ct);
			if (!scene.Clear)
			{
				scene.Clear = true;
				await Send(c, 0, 31, Convert.FromHexString(scene.Profile.ClearHex), ct);
			}
		}
	}

	internal async Task TryClearMichaelaFieldR1739(GameConnectionState c, QuestAdventureState scene, CancellationToken ct)
	{
		if (c.QuestAdventure == scene && scene.Loaded && !scene.Clear && RoomClear(scene))
		{
			scene.ClearedPhysicalRooms.Add(scene.Room);
			if ((scene.Profile.AlternativeClearMaps.Length != 0) ? scene.Profile.AlternativeClearMaps.Contains(scene.CurrentRoom.Map.MapId) : (scene.Room == scene.Profile.Rooms.Length - 1))
			{
				await TryClear(c, scene, ct);
			}
		}
	}

	public async Task SyncMercenaryStateAsync(GameConnectionState c, CharacterRecord player, CancellationToken ct)
	{
		LogicalSession.IdentityStamp owner = c.Session.ReadIdentity();
		if (owner.Account != player.AccountId || owner.Character != player.Id || !c.Session.Owns(owner))
		{
			return;
		}
		if (MercenaryGroup != null)
		{
			Cn110MercenaryGroupService.Snapshot snapshot = MercenaryGroup.EvaluateAccount(player.AccountId, c.Cn115ServerNo);
			await Send(c, 0, 2846, Cn110MercenaryGroupService.EncodePowerCheckN2846(snapshot), ct);
			if (!c.Session.Owns(owner))
			{
				return;
			}
			await Send(c, 0, 2841, Cn110MercenaryGroupService.EncodeBoundCharactersN2841(), ct);
			if (!c.Session.Owns(owner))
			{
				return;
			}
		}
		if (HasUnclaimedBufferRentalReward != null)
		{
			byte b = (HasUnclaimedBufferRentalReward(player.AccountId) ? ((byte)1) : ((byte)0));
			await Send(c, 0, 2847, new byte[1] { b }, ct);
		}
	}

	public async Task ShowParadoxTownBoard(GameConnectionState c, CharacterRecord player, CancellationToken ct)
	{
		if (ParadoxTownBoard == null || c.QuestTownId != 238 || c.QuestTownArea > 1 || c.QuestAdventure != null)
		{
			return;
		}
		c.QuestDungeonMenu = false;
		LogicalSession.IdentityStamp owner = c.Session.ReadIdentity();
		if (owner.Account != player.AccountId || owner.Character != player.Id || !c.Session.Owns(owner))
		{
			return;
		}
		await Cn110ParadoxActivityProgressR57.ChannelEnteredAsync(SpecEvents, _log, c, player, ct);
		if (!c.Session.Owns(owner))
		{
			return;
		}
		ParadoxTownBoard(player.AccountId, player.Id, new Cn110ParadoxCommandsR25.Command('v'));
		if (!(await ResumeCommittedParadoxSettlementR1763Async(c, player, owner, ct)) && ParadoxBattles != null && c.Session.Owns(owner))
		{
			int num = ParadoxBattles.CurrentRegion(player.AccountId, player.Id);
			if ((num < 0 || num > 255) ? true : false)
			{
				throw new InvalidDataException("Paradox region is outside native range");
			}
			await SendParadoxProjectionSequenceR1748Async(c, player.AccountId, player.Id, 0, owner, null, ct);
		}
	}

	public async Task<string> ParadoxNode(GameConnectionState c, CharacterRecord player, Cn110ParadoxCommandsR25.Command command, CancellationToken ct)
	{
		return await ParadoxNode(c, player, command, ct, null);
	}

	internal async Task<string> ParadoxNode(GameConnectionState c, CharacterRecord player, Cn110ParadoxCommandsR25.Command command, CancellationToken ct, byte[]? entryRelics)
	{
		Cn110ParadoxBattlesR26 battles = ParadoxBattles;
		LogicalSession.IdentityStamp ownerR680 = c.Session.ReadIdentity();
		if (battles == null || c.QuestAdventure != null || c.QuestDungeonMenu || c.PendingTownTeleport.HasValue || (command.Action == 'e' && (c.QuestTownId != 238 || c.QuestTownArea > 1)) || ownerR680.Account != player.AccountId || ownerR680.Character != player.Id || !c.Session.Owns(ownerR680))
		{
			return "当前无法进入迷宫。";
		}
		QuestAdventureState prepaidRunR460 = null;
		QuestAdventureProfile profile;
		Cn110ParadoxBattlesR26.Battle battle;
		try
		{
			if (command.Action == 'r')
			{
				return battles.Preview(player.AccountId, player.Id, command.Area, command.Cell);
			}
			if (command.Action == 'q')
			{
				return $"本业务日账号讨伐余额 {battles.HuntQuota(player.AccountId, player.Id, Clock.GetUtcNow())}。";
			}
			if (command.Action == 'x')
			{
				return battles.Abandon(player.AccountId, player.Id);
			}
			if (command.Action == 'c')
			{
				return $"迷宫{command.Area + 1}区" + battles.Cleared(player.AccountId, player.Id, command.Area);
			}
			if (!player.TutorialCompleted)
			{
				return "请先完成角色序章再进入迷宫战斗。";
			}
			if (command.Action == 'h')
			{
				if (c.QuestTownId != 38 || c.QuestTownArea != 0 || (SpecialChannelTown?.Matches(c) ?? false))
				{
					return "请在普通频道的艾尔文防线城镇发起讨伐。";
				}
				if (_inventory == null || Fatigue == null)
				{
					return "讨伐角色数据暂不可用。";
				}
				return battles.Hunt(player.AccountId, player.Id, _inventory.Fame(player), Fatigue, Clock.GetUtcNow());
			}
			if (Conquest115 != null)
			{
				await Conquest115.ReleaseDisconnectedSoloRunAsync(c, "paradox-entry", ct).ConfigureAwait(continueOnCapturedContext: false);
				if (!c.Session.Owns(ownerR680))
				{
					return "角色连接已切换，请重试。";
				}
			}
			SavedSpecialDungeon savedSpecialDungeon = SpecialRuleStoreR151?.Find(player.AccountId, player.Id);
			if ((object)savedSpecialDungeon != null && !savedSpecialDungeon.Closed)
			{
				string text = savedSpecialDungeon.Content switch
				{
					"final-trial" => "仰星天阶（最后的试炼）", 
					"apostate-castle" => "叛教者城堡", 
					"azure-main" => "蔚蓝号", 
					"grand-turtle-library" => "星座灵龟大书库", 
					"moon-lake" => "沉月湖", 
					"temple-of-death" => "幽冥之女神殿", 
					"nightmare-weekly" => "噩梦循环", 
					"nightmare-challenge" => "噩梦循环(挑战)", 
					"ember-resistance" => "余烬之抵抗", 
					"world-boss" => "世界领主：感染地", 
					"dream-tower" => "梦境之塔", 
					_ => savedSpecialDungeon.Content, 
				};
				_log.Write(ProtocolLogLevel.Warn, "PARADOX", "Paradox entry blocked by active special run content=" + savedSpecialDungeon.Content + " runId=" + savedSpecialDungeon.RunId, c.ConnectionId);
				return "角色当前仍有未完成的特殊副本（" + text + "），请先返回原频道完成或放弃后再进入迷宫。";
			}
			Cn110ParadoxBattlesR26.Plan plan = battles.Prepare(player.AccountId, player.Id, command.Area, command.Cell);
			if (player.Level < plan.Profile.MinimumLevel)
			{
				return $"迷宫节点要求等级 {plan.Profile.MinimumLevel}。";
			}
			profile = RemapActors(c, plan.Profile.SelectDifficulty(0), player.Id);
			if (profile == null)
			{
				return "战斗对象编号不足，请重连后再试。";
			}
			ct.ThrowIfCancellationRequested();
			Cn115DungeonEntry paidSelectionR460 = new Cn115DungeonEntry(profile.Id, profile.Quest, profile.Difficulty, 0);
			string paidRulesR460 = PaidDungeonRulesHashR159(profile, "paradox");
			battle = battles.Admit(player.AccountId, player.Id, plan, out var activityTicket, (Cn110ParadoxBattlesR26.Battle candidate) =>
			{
				prepaidRunR460 = new QuestAdventureState(profile)
				{
					RunId = candidate.Entry.Token.ToString("N"),
					ParadoxBattle = candidate
				};
				return new AdventureCheckpoint(prepaidRunR460.RunId, -1L, prepaidRunR460.CapturePaidDungeonR159(player.AccountId, player.Id, paidSelectionR460.Mode, paidSelectionR460.Practice, paidRulesR460));
			}, entryRelics);
			if (activityTicket.HasValue)
			{
				await Cn110ParadoxActivityProgressR57.TicketConsumedAsync(SpecEvents, _log, c, player, activityTicket.Value, battle.Entry.Token, ct);
				if (!c.Session.Owns(ownerR680))
				{
					return "角色连接已切换，迷宫场次已保留。";
				}
			}
		}
		catch (InvalidDataException ex)
		{
			return ex.Message;
		}
		catch (Exception ex2) when ((ex2 is IOException || ex2 is ArgumentException || ex2 is InvalidOperationException || ex2 is KeyNotFoundException || ex2 is PvfFormatException || ex2 is IndexOutOfRangeException || ex2 is FormatException || ex2 is OverflowException || ex2 is SqliteException) ? true : false)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", $"ParadoxNode action={command.Action} area={command.Area} cell={command.Cell} failed ({ex2.GetType().Name}): {ex2.Message}", c.ConnectionId);
			return "迷宫资源或存档暂不可用。";
		}
		QuestAdventureState run = prepaidRunR460 ?? new QuestAdventureState(profile)
		{
			ParadoxBattle = battle
		};
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		c.PendingNpcRangeCallbacks.Clear();
		c.QuestAdventure = run;
		RememberParadoxRecoveryR121(c, player, run);
		RememberDurablePaidRecoveryR159(c, player, run, new Cn115DungeonEntry(run.Profile.Id, run.Profile.Quest, run.Profile.Difficulty, 0));
		if (!CurrentR())
		{
			return "角色连接已切换，迷宫场次已保留。";
		}
		await EnterDungeonGateAsync(c, player, ct);
		if (!CurrentR())
		{
			return "角色连接已切换，迷宫场次已保留。";
		}
		await Send(c, 0, 27, Convert.FromHexString(profile.SelectionHex), ct);
		if (!CurrentR())
		{
			return "角色连接已切换，迷宫场次已保留。";
		}
		await SendDungeonUserStateAsync(c, player.Id, ct);
		if (!CurrentR())
		{
			return "角色连接已切换，迷宫场次已保留。";
		}
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		if (!CurrentR())
		{
			return "角色连接已切换，迷宫场次已保留。";
		}
		await InstallRoom(c, run, ct, 0);
		if (!CurrentR())
		{
			return "角色连接已切换，迷宫场次已保留。";
		}
		await SendDungeonUserStateAsync(c, player.Id, ct);
		if (!CurrentR())
		{
			return "角色连接已切换，迷宫场次已保留。";
		}
		return $"进入迷宫{command.Area + 1}区{command.Cell}格。";
		bool CurrentR()
		{
			if (c.Session.Owns(ownerR680) && c.QuestAdventure == run)
			{
				return !c.Disconnected.IsCancellationRequested;
			}
			return false;
		}
	}

	private static void PlaceParadoxReturnTown(GameConnectionState c, QuestAdventureState? run)
	{
		if (!(run?.ParadoxBattle == null))
		{
			c.QuestTownId = 238u;
			c.QuestTownArea = 1u;
			c.QuestTownX = 745;
			c.QuestTownY = 244;
		}
	}

	internal static byte[] BuildParadoxRewardsPayload(QuestAdventureState run)
	{
		Cn110ParadoxBattlesR26.Prize prize = run.ParadoxBattle.Prize;
		if (prize.Item == 0)
		{
			return DungeonRewardsCn115.NoCardCompletion(0u, 0u);
		}
		return DungeonRewardsCn115.FreeCards(Convert.FromHexString(run.Profile.RewardsHex), 0u, 0u, DungeonRewardsCn115.EnsureLeadingGoldPerSeat(new _003C_003Ez__ReadOnlySingleElementList<DungeonRewardsCn115.FreeCard>(new DungeonRewardsCn115.FreeCard(0, prize.Item, prize.Count, new byte[21]))));
	}

	private async Task<bool> SettleParadox(GameConnectionState c, CharacterRecord player, QuestAdventureState run, CancellationToken ct)
	{
		Cn110ParadoxBattlesR26.Battle battle = run.ParadoxBattle;
		if (!run.Loaded || !run.Clear || battle.Entry.Character != player.Id || battle.Entry.Account != player.AccountId)
		{
			return true;
		}
		LogicalSession.IdentityStamp ownerR680 = c.Session.ReadIdentity();
		if (!CurrentR())
		{
			return true;
		}
		Cn110PaidSettlementDeliveryReceiptR240 deliveryR1753 = BeginPaidSettlementDeliveryR1753(c, player, run);
		bool deliveredToBag = false;
		bool overflowedToMail = false;
		if (!run.Settled)
		{
			try
			{
				long now = Clock.GetUtcNow().ToUnixTimeSeconds();
				Cn110ParadoxBattleStoreR26.CompleteResult completeResult = Cn110ParadoxBattleStoreR26.CompleteResult.Invalid;
				if (ParadoxBattles != null)
				{
					if (battle.Prize.Item != 0 && _inventory != null)
					{
						for (int i = 0; i < 3; i++)
						{
							Cn115StackGrantPlanner.Plan plan = _inventory.PlanStackableReward(player, battle.Prize.Item, battle.Prize.Count);
							if (plan == null)
							{
								completeResult = ParadoxBattles.CompleteWithDelivery(battle, now, null);
								overflowedToMail = completeResult == Cn110ParadoxBattleStoreR26.CompleteResult.Committed;
								break;
							}
							completeResult = ParadoxBattles.CompleteWithDelivery(battle, now, new Cn110ParadoxBattleStoreR26.BagDelivery(plan.NewItems, plan.Updates));
							if (completeResult != Cn110ParadoxBattleStoreR26.CompleteResult.InventoryConflict)
							{
								deliveredToBag = completeResult == Cn110ParadoxBattleStoreR26.CompleteResult.Committed;
								break;
							}
						}
						if (completeResult == Cn110ParadoxBattleStoreR26.CompleteResult.InventoryConflict)
						{
							completeResult = ParadoxBattles.CompleteWithDelivery(battle, now, null);
							overflowedToMail = completeResult == Cn110ParadoxBattleStoreR26.CompleteResult.Committed;
						}
					}
					else
					{
						completeResult = ParadoxBattles.CompleteWithDelivery(battle, now, null);
						overflowedToMail = battle.Prize.Item != 0 && completeResult == Cn110ParadoxBattleStoreR26.CompleteResult.Committed;
					}
				}
				if ((uint)(completeResult - 1) > 1u)
				{
					await Send(c, 0, 488, Cn110RaidWave3.Notice("本次节点挑战已失效。"), ct);
					return true;
				}
				run.Settled = true;
				run.ClearGold = 0u;
				SaveDurablePaidRecoveryR159(run);
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is SqliteException || ex is IOException) ? true : false)
			{
				await Send(c, 0, 488, Cn110RaidWave3.Notice("结算暂未完成，请检查背包或邮箱剩余空间后重试。"), ct);
				return true;
			}
			await NotifyCn110ContentCompletionAsync(c, player.AccountId, player.Id, run, "paradox", ct);
			if (!CurrentR())
			{
				return true;
			}
		}
		await Cn110ParadoxActivityProgressR57.DungeonClearedAsync(SpecEvents, _log, c, player, battle.Entry.Token, ct);
		if (!CurrentR())
		{
			return true;
		}
		byte[] array = Convert.FromHexString(run.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)player.Id));
		await Send(c, 0, 34, array, ct);
		if (!CurrentR())
		{
			return true;
		}
		await Send(c, 0, 35, BuildParadoxRewardsPayload(run), ct, compressed: true);
		if (!CurrentR())
		{
			return true;
		}
		if (deliveredToBag && _inventory != null)
		{
			await _inventory.SendBagsAsync(c, player, ct);
			if (!CurrentR())
			{
				return true;
			}
		}
		else if (overflowedToMail)
		{
			c.MailPollAt = 0L;
		}
		string text = null;
		if (battle.Prize.Relic)
		{
			text = "已发掘遗物，返回迷宫界面即可查看并选择。";
		}
		else if (battle.Prize.HuntCredit > 0)
		{
			text = "偏离的千海之天通关，本业务日账号讨伐额度 +1。";
		}
		else if (battle.Prize.Item == 0)
		{
			text = $"迷宫补给：中心券 +{battle.Prize.Center}，支线券 +{battle.Prize.Side}，调查券 +{battle.Prize.Discovery}。";
		}
		else if (overflowedToMail)
		{
			text = ((_inventory != null) ? $"背包已满，迷宫奖励已寄至邮箱：{battle.Prize.Item} ×{battle.Prize.Count}{(battle.Prize.FixedRarity ? "（固定稀有度）" : "")}。" : $"迷宫奖励已寄至邮箱：{battle.Prize.Item} ×{battle.Prize.Count}{(battle.Prize.FixedRarity ? "（固定稀有度）" : "")}。");
		}
		if (text != null)
		{
			await Send(c, 0, 488, Cn110RaidWave3.Notice(text), ct);
			if (!CurrentR())
			{
				return true;
			}
		}
		FinishPaidSettlementDeliveryR1753(c, player, run, deliveryR1753);
		return true;
		bool CurrentR()
		{
			if (ownerR680.Account == player.AccountId && ownerR680.Character == player.Id && c.Session.Owns(ownerR680) && c.QuestAdventure == run)
			{
				return !c.Disconnected.IsCancellationRequested;
			}
			return false;
		}
	}

	private async Task<bool> HandleParadoxInvestigationInfoAsync(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, byte[] keys, CancellationToken ct)
	{
		LogicalSession.IdentityStamp expected = connection.Session.ReadIdentity();
		if (expected.Account != character.AccountId || expected.Character != character.Id || !connection.Session.Owns(expected))
		{
			return true;
		}
		int length = frame.Length;
		bool flag = ((length == 21 || length == 29) ? true : false);
		if (!flag || connection.QuestAdventure != null || connection.QuestDungeonMenu || connection.QuestTownId != 238 || connection.QuestTownArea > 1 || ParadoxTownBoard == null || ParadoxBattles == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", $"Rejected C2394 guard len={frame.Length} inDungeon={connection.QuestAdventure != null} menu={connection.QuestDungeonMenu} town={connection.QuestTownId} area={connection.QuestTownArea}", connection.ConnectionId);
			await Send(connection, 1, 2394, new byte[3], ct);
			return true;
		}
		byte[] array = Cn115PacketCipher.Transform(keys, 2394, frame.Span.Slice(13), encrypt: false);
		byte b = ((array.Length >= 2) ? array[1] : array[0]);
		if (b > 7)
		{
			b = 0;
		}
		ParadoxTownBoard(character.AccountId, character.Id, new Cn110ParadoxCommandsR25.Command('v'));
		Cn110ParadoxBattleStoreR26.Board board = ParadoxBattles.BoardSnapshot(character.AccountId, character.Id);
		Dictionary<int, (int Preset, long Visible, long Cleared)> regionHistory = ParadoxBattles.RegionStates(character.AccountId, character.Id, b * 5, 5);
		if (!connection.Session.Owns(expected))
		{
			return true;
		}
		byte[] plain = Cn110ParadoxNativeFollowupsR1747.EncodeInvestigationInfo(b, board.Region, board.Cleared, regionHistory);
		await Send(connection, 1, 2394, plain, ct);
		return true;
	}

	private async Task<bool> HandleParadoxRelicDecisionAsync(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, byte[] keys, CancellationToken ct)
	{
		LogicalSession.IdentityStamp owner = connection.Session.ReadIdentity();
		if (owner.Account != character.AccountId || owner.Character != character.Id || !connection.Session.Owns(owner))
		{
			return true;
		}
		int length = frame.Length;
		bool flag = ((length == 21 || length == 29) ? true : false);
		if (!flag || connection.QuestAdventure != null || connection.QuestDungeonMenu || connection.QuestTownId != 238 || connection.QuestTownArea > 1 || ParadoxBattles == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", $"Rejected C2398 guard len={frame.Length} inDungeon={connection.QuestAdventure != null} menu={connection.QuestDungeonMenu} town={connection.QuestTownId} area={connection.QuestTownArea}", connection.ConnectionId);
			await Send(connection, 1, 2398, new byte[3], ct);
			return true;
		}
		byte[] array = Cn115PacketCipher.Transform(keys, 2398, frame.Span.Slice(13), encrypt: false);
		byte b = ((array.Length >= 2) ? array[1] : array[0]);
		string result;
		try
		{
			result = ParadoxBattles.DecideRelicNativeSlot(character.AccountId, character.Id, b);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is InvalidOperationException || ex is SqliteException) ? true : false)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", "Native C2398 relic decision failed: " + ex.Message, connection.ConnectionId);
			await Send(connection, 1, 2398, new byte[3] { 0, 22, 0 }, ct);
			return true;
		}
		_log.Write(ProtocolLogLevel.Info, "PARADOX", $"Native C2398 relic slot={b} result={result}", connection.ConnectionId);
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		await Send(connection, 1, 2398, new byte[1] { 1 }, ct);
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		var (h0, h1, h2, pendingId, _) = ParadoxBattles.RelicNativeSlots(character.AccountId, character.Id);
		byte[] plain = Cn110ParadoxNativeFollowupsR1747.EncodeRelicInfo(h0, h1, h2, pendingId);
		await Send(connection, 0, 2840, plain, ct);
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		await Send(connection, 0, 488, Cn110RaidWave3.Notice(result), ct);
		return true;
	}

	private async Task<bool> HandleParadoxNativeHuntAsync(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, byte[] keys, CancellationToken ct)
	{
		LogicalSession.IdentityStamp owner = connection.Session.ReadIdentity();
		if (owner.Account != character.AccountId || owner.Character != character.Id || !connection.Session.Owns(owner))
		{
			return true;
		}
		int length = frame.Length;
		bool flag = ((length == 21 || length == 29) ? true : false);
		if (!flag || connection.QuestAdventure != null || connection.QuestDungeonMenu || ParadoxBattles == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", $"Rejected C2399 guard len={frame.Length} inDungeon={connection.QuestAdventure != null} menu={connection.QuestDungeonMenu} town={connection.QuestTownId} area={connection.QuestTownArea}", connection.ConnectionId);
			await Send(connection, 1, 2399, new byte[3], ct);
			return true;
		}
		byte[] array = Cn115PacketCipher.Transform(keys, 2399, frame.Span.Slice(13), encrypt: false);
		byte b = ((array.Length >= 2) ? array[1] : array[0]);
		if (_inventory == null || Fatigue == null)
		{
			await Send(connection, 1, 2399, new byte[3] { 0, 22, 0 }, ct);
			await Send(connection, 0, 488, Cn110RaidWave3.Notice("讨伐角色数据暂不可用。"), ct);
			return true;
		}
		bool flag2 = false;
		string notice;
		try
		{
			notice = ParadoxBattles.Hunt(character.AccountId, character.Id, _inventory.Fame(character), Fatigue, Clock.GetUtcNow());
			flag2 = notice.Contains("讨伐完成", StringComparison.Ordinal);
		}
		catch (InvalidDataException ex)
		{
			notice = ex.Message;
		}
		catch (Exception ex2) when ((ex2 is InvalidOperationException || ex2 is SqliteException || ex2 is IOException) ? true : false)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", "Native C2399 hunt failed: " + ex2.Message, connection.ConnectionId);
			notice = "迷宫讨伐暂不可用，请稍后重试。";
		}
		_log.Write(ProtocolLogLevel.Info, "PARADOX", $"Native C2399 hunt mode={b} ok={flag2} result={notice}", connection.ConnectionId);
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		if (!flag2)
		{
			await Send(connection, 1, 2399, new byte[3] { 0, 22, 0 }, ct);
			if (connection.Session.Owns(owner))
			{
				await Send(connection, 0, 488, Cn110RaidWave3.Notice(notice), ct);
			}
			return true;
		}
		await Send(connection, 1, 2399, new byte[6] { 1, 0, 0, 0, 0, b }, ct);
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		int val = ParadoxBattles.HuntQuota(character.AccountId, character.Id, Clock.GetUtcNow());
		checked
		{
			await Send(connection, 0, 2842, Cn110ParadoxNativeFollowupsR1747.EncodeHuntInfo((uint)Math.Max(0, val)), ct);
			if (!connection.Session.Owns(owner))
			{
				return true;
			}
			var (itemId, val2) = ParadoxBattles.HuntRewardInfo;
			await Send(connection, 0, 2843, Cn110ParadoxNativeFollowupsR1747.EncodeHuntReward(itemId, (ushort)Math.Min(val2, 65535u)), ct);
			if (!connection.Session.Owns(owner))
			{
				return true;
			}
			await Send(connection, 0, 488, Cn110RaidWave3.Notice(notice), ct);
			return true;
		}
	}

	private async Task<bool> HandleParadoxShortcutMoveAsync(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, byte[] keys, CancellationToken ct)
	{
		LogicalSession.IdentityStamp owner = connection.Session.ReadIdentity();
		if (owner.Account != character.AccountId || owner.Character != character.Id || !connection.Session.Owns(owner))
		{
			return true;
		}
		int length = frame.Length;
		bool flag = ((length == 21 || length == 29) ? true : false);
		if (!flag || connection.QuestAdventure != null || connection.QuestDungeonMenu || connection.QuestTownId != 238 || connection.QuestTownArea > 1 || ParadoxTownBoard == null || ParadoxBattles == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", $"Rejected C2400 guard len={frame.Length} inDungeon={connection.QuestAdventure != null} menu={connection.QuestDungeonMenu} town={connection.QuestTownId} area={connection.QuestTownArea}", connection.ConnectionId);
			await Send(connection, 1, 2400, new byte[3], ct);
			return true;
		}
		byte[] array = Cn115PacketCipher.Transform(keys, 2400, frame.Span.Slice(13), encrypt: false);
		byte b = ((array.Length >= 2) ? array[1] : array[0]);
		ParadoxTownBoard(character.AccountId, character.Id, new Cn110ParadoxCommandsR25.Command('v'));
		ParadoxBattles.SwitchRegion(character.AccountId, character.Id, b, updateBookmark: true);
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		await Send(connection, 1, 2400, new byte[6] { 1, 0, 0, 0, 0, b }, ct);
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		await SendParadoxProjectionSequenceR1748Async(connection, character.AccountId, character.Id, 0, owner, null, ct);
		return true;
	}

	private async Task<bool> HandleParadoxBoardOpenR1726Async(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, byte[] keys, CancellationToken ct)
	{
		LogicalSession.IdentityStamp owner = connection.Session.ReadIdentity();
		if (owner.Account != character.AccountId || owner.Character != character.Id || !connection.Session.Owns(owner))
		{
			return true;
		}
		int length = frame.Length;
		bool flag = ((length == 21 || length == 29) ? true : false);
		if (!flag || connection.QuestAdventure != null || connection.QuestDungeonMenu || connection.QuestTownId != 238 || connection.QuestTownArea > 1 || ParadoxTownBoard == null || ParadoxBattles == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", $"Rejected C2393 guard len={frame.Length} inDungeon={connection.QuestAdventure != null} menu={connection.QuestDungeonMenu} town={connection.QuestTownId} area={connection.QuestTownArea}", connection.ConnectionId);
			await Send(connection, 1, 2393, new byte[3], ct);
			return true;
		}
		byte[] array = Cn115PacketCipher.Transform(keys, 2393, frame.Span.Slice(13), encrypt: false);
		if (ParadoxTownBoard(character.AccountId, character.Id, new Cn110ParadoxCommandsR25.Command('v')) == "悖论迷宫数据暂不可用。")
		{
			throw new InvalidDataException("Paradox board initialization failed");
		}
		int num = ParadoxBattles.CurrentRegion(character.AccountId, character.Id);
		if ((num < 0 || num > 255) ? true : false)
		{
			throw new InvalidDataException("Paradox region is outside native range");
		}
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		byte requestedRegion;
		if (array.Length != 8)
		{
			requestedRegion = array[0];
		}
		else
		{
			requestedRegion = (array[1] != 0) ? (byte)1 : (byte)0;
		}
		await Send(connection, 1, 2393, new byte[6] { 1, requestedRegion, 0, 0, 0, 0 }, ct);
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		await SendParadoxProjectionSequenceR1748Async(connection, character.AccountId, character.Id, requestedRegion, owner, null, ct);
		return true;
	}

	private async Task<bool> HandleParadoxBoardDiscoverR1727Async(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, byte[] keys, CancellationToken ct)
	{
		LogicalSession.IdentityStamp owner = connection.Session.ReadIdentity();
		if (owner.Account != character.AccountId || owner.Character != character.Id || !connection.Session.Owns(owner))
		{
			return true;
		}
		int length = frame.Length;
		bool flag = ((length == 21 || length == 29) ? true : false);
		if (!flag || connection.QuestAdventure != null || connection.QuestDungeonMenu || connection.QuestTownId != 238 || connection.QuestTownArea > 1 || ParadoxDiscover == null || ParadoxBattles == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", $"Rejected C2395 guard len={frame.Length} inDungeon={connection.QuestAdventure != null} menu={connection.QuestDungeonMenu} town={connection.QuestTownId} area={connection.QuestTownArea}", connection.ConnectionId);
			await Send(connection, 1, 2395, new byte[3], ct);
			return true;
		}
		byte[] array = Cn115PacketCipher.Transform(keys, 2395, frame.Span.Slice(13), encrypt: false);
		int num = ParadoxBattles.CurrentRegion(character.AccountId, character.Id);
		int selector;
		int area;
		int logicalCell;
		if (array.Length == 8)
		{
			selector = 0;
			area = array[2];
			logicalCell = array[3];
		}
		else
		{
			selector = array[0];
			area = array[1];
			logicalCell = array[2];
		}
		if (area >= 5 || logicalCell >= 7)
		{
			await Send(connection, 1, 2395, new byte[3] { 0, 22, 0 }, ct);
			return true;
		}
		Cn110ParadoxCommandsR25.Discovery discovery = ParadoxDiscover(character.AccountId, character.Id, num, area, logicalCell);
		_log.Write(ProtocolLogLevel.Info, "PARADOX", $"Native discover selector={selector} durableRegion={num} area={area} logicalCell={logicalCell} accepted={discovery.Accepted} reason={discovery.Notice}", connection.ConnectionId);
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		if (!discovery.Accepted)
		{
			await Send(connection, 0, 488, Cn110RaidWave3.Notice(discovery.Notice), ct);
			if (!connection.Session.Owns(owner))
			{
				return true;
			}
			await Send(connection, 1, 2395, new byte[3] { 0, 22, 0 }, ct);
			return true;
		}
		checked
		{
			await Send(connection, 1, 2395, new byte[7]
			{
				1,
				0,
				0,
				0,
				0,
				(byte)area,
				(byte)logicalCell
			}, ct);
			if (!connection.Session.Owns(owner))
			{
				return true;
			}
			await SendParadoxProjectionSequenceR1748Async(connection, character.AccountId, character.Id, (byte)selector, owner, ((byte)area, (byte)logicalCell), ct);
			return true;
		}
	}

	private async Task<bool> HandleParadoxBoardEntryR1752Async(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, byte[] keys, CancellationToken ct)
	{
		LogicalSession.IdentityStamp owner = connection.Session.ReadIdentity();
		if (owner.Account != character.AccountId || owner.Character != character.Id || !connection.Session.Owns(owner))
		{
			return true;
		}
		if (frame.Length != 29 || connection.QuestAdventure != null || connection.QuestDungeonMenu || connection.QuestTownId != 238 || connection.QuestTownArea > 1 || ParadoxBattles == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", $"Rejected C2396 guard len={frame.Length} inDungeon={connection.QuestAdventure != null} menu={connection.QuestDungeonMenu} town={connection.QuestTownId} area={connection.QuestTownArea}", connection.ConnectionId);
			await Send(connection, 1, 2396, new byte[3], ct);
			return true;
		}
		ReadOnlySpan<byte> span = frame.Span;
		byte[] array = Cn115PacketCipher.Transform(keys, 2396, span.Slice(13, span.Length - 13), encrypt: false);
		Cn110ParadoxNativeEntryR1738.Request request;
		try
		{
			request = Cn110ParadoxNativeEntryR1738.Parse(array);
		}
		catch (InvalidDataException ex)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", "Rejected malformed native entry: " + ex.Message, connection.ConnectionId);
			await Send(connection, 1, 2396, new byte[3] { 0, 22, 0 }, ct);
			return true;
		}
		int row = request.Row;
		bool flag = ((row < 0 || row >= 5) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int column = request.Column;
			bool flag3 = ((column < 0 || column >= 7) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || ParadoxBattles.CurrentRegion(character.AccountId, character.Id) != request.Region)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", $"Rejected native entry region={request.Region} row={request.Row} column={request.Column}", connection.ConnectionId);
			await Send(connection, 1, 2396, new byte[3] { 0, 22, 0 }, ct);
			return true;
		}
		int logicalCell = request.Column;
		Cn110ParadoxCommandsR25.Command command = new Cn110ParadoxCommandsR25.Command('e', request.Row, logicalCell);
		byte[]? entryRelics = (request.Relic0 != 0 || request.Relic1 != 0 || request.Relic2 != 0)
			? new byte[3] { request.Relic0, request.Relic1, request.Relic2 }
			: null;
		string text = await ResumeDurableParadoxR159Async(connection, character, command, ct);
		if (text == null)
		{
			text = await ParadoxNode(connection, character, command, ct, entryRelics);
		}
		string result = text;
		_log.Write(ProtocolLogLevel.Info, "PARADOX", $"Native entry region={request.Region} row={request.Row} logicalCell={logicalCell} result={result}", connection.ConnectionId);
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		if (connection.QuestAdventure?.ParadoxBattle != null)
		{
			await Send(connection, 1, 2396, checked(new byte[10]
			{
				1,
				0,
				0,
				0,
				0,
				(byte)request.Row,
				(byte)logicalCell,
				request.Relic0,
				request.Relic1,
				request.Relic2
			}), ct);
		}
		else
		{
			await Send(connection, 1, 2396, new byte[3] { 0, 22, 0 }, ct);
			if (connection.Session.Owns(owner))
			{
				await Send(connection, 0, 488, Cn110RaidWave3.Notice(result), ct);
			}
		}
		return true;
	}

	private async Task<bool> HandleParadoxBoardRefreshR1736Async(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> frame, byte[] keys, CancellationToken ct)
	{
		LogicalSession.IdentityStamp owner = connection.Session.ReadIdentity();
		if (owner.Account != character.AccountId || owner.Character != character.Id || !connection.Session.Owns(owner))
		{
			return true;
		}
		int length = frame.Length;
		bool flag = ((length == 21 || length == 29) ? true : false);
		if (!flag || connection.QuestAdventure != null || connection.QuestDungeonMenu || connection.QuestTownId != 238 || connection.QuestTownArea > 1 || ParadoxTownBoard == null || ParadoxBattles == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "PARADOX", $"Rejected C2397 guard len={frame.Length} inDungeon={connection.QuestAdventure != null} menu={connection.QuestDungeonMenu} town={connection.QuestTownId} area={connection.QuestTownArea}", connection.ConnectionId);
			await Send(connection, 1, 2397, new byte[3], ct);
			return true;
		}
		byte[] array = Cn115PacketCipher.Transform(keys, 2397, frame.Span.Slice(13), encrypt: false);
		length = array.Length;
		if ((length != 8 && length != 16) || 1 == 0)
		{
			await Send(connection, 1, 2397, new byte[3], ct);
			return true;
		}
		if (ParadoxTownBoard(character.AccountId, character.Id, new Cn110ParadoxCommandsR25.Command('v')) == "悖论迷宫数据暂不可用。")
		{
			throw new InvalidDataException("Paradox board initialization failed");
		}
		if (array.Length >= 2 && array[0] == 0)
		{
			ParadoxBattles.SwitchRegion(character.AccountId, character.Id, array[1], updateBookmark: false);
		}
		int num = ParadoxBattles.CurrentRegion(character.AccountId, character.Id);
		if ((num < 0 || num > 255) ? true : false)
		{
			throw new InvalidDataException("Paradox region is outside native range");
		}
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		byte selector = (array.Length >= 2 && array[0] == 0) ? (byte)0 : Cn110ParadoxSelectorR1789.ForRefresh(array, num);
		await Send(connection, 1, 2397, new byte[1] { 1 }, ct);
		if (!connection.Session.Owns(owner))
		{
			return true;
		}
		await SendParadoxProjectionSequenceR1748Async(connection, character.AccountId, character.Id, selector, owner, null, ct);
		return true;
	}

	private async Task<bool> SendParadoxProjectionSequenceR1748Async(GameConnectionState connection, long account, long character, byte selector, LogicalSession.IdentityStamp owner, (byte Area, byte Cell)? discovery, CancellationToken ct)
	{
		if (ParadoxBattles == null || !connection.Session.Owns(owner))
		{
			return false;
		}
		Cn110MercenaryGroupService.Snapshot mercSnap = MercenaryGroup?.EvaluateAccount(account, connection.Cn115ServerNo);
		byte mercenaryLevel = mercSnap?.Level ?? 1;
		await Send(connection, 0, 2839, ParadoxBattles.BoardProjection(account, character, selector, mercenaryLevel), ct);
		if (!connection.Session.Owns(owner))
		{
			return false;
		}
		if (discovery.HasValue)
		{
			(byte, byte) valueOrDefault = discovery.GetValueOrDefault();
			await Send(connection, 0, 2845, Cn110ParadoxNativeFollowupsR1747.Discovery(valueOrDefault.Item1, valueOrDefault.Item2), ct);
			if (!connection.Session.Owns(owner))
			{
				return false;
			}
		}
		else
		{
			var (h0, h1, h2, pendingId, _) = ParadoxBattles.RelicNativeSlots(account, character);
			byte[] plain = Cn110ParadoxNativeFollowupsR1747.EncodeRelicInfo(h0, h1, h2, pendingId);
			await Send(connection, 0, 2840, plain, ct);
			if (!connection.Session.Owns(owner))
			{
				return false;
			}
			var (bmRegion, _, bm) = ParadoxBattles.BookmarkState(account, character);
			await Send(connection, 0, 2845, Cn110ParadoxNativeFollowupsR1747.EncodeShortcutRegions(bmRegion, bm), ct);
			if (!connection.Session.Owns(owner))
			{
				return false;
			}
		}
		int num = ParadoxBattles.HuntQuota(account, character, Clock.GetUtcNow());
		byte[] plain2 = Cn110ParadoxNativeFollowupsR1747.EncodeHuntInfo(checked((uint)Math.Max(0, num)));
		await Send(connection, 0, 2842, plain2, ct);
		if (!connection.Session.Owns(owner))
		{
			return false;
		}
		if (mercSnap != null)
		{
			await Send(connection, 0, 2846, Cn110MercenaryGroupService.EncodePowerCheckN2846(mercSnap), ct);
			if (!connection.Session.Owns(owner))
			{
				return false;
			}
			await Send(connection, 0, 2841, Cn110MercenaryGroupService.EncodeBoundCharactersN2841(), ct);
			if (!connection.Session.Owns(owner))
			{
				return false;
			}
		}
		if (HasUnclaimedBufferRentalReward != null)
		{
			byte b = (HasUnclaimedBufferRentalReward(account) ? ((byte)1) : ((byte)0));
			await Send(connection, 0, 2847, new byte[1] { b }, ct);
		}
		return connection.Session.Owns(owner);
	}

	private async Task<bool> TryEnterTuner(GameConnectionState leader, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		QuestAdventureState settledTuner = leader.QuestAdventure;
		bool flag = settledTuner != null && settledTuner.TunerBattle != null && settledTuner.Settled;
		if (flag)
		{
			ushort num = op;
			bool flag2 = (uint)(num - 69) <= 1u;
			flag = flag2;
		}
		if (flag && frame.Length == 13)
		{
			if (op != 70 || settledTuner.TunerBattle.Members.Count <= 1)
			{
				await AcknowledgeArbitratorCardsAsync(leader, op, ct, sendClosed261: false);
			}
			else
			{
				byte[] seats = settledTuner.TunerBattle.Members.Select((Cn110TunerBattle.Participant m) => m.State.PartySeat).Distinct().ToArray();
				await Send(leader, 1, 70, DungeonCardSelectionCn115.Layout(seats), ct);
			}
			_log.Write(ProtocolLogLevel.Info, "TUNER", $"Settlement ack op={op} dungeon={settledTuner.Profile.Id} seat={settledTuner.PartySeat} members={settledTuner.TunerBattle.Members.Count}", leader.ConnectionId);
			if (op == 70)
			{
				CharacterRecord character = settledTuner.TunerBattle.Members.Find((Cn110TunerBattle.Participant p) => p.Connection == leader)?.Player ?? _characters.Find(leader.Session.AccountId.Value, leader.Session.SelectedCharacterId.Value);
				await SendSettlementCardsClosed261Async(leader, settledTuner.Profile.Id, ct, character, settledTuner);
			}
			return true;
		}
		if (op == 16 && frame.Length == 45)
		{
			byte[] cn115KeyMaterial = leader.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				ReadOnlySpan<byte> span = frame.Span;
				byte[] request = Cn115PacketCipher.Transform(cn115KeyMaterial, 16, span.Slice(13, span.Length - 13), encrypt: false);
				uint dungeon = BinaryPrimitives.ReadUInt32LittleEndian(request);
				if (!Cn110TunerAdmission.Matches(dungeon))
				{
					return false;
				}
				if (await ResumeTunerRecoveryR129Async(leader, dungeon, request, ct))
				{
					return true;
				}
				if (await ResumeDurableTunerR167Async(leader, dungeon, request, ct))
				{
					return true;
				}
				QuestAdventureState questAdventure = leader.QuestAdventure;
				if (questAdventure != null)
				{
					Cn110TunerBattle tunerBattle = questAdventure.TunerBattle;
					if (tunerBattle != null && questAdventure.Profile.Id == dungeon)
					{
						Cn115DungeonEntry? cn115DungeonEntry = Cn115DungeonEntry.Parse(request);
						if (cn115DungeonEntry.HasValue)
						{
							Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
							if (valueOrDefault.Quest == 0 && valueOrDefault.Mode == 0 && !valueOrDefault.Practice && valueOrDefault.Difficulty == questAdventure.Profile.Difficulty)
							{
								Cn110TunerBattle.Participant participant = tunerBattle.Members.Find((Cn110TunerBattle.Participant p) => p.Connection == leader && p.Current);
								if (participant != null && !participant.EntrySent)
								{
									await SendPaidTunerEntry(participant, ct);
								}
								return true;
							}
						}
					}
				}
				await TryEnterTunerCoreAsync(leader, request, sendEntry: true, refuseOnFailure: true, ct);
				return true;
			}
		}
		return false;
	}

	private async Task<List<Cn110TunerBattle.Participant>?> TryEnterTunerCoreAsync(GameConnectionState leader, ReadOnlyMemory<byte> request, bool sendEntry, bool refuseOnFailure, CancellationToken ct, Action<string>? onFailure = null)
	{
		uint dungeon = BinaryPrimitives.ReadUInt32LittleEndian(request.Span);
		Cn110TunerAtomicAdmissionR410 durableEntryR410 = null;
		List<Cn110TunerBattle.Participant> prepared;
		try
		{
			Cn110TunerAdmission admission = TunerAdmission ?? throw new InvalidDataException("Tuner admission service unavailable");
			Cn115DungeonEntry? cn115DungeonEntry = Cn115DungeonEntry.Parse(request.Span);
			if (!cn115DungeonEntry.HasValue)
			{
				goto IL_0160;
			}
			Cn115DungeonEntry entry = cn115DungeonEntry.GetValueOrDefault();
			if (entry.Quest != 0 || entry.Mode != 0 || entry.Practice || leader.QuestAdventure != null || _inventory == null || Fatigue == null)
			{
				goto IL_0160;
			}
			Cn115PartyDirectory.Snapshot snapshot = admission.Parties.Find(leader);
			if (snapshot != null && (snapshot.Closing || snapshot.RunId != null || snapshot.Options.Mode != 0 || snapshot.Leader != leader.Session.SelectedCharacterId))
			{
				throw new InvalidDataException("Only the current recruiting party leader can enter");
			}
			Cn115PartyDirectory.Snapshot party = (Cn115PartyDirectory.IsCompanionOnlyParty(snapshot) ? null : snapshot);
			Cn115PartyDirectory.Member[] roster = party?.Members ?? new Cn115PartyDirectory.Member[1]
			{
				new Cn115PartyDirectory.Member(leader.Session.AccountId.Value, leader.Session.SelectedCharacterId.Value, 0, leader)
			};
			if (roster.Length > 1 && dungeon != 100005014)
			{
				await Send(leader, 0, 488, TunerNotice("调律之边界仅限单人进入。"), ct);
				throw new InvalidDataException("Border is solo only");
			}
			Cn110PartyDungeonSettlement.CheckAdmission(leader, roster);
			QuestAdventureProfile[] array = OrdinaryProfiles.Where((QuestAdventureProfile p) => p.Id == dungeon && p.EntryDifficulties.Contains(entry.Difficulty)).ToArray();
			if (array.Length == 0)
			{
				throw new InvalidDataException("Tuner scene or difficulty absent");
			}
			QuestAdventureProfile questAdventureProfile = PvfMazeSelection.Choose(array, Random.Shared).SelectDifficulty(entry.Difficulty);
			if (questAdventureProfile.Rooms.Length != 1)
			{
				goto IL_03f3;
			}
			if (dungeon == 100005014)
			{
				PvfAbyssRewards? abyssRewards = _abyssRewards;
				if (abyssRewards == null || abyssRewards.Dungeon != dungeon)
				{
					goto IL_03f3;
				}
			}
			Cn110TunerBattle cn110TunerBattle = new Cn110TunerBattle();
			List<SpecialDungeonEconomy> economy = new List<SpecialDungeonEconomy>();
			List<CharacterRecord> list = new List<CharacterRecord>();
			DateTimeOffset now = Clock.GetUtcNow();
			string runId = Guid.NewGuid().ToString("N");
			CharacterRecord leaderPlayer = _characters.Find(leader.Session.AccountId.Value, leader.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Tuner leader unavailable");
			(uint, uint) tuple = (leader.QuestTownId ?? leaderPlayer.TownId, leader.QuestTownId.HasValue ? leader.QuestTownArea : leaderPlayer.AreaId);
			Cn115PartyDirectory.Member[] array2 = roster;
			int num = 0;
			while (num < array2.Length)
			{
				Cn115PartyDirectory.Member member = array2[num];
				GameConnectionState connection = member.Connection;
				CharacterRecord characterRecord = _characters.Find(member.Account, member.Character);
				if (!(characterRecord == null) && connection.QuestAdventure == null && connection.Session.State == SessionState.CharacterSelected)
				{
					byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (!connection.SceneEntrySent || connection.TutorialReturnSent))
					{
						uint num2 = connection.QuestTownId ?? characterRecord.TownId;
						uint num3 = (connection.QuestTownId.HasValue ? connection.QuestTownArea : characterRecord.AreaId);
						(uint, uint) tuple2 = tuple;
						if (num2 != tuple2.Item1 || num3 != tuple2.Item2)
						{
							throw new InvalidDataException("Tuner members must be at the same entrance");
						}
						economy.Add(admission.Quote(dungeon, roster.Length, connection, characterRecord, _inventory, _characters, Fatigue, GmDrops?.Access.FreeEntryMaterials ?? false, now));
						list.Add(characterRecord);
						num++;
						continue;
					}
				}
				throw new InvalidDataException("Tuner member unavailable");
			}
			long maxTunerChar = roster.Max((Cn115PartyDirectory.Member member3) => member3.Character);
			int tunerActors = questAdventureProfile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
			leader.NextOrdinaryMonster = ResolveActorStart(roster.Max((Cn115PartyDirectory.Member member3) => member3.Connection.NextOrdinaryMonster), maxTunerChar, tunerActors);
			QuestAdventureProfile questAdventureProfile2 = RemapActors(leader, questAdventureProfile, maxTunerChar) ?? throw new InvalidDataException("Tuner monster number space exhausted");
			QuestAdventureState questAdventureState;
			object abyss;
			QuestAdventureState state;
			Cn115PartyDirectory.Member member2;
			for (int num4 = 0; num4 < roster.Length; questAdventureState.Abyss = (PvfAbyssRewards.Prepared?)abyss, state = questAdventureState, cn110TunerBattle.Members.Add(new Cn110TunerBattle.Participant(member2.Connection, list[num4], state, member2.Identity.Value)), num4++)
			{
				member2 = roster[num4];
				questAdventureState = new QuestAdventureState(questAdventureProfile2)
				{
					RunId = runId,
					PartySeat = member2.Seat,
					TunerBattle = cn110TunerBattle,
					EndkeeperOmen = ((dungeon == 100005014 && EndkeeperOmen != null) ? EndkeeperOmen.PrepareOmen(list[num4], dungeon, Random.Shared) : null)
				};
				if (dungeon != 100005014)
				{
					if (_abyssRewards != null)
					{
						uint? num5 = ResolveTunerBossMobId(questAdventureProfile2);
						if (num5.HasValue)
						{
							uint valueOrDefault = num5.GetValueOrDefault();
							abyss = _abyssRewards.PrepareBorder(dungeon, valueOrDefault, _inventory, Random.Shared, ResolveProfileMazeIndex(questAdventureProfile2));
							continue;
						}
					}
					abyss = null;
				}
				else
				{
					abyss = _abyssRewards.Prepare(_inventory, Random.Shared);
				}
			}
			prepared = cn110TunerBattle.Members;
			durableEntryR410 = PrepareTunerAtomicAdmissionR410(prepared, request.ToArray());
			string blockingNotice = null;
			string commitDetail = null;
			if (!admission.Parties.TryStartTuner(leader, party, roster, tuple, (long account, long character) =>
			{
				CharacterRecord characterRecord2 = _characters.Find(account, character);
				return ((object)characterRecord2 == null) ? (((uint, uint)?)null) : new (uint, uint)?((characterRecord2.TownId, characterRecord2.AreaId));
			}, () =>
			{
				SpecialDungeonOwner leader2 = new SpecialDungeonOwner(leaderPlayer.AccountId, leaderPlayer.Id);
				SpecialDungeonCommitAttempt specialDungeonCommitAttempt = admission.CommitDetailed(runId, leader2, economy, request.ToArray(), durableEntryR410?.Checkpoints);
				SpecialDungeonOrphanReleasePlan specialDungeonOrphanReleasePlan;
				if (specialDungeonCommitAttempt.Result == null)
				{
					specialDungeonOrphanReleasePlan = null;
					SpecialDungeonRejectReason failureReason = specialDungeonCommitAttempt.FailureReason;
					if ((uint)(failureReason - 7) <= 1u)
					{
						IReadOnlyList<SpecialDungeonLockOccupancy> blockingLocks = specialDungeonCommitAttempt.BlockingLocks;
						if (blockingLocks != null && blockingLocks.Count > 0)
						{
							specialDungeonOrphanReleasePlan = TryBuildTunerOrphanReleasePlan(blockingLocks, Clock.GetUtcNow());
							if (specialDungeonOrphanReleasePlan == null)
							{
								blockingNotice = Raids?.DescribeBlockingRaidLockNoticeR1797(blockingLocks) ?? DescribeBlockingAdventureLockNotice(blockingLocks, now);
								commitDetail = $"reason={specialDungeonCommitAttempt.FailureReason} locks=[{FormatBlockingLocks(blockingLocks)}]";
							}
							goto IL_018e;
						}
					}
					commitDetail = $"reason={specialDungeonCommitAttempt.FailureReason}";
					goto IL_018e;
				}
				goto IL_036a;
				IL_036a:
				foreach (Cn110TunerBattle.Participant item in prepared)
				{
					GameConnectionState connection2 = item.Connection;
					connection2.NextOrdinaryMonster = leader.NextOrdinaryMonster;
					connection2.QuestAdventure = item.State;
					connection2.PendingQuestContinuation = null;
					connection2.PreviousQuestSettlement = null;
					connection2.QuestContinuationRetryRequested = false;
					connection2.ReturnedQuestCinematic = null;
					RememberTunerRecoveryR129(item);
				}
				return true;
				IL_018e:
				if (specialDungeonOrphanReleasePlan == null)
				{
					return false;
				}
				SpecialDungeonCommitAttempt specialDungeonCommitAttempt2 = admission.CommitDetailed(runId, leader2, economy, request.ToArray(), durableEntryR410?.Checkpoints, specialDungeonOrphanReleasePlan);
				if (specialDungeonCommitAttempt2.Result == null)
				{
					IReadOnlyList<SpecialDungeonLockOccupancy> blockingLocks2 = specialDungeonCommitAttempt2.BlockingLocks;
					if (blockingLocks2 != null && blockingLocks2.Count > 0)
					{
						blockingNotice = Raids?.DescribeBlockingRaidLockNoticeR1797(blockingLocks2) ?? DescribeBlockingAdventureLockNotice(blockingLocks2, Clock.GetUtcNow());
						commitDetail = $"retryReason={specialDungeonCommitAttempt2.FailureReason} locks=[{FormatBlockingLocks(blockingLocks2)}]";
					}
					else
					{
						commitDetail = $"retryReason={specialDungeonCommitAttempt2.FailureReason}";
					}
					return false;
				}
				CleanupReclaimedTunerOrphanRuntime(specialDungeonOrphanReleasePlan);
				_log.Write(ProtocolLogLevel.Warn, "TUNER", $"Atomically reclaimed {specialDungeonOrphanReleasePlan.SpecialDungeons.Count + specialDungeonOrphanReleasePlan.Adventures.Count} expired lock(s) before entering dungeon={dungeon}", leader.ConnectionId);
				goto IL_036a;
			}, out string startFailure, out string notice))
			{
				string text = ((!string.IsNullOrWhiteSpace(blockingNotice)) ? blockingNotice : notice);
				if (!string.IsNullOrWhiteSpace(text))
				{
					await Send(leader, 0, 488, TunerNotice(text), ct);
				}
				_log.Write(ProtocolLogLevel.Warn, "TUNER", $"Entry commit failed dungeon={dungeon} party={party?.Id} roster=[{string.Join(",", roster.Select((Cn115PartyDirectory.Member member3) => member3.Character))}] startFailure={startFailure} commitDetail={commitDetail}", leader.ConnectionId);
				throw new InvalidDataException("Tuner entrance roster, inventory or stamina changed");
			}
			if (durableEntryR410 != null)
			{
				BindTunerAtomicAdmissionR410(prepared, durableEntryR410);
			}
			goto end_IL_00a7;
			IL_03f3:
			throw new InvalidDataException("Tuner scene or rewards changed");
			IL_0160:
			throw new InvalidDataException("Invalid tuner entrance request");
			end_IL_00a7:;
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is InvalidOperationException || ex is OverflowException || ex is KeyNotFoundException) ? true : false)
		{
			onFailure?.Invoke(ex.Message);
			if (refuseOnFailure)
			{
				await RefuseEntryAsync(leader, ex.Message, ct, 4);
			}
			else
			{
				_log.Write(ProtocolLogLevel.Warn, "ENDKEEPER", "Reentry rejected: " + ex.Message, leader.ConnectionId);
			}
			return null;
		}
		if (durableEntryR410 == null)
		{
			RememberDurableTunerR167(prepared, request.ToArray());
		}
		if (sendEntry)
		{
			foreach (Cn110TunerBattle.Participant m in prepared)
			{
				if (m.Current)
				{
					GameConnectionState c = m.Connection;
					try
					{
						await SendPaidTunerEntry(m, ct);
						_log.Write(ProtocolLogLevel.Info, "TUNER", $"Entered dungeon={dungeon} run={m.State.RunId} abyss={m.State.Abyss != null} boss={m.State.Abyss?.Boss} grade={m.State.Abyss?.PrimerGrade} boost={m.State.Abyss?.RewardBoostIndex} plannedDrops={m.State.Abyss?.Cores.Length}", c.ConnectionId);
					}
					catch (Exception ex2) when (ex2 is IOException || (ex2 is OperationCanceledException && c.Disconnected.IsCancellationRequested))
					{
						_log.Write(ProtocolLogLevel.Warn, "TUNER", "Tuner entry delivery interrupted: " + ex2.Message, c.ConnectionId);
					}
				}
			}
		}
		return prepared;
	}

	private async Task SendPaidTunerEntry(Cn110TunerBattle.Participant m, CancellationToken ct)
	{
		GameConnectionState c = m.Connection;
		if (!m.Current)
		{
			return;
		}
		await EnterSpecialGateAsync(c, m.Player, c.QuestDungeonMenu, Convert.FromHexString(m.State.Profile.SelectionHex), ct);
		if (!m.Current)
		{
			return;
		}
		c.QuestDungeonMenu = false;
		await _inventory.SendBagsAsync(c, m.Player, ct);
		if (!m.Current)
		{
			return;
		}
		await Send(c, 0, 28, Convert.FromHexString(m.State.Profile.InfoHex), ct);
		if (!m.Current)
		{
			return;
		}
		await SendBoundaryAttunementReward2853Async(c, m.State, ct);
		if (m.Current)
		{
			await InstallRoom(c, m.State, ct, 0, null, forceFull: true);
			if (m.Current)
			{
				await SendDungeonUserStateAsync(c, m.Player.Id, ct);
				m.EntrySent = m.Current;
			}
		}
	}

	private static int ResolveProfileMazeIndex(QuestAdventureProfile scene)
	{
		if (string.IsNullOrEmpty(scene.InfoHex) || scene.InfoHex.Length < 16)
		{
			return 0;
		}
		byte[] array = Convert.FromHexString(scene.InfoHex);
		if (array.Length <= 7)
		{
			return 0;
		}
		return array[7];
	}

	private static uint? ResolveTunerBossMobId(QuestAdventureProfile scene)
	{
		if (scene.Rooms.Length == 0)
		{
			return null;
		}
		byte[][] records = scene.Rooms[0].Map.Records;
		foreach (byte[] array in records)
		{
			if (array.Length >= 14 && array[13] == 3)
			{
				return BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(8));
			}
		}
		return null;
	}

	private static string DescribeBlockingAdventureLockNotice(IReadOnlyList<SpecialDungeonLockOccupancy> blocking, DateTimeOffset now)
	{
		SpecialDungeonLockOccupancy specialDungeonLockOccupancy = blocking.FirstOrDefault((SpecialDungeonLockOccupancy b) => !b.IsSpecialDungeon);
		if (specialDungeonLockOccupancy == null)
		{
			return "角色仍有未关闭的特殊副本记录，请先结束原副本后再试。";
		}
		if (QuestAdventureState.IsTunerR167(specialDungeonLockOccupancy.Payload))
		{
			try
			{
				DateTimeOffset? touchedAt = QuestAdventureState.InspectTunerR167(specialDungeonLockOccupancy.Payload).TouchedAt;
				if (touchedAt.HasValue)
				{
					DateTimeOffset valueOrDefault = touchedAt.GetValueOrDefault();
					TimeSpan timeSpan = TunerRecoveryWindowR129 - (now - valueOrDefault);
					if (timeSpan > TimeSpan.Zero)
					{
						int value = Math.Max(1, (int)Math.Ceiling(timeSpan.TotalMinutes));
						return $"角色仍有未关闭的深渊/调律副本记录（恢复窗口约剩 {value} 分钟）。如需立即放弃旧进度并解锁，请在聊天框输入 #unlock。";
					}
				}
			}
			catch (InvalidDataException)
			{
			}
			return "角色仍有未关闭的深渊/调律副本记录。如需立即放弃旧进度并解锁，请在聊天框输入 #unlock。";
		}
		return "角色仍有未关闭的副本记录。如需立即放弃旧进度并解锁，请在聊天框输入 #unlock。";
	}

	private static string FormatBlockingLocks(IReadOnlyList<SpecialDungeonLockOccupancy> blocking)
	{
		return string.Join(";", blocking.Select((SpecialDungeonLockOccupancy b) => $"{(b.IsSpecialDungeon ? "sd" : "adv")}(char={b.Owner.Character},run={b.RunId},content={b.Content},rev={b.Revision},closed={b.Closed})"));
	}

	private static byte[] TunerNotice(string message)
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		byte[] bytes = Encoding.GetEncoding(936).GetBytes(message);
		byte[] array = new byte[5 + bytes.Length];
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), bytes.Length);
		bytes.CopyTo(array, 5);
		return array;
	}

	private async Task TunerShareDeath(QuestAdventureState run, ushort actor, byte[] request, CancellationToken ct)
	{
		Cn110TunerBattle tunerBattle = run.TunerBattle;
		if (tunerBattle != null && tunerBattle.Members.Count != 1 && tunerBattle.Deaths.TryAdd((run.Room, run.Layer, actor), request.ToArray()))
		{
			SaveDurableTunerR167(run);
			await Cn110TunerDeathDeliveryR61.DeliverAsync(tunerBattle.Members.Where((Cn110TunerBattle.Participant m) => m.Current && m.State.Loaded && !m.State.Settled && m.State.Room == run.Room && m.State.Layer == run.Layer && !m.State.Dead.Contains(actor)).ToArray(), (Cn110TunerBattle.Participant m) => TunerReplayDeath(m.Connection, request, ct), (Cn110TunerBattle.Participant m, Exception ex) =>
			{
				_log.Write(ProtocolLogLevel.Warn, "TUNER", $"Tuner death delivery interrupted actor={actor} recipient={m.Player.Id}: {ex.Message}", m.Connection.ConnectionId);
			});
		}
	}

	private async Task TunerReplayLoaded(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		Cn110TunerBattle tunerBattle = run.TunerBattle;
		if (tunerBattle == null)
		{
			return;
		}
		KeyValuePair<(int Room, int Layer, ushort Actor), byte[]>[] array = tunerBattle.Deaths.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			var (tuple2, body) = array[i];
			if (tuple2.Item1 == run.Room && tuple2.Item2 == run.Layer && !run.Dead.Contains(tuple2.Item3))
			{
				await TunerReplayDeath(c, body, ct);
			}
		}
	}

	private Task<bool> TunerReplayDeath(GameConnectionState c, byte[] body, CancellationToken ct)
	{
		byte[] array = new byte[13 + body.Length];
		Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 39, body, encrypt: true).CopyTo(array, 13);
		return HandleAsync(c, 39, array, ct);
	}

	internal SpecialDungeonQuestProgress[] Conquest115QuestPlan(Conquest115Battle battle, Conquest115Run run, byte[] record, string eventKey)
	{
		if (_runtime == null)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		if ((uint)(record[13] - 5) <= 4u)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom currentRoom = battle.Members[0].State.CurrentRoom;
		if (currentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		Conquest115Run.RunState state = run.State;
		bool flag = (uint)(state - 4) <= 1u;
		bool cleared = flag;
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)currentRoom.Map.MapId));
		return battle.Members.Where((Conquest115Battle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == run.Room && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((Conquest115Battle.Participant m) =>
		{
			CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
			return (!(characterRecord == null)) ? _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.RoomCleared(run.Room), cleared) : Array.Empty<SpecialDungeonQuestProgress>();
		}).ToArray();
	}

	internal SpecialDungeonQuestProgress[] Conquest115DynamicQuestPlan(Conquest115Battle battle, Conquest115Run run, uint monsterId, string eventKey)
	{
		if (_runtime == null || battle.Members.Count == 0)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom currentRoom = battle.Members[0].State.CurrentRoom;
		Conquest115Run.RunState state = run.State;
		bool flag = (uint)(state - 4) <= 1u;
		bool cleared = flag;
		checked
		{
			PvfQuestObjectives.Run context = new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)currentRoom.Map.MapId);
			return battle.Members.Where((Conquest115Battle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == run.Room && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((Conquest115Battle.Participant m) =>
			{
				CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
				return (!(characterRecord == null)) ? _runtime.SpecialEventPlan(characterRecord, context, (int)monsterId, eventKey, run.RoomCleared(run.Room), cleared) : Array.Empty<SpecialDungeonQuestProgress>();
			}).ToArray();
		}
	}

	internal async Task PublishConquest115QuestsAsync(GameConnectionState c, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (accountId.HasValue)
		{
			long valueOrDefault2 = accountId.GetValueOrDefault();
			CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
			if (characterRecord != null)
			{
				_runtime?.RefreshCollections(characterRecord);
				await _progression.SendProgressAsync(c, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	internal Conquest115Battle PrepareConquest115(IReadOnlyList<Cn115PartyDirectory.Member> roster, Conquest115Run run, Cn115Conquest115Preparation preparation)
	{
		QuestAdventureProfile profile = run.Profile;
		if (roster.Count == 0 || roster.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Conquest 115 scene requires owned members");
		}
		GameConnectionState connection = roster[0].Connection;
		int actorStart = run.ActorStart;
		int val = profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		if (run.ActorAttempt != run.Attempt || actorStart > 65535 - Math.Max(1, val) + 1)
		{
			throw new InvalidDataException("Conquest 115 actor IDs exhausted");
		}
		connection.NextOrdinaryMonster = actorStart;
		QuestAdventureProfile profile2 = RemapActors(connection, profile, run.Members.Max((Conquest115Run.Member m) => m.Character)) ?? throw new InvalidDataException("Conquest 115 actor reservation failed");
		Conquest115Battle conquest115Battle = new Conquest115Battle(run.Id.ToString("N"), run.Attempt, profile2, preparation);
		foreach (Cn115PartyDirectory.Member item in roster)
		{
			item.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindConquest115(conquest115Battle, item, run);
		}
		return conquest115Battle;
	}

	internal static void RebindConquest115(Conquest115Battle battle, Cn115PartyDirectory.Member member, Conquest115Run run)
	{
		GameConnectionState c = member.Connection;
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Conquest 115 connection changed");
		}
		if (!battle.Roster.Any((Conquest115Battle.Participant p) => p.Connection == c && p.Character == member.Character && c.QuestAdventure == p.State))
		{
			battle.Roster.RemoveAll((Conquest115Battle.Participant p) => p.Character == member.Character);
			int val = (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max();
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, val);
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				Conquest115 = battle,
				PartySeat = member.Seat,
				Room = run.Room,
				Layer = -1
			};
			bool preservePreviousScene = c.QuestAdventure is { Loaded: true, Conquest115: { } previousBattle }
				&& previousBattle.RunId == battle.RunId
				&& previousBattle.Attempt != battle.Attempt
				&& battle.Profile.ContinuationPreservationMask != 0;
			battle.Roster.Add(new Conquest115Battle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState)
			{
				PreservePreviousScene = preservePreviousScene
			});
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshConquest115(battle, run);
		}
	}

	internal static void RefreshConquest115(Conquest115Battle battle, Conquest115Run run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("Conquest 115 scene generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			byte[][] records = battle.Profile.Rooms[i].Map.Records;
			if (!battle.Deaths.TryGetValue((i, -1), out HashSet<ushort> value))
			{
				HashSet<ushort> hashSet = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
				value = hashSet;
			}
			for (int j = 0; j < records.Length; j++)
			{
				ushort item = BinaryPrimitives.ReadUInt16LittleEndian(records[j].AsSpan(6));
				if (!run.ActorAlive(i, j))
				{
					value.Add(item);
				}
				else
				{
					value.Remove(item);
				}
			}
		}
		Conquest115Run.RunState state = run.State;
		bool flag = (uint)(state - 4) <= 1u;
		bool clear = flag;
		foreach (Conquest115Battle.Participant p in battle.Members)
		{
			p.State.Room = run.Room;
			p.State.Clear = clear;
			Conquest115Run.Member member = run.Members.Single((Conquest115Run.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterConquest115Async(Conquest115Battle.Participant p, CancellationToken ct, bool preserveState = false)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Conquest 115 owner");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwner = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwner))
		{
			return;
		}
		byte continuationMask = (preserveState ? p.State.Profile.ContinuationPreservationMask : ((byte)0));
		bool effectivePreserve = preserveState && continuationMask != 0;
		if (!effectivePreserve)
		{
			// 挑战 Boss 的客户端血量取决于角色名望；进本前按真实装备同步，不修改名望。
			if (_inventory != null && Conquest115?.NightmareRules?.ChallengeSlots.Any(s => s.DungeonId == p.State.Profile.Id) == true)
			{
				foreach (byte[] frame in _inventory.BuildRefresh(c, character))
				{
					await c.Sink.SendAsync(frame, "NIGHTMARE entry fame", ct).ConfigureAwait(false);
					if (!Cn110TownReturnOwnershipR780.Current(c, entryOwner)) return;
				}
			}
			await EnterDungeonGateAsync(c, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			if (!Cn110TownReturnOwnershipR780.Current(c, entryOwner))
			{
				return;
			}
		}
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = (effectivePreserve ? ((byte)1) : ((byte)0));
		if (array.Length > 2)
		{
			array[2] = continuationMask;
		}
		await Send(c, 0, 27, array, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwner))
		{
			return;
		}
		await Send(c, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct).ConfigureAwait(continueOnCapturedContext: false);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwner))
		{
			return;
		}
		await SendConquest115RoomAsync(p, full: true, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwner))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
			await Send(c, 0, 3, array2, ct).ConfigureAwait(continueOnCapturedContext: false);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwner))
			{
				p.EntrySent = true;
			}
		}
	}

	internal async Task SendConquest115RoomAsync(Conquest115Battle.Participant p, bool full, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwner = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwner))
		{
			await InstallRoom(c, p.State, ct, 0, null, full, p.State.Conquest115Placement).ConfigureAwait(continueOnCapturedContext: false);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwner))
			{
				p.RoomSent = true;
				p.LoadingRequested = false;
			}
		}
	}

	internal async Task BroadcastPeerRoomAsync(QuestAdventureState mover, IEnumerable<GameConnectionState> observers, CancellationToken ct, byte layered = 0, short[]? position = null, byte[]? nativePlacement = null)
	{
		QuestAdventureRoom room = mover.CurrentRoom;
		byte[] prefix = room.Map.Prefix.ToArray();
		prefix[2] = layered;
		if (nativePlacement != null && nativePlacement.Length != 0)
		{
			MoveMapCn115.WritePlacement(prefix, nativePlacement);
		}
		else if (position != null && position.Length == 2)
		{
			BinaryPrimitives.WriteInt16LittleEndian(prefix.AsSpan(19), position[0]);
			BinaryPrimitives.WriteInt16LittleEndian(prefix.AsSpan(21), position[1]);
		}
		if (mover.Profile.UsesGraph && (nativePlacement == null || nativePlacement.Length == 0))
		{
			byte? entryDirection = mover.EntryDirection;
			if (entryDirection.HasValue)
			{
				prefix[17] = entryDirection.GetValueOrDefault();
				prefix[18] = 5;
			}
		}
		byte[] revisitBody = StartMapCn115.BuildRevisit(prefix, mover.PartySeat);
		foreach (GameConnectionState observer in observers)
		{
			if (observer.Disconnected.IsCancellationRequested || observer.QuestAdventure == null || observer.QuestAdventure.Profile.Id != mover.Profile.Id)
			{
				continue;
			}
			try
			{
				await Send(observer, 0, 29, revisitBody, ct, compressed: false).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (IOException ex)
			{
				_log.Write(ProtocolLogLevel.Warn, "QUEST", "Peer room sync skipped: " + ex.Message, observer.ConnectionId);
			}
			catch (OperationCanceledException ex) when (observer.Disconnected.IsCancellationRequested)
			{
				_log.Write(ProtocolLogLevel.Warn, "QUEST", "Peer room sync cancelled after disconnect: " + ex.Message, observer.ConnectionId);
			}
		}
	}

	internal async Task LoadConquest115Async(Conquest115Battle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct).ConfigureAwait(continueOnCapturedContext: false);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct).ConfigureAwait(continueOnCapturedContext: false);
		p.State.Loaded = true;
	}

	internal Task ClearConquest115Async(Conquest115Battle.Participant p, CancellationToken ct)
	{
		return Send(p.Connection, 0, 31, Convert.FromHexString(p.State.Profile.ClearHex), ct);
	}

	internal async Task CardsConquest115Async(Conquest115Battle.Participant p, byte[] cards, string contentKey, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(p.State.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)p.Character));
		await Send(p.Connection, 0, 34, array, ct).ConfigureAwait(continueOnCapturedContext: false);
		await Send(p.Connection, 0, 35, cards, ct, compressed: true).ConfigureAwait(continueOnCapturedContext: false);
		p.State.Settled = true;
		await NotifyCn110ContentCompletionAsync(p.Connection, p.Account, p.Character, p.State, contentKey, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	internal async Task ConquestCardLayoutAsync(Conquest115Battle.Participant p, byte[] seats, CancellationToken ct)
	{
		if (p.Connection.QuestAdventure == p.State && p.State.Settled)
		{
			if (seats.Length != 1 || seats[0] != 0)
			{
				await Send(p.Connection, 1, 70, DungeonCardSelectionCn115.Layout(seats), ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			else
			{
				await AcknowledgeSeonCardAsync(p.Connection, 70, ct, sendClosed261: false).ConfigureAwait(continueOnCapturedContext: false);
			}
			if (p.Connection.QuestAdventure == p.State)
			{
				await SendSettlementCardsClosed261Async(p.Connection, p.State.Profile.Id, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	internal async Task ReturnConquest115Async(Conquest115Battle.Participant p, Conquest115Run.ReturnTown town, string contentKey, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure != p.State || c.Session.AccountId != p.Account || c.Session.SelectedCharacterId != p.Character)
		{
			return;
		}
		CharacterRecord player = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Conquest 115 return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwner = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwner))
		{
			return;
		}
		if (p.State.Settled)
		{
			await NotifyCn110ContentCompletionAsync(c, p.Account, p.Character, p.State, contentKey, ct).ConfigureAwait(continueOnCapturedContext: false);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwner))
			{
				return;
			}
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, p.Character, player.TownState, _options, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwner))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct).ConfigureAwait(continueOnCapturedContext: false);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwner))
		{
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	internal SpecialDungeonQuestProgress[] ArbitratorQuestPlan(ArbitratorBattle battle, ArbitratorRun run, byte[] record, string eventKey)
	{
		bool flag = _runtime == null;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom currentRoom = battle.Members[0].State.CurrentRoom;
		if (currentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)currentRoom.Map.MapId));
		return battle.Members.Where((ArbitratorBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == run.Encounter.Room && m.State.Layer == run.Encounter.Layer && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((ArbitratorBattle.Participant m) =>
		{
			CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
			return ((object)characterRecord != null) ? _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == ArbitratorRun.RunState.Succeeded) : Array.Empty<SpecialDungeonQuestProgress>();
		}).ToArray();
	}

	internal async Task PublishArbitratorQuests(GameConnectionState c, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord player = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)player != null)
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && !questAdventure.Profile.DisableExperience)
			{
				await _progression.SendExperienceAsync(c, player, ct);
			}
			_runtime?.RefreshCollections(player);
			await _progression.SendProgressAsync(c, player, ct);
		}
	}

	internal SpecialDungeonQuestProgress[] AsrahanLibraryQuestPlan(AsrahanLibraryBattle battle, AsrahanLibraryRun run, byte[] record, string eventKey)
	{
		bool flag = _runtime == null;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom currentRoom = battle.Members[0].State.CurrentRoom;
		if (currentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)currentRoom.Map.MapId));
		return battle.Members.Where((AsrahanLibraryBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == run.Encounter.Room && m.State.Layer == run.Encounter.Layer && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((AsrahanLibraryBattle.Participant m) =>
		{
			CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
			return ((object)characterRecord != null) ? _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == AsrahanLibraryRun.RunState.Succeeded) : Array.Empty<SpecialDungeonQuestProgress>();
		}).ToArray();
	}

	internal async Task PublishAsrahanLibraryQuests(GameConnectionState c, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord player = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)player != null)
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && !questAdventure.Profile.DisableExperience)
			{
				await _progression.SendExperienceAsync(c, player, ct);
			}
			_runtime?.RefreshCollections(player);
			await _progression.SendProgressAsync(c, player, ct);
		}
	}

	internal SpecialDungeonQuestProgress[] AsrahanPreQuestPlan(AsrahanPreBattle battle, AsrahanPreRun run, byte[] record, string eventKey)
	{
		bool flag = _runtime == null;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom currentRoom = battle.Members[0].State.CurrentRoom;
		if (currentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)currentRoom.Map.MapId));
		return battle.Members.Where((AsrahanPreBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == run.Encounter.Room && m.State.Layer == run.Encounter.Layer && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((AsrahanPreBattle.Participant m) =>
		{
			CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
			return ((object)characterRecord != null) ? _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == AsrahanPreRun.RunState.Succeeded) : Array.Empty<SpecialDungeonQuestProgress>();
		}).ToArray();
	}

	internal async Task PublishAsrahanPreQuests(GameConnectionState c, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord player = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)player != null)
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && !questAdventure.Profile.DisableExperience)
			{
				await _progression.SendExperienceAsync(c, player, ct);
			}
			_runtime?.RefreshCollections(player);
			await _progression.SendProgressAsync(c, player, ct);
		}
	}

	internal Dictionary<SpecialDungeonOwner, SpecialDungeonExperience> AssaultKillExperience(AssaultBattle battle, AssaultRun run, byte[] record)
	{
		Dictionary<SpecialDungeonOwner, SpecialDungeonExperience> dictionary = new Dictionary<SpecialDungeonOwner, SpecialDungeonExperience>();
		bool flag = battle.Profile.DisableExperience;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag || battle.Profile.Rooms[run.Encounter.Room].NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return dictionary;
		}
		foreach (AssaultBattle.Participant item in battle.Members.Where((AssaultBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == run.Encounter.Room && m.State.Layer == run.Encounter.Layer && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			CharacterRecord characterRecord = _characters.Find(item.Account, item.Character) ?? throw new InvalidDataException("Missing Assault experience member");
			if (characterRecord.Level >= 115)
			{
				continue;
			}
			uint num;
			byte level;
			long? expectedAccountExperience;
			checked
			{
				num = (uint)Math.Min((_ordinaryRewards ?? throw new InvalidDataException("Missing Assault kill experience rules")).Experience(record[12]), Math.Max(0L, _rewards.MaximumExperience(115) - characterRecord.Experience));
				run.AddExperience(item.Character, num, record[13] == 3);
				level = Math.Min((byte)115, _rewards.Level(characterRecord.Experience + num));
				expectedAccountExperience = null;
				if (run.State == AssaultRun.RunState.Succeeded)
				{
					CharacterRecord current2 = characterRecord with
					{
						Experience = unchecked(characterRecord.Experience + num),
						Level = level
					};
					SpecialDungeonExperience specialDungeonExperience = (Settlement ?? throw new InvalidDataException("Missing Assault clear experience rules")).PrepareSpecial(current2, battle.Profile);
					if ((object)specialDungeonExperience != null)
					{
						num += specialDungeonExperience.Amount;
						level = specialDungeonExperience.Level;
						expectedAccountExperience = specialDungeonExperience.ExpectedAccountExperience;
					}
				}
			}
			if (num != 0)
			{
				_progression.PrepareExperienceValidation(item.Connection, characterRecord)(characterRecord with
				{
					Experience = characterRecord.Experience + num,
					Level = level
				});
				dictionary.Add(new SpecialDungeonOwner(item.Account, item.Character), new SpecialDungeonExperience(characterRecord.Experience, characterRecord.Level, num, level, expectedAccountExperience));
			}
		}
		return dictionary;
	}

	internal SpecialDungeonQuestProgress[] AssaultQuestPlan(AssaultBattle battle, AssaultRun run, byte[] record, string eventKey)
	{
		bool flag = _runtime == null;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom currentRoom = battle.Members[0].State.CurrentRoom;
		if (currentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)currentRoom.Map.MapId));
		return battle.Members.Where((AssaultBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == run.Encounter.Room && m.State.Layer == run.Encounter.Layer && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((AssaultBattle.Participant m) =>
		{
			CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
			return ((object)characterRecord != null) ? _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == AssaultRun.RunState.Succeeded) : Array.Empty<SpecialDungeonQuestProgress>();
		}).ToArray();
	}

	internal async Task PublishAssaultQuests(GameConnectionState c, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord player = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)player != null)
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && !questAdventure.Profile.DisableExperience)
			{
				await _progression.SendExperienceAsync(c, player, ct);
			}
			_runtime?.RefreshCollections(player);
			await _progression.SendProgressAsync(c, player, ct);
		}
	}

	internal SpecialDungeonQuestProgress[] BlackPurgatoryQuestPlan(BlackPurgatoryBattle battle, BlackPurgatoryRun run, byte[] record, string eventKey)
	{
		bool flag = _runtime == null;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom questAdventureRoom = battle.Profile.Rooms.Single((QuestAdventureRoom r) => BlackPurgatoryBattle.Cell(r) == run.Encounter.Cell);
		if (questAdventureRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)questAdventureRoom.Map.MapId));
		return battle.Members.Where((BlackPurgatoryBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && BlackPurgatoryBattle.Cell(m.State.CurrentRoom) == run.Encounter.Cell && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((BlackPurgatoryBattle.Participant m) =>
		{
			CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
			return ((object)characterRecord != null) ? _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == BlackPurgatoryRun.RunState.Succeeded) : Array.Empty<SpecialDungeonQuestProgress>();
		}).ToArray();
	}

	internal async Task PublishBlackPurgatoryQuests(GameConnectionState c, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord player = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)player != null)
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && !questAdventure.Profile.DisableExperience)
			{
				await _progression.SendExperienceAsync(c, player, ct);
			}
			_runtime?.RefreshCollections(player);
			await _progression.SendProgressAsync(c, player, ct);
		}
	}

	internal SpecialDungeonQuestProgress[] DazzlementEventPlan(SpecialDungeonOwner owner, ushort quest, bool occurred)
	{
		if (occurred)
		{
			PvfQuestChain chain = _progression.Chain;
			if (chain != null && chain.Supports(quest) && chain.Objective(quest) is PvfQuestObjectives.DazzlementEvent)
			{
				CharacterRecord characterRecord = _characters.Find(owner.Account, owner.Character);
				QuestRecord questRecord = _characters.ActiveQuests(owner.Account, owner.Character).SingleOrDefault((QuestRecord q) => q.Id == quest);
				if ((object)characterRecord == null || (object)questRecord == null || questRecord.Remaining == 0 || !chain.CanAccept(characterRecord, quest, _characters.CompletedQuests(owner.Account, owner.Character)))
				{
					return Array.Empty<SpecialDungeonQuestProgress>();
				}
				return new SpecialDungeonQuestProgress[1]
				{
					new SpecialDungeonQuestProgress(owner, new DungeonQuestProgress(quest, questRecord.Remaining, 0u))
				};
			}
		}
		return Array.Empty<SpecialDungeonQuestProgress>();
	}

	internal async Task CompleteDazzlementEvent(GameConnectionState c, ushort quest, CancellationToken ct)
	{
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (DazzlementEventPlan(specialDungeonOwner, quest, occurred: true).Length != 0 && _characters.CompleteQuestObjective(specialDungeonOwner.Account, specialDungeonOwner.Character, quest))
		{
			c.QuestProgressChanged = true;
			await PublishTayberrsQuests(c, ct);
		}
	}

	internal async Task SynchronizeDazzlementQuests(GameConnectionState c, DazzlementStash stash, CancellationToken ct)
	{
		if (stash.OpenSlots > 0)
		{
			await CompleteDazzlementEvent(c, 6402, ct);
		}
		if (stash.MaterialClaimed)
		{
			await CompleteDazzlementEvent(c, 6403, ct);
		}
	}

	public async Task<GmQuickRoomResult> GmMoveRoom(GameConnectionState c, string direction, CancellationToken ct)
	{
		var (dx, dy, num, num2, num3) = direction switch
		{
			"left" => (-1, 0, 4, 1, 0), 
			"right" => (1, 0, 1, 4, 1), 
			"up" => (0, -1, 2, 8, 2), 
			"down" => (0, 1, 8, 2, 3), 
			_ => throw new ArgumentException("请选择上、下、左或右。"), 
		};
		if (!c.Disconnected.IsCancellationRequested)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && c.Session.AccountId.HasValue && c.Session.SelectedCharacterId.HasValue)
			{
				QuestAdventureState run = c.QuestAdventure;
				if (run != null && run.Loaded && !run.Clear && !run.Settled)
				{
					DungeonCharacterLife life = run.Life;
					if ((object)life == null || !life.Dead)
					{
						if ((!run.Profile.Ordinary && !run.Profile.Graph && run.Grave == null) || run.Profile.CinematicScene != 0 || run.Conquest115 != null || run.Arbitrator != null || run.AsrahanPre != null || run.AsrahanLibrary != null || run.AsrahanScriptorium != null || run.Grief != null || run.Dazzlement != null || run.Inflorescence != null || run.Tournament != null || run.DeferredLayerMove || run.VisitingWarpRoom.HasValue)
						{
							return new GmQuickRoomResult(Success: false, "当前副本使用专属阶段或剧情流程，请按正常方式继续。");
						}
						QuestAdventureRoom questAdventureRoom = run.Profile.Rooms[run.Room];
						byte[] cell = questAdventureRoom.Map.Prefix;
						if (((run.Layer >= 0 || !questAdventureRoom.ConditionalLayerEntry) && ((questAdventureRoom.Layers.Length != 0 && run.Layer < questAdventureRoom.Layers.Length - 1) || (questAdventureRoom.ReturnToBase && !run.ReturnedScenes.Contains(run.Room)))) || (object)questAdventureRoom.SceneVisit != null || (object)questAdventureRoom.ExternalSceneExit != null)
						{
							return new GmQuickRoomResult(Success: false, "当前房间需要先完成分层或剧情流程。");
						}
						GmRoomTarget move;
						if (run.Grave != null)
						{
							move = Grave?.GmRoomTarget(c, direction);
						}
						else
						{
							int num4 = Array.FindIndex(run.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == cell[0] + dx && r.Map.Prefix[1] == cell[1] + dy);
							if (num4 < 0 || (questAdventureRoom.Doors & num) == 0 || (run.Profile.Rooms[num4].Doors & num2) == 0)
							{
								return new GmQuickRoomResult(Success: false, "这个方向没有可通行的相邻房间。");
							}
							byte[] prefix = run.Profile.Rooms[num4].Map.Prefix;
							byte[] array = prefix.AsSpan(13, 18).ToArray();
							array[4] = (byte)num3;
							array[5] = 5;
							QuestAutoMove autoMove = questAdventureRoom.AutoMove;
							if ((object)autoMove != null && autoMove.X == prefix[0] && autoMove.Y == prefix[1])
							{
								BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(6), autoMove.PositionX);
								BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(8), autoMove.PositionY);
							}
							move = new GmRoomTarget(num4, prefix[0], prefix[1], (byte)num3, array, Encoding.UTF8.GetBytes($"{run.Room}:{run.RoomGeneration}:{cell[0]},{cell[1]}->{prefix[0]},{prefix[1]}"));
						}
						if ((object)move == null)
						{
							return new GmQuickRoomResult(Success: false, "当前阶段或方向没有可通行的相邻房间。");
						}
						ct.ThrowIfCancellationRequested();
						using CancellationTokenSource delivery = new CancellationTokenSource(TimeSpan.FromSeconds(5L));
						_ = 15;
						bool flag2;
						try
						{
							if (run.Castle != null)
							{
								bool flag = Castle != null;
								if (flag)
								{
									flag = await Castle.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.Meister != null)
							{
								bool flag3 = Meister != null;
								if (flag3)
								{
									flag3 = await Meister.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag3;
							}
							else if (run.Oculus != null)
							{
								bool flag4 = Oculus != null;
								if (flag4)
								{
									flag4 = await Oculus.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag4;
							}
							else if (run.BlackPurgatory != null)
							{
								bool flag5 = BlackPurgatory != null;
								if (flag5)
								{
									flag5 = await BlackPurgatory.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag5;
							}
							else if (run.Tayberrs != null)
							{
								bool flag6 = Tayberrs != null;
								if (flag6)
								{
									flag6 = await Tayberrs.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag6;
							}
							else if (run.Storm != null)
							{
								bool flag7 = Storm != null;
								if (flag7)
								{
									flag7 = await Storm.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag7;
							}
							else if (run.Assault != null)
							{
								bool flag8 = Assault != null;
								if (flag8)
								{
									flag8 = await Assault.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag8;
							}
							else if (run.Watcher != null)
							{
								bool flag9 = Watcher != null;
								if (flag9)
								{
									flag9 = await Watcher.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag9;
							}
							else if (run.RubyCurse != null)
							{
								bool flag10 = RubyCurse != null;
								if (flag10)
								{
									flag10 = await RubyCurse.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag10;
							}
							else if (run.SpiritHeaven != null)
							{
								bool flag11 = SpiritHeaven != null;
								if (flag11)
								{
									flag11 = await SpiritHeaven.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag11;
							}
							else if (run.Grave != null)
							{
								bool flag12 = Grave != null;
								if (flag12)
								{
									flag12 = await Grave.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag12;
							}
							else if (run.TotalWar != null)
							{
								bool flag13 = TotalWar != null;
								if (flag13)
								{
									flag13 = await TotalWar.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag13;
							}
							else if (run.Raid != null)
							{
								bool flag14 = Raids != null;
								if (flag14)
								{
									flag14 = await Raids.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag14;
							}
							else if (run.Seon != null)
							{
								Cn115SeonPreparation cn115SeonPreparation = Seon.FirstOrDefault((Cn115SeonPreparation f) => f.Owns(c));
								bool flag15 = cn115SeonPreparation != null;
								if (flag15)
								{
									flag15 = await cn115SeonPreparation.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag15;
							}
							else if (run.Legion != null)
							{
								int generation = run.RoomGeneration;
								await MoveLegionAsync(c, run, move.Room, move.Direction, move.Placement, delivery.Token);
								flag2 = run.Room == move.Room && run.RoomGeneration != generation;
							}
							else
							{
								run.EntryDirection = move.Direction;
								run.Room = move.Room;
								await InstallRoom(c, run, delivery.Token, (run.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: false, move.Placement);
								flag2 = true;
							}
						}
						catch (InvalidDataException ex)
						{
							_log.Write(ProtocolLogLevel.Warn, "GM-QUICK-ROOM", ex.Message, c.ConnectionId);
							return new GmQuickRoomResult(Success: false, "当前阶段、路线或队伍状态不允许切换至该房间。");
						}
						catch (Exception ex2) when (((ex2 is IOException || ex2 is OperationCanceledException || ex2 is ObjectDisposedException) ? 1 : 0) != 0)
						{
							c.AbortConnection();
							_log.Write(ProtocolLogLevel.Warn, "GM-QUICK-ROOM", "Movement delivery interrupted: " + ex2.Message, c.ConnectionId);
							return new GmQuickRoomResult(Success: false, "游戏连接中断，请重新登录恢复副本进度。");
						}
						if (!flag2)
						{
							return new GmQuickRoomResult(Success: false, "当前阶段、路线或队伍状态不允许切换至该房间。");
						}
						_log.Write(ProtocolLogLevel.Info, "GM-QUICK-ROOM", $"dungeon={run.Profile.Id} room={move.Room} direction={direction}; no simulated deaths", c.ConnectionId);
						return new GmQuickRoomResult(Success: true, "已切换至相邻房间；跳过的怪物不产生击杀、掉落或任务奖励。");
					}
				}
			}
		}
		return new GmQuickRoomResult(Success: false, "请先进入副本并等待房间加载完成。");
	}

	internal SpecialDungeonQuestProgress[] LegionBossQuestPlan(LegionBattle battle, LegionRun run, QuestAdventureState source, ushort actor, byte[] record, string eventKey)
	{
		if (_runtime == null || source.Legion != battle || record[13] != 3 || run.State != LegionRun.RunState.Defeated || run.Attempt != battle.Attempt)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom room = source.CurrentRoom;
		bool cleared = room.Map.Records.All((byte[] row) =>
		{
			ushort num = BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6));
			return num == actor || source.Dead.Contains(num) || room.NonBlockingEntities.Contains(num);
		}) && (source.Layer != -1 || battle.Monsters.Where((LegionBattle.DynamicActor m) => m.Room == source.Room).All((LegionBattle.DynamicActor m) => m.Actor == actor || source.Dead.Contains(m.Actor)));
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)source.Profile.Id, source.Profile.Difficulty, (int)room.Map.MapId));
		return battle.Members.Where((LegionBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == source.Room && m.State.Layer == source.Layer && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((LegionBattle.Participant m) =>
		{
			CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
			return ((object)characterRecord != null) ? _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, cleared, dungeonCleared: true) : Array.Empty<SpecialDungeonQuestProgress>();
		}).ToArray();
	}

	internal async Task RefreshLegionRewardQuests(GameConnectionState c, CharacterRecord character, CancellationToken ct)
	{
		if (_runtime != null)
		{
			_runtime.RefreshCollections(character);
			await _progression.SendProgressAsync(c, character, ct);
		}
	}

	internal async Task PublishLegionQuests(GameConnectionState c, CancellationToken ct)
	{
		if (_runtime == null)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (accountId.HasValue)
		{
			long valueOrDefault2 = accountId.GetValueOrDefault();
			CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
			if ((object)characterRecord != null)
			{
				await _progression.SendProgressAsync(c, characterRecord, ct);
			}
		}
	}

	internal SpecialDungeonExperience? OculusClearExperience(QuestAdventureProfile profile, SpecialDungeonOwner owner)
	{
		CharacterRecord characterRecord = _characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing Oculus experience owner");
		if (profile.DisableExperience || characterRecord.Level >= 115)
		{
			return null;
		}
		return (Settlement ?? throw new InvalidDataException("Missing Oculus clear experience rules")).PrepareSpecial(characterRecord, profile);
	}

	internal Dictionary<SpecialDungeonOwner, SpecialDungeonExperience> OculusKillExperience(OculusBattle battle, OculusRun run, byte[] record)
	{
		Dictionary<SpecialDungeonOwner, SpecialDungeonExperience> dictionary = new Dictionary<SpecialDungeonOwner, SpecialDungeonExperience>();
		bool flag = battle.Profile.DisableExperience;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag || battle.Profile.Rooms[run.Encounter.Room].NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return dictionary;
		}
		foreach (OculusBattle.Participant item in battle.Members.Where((OculusBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && OculusBattle.Cell(m.State.CurrentRoom) == run.Encounter.Cell && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			CharacterRecord characterRecord = _characters.Find(item.Account, item.Character) ?? throw new InvalidDataException("Missing Oculus experience member");
			if (characterRecord.Level < 115)
			{
				uint num = checked((uint)Math.Min((_ordinaryRewards ?? throw new InvalidDataException("Missing Oculus kill experience rules")).Experience(record[12]), Math.Max(0L, _rewards.MaximumExperience(115) - characterRecord.Experience)));
				if (num != 0)
				{
					byte level = Math.Min((byte)115, _rewards.Level(checked(characterRecord.Experience + num)));
					_progression.PrepareExperienceValidation(item.Connection, characterRecord)(characterRecord with
					{
						Experience = characterRecord.Experience + num,
						Level = level
					});
					dictionary.Add(new SpecialDungeonOwner(item.Account, item.Character), new SpecialDungeonExperience(characterRecord.Experience, characterRecord.Level, num, level));
					run.AddExperience(item.Character, num, record[13] == 3);
				}
			}
		}
		return dictionary;
	}

	internal SpecialDungeonQuestProgress[] OculusQuestPlan(OculusBattle battle, OculusRun run, byte[] record, string eventKey)
	{
		bool flag = _runtime == null;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom questAdventureRoom = battle.Profile.Rooms.Single((QuestAdventureRoom r) => OculusBattle.Cell(r) == run.Encounter.Cell);
		if (questAdventureRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)questAdventureRoom.Map.MapId));
		return battle.Members.Where((OculusBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && OculusBattle.Cell(m.State.CurrentRoom) == run.Encounter.Cell && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((OculusBattle.Participant m) =>
		{
			CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
			return ((object)characterRecord != null) ? _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == OculusRun.RunState.Succeeded) : Array.Empty<SpecialDungeonQuestProgress>();
		}).ToArray();
	}

	internal async Task PublishOculusQuests(GameConnectionState c, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord player = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)player != null)
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && !questAdventure.Profile.DisableExperience)
			{
				await _progression.SendExperienceAsync(c, player, ct);
			}
			_runtime?.RefreshCollections(player);
			await _progression.SendProgressAsync(c, player, ct);
		}
	}

	private static uint SaturateAdd(uint left, uint right)
	{
		ulong sum = (ulong)left + right;
		return (sum >= uint.MaxValue) ? uint.MaxValue : (uint)sum;
	}

	private static long SaturateAdd(long left, uint right)
	{
		if (left >= long.MaxValue - right)
		{
			return long.MaxValue;
		}
		return left + right;
	}

	private static int SaturateInt32(uint value)
	{
		return (value >= int.MaxValue) ? int.MaxValue : (int)value;
	}

	private static ushort SaturateUInt16(long value)
	{
		return (ushort)Math.Clamp(value, 0L, (long)ushort.MaxValue);
	}

	private static ushort SaturateUInt16(int value)
	{
		return (ushort)Math.Clamp(value, 0, (int)ushort.MaxValue);
	}

	private static void ResetOrdinaryMonsterBaseline(GameConnectionState c)
	{
		if (c.QuestAdventure == null)
		{
			c.NextOrdinaryMonster = OrdinaryMonsterBaseline;
		}
	}

	private static int ResolveActorStart(int preferredStart, long maxCharacterId, int requiredActors, int minimumWrapFloor = OrdinaryMonsterBaseline)
	{
		int charFloor = (maxCharacterId >= 0 && maxCharacterId < 65535) ? ((int)maxCharacterId + 1) : 1;
		int start = Math.Max(preferredStart, charFloor);
		if (requiredActors <= 0)
		{
			return (start > 65535) ? Math.Min(Math.Max(minimumWrapFloor, charFloor), 65535) : start;
		}
		int maxStart = 65535 - requiredActors + 1;
		if (start > maxStart)
		{
			int wrapped = Math.Max(minimumWrapFloor, charFloor);
			if (wrapped <= maxStart)
			{
				return wrapped;
			}
			if (charFloor <= maxStart)
			{
				return charFloor;
			}
		}
		return start;
	}

	private static void AdvanceRestoredAdventureCounters(GameConnectionState connection, QuestAdventureState run)
	{
		int maxActor = 0;
		foreach (QuestAdventureRoom room in run.Profile.Rooms)
		{
			foreach (QuestAdventureRoom scene in room.Scenes)
			{
				foreach (byte[] record in scene.Map.Records)
				{
					if (record.Length >= 8)
					{
						int actor = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6));
						if (actor > maxActor)
						{
							maxActor = actor;
						}
					}
				}
			}
		}
		if (maxActor > 0)
		{
			int nextActor = maxActor + 1;
			if (connection.NextOrdinaryMonster < nextActor)
			{
				connection.NextOrdinaryMonster = nextActor;
			}
		}
		uint maxDrop = 0u;
		foreach (uint dropKey in run.Drops.Keys)
		{
			if (dropKey > maxDrop)
			{
				maxDrop = dropKey;
			}
		}
		foreach (uint dropKey in run.DropLayers.Keys)
		{
			if (dropKey > maxDrop)
			{
				maxDrop = dropKey;
			}
		}
		foreach (uint dropKey in run.PickedDrops)
		{
			if (dropKey > maxDrop)
			{
				maxDrop = dropKey;
			}
		}
		foreach (StartMapCn115.SpecialPassiveObjectItem[] items in run.SpecialPassiveRoomItems.Values)
		{
			foreach (StartMapCn115.SpecialPassiveObjectItem item in items)
			{
				if (item.ItemUniqueId > maxDrop)
				{
					maxDrop = item.ItemUniqueId;
				}
			}
		}
		foreach (uint[] keys in run.DeathDrops.Values)
		{
			foreach (uint dropKey in keys)
			{
				if (dropKey > maxDrop)
				{
					maxDrop = dropKey;
				}
			}
		}
		uint nextDrop = (maxDrop == uint.MaxValue) ? uint.MaxValue : (maxDrop + 1u);
		if (connection.NextOrdinaryDrop < nextDrop)
		{
			connection.NextOrdinaryDrop = nextDrop;
		}
	}

	internal static uint AllocateOrdinaryDropKey(GameConnectionState c, QuestAdventureState run)
	{
		uint key = c.NextOrdinaryDrop;
		if (key == 0u)
		{
			key = 1u;
		}
		while (run.PlayerDrops.ContainsKey(key) || run.Drops.ContainsKey(key) || run.DropLayers.ContainsKey(key) || run.PickedDrops.Contains(key))
		{
			if (key == uint.MaxValue)
			{
				throw new InvalidOperationException("Ground object key budget exhausted");
			}
			key++;
		}
		if (key == uint.MaxValue)
		{
			throw new InvalidOperationException("Ground object key budget exhausted");
		}
		c.NextOrdinaryDrop = key + 1u;
		return key;
	}

	private static bool IsLocalDynamicDeathCandidate(QuestAdventureState run, long characterId, ushort monster)
	{
		if (monster == 0 || monster == characterId)
		{
			return false;
		}
		if (run.Legion != null || run.Raid != null || run.Tournament != null ||
			run.TotalWar != null || run.Conquest115 != null ||
			run.AsrahanScriptorium != null || run.AsrahanLibrary != null || run.AsrahanPre != null ||
			run.Meister != null || run.Castle != null || run.Seon != null || run.Oculus != null || run.BlackPurgatory != null ||
			run.Tayberrs != null || run.Arbitrator != null || run.Storm != null || run.Assault != null ||
			run.RubyCurse != null || run.Watcher != null || run.SpiritHeaven != null || run.Grief != null ||
			run.Dazzlement != null || run.Grave != null || run.Inflorescence != null)
		{
			return false;
		}
		if (run.OrdinaryPartyR175 != null && run.OrdinaryPartyR175.Members.Any((Cn110OrdinaryPartyR175.Participant m) => m.Character == monster))
		{
			return false;
		}
		if (run.TunerBattle != null && run.TunerBattle.Members.Any((Cn110TunerBattle.Participant m) => m.Player.Id == monster))
		{
			return false;
		}
		SubjugationSeat[]? subjugationRoster = run.Subjugation?.EntryRoster;
		if (subjugationRoster != null && subjugationRoster.Any((SubjugationSeat s) => s.Character == monster))
		{
			return false;
		}
		foreach (QuestAdventureRoom room in run.Profile.Rooms)
		{
			foreach (QuestAdventureRoom scene in room.Scenes)
			{
				foreach (byte[] record in scene.Map.Records)
				{
					if (record.Length >= 8 && BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6)) == monster)
					{
						return false;
					}
				}
			}
		}
		return true;
	}

	private QuestAdventureProfile? RemapActors(GameConnectionState c, QuestAdventureProfile profile, long id)
	{
		if (!profile.UsesGraph || profile.IsTrainingRoom)
		{
			return profile;
		}
		int num = profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		int num2 = ResolveActorStart(c.NextOrdinaryMonster, id, num);
		if (num2 > 65535 - num + 1)
		{
			_log.Write(ProtocolLogLevel.Warn, "DUNGEON", "Ordinary actor ID budget exhausted; reconnect required", c.ConnectionId);
			return null;
		}
		int nextId = num2;
		QuestAdventureRoom[] rooms = profile.Rooms.Select(Remap).ToArray();
		profile = profile with
		{
			Rooms = rooms
		};
		c.NextOrdinaryMonster = nextId;
		return profile;
		QuestAdventureRoom Remap(QuestAdventureRoom room)
		{
			StartMapCn115.Body map = room.Map;
			HashSet<ushort> nonBlocking = room.NonBlockingEntities.ToHashSet();
			List<ushort> remapped = new List<ushort>();
			List<ushort> remappedSignals = new List<ushort>();
			byte[][] records = map.Records.Select(checked((byte[] source) =>
			{
				byte[] array = source.ToArray();
				ushort num3 = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(6));
				int num4 = nextId;
				nextId = num4 + 1;
				ushort num5 = (ushort)num4;
				BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), num5);
				if (nonBlocking.Contains(num3))
				{
					remapped.Add(num5);
				}
				if (room.ClearSignalEntities.Contains(num3))
				{
					remappedSignals.Add(num5);
				}
				return array;
			})).ToArray();
			map = map with
			{
				Records = records
			};
			return room with
			{
				BodyHex = Convert.ToHexString(StartMapCn115.Build(map, room.Compressed)),
				NonBlockingEntities = remapped.ToArray(),
				ClearSignalEntities = remappedSignals.ToArray(),
				Layers = room.Layers.Select(Remap).ToArray()
			};
		}
	}

	internal ArbitratorBattle PrepareArbitrator(IReadOnlyList<Cn115PartyDirectory.Member> roster, ArbitratorRun run, Cn115ArbitratorPreparation preparation)
	{
		QuestAdventureProfile profile = run.Encounter.Scene.Profile;
		if (roster.Count == 0 || roster.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Arbitrator scene requires owned members");
		}
		GameConnectionState connection = roster[0].Connection;
		int actorStart = run.ActorStart;
		int num = profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		if (run.ActorAttempt != run.Attempt || actorStart > 65535 - num + 1)
		{
			throw new InvalidDataException("Arbitrator actor IDs exhausted");
		}
		connection.NextOrdinaryMonster = actorStart;
		QuestAdventureProfile profile2 = RemapActors(connection, profile, run.Members.Max((ArbitratorRun.Member m) => m.Character)) ?? throw new InvalidDataException("Arbitrator actor reservation failed");
		ArbitratorBattle arbitratorBattle = new ArbitratorBattle(run.Id.ToString("N"), run.Attempt, profile2, preparation);
		foreach (Cn115PartyDirectory.Member item in roster)
		{
			item.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindArbitrator(arbitratorBattle, item, run);
		}
		return arbitratorBattle;
	}

	internal static void RebindArbitrator(ArbitratorBattle battle, Cn115PartyDirectory.Member member, ArbitratorRun run)
	{
		GameConnectionState c = member.Connection;
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Arbitrator connection changed");
		}
		if (!battle.Roster.Any((ArbitratorBattle.Participant p) => p.Connection == c && p.Character == member.Character && c.QuestAdventure == p.State))
		{
			battle.Roster.RemoveAll((ArbitratorBattle.Participant p) => p.Character == member.Character);
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max());
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				Arbitrator = battle,
				PartySeat = member.Seat,
				Room = run.Encounter.Room,
				Layer = run.Encounter.Layer
			};
			battle.Roster.Add(new ArbitratorBattle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState));
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshArbitrator(battle, run);
		}
	}

	internal static void RefreshArbitrator(ArbitratorBattle battle, ArbitratorRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("Arbitrator scene generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			for (int j = -1; j < battle.Profile.Rooms[i].Layers.Length; j++)
			{
				byte[][] records = ((j < 0) ? battle.Profile.Rooms[i] : battle.Profile.Rooms[i].Layers[j]).Map.Records;
				if (!battle.Deaths.TryGetValue((i, j), out HashSet<ushort> value))
				{
					HashSet<ushort> hashSet = (battle.Deaths[(i, j)] = new HashSet<ushort>());
					value = hashSet;
				}
				for (int k = 0; k < records.Length; k++)
				{
					if (!run.Encounter.ActorAlive(i, j, k))
					{
						value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[k].AsSpan(6)));
					}
				}
			}
		}
		foreach (ArbitratorBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			bool clear = (uint)(run.State - 3) <= 1u;
			state.Clear = clear;
			ArbitratorRun.Member member = run.Members.Single((ArbitratorRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterArbitratorAsync(ArbitratorBattle.Participant p, ArbitratorRun.Reward reward, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Arbitrator owner");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1060EnterArbitratorAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterArbitratorAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(p.Connection, character, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterArbitratorAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterArbitratorAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterArbitratorAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 1766, ArbitratorCn115.PreparedDrop(reward.Rarity, reward.PreviewReserved), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterArbitratorAsync))
		{
			return;
		}
		await SendArbitratorRoomAsync(p, full: true, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterArbitratorAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
			await Send(p.Connection, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterArbitratorAsync))
			{
				p.EntrySent = true;
			}
		}
	}

	internal async Task SendArbitratorRoomAsync(ArbitratorBattle.Participant p, bool full, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1060SendArbitratorRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendArbitratorRoomAsync))
		{
			await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.ArbitratorPlacement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendArbitratorRoomAsync))
			{
				p.RoomSent = true;
				p.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadArbitratorAsync(ArbitratorBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal Task ClearArbitratorAsync(ArbitratorBattle.Participant p, CancellationToken ct)
	{
		return Send(p.Connection, 0, 31, Convert.FromHexString(p.State.Profile.ClearHex), ct);
	}

	internal async Task CardsArbitratorAsync(ArbitratorBattle.Participant p, byte[] cards, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(p.State.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)p.Character));
		await Send(p.Connection, 0, 34, array, ct);
		await Send(p.Connection, 0, 35, cards, ct, compressed: true);
		p.State.Settled = true;
		await NotifyCn110ContentCompletionAsync(p.Connection, p.Account, p.Character, p.State, "arbitrator", ct);
	}

	internal async Task AcknowledgeArbitratorCardsAsync(GameConnectionState c, ushort opcode, CancellationToken ct, bool sendClosed261 = true)
	{
		await Send(c, 1, opcode, Convert.FromHexString(opcode switch
		{
			69 => _options.SettlementReadyHex, 
			70 => _options.SettlementLayoutHex, 
			71 => _options.SettlementFreeSelectionHex, 
			_ => throw new InvalidDataException("Unsupported arbitrator card acknowledgement"), 
		}), ct);
		if ((opcode == 70) & sendClosed261)
		{
			await SendSettlementCardsClosed261Async(c, c.QuestAdventure?.Profile.Id ?? 0, ct);
		}
	}

	internal async Task ReturnArbitratorAsync(ArbitratorBattle.Participant p, ArbitratorRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure != p.State || c.Session.AccountId != p.Account || c.Session.SelectedCharacterId != p.Character)
		{
			return;
		}
		CharacterRecord player = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Arbitrator return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR780ReturnArbitratorAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnArbitratorAsync))
		{
			return;
		}
		byte? exitOption = p.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await NavigateTayberrsAsync(c, valueOrDefault, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnArbitratorAsync))
			{
				return;
			}
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, p.Character, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnArbitratorAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnArbitratorAsync))
		{
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
		}
	}

	internal AsrahanLibraryBattle PrepareAsrahanLibrary(IReadOnlyList<Cn115PartyDirectory.Member> roster, AsrahanLibraryRun run, Cn115AsrahanLibraryPreparation preparation)
	{
		QuestAdventureProfile profile = run.Encounter.Scene.Profile;
		if (roster.Count == 0 || roster.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("AsrahanLibrary scene requires owned members");
		}
		GameConnectionState connection = roster[0].Connection;
		int actorStart = run.ActorStart;
		int num = profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		if (run.ActorAttempt != run.Attempt || actorStart > 65535 - num + 1)
		{
			throw new InvalidDataException("AsrahanLibrary actor IDs exhausted");
		}
		connection.NextOrdinaryMonster = actorStart;
		QuestAdventureProfile profile2 = RemapActors(connection, profile, run.Members.Max((AsrahanLibraryRun.Member m) => m.Character)) ?? throw new InvalidDataException("AsrahanLibrary actor reservation failed");
		AsrahanLibraryBattle asrahanLibraryBattle = new AsrahanLibraryBattle(run.Id.ToString("N"), run.Attempt, profile2, preparation);
		foreach (Cn115PartyDirectory.Member item in roster)
		{
			item.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindAsrahanLibrary(asrahanLibraryBattle, item, run);
		}
		return asrahanLibraryBattle;
	}

	internal static void RebindAsrahanLibrary(AsrahanLibraryBattle battle, Cn115PartyDirectory.Member member, AsrahanLibraryRun run)
	{
		GameConnectionState c = member.Connection;
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("AsrahanLibrary connection changed");
		}
		if (!battle.Roster.Any((AsrahanLibraryBattle.Participant p) => p.Connection == c && p.Character == member.Character && c.QuestAdventure == p.State))
		{
			battle.Roster.RemoveAll((AsrahanLibraryBattle.Participant p) => p.Character == member.Character);
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max());
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				AsrahanLibrary = battle,
				PartySeat = member.Seat,
				Room = run.Encounter.Room,
				Layer = run.Encounter.Layer
			};
			battle.Roster.Add(new AsrahanLibraryBattle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState));
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshAsrahanLibrary(battle, run);
		}
	}

	internal static void RefreshAsrahanLibrary(AsrahanLibraryBattle battle, AsrahanLibraryRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("AsrahanLibrary scene generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			for (int j = -1; j < battle.Profile.Rooms[i].Layers.Length; j++)
			{
				byte[][] records = ((j < 0) ? battle.Profile.Rooms[i] : battle.Profile.Rooms[i].Layers[j]).Map.Records;
				if (!battle.Deaths.TryGetValue((i, j), out HashSet<ushort> value))
				{
					HashSet<ushort> hashSet = (battle.Deaths[(i, j)] = new HashSet<ushort>());
					value = hashSet;
				}
				for (int k = 0; k < records.Length; k++)
				{
					if (!run.Encounter.ActorAlive(i, j, k))
					{
						value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[k].AsSpan(6)));
					}
				}
			}
		}
		foreach (AsrahanLibraryBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			bool clear = (uint)(run.State - 3) <= 1u;
			state.Clear = clear;
			AsrahanLibraryRun.Member member = run.Members.Single((AsrahanLibraryRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterAsrahanLibraryAsync(AsrahanLibraryBattle.Participant p, AsrahanLibraryRun.Reward reward, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing AsrahanLibrary owner");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1060EnterAsrahanLibraryAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanLibraryAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(p.Connection, character, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanLibraryAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanLibraryAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanLibraryAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 1766, ArbitratorCn115.PreparedDrop(reward.Rarity, reward.PreviewReserved), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanLibraryAsync))
		{
			return;
		}
		await SendAsrahanLibraryRoomAsync(p, full: true, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanLibraryAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
			await Send(p.Connection, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanLibraryAsync))
			{
				p.EntrySent = true;
			}
		}
	}

	internal async Task SendAsrahanLibraryRoomAsync(AsrahanLibraryBattle.Participant p, bool full, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1060SendAsrahanLibraryRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendAsrahanLibraryRoomAsync))
		{
			await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.AsrahanLibraryPlacement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendAsrahanLibraryRoomAsync))
			{
				p.RoomSent = true;
				p.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadAsrahanLibraryAsync(AsrahanLibraryBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal Task ClearAsrahanLibraryAsync(AsrahanLibraryBattle.Participant p, CancellationToken ct)
	{
		return Send(p.Connection, 0, 31, Convert.FromHexString(p.State.Profile.ClearHex), ct);
	}

	internal async Task CardsAsrahanLibraryAsync(AsrahanLibraryBattle.Participant p, byte[] cards, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(p.State.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)p.Character));
		await Send(p.Connection, 0, 34, array, ct);
		await Send(p.Connection, 0, 35, cards, ct, compressed: true);
		p.State.Settled = true;
		await NotifyCn110ContentCompletionAsync(p.Connection, p.Account, p.Character, p.State, "asrahan-library", ct);
	}

	internal async Task ReturnAsrahanLibraryAsync(AsrahanLibraryBattle.Participant p, AsrahanLibraryRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure != p.State || c.Session.AccountId != p.Account || c.Session.SelectedCharacterId != p.Character)
		{
			return;
		}
		CharacterRecord player = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing AsrahanLibrary return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR780ReturnAsrahanLibraryAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanLibraryAsync))
		{
			return;
		}
		byte? exitOption = p.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await NavigateTayberrsAsync(c, valueOrDefault, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanLibraryAsync))
			{
				return;
			}
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, p.Character, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanLibraryAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanLibraryAsync))
		{
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
		}
	}

	internal AsrahanPreBattle PrepareAsrahanPre(IReadOnlyList<Cn115PartyDirectory.Member> roster, AsrahanPreRun run, Cn115AsrahanPrePreparation preparation)
	{
		QuestAdventureProfile profile = run.Encounter.Scene.Profile;
		if (roster.Count == 0 || roster.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("AsrahanPre scene requires owned members");
		}
		GameConnectionState connection = roster[0].Connection;
		int actorStart = run.ActorStart;
		int num = profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		if (run.ActorAttempt != run.Attempt || actorStart > 65535 - num + 1)
		{
			throw new InvalidDataException("AsrahanPre actor IDs exhausted");
		}
		connection.NextOrdinaryMonster = actorStart;
		QuestAdventureProfile profile2 = RemapActors(connection, profile, run.Members.Max((AsrahanPreRun.Member m) => m.Character)) ?? throw new InvalidDataException("AsrahanPre actor reservation failed");
		AsrahanPreBattle asrahanPreBattle = new AsrahanPreBattle(run.Id.ToString("N"), run.Attempt, profile2, preparation);
		foreach (Cn115PartyDirectory.Member item in roster)
		{
			item.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindAsrahanPre(asrahanPreBattle, item, run);
		}
		return asrahanPreBattle;
	}

	internal static void RebindAsrahanPre(AsrahanPreBattle battle, Cn115PartyDirectory.Member member, AsrahanPreRun run)
	{
		GameConnectionState c = member.Connection;
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("AsrahanPre connection changed");
		}
		if (!battle.Roster.Any((AsrahanPreBattle.Participant p) => p.Connection == c && p.Character == member.Character && c.QuestAdventure == p.State))
		{
			battle.Roster.RemoveAll((AsrahanPreBattle.Participant p) => p.Character == member.Character);
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max());
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				AsrahanPre = battle,
				PartySeat = member.Seat,
				Room = run.Encounter.Room,
				Layer = run.Encounter.Layer
			};
			battle.Roster.Add(new AsrahanPreBattle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState));
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshAsrahanPre(battle, run);
		}
	}

	internal static void RefreshAsrahanPre(AsrahanPreBattle battle, AsrahanPreRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("AsrahanPre scene generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			for (int j = -1; j < battle.Profile.Rooms[i].Layers.Length; j++)
			{
				byte[][] records = ((j < 0) ? battle.Profile.Rooms[i] : battle.Profile.Rooms[i].Layers[j]).Map.Records;
				if (!battle.Deaths.TryGetValue((i, j), out HashSet<ushort> value))
				{
					HashSet<ushort> hashSet = (battle.Deaths[(i, j)] = new HashSet<ushort>());
					value = hashSet;
				}
				for (int k = 0; k < records.Length; k++)
				{
					if (!run.Encounter.ActorAlive(i, j, k))
					{
						value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[k].AsSpan(6)));
					}
				}
			}
		}
		foreach (AsrahanPreBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			bool clear = (uint)(run.State - 6) <= 1u;
			state.Clear = clear;
			AsrahanPreRun.Member member = run.Members.Single((AsrahanPreRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterAsrahanPreAsync(AsrahanPreBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing AsrahanPre owner");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1060EnterAsrahanPreAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanPreAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(p.Connection, character, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanPreAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanPreAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanPreAsync))
		{
			return;
		}
		await SendAsrahanPreRoomAsync(p, full: true, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanPreAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
			await Send(p.Connection, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanPreAsync))
			{
				p.EntrySent = true;
			}
		}
	}

	internal async Task SendAsrahanPreRoomAsync(AsrahanPreBattle.Participant p, bool full, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1060SendAsrahanPreRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendAsrahanPreRoomAsync))
		{
			await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.AsrahanPrePlacement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendAsrahanPreRoomAsync))
			{
				p.RoomSent = true;
				p.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadAsrahanPreAsync(AsrahanPreBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal Task ClearAsrahanPreAsync(AsrahanPreBattle.Participant p, CancellationToken ct)
	{
		return Send(p.Connection, 0, 31, Convert.FromHexString(p.State.Profile.ClearHex), ct);
	}

	internal async Task ReturnAsrahanPreAsync(AsrahanPreBattle.Participant p, AsrahanPreRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure != p.State || c.Session.AccountId != p.Account || c.Session.SelectedCharacterId != p.Character)
		{
			return;
		}
		CharacterRecord characterRecord = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing AsrahanPre return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR780ReturnAsrahanPreAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanPreAsync))
		{
			return;
		}
		await NotifyCn110ContentCompletionAsync(c, p.Account, p.Character, p.State, "asrahan-pre", ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanPreAsync))
		{
			return;
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, p.Character, characterRecord.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanPreAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanPreAsync))
		{
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
		}
	}

	internal AsrahanScriptoriumBattle PrepareAsrahanScriptorium(GameConnectionState c, AsrahanScriptoriumRun run, QuestAdventureProfile profile, Cn115AsrahanScriptoriumPreparation preparation)
	{
		if (!run.Owns(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), c.ConnectionId))
		{
			throw new InvalidDataException("Scriptorium scene ownership changed");
		}
		AsrahanScriptoriumBattle asrahanScriptoriumBattle = new AsrahanScriptoriumBattle(run.Id.ToString("N"), run.Generation, c, profile, preparation);
		asrahanScriptoriumBattle.State.AsrahanScriptorium = asrahanScriptoriumBattle;
		asrahanScriptoriumBattle.State.Room = Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.MapId == run.Encounter.Map);
		if (asrahanScriptoriumBattle.State.Room < 0)
		{
			throw new InvalidDataException("Scriptorium floor missing from scene");
		}
		c.QuestAdventure = asrahanScriptoriumBattle.State;
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		RefreshAsrahanScriptorium(asrahanScriptoriumBattle, run);
		return asrahanScriptoriumBattle;
	}

	internal static void RefreshAsrahanScriptorium(AsrahanScriptoriumBattle battle, AsrahanScriptoriumRun run)
	{
		if (battle.Generation != run.Generation || battle.RunId != run.Id.ToString("N"))
		{
			throw new InvalidDataException("Scriptorium scene generation changed");
		}
		foreach (AsrahanScriptoriumWaves.Actor item in run.Encounter.History.Where((AsrahanScriptoriumWaves.Actor a) => a.Dead))
		{
			battle.State.Dead.Add(item.Sequence);
		}
		battle.State.Clear = run.AllFloorsCleared;
		battle.State.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
		battle.Connection.NextOrdinaryMonster = Math.Max(battle.Connection.NextOrdinaryMonster, run.LastSequence + 1);
	}

	internal async Task EnterAsrahanScriptoriumAsync(AsrahanScriptoriumBattle b, CancellationToken ct)
	{
		CharacterRecord player = _characters.Find(b.Owner.Account, b.Owner.Character) ?? throw new InvalidDataException("Missing Scriptorium owner");
		GameConnectionState c = b.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1060EnterAsrahanScriptoriumAsync = Cn110TownReturnOwnershipR780.Capture(c, b.State, b.Owner.Account, b.Owner.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanScriptoriumAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(b.Connection, player, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanScriptoriumAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(b.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(b.Connection, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanScriptoriumAsync))
		{
			return;
		}
		await Send(b.Connection, 0, 28, Convert.FromHexString(b.State.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanScriptoriumAsync))
		{
			return;
		}
		await SendAsrahanScriptoriumRoomAsync(b, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanScriptoriumAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)player.Id));
			await Send(b.Connection, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAsrahanScriptoriumAsync))
			{
				b.EntrySent = true;
			}
		}
	}

	internal async Task SendAsrahanScriptoriumRoomAsync(AsrahanScriptoriumBattle b, CancellationToken ct)
	{
		GameConnectionState c = b.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1060SendAsrahanScriptoriumRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, b.State, b.Owner.Account, b.Owner.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendAsrahanScriptoriumRoomAsync))
		{
			await InstallRoom(b.Connection, b.State, ct, 0, null, forceFull: true, b.Placement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendAsrahanScriptoriumRoomAsync))
			{
				b.RoomSent = true;
				b.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadAsrahanScriptoriumAsync(AsrahanScriptoriumBattle b, CancellationToken ct)
	{
		await Send(b.Connection, 1, 37, Convert.FromHexString(b.State.Profile.LoadingAckHex), ct);
		await Send(b.Connection, 0, 30, Convert.FromHexString(b.State.Profile.LoadingResultHex), ct);
		b.State.Loaded = true;
	}

	internal async Task CardsAsrahanScriptoriumAsync(AsrahanScriptoriumBattle b, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(b.State.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)b.Owner.Character));
		await Send(b.Connection, 0, 34, array, ct);
		await Send(b.Connection, 0, 35, DungeonRewardsCn115.NoCardCompletion(0u, 0u), ct, compressed: true);
		b.State.Settled = true;
		await NotifyCn110ContentCompletionAsync(b.Connection, b.Owner.Account, b.Owner.Character, b.State, "asrahan-scriptorium", ct);
	}

	internal async Task ReturnAsrahanScriptoriumAsync(AsrahanScriptoriumBattle b, AsrahanScriptoriumRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = b.Connection;
		if (c.QuestAdventure != b.State || c.Session.SelectedCharacterId != b.Owner.Character || c.Session.AccountId != b.Owner.Account)
		{
			return;
		}
		CharacterRecord player = _characters.Find(b.Owner.Account, b.Owner.Character) ?? throw new InvalidDataException("Missing Scriptorium return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR780ReturnAsrahanScriptoriumAsync = Cn110TownReturnOwnershipR780.Capture(c, b.State, b.Owner.Account, b.Owner.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanScriptoriumAsync))
		{
			return;
		}
		if (!_characters.SaveLocation(b.Owner.Account, b.Owner.Character, new CharacterLocation(town.Town, town.Area, town.X, town.Y, player.TownState)))
		{
			throw new InvalidDataException("Scriptorium return location conflict");
		}
		byte? exitOption = b.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await NavigateTayberrsAsync(c, valueOrDefault, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanScriptoriumAsync))
			{
				return;
			}
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanScriptoriumAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(b.State, b.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAsrahanScriptoriumAsync))
		{
			c.PreviousQuestSettlement = b.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		}
	}

	internal SpecialDungeonQuestProgress[] AsrahanScriptoriumQuestPlan(AsrahanScriptoriumBattle battle, AsrahanScriptoriumRun run, int monster, string key)
	{
		if (_runtime == null)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		CharacterRecord character = _characters.Find(run.Owner.Account, run.Owner.Character) ?? throw new InvalidDataException("Missing Scriptorium quest owner");
		return _runtime.SpecialEventPlan(character, new PvfQuestObjectives.Run(checked((int)battle.State.Profile.Id), battle.State.Profile.Difficulty, run.Encounter.Map), monster, key, run.Encounter.Complete, run.AllFloorsCleared);
	}

	internal SpecialDungeonExperience? AsrahanScriptoriumExperience(AsrahanScriptoriumBattle battle)
	{
		CharacterRecord characterRecord = _characters.Find(battle.Owner.Account, battle.Owner.Character) ?? throw new InvalidDataException("Missing Scriptorium experience owner");
		if (battle.State.Profile.DisableExperience || characterRecord.Level >= 115)
		{
			return null;
		}
		uint num;
		byte level;
		checked
		{
			num = (uint)Math.Min((_ordinaryRewards ?? throw new InvalidDataException("Missing Scriptorium experience table")).Experience(battle.State.Profile.BasisLevel), Math.Max(0L, _rewards.MaximumExperience(115) - characterRecord.Experience));
			if (num == 0)
			{
				return null;
			}
			level = Math.Min((byte)115, _rewards.Level(characterRecord.Experience + num));
		}
		_progression.PrepareExperienceValidation(battle.Connection, characterRecord)(characterRecord with
		{
			Experience = characterRecord.Experience + num,
			Level = level
		});
		return new SpecialDungeonExperience(characterRecord.Experience, characterRecord.Level, num, level);
	}

	internal AssaultBattle PrepareAssault(IReadOnlyList<Cn115PartyDirectory.Member> roster, AssaultRun run, Cn115AssaultPreparation preparation)
	{
		QuestAdventureProfile profile = run.Encounter.Scene.Profile;
		if (roster.Count == 0 || roster.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Assault scene requires owned members");
		}
		GameConnectionState connection = roster[0].Connection;
		int actorStart = run.ActorStart;
		int num = profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		if (run.ActorAttempt != run.Attempt || actorStart > 65535 - num + 1)
		{
			throw new InvalidDataException("Assault actor IDs exhausted");
		}
		connection.NextOrdinaryMonster = actorStart;
		QuestAdventureProfile profile2 = RemapActors(connection, profile, run.Members.Max((AssaultRun.Member m) => m.Character)) ?? throw new InvalidDataException("Assault actor reservation failed");
		AssaultBattle assaultBattle = new AssaultBattle(run.Id.ToString("N"), run.Attempt, profile2, preparation);
		foreach (Cn115PartyDirectory.Member item in roster)
		{
			item.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindAssault(assaultBattle, item, run);
		}
		return assaultBattle;
	}

	internal static void RebindAssault(AssaultBattle battle, Cn115PartyDirectory.Member member, AssaultRun run)
	{
		GameConnectionState c = member.Connection;
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Assault connection changed");
		}
		if (!battle.Roster.Any((AssaultBattle.Participant p) => p.Connection == c && p.Character == member.Character && c.QuestAdventure == p.State))
		{
			battle.Roster.RemoveAll((AssaultBattle.Participant p) => p.Character == member.Character);
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max());
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				Assault = battle,
				PartySeat = member.Seat,
				Room = run.Encounter.Room,
				Layer = run.Encounter.Layer
			};
			battle.Roster.Add(new AssaultBattle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState));
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshAssault(battle, run);
		}
	}

	internal static void RefreshAssault(AssaultBattle battle, AssaultRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("Assault scene generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			for (int j = -1; j < battle.Profile.Rooms[i].Layers.Length; j++)
			{
				byte[][] records = ((j < 0) ? battle.Profile.Rooms[i] : battle.Profile.Rooms[i].Layers[j]).Map.Records;
				if (!battle.Deaths.TryGetValue((i, j), out HashSet<ushort> value))
				{
					HashSet<ushort> hashSet = (battle.Deaths[(i, j)] = new HashSet<ushort>());
					value = hashSet;
				}
				for (int k = 0; k < records.Length; k++)
				{
					if (!run.Encounter.ActorAlive(i, j, k))
					{
						value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[k].AsSpan(6)));
					}
				}
			}
		}
		foreach (AssaultBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			bool clear = (uint)(run.State - 3) <= 1u;
			state.Clear = clear;
			AssaultRun.Member member = run.Members.Single((AssaultRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterAssaultAsync(AssaultBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Assault owner");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1060EnterAssaultAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAssaultAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(p.Connection, character, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAssaultAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAssaultAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAssaultAsync))
		{
			return;
		}
		await SendAssaultRoomAsync(p, full: true, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAssaultAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
			await Send(p.Connection, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterAssaultAsync))
			{
				p.EntrySent = true;
			}
		}
	}

	internal async Task SendAssaultRoomAsync(AssaultBattle.Participant p, bool full, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1060SendAssaultRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendAssaultRoomAsync))
		{
			await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.AssaultPlacement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendAssaultRoomAsync))
			{
				p.RoomSent = true;
				p.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadAssaultAsync(AssaultBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal Task ClearAssaultAsync(AssaultBattle.Participant p, CancellationToken ct)
	{
		return Send(p.Connection, 0, 31, Convert.FromHexString(p.State.Profile.ClearHex), ct);
	}

	internal async Task CardsAssaultAsync(AssaultBattle.Participant p, byte[] cards, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(p.State.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)p.Character));
		await Send(p.Connection, 0, 34, array, ct);
		await Send(p.Connection, 0, 35, cards, ct, compressed: true);
		p.State.Settled = true;
		await NotifyCn110ContentCompletionAsync(p.Connection, p.Account, p.Character, p.State, "assault", ct);
	}

	internal async Task ReturnAssaultAsync(AssaultBattle.Participant p, AssaultRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure != p.State || c.Session.AccountId != p.Account || c.Session.SelectedCharacterId != p.Character)
		{
			return;
		}
		CharacterRecord player = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Assault return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR780ReturnAssaultAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAssaultAsync))
		{
			return;
		}
		byte? exitOption = p.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await NavigateTayberrsAsync(c, valueOrDefault, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAssaultAsync))
			{
				return;
			}
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, p.Character, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAssaultAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnAssaultAsync))
		{
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
		}
	}

	internal uint BlackPurgatoryClearGold(QuestAdventureProfile profile, SpecialDungeonOwner owner, Random random)
	{
		CharacterRecord characterRecord = _characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing BlackPurgatory reward owner");
		if (!profile.DisableCardReward)
		{
			return _ordinaryRewards?.ClearGold(characterRecord.Level, random, profile.Difficulty, profile.Id) ?? 0;
		}
		return 0u;
	}

	internal BlackPurgatoryBattle PrepareBlackPurgatory(Cn115PartyDirectory.Snapshot party, QuestAdventureProfile source, BlackPurgatoryRun run, Cn115BlackPurgatoryPreparation preparation)
	{
		bool flag = party.RunId != run.Id.ToString("N");
		if (!flag)
		{
			BlackPurgatoryRun.RunState state = run.State;
			flag = (state != BlackPurgatoryRun.RunState.Fighting && (uint)(state - 4) > 1u) || 1 == 0;
		}
		if (flag || party.Members.Length == 0 || party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("BlackPurgatory requires its owned roster");
		}
		if (source.Rooms.Any((QuestAdventureRoom r) => r.Layers.Length != 0))
		{
			throw new InvalidDataException("Black Purgatory current scene layer support changed");
		}
		GameConnectionState connection = party.Members.First().Connection;
		long maxBpChar = run.Members.Max((BlackPurgatoryRun.Member m) => m.Character);
		int bpActors = source.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		int num = ResolveActorStart(party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster), maxBpChar, bpActors);
		if (num > 65535 - bpActors + 1)
		{
			throw new InvalidDataException("BlackPurgatory actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile profile = RemapActors(connection, source, maxBpChar) ?? throw new InvalidDataException("Cannot reserve BlackPurgatory actors");
		BlackPurgatoryBattle blackPurgatoryBattle = new BlackPurgatoryBattle(run.Id.ToString("N"), run.Attempt, profile, preparation);
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			member.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindBlackPurgatory(blackPurgatoryBattle, member, run);
		}
		return blackPurgatoryBattle;
	}

	internal static void RebindBlackPurgatory(BlackPurgatoryBattle battle, Cn115PartyDirectory.Member member, BlackPurgatoryRun run)
	{
		GameConnectionState c = member.Connection ?? throw new InvalidDataException("Offline BlackPurgatory member");
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("BlackPurgatory reconnect owner changed");
		}
		if (!battle.Roster.Any((BlackPurgatoryBattle.Participant p) => p.Connection == c && p.Character == member.Character))
		{
			battle.Roster.RemoveAll((BlackPurgatoryBattle.Participant p) => p.Character == member.Character);
			int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => BlackPurgatoryBattle.Cell(r) == run.Encounter.Cell);
			if (num < 0)
			{
				throw new InvalidDataException("BlackPurgatory location is missing");
			}
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max());
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				BlackPurgatory = battle,
				PartySeat = member.Seat,
				Room = num
			};
			battle.Roster.Add(new BlackPurgatoryBattle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState));
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshBlackPurgatory(battle, run);
		}
	}

	internal static void RefreshBlackPurgatory(BlackPurgatoryBattle battle, BlackPurgatoryRun run)
	{
		if (run.Id.ToString("N") != battle.RunId || run.Attempt != battle.Attempt)
		{
			throw new InvalidDataException("BlackPurgatory battle generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			byte[][] records = battle.Profile.Rooms[i].Map.Records;
			if (!battle.Deaths.TryGetValue((i, -1), out HashSet<ushort> value))
			{
				HashSet<ushort> hashSet = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
				value = hashSet;
			}
			for (int j = 0; j < records.Length; j++)
			{
				if (!run.Encounter.ActorAlive(i, -1, j))
				{
					value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[j].AsSpan(6)));
				}
			}
		}
		foreach (BlackPurgatoryBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			bool clear = (uint)(run.State - 4) <= 2u;
			state.Clear = clear;
			BlackPurgatoryRun.Member member = run.Members.Single((BlackPurgatoryRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead && run.State != BlackPurgatoryRun.RunState.Result, member.X, member.Y));
		}
	}

	internal async Task EnterBlackPurgatoryAsync(BlackPurgatoryBattle.Participant p, BlackPurgatoryRun run, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing BlackPurgatory character");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await p.State.BlackPurgatory.Preparation.Fields(p.Connection, run, ct);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await SendBlackPurgatoryRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendBlackPurgatoryRoomAsync(BlackPurgatoryBattle.Participant p, bool full, CancellationToken ct)
	{
		await InstallRoom(p.Connection, p.State, ct, 0, null, full, p.State.BlackPurgatoryPlacement);
		p.RoomSent = true;
	}

	internal async Task LoadBlackPurgatoryAsync(BlackPurgatoryBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal async Task MoveBlackPurgatoryAsync(BlackPurgatoryBattle battle, int room, byte? direction, byte[] placement, CancellationToken ct)
	{
		foreach (BlackPurgatoryBattle.Participant member in battle.Members)
		{
			member.State.Room = room;
			member.State.EntryDirection = direction;
			member.State.BlackPurgatoryPlacement = placement.ToArray();
			member.State.Loaded = false;
			member.RoomSent = false;
		}
		foreach (BlackPurgatoryBattle.Participant p in battle.Members)
		{
			try
			{
				await SendBlackPurgatoryRoomAsync(p, full: false, ct);
			}
			catch (IOException ex)
			{
				_log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed move retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyRoomMoveIsolationR65.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				_log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed move retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
	}

	internal Task ReturnBlackPurgatoryAsync(BlackPurgatoryBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		return ReturnPartyMovieScene(p.Connection, p.State, p.Account, p.Character, p.Delivery, p.State.BlackPurgatory.Preparation.WaitingArea(p.State.Profile.Id), acknowledge, ct);
	}

	private async Task<bool> OpenBoostUpTrainingAsync(GameConnectionState c, CharacterRecord character, byte[] request, CancellationToken ct)
	{
		if (request.Length != 8 || ((ReadOnlySpan<byte>)request.AsSpan(4)).IndexOfAnyExcept((byte)0) >= 0)
		{
			return false;
		}
		uint dungeon = BinaryPrimitives.ReadUInt32LittleEndian(request);
		QuestAdventureProfile profile = OrdinaryProfiles.FirstOrDefault((QuestAdventureProfile p) => p.Id == dungeon && p.IsBoostUpTraining);
		if ((object)profile == null)
		{
			return false;
		}
		if ((Training?.ManagesBattle(dungeon) ?? false) && (!Training.Owns(c, character) || !Training.CanEnterBattle(character, dungeon)))
		{
			return true;
		}
		if (character.Level < profile.MinimumLevel || c.QuestAdventure != null || c.QuestDungeonMenu)
		{
			return true;
		}
		c.QuestDungeonMenu = true;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		if (Training != null)
		{
			await Training.EnsureSupportApcAsync(c, character, ct);
		}
		await EnterDungeonGateAsync(c, character, ct, null, suppressAiCompanions: true);
		await Send(c, 0, 27, Convert.FromHexString(profile.SelectionHex), ct);
		await SendDungeonUserStateAsync(c, character.Id, ct);
		return true;
	}

	internal static QuestAdventureProfile PrepareBoostUpActors(QuestAdventureProfile profile, byte characterLevel)
	{
		if (!profile.IsBoostUpTraining)
		{
			return profile;
		}
		return profile with
		{
			Rooms = profile.Rooms.Select(Project).ToArray()
		};
		QuestAdventureRoom Project(QuestAdventureRoom room)
		{
			StartMapCn115.Body map = room.Map;
			byte[][] records = map.Records.Select((byte[] source) =>
			{
				byte[] array = source.ToArray();
				if (array[13] == 5)
				{
					array[12] = characterLevel;
				}
				return array;
			}).ToArray();
			return room with
			{
				BodyHex = Convert.ToHexString(StartMapCn115.Build(map with
				{
					Records = records
				}, room.Compressed)),
				Layers = room.Layers.Select(Project).ToArray()
			};
		}
	}

	private async Task<bool> AcknowledgeBoostUpCallbackAsync(GameConnectionState c, QuestAdventureState run, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length == ((op == 2293) ? 13 : 29) && run.Loaded && !run.Clear && !run.Settled)
		{
			await Send(c, 1, op, (op == 2293) ? new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 } : new byte[16]
			{
				1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
				0, 0, 0, 0, 0, 0
			}, ct);
		}
		return true;
	}

	private async Task<bool> CompleteBoostUpTrainingAsync(GameConnectionState c, CharacterRecord character, QuestAdventureState run, CancellationToken ct)
	{
		bool flag = Training?.ManagesBattle(run.Profile.Id) ?? false;
		if (flag)
		{
			flag = !(await Training.FinishBattleAsync(c, character, run, ct));
		}
		if (flag)
		{
			return true;
		}
		byte[] array = Convert.FromHexString(run.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)character.Id));
		run.Settled = true;
		SaveDurablePaidRecoveryR159(run);
		SaveDurableOrdinarySoloR302(run);
		SaveDurableStorySoloR319(run);
		SaveTournamentR254(run);
		SaveBoostUpR246(run);
		SaveDurableTunerR167(run);
		SaveDurableOrdinaryPartyR175(run);
		run.ClearGold = 0u;
		await NotifyCn110ContentCompletionAsync(c, character.AccountId, character.Id, run, "boost-up-training", ct);
		await Send(c, 0, 34, array, ct);
		await c.Sink.SendAsync(_progression.BuildExperienceFrame(c, character), "CN115 unchanged simulation training experience", ct);
		await Send(c, 0, 35, DungeonRewardsCn115.Common(Convert.FromHexString(run.Profile.RewardsHex), 0u, 0u, 0u), ct, compressed: true);
		return true;
	}

	internal CastleBattle PrepareCastle(Cn115PartyDirectory.Snapshot party, QuestAdventureProfile source, CastleRun run)
	{
		bool flag = party.RunId != run.Id.ToString("N");
		if (!flag)
		{
			CastleRun.RunState state = run.State;
			flag = (state != CastleRun.RunState.Fighting && (uint)(state - 3) > 1u) || 1 == 0;
		}
		if (flag || party.Members.Length == 0 || party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Castle requires its owned roster");
		}
		GameConnectionState connection = party.Members.First().Connection;
		long maxCastleChar = run.Members.Max((CastleRun.Member m) => m.Character);
		int castleActors = source.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		int num = ResolveActorStart(party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster), maxCastleChar, castleActors);
		if (num > 65535 - castleActors + 1)
		{
			throw new InvalidDataException("Castle actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile profile = RemapActors(connection, source, maxCastleChar) ?? throw new InvalidDataException("Cannot reserve castle actors");
		CastleBattle castleBattle = new CastleBattle(run.Id.ToString("N"), run.Attempt, profile);
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			member.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindCastle(castleBattle, member, run);
		}
		return castleBattle;
	}

	internal static void RebindCastle(CastleBattle battle, Cn115PartyDirectory.Member member, CastleRun run)
	{
		GameConnectionState c = member.Connection ?? throw new InvalidDataException("Offline castle member");
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Castle reconnect owner changed");
		}
		if (!battle.Roster.Any((CastleBattle.Participant p) => p.Connection == c && p.Character == member.Character))
		{
			battle.Roster.RemoveAll((CastleBattle.Participant p) => p.Character == member.Character);
			int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => CastleBattle.Cell(r) == run.Position);
			if (num < 0)
			{
				throw new InvalidDataException("Castle location is missing");
			}
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max());
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				Castle = battle,
				PartySeat = member.Seat,
				Room = num
			};
			battle.Roster.Add(new CastleBattle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState));
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshCastle(battle, run);
		}
	}

	internal static void RefreshCastle(CastleBattle battle, CastleRun run)
	{
		if (run.Id.ToString("N") != battle.RunId || run.Attempt != battle.Attempt)
		{
			throw new InvalidDataException("Castle battle generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			QuestAdventureRoom questAdventureRoom = battle.Profile.Rooms[i];
			byte[][] records = questAdventureRoom.Map.Records;
			if (!battle.Deaths.TryGetValue((i, -1), out HashSet<ushort> value))
			{
				HashSet<ushort> hashSet = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
				value = hashSet;
			}
			for (int j = 0; j < records.Length; j++)
			{
				if (!run.ActorAlive(CastleBattle.Cell(questAdventureRoom), j))
				{
					value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[j].AsSpan(6)));
				}
			}
		}
		foreach (CastleBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			Cn110AdvancedResultReplayR136.RestoreCurrentDeaths(state, battle.Deaths);
			QuestAdventureState questAdventureState = state;
			if (questAdventureState.AdvancedResult == null)
			{
				Cn110AdvancedResult cn110AdvancedResult = (questAdventureState.AdvancedResult = new Cn110AdvancedResult());
			}
			bool flag = !p.EntrySent;
			if (flag)
			{
				CastleRun.RunState state2 = run.State;
				bool flag2 = (uint)(state2 - 3) <= 1u;
				flag = flag2;
			}
			if (flag)
			{
				PvfCastleCatalog.Cell cell = CastleBattle.Cell(state.CurrentRoom);
				state.AdvancedResult.RestoreActors(state.CurrentRoom.Map.Records, from d in run.GroundDrops
					where d.Character == p.Character && d.Cell == cell && !d.PickedSlot.HasValue
					select d.MonsterSlot);
			}
			bool clear = (uint)(run.State - 3) <= 2u;
			state.Clear = clear;
			CastleRun.Member member = run.Members.Single((CastleRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead && run.State != CastleRun.RunState.Result, member.X, member.Y));
		}
	}

	internal async Task EnterCastleAsync(CastleBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing castle character");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1060EnterCastleAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterCastleAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(p.Connection, character, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterCastleAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterCastleAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterCastleAsync))
		{
			return;
		}
		await SendCastleRoomAsync(p, full: true, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterCastleAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
			await Send(p.Connection, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1060EnterCastleAsync))
			{
				p.EntrySent = true;
			}
		}
	}

	internal async Task SendCastleRoomAsync(CastleBattle.Participant p, bool full, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1060SendCastleRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendCastleRoomAsync))
		{
			if (full)
			{
				p.State.AdvancedResult?.StartFullRoom();
			}
			await InstallRoom(p.Connection, p.State, ct, 0, null, full, p.State.CastlePlacement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1060SendCastleRoomAsync))
			{
				p.RoomSent = true;
			}
		}
	}

	internal async Task LoadCastleAsync(CastleBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal async Task MoveCastleAsync(CastleBattle battle, int room, byte? direction, byte[] placement, CancellationToken ct)
	{
		foreach (CastleBattle.Participant member in battle.Members)
		{
			member.State.Room = room;
			member.State.EntryDirection = direction;
			member.State.CastlePlacement = placement.ToArray();
			member.State.Loaded = false;
			member.RoomSent = false;
		}
		foreach (CastleBattle.Participant p in battle.Members)
		{
			try
			{
				await SendCastleRoomAsync(p, full: false, ct);
			}
			catch (IOException ex)
			{
				_log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed move retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyRoomMoveIsolationR65.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				_log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed move retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
	}

	internal async Task ReturnCastleAsync(CastleBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		if (p.Connection.QuestAdventure != p.State || p.Connection.Session.AccountId != p.Account || p.Connection.Session.SelectedCharacterId != p.Character)
		{
			return;
		}
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing castle return owner");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease returnOwnerR1040ReturnCastleAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnCastleAsync))
		{
			return;
		}
		await NotifyCn110ContentCompletionAsync(p.Connection, p.Account, p.Character, p.State, "destroyed-castle", ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnCastleAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnCastleAsync))
		{
			return;
		}
		if (acknowledge)
		{
			await Send(p.Connection, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnCastleAsync))
			{
				return;
			}
		}
		await Cn115TownQuestRefresh.SendAsync(p.Connection, p.Character, character.TownState, _options, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnCastleAsync))
		{
			p.Connection.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(p.Connection);
			p.Connection.QuestDungeonMenu = false;
			p.Connection.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(p.Connection, p.Character, ct);
		}
	}

	internal async Task PresentCastleCardsAsync(GameConnectionState c, QuestAdventureProfile profile, byte[] cards, CancellationToken ct)
	{
		byte[] result = Convert.FromHexString(profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(9), checked((ushort)c.Session.SelectedCharacterId.Value));
		await Send(c, 0, 31, Convert.FromHexString(profile.ClearHex), ct);
		await Send(c, 0, 34, result, ct);
		await Send(c, 0, 35, cards, ct, compressed: true);
	}

	internal async Task AcknowledgeCastleCardAsync(GameConnectionState c, ushort opcode, CancellationToken ct)
	{
		ushort op = opcode;
		await Send(c, 1, op, Convert.FromHexString(opcode switch
		{
			69 => _options.SettlementReadyHex, 
			70 => _options.SettlementLayoutHex, 
			71 => _options.SettlementFreeSelectionHex, 
			_ => throw new InvalidDataException("Unsupported castle card acknowledgement"), 
		}), ct);
		if (opcode == 70)
		{
			await SendSettlementCardsClosed261Async(c, c.QuestAdventure?.Profile.Id ?? 0, ct);
		}
	}

	public Cn115QuestAdventure(SqliteCharacterStore characters, Cn115Progression progression, PvfQuestRewards rewards, Cn115BootstrapOptions options, IProtocolLog log, string profilePath, Cn115QuestRuntime? runtime = null, string? ordinaryProfilePath = null, PvfOrdinaryRewards? ordinaryRewards = null, Cn115Inventory? inventory = null, PvfTownCatalog? towns = null, string? questProfilePath = null, PvfAbyssRewards? abyssRewards = null, PvfAdventureCatalog? liveCatalog = null, Cn115WeiyangRuntime? weiyang = null, PvfSkinCatalog? skins = null)
	{
		_characters = characters;
		_progression = progression;
		_rewards = rewards;
		_options = options;
		_log = log;
		_ordinaryRewards = ordinaryRewards;
		_inventory = inventory;
		_towns = towns;
		_teleportSkin = skins?.Teleport ?? 0;
		_abyssRewards = abyssRewards;
		_weiyang = weiyang;
		if (weiyang != null && (inventory == null || ordinaryRewards == null))
		{
			throw new InvalidDataException("Weiyang requires persistent inventory and character reward infrastructure");
		}
		if (abyssRewards != null && (inventory == null || ordinaryRewards == null || Convert.FromHexString(options.AbyssPartyStateHex).Length != 69 || Convert.FromHexString(options.AbyssCounterStateHex).Length != 20))
		{
			throw new InvalidDataException("Abyss requires inventory, reward infrastructure and valid display shapes");
		}
		if (ordinaryRewards != null && inventory == null)
		{
			throw new InvalidDataException("Ordinary rewards require persistent inventory");
		}
		if (ordinaryRewards != null && (Convert.FromHexString(options.OrdinaryItemPickupTrailerHex).Length != 5 || Convert.FromHexString(options.OrdinaryGoldPickupTrailerHex).Length != 5))
		{
			throw new InvalidDataException("Invalid pickup trailers");
		}
		object obj = runtime;
		if (obj == null)
		{
			PvfQuestChain chain = progression.Chain;
			obj = ((chain != null) ? new Cn115QuestRuntime(characters, chain, null) : null);
		}
		_runtime = (Cn115QuestRuntime)obj;
		string[] array = new string[2] { options.SettlementNextHex, options.SettlementNoticeHex };
		foreach (string text in array)
		{
			if (text.Length != 0 && Convert.FromHexString(text).Length != 16)
			{
				throw new InvalidDataException("Invalid settlement navigation response");
			}
		}
		if (Convert.FromHexString(options.SettlementReadyHex).Length != 8 || Convert.FromHexString(options.SettlementLayoutHex).Length != 32 || Convert.FromHexString(options.SettlementFreeSelectionHex).Length != 40 || Convert.FromHexString(options.SettlementExitHex).Length != 16)
		{
			throw new InvalidDataException("Invalid captured settlement responses");
		}
		byte supportedTownMaximumLevel = options.SupportedTownMaximumLevel;
		if (supportedTownMaximumLevel < 9 || supportedTownMaximumLevel > 115 || false || options.QuestNpcInteractionDistance <= 0 || options.QuestNpcInteractionDistance > 450)
		{
			throw new InvalidDataException("Quest adventure requires the captured early-level restore range and bounded NPC tolerance");
		}
		JsonSerializerOptions options2 = new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		};
		QuestAdventureProfile[] array2 = (((object)liveCatalog != null) ? Array.Empty<QuestAdventureProfile>() : (JsonSerializer.Deserialize<QuestAdventureProfile[]>(File.ReadAllText(profilePath), options2) ?? throw new InvalidDataException("Missing adventure profiles")));
		QuestAdventureProfile[] array3 = liveCatalog?.Quests ?? ((questProfilePath == null) ? Array.Empty<QuestAdventureProfile>() : (JsonSerializer.Deserialize<QuestAdventureProfile[]>(File.ReadAllText(questProfilePath), options2) ?? throw new InvalidDataException("Missing generated quest profiles")));
		QuestAdventureProfile[] array4 = array2;
		QuestAdventureProfile[] array5 = array3;
		int num = 0;
		QuestAdventureProfile[] array6 = new QuestAdventureProfile[array4.Length + array5.Length];
		ReadOnlySpan<QuestAdventureProfile> readOnlySpan = new ReadOnlySpan<QuestAdventureProfile>(array4);
		readOnlySpan.CopyTo(new Span<QuestAdventureProfile>(array6).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		ReadOnlySpan<QuestAdventureProfile> readOnlySpan2 = new ReadOnlySpan<QuestAdventureProfile>(array5);
		readOnlySpan2.CopyTo(new Span<QuestAdventureProfile>(array6).Slice(num, readOnlySpan2.Length));
		num += readOnlySpan2.Length;
		Profiles = new _003C_003Ez__ReadOnlyArray<QuestAdventureProfile>(array6);
		OrdinaryProfiles = liveCatalog?.Ordinary ?? ((ordinaryProfilePath == null) ? Array.Empty<QuestAdventureProfile>() : (JsonSerializer.Deserialize<QuestAdventureProfile[]>(File.ReadAllText(ordinaryProfilePath), new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? throw new InvalidDataException("Missing ordinary profiles")));
		foreach (QuestAdventureProfile ordinaryProfile in OrdinaryProfiles)
		{
			if (ordinaryRewards != null && (ordinaryProfile.BasisLevel == 0 || options.SupportedTownMaximumLevel != 115))
			{
				throw new InvalidDataException("Reward-enabled ordinary profiles require PVF basis levels and level115 restore");
			}
			if (ordinaryProfile.Ordinary && ordinaryProfile.Rooms.Length != 0 && ordinaryProfile.MinimumLevel != 0 && ordinaryProfile.Experience == 0)
			{
				Cn115DungeonEntry? cn115DungeonEntry = Cn115DungeonEntry.Parse(Convert.FromHexString(ordinaryProfile.RequestHex), allowLegacyHell: false, ordinaryProfile.IsTrainingRoom);
				Cn115DungeonEntry cn115DungeonEntry2 = new Cn115DungeonEntry(ordinaryProfile.Id, 0, ordinaryProfile.Difficulty, 0);
				if (cn115DungeonEntry.HasValue && !(cn115DungeonEntry.GetValueOrDefault() != cn115DungeonEntry2) && ordinaryProfile.EntryDifficulties.Contains(ordinaryProfile.Difficulty) && Convert.FromHexString(ordinaryProfile.InfoHex).Length == 64 && Convert.FromHexString(ordinaryProfile.ResultHex).Length == 40 && Convert.FromHexString(ordinaryProfile.RewardsHex).Length == 373)
				{
					(byte, byte)[] array7 = ordinaryProfile.Rooms.Select((QuestAdventureRoom r) => (r.Map.Prefix[0], r.Map.Prefix[1])).ToArray();
					if (array7.Distinct().Count() != array7.Length || ordinaryProfile.Rooms.Any((QuestAdventureRoom r) =>
					{
						int doors = r.Doors;
						return doors < 0 || doors > 15 || Convert.FromHexString(r.StatusHex).Length != 16;
					}) || (from r in ordinaryProfile.Rooms.SelectMany((QuestAdventureRoom r) => r.Map.Records)
						select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).Distinct().Count() != ordinaryProfile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length))
					{
						throw new InvalidDataException("Invalid ordinary room graph/actor identities");
					}
					ValidateLiveReturnVisits(ordinaryProfile);
					ValidateBossEntrance(ordinaryProfile);
					continue;
				}
			}
			throw new InvalidDataException($"Invalid ordinary candidate profile dungeon={ordinaryProfile.Id}, " +
				$"ordinary={ordinaryProfile.Ordinary}, rooms={ordinaryProfile.Rooms.Length}, level={ordinaryProfile.MinimumLevel}, " +
				$"difficulty={ordinaryProfile.Difficulty}, allowed={ordinaryProfile.EntryDifficulties.Contains(ordinaryProfile.Difficulty)}");
		}
		if (OrdinaryProfiles.Any((QuestAdventureProfile p) => (object)p.BossEntrance != null) && Convert.FromHexString(options.DungeonGateCompletionOpaqueHex).Length != 5)
		{
			throw new InvalidDataException("Invalid gate completion opaque shape");
		}
		if ((from p in OrdinaryProfiles
			group p by (Id: p.Id, Convert.FromHexString(p.InfoHex)[7])).Any((IGrouping<(uint Id, byte), QuestAdventureProfile> g) => g.Count() != 1))
		{
			throw new InvalidDataException("Duplicate ordinary dungeon maze profiles");
		}
		if ((object)liveCatalog == null && !array2.Select((QuestAdventureProfile p) => p.Id).Order().SequenceEqual(new uint[3] { 3u, 5u, 6u }))
		{
			throw new InvalidDataException("Expected captured quest dungeons");
		}
		array6 = array2;
		QuestAdventureProfile[] array8 = array6;
		foreach (QuestAdventureProfile questAdventureProfile in array8)
		{
			if (progression.Chain?.DungeonMap(questAdventureProfile.Quest, questAdventureProfile.Id) != questAdventureProfile.Rooms.LastOrDefault()?.Map.MapId)
			{
				throw new InvalidDataException("Captured dungeon objective disagrees with PVF");
			}
			if (questAdventureProfile.Rooms.Length != 5 || questAdventureProfile.Experience == 0 || Convert.FromHexString(questAdventureProfile.InfoHex).Length != 64 || Convert.FromHexString(questAdventureProfile.SelectionHex).Length != 56 || Convert.FromHexString(questAdventureProfile.RequestHex).Length != 32 || Convert.FromHexString(questAdventureProfile.ResultHex).Length != 40 || Convert.FromHexString(questAdventureProfile.RewardsHex).Length != 373 || new string[3] { questAdventureProfile.LoadingAckHex, questAdventureProfile.LoadingResultHex, questAdventureProfile.ClearHex }.Any((string s) => Convert.FromHexString(s).Length != 16))
			{
				throw new InvalidDataException("Invalid adventure profile boundaries");
			}
			for (int num2 = 0; num2 < questAdventureProfile.Rooms.Length; num2++)
			{
				QuestAdventureRoom questAdventureRoom = questAdventureProfile.Rooms[num2];
				StartMapCn115.Body map = questAdventureRoom.Map;
				HashSet<ushort> ids = map.Records.Select((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).ToHashSet();
				if (ids.Count != map.Records.Length || questAdventureRoom.NonBlockingEntities.Any((ushort id) => !ids.Contains(id)) || Convert.FromHexString(questAdventureRoom.StatusHex).Length != 16)
				{
					throw new InvalidDataException("Invalid adventure room entities");
				}
				if (num2 > 0 && Math.Abs(map.Prefix[0] - questAdventureProfile.Rooms[num2 - 1].Map.Prefix[0]) + Math.Abs(map.Prefix[1] - questAdventureProfile.Rooms[num2 - 1].Map.Prefix[1]) != 1)
				{
					throw new InvalidDataException("Nonadjacent captured route");
				}
			}
		}
		array6 = array3;
		num = 0;
		while (num < array6.Length)
		{
			QuestAdventureProfile questAdventureProfile2 = array6[num];
			if (!questAdventureProfile2.Ordinary && questAdventureProfile2.Graph && questAdventureProfile2.Rooms.Length != 0 && questAdventureProfile2.Experience == 0)
			{
				Cn115DungeonEntry? cn115DungeonEntry3 = Cn115DungeonEntry.Parse(Convert.FromHexString(questAdventureProfile2.RequestHex));
				Cn115DungeonEntry cn115DungeonEntry4 = new Cn115DungeonEntry(questAdventureProfile2.Id, questAdventureProfile2.Quest, questAdventureProfile2.Difficulty, 0);
				if (cn115DungeonEntry3.HasValue && !(cn115DungeonEntry3.GetValueOrDefault() != cn115DungeonEntry4) && questAdventureProfile2.EntryDifficulties.Contains(questAdventureProfile2.Difficulty))
				{
					PvfQuestChain chain2 = progression.Chain;
					if (chain2 != null && chain2.MatchesAdventure(questAdventureProfile2.Quest, questAdventureProfile2.Id, (questAdventureProfile2.ObjectiveMap == 0) ? questAdventureProfile2.Rooms.Last().Map.MapId : questAdventureProfile2.ObjectiveMap, questAdventureProfile2.CinematicScene, questAdventureProfile2.HuntMonster) && Convert.FromHexString(questAdventureProfile2.InfoHex).Length == 64 && Convert.FromHexString(questAdventureProfile2.ResultHex).Length == 40 && Convert.FromHexString(questAdventureProfile2.RewardsHex).Length == 373)
					{
						(byte, byte)[] array9 = questAdventureProfile2.Rooms.Select((QuestAdventureRoom r) => (r.Map.Prefix[0], r.Map.Prefix[1])).ToArray();
						if (array9.Distinct().Count() != array9.Length || questAdventureProfile2.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom r) =>
						{
							int doors = r.Doors;
							return doors < 0 || doors > 15 || false || Convert.FromHexString(r.StatusHex).Length != 16 || r.NonBlockingEntities.Any((ushort id) => !r.Map.Records.Any((byte[] record) => BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6)) == id)) || r.ClearSignalEntities.Distinct().Count() != r.ClearSignalEntities.Length || r.ClearSignalEntities.Any((ushort id) => !r.NonBlockingEntities.Contains(id) || !r.Map.Records.Any((byte[] record) => BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6)) == id));
						}) || (from r in questAdventureProfile2.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records)
							select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).Distinct().Count() != questAdventureProfile2.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length))
						{
							throw new InvalidDataException("Invalid generated quest room graph");
						}
						ValidateLayers(questAdventureProfile2);
						num++;
						continue;
					}
				}
			}
			throw new InvalidDataException("Invalid generated quest profile");
		}
		if ((from p in Profiles
			group p by (Id: p.Id, Quest: p.Quest)).Any((IGrouping<(uint Id, ushort Quest), QuestAdventureProfile> group) => group.Count() != 1))
		{
			throw new InvalidDataException("Ambiguous quest dungeon profiles");
		}
	}

	private static void RestoreTownPlacement(GameConnectionState c, CharacterRecord character)
	{
		if (!c.QuestTownId.HasValue)
		{
			c.QuestTownId = character.TownId;
			c.QuestTownArea = character.AreaId;
			c.QuestTownX = character.X;
			c.QuestTownY = character.Y;
		}
	}

	internal async Task RefuseEntryAsync(GameConnectionState c, string reason, CancellationToken ct, ushort error = 4)
	{
		await Send(c, 1, 16, Cn115DungeonEntry.Failure(error), ct);
		_log.Write(ProtocolLogLevel.Warn, "QUEST", reason + "; S16 failure, selection retained", c.ConnectionId);
	}

	private async Task EnterSpecialGateAsync(GameConnectionState c, CharacterRecord player, bool fromMenu, byte[] gate, CancellationToken ct)
	{
		if (!fromMenu)
		{
			await EnterDungeonGateAsync(c, player, ct);
			gate[0] = 1;
			gate[1] = 0;
			await Send(c, 0, 27, gate, ct);
		}
	}

	private async Task EnterDungeonGateAsync(GameConnectionState c, CharacterRecord character, CancellationToken ct, string? noticeHex = null, bool suppressAiCompanions = false)
	{
		if ((AiCompanions != null) & suppressAiCompanions)
		{
			AiCompanions.RecordSuppressedDungeonEntry(c, character);
		}
		await SuspendCompanionTownPartyBeforeDungeonAsync(c, ct);
		RestoreTownPlacement(c, character);
		byte[] array = Convert.FromHexString(_options.DungeonGateAreaHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array, checked((ushort)character.Id));
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), c.QuestTownId.Value);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(10), c.QuestTownX);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(12), c.QuestTownY);
		array[14] = character.TownState;
		await Send(c, 0, 23, array, ct);
		await Send(c, 0, 26, Convert.FromHexString(noticeHex ?? _options.DungeonGateNoticeHex), ct);
	}

	private bool CanEnterCinematic(QuestAdventureProfile profile, GameConnectionState c, CharacterRecord character)
	{
		PvfQuestChain chain = _progression.Chain;
		if (chain != null && profile.CinematicScene > 0)
		{
			PvfQuestObjectives.DungeonEntrance dungeonEntrance = PvfQuestObjectives.Arrival(chain.Objective(profile.Quest));
			if ((object)dungeonEntrance != null && dungeonEntrance.Dungeon == profile.Id)
			{
				uint num = c.QuestTownId ?? character.TownId;
				uint num2 = (c.QuestTownId.HasValue ? c.QuestTownArea : character.AreaId);
				if (num != dungeonEntrance.Town || num2 != dungeonEntrance.Area)
				{
					return false;
				}
				IReadOnlyList<QuestRecord> readOnlyList = _characters.ActiveQuests(character.AccountId, character.Id);
				if (readOnlyList.Any((QuestRecord q) => q.Id == profile.Quest && q.Remaining != 0))
				{
					return chain.CanAccept(character, profile.Quest, _characters.CompletedQuests(character.AccountId, character.Id), readOnlyList);
				}
				return false;
			}
		}
		return false;
	}

	private async Task SendDungeonUserStateAsync(GameConnectionState c, long id, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)id));
		await Send(c, 0, 3, array, ct);
		if (_inventory == null || (_inventory.GuildCombatBonus == null && _inventory.DungeonCombatBonus == null))
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (accountId.HasValue)
		{
			long valueOrDefault = accountId.GetValueOrDefault();
			CharacterRecord characterRecord = _characters.Find(valueOrDefault, id);
			if ((object)characterRecord != null)
			{
				await _inventory.SyncGuildCombatBonusIfChangedAsync(c, characterRecord, ct);
			}
		}
	}

	internal async Task SuspendCompanionTownPartyBeforeDungeonAsync(GameConnectionState c, CancellationToken ct)
	{
		if (c.CompanionTownPartySuspended || OrdinaryPartiesR175 == null)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
		{
			Cn115PartyDirectory.Snapshot party = OrdinaryPartiesR175.Find(c);
			if (Cn115PartyDirectory.IsCompanionOnlyParty(party))
			{
				byte[] array = new byte[16];
				PartyCn115.EncodeDisband(party.Id, party.Server, party.Channel).CopyTo(array, 0);
				await c.Sink.SendAsync(GamePacketCn115.Seal(0, 9, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 9, array, encrypt: true)), "CN115 suspend town companion party N9", ct);
				c.CompanionTownPartySuspended = true;
				_log.Write(ProtocolLogLevel.Info, "AI-PARTY", $"Suspended town companion party HUD party={party.Id} before gate/N28 for solo/scenario unlock & mode=2 activation", c.ConnectionId);
			}
		}
	}

	private async Task RunColdStartTagDonePulseAsync(GameConnectionState c, LogicalSession.IdentityStamp owner, QuestAdventureState targetRun, TimeSpan delay)
	{
		_ = 2;
		try
		{
			await Task.Delay(delay, c.Disconnected).ConfigureAwait(continueOnCapturedContext: false);
			bool locked = false;
			if (OperationGate != null)
			{
				await OperationGate.WaitAsync(c.Disconnected).ConfigureAwait(continueOnCapturedContext: false);
				locked = true;
			}
			try
			{
				if (!c.Disconnected.IsCancellationRequested && !c.StreamBroken && c.Session.Owns(owner) && c.QuestAdventure == targetRun && targetRun.Loaded && !targetRun.Clear && !targetRun.Settled && !targetRun.TownVisitorSelectionSent && c.AiCompanionDungeonSelectionArmed && AiCompanions != null)
				{
					await AiCompanions.SendColdStartTagDonePulseAsync(c, $"dungeon={targetRun.Profile.Id} room={targetRun.Room}", c.Disconnected).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			finally
			{
				if (locked)
				{
					OperationGate.Release();
				}
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException || ex is IOException || ex is ObjectDisposedException)
		{
		}
		catch (Exception ex2)
		{
			_log.Write(ProtocolLogLevel.Warn, "AI-PARTY", "Cold-start post-N30 N1879 pulse failed: " + ex2.Message, c.ConnectionId);
		}
	}

	private Task DispatchColdStartTagDonePulseAsync(GameConnectionState c, QuestAdventureState loadedRun, CancellationToken ct)
	{
		if (loadedRun.TownVisitorSelectionSent) return Task.CompletedTask;
		if (AiCompanions == null || !c.AiCompanionDungeonSelectionArmed || !loadedRun.AiCompanionsSynced || loadedRun.Clear || loadedRun.Settled || IsMonsterlessMichaelaLobby(c, loadedRun) || loadedRun.Profile.IsBoostUpTraining || loadedRun.Profile.IsTrainingRoom)
		{
			return Task.CompletedTask;
		}
		if (AiCompanionColdStartTagDoneDelay <= TimeSpan.Zero)
		{
			return AiCompanions.SendColdStartTagDonePulseAsync(c, $"dungeon={loadedRun.Profile.Id} room={loadedRun.Room}", ct);
		}
		LogicalSession.IdentityStamp owner = c.Session.ReadIdentity();
		RunColdStartTagDonePulseAsync(c, owner, loadedRun, AiCompanionColdStartTagDoneDelay);
		return Task.CompletedTask;
	}

	private async Task TrySyncAiCompanionsForActiveDungeonAsync(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		if (AiCompanions == null || run.AiCompanionsSynced)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		if (run.Profile.IsBoostUpTraining || run.Profile.IsTrainingRoom)
		{
			run.AiCompanionsSynced = true;
			await AiCompanions.ClearDungeonSelectionIfArmedAsync(c, "AI-PARTY-PRACTICE-CLEAR", ct);
			return;
		}
		CharacterRecord leader = _characters.Find(valueOrDefault, valueOrDefault2);
		if (leader == null)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot party = OrdinaryPartiesR175?.Find(c);
		(long AccountId, long CharacterId)[] sharedPartyMembers = ResolveSharedHumanPartyMembersForAi(c, run, party);
		int val = Math.Max(0, Cn115PartyDirectory.HumanMemberCount(party) - 1);
		int val2 = Cn115AiCompanionService.CountOtherHumansInRun(run);
		SubjugationSeat[] array = run.Subjugation?.EntryRoster;
		int otherHumans = Math.Max(val, Math.Max(val2, Math.Max((array != null && array.Length > 1) ? (run.Subjugation.EntryRoster.Length - 1) : 0, Math.Max(Raids?.CountOtherHumansInMichaelaCombat(c, run) ?? 0, Math.Max(0, sharedPartyMembers.Length - 1)))));
		if (run.RestoreAiRoster)
		{
			bool flag = await AiCompanions.SyncFrozenRunIfPresentAsync(c, leader, run, otherHumans, ct);
			if (run.AiCompanionsSynced)
			{
				if (!flag)
				{
					await AiCompanions.ClearDungeonSelectionIfArmedAsync(c, "AI-PARTY-EMPTY-CLEAR", ct);
				}
				return;
			}
		}
		run.AiCompanionsSynced = true;
		if (IsMonsterlessMichaelaLobby(c, run))
		{
			AiCompanions.RecordSuppressedDungeonEntry(c, leader);
			c.AiCompanionDungeonSelectionArmed = false;
			int[] array2 = new int[3];
			Array.Fill(array2, -1);
			await Cn115EliteCompanionWire.SendSync522Async(c, EliteCompanionWireCn115.BuildSelection522(2, array2), "AI-PARTY-CAMP-CLEAR", _log, ct);
		}
		else if (!(await AiCompanions.SyncForDungeonEntryAsync(c, leader, run.Profile.IsBoostUpTraining, otherHumans, ct, run.RunId, sharedPartyMembers)))
		{
			await AiCompanions.ClearDungeonSelectionIfArmedAsync(c, "AI-PARTY-EMPTY-CLEAR", ct);
		}
	}

	private (long AccountId, long CharacterId)[] ResolveSharedHumanPartyMembersForAi(
		GameConnectionState c,
		QuestAdventureState run,
		Cn115PartyDirectory.Snapshot? ordinaryParty)
	{
		if (run.OrdinaryPartyR175 is { Members.Count: > 1 } op)
		{
			return op.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.Raid is { Members.Count: > 1 } raid)
		{
			if (raid.IndependentRooms)
			{
				(long Account, long Character)[] roomPeers = raid.Members
					.Where(m => m.State.Profile.Id == run.Profile.Id && m.State.Room == run.Room && m.Connection.QuestAdventure == m.State)
					.OrderBy(m => m.Seat)
					.Select(m => (m.Account, m.Character))
					.ToArray();
				if (roomPeers.Length > 1)
				{
					return roomPeers;
				}
				return Array.Empty<(long, long)>();
			}
			return raid.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.Legion is { Members.Count: > 1 } legion)
		{
			return legion.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.Conquest115 is { Members.Count: > 1 } conquest)
		{
			return conquest.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.SubjugationParty is { Roster.Count: > 1 } subParty)
		{
			return subParty.Roster.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.Subjugation?.EntryRoster is { Length: > 1 } subEntryRoster)
		{
			return subEntryRoster.Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.BorderlineBattle is { Members.Count: > 1 } borderline)
		{
			return borderline.Members.Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.TunerBattle is { Members.Count: > 1 } tuner)
		{
			return tuner.Members.OrderBy(m => m.State.PartySeat).Select(m => (m.Player.AccountId, m.Player.Id)).ToArray();
		}
		if (run.Arbitrator is { Members.Count: > 1 } arb)
		{
			return arb.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.AsrahanLibrary is { Members.Count: > 1 } lib)
		{
			return lib.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.AsrahanPre is { Members.Count: > 1 } pre)
		{
			return pre.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.Assault is { Members.Count: > 1 } assault)
		{
			return assault.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.BlackPurgatory is { Members.Count: > 1 } bp)
		{
			return bp.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.Castle is { Members.Count: > 1 } castle)
		{
			return castle.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.Meister is { Members.Count: > 1 } meister)
		{
			return meister.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.Oculus is { Members.Count: > 1 } oculus)
		{
			return oculus.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.Seon is { Members.Count: > 1 } seon)
		{
			return seon.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.Storm is { Members.Count: > 1 } storm)
		{
			return storm.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.Tayberrs is { Members.Count: > 1 } tay)
		{
			return tay.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (run.TotalWar is { Members.Count: > 1 } tw)
		{
			return tw.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)).ToArray();
		}
		if (Raids?.GetMichaelaCombatPartyMembers(c, run) is { Length: > 1 } michaelaMembers)
		{
			return michaelaMembers;
		}
		if (ordinaryParty != null)
		{
			(long Account, long Character)[] humans = ordinaryParty.Members
				.Where(m => m.Connection != null)
				.OrderBy(m => m.Seat)
				.Select(m => (m.Account, m.Character))
				.ToArray();
			if (humans.Length > 1)
			{
				return humans;
			}
		}
		return Array.Empty<(long, long)>();
	}

	private bool IsMonsterlessMichaelaLobby(GameConnectionState c, QuestAdventureState run)
	{
		if (!string.IsNullOrWhiteSpace(run.MichaelaLobbyId))
		{
			if (run.Clear || run.Profile.Rooms.All((QuestAdventureRoom r) => r.Map.Records.All((byte[] row) => r.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6))))))
			{
				return true;
			}
		}
		if (run.Raid != null && Raids != null && Raids.IsSuppressedRaidCampOrRelay(c, run))
		{
			return true;
		}
		return false;
	}

	private async Task Send(GameConnectionState c, byte category, ushort op, byte[] plain, CancellationToken ct, bool compressed = false)
	{
		if (category == 0 && op == 28)
		{
			await SuspendCompanionTownPartyBeforeDungeonAsync(c, ct);
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null)
			{
				questAdventure.AiCompanionsSynced = false;
				questAdventure.LastN28Body = plain.ToArray();
				QuestAdventureState questAdventureState = questAdventure;
				long? firstN28Timestamp = questAdventureState.FirstN28Timestamp;
				firstN28Timestamp.GetValueOrDefault();
				if (!firstN28Timestamp.HasValue)
				{
					long timestamp = Stopwatch.GetTimestamp();
					questAdventureState.FirstN28Timestamp = timestamp;
				}
			}
			QuestAdventureState questAdventure2 = c.QuestAdventure;
			if (questAdventure2 != null && !questAdventure2.AiCompanionsSynced)
			{
				if (IsMonsterlessMichaelaLobby(c, questAdventure2))
				{
					await TrySyncAiCompanionsForActiveDungeonAsync(c, questAdventure2, ct);
				}
				else if ((questAdventure2.Profile.IsBoostUpTraining || questAdventure2.Profile.IsTrainingRoom) && AiCompanions != null)
				{
					await AiCompanions.ClearDungeonSelectionIfArmedAsync(c, "AI-PARTY-PRACTICE-CLEAR", ct);
				}
			}
		}
		if (category == 0 && op == 36 && Fatigue != null)
		{
			plain = Fatigue.Project(c, plain);
		}
		if (category == 0 && op == 36)
		{
			Cn115PassEvents passes = Passes;
			if (passes != null)
			{
				await passes.ObserveFatigueAsync(c, ct);
			}
		}
		if (compressed)
		{
			using MemoryStream memoryStream = new MemoryStream();
			using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
			{
				zLibStream.Write(plain);
			}
			plain = memoryStream.ToArray();
		}
		int num = op % 14;
		int num2 = (((((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 1 : 0) != 0) ? 16 : 8);
		byte[] array = new byte[(plain.Length + num2 - 1) / num2 * num2];
		plain.CopyTo(array, 0);
		await c.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, array, encrypt: true), compressed), $"CN115 dungeon {category}/{op}", ct);
		if (category == 0 && op == 3)
		{
			QuestAdventureState activeRun = c.QuestAdventure;
			if (activeRun != null && !activeRun.AiCompanionsSynced && activeRun.RoomGeneration > 0)
			{
				await TrySyncAiCompanionsForActiveDungeonAsync(c, activeRun, ct);
				if (activeRun.AiCompanionsSynced)
				{
					_log.Write(ProtocolLogLevel.Info, "AI-PARTY", $"Post-N3 sync dungeon={activeRun.Profile.Id} room={activeRun.Room} generation={activeRun.RoomGeneration} reconnect={activeRun.RestoreAiRoster}", c.ConnectionId);
				}
			}
		}
		if (category != 0 || op is not (3 or 30)) return;
		if (_inventory?.WeaponSkins is { } weaponSkins && c.QuestAdventure != null &&
		    c.Session.AccountId is long owner && c.Session.SelectedCharacterId is long actor &&
		    (op == 30 || (plain.Length >= 3 && BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(1)) == actor)) &&
		    _characters.Find(owner, actor) is { } currentPlayer)
			await weaponSkins.RestoreWeaponAsync(c, currentPlayer, ct, op == 30 ? "dungeon-loaded" : "self-state");
		if (op != 30)
		{
			return;
		}
		bool aiCompanionHooksWarmed = c.AiCompanionHooksWarmed;
		if (c.AiCompanionDungeonSelectionArmed)
		{
			c.AiCompanionHooksWarmed = true;
		}
		if (!aiCompanionHooksWarmed)
		{
			QuestAdventureState questAdventure3 = c.QuestAdventure;
			if (questAdventure3 != null)
			{
				await DispatchColdStartTagDonePulseAsync(c, questAdventure3, ct);
			}
		}
	}

	private static byte[] OrdinaryNavigation(byte option)
	{
		return Convert.FromHexString(option switch
		{
			0 => "010100047687c3380000000000000000", 
			1 => "010101cc298ee2340000000000000000", 
			2 => "010102c52024763f0000000000000000", 
			5 => "010105047687c3380000000000000000", 
			_ => throw new ArgumentOutOfRangeException("option"), 
		});
	}

	private static (ushort State, ushort Counter, ushort Grade) AbyssNotiOpCodes(uint dungeonId)
	{
		if (dungeonId != 100005014)
		{
			return (State: 3011, Counter: 3012, Grade: 3013);
		}
		return (State: 2830, Counter: 2831, Grade: 2832);
	}

	public static byte[] BuildSettlementName1363(CharacterRecord saved)
	{
		byte[] nameBytes = saved.NameBytes;
		byte[] array;
		if (nameBytes != null)
		{
			int num = nameBytes.Length;
			if (num > 0 && num <= 16)
			{
				array = saved.NameBytes;
				goto IL_00b4;
			}
		}
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		Encoding encoding = Encoding.GetEncoding(936);
		string text = saved.Name ?? string.Empty;
		int num2 = 0;
		int i;
		for (i = 0; i < text.Length; i++)
		{
			int byteCount = encoding.GetByteCount(text.AsSpan(0, i + 1));
			if (byteCount > 16)
			{
				break;
			}
			num2 = byteCount;
		}
		array = ((num2 == 0) ? Array.Empty<byte>() : encoding.GetBytes(text.AsSpan(0, i).ToString()));
		goto IL_00b4;
		IL_00b4:
		int num3 = array.Length;
		int num4 = 4 + num3 + 3;
		byte[] array2 = new byte[Math.Max(16, (num4 + 7) / 8 * 8)];
		BinaryPrimitives.WriteUInt32LittleEndian(array2, checked((uint)num3));
		array.CopyTo(array2.AsSpan(4));
		return array2;
	}

	private string? GetTunerReentryDenialReason(GameConnectionState c, CharacterRecord character, QuestAdventureState run)
	{
		if (!Cn110TunerAdmission.Matches(run.Profile.Id))
		{
			return null;
		}
		if (TunerAdmission == null || Fatigue == null || _inventory == null)
		{
			return "入场服务暂不可用";
		}
		Cn110TunerBattle tunerBattle = run.TunerBattle;
		if (tunerBattle != null)
		{
			List<Cn110TunerBattle.Participant> members = tunerBattle.Members;
			if (members != null && members.Count > 1)
			{
				return "组队模式不支持无缝再次挑战";
			}
		}
		uint value = c.QuestTownId ?? character.TownId;
		uint questTownArea = (c.QuestTownId.HasValue ? c.QuestTownArea : character.AreaId);
		uint? questTownId = c.QuestTownId;
		uint questTownArea2 = c.QuestTownArea;
		try
		{
			if (!c.QuestTownId.HasValue)
			{
				c.QuestTownId = value;
				c.QuestTownArea = questTownArea;
			}
			TunerAdmission.Quote(run.Profile.Id, 1, c, character, _inventory, _characters, Fatigue, GmDrops?.Access.FreeEntryMaterials ?? false, Clock.GetUtcNow());
			return null;
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is InvalidOperationException || ex is OverflowException || ex is KeyNotFoundException) ? true : false)
		{
			return FormatTunerDenialMessage(ex.Message);
		}
		finally
		{
			c.QuestTownId = questTownId;
			c.QuestTownArea = questTownArea2;
		}
	}

	private static string FormatTunerDenialMessage(string raw)
	{
		if (raw.Contains("Insufficient usable carried equipment materials", StringComparison.OrdinalIgnoreCase) || raw.Contains("Insufficient shared equipment materials", StringComparison.OrdinalIgnoreCase))
		{
			string text = ExtractKeyValue(raw, "required=");
			string text2 = ExtractKeyValue(raw, "available=");
			if (text != null && text2 != null)
			{
				return $"入场材料不足（需 {text} 个，当前 {text2} 个）";
			}
			return "入场材料不足";
		}
		if (raw.Contains("fatigue", StringComparison.OrdinalIgnoreCase))
		{
			return "疲劳值不足";
		}
		if (raw.Contains("party", StringComparison.OrdinalIgnoreCase) || raw.Contains("solo", StringComparison.OrdinalIgnoreCase))
		{
			return "当前队伍状态不支持无缝再次挑战";
		}
		if (raw.Contains("fame", StringComparison.OrdinalIgnoreCase))
		{
			return "名望不足";
		}
		if (raw.Contains("level", StringComparison.OrdinalIgnoreCase))
		{
			return "等级不足";
		}
		return "当前入场条件不满足";
		static string? ExtractKeyValue(string text3, string key)
		{
			int num = text3.IndexOf(key, StringComparison.OrdinalIgnoreCase);
			if (num < 0)
			{
				return null;
			}
			num += key.Length;
			int i;
			for (i = num; i < text3.Length && char.IsDigit(text3[i]); i++)
			{
			}
			if (i <= num)
			{
				return null;
			}
			int num2 = num;
			return text3.Substring(num2, i - num2);
		}
	}

	private async Task AbortTunerReentryToTownAsync(GameConnectionState c, CharacterRecord character, QuestAdventureState run, string reason, bool sendCrossingFailure, CancellationToken ct)
	{
		LogicalSession.IdentityStamp ownerR704 = c.Session.ReadIdentity();
		if (!CurrentR())
		{
			return;
		}
		ReleaseDungeonRecoveryR121(c, character, run);
		ReleaseTunerRecoveryR129(character, run);
		CloseDurableOrdinaryPartyR175(run);
		c.PreviousQuestSettlement = run.Profile;
		c.QuestAdventure = null;
		ResetOrdinaryMonsterBaseline(c);
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		c.PendingTownTeleport = null;
		c.QuestObservedCinematics.Clear();
		if (sendCrossingFailure)
		{
			await Send(c, 1, 2062, new byte[16], ct);
			if (!CurrentR())
			{
				return;
			}
		}
		await Send(c, 0, 488, TunerNotice(reason + "，无法再次挑战，已返回城镇。"), ct);
		if (!CurrentR())
		{
			return;
		}
		await Send(c, 1, 72, OrdinaryNavigation(2), ct);
		if (!CurrentR())
		{
			return;
		}
		RestoreTownPlacement(c, character);
		await Cn115TownQuestRefresh.SendAsync(c, character.Id, character.TownState, _options, ct);
		if (!CurrentR())
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(run, run.Profile.Rooms[^1]), ct);
		if (!CurrentR())
		{
			return;
		}
		await Cn115TownQuestRefresh.RestoreUserStateAsync(c, character.Id, ct);
		if (!CurrentR())
		{
			return;
		}
		if (run.FreeRetryCosts != null)
		{
			await RestoreRetryBag(c, run, character, ct);
		}
		else if (sendCrossingFailure && _inventory != null)
		{
			await _inventory.SendRetryBag(c, character, ct);
		}
		_log.Write(ProtocolLogLevel.Warn, "ENDKEEPER", $"Reentry aborted to town dungeon={run.Profile.Id} crossingFailure={sendCrossingFailure} reason={reason}", c.ConnectionId);
		Cn110TunerBattle tunerBattle = run.TunerBattle;
		if (tunerBattle == null)
		{
			return;
		}
		List<Cn110TunerBattle.Participant> members = tunerBattle.Members;
		if (members == null || members.Count <= 1 || !IsPartyLeaderForSettlementExit(c, character.Id, run))
		{
			return;
		}
		Cn110TunerBattle.Participant[] array = tunerBattle.Members.ToArray();
		foreach (Cn110TunerBattle.Participant member in array)
		{
			GameConnectionState mc = member.Connection;
			if (mc == c || !member.Current)
			{
				continue;
			}
			try
			{
				ReleaseDungeonRecoveryR121(mc, member.Player, member.State);
				ReleaseTunerRecoveryR129(member.Player, member.State);
				CloseDurableOrdinaryPartyR175(member.State);
				mc.PreviousQuestSettlement = member.State.Profile;
				mc.QuestAdventure = null;
				ResetOrdinaryMonsterBaseline(mc);
				mc.QuestDungeonMenu = false;
				mc.PendingQuestContinuation = null;
				mc.QuestContinuationRetryRequested = false;
				mc.ReturnedQuestCinematic = null;
				mc.PendingTownTeleport = null;
				mc.QuestObservedCinematics.Clear();
				await Send(mc, 0, 488, TunerNotice(reason + "，无法再次挑战，已返回城镇。"), ct);
				await Send(mc, 1, 72, OrdinaryNavigation(2), ct);
				RestoreTownPlacement(mc, member.Player);
				await Cn115TownQuestRefresh.SendAsync(mc, member.Player.Id, member.Player.TownState, _options, ct);
				await Send(mc, 0, 36, AdventureStatus(member.State, member.State.Profile.Rooms[^1]), ct);
				await Cn115TownQuestRefresh.RestoreUserStateAsync(mc, member.Player.Id, ct);
				if (member.State.FreeRetryCosts != null)
				{
					await RestoreRetryBag(mc, member.State, member.Player, ct);
				}
				else if (sendCrossingFailure && _inventory != null)
				{
					await _inventory.SendRetryBag(mc, member.Player, ct);
				}
			}
			catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
			{
				_log.Write(ProtocolLogLevel.Warn, "ENDKEEPER", $"Party abort-to-town fan-out failed character={member.Player.Id}: {ex.Message}", mc.ConnectionId);
			}
		}
		bool CurrentR()
		{
			if (ownerR704.Account == character.AccountId && ownerR704.Character == character.Id && c.Session.Owns(ownerR704))
			{
				return !c.Disconnected.IsCancellationRequested;
			}
			return false;
		}
	}

	private bool IsPartyLeaderForSettlementExit(GameConnectionState c, long characterId, QuestAdventureState run)
	{
		Cn115PartyDirectory.Snapshot snapshot = TunerAdmission?.Parties.Find(c) ?? OrdinaryPartiesR175?.Find(c);
		if ((object)snapshot != null)
		{
			return snapshot.Leader == characterId;
		}
		Cn110TunerBattle tunerBattle = run.TunerBattle;
		if (tunerBattle != null)
		{
			List<Cn110TunerBattle.Participant> members = tunerBattle.Members;
			if (members != null && members.Count > 1)
			{
				return tunerBattle.Members[0].Player.Id == characterId;
			}
		}
		Cn110OrdinaryPartyR175 ordinaryPartyR = run.OrdinaryPartyR175;
		if (ordinaryPartyR != null)
		{
			List<Cn110OrdinaryPartyR175.Participant> members2 = ordinaryPartyR.Members;
			if (members2 != null && members2.Count > 1)
			{
				return ordinaryPartyR.Members[0].Character == characterId;
			}
		}
		return false;
	}

	private async Task FanOutPartySettlementNavigationAsync(GameConnectionState leader, long leaderCharacterId, QuestAdventureState leaderRun, byte requestedOption, byte[] navPlain, CancellationToken ct)
	{
		if (!IsPartyLeaderForSettlementExit(leader, leaderCharacterId, leaderRun))
		{
			return;
		}
		Cn110TunerBattle tunerBattle = leaderRun.TunerBattle;
		if (tunerBattle != null)
		{
			List<Cn110TunerBattle.Participant> members = tunerBattle.Members;
			if (members != null && members.Count > 1)
			{
				Cn110TunerBattle.Participant[] array = tunerBattle.Members.ToArray();
				foreach (Cn110TunerBattle.Participant participant in array)
				{
					GameConnectionState connection = participant.Connection;
					if (connection != leader && participant.Current && (participant.State.Settled || participant.State.Clear))
					{
						await ReturnPartySettlementMemberAsync(connection, participant.Player, participant.State, participant.Identity, requestedOption, navPlain, requestedOption != 2, ct);
					}
				}
				return;
			}
		}
		Cn110OrdinaryPartyR175 ordinaryPartyR = leaderRun.OrdinaryPartyR175;
		if (ordinaryPartyR == null)
		{
			return;
		}
		List<Cn110OrdinaryPartyR175.Participant> members2 = ordinaryPartyR.Members;
		if (members2 == null || members2.Count <= 1)
		{
			return;
		}
		Cn110OrdinaryPartyR175.Participant[] array2 = ordinaryPartyR.Members.ToArray();
		foreach (Cn110OrdinaryPartyR175.Participant participant2 in array2)
		{
			GameConnectionState connection2 = participant2.Connection;
			if (connection2 != leader && participant2.Current && participant2.State.Settled && (!(participant2.State.Cards != null) || participant2.State.Cards.FreeClaimed))
			{
				await ReturnPartySettlementMemberAsync(connection2, participant2.Player, participant2.State, participant2.Identity, requestedOption, navPlain, openTunerMenu: false, ct);
			}
		}
	}

	private async Task ReturnPartySettlementMemberAsync(GameConnectionState mc, CharacterRecord memberPlayer, QuestAdventureState memberRun, LogicalSession.IdentityStamp identity, byte requestedOption, byte[] navPlain, bool openTunerMenu, CancellationToken ct)
	{
		try
		{
			if (!CurrentMember() || mc.QuestAdventure != memberRun)
			{
				return;
			}
			SaveWeiyang(mc, memberRun, closed: true);
			mc.PreviousQuestSettlement = memberRun.Profile;
			mc.PendingQuestContinuation = null;
			await Send(mc, 1, 72, navPlain, ct);
			if (!CurrentMember())
			{
				return;
			}
			RestoreTownPlacement(mc, memberPlayer);
			if (!memberRun.Profile.Ordinary)
			{
				await Send(mc, 0, 36, AdventureStatus(memberRun, memberRun.Profile.Rooms[^1]), ct);
				if (!CurrentMember())
				{
					return;
				}
			}
			await Cn115TownQuestRefresh.SendAsync(mc, memberPlayer.Id, memberPlayer.TownState, _options, ct);
			if (!CurrentMember())
			{
				return;
			}
			if (memberRun.Profile.Ordinary)
			{
				await Send(mc, 0, 36, AdventureStatus(memberRun, memberRun.Profile.Rooms[^1]), ct);
				if (!CurrentMember())
				{
					return;
				}
			}
			await Cn115TownQuestRefresh.RestoreUserStateAsync(mc, memberPlayer.Id, ct);
			if (!CurrentMember())
			{
				return;
			}
			if (IsPaidSettlementReplayR240(memberRun))
			{
				ClosePaidDungeonAfterReturnR1770(mc, memberPlayer, memberRun);
			}
			ReleaseDungeonRecoveryR121(mc, memberPlayer, memberRun);
			ReleaseTunerRecoveryR129(memberPlayer, memberRun);
			CloseDurableOrdinaryPartyR175(memberRun);
			if (!CurrentMember())
			{
				return;
			}
			mc.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(mc);
			mc.QuestDungeonMenu = false;
			mc.QuestContinuationRetryRequested = false;
			mc.QuestObservedCinematics.Clear();
			await RestoreRetryBag(mc, memberRun, memberPlayer, ct);
			if (!CurrentMember())
			{
				return;
			}
			bool flag = openTunerMenu;
			if (!flag)
			{
				bool flag2 = IsRestoredSeaRoute(memberRun.Profile.Id);
				if (flag2)
				{
					byte b = requestedOption;
					bool flag3 = (uint)b <= 1u;
					flag2 = flag3;
				}
				flag = flag2;
			}
			if (flag && requestedOption != 2)
			{
				await MenuTayberrsAsync(mc, memberRun.Profile, ct);
			}
			_log.Write(ProtocolLogLevel.Info, "QUEST", $"Party C72 fan-out returned member character={memberPlayer.Id} option={requestedOption} dungeon={memberRun.Profile.Id}", mc.ConnectionId);
		}
		catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			_log.Write(ProtocolLogLevel.Warn, "QUEST", $"Party C72 fan-out send failed character={memberPlayer.Id}: {ex.Message}", mc.ConnectionId);
		}
		bool CurrentMember()
		{
			if (!mc.StreamBroken && !mc.Disconnected.IsCancellationRequested)
			{
				return mc.Session.Owns(identity);
			}
			return false;
		}
	}

	internal async Task SendSettlementCardsClosed261Async(GameConnectionState c, uint dungeonId, CancellationToken ct, CharacterRecord? character = null, QuestAdventureState? run = null)
	{
		if (character != null && run != null && Cn110TunerAdmission.Matches(dungeonId))
		{
			string denial = GetTunerReentryDenialReason(c, character, run);
			if (denial != null)
			{
				await Send(c, 0, 488, TunerNotice(denial + "，无法再次挑战，请返回城镇。"), ct);
				_log.Write(ProtocolLogLevel.Info, "ENDKEEPER", $"Rechallenge N261 skipped dungeon={dungeonId}; reason={denial}", c.ConnectionId);
				return;
			}
		}
		byte[] payload = Convert.FromHexString("09000000000000000000000000000000");
		await Send(c, 0, 261, payload, ct);
		await Send(c, 0, 261, payload, ct);
		_log.Write(ProtocolLogLevel.Info, "QUEST", $"Settlement cards closed dungeon={dungeonId}; N261 9 sent", c.ConnectionId);
	}

	private Task SendBoundaryAttunementReward2853Async(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		PvfAbyssRewards.Prepared abyss = run.Abyss;
		if ((object)abyss == null || run.Profile.Id == 100005014 || !Cn110TunerAdmission.Matches(run.Profile.Id))
		{
			return Task.CompletedTask;
		}
		return Send(c, 0, 2853, AbyssGradeCn115.BuildBoundaryReward(abyss.PrimerGrade, abyss.OathGrade, abyss.RewardBoostIndex), ct);
	}

	private async Task<bool> HandleBoundaryHiddenSelectAsync(GameConnectionState c, CharacterRecord character, QuestAdventureState? run, ReadOnlyMemory<byte> frame, byte[] keys, CancellationToken ct)
	{
		LogicalSession.IdentityStamp owner = c.Session.ReadIdentity();
		if (run == null || run.Clear || run.Settled || run.Abyss == null || run.Profile.Id != 100005068 || frame.Length != 29 || _abyssRewards == null || _inventory == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "TUNER", $"Boundary hidden select rejected len={frame.Length} dungeon={run?.Profile.Id} clear={run?.Clear} settled={run?.Settled}", c.ConnectionId);
			if (Current())
			{
				await Send(c, 1, 2406, new byte[1] { 1 }, ct);
			}
			return true;
		}
		int num = ResolveProfileMazeIndex(run.Profile);
		if ((uint)(num - 1) > 1u)
		{
			_log.Write(ProtocolLogLevel.Warn, "TUNER", $"Boundary hidden select rejected for non-hidden maze={num} dungeon={run.Profile.Id}", c.ConnectionId);
			await Send(c, 1, 2406, new byte[1] { 1 }, ct);
			return true;
		}
		ReadOnlySpan<byte> span = frame.Span;
		byte[] array = Cn115PacketCipher.Transform(keys, 2406, span.Slice(13, span.Length - 13), encrypt: false);
		int num2 = BinaryPrimitives.ReadInt32LittleEndian(array);
		int num3 = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(4));
		if (run.BoundaryHiddenSelected)
		{
			bool flag = run.BoundaryHiddenPart == num2 && (num2 == 0 || run.BoundaryHiddenSet == num3);
			if (Current())
			{
				await Send(c, 1, 2406, new byte[1] { (!flag) ? ((byte)1) : ((byte)0) }, ct);
			}
			return true;
		}
		if (!_abyssRewards.TryPrepareBorderHiddenDrop(run.Profile.Id, num, num2, num3, _inventory, Random.Shared, out byte[][] cores, out int[] itemIds))
		{
			_log.Write(ProtocolLogLevel.Warn, "TUNER", $"Boundary hidden select failed to resolve drop dungeon={run.Profile.Id} maze={num} part={num2} set={num3}", c.ConnectionId);
			if (Current())
			{
				await Send(c, 1, 2406, new byte[1] { 1 }, ct);
			}
			return true;
		}
		int val = ((num >= 2) ? 45 : 44);
		PvfAbyssRewards.Prepared abyss = run.Abyss with
		{
			PrimerGrade = Math.Max(run.Abyss.PrimerGrade, val),
			OathGrade = Math.Max(run.Abyss.OathGrade, val),
			Cores = run.Abyss.Cores.Concat(cores).ToArray()
		};
		run.Abyss = abyss;
		run.BoundaryHiddenSelected = true;
		run.BoundaryHiddenPart = num2;
		run.BoundaryHiddenSet = ((num2 != 0) ? num3 : 0);
		SaveDurableTunerR167(run);
		_log.Write(ProtocolLogLevel.Info, "TUNER", $"Boundary hidden select confirmed dungeon={run.Profile.Id} maze={num} part={num2} set={run.BoundaryHiddenSet} items=[{string.Join(",", itemIds)}]", c.ConnectionId);
		if (Current())
		{
			await Send(c, 1, 2406, new byte[1], ct);
		}
		return true;
		bool Current()
		{
			if (owner.Account == character.AccountId && owner.Character == character.Id && c.Session.Owns(owner) && !c.Disconnected.IsCancellationRequested)
			{
				return c.QuestAdventure == run;
			}
			return false;
		}
	}

	private static bool RoomClear(QuestAdventureState run)
	{
		QuestElevatorState currentElevator = run.CurrentElevator;
		if (currentElevator != null && !currentElevator.Completed)
		{
			return false;
		}
		WisdomRun wisdom = run.Wisdom;
		if ((object)wisdom != null && run.CurrentRoom.Map.MapId == wisdom.Waves.Route.Map)
		{
			return wisdom.Final(run);
		}
		PvfAbyssRewards.Prepared abyss = run.Abyss;
		if ((object)abyss != null)
		{
			byte[][] array = run.CurrentRoom.Map.Records.Where((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == abyss.Boss).ToArray();
			if (array.Length != 0)
			{
				return array.All((byte[] r) => run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))));
			}
			return false;
		}
		return run.CurrentRoom.Map.Records.All((byte[] r) =>
		{
			ushort num = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6));
			return run.Dead.Contains(num) || run.CurrentRoom.NonBlockingEntities.Contains(num);
		});
	}

	// A full bag and mailbox can leave a committed reward pending after the run closes.
	public async Task DeliverPendingEndkeeperOmenAsync(GameConnectionState c, CharacterRecord player, CancellationToken ct)
	{
		if (EndkeeperOmen == null || _inventory == null || c.Disconnected.IsCancellationRequested)
			return;
		var owner = c.Session.ReadIdentity();
		if (owner.Account != player.AccountId || owner.Character != player.Id)
			return;
		ct.ThrowIfCancellationRequested();
		try
		{
			if (EndkeeperOmen.DeliverPending(player.AccountId, player.Id) > 0 &&
				c.Session.Owns(owner) && !c.Disconnected.IsCancellationRequested)
			{
				c.MailPollAt = 0;
				await _inventory.SendBagsAsync(c, player, ct);
			}
		}
		catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or
			ArgumentException or InvalidOperationException or OverflowException or KeyNotFoundException)
		{
			_log.Write(ProtocolLogLevel.Warn, "ENDKEEPER", "Omen recovery deferred: " + ex.GetType().Name, c.ConnectionId);
		}
	}

	private async Task CommitEndkeeperOmenAsync(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		if (run.Abyss == null || run.EndkeeperOmen is not { } decision || EndkeeperOmen == null ||
			decision.Dungeon != run.Profile.Id || c.QuestAdventure != run ||
			c.Session.AccountId != decision.AccountId || c.Session.SelectedCharacterId != decision.CharacterId)
			return;

		// The database receipt is authoritative. An older recovery snapshot could have marked
		// the roll committed before delivery succeeded, or missed a transaction that did succeed.
		var outcome = EndkeeperOmen.CommitOmen(decision, run.RunId);
		if (run.EndkeeperOmenCommitted != outcome.Saved)
		{
			run.EndkeeperOmenCommitted = outcome.Saved;
			SaveDurableTunerR167(run);
		}
		if (outcome.RewardsGranted > 0 && _inventory != null &&
			_characters.Find(decision.AccountId, decision.CharacterId) is { } player)
			await _inventory.SendBagsAsync(c, player, ct);
	}

	private async Task TryClear(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		if (run.Conquest115 != null || run.AsrahanScriptorium != null || run.AsrahanLibrary != null || run.AsrahanPre != null || run.Legion != null || run.Raid != null || run.TotalWar != null || run.Meister != null || run.Castle != null || run.Seon != null || run.Oculus != null || run.BlackPurgatory != null || run.Tayberrs != null || run.Arbitrator != null || run.Storm != null || run.Assault != null || run.RubyCurse != null || run.Watcher != null || run.SpiritHeaven != null || run.Grief != null || run.Dazzlement != null || run.Grave != null || run.Inflorescence != null || run.Profile.IsTrainingRoom)
		{
			return;
		}
		if (run.Tournament != null)
		{
			await ClearTournament(c, run, ct);
			return;
		}
		await CountClearedRoom(c, run, ct);
		if (run.Clear || (run.Profile.CinematicScene > 0 && run.Profile.CinematicAutoExit) || !Cn110AdventureCompletion.Ready(run, run.Profile.IsOdyssey ? Cn115Odyssey.ClearReady(run) : RoomClear(run)))
		{
			return;
		}
		run.Clear = true;
		if (run.EndkeeperOmen != null)
			await CommitEndkeeperOmenAsync(c, run, ct);
		SaveDurablePaidRecoveryR159(run);
		SaveDurableOrdinarySoloR302(run);
		SaveDurableStorySoloR319(run);
		SaveTournamentR254(run);
		SaveBoostUpR246(run);
		SaveDurableTunerR167(run);
		SaveDurableOrdinaryPartyR175(run);
		SaveWeiyang(c, run);
		if (run.Profile.IsWeiyang)
		{
			await Send(c, 0, 35, WeiyangRewards(run), ct, compressed: true);
		}
		if ((object)run.Abyss != null)
		{
			await PrepareFreeRetry(c, run, ct);
			byte[] array;
			if (run.EndkeeperOmen != null)
			{
				array = Cn115EndkeeperOmen.BuildPartyState(run.EndkeeperOmen, cleared: true);
			}
			else
			{
				array = new byte[69];
				array[68] = 1;
			}
			await Send(c, 0, AbyssNotiOpCodes(run.Profile.Id).State, array, ct);
		}
		await Send(c, 0, 31, Convert.FromHexString(run.Profile.ClearHex), ct);
	}

	private StartMapCn115.Body ApplySpecialPassiveDrops(GameConnectionState c, QuestAdventureState run, QuestAdventureRoom room, StartMapCn115.Body map)
	{
		(int, int) key = (run.Room, run.Layer);
		if (!run.SpecialPassiveRoomItems.TryGetValue(key, out StartMapCn115.SpecialPassiveObjectItem[] value))
		{
			List<StartMapCn115.SpecialPassiveObjectItem> list = new List<StartMapCn115.SpecialPassiveObjectItem>();
			foreach (IGrouping<byte, QuestSpecialPassiveDrop> item in from d in room.SpecialPassiveDrops
				group d by d.ScriptLineNum into g
				orderby g.Key
				select g)
			{
				QuestSpecialPassiveDrop[] array = item.Where((QuestSpecialPassiveDrop d) => d.Difficulty == run.Profile.Difficulty).ToArray();
				QuestSpecialPassiveDrop[] array2 = ((array.Length != 0) ? array : item.Where((QuestSpecialPassiveDrop d) => d.Difficulty < 0).ToArray());
				foreach (QuestSpecialPassiveDrop questSpecialPassiveDrop in array2)
				{
					for (int num2 = 0; num2 < questSpecialPassiveDrop.Count; num2++)
					{
						if (list.Count >= 255)
						{
							break;
						}
						int num3 = Random.Shared.Next(10000);
						int num4 = 0;
						QuestSpecialPassiveDropEntry[] entries = questSpecialPassiveDrop.Entries;
						foreach (QuestSpecialPassiveDropEntry questSpecialPassiveDropEntry in entries)
						{
							num4 += questSpecialPassiveDropEntry.Probability;
							if (num3 < num4)
							{
								byte[] core;
								try
								{
									core = _inventory.NewGroundState(questSpecialPassiveDropEntry.ItemId, 1u);
								}
								catch (InvalidDataException)
								{
									break;
								}
								if (c.NextOrdinaryDrop == uint.MaxValue)
								{
									break;
								}
								uint num6 = AllocateOrdinaryDropKey(c, run);
								run.Drops[num6] = (run.Room, new DungeonDropCn115.Drop(num6, core, 0u, 0, 0));
								run.DropLayers[num6] = run.Layer;
								list.Add(new StartMapCn115.SpecialPassiveObjectItem(questSpecialPassiveDrop.ScriptLineNum, num6, questSpecialPassiveDropEntry.ItemId, 1u, 0, 0, 0, 0, 0));
								break;
							}
						}
					}
				}
			}
			value = list.ToArray();
			run.SpecialPassiveRoomItems[key] = value;
			if (value.Length != 0)
			{
				SaveDurablePaidRecoveryR159(run);
				SaveDurableOrdinarySoloR302(run);
				SaveDurableStorySoloR319(run);
				SaveBoostUpR246(run);
			}
		}
		StartMapCn115.SpecialPassiveObjectItem[] array3 = value.Where((StartMapCn115.SpecialPassiveObjectItem item) => !run.PickedDrops.Contains(item.ItemUniqueId)).ToArray();
		if (array3.Length == 0)
		{
			return map;
		}
		return map with
		{
			SpecialPassiveObjectItems = array3
		};
	}

	private async Task InstallRoom(GameConnectionState c, QuestAdventureState run, CancellationToken ct, byte layered = 0, short[]? position = null, bool forceFull = false, byte[]? nativePlacement = null, IReadOnlyList<GameConnectionState>? observers = null, bool sendStatus = true, bool syncOrdinaryParty = true)
	{
		run.LastInstallLayered = layered;
		run.LastInstallNativePlacement = ((nativePlacement != null) ? nativePlacement.ToArray() : null);
		run.LastInstallSendStatus = sendStatus;
		run.PendingWarpMove = null;
		run.DeferredLayerPlacement = null;
		run.Loaded = false;
		run.RoomGeneration++;
		ObserveSpecialRulesRoomR143(run);
		SaveDurablePaidRecoveryR159(run);
		SaveDurableOrdinarySoloR302(run);
		SaveDurableStorySoloR319(run);
		SaveTournamentR254(run);
		SaveBoostUpR246(run);
		SaveDurableTunerR167(run);
		SaveDurableOrdinaryPartyR175(run);
		if (!run.Profile.UsesGraph)
		{
			run.Dead.Clear();
		}
		c.QuestObservedCinematics.Clear();
		QuestAdventureRoom room = run.CurrentRoom;
		StartMapCn115.Body map = WatcherMap(run, room.Map);
		if (run.Conquest115 == null && run.AsrahanScriptorium == null && run.AsrahanLibrary == null && run.AsrahanPre == null && run.Legion == null && run.Raid == null && run.TotalWar == null && run.Meister == null && run.Castle == null && run.Seon == null && run.Oculus == null && run.BlackPurgatory == null && run.Tayberrs == null && run.Arbitrator == null && run.Storm == null && run.Assault == null)
		{
			SubjugationSeat[] array = run.Subjugation?.EntryRoster;
			if ((array == null || array.Length <= 1) && (run.OrdinaryPartyR175 == null || SharedRelayMap(run)))
			{
				if (run.TunerBattle != null)
				{
					map = map with
					{
						PartySlot = run.PartySeat
					};
				}
				goto IL_03d1;
			}
		}
		map = map with
		{
			PartySlot = run.PartySeat
		};
		goto IL_03d1;
		IL_03d1:
		map.Prefix[2] = layered;
		if (nativePlacement != null && nativePlacement.Length != 0)
		{
			MoveMapCn115.WritePlacement(map.Prefix, nativePlacement);
		}
		else if (position != null && position.Length == 2)
		{
			BinaryPrimitives.WriteInt16LittleEndian(map.Prefix.AsSpan(19), position[0]);
			BinaryPrimitives.WriteInt16LittleEndian(map.Prefix.AsSpan(21), position[1]);
		}
		bool revisit = run.Profile.Graph && !run.Visited.Add((run.Room, run.Layer)) && !forceFull;
		Cn110GroundProjection.Installing(c, run, revisit);
		if (run.Profile.UsesGraph)
		{
			if (nativePlacement == null || nativePlacement.Length == 0)
			{
				byte? entryDirection = run.EntryDirection;
				if (entryDirection.HasValue)
				{
					byte valueOrDefault = entryDirection.GetValueOrDefault();
					map.Prefix[17] = valueOrDefault;
					map.Prefix[18] = 5;
				}
			}
			if (!forceFull || run.Grave == null)
			{
				map = map with
				{
					Records = map.Records.Where((byte[] r) => !run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))) || (forceFull && (run.AdvancedResult?.Includes(r) ?? false))).ToArray()
				};
			}
		}
		if (forceFull)
		{
			AdvanceRestoredAdventureCounters(c, run);
		}
		if (!revisit && room.SpecialPassiveDrops.Length != 0 && _inventory != null)
		{
			map = ApplySpecialPassiveDrops(c, run, room, map);
		}
		map = ProjectVisitorApcRoom(c, run, map, revisit);
		SaveWeiyang(c, run);
		byte[] mapBody = (revisit ? StartMapCn115.BuildRevisit(map.Prefix, map.PartySlot) : StartMapCn115.Build(map, room.Compressed));
		LegacyHellRun legacyHell = run.LegacyHell;
		if (legacyHell != null && map.MapId == legacyHell.Route.Map && legacyHell.Apcs.Length != 0)
		{
			await Send(c, 0, 666, LegacyHellCn115.Preload(legacyHell.Apcs), ct);
		}
		await Send(c, 0, 29, mapBody, ct, !revisit && room.Compressed);
		if (observers != null)
		{
			byte[]? observerRevisitBody = null;
			foreach (GameConnectionState observer in observers)
			{
				QuestAdventureState questAdventure = observer.QuestAdventure;
				bool observerAlreadyVisited = !revisit && run.Profile.Graph && questAdventure != null && questAdventure.Visited.Contains((run.Room, run.Layer));
				if (observerAlreadyVisited)
				{
					observerRevisitBody ??= StartMapCn115.BuildRevisit(map.Prefix, map.PartySlot);
					await Send(observer, 0, 29, observerRevisitBody, ct, compressed: false);
				}
				else
				{
					if (questAdventure != null)
					{
						Cn110GroundProjection.Installing(observer, questAdventure, revisit);
					}
					await Send(observer, 0, 29, mapBody, ct, !revisit && room.Compressed);
				}
			}
		}
		QuestTournamentRun tournament = run.Tournament;
		if (tournament != null)
		{
			await Send(c, 0, 372, TournamentCn115.Bracket(run.Profile.Id, run.Profile.Difficulty, tournament.Rounds, QuestTournamentRun.Actors(run)), ct);
			await Send(c, 0, 373, TournamentCn115.Arena(map.MapId, tournament.Seed), ct);
		}
		else if (sendStatus && !run.Profile.IsBoostUpTraining && !run.Profile.IsTrainingRoom)
		{
			await Send(c, 0, 36, AdventureStatus(run, room), ct);
		}
		await SyncSubjugationRoomR120Async(c, run, ct);
		if (syncOrdinaryParty) await SyncOrdinaryPartyRoomR175Async(c, run, ct);
	}

	public async Task<bool> HandleAsync(GameConnectionState c, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		long account;
		long id;
		byte[] keys;
		CharacterRecord character;
		QuestAdventureState run;
		bool valleyEntry;
		bool flag8;
		if (c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				account = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					id = accountId.GetValueOrDefault();
					keys = c.Cn115KeyMaterial;
					if (keys != null && keys.Length == 334)
					{
						character = _characters.Find(account, id);
						if ((object)character != null && character.TutorialCompleted)
						{
							if (op is 1944 or 1945 or 1895 or 1896 or 1897)
								return await HandleDestinyDungeonPacketAsync(c, character, keys, op, frame, ct);
							run = c.QuestAdventure;
							if (op == 1426 && frame.Length == 13 && run != null && run.Clear && run.Settled)
							{
								Cn110TunerBattle tunerBattle = run.TunerBattle;
								if (tunerBattle != null && Cn110TunerAdmission.Matches(run.Profile.Id) && tunerBattle.Members.Any((Cn110TunerBattle.Participant m) => m.Current && m.Connection == c))
								{
									byte[] array = new byte[21];
									frame.Span.CopyTo(array);
									BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), 71);
									BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), 21u);
									Cn115PacketCipher.Transform(keys, 71, new byte[8], encrypt: true).CopyTo(array, 13);
									op = 71;
									frame = array;
									_log.Write(ProtocolLogLevel.Info, "TUNER", $"C1426 skip -> free selection dungeon={run.Profile.Id} members={tunerBattle.Members.Count}", c.ConnectionId);
								}
							}
							bool flag = DiregieSingleFieldRequestR1740 != null && run?.MichaelaLobbyId != null;
							if (flag)
							{
								bool flag2;
								switch (op)
								{
								case 39:
								case 42:
								case 45:
								case 46:
								case 72:
								case 2366:
								case 2367:
								case 2368:
								case 2369:
								case 2370:
								case 2371:
								case 2468:
								case 2469:
								case 2470:
									flag2 = true;
									break;
								default:
									flag2 = false;
									break;
								}
								flag = flag2;
							}
							bool flag3 = flag;
							if (flag3)
							{
								flag3 = await DiregieSingleFieldRequestR1740(c, op, frame, ct);
							}
							if (flag3)
							{
								return true;
							}
							flag3 = MichaelaFieldRequest != null;
							if (flag3)
							{
								ushort num = op;
								bool flag2 = (uint)(num - 15) <= 1u;
								bool flag4 = flag2;
								if (!flag4)
								{
									bool flag5 = run?.MichaelaLobbyId != null;
									if (flag5)
									{
										bool flag6;
										switch (op)
										{
										case 39:
										case 42:
										case 45:
										case 46:
										case 72:
										case 132:
										case 2305:
										case 2307:
											flag6 = true;
											break;
										default:
											flag6 = false;
											break;
										}
										flag5 = flag6;
									}
									flag4 = flag5;
								}
								bool flag7 = flag4;
								if (!flag7)
								{
									bool flag5;
									switch (op)
									{
									case 2307:
									case 2366:
									case 2367:
									case 2368:
									case 2369:
									case 2370:
									case 2371:
									case 2468:
									case 2469:
									case 2470:
									case 2500:
										flag5 = true;
										break;
									default:
										flag5 = false;
										break;
									}
									flag7 = flag5;
								}
								flag3 = flag7 || (op == 132 && c.QuestDungeonMenu);
							}
							flag = flag3;
							if (flag)
							{
								flag = await MichaelaFieldRequest(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = run?.MichaelaLobbyId != null;
							if (flag)
							{
								flag = await HandleMichaelaLobby(c, run, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = op == 2367 && frame.Length == 21 && Raids != null;
							if (flag)
							{
								flag = await Raids.TryHandleBoardMoveC2367Async(c, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = (op == 2366 || op == 2369 || op == 2370) && run == null && Raids != null;
							if (flag)
							{
								flag = await Raids.TryHandleDiregieBoardCommandAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							if (op == 45 && (run?.Profile.IsTrainingRoom ?? false))
							{
								await MoveTrainingRoomAsync(c, run, frame, ct);
								return true;
							}
							flag8 = run?.Profile.IsTrainingRoom ?? false;
							if (flag8)
							{
								bool flag9;
								switch (op)
								{
								case 33:
								case 39:
								case 43:
								case 45:
								case 46:
								case 69:
								case 70:
								case 71:
								case 72:
									flag9 = true;
									break;
								default:
									flag9 = false;
									break;
								}
								flag8 = flag9;
							}
							if (flag8)
							{
								return true;
							}
							if ((run?.Profile.IsBoostUpTraining ?? false) && op == 33)
							{
								return true;
							}
							flag8 = (run?.Profile.IsBoostUpTraining ?? false) && (op == 2293 || op == 2420);
							if (!flag8 && op == 2293 && run?.Legion != null)
							{
								flag8 = true;
							}
							if (flag8)
							{
								return await AcknowledgeBoostUpCallbackAsync(c, run, op, frame, ct);
							}
							if (await TryEnterTuner(c, op, frame, ct))
							{
								return true;
							}
							DiscardStaleAuthoredWarp(c, run);
							if (op == 16 && (Arbitrator?.ClaimsPartySelection(c, frame) ?? false))
							{
								return await Arbitrator.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (op == 15 && Storm != null)
							{
								await Storm.RefreshEntranceAsync(c, frame, ct);
							}
							if (RedMineNative != null && await RedMineNative.HandleBattleRequestAsync(c, op, frame, ct))
							{
								return true;
							}
							if (Borderline != null && await Borderline.HandleBattleRequestAsync(c, op, frame, ct))
							{
								return true;
							}
							flag = Conquest115 != null;
							if (flag)
							{
								flag = await Conquest115.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag8 = AsrahanPre != null;
							if (flag8)
							{
								flag8 = await AsrahanPre.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							valleyEntry = op == 16 && c.QuestDungeonMenu && run == null;
							flag8 = Origin != null;
							if (flag8)
							{
								flag8 = await Origin.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = Grave != null;
							if (flag8)
							{
								flag8 = await Grave.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return await Valley("Grave");
							}
							flag8 = Dazzlement != null;
							if (flag8)
							{
								flag8 = await Dazzlement.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return await Valley("Dazzlement");
							}
							flag8 = Grief != null;
							if (flag8)
							{
								flag8 = await Grief.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return await Valley("Grief");
							}
							flag8 = SpiritHeaven != null;
							if (flag8)
							{
								flag8 = await SpiritHeaven.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return await Valley("SpiritHeaven");
							}
							flag8 = Arbitrator != null;
							if (flag8)
							{
								flag8 = await Arbitrator.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return await Valley("Arbitrator");
							}
							flag8 = AsrahanLibrary != null;
							if (flag8)
							{
								flag8 = await AsrahanLibrary.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = AsrahanScriptorium != null;
							if (flag8)
							{
								flag8 = await AsrahanScriptorium.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = Inflorescence != null;
							if (flag8)
							{
								flag8 = await Inflorescence.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = Watcher != null;
							if (flag8)
							{
								flag8 = await Watcher.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return await Valley("Watcher");
							}
							flag8 = RubyCurse != null;
							if (flag8)
							{
								flag8 = await RubyCurse.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = Assault != null;
							if (flag8)
							{
								flag8 = await Assault.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = Storm != null;
							if (flag8)
							{
								flag8 = await Storm.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return await Valley("Storm");
							}
							flag8 = Tayberrs != null;
							if (flag8)
							{
								flag8 = await Tayberrs.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = Raids != null;
							if (flag8)
							{
								flag8 = await Raids.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = TotalWar != null;
							if (flag8)
							{
								flag8 = await TotalWar.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = BlackPurgatory != null;
							if (flag8)
							{
								flag8 = await BlackPurgatory.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = Oculus != null;
							if (flag8)
							{
								flag8 = await Oculus.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							foreach (Cn115SeonPreparation item4 in Seon)
							{
								if (await item4.HandleBattleRequestAsync(c, op, frame, ct))
								{
									return true;
								}
							}
							flag8 = Castle != null;
							if (flag8)
							{
								flag8 = await Castle.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = Meister != null;
							if (flag8)
							{
								flag8 = await Meister.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							flag8 = Legions != null;
							if (flag8)
							{
								flag8 = await Legions.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag8)
							{
								return true;
							}
							if (run == null && !c.QuestDungeonMenu)
							{
								(long, uint)? pendingTownTeleport = c.PendingTownTeleport;
								if (pendingTownTeleport.HasValue && pendingTownTeleport.GetValueOrDefault().Item1 == id)
								{
									goto IL_2635;
								}
							}
							c.PendingTownTeleport = null;
							goto IL_2635;
						}
					}
				}
			}
		}
		return false;
		IL_2635:
		Cn110TownOwnershipR704.Lease townOwnerR704 = Cn110TownOwnershipR704.Capture(c, account, id);
		if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
		{
			return true;
		}
		if (op == 36 && !c.PendingTownTeleport.HasValue)
		{
			uint? num2 = _characters.PendingTownTeleportR136(account, id);
			if (num2.HasValue)
			{
				uint valueOrDefault = num2.GetValueOrDefault();
				c.PendingTownTeleport = (id, valueOrDefault);
			}
		}
		(long Character, uint Cosmetic)? teleport = Cn110TownTeleportRetryR60.Capture(c, op, id);
		flag8 = (run?.Life)?.Dead ?? false;
		ushort num3;
		if (flag8)
		{
			num3 = op;
			flag8 = ((num3 == 43 || num3 == 45) ? true : false);
		}
		if (flag8)
		{
			if (op == 43)
			{
				await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			}
			return true;
		}
		if (run != null || c.QuestDungeonMenu)
		{
			c.PendingNpcRangeCallbacks.Clear();
		}
		flag8 = run?.Tournament != null;
		if (flag8)
		{
			flag8 = await HandleTournament(c, character, run, op, frame, ct);
		}
		if (flag8)
		{
			return true;
		}
		if (op == 2062 && (run?.Profile.IsOdyssey ?? false))
		{
			return await CrossOdysseyAsync(c, character, run, frame, ct);
		}
		if (op == 2062 && run != null && run.Settled && (run.TunerBattle != null || Cn110TunerAdmission.Matches(run.Profile.Id)))
		{
			return await CrossEndkeeperAsync(c, character, run, frame, ct);
		}
		if (op == 2406)
		{
			return await HandleBoundaryHiddenSelectAsync(c, character, run, frame, keys, ct);
		}
		num3 = op;
		if ((uint)(num3 - 449) <= 1u)
		{
			return true;
		}
		if (run == null && Raids != null && Raids.IsDiregieRoom(c.ConnectionId))
		{
			bool flag = op == 72 || op == 42;
			if (flag)
			{
				flag = await Raids.HandleDiregieWithdrawAsync(c, op, frame, ct);
			}
			if (flag)
			{
				return true;
			}
			flag = op == 45;
			if (flag)
			{
				flag = await Raids.HandleDiregieMoveMapAsync(c, frame, ct);
			}
			if (flag)
			{
				return true;
			}
		}
		PvfQuestObjectives.Run? run2;
		Cn115DungeonEntry? selection;
		Cn115Wisdom.Prepared wisdomEntry;
		QuestAdventureProfile profile3;
		(ushort Id, uint Remaining)[] weiyangQuestsBefore;
		byte[] array31;
		PvfQuestObjectives.Run? run4;
		string text2;
		byte[] array33;
		int num17;
		Cn115TownAreaRequest request10;
		bool weeklySettlementApplied;
		PvfQuestObjectives.Run? run6;
		object obj2;
		DungeonQuestProgress[] quests;
		CharacterRecord saved;
		uint areaId;
		byte[] array37;
		Cn110TownReturnOwnershipR780.Lease settlementOwnerR1520;
		Cn115Creatures creatures;
		IReadOnlyList<QuestRecord> readOnlyList2;
		byte[] pendingObjectiveRequest;
		Cn115SpecEvents cn115SpecEvents;
		Cn115PassEvents cn115PassEvents;
		byte[] users;
		byte[] array39;
		bool flag20;
		int num21;
		bool flag21;
		bool flag22;
		byte[] array40;
		int num22;
		bool flag23;
		switch (op)
		{
		case 2393:
			return await HandleParadoxBoardOpenR1726Async(c, character, frame, keys, ct);
		case 2394:
			return await HandleParadoxInvestigationInfoAsync(c, character, frame, keys, ct);
		case 2395:
			return await HandleParadoxBoardDiscoverR1727Async(c, character, frame, keys, ct);
		case 2397:
			return await HandleParadoxBoardRefreshR1736Async(c, character, frame, keys, ct);
		case 2396:
			return await HandleParadoxBoardEntryR1752Async(c, character, frame, keys, ct);
		case 2398:
			return await HandleParadoxRelicDecisionAsync(c, character, frame, keys, ct);
		case 2399:
			return await HandleParadoxNativeHuntAsync(c, character, frame, keys, ct);
		case 2400:
			return await HandleParadoxShortcutMoveAsync(c, character, frame, keys, ct);
		case 1783:
			return await HandleWeiyang(c, character, frame, ct);
		case 1418:
			return await ReturnPreviousVillage(c, character, frame, ct);
		case 462:
		{
			bool flag24 = TownTeleportCn115.TryParseRequest((frame.Length == 45) ? Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false) : Array.Empty<byte>(), out var auraRequest, out var auraFailure);
			uint? num24 = (((frame.Length == 45 && run == null && !c.QuestDungeonMenu && c.QuestTownId.HasValue && (!c.PendingTownTeleport.HasValue || c.PendingTownTeleport.Value.Character == id) && Cn110TownOwnershipR704.Current(c, townOwnerR704)) & flag24) ? _characters.BeginTownTeleportR136(account, id, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), _teleportSkin) : ((uint?)null));
			checked
			{
				if (num24.HasValue)
				{
					uint acceptedCosmetic = num24.GetValueOrDefault();
					c.PendingTownTeleport = (id, acceptedCosmetic);
					await Send(c, 1, 462, TownTeleportCn115.Accepted(), ct);
					if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
					{
						(long, uint)? captured2 = Cn110TownTeleportRetryR60.Capture(c, 36, id);
						if (Cn110TownTeleportRetryR60.Cancel(c, captured2, id))
						{
							_characters.CancelTownTeleportR1737(account, id, acceptedCosmetic);
						}
						_log.Write(ProtocolLogLevel.Warn, "TOWN", $"Rolled back stale C462 ownership character={id}; no cooldown committed", c.ConnectionId);
						return true;
					}
					byte[] array41 = TownTeleportCn115.BuildTownArrival(auraRequest);
					byte[] array42 = Cn115PacketCipher.Transform(keys, 36, array41, encrypt: true);
					byte[] array43 = new byte[13 + array42.Length];
					BinaryPrimitives.WriteUInt16LittleEndian(array43.AsSpan(1), 36);
					BinaryPrimitives.WriteUInt32LittleEndian(array43.AsSpan(3), (uint)array43.Length);
					BinaryPrimitives.WriteUInt16LittleEndian(array43.AsSpan(11), BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
					array42.CopyTo(array43, 13);
					_log.Write(ProtocolLogLevel.Info, "TOWN", $"Accepted C462 aura teleport character={id} destination={auraRequest.Town}/{auraRequest.Area} pos=({auraRequest.X},{auraRequest.Y})", c.ConnectionId);
					return await HandleAsync(c, 36, array43, ct);
				}
				await Send(c, 1, 462, TownTeleportCn115.Rejected(), ct);
				_log.Write(ProtocolLogLevel.Warn, "TOWN", $"Rejected C462 aura teleport parse={auraFailure} length={frame.Length} run={run != null} menu={c.QuestDungeonMenu} town={c.QuestTownId?.ToString() ?? "none"} pending={c.PendingTownTeleport.HasValue}", c.ConnectionId);
				return true;
			}
		}
		case 2262:
			if (frame.Length == 13 && run == null && !c.QuestDungeonMenu && c.QuestTownId.HasValue && !c.PendingTownTeleport.HasValue)
			{
				uint? num23 = _characters.BeginTownTeleportR136(account, id, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), _teleportSkin);
				if (num23.HasValue)
				{
					uint legacyCosmetic = num23.GetValueOrDefault();
					c.PendingTownTeleport = (id, legacyCosmetic);
					await Send(c, 1, op, TownTeleportCn115.Accepted(), ct);
					if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
					{
						(long, uint)? captured = Cn110TownTeleportRetryR60.Capture(c, 36, id);
						if (Cn110TownTeleportRetryR60.Cancel(c, captured, id))
						{
							_characters.CancelTownTeleportR1737(account, id, legacyCosmetic);
						}
						return true;
					}
					await Send(c, 0, 365, TownTeleportCn115.Depart(checked((ushort)id), legacyCosmetic), ct);
				}
			}
			return true;
		default:
			{
				run2 = ((run == null || run.Profile.IsPractice) ? ((PvfQuestObjectives.Run?)null) : new PvfQuestObjectives.Run?(checked(new PvfQuestObjectives.Run((int)run.Profile.Id, run.Profile.Difficulty, (int)run.CurrentRoom.Map.MapId))));
				if (op == 1417 && frame.Length == 29)
				{
					byte[] array2 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					int num4 = BinaryPrimitives.ReadInt32LittleEndian(array2);
					bool flag = run != null && num4 > 0 && ((ReadOnlySpan<byte>)array2.AsSpan(4)).IndexOfAnyExcept((byte)0) < 0;
					if (flag)
					{
						flag = await ReplayStoryMovieWarpR107Async(c, run, num4, null, ct);
					}
					if (flag)
					{
						return true;
					}
					if (num4 > 0 && ((ReadOnlySpan<byte>)array2.AsSpan(4)).IndexOfAnyExcept((byte)0) < 0 && ((run != null && run.Loaded) || (run == null && c.QuestTownId.HasValue)) && (c.QuestObservedCinematics.Count < 512 || c.QuestObservedCinematics.Contains(num4)))
					{
						if (run != null)
						{
							_log.Write(ProtocolLogLevel.Info, "SCENE", $"Movie end quest={run.Profile.Quest} map={run.CurrentRoom.Map.MapId} movie={num4} loaded={run.Loaded}", c.ConnectionId);
						}
						c.QuestObservedCinematics.Add(num4);
						if ((run?.Profile.CinematicAutoExit ?? false) && run.Profile.Quest != 0)
						{
							_characters.RecordTownCinematicR136(account, id, run.Profile.Quest, num4);
						}
						if (run != null)
						{
							await TryStoryMovieWarp(c, character, run, num4, null, ct);
						}
					}
					return true;
				}
				num3 = op;
				// C475 can persist completion before C46. C42 still belongs to the tutorial until town return.
				if (run == null && !c.TutorialReturnSent &&
					((c.TutorialSettlementSent && num3 is 36 or 42) || (c.TutorialConfirmationSaved && num3 == 42)))
				{
					return false;
				}
				if (op == 72 && frame.Length == 29)
				{
					if (run != null && run.Loaded)
					{
						QuestAdventureProfile profile = run.Profile;
						if ((object)profile != null && profile.CinematicScene > 0 && profile.CinematicAutoExit)
						{
							goto IL_1bf4c;
						}
					}
					if (run == null && (object)c.ReturnedQuestCinematic != null)
					{
						goto IL_1bf4c;
					}
				}
				if (op == 72 && frame.Length == 29 && run != null && run.Loaded && run.Clear && !run.Settled)
				{
					QuestAdventureProfile profile2 = run.Profile;
					if ((object)profile2 != null && profile2.IsOdyssey && character.IsOdyssey && Odyssey != null && Settlement != null && Cn115Odyssey.ClearReady(run))
					{
						byte[] array3 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
						if (array3[0] == 1 && array3[1] == 2 && array3[2] <= 1 && ((ReadOnlySpan<byte>)array3.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
						{
							QuestAdventureState questAdventureState = run;
							if (questAdventureState.PendingOdysseyExitRequest == null)
							{
								questAdventureState.PendingOdysseyExitRequest = frame.ToArray();
								SaveDurableStorySoloR319(run);
								SaveDurableOrdinaryPartyR175(run);
							}
						}
						return true;
					}
				}
				if (op == 72 && frame.Length == 29 && ((run != null && run.Settled) || (object)c.PreviousQuestSettlement != null))
				{
					if (run != null && !OwnsOrdinaryPartyMemberR351(c, run))
					{
						return true;
					}
					byte[] request = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					if (request[0] == 1 && request[1] == 5 && request[2] <= 1 && ((ReadOnlySpan<byte>)request.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
					{
						if (run != null && run.Settled && (run.TunerBattle != null || Cn110TunerAdmission.Matches(run.Profile.Id)))
						{
							string tunerReentryDenialReason = GetTunerReentryDenialReason(c, character, run);
							if (tunerReentryDenialReason != null)
							{
								await AbortTunerReentryToTownAsync(c, character, run, tunerReentryDenialReason, sendCrossingFailure: false, ct);
								return true;
							}
							byte[] array2 = Convert.FromHexString("01010500000000000000000000000000");
							await Send(c, 1, 72, array2, ct);
							_log.Write(ProtocolLogLevel.Info, "ENDKEEPER", "Settlement option=5 replied=" + Convert.ToHexString(array2) + "; awaiting C2S 2062", c.ConnectionId);
							return true;
						}
						if (run == null && (object)c.PreviousQuestSettlement != null)
						{
							return true;
						}
					}
					if (request[0] != 1 || request[1] > 3 || request[2] > 1 || ((ReadOnlySpan<byte>)request.AsSpan(3)).IndexOfAnyExcept((byte)0) >= 0)
					{
						_log.Write(ProtocolLogLevel.Warn, "QUEST", $"Ignored unexpected C72 settlement navigation payload={Convert.ToHexString(request)} dungeon={run?.Profile.Id}", c.ConnectionId);
						return true;
					}
					if (request[1] == 3 && _options.SettlementNoticeHex.Length != 0)
					{
						await Send(c, 1, 72, Convert.FromHexString(_options.SettlementNoticeHex), ct);
						return true;
					}
					if (((uint)(request[1] - 1) <= 1u || (request[1] == 0 && (run?.Profile.Ordinary ?? false))) && (request[1] == 2 || (run?.Profile.Ordinary ?? false) || _options.SettlementNextHex.Length != 0) && run != null && run.Settled)
					{
						SaveWeiyang(c, run, closed: true);
						if (run.TunerBattle != null && request[1] == 0 && (run.TunerBattle.Members.Count == 1 || IsPartyLeaderForSettlementExit(c, id, run)))
						{
							QuestAdventureProfile settledProfile = run.Profile;
							byte[] navPlain = OrdinaryNavigation(request[1]);
							Cn110TunerBattle.Participant[] retryPeers = run.TunerBattle.Members.Where((Cn110TunerBattle.Participant m) => m.Connection != c && m.Current && (m.State.Settled || m.State.Clear)).ToArray();
							await Send(c, 1, 72, navPlain, ct);
							if (IsPaidSettlementReplayR240(run) && !ClosePaidDungeonAfterReturnR1770(c, character, run))
							{
								_log.Write(ProtocolLogLevel.Warn, "DUNGEON", "Paid settlement navigation could not close durable recovery", c.ConnectionId);
								return true;
							}
							ReleaseDungeonRecoveryR121(c, character, run);
							ReleaseTunerRecoveryR129(character, run);
							CloseDurableOrdinaryPartyR175(run);
							if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
							{
								return true;
							}
							c.QuestAdventure = null;
							ResetOrdinaryMonsterBaseline(c);
							c.PendingQuestContinuation = null;
							c.PreviousQuestSettlement = null;
							c.QuestDungeonMenu = true;
							c.QuestContinuationRetryRequested = false;
							c.QuestObservedCinematics.Clear();
							await RestoreRetryBag(c, run, character, ct);
							Cn110TunerBattle.Participant[] array4 = retryPeers;
							foreach (Cn110TunerBattle.Participant peer in array4)
							{
								GameConnectionState mc = peer.Connection;
								try
								{
									await Send(mc, 1, 72, navPlain, ct);
									if (IsPaidSettlementReplayR240(peer.State))
									{
										ClosePaidDungeonAfterReturnR1770(mc, peer.Player, peer.State);
									}
									ReleaseDungeonRecoveryR121(mc, peer.Player, peer.State);
									ReleaseTunerRecoveryR129(peer.Player, peer.State);
									CloseDurableOrdinaryPartyR175(peer.State);
									if (!mc.StreamBroken && !mc.Disconnected.IsCancellationRequested && mc.Session.Owns(peer.Identity))
									{
										mc.QuestAdventure = null;
										ResetOrdinaryMonsterBaseline(mc);
										mc.PendingQuestContinuation = null;
										mc.PreviousQuestSettlement = null;
										mc.QuestDungeonMenu = true;
										mc.QuestContinuationRetryRequested = false;
										mc.QuestObservedCinematics.Clear();
										await RestoreRetryBag(mc, peer.State, peer.Player, ct);
									}
								}
								catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
								{
									_log.Write(ProtocolLogLevel.Warn, "TUNER", $"Party retry handoff failed character={peer.Player.Id}: {ex.Message}", mc.ConnectionId);
								}
							}
							byte[] array5 = new byte[45];
							byte[] array6 = Convert.FromHexString(settledProfile.RequestHex);
							array6[4] = settledProfile.Difficulty;
							Cn115PacketCipher.Transform(keys, 16, array6, encrypt: true).CopyTo(array5, 13);
							await TryEnterTuner(c, 16, array5, ct);
							if (c.QuestAdventure == null && Cn110TownOwnershipR704.Current(c, townOwnerR704))
							{
								c.PreviousQuestSettlement = settledProfile;
								RestoreTownPlacement(c, character);
								await Cn115TownQuestRefresh.SendAsync(c, id, character.TownState, _options, ct);
								await Send(c, 0, 36, AdventureStatus(run, settledProfile.Rooms[^1]), ct);
								await Cn115TownQuestRefresh.RestoreUserStateAsync(c, id, ct);
								await MenuTayberrsAsync(c, settledProfile, ct);
								array4 = retryPeers;
								foreach (Cn110TunerBattle.Participant peer in array4)
								{
									GameConnectionState mc = peer.Connection;
									if (mc.QuestAdventure == null && !mc.StreamBroken && !mc.Disconnected.IsCancellationRequested && mc.Session.Owns(peer.Identity))
									{
										try
										{
											mc.PreviousQuestSettlement = settledProfile;
											RestoreTownPlacement(mc, peer.Player);
											await Cn115TownQuestRefresh.SendAsync(mc, peer.Player.Id, peer.Player.TownState, _options, ct);
											await Send(mc, 0, 36, AdventureStatus(peer.State, settledProfile.Rooms[^1]), ct);
											await Cn115TownQuestRefresh.RestoreUserStateAsync(mc, peer.Player.Id, ct);
											await MenuTayberrsAsync(mc, settledProfile, ct);
										}
										catch (Exception ex2) when (ex2 is IOException || (ex2 is OperationCanceledException && !ct.IsCancellationRequested))
										{
											_log.Write(ProtocolLogLevel.Warn, "TUNER", $"Party retry fallback menu failed character={peer.Player.Id}: {ex2.Message}", mc.ConnectionId);
										}
									}
								}
							}
							_log.Write(ProtocolLogLevel.Info, "TUNER", $"In-dungeon retry option={request[1]} dungeon={settledProfile.Id} entered={c.QuestAdventure != null} peers={retryPeers.Length}", c.ConnectionId);
							return true;
						}
						IReadOnlyList<uint> completed = _characters.CompletedQuests(account, id);
						IReadOnlyList<QuestRecord> active = _characters.ActiveQuests(account, id);
						QuestAdventureProfile[] array7 = Profiles.Where((QuestAdventureProfile p) =>
						{
							if (request[1] == 1 && active.Any((QuestRecord q) => q.Id == p.Quest && q.Remaining != 0))
							{
								PvfQuestChain chain2 = _progression.Chain;
								if (chain2 != null && chain2.Follows(p.Quest, run.Profile.Quest, completed))
								{
									return _progression.Chain.CanAccept(character, p.Quest, completed, active);
								}
							}
							return false;
						}).Take(2).ToArray();
						QuestAdventureProfile next = ((array7.Length == 1) ? array7[0] : null);
						c.PreviousQuestSettlement = run.Profile;
						c.PendingQuestContinuation = next;
						byte[] array2 = Convert.FromHexString(((object)next == null) ? _options.SettlementExitHex : _options.SettlementNextHex);
						if (run.Profile.Ordinary)
						{
							byte option = (byte)((run.ParadoxBattle != null) ? 2 : ((run.TunerBattle != null && request[1] != 2) ? 1 : request[1]));
							array2 = OrdinaryNavigation(option);
						}
						await Send(c, 1, 72, array2, ct);
						RestoreTownPlacement(c, character);
						PlaceParadoxReturnTown(c, run);
						if (!run.Profile.Ordinary)
						{
							await Send(c, 0, 36, AdventureStatus(run, run.Profile.Rooms[^1]), ct);
							if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
							{
								return true;
							}
						}
						await Cn115TownQuestRefresh.SendAsync(c, id, character.TownState, _options, ct);
						if (run.Profile.Ordinary)
						{
							await Send(c, 0, 36, AdventureStatus(run, run.Profile.Rooms[^1]), ct);
						}
						await Cn115TownQuestRefresh.RestoreUserStateAsync(c, id, ct);
						if (IsPaidSettlementReplayR240(run) && !ClosePaidDungeonAfterReturnR1770(c, character, run))
						{
							_log.Write(ProtocolLogLevel.Warn, "DUNGEON", "Paid settlement navigation could not close durable recovery", c.ConnectionId);
							return true;
						}
						ReleaseDungeonRecoveryR121(c, character, run);
						ReleaseTunerRecoveryR129(character, run);
						CloseDurableOrdinaryPartyR175(run);
						if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
						{
							return true;
						}
						c.QuestAdventure = null;
						ResetOrdinaryMonsterBaseline(c);
						c.QuestDungeonMenu = false;
						c.QuestContinuationRetryRequested = false;
						c.QuestObservedCinematics.Clear();
						await RestoreRetryBag(c, run, character, ct);
						if (run.ParadoxBattle != null && Cn110TownOwnershipR704.Current(c, townOwnerR704))
						{
							await ShowParadoxTownBoard(c, character, ct);
						}
						bool flag = IsRestoredSeaRoute(run.Profile.Id);
						if (flag)
						{
							byte b = request[1];
							bool flag3 = (uint)b <= 1u;
							flag = flag3;
						}
						if (flag)
						{
							await MenuTayberrsAsync(c, run.Profile, ct);
							if (request[1] == 0 && (run.OrdinaryPartyR175 == null || run.OrdinaryPartyR175.Members.Count <= 1))
							{
								byte[] array8 = new byte[45];
								byte[] array9 = Convert.FromHexString(run.Profile.RequestHex);
								Cn115PacketCipher.Transform(keys, 16, array9, encrypt: true).CopyTo(array8, 13);
								await HandleAsync(c, 16, array8, ct);
							}
						}
						else if (run.TunerBattle != null && request[1] != 2)
						{
							await MenuTayberrsAsync(c, run.Profile, ct);
							if (run.TunerBattle.Members.Count == 1 && request[1] == 0)
							{
								byte[] array10 = new byte[45];
								byte[] array11 = Convert.FromHexString(run.Profile.RequestHex);
								array11[4] = run.Profile.Difficulty;
								Cn115PacketCipher.Transform(keys, 16, array11, encrypt: true).CopyTo(array10, 13);
								await TryEnterTuner(c, 16, array10, ct);
							}
						}
						await FanOutPartySettlementNavigationAsync(c, id, run, request[1], array2, ct);
						_log.Write(ProtocolLogLevel.Info, "QUEST", $"Settlement navigation option={request[1]}; successor={next?.Quest}; town notifications sent", c.ConnectionId);
						return true;
					}
					if (((uint)(request[1] - 1) <= 1u || (request[1] == 0 && (c.PreviousQuestSettlement?.Ordinary ?? false))) && run == null)
					{
						if (request[1] == 2)
						{
							c.PendingQuestContinuation = null;
							c.QuestDungeonMenu = false;
							c.QuestContinuationRetryRequested = false;
						}
						byte[] array12 = Convert.FromHexString(((object)c.PendingQuestContinuation == null) ? _options.SettlementExitHex : _options.SettlementNextHex);
						if (c.PreviousQuestSettlement?.Ordinary ?? false)
						{
							array12 = OrdinaryNavigation(request[1]);
						}
						if (!(c.PreviousQuestSettlement?.Ordinary ?? false))
						{
							await Send(c, 1, 72, array12, ct);
						}
						else
						{
							await ReplayOrdinaryReturnR91Async(c, character, array12, ct);
						}
						return true;
					}
				}
				checked
				{
					switch (op)
					{
					case 132:
					{
						if (frame.Length != 13 || run != null || !c.QuestDungeonMenu)
						{
							return true;
						}
						uint town = c.QuestTownId ?? character.TownId;
						areaId = (c.QuestTownId.HasValue ? c.QuestTownArea : character.AreaId);
						ushort x = (c.QuestTownId.HasValue ? c.QuestTownX : character.X);
						ushort y = (c.QuestTownId.HasValue ? c.QuestTownY : character.Y);
						byte[] array13 = Convert.FromHexString(_options.TutorialAreaHex);
						users = Convert.FromHexString(_options.TutorialAreaUsersHex);
						BinaryPrimitives.WriteUInt16LittleEndian(array13, (ushort)id);
						BinaryPrimitives.WriteUInt32LittleEndian(array13.AsSpan(2), town);
						BinaryPrimitives.WriteUInt32LittleEndian(array13.AsSpan(6), areaId);
						BinaryPrimitives.WriteUInt16LittleEndian(array13.AsSpan(10), x);
						BinaryPrimitives.WriteUInt16LittleEndian(array13.AsSpan(12), y);
						array13[14] = character.TownState;
						BinaryPrimitives.WriteUInt32LittleEndian(users, town);
						BinaryPrimitives.WriteUInt32LittleEndian(users.AsSpan(4), areaId);
						BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(10), (ushort)id);
						array13.AsSpan(10, 5).CopyTo(users.AsSpan(12));
						c.QuestDungeonMenu = false;
						c.PendingQuestContinuation = null;
						c.PreviousQuestSettlement = null;
						c.QuestContinuationRetryRequested = false;
						c.QuestObservedCinematics.Clear();
						c.QuestTownId = town;
						c.QuestTownArea = areaId;
						c.QuestTownX = x;
						c.QuestTownY = y;
						await Send(c, 0, 23, array13, ct);
						await Send(c, 0, 24, users, ct);
						await Send(c, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
						await Cn115TownQuestRefresh.RestoreUserStateAsync(c, id, ct);
						if (c.CompanionTownPartySuspended && AiCompanions != null)
						{
							if (c.AiCompanionDungeonSelectionArmed)
								await AiCompanions.RestoreTownSelectionAsync(c, account, id, ct);
							else
								await AiCompanions.RestoreSuspendedTownPartyAsync(c, ct);
						}
						await RelayPartyMenuAsync(c, id, false, ct);
						_log.Write(ProtocolLogLevel.Info, "TOWN", $"Cancelled dungeon selection with official town sequence; town={town} area={areaId} pos=({x},{y})", c.ConnectionId);
						return true;
					}
					case 15:
					{
						if (frame.Length != 21 || run != null)
						{
							break;
						}
						users = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
						if (ReleasePreviousOtherGroup != null && Cn110CharacterBulk.InTown(c))
						{
							try
							{
								await ReleasePreviousOtherGroup(c, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), users, ct);
							}
							catch (InvalidDataException exRelease)
							{
								_log.Write(ProtocolLogLevel.Warn, "DUNGEON", $"Previous-channel raid release skipped before C15: {exRelease.Message}", c.ConnectionId);
							}
							if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
							{
								return true;
							}
						}
						uint requested = BinaryPrimitives.ReadUInt32LittleEndian(users);
						if (await OpenTrainingRoomAsync(c, character, users, ct))
						{
							return true;
						}
						if (await OpenBoostUpTrainingAsync(c, character, users, ct))
						{
							return true;
						}
						if (((ReadOnlySpan<byte>)users.AsSpan(4)).IndexOfAnyExcept((byte)0) < 0 && Profiles.Any((QuestAdventureProfile p) => p.Id == requested && CanEnterCinematic(p, c, character)))
						{
							if (c.QuestDungeonMenu)
							{
								return true;
							}
							c.QuestDungeonMenu = true;
							c.QuestContinuationRetryRequested = false;
							await EnterDungeonGateAsync(c, character, ct);
							await Send(c, 0, 27, Convert.FromHexString(Profiles.First((QuestAdventureProfile p) => p.Id == requested && CanEnterCinematic(p, c, character)).SelectionHex), ct);
							await SendDungeonUserStateAsync(c, id, ct);
							return true;
						}
						uint num5 = c.QuestTownId ?? character.TownId;
						if (num5 == 238 || num5 == 218)
						{
							c.QuestDungeonMenu = false;
							return true;
						}
						if (Cn115DungeonEntry.IsMenuRequest(users, c.PreviousQuestSettlement?.Id))
						{
							c.QuestDungeonMenu = true;
							c.QuestContinuationRetryRequested = (object)c.PendingQuestContinuation != null && BinaryPrimitives.ReadUInt32LittleEndian(users) == c.PreviousQuestSettlement?.Id;
							await EnterDungeonGateAsync(c, character, ct);
							await Send(c, 0, 27, Convert.FromHexString(Profiles[0].SelectionHex), ct);
							await SendDungeonUserStateAsync(c, id, ct);
							await RelayPartyMenuAsync(c, id, true, ct);
						}
						return true;
					}
					}
					if (op == 16 && frame.Length == 45 && run != null && !run.Loaded && !run.Clear && !run.Settled && run.Profile.Ordinary && !run.Profile.IsWeiyang)
					{
						byte[] array2 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
						if (!(await ReplayOrdinaryEntryR98Async(c, run, array2, id, ct)))
						{
							await ReplayPaidOrdinaryEntryR104Async(c, run, array2, id, ct);
						}
						return true;
					}
					if (op == 16 && frame.Length == 45 && run == null && c.QuestDungeonMenu)
					{
						byte[] request2 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
						selection = Cn115DungeonEntry.Parse(request2, allowLegacyHell: true, OrdinaryProfiles.Any((QuestAdventureProfile p) => p.IsTrainingRoom && p.Id == BinaryPrimitives.ReadUInt32LittleEndian(request2)), allowPractice: true);
						if (!selection.HasValue)
						{
							await RefuseEntryAsync(c, "Unsupported C16 entry shape", ct, 4);
							return true;
						}
						if (await ResumePaidDungeonRecoveryR121Async(c, character, selection.Value, ct))
						{
							return true;
						}
						if (await ResumeSubjugationRestartR122Async(c, character, selection.Value, ct))
						{
							return true;
						}
						if (await ResumeOrdinaryPartyR175Async(c, character, selection.Value, request2, ct))
						{
							return true;
						}
						if (IsRestoredSeaRoute(selection.Value.Dungeon))
						{
							string text;
							try
							{
								text = SeaEntryRefusal(c, character, selection.Value);
							}
							catch (Exception ex3) when ((ex3 is InvalidDataException || ex3 is InvalidOperationException || ex3 is OverflowException) ? true : false)
							{
								text = ex3.Message;
							}
							if (text != null)
							{
								await RefuseEntryAsync(c, $"dungeon={selection.Value.Dungeon} difficulty={selection.Value.Difficulty}: {text}", ct, 4);
								return true;
							}
						}
						wisdomEntry = null;
						Cn115Wisdom wisdom = Wisdom;
						if (!selection.Value.Practice && wisdom != null && selection.Value.Dungeon == wisdom.Catalog.Dungeon && selection.Value.Quest == 0)
						{
							try
							{
								if (Fatigue == null || _inventory == null || _ordinaryRewards == null)
								{
									throw new InvalidDataException("Wisdom services unavailable");
								}
								wisdomEntry = wisdom.Prepare(c, character, selection.Value.Difficulty, Fatigue, Random.Shared, Clock.GetUtcNow());
							}
							catch (InvalidDataException ex4)
							{
								await RefuseEntryAsync(c, $"dungeon={selection.Value.Dungeon} difficulty={selection.Value.Difficulty}: {ex4.Message}", ct, 4);
								return true;
							}
						}
						bool flag10 = Cn110OrdinaryAdmissionWave4.IsTrackedDaily(PvfGameContent.Current, selection.Value) && _characters.ActiveQuests(account, id).Any((QuestRecord q) => q.Id == selection.Value.Quest);
						if (flag10)
						{
							selection = selection.Value with
							{
								Quest = 0
							};
						}
						profile3 = wisdomEntry?.Profile;
						if (profile3 == null && selection.Value.Quest != 0)
						{
							profile3 = Profiles.SingleOrDefault((QuestAdventureProfile p) => p.Id == selection.Value.Dungeon && p.Quest == selection.Value.Quest);
						}
						if ((object)wisdomEntry == null && selection.Value.Mode == 1 && (selection.Value.Quest != 0 || LegacyHell == null || (object)c.PendingQuestContinuation != null))
						{
							return true;
						}
						if ((object)wisdomEntry == null && selection.Value.Quest == 0)
						{
							QuestAdventureProfile[] array14 = Cn110OrdinaryAdmissionWave4.Candidates(OrdinaryProfiles, selection.Value);
							if (selection.Value.Mode == 1)
							{
								array14 = LegacyHell.Available(array14);
							}
							profile3 = PvfMazeSelection.Choose(array14, Random.Shared);
							if (profile3 != null)
							{
								selection = selection.Value with
								{
									Difficulty = Cn110OrdinaryAdmissionWave4.EffectiveDifficulty(profile3, selection.Value.Difficulty)
								};
							}
							if (!selection.Value.Practice && selection.Value.Mode == 0 && (object)profile3 == null)
							{
								profile3 = PvfMazeSelection.ImplicitQuest(Profiles, selection.Value.Dungeon, character.Level, (from q in _characters.ActiveQuests(account, id)
									where q.Remaining != 0
									select q.Id).ToHashSet());
							}
						}
						QuestAdventureProfile questAdventureProfile = (flag10 ? null : c.PendingQuestContinuation);
						if ((object)questAdventureProfile != null && !selection.Value.Practice)
						{
							if (selection.Value.Dungeon != questAdventureProfile.Id || selection.Value.Quest != questAdventureProfile.Quest)
							{
								QuestAdventureProfile previousQuestSettlement = c.PreviousQuestSettlement;
								if ((object)previousQuestSettlement == null || selection.Value.Dungeon != previousQuestSettlement.Id || (selection.Value.Quest != previousQuestSettlement.Quest && (selection.Value.Quest != 0 || !c.QuestContinuationRetryRequested)))
								{
									goto IL_191e9;
								}
							}
							profile3 = questAdventureProfile;
						}
						goto IL_191e9;
					}
					if (op == 37 && frame.Length == 29 && run != null && run.Loaded && !run.Settled && !run.Profile.Ordinary && !run.Profile.IsWeiyang && run.Profile.Quest != 0 && run.Legion == null)
					{
						if (((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false).AsSpan()).IndexOfAnyExcept((byte)0) >= 0)
						{
							return true;
						}
						await ReplayStoryLoadR108Async(c, run, ct);
						return true;
					}
					if (op == 37 && frame.Length == 29 && run != null && run.Loaded && !run.Settled && run.Profile.Ordinary && !run.Profile.IsWeiyang)
					{
						if (((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false).AsSpan()).IndexOfAnyExcept((byte)0) >= 0)
						{
							return true;
						}
						await ReplayOrdinaryLoadR93Async(c, run, ct);
						return true;
					}
					if (op == 37 && frame.Length == 29 && run != null && !run.Loaded)
					{
						if (((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false).AsSpan()).IndexOfAnyExcept((byte)0) >= 0)
						{
							return true;
						}
						if (run.OrdinaryFatigue != null && (OrdinaryFatigue == null || !OrdinaryFatigue.PayLoadedRoom(character, run, Clock.GetUtcNow())))
						{
							_log.Write(ProtocolLogLevel.Warn, "FATIGUE", "Ordinary room load retained: fatigue snapshot changed", c.ConnectionId);
							return true;
						}
						bool wasWarmedBeforeN30 = c.AiCompanionHooksWarmed;
						run.Loaded = true;
						Cn110GroundProjection.Loaded(c, run);
						QuestAdventureState questAdventureState2 = run;
						if (questAdventureState2.OrdinaryClock == null)
						{
							questAdventureState2.OrdinaryClock = Cn110OrdinaryClock.Start(run);
						}
						SaveWeiyang(c, run);
						await Send(c, 1, 37, Convert.FromHexString(run.Profile.LoadingAckHex), ct);
						PvfAbyssRewards.Prepared abyss = run.Abyss;
						if ((object)abyss != null)
						{
							var (op2, y, x) = AbyssNotiOpCodes(run.Profile.Id);
							if (!(run.EndkeeperOmen != null))
							{
								await Send(c, 0, op2, Convert.FromHexString(_options.AbyssPartyStateHex), ct);
								await Send(c, 0, y, Convert.FromHexString(_options.AbyssCounterStateHex), ct);
							}
							else
							{
								await Send(c, 0, op2, Cn115EndkeeperOmen.BuildPartyState(run.EndkeeperOmen, cleared: false), ct);
								await Send(c, 0, y, Cn115EndkeeperOmen.BuildCounterState(run.EndkeeperOmen), ct);
							}
							await Send(c, 0, x, AbyssGradeCn115.Build(abyss.PrimerGrade, abyss.OathGrade), ct);
						}
						bool syncedBeforeN30 = run.AiCompanionsSynced;
						await Send(c, 0, 30, Convert.FromHexString(run.Profile.LoadingResultHex), ct);
						if (!run.AiCompanionsSynced)
						{
							await TrySyncAiCompanionsForActiveDungeonAsync(c, run, ct);
							if (!wasWarmedBeforeN30 && !syncedBeforeN30 && run.AiCompanionsSynced)
							{
								await DispatchColdStartTagDonePulseAsync(c, run, ct);
							}
						}
						if (run.VisitorApcs != null)
						{
							await SendVisitorApcsAsync(c, run, ct);
						}
						if (run.Legion != null)
						{
							await LegionLoadedAsync(c, run, ct);
						}
						if (run.Profile.IsWeiyang && c.WeiyangRecoveryPending)
						{
							c.WeiyangRecoveryPending = false;
							DungeonCharacterLife life = run.Life;
							if ((object)life != null && life.Dead)
							{
								await Send(c, 0, 32, CharacterLifeCn115.State((ushort)id, alive: false, life.X, life.Y), ct);
							}
							foreach (KeyValuePair<ushort, uint[]> death in run.DeathDrops)
							{
								DungeonDropCn115.Drop[] array15 = (from k in death.Value
									where run.Drops[k].Room == run.Room && !run.PickedDrops.Contains(k)
									select run.Drops[k].Drop).ToArray();
								byte[] array16 = run.CurrentRoom.Map.Records.FirstOrDefault((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == death.Key);
								if (array15.Length != 0 && array16 != null)
								{
									await SendGroundDeath(c, run, death.Key, array15, array16, ct);
								}
							}
							if (run.Settled)
							{
								await SendWeiyangSettlement(c, character, run, ct);
							}
							else if (run.Clear)
							{
								await Send(c, 0, 31, Convert.FromHexString(run.Profile.ClearHex), ct);
							}
						}
						else if (!run.Profile.IsWeiyang)
						{
							foreach (KeyValuePair<ushort, uint[]> death2 in run.DeathDrops)
							{
								byte[] array17 = run.CurrentRoom.Map.Records.FirstOrDefault((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == death2.Key);
								if (array17 != null)
								{
									DungeonDropCn115.Drop[] array18 = (from k in death2.Value
										where run.Drops[k].Room == run.Room && run.DropLayers.GetValueOrDefault(k, -1) == run.Layer && !run.PickedDrops.Contains(k)
										select run.Drops[k].Drop).ToArray();
									if (array18.Length != 0)
									{
										await SendGroundDeath(c, run, death2.Key, array18, array17, ct);
									}
								}
							}
						}
						await ReplayBaseDeaths(c, run, ct);
						await Cn110LegacyHellDeaths.ReplayAsync(c, run, (ReadOnlyMemory<byte> packet) => HandleAsync(c, 39, packet, ct), ct);
						await TunerReplayLoaded(c, run, ct);
						Cn110OrdinaryPartyR175 ordinaryPartyR = run.OrdinaryPartyR175;
						if (ordinaryPartyR != null)
						{
							KeyValuePair<(int Room, int Layer, ushort Actor), byte[]>[] array19 = ordinaryPartyR.Deaths.ToArray();
							for (int num4 = 0; num4 < array19.Length; num4 = unchecked(num4 + 1))
							{
								var (tuple3, body) = array19[num4];
								if (tuple3.Item1 == run.Room && tuple3.Item2 == run.Layer && !run.Dead.Contains(tuple3.Item3) && c.QuestAdventure == run && OwnsOrdinaryPartyMemberR351(c, run))
								{
									await TunerReplayDeath(c, body, ct);
								}
							}
						}
						await SendBossEntrance(c, run, ct);
						await StartElevator(c, run, ct);
						if (run.Profile.Graph)
						{
							await TryClear(c, run, ct);
						}
						if (run.TunerBattle != null && run.Clear)
						{
							Cn110TownReturnOwnershipR780.Lease tunerClearOwner = Cn110TownReturnOwnershipR780.Capture(c, run, character.AccountId, character.Id);
							if (run.EndkeeperOmen != null)
								await CommitEndkeeperOmenAsync(c, run, ct);
							if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
							{
								return true;
							}
							if (run.Abyss != null)
							{
								byte[] array21;
								if (run.EndkeeperOmen != null)
								{
									array21 = Cn115EndkeeperOmen.BuildPartyState(run.EndkeeperOmen, cleared: true);
								}
								else
								{
									array21 = new byte[69];
									array21[68] = 1;
								}
								await Send(c, 0, AbyssNotiOpCodes(run.Profile.Id).State, array21, ct);
								if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
								{
									return true;
								}
							}
							await Send(c, 0, 31, Convert.FromHexString(run.Profile.ClearHex), ct);
							if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
							{
								return true;
							}
							if (run.Settled)
							{
								await ReplayOrdinarySettlementR92Async(c, character, run, ct);
								if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
								{
									return true;
								}
							}
						}
						return true;
					}
				}
				if (op == 39 && frame.Length >= 101 && frame.Length <= 525 && (frame.Length - 13) % 8 == 0 && run != null && !run.Loaded && !run.Settled)
				{
					ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false));
					if (!DeferWarpDeath(run, actor, frame))
					{
						DeferBaseDeath(c, run, actor, frame);
					}
					return true;
				}
				if (op == 39 && frame.Length >= 101 && frame.Length <= 525 && (frame.Length - 13) % 8 == 0 && run != null && run.Loaded && !run.Settled)
				{
					ushort monster = 0;
					try
					{
					users = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					monster = BinaryPrimitives.ReadUInt16LittleEndian(users);
					QuestTournamentRun tournament = run.Tournament;
					if (tournament != null && !run.Dead.Contains(monster) && (tournament.CompletedRounds >= 4 || QuestTournamentRun.Actors(run)[tournament.CompletedRounds].Entity != monster))
					{
						return true;
					}
					QuestAdventureRoom room = run.CurrentRoom;
					byte[] actorRecord = room.Map.Records.FirstOrDefault((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == monster) ?? run.Legion?.DynamicDeathRecord(run, monster);
					if (actorRecord == null && (DeferWarpDeath(run, monster, frame) || DeferBaseDeath(c, run, monster, frame)))
					{
						return true;
					}
					QuestSceneVisit sceneVisit = room.SceneVisit;
					if ((object)sceneVisit != null && !run.ReturnedWarps.Contains(run.Room) && actorRecord != null && sceneVisit.ReturnDeaths.Contains(BinaryPrimitives.ReadUInt32LittleEndian(actorRecord.AsSpan(8))))
					{
						return true;
					}
					if (actorRecord == null)
					{
						if (IsLocalDynamicDeathCandidate(run, id, monster))
						{
							await Send(c, 0, 38, MonsterDeathCn115.Build(monster, Convert.FromHexString(_options.MonsterDeathTrailerHex)), ct);
							_log.Write(ProtocolLogLevel.Debug, "COMBAT", $"Confirmed dynamic/summoned actor death dungeon={run.Profile.Id} room={run.Room} monster={monster} body={users.Length}; no combat reward", c.ConnectionId);
							return true;
						}
						_log.Write(ProtocolLogLevel.Warn, "COMBAT", $"Rejected quest death dungeon={run.Profile.Id} room={run.Room} monster={monster} body={users.Length}; unknown current-room target", c.ConnectionId);
						return true;
					}
					LegacyHellRun legacyHell = run.LegacyHell;
					if (legacyHell != null && !legacyHell.AllowsDeath(run, actorRecord))
					{
						Cn110LegacyHellDeaths.Defer(run, actorRecord, frame);
						return true;
					}
					WisdomRun wisdom2 = run.Wisdom;
					if ((object)wisdom2 != null && !wisdom2.Waves.AllowsDeath(run, actorRecord))
					{
						return true;
					}
					if (run.Legion != null)
					{
						if (Legions != null)
						{
							await Legions.MonsterDiedAsync(c, run, monster, actorRecord, ct);
						}
						return true;
					}
					bool syncedBeforeN30 = !run.Dead.Contains(monster);
					List<DungeonDropCn115.Drop> dropped = new List<DungeonDropCn115.Drop>();
					areaId = BinaryPrimitives.ReadUInt32LittleEndian(actorRecord.AsSpan(8));
					if (!syncedBeforeN30 && run.DeathDrops.TryGetValue(monster, out uint[] value))
					{
						dropped.AddRange(from k in value
							where !run.PickedDrops.Contains(k)
							select run.Drops[k].Drop);
					}
					if (room.NonBlockingEntities.Contains(monster))
					{
						flag8 = !run.Profile.IsBoostUpTraining;
						if (flag8)
						{
							flag8 = (uint)(actorRecord[13] - 5) > 3u;
						}
						int num6;
						if (flag8 && run.Profile.HuntMonster != 0 && run.Profile.HuntMonster == areaId && room.ClearSignalEntities.Contains(monster) && run2.HasValue)
						{
							PvfQuestObjectives.Run valueOrDefault2 = run2.GetValueOrDefault();
							num6 = ((_runtime?.Monster(character, valueOrDefault2, SaturateInt32(areaId), $"{run.RunId}:{run.Room}:{run.Layer}:{monster}") ?? false) ? 1 : 0);
						}
						else
						{
							num6 = 0;
						}
						bool storyHuntChanged = (byte)num6 != 0;
						flag8 = syncedBeforeN30 && run.Profile.CheckpointTargets.Length != 0 && room.ClearSignalEntities.Contains(monster);
						if (flag8)
						{
							flag8 = (uint)(actorRecord[13] - 5) > 4u;
						}
						if (flag8 && run2.HasValue)
						{
							PvfQuestObjectives.Run valueOrDefault3 = run2.GetValueOrDefault();
							storyHuntChanged |= _runtime?.CheckpointRetired(character, valueOrDefault3, run.Profile.Quest, SaturateInt32(areaId), room.Map.Prefix[0], room.Map.Prefix[1]) ?? false;
						}
						if (syncedBeforeN30)
						{
							QuestElevator elevator = room.Elevator;
							if ((object)elevator != null && elevator.ControlMonster == areaId)
							{
								byte[] array2 = run.CurrentElevator?.Complete();
								if (array2 != null)
								{
									await Send(c, 0, 254, array2, ct);
									_log.Write(ProtocolLogLevel.Info, "ELEVATOR", $"quest={run.Profile.Quest} map={room.Map.MapId} control retired counter={array2[0]} state={array2[1]}", c.ConnectionId);
								}
							}
						}
						run.Dead.Add(monster);
						SaveDurablePaidRecoveryR159(run);
						SaveDurableOrdinarySoloR302(run);
						SaveDurableStorySoloR319(run);
						SaveTournamentR254(run);
						SaveBoostUpR246(run);
						SaveDurableTunerR167(run);
						SaveDurableOrdinaryPartyR175(run);
						if (syncedBeforeN30)
						{
							SaveWeiyang(c, run);
						}
						await Send(c, 0, 38, MonsterDeathCn115.Build(monster, Convert.FromHexString(_options.MonsterDeathTrailerHex)), ct);
						_log.Write(ProtocolLogLevel.Info, "SCENE", $"Retired published actor quest={run.Profile.Quest} map={room.Map.MapId} actor={monster} template={areaId} first={syncedBeforeN30}; no combat reward", c.ConnectionId);
						// This branch exits before combat fan-out. Retire the same scene actor
						// on the other clients, still without granting a kill or a drop.
						if (syncedBeforeN30 && run.OrdinaryPartyR175 != null)
							await OrdinaryPartyShareDeathR175(run, monster, users, ct);
						if (syncedBeforeN30 && run.TunerBattle != null)
							await TunerShareDeath(run, monster, users, ct);
						if (room.ClearSignalEntities.Contains(monster) && Cn115CheckpointQuests.CapturedActor(areaId) && _progression.Chain?.Objective(run.Profile.Quest) is PvfQuestObjectives.Checkpoints checkpoints && Cn115CheckpointQuests.Verified(run.Profile.Quest, checkpoints))
						{
							uint num7 = Cn115CheckpointQuests.ProgressMask(run.Profile.Quest, checkpoints);
							QuestRecord questRecord = _progression.VisibleActive(character.AccountId, character.Id).SingleOrDefault((QuestRecord q) => q.Id == run.Profile.Quest);
							if ((object)questRecord != null && (questRecord.Remaining & ~num7) == 0)
							{
								await Send(c, 1, 33, QuestTriggerCn115.BuildResponse(questRecord.Id, questRecord.Remaining, Convert.FromHexString(_options.QuestProgressTrailerHex)), ct);
							}
						}
						else if (storyHuntChanged)
						{
							await _progression.SendProgressAsync(c, character, ct);
							if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
							{
								return true;
							}
						}
						await TryClear(c, run, ct);
						if (run.DeferredLayerMove && !run.Clear)
						{
							await MoveLayer(c, run, ct);
						}
						await ResumeAuthoredWarp(c, run, ct);
						return true;
					}
					QuestMaterialPlan materialPlan = null;
					if (syncedBeforeN30 && !run.Profile.IsPractice && !run.Profile.IsBoostUpTraining && (run.Profile.CinematicScene <= 0 || !run.Profile.CinematicAutoExit) && (run.Profile.Ordinary || run.Profile.Graph) && _ordinaryRewards != null)
					{
						PvfQuestObjectives.Run run3 = default;
						int num8;
						if (_runtime != null)
						{
							if (run2.HasValue)
							{
								run3 = run2.GetValueOrDefault();
								num8 = 1;
							}
							else
							{
								num8 = 0;
							}
						}
						else
						{
							num8 = 0;
						}
						flag8 = (byte)num8 != 0;
						if (flag8)
						{
							flag8 = (uint)(actorRecord[13] - 5) > 4u;
						}
						uint experience;
						byte b2;
						AdventureCheckpoint adventureCheckpoint;
						{
							if (flag8)
							{
								if (!run.PendingMaterialRolls.TryGetValue(monster, out QuestMaterialRoll[] value2))
								{
									QuestMaterialRoll[] array22 = (run.PendingMaterialRolls[monster] = _runtime.RollMaterials(character, run3, SaturateInt32(areaId), Random.Shared));
									value2 = array22;
								}
								materialPlan = _runtime.PlanMaterials(character, value2);
							}
							experience = 0u;
							if (!run.Profile.DisableExperience && (object)run.Abyss == null && character.Level < 115)
							{
								uint num9 = _ordinaryRewards.Experience(actorRecord[12]);
								uint num10 = num9;
								if (!run.Profile.IsWeiyang && Settlement != null)
								{
									try
									{
										num10 = Settlement.MonsterExperience(num9, run.Profile, character.AccountId);
									}
									catch (OverflowException exExp)
									{
										_log.Write(ProtocolLogLevel.Error, "COMBAT", $"Saturated monster experience overflow dungeon={run.Profile.Id} room={run.Room} monster={monster}: {exExp}", c.ConnectionId);
										num10 = num9;
									}
								}
								long maxExp = _rewards.MaximumExperience(115);
								long remainingExp = (character.Experience >= maxExp) ? 0L : ((character.Experience < 0L) ? maxExp : (maxExp - character.Experience));
								experience = (uint)Math.Min((long)num10, remainingExp);
							}
							Cn110TournamentRounds.Plan plan;
							try
							{
								plan = Cn110TournamentRounds.Prepare(run, character, experience, _rewards, Fatigue, Clock.GetUtcNow());
							}
							catch (OverflowException exTourney)
							{
								_log.Write(ProtocolLogLevel.Error, "COMBAT", $"Isolated tournament round prepare overflow dungeon={run.Profile.Id} room={run.Room} monster={monster}: {exTourney}", c.ConnectionId);
								plan = new Cn110TournamentRounds.Plan(0u, null);
							}
							experience = SaturateAdd(experience, plan.BonusExperience);
							b2 = Math.Min((byte)115, _rewards.Level(SaturateAdd(character.Experience, experience)));
							if (b2 > _options.SupportedTownMaximumLevel)
							{
								throw new InvalidDataException("Ordinary rewards exceed configured character restore range");
							}
							ushort dropOwner = SaturateUInt16(id);
							if (run.PendingDeathDrops.TryGetValue(monster, out DungeonDropCn115.Drop[] value3))
							{
								dropped.AddRange(value3);
							}
							else
							{
								bool flag11 = IsRestoredSeaRoute(run.Profile.Id) && !run.Profile.IsPractice && actorRecord[13] <= 3;
								IReadOnlyList<PvfOrdinaryRewards.Reward> source;
								try
								{
									if (flag11)
									{
										source = _ordinaryRewards.Roll(areaId, actorRecord[12], actorRecord[13], run.Profile.Difficulty, run.Profile.BasisLevel, run.Profile.Id, Random.Shared, includeItems: false, !run.Profile.ExcludeGoldDrop, character, run.FrozenAccess?.DropRates);
									}
									else
									{
										source = ((!run.Profile.DisableDrop && !run.Profile.IsWeiyang && (object)run.Abyss == null && (object)run.Wisdom == null) ? _ordinaryRewards.Roll(areaId, actorRecord[12], actorRecord[13], run.Profile.Difficulty, run.Profile.BasisLevel, run.Profile.Id, Random.Shared, includeItems: true, !run.Profile.ExcludeGoldDrop, character, run.FrozenAccess?.DropRates) : Array.Empty<PvfOrdinaryRewards.Reward>());
									}
								}
								catch (OverflowException exRoll)
								{
									_log.Write(ProtocolLogLevel.Error, "COMBAT", $"Isolated ordinary drop roll overflow dungeon={run.Profile.Id} room={run.Room} monster={monster}: {exRoll}", c.ConnectionId);
									source = Array.Empty<PvfOrdinaryRewards.Reward>();
								}
								List<PvfOrdinaryRewards.Reward> list = source.ToList();
								if (!run.Profile.DisableDrop)
								{
									LegacyHellRun legacyHell2 = run.LegacyHell;
									if (legacyHell2 != null && legacyHell2.Reward(run, actorRecord))
									{
										try
										{
											list.AddRange(LegacyHell.Rewards.Roll(run.Profile, legacyHell2.Selection.Mode, legacyHell2.Rolls, Random.Shared));
										}
										catch (OverflowException exHell)
										{
											_log.Write(ProtocolLogLevel.Error, "COMBAT", $"Isolated legacy hell drop roll overflow dungeon={run.Profile.Id} room={run.Room} monster={monster}: {exHell}", c.ConnectionId);
										}
									}
								}
								foreach (PvfOrdinaryRewards.Reward item5 in list)
								{
									bool flag12 = item5.Item != 0 && (object)_inventory.Rule(item5.Item) != null;
									uint num11 = ((!flag12) ? 1u : item5.Count);
									for (ulong num12 = 0uL; num12 < num11; num12++)
									{
										byte[] array24 = ((item5.Item == 0) ? new byte[212] : _inventory.NewGroundState(item5.Item, flag12 ? 1u : item5.Count));
										if (item5.Item == 0)
										{
											BinaryPrimitives.WriteUInt32LittleEndian(array24.AsSpan(6), item5.Count);
										}
										dropped.Add(new DungeonDropCn115.Drop(AllocateOrdinaryDropKey(c, run), array24, 0u, dropOwner, dropOwner));
									}
								}
								if (flag11)
								{
									byte[][] array25;
									try
									{
										array25 = (SeaGroundRewards?.Invoke(run.Profile.Id) ?? throw new InvalidDataException("Missing authored Sea ground rewards")).Roll(areaId, actorRecord[13], run.Profile.Difficulty, Random.Shared, character);
									}
									catch (OverflowException exSea)
									{
										_log.Write(ProtocolLogLevel.Error, "COMBAT", $"Isolated sea drop roll overflow dungeon={run.Profile.Id} room={run.Room} monster={monster}: {exSea}", c.ConnectionId);
										array25 = Array.Empty<byte[]>();
									}
									foreach (byte[] core in array25)
									{
										dropped.Add(new DungeonDropCn115.Drop(AllocateOrdinaryDropKey(c, run), core, 0u, dropOwner, dropOwner));
									}
								}
								if (!run.Profile.DisableDrop)
								{
									WeiyangRunInfo weiyang = run.Weiyang;
									if ((object)weiyang != null)
									{
										Cn115WeiyangLoot cn115WeiyangLoot = _weiyang?.Loot;
										if (cn115WeiyangLoot != null)
										{
											byte[][] array25;
											try
											{
												array25 = cn115WeiyangLoot.Generate(weiyang, actorRecord);
											}
											catch (OverflowException exWeiyang)
											{
												_log.Write(ProtocolLogLevel.Error, "COMBAT", $"Isolated Weiyang loot overflow dungeon={run.Profile.Id} floor={weiyang.Floor} room={run.Room} monster={monster}: {exWeiyang}", c.ConnectionId);
												array25 = Array.Empty<byte[]>();
											}
											foreach (byte[] core2 in array25)
											{
												dropped.Add(new DungeonDropCn115.Drop(AllocateOrdinaryDropKey(c, run), core2, 0u, dropOwner, dropOwner));
											}
										}
									}
								}
								PvfAbyssRewards.Prepared abyss2 = run.Abyss;
								if ((object)abyss2 != null && areaId == abyss2.Boss)
								{
									byte[][] array25 = abyss2.Cores;
									foreach (byte[] core3 in array25)
									{
										dropped.Add(new DungeonDropCn115.Drop(AllocateOrdinaryDropKey(c, run), core3, 0u, dropOwner, dropOwner));
									}
								}
								WisdomRun wisdom3 = run.Wisdom;
								if ((object)wisdom3 != null && areaId == wisdom3.FinalMonster)
								{
									byte[][] array25 = wisdom3.Cores;
									foreach (byte[] source2 in array25)
									{
										dropped.Add(new DungeonDropCn115.Drop(AllocateOrdinaryDropKey(c, run), source2.ToArray(), 0u, dropOwner, dropOwner));
									}
								}
								run.PendingDeathDrops[monster] = dropped.ToArray();
							}
							adventureCheckpoint = (run.Profile.IsWeiyang ? run.Checkpoint(closed: false, (QuestAdventureState questAdventureState5) =>
							{
								questAdventureState5.MonsterExperience = SaturateAdd(questAdventureState5.MonsterExperience, experience);
								byte b3 = actorRecord[13];
								if ((b3 < 5 || b3 > 9) ? true : false)
								{
									questAdventureState5.MonsterKills = SaturateAdd(questAdventureState5.MonsterKills, 1u);
								}
								if (actorRecord[13] == 3)
								{
									questAdventureState5.BossExperience = SaturateAdd(questAdventureState5.BossExperience, experience);
									questAdventureState5.BossKills = SaturateAdd(questAdventureState5.BossKills, 1u);
								}
								foreach (DungeonDropCn115.Drop item6 in dropped)
								{
									questAdventureState5.Drops[item6.Key] = (questAdventureState5.Room, item6);
								}
								questAdventureState5.DeathDrops[monster] = dropped.Select((DungeonDropCn115.Drop d) => d.Key).ToArray();
								questAdventureState5.Dead.Add(monster);
							}) : null);
							if (!_inventory.ApplyOrdinaryReward(character, $"ordinary:{run.RunId}:kill:{monster}", experience, b2, 0u, null, adventureCheckpoint, materialPlan, plan.NextRoundFatigue))
							{
								if (run.Profile.IsWeiyang)
								{
									c.QuestAdventure = _weiyang.Restore(character);
								}
								return true;
							}
							Cn110TournamentRounds.Committed(run, plan);
						}
						if ((object)adventureCheckpoint != null)
						{
							run.Revision++;
						}
						{
							character = character with
							{
								Experience = SaturateAdd(character.Experience, experience),
								Level = b2
							};
							run.MonsterExperience = SaturateAdd(run.MonsterExperience, experience);
							if (actorRecord[13] == 3)
							{
								run.BossExperience = SaturateAdd(run.BossExperience, experience);
							}
							AiCompanions?.OnLeaderMonsterKill(character, run, monster, SaturateInt32(areaId), actorRecord[12], actorRecord[13]);
							foreach (DungeonDropCn115.Drop item7 in dropped)
							{
								run.Drops[item7.Key] = (run.Room, item7);
								run.DropLayers[item7.Key] = run.Layer;
							}
							run.DeathDrops[monster] = dropped.Select((DungeonDropCn115.Drop d) => d.Key).ToArray();
							run.PendingDeathDrops.Remove(monster);
							run.PendingMaterialRolls.Remove(monster);
						}
					}
					run.Dead.Add(monster);
					bool flag3 = syncedBeforeN30;
					if (flag3)
					{
						byte b = actorRecord[13];
						bool flag7 = ((b < 5 || b > 9) ? true : false);
						flag3 = flag7;
					}
					if (flag3)
					{
						run.MonsterKills = SaturateAdd(run.MonsterKills, 1u);
						if (actorRecord[13] == 3)
						{
							run.BossKills = SaturateAdd(run.BossKills, 1u);
						}
					}
					SaveDurablePaidRecoveryR159(run);
					SaveDurableOrdinarySoloR302(run);
					SaveDurableStorySoloR319(run);
					SaveTournamentR254(run);
					SaveBoostUpR246(run);
					SaveDurableTunerR167(run);
					SaveDurableOrdinaryPartyR175(run);
					if (syncedBeforeN30)
					{
						QuestTournamentRun tournament2 = run.Tournament;
						if (tournament2 != null)
						{
							tournament2.CompletedRounds++;
						}
					}
					SaveTournamentR254(run);
					bool wasWarmedBeforeN30 = false;
					flag8 = syncedBeforeN30 && !run.Profile.IsBoostUpTraining;
					if (flag8)
					{
						flag8 = (uint)(actorRecord[13] - 5) > 3u;
					}
					if (flag8 && run2.HasValue)
					{
						PvfQuestObjectives.Run valueOrDefault4 = run2.GetValueOrDefault();
						byte[] array26 = room.Map.Records.Single((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == monster);
						wasWarmedBeforeN30 = _runtime?.Monster(character, valueOrDefault4, BinaryPrimitives.ReadInt32LittleEndian(array26.AsSpan(8)), $"{run.RunId}:{run.Room}:{run.Layer}:{monster}") ?? false;
					}
					await SendGroundDeath(c, run, monster, dropped, actorRecord, ct);
					if (syncedBeforeN30)
					{
						await FanoutSubjugationDeathR120Async(c, run, monster, dropped, actorRecord, ct);
					}
					await ReplayOrdinaryKillProjectionR97Async(c, character, run, syncedBeforeN30, ct);
					await ReplayOrdinaryClearR99Async(c, run, syncedBeforeN30, ct);
					await ReplayStoryClearR113Async(c, run, syncedBeforeN30, ct);
					if (syncedBeforeN30)
					{
						QuestBossEntrance bossEntrance = run.Profile.BossEntrance;
						if ((object)bossEntrance != null && bossEntrance.Monster == areaId)
						{
							await SendBossEntrance(c, run, ct);
						}
					}
					await AutoPickupAsync(c, run, character, dropped, ct);
					await ClearWisdom(c, run, ct);
					LegacyHellRun clearedHell = run.LegacyHell;
					if (clearedHell != null && !clearedHell.ClearSent && clearedHell.Cleared(run))
					{
						Cn110TownReturnOwnershipR780.Lease tunerClearOwner = Cn110TownReturnOwnershipR780.Capture(c, run, character.AccountId, character.Id);
						if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
						{
							return true;
						}
						await Send(c, 0, 777, Array.Empty<byte>(), ct);
						if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
						{
							return true;
						}
						clearedHell.ClearSent = true;
					}
					if ((object)materialPlan != null)
					{
						if (materialPlan.BagFull)
						{
							_log.Write(ProtocolLogLevel.Warn, "QUEST", "Quest material bag full; kill committed, materials and objective remain pending", c.ConnectionId);
						}
						else if (materialPlan.Grant.NewItems.Length + materialPlan.Grant.Updates.Length > 0)
						{
							await _inventory.SendBagsAsync(c, character, ct);
						}
						wasWarmedBeforeN30 |= _runtime.RefreshCollections(character);
					}
					if (syncedBeforeN30 && (object)run.Abyss == null && !run.Profile.DisableExperience && (run.Profile.Ordinary || run.Profile.Graph) && _ordinaryRewards != null)
					{
						await _progression.SendExperienceAsync(c, character, ct);
					}
					if (wasWarmedBeforeN30)
					{
						await _progression.SendProgressAsync(c, character, ct);
					}
					if (syncedBeforeN30 && run.TunerBattle != null)
					{
						await TunerShareDeath(run, monster, users, ct);
					}
					if (syncedBeforeN30 && run.OrdinaryPartyR175 != null)
					{
						await OrdinaryPartyShareDeathR175(run, monster, users, ct);
					}
					bool flag13 = RoomClear(run);
					_log.Write(ProtocolLogLevel.Info, "COMBAT", $"Quest death dungeon={run.Profile.Id} room={run.Room} monster={monster} body={users.Length} first={syncedBeforeN30} clear={flag13}", c.ConnectionId);
					if ((!syncedBeforeN30 & flag13) && run.TryRecoverStoryRoom(monster, Clock.GetUtcNow()))
					{
						_log.Write(ProtocolLogLevel.Warn, "DUNGEON", $"Resync cleared room dungeon={run.Profile.Id} quest={run.Profile.Quest} room={run.Room} actor={monster} generation={run.RoomGeneration}", c.ConnectionId);
						await InstallRoom(c, run, ct, 0, null, forceFull: true);
						return true;
					}
					await Cn110LegacyHellDeaths.ReplayAsync(c, run, (ReadOnlyMemory<byte> packet) => HandleAsync(c, 39, packet, ct), ct);
					await TryClear(c, run, ct);
					await FanoutSubjugationClearR120Async(c, run, ct);
					if (run.DeferredLayerMove && !run.Clear)
					{
						await MoveLayer(c, run, ct);
					}
					await ResumeAuthoredWarp(c, run, ct);
					return true;
					}
					catch (OverflowException exOverflow)
					{
						_log.Write(ProtocolLogLevel.Error, "COMBAT", $"Isolated op=39 OverflowException dungeon={run.Profile.Id} room={run.Room} layer={run.Layer} monster={monster}: {exOverflow}", c.ConnectionId);
						return true;
					}
				}
				if (op == 43 && run != null && run.Loaded && _inventory != null && (_ordinaryRewards != null || run.Drops.Count > 0 || run.PlayerDrops.Count > 0))
				{
					if (frame.Length != 37)
					{
						_log.Write(ProtocolLogLevel.Warn, "DUNGEON", $"Pickup C43 ignored: unexpected frameLen={frame.Length} run={run.RunId}", c.ConnectionId);
						return true;
					}
					uint? num14 = DungeonDropCn115.PickupKey(Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false));
					if (num14.HasValue)
					{
						await PickupGroundAsync(c, run, character, num14.Value, acknowledge: true, ct);
					}
					else
					{
						_log.Write(ProtocolLogLevel.Warn, "DUNGEON", "Pickup C43 rejected: invalid pickup key run=" + run.RunId, c.ConnectionId);
						await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
					}
					return true;
				}
				if (op == 45 && frame.Length == 141 && run != null && !run.Loaded && !run.Clear && !run.Settled && run.Profile.UsesGraph && !run.Profile.Ordinary && !run.Profile.IsWeiyang && run.Profile.Quest != 0 && run.Legion == null)
				{
					byte[] request3 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					if (await ReplayStorySceneVisitR112Async(c, run, request3, ct))
					{
						return true;
					}
				}
				if (op == 45 && frame.Length == 141 && run != null && !run.Loaded && !run.Clear && !run.Settled && run.Profile.UsesGraph && !run.Profile.Ordinary && !run.Profile.IsWeiyang && run.Profile.Quest != 0 && run.Legion == null)
				{
					byte[] request4 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					if (await ReplayStoryLayerMoveR111Async(c, run, request4, ct))
					{
						return true;
					}
				}
				if (op == 45 && frame.Length == 141 && run != null && !run.Loaded && !run.Clear && !run.Settled && run.Profile.UsesGraph && !run.Profile.Ordinary && !run.Profile.IsWeiyang && run.Profile.Quest != 0 && run.Legion == null)
				{
					byte[] request5 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					if (await ReplayStoryGraphRoomMoveR110Async(c, run, request5, ct))
					{
						return true;
					}
				}
				if (op == 45 && frame.Length == 141 && run != null && !run.Loaded && !run.Clear && !run.Settled && run.Profile.UsesGraph)
				{
					byte[] move = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					if (await ReplayStoryMovieWarpR107Async(c, run, null, move, ct))
					{
						return true;
					}
				}
				if (op == 45 && frame.Length == 141 && run != null && !run.Loaded && !run.Clear && !run.Settled && run.Profile.UsesGraph)
				{
					byte[] request6 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					if (await ReplayExternalSceneR106Async(c, run, request6, ct))
					{
						return true;
					}
				}
				if (op == 45 && frame.Length == 141 && run != null && !run.Loaded && !run.Clear && !run.Settled && run.Profile.Ordinary && run.Profile.UsesGraph && !run.Profile.IsWeiyang)
				{
					byte[] array2 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					if (await ReplaySceneVisitR105Async(c, run, array2, ct))
					{
						return true;
					}
					if (await ReplayLayerMoveR96Async(c, run, array2, ct))
					{
						return true;
					}
					await ReplayGraphRoomMoveR95Async(c, run, array2, ct);
					return true;
				}
				if (op == 45 && frame.Length == 141 && run != null && run.Loaded && !run.Clear && run.Profile.UsesGraph)
				{
					byte[] request7 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					QuestAdventureRoom source3 = run.Profile.Rooms[run.Room];
					if (await TryStoryMovieWarp(c, character, run, null, request7, ct))
					{
						return true;
					}
					if (request7[10] != 0)
					{
						bool flag3 = request7[10] == 1 && request7[0] == source3.Map.Prefix[0] && request7[1] == source3.Map.Prefix[1];
						if (flag3)
						{
							flag3 = await MoveLayer(c, run, ct, request7);
						}
						if (!flag3)
						{
							await RejectMoveMapAsync(c, ct, "layer-move-rejected", run, request7);
						}
						return true;
					}
					if (source3.ReturnToBase && !run.ReturnedScenes.Contains(run.Room) && (run.Layer >= 0 || !source3.ConditionalLayerEntry))
					{
						await RejectMoveMapAsync(c, ct, "return-to-base-pending", run, request7);
						return true;
					}
					if (source3.Layers.Length != 0 && run.Layer < source3.Layers.Length - 1 && !source3.ReturnToBase && (run.Layer >= 0 || !source3.ConditionalLayerEntry) && source3.Map.Records.All((byte[] r) => source3.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))
					{
						await RejectMoveMapAsync(c, ct, "layers-incomplete", run, request7);
						return true;
					}
					int num4 = Array.FindIndex(run.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == request7[0] && r.Map.Prefix[1] == request7[1]);
					QuestBossEntrance bossEntrance2 = run.Profile.BossEntrance;
					if ((object)bossEntrance2 != null && bossEntrance2.X == request7[0] && bossEntrance2.Y == request7[1] && !BossEntranceReady(run))
					{
						await RejectMoveMapAsync(c, ct, "boss-entrance-locked", run, request7);
						return true;
					}
					if (await MoveSceneVisit(c, run, num4, ct))
					{
						return true;
					}
					if ((run.VisitingWarpRoom.HasValue && !run.ReturnedWarps.Contains(run.VisitingWarpRoom.Value)) || ((object)source3.SceneVisit != null && !run.ReturnedWarps.Contains(run.Room)))
					{
						await RejectMoveMapAsync(c, ct, "scene-visit-unreturned", run, request7);
						return true;
					}
					int num15 = request7[0] - source3.Map.Prefix[0];
					int num16 = request7[1] - source3.Map.Prefix[1];
					(int, int, int) tuple4;
					switch (num15)
					{
					case -1:
						if (num16 == 0)
						{
							tuple4 = (4, 1, 0);
							break;
						}
						goto default;
					case 1:
						if (num16 == 0)
						{
							tuple4 = (1, 4, 1);
							break;
						}
						goto default;
					case 0:
						if (num16 != -1)
						{
							if (num16 == 1)
							{
								tuple4 = (8, 2, 3);
								break;
							}
							goto default;
						}
						tuple4 = (2, 8, 2);
						break;
					default:
						tuple4 = (0, 0, 0);
						break;
					}
					(int, int, int) tuple5 = tuple4;
					int item = tuple5.Item1;
					int item2 = tuple5.Item2;
					int item3 = tuple5.Item3;
					bool flag14 = source3.WarpTargets.Any((int[] cell) => cell[0] == request7[0] && cell[1] == request7[1]);
					if (num4 < 0)
					{
						await RejectMoveMapAsync(c, ct, "target-cell-not-found", run, request7);
						return true;
					}
					if (!RoomClear(run))
					{
						LegionBattle legion = run.Legion;
						if (legion == null || !legion.Rules.MoveWithEnemies)
						{
							if (!flag14 || !DeferAuthoredWarp(c, run, frame))
							{
								await RejectMoveMapAsync(c, ct, "room-not-clear", run, request7);
							}
							return true;
						}
					}
					if (!flag14 && (item == 0 || (source3.Doors & item) == 0 || (run.Profile.Rooms[num4].Doors & item2) == 0))
					{
						await RejectMoveMapAsync(c, ct, "no-door-or-warp", run, request7);
						return true;
					}
					QuestAutoMove autoMove = source3.AutoMove;
					short[] array27 = (((object)autoMove == null || autoMove.X != request7[0] || autoMove.Y != request7[1]) ? null : new short[2] { autoMove.PositionX, autoMove.PositionY });
					if (run.Legion != null)
					{
						await MoveLegionAsync(c, run, num4, flag14 ? ((byte?)null) : new byte?((byte)item3), MoveMapCn115.Placement(request7), ct);
						return true;
					}
					byte[] nativePlacement = ((flag14 && array27 == null) ? RequestPlacement(request7) : null);
					run.EntryDirection = (flag14 ? ((byte?)null) : new byte?((byte)item3));
					run.Room = num4;
					byte layered = ((run.Layer >= 0) ? ((byte)1) : ((byte)0));
					RememberGraphRoomMoveR95(run, num4, layered, array27, nativePlacement);
					RememberStoryGraphRoomMoveR110(run, num4, layered, array27, nativePlacement);
					await InstallRoom(c, run, ct, layered, array27, forceFull: false, nativePlacement);
					return true;
				}
				if (op == 45 && frame.Length == 141 && run != null && !run.Loaded && !run.Clear && !run.Settled && !run.Profile.UsesGraph && !run.Profile.Ordinary && !run.Profile.IsWeiyang && run.Profile.Quest != 0)
				{
					byte[] request8 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					await ReplayStorySequentialRoomMoveR109Async(c, run, request8, ct);
					return true;
				}
				if (op == 45 && frame.Length == 141 && run != null && !run.Loaded && !run.Clear && !run.Settled && run.Profile.Ordinary && !run.Profile.UsesGraph && !run.Profile.IsWeiyang)
				{
					byte[] request9 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					await ReplaySequentialRoomMoveR94Async(c, run, request9, ct);
					return true;
				}
				if (op == 45 && frame.Length == 141 && run != null && run.TunerBattle != null && run.Settled && run.TunerBattle.Members.Count == 1)
				{
					byte[] array28 = new byte[29];
					Cn115PacketCipher.Transform(keys, 72, new byte[16]
					{
						1, 0, 1, 0, 0, 0, 0, 0, 0, 0,
						0, 0, 0, 0, 0, 0
					}, encrypt: true).CopyTo(array28, 13);
					_log.Write(ProtocolLogLevel.Info, "TUNER", $"Portal C45 in settled dungeon={run.Profile.Id}; triggering solo retry", c.ConnectionId);
					return await HandleAsync(c, 72, array28, ct);
				}
				if (op == 45 && frame.Length == 141 && run != null && run.Loaded && !run.Clear && !run.Profile.UsesGraph && run.Room + 1 < run.Profile.Rooms.Length)
				{
					byte[] array29 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					StartMapCn115.Body map = run.Profile.Rooms[run.Room + 1].Map;
					if (array29[0] != map.Prefix[0] || array29[1] != map.Prefix[1] || !RoomClear(run))
					{
						IEnumerable<ushort> values = run.Profile.Rooms[run.Room].Map.Records.Select((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).Except(run.Dead).Except(run.Profile.Rooms[run.Room].NonBlockingEntities);
						_log.Write(ProtocolLogLevel.Warn, "QUEST", $"Rejected room move dungeon={run.Profile.Id} room={run.Room} requested={array29[0]},{array29[1]} expected={map.Prefix[0]},{map.Prefix[1]} remaining=[{string.Join(',', values)}]", c.ConnectionId);
						await RejectMoveMapAsync(c, ct);
						return true;
					}
					run.Room++;
					await InstallRoom(c, run, ct, 0);
					return true;
				}
				if (op == 33 && frame.Length == 29 && run != null && !run.Settled)
				{
					QuestAdventureProfile profile4 = run.Profile;
					if ((object)profile4 != null && profile4.CinematicScene == 0 && (run.Clear || (run.Loaded && ClearedLayerObjectiveMap(run).HasValue)))
					{
						byte[] array30 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
						if (BinaryPrimitives.ReadUInt16LittleEndian(array30) == 33 && BinaryPrimitives.ReadUInt16LittleEndian(array30.AsSpan(2)) == run.Profile.Quest && ((ReadOnlySpan<byte>)array30.AsSpan(4)).IndexOfAnyExcept((byte)0) < 0)
						{
							run.PendingObjectiveRequest = frame.ToArray();
							SaveDurableStorySoloR319(run);
							SaveDurableOrdinaryPartyR175(run);
						}
						return true;
					}
				}
				if (op == 46 && Cn110SettlementRequest.HasSupportedFrameLength(frame.Length) && run != null)
				{
					QuestAdventureProfile profile5 = run.Profile;
					if ((object)profile5 != null && profile5.IsWeiyang && run.Clear && run.Settled)
					{
						Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
						await SendWeiyangSettlement(c, character, run, ct);
						return true;
					}
				}
				if (op == 46 && Cn110SettlementRequest.HasSupportedFrameLength(frame.Length) && run != null)
				{
					QuestAdventureProfile profile6 = run.Profile;
					if ((object)profile6 != null && profile6.IsBoostUpTraining && run.Loaded && run.Clear)
					{
						return await CompleteBoostUpTrainingAsync(c, character, run, ct);
					}
				}
				if (op == 46 && run?.MineRun != null && Cn110SettlementRequest.HasSupportedFrameLength(frame.Length))
				{
					return await SettleMineR33(c, character, run, ct);
				}
				if (op == 46 && run?.ParadoxBattle != null && Cn110SettlementRequest.HasSupportedFrameLength(frame.Length))
				{
					return await SettleParadox(c, character, run, ct);
				}
				if (op == 46 && Cn110SettlementRequest.HasSupportedFrameLength(frame.Length) && run != null && !OwnsOrdinaryPartyMemberR351(c, run))
				{
					return true;
				}
				if (op == 46 && Cn110SettlementRequest.HasSupportedFrameLength(frame.Length) &&
					run is { Clear: true, EndkeeperOmen: not null })
				{
					await CommitEndkeeperOmenAsync(c, run, ct);
					if (c.QuestAdventure != run) return true;
				}
				if (op == 46 && Cn110SettlementRequest.HasSupportedFrameLength(frame.Length) && run != null && run.Clear && run.Settled && run.Profile.Ordinary && !run.Profile.IsWeiyang)
				{
					Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					return await ReplayOrdinarySettlementR92Async(c, character, run, ct);
				}
				if (op == 46 && Cn110SettlementRequest.HasSupportedFrameLength(frame.Length) && run != null && run.Clear && run.Settled && IsStorySettlementR114(run))
				{
					Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					return await ReplayStorySettlementR114Async(c, character, run, ct);
				}
				if (op == 46 && Cn110SettlementRequest.HasSupportedFrameLength(frame.Length) && run != null && run.Clear && !run.Settled)
				{
					Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					weiyangQuestsBefore = (run.Profile.IsWeiyang ? (from q in _progression.VisibleActive(account, id)
						orderby q.Id
						select (Id: q.Id, Remaining: q.Remaining)).ToArray() : null);
					array31 = Convert.FromHexString(run.Profile.ResultHex);
					BinaryPrimitives.WriteUInt16LittleEndian(array31.AsSpan(9), checked((ushort)id));
					if (run.TerminalSceneReached)
					{
						QuestTerminalScene terminalScene = run.Profile.TerminalScene;
						if ((object)terminalScene != null)
						{
							run4 = new PvfQuestObjectives.Run((int)run.Profile.Id, run.Profile.Difficulty, (int)terminalScene.ObjectiveMap);
							goto IL_16591;
						}
					}
					run4 = run2;
					goto IL_16591;
				}
				num3 = op;
				if (((uint)(num3 - 69) <= 3u || num3 == 1426) && run != null && run.Settled)
				{
					if (!OwnsOrdinaryPartyMemberR351(c, run))
					{
						return true;
					}
					Cn115OrdinaryCards.Plan cards = run.Cards;
					if ((object)cards != null && OrdinaryCards != null)
					{
						var cardOwner = c.Session.ReadIdentity();
						if (op == 70 && frame.Length == 13)
						{
							bool claimedFree = cards.FreeClaimed || OrdinaryCards.Claim(character, run, paid: false, allowMail: true);
							bool queuedCard = claimedFree && CommitCardClaimDeliveryR286(c, character, run, paid: false, responseOp: 70);
							await Send(c, 1, 70, Cn110CardDelivery.Layout(claimedFree ? null : (ushort)4, run), ct);
							if (!claimedFree || !c.Session.Owns(cardOwner) || c.QuestAdventure != run || c.Disconnected.IsCancellationRequested)
								return true;
							await PublishOrdinaryCardClaimR90Async(c, character, ct);
							if (!c.Session.Owns(cardOwner) || c.QuestAdventure != run || c.Disconnected.IsCancellationRequested)
								return true;
							if (queuedCard) AcknowledgeCardClaimDeliveryR286(c, character, run, paid: false);
							c.MailPollAt = 0L;
							await SendSettlementCardsClosed261Async(c, run.Profile.Id, ct, character, run);
							return true;
						}
						if ((op == 71 && frame.Length == 21) || (op == 1426 && frame.Length == 13))
						{
							bool paidSelection = false;
							if (op == 71)
							{
								byte[] array32 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
								if (!Cn115OrdinaryCards.TrySelection(array32, Cn115OrdinaryCards.OwnSeat(run), out paidSelection))
								{
									return true;
								}
							}
							bool cardClaimed = OrdinaryCards.Claim(character, run, paidSelection);
							bool queuedCard = cardClaimed && CommitCardClaimDeliveryR286(c, character, run, paidSelection, responseOp: 71);
							bool cardDelivered = await SendOrdinarySelectionAsync(c, run, cards, cardClaimed, ct);
							if (cardClaimed && cardDelivered && c.Session.Owns(cardOwner) && c.QuestAdventure == run && !c.Disconnected.IsCancellationRequested)
							{
								await PublishOrdinaryCardClaimR90Async(c, character, ct);
								if (queuedCard) AcknowledgeCardClaimDeliveryR286(c, character, run, paidSelection);
							}
							return true;
						}
					}
					text2 = null;
					array33 = null;
					if (op == 69 && frame.Length == 13)
					{
						text2 = _options.SettlementReadyHex;
					}
					if (op == 70 && frame.Length == 13)
					{
						text2 = _options.SettlementLayoutHex;
					}
					Cn110ParadoxBattlesR26.Battle paradoxBattle = run.ParadoxBattle;
					if ((object)paradoxBattle != null)
					{
						Cn110ParadoxBattlesR26.Prize prize = paradoxBattle.Prize;
						if ((object)prize != null)
						{
							num17 = ((prize.Item != 0) ? 1 : 0);
							goto IL_12252;
						}
					}
					num17 = 0;
					goto IL_12252;
				}
				checked
				{
					if (op == 191 && frame.Length == 29 && run != null)
					{
						users = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
						if (users[0] > 1 || users[1] > 3 || ((ReadOnlySpan<byte>)users.AsSpan(2)).IndexOfAnyExcept((byte)0) >= 0)
						{
							return true;
						}
						if (!run.Loaded && users[0] != 1)
						{
							return true;
						}
						byte[] array34 = new byte[16];
						BinaryPrimitives.WriteUInt16LittleEndian(array34, (ushort)id);
						array34[2] = users[0];
						array34[3] = users[1];
						Convert.FromHexString(_options.StoryEchoTrailerHex).CopyTo(array34, 4);
						await Send(c, 0, 170, array34, ct);
						_log.Write(ProtocolLogLevel.Info, "QUEST", $"Story edge dungeon={run.Profile.Id} quest={run.Profile.Quest} map={run.CurrentRoom.Map.MapId} flag={users[0]} type={users[1]} loaded={run.Loaded}; pause echo sent", c.ConnectionId);
						return true;
					}
					if (op == 36 && frame.Length == 45 && (run == null || run.Settled))
					{
						if (!CanReturnPaidDungeonR1770(run, c.ConnectionId))
						{
							_log.Write(ProtocolLogLevel.Warn, "DUNGEON", "Rejected paid-dungeon town return before settlement delivery", c.ConnectionId);
							return true;
						}
						byte[] array2 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
						if (!Cn115TownMovementRequests.TryParseSetUserArea(array2, out request10))
						{
							if (teleport.HasValue)
							{
								(long, uint) valueOrDefault5 = teleport.GetValueOrDefault();
								if (Cn110TownTeleportRetryR60.Cancel(c, teleport, id))
								{
									_characters.CancelTownTeleportR1737(account, id, valueOrDefault5.Item2);
									await Send(c, 1, 462, TownTeleportCn115.Rejected(), ct);
								}
							}
							_log.Write(ProtocolLogLevel.Warn, "TOWN", "Rejected malformed C36 body=" + Convert.ToHexString(array2), c.ConnectionId);
							return true;
						}
						bool flag3 = Oculus != null;
						if (flag3)
						{
							flag3 = await Oculus.ExitWaitingArea(c, request10.TownId, request10.AreaId, ct);
						}
						if (flag3)
						{
							return true;
						}
						HashSet<ushort> completed2 = (from q in _characters.CompletedQuests(account, id)
							where q <= 65535
							select unchecked((ushort)q)).ToHashSet();
						if (Oculus != null && !Oculus.CanEnterWaitingRoom(c, request10.TownId, request10.AreaId))
						{
							_log.Write(ProtocolLogLevel.Warn, "TOWN", "Rejected Oculus waiting-room entry without the owned mode/party/channel", c.ConnectionId);
							return true;
						}
						Cn115LegionPreparation legions = Legions;
						if (legions != null && !legions.CanEnterWaitingRoom(c, request10.TownId, request10.AreaId))
						{
							_log.Write(ProtocolLogLevel.Warn, "TOWN", "Rejected legion waiting-room entry without an owned party on this channel", c.ConnectionId);
							return true;
						}
						Cn115Conquest115Preparation conquest = Conquest115;
						if (conquest != null && !conquest.CanEnterWaitingRoom(c, request10.TownId, request10.AreaId))
						{
							_log.Write(ProtocolLogLevel.Warn, "TOWN", "Rejected conquest115 waiting-room entry without an owned mode party on this channel", c.ConnectionId);
							await Send(c, 1, 36, Cn115TownMovementRequests.BuildSetUserAreaRejected(request10.TownId, request10.AreaId), ct).ConfigureAwait(continueOnCapturedContext: false);
							return true;
						}
						PvfOdysseyCatalog.Node node = ((!teleport.HasValue) ? null : Odyssey?.Destination(character, request10));
						bool flag15 = Training?.CanEnterTown(c, character, request10.TownId, request10.AreaId) ?? false;
						if (request10.TownId == 101 && (request10.AreaId != 0 || Marriage?.CanEnterHome(id) != true))
						{
							await Send(c, 1, 36, Cn115TownMovementRequests.BuildSetUserAreaRejected(request10.TownId, request10.AreaId), ct);
							return true;
						}
						if ((request10.TownId != Training?.Catalog.Town) | flag15)
						{
							if (!flag15)
							{
								Cn115Odyssey odyssey = Odyssey;
								if (odyssey != null && !odyssey.Catalog.CanEnterTown(character, request10.TownId, request10.AreaId))
								{
									goto IL_1c4b5;
								}
							}
							if ((!character.IsOdyssey || !teleport.HasValue || request10.Direction != 5 || (object)node != null) && ChannelAllowsTown(c, request10.TownId) && (SpecialChannelTown?.AllowsArrival(c, character, request10.TownId) ?? true) && (flag15 || (object)node != null || (_towns?.CanEnter(request10.TownId, request10.AreaId, character, completed2) ?? (request10.TownId == 38 && request10.AreaId <= 2))))
							{
								if (run == null && !teleport.HasValue && (SpecialChannelTown?.IsArrivalReport(c, request10) ?? false))
								{
									_log.Write(ProtocolLogLevel.Debug, "TOWN", $"Accepted initial channel-room report town={request10.TownId} area={request10.AreaId}; no position echo", c.ConnectionId);
									return true;
								}
								users = Convert.FromHexString(_options.TutorialAreaHex);
								byte[] navPlain = Convert.FromHexString(_options.TutorialAreaUsersHex);
								if ((object)node != null)
								{
									PvfOdysseyCatalog.Node node2 = node;
									request10 = request10 with
									{
										X = node2.X,
										Y = node2.Y
									};
								}
								else if (run?.ParadoxBattle != null && request10.TownId == 238 && request10.AreaId <= 1)
								{
									request10 = request10 with
									{
										AreaId = 1u,
										X = 745,
										Y = 244
									};
								}
								BinaryPrimitives.WriteUInt16LittleEndian(users, (ushort)id);
								BinaryPrimitives.WriteUInt32LittleEndian(users.AsSpan(2), request10.TownId);
								BinaryPrimitives.WriteUInt32LittleEndian(users.AsSpan(6), request10.AreaId);
								BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(10), request10.X);
								BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(12), request10.Y);
								users[14] = request10.Direction;
								BinaryPrimitives.WriteUInt16LittleEndian(navPlain.AsSpan(10), (ushort)id);
								BinaryPrimitives.WriteUInt32LittleEndian(navPlain, request10.TownId);
								BinaryPrimitives.WriteUInt32LittleEndian(navPlain.AsSpan(4), request10.AreaId);
								BinaryPrimitives.WriteUInt16LittleEndian(navPlain.AsSpan(12), request10.X);
								BinaryPrimitives.WriteUInt16LittleEndian(navPlain.AsSpan(14), request10.Y);
								navPlain[16] = request10.Direction;
								bool syncedBeforeN30 = !flag15 && (Cn115DungeonLife.IsHome(request10.TownId) || ChannelOwnsTown(request10.TownId) || (SpecialChannelTown?.Matches(c) ?? false) || (_towns?.DisablesSavePoint(request10.TownId) ?? false));
								CharacterLocation? previousVillage = (((IsSeria(request10.TownId, request10.AreaId) || Cn115DungeonLife.IsHome(request10.TownId)) && run == null && c.QuestTownId != Training?.Catalog.Town) ? PreviousVillageLocation(c, character) : ((CharacterLocation?)null));
								if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
								{
									return true;
								}
								CharacterLocation location = new CharacterLocation(request10.TownId, request10.AreaId, request10.X, request10.Y, request10.Direction);
								if (Cn115DungeonLife.IsHome(request10.TownId))
								{
									location = previousVillage ?? new CharacterLocation(38, 1, 544, 311, 5);
									if (previousVillage.HasValue) syncedBeforeN30 = false;
								}
								if (!(teleport.HasValue ? _characters.SaveTownTeleportR136(account, id, teleport.Value.Cosmetic, location, previousVillage) : (syncedBeforeN30 || _characters.SaveLocation(account, id, location, previousVillage))))
								{
									throw new InvalidDataException("Selected character disappeared while saving town location");
								}
								if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
								{
									return true;
								}
								bool wasWarmedBeforeN30 = request10.TownId == 238 && request10.AreaId <= 1 && RefreshParadoxTownAfterReturnR1743(run, c.QuestTownId != request10.TownId || c.QuestTownArea != request10.AreaId);
								c.QuestTownArea = request10.AreaId;
								c.QuestTownX = request10.X;
								c.QuestTownY = request10.Y;
								c.QuestTownId = request10.TownId;
								bool storyHuntChanged = Cn110TownTeleportRetryR60.Commit(c, teleport, id);
								c.QuestObservedCinematics.Clear();
								bool first = _runtime?.Town(character, unchecked(new PvfQuestObjectives.Placement((int)request10.TownId, (int)request10.AreaId, c.QuestTownX, c.QuestTownY))) ?? false;
								if (run != null)
								{
									SaveWeiyang(c, run, closed: true);
								}
								if (run != null)
								{
									await Send(c, 0, 36, AdventureStatus(run, run.Profile.Rooms[^1]), ct);
								}
								await Send(c, 0, 23, users, ct);
								if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
								{
									return true;
								}
								await Send(c, 0, 24, navPlain, ct);
								if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
								{
									return true;
								}
								c.DungeonLifeReadyPending = DungeonLife != null && Cn115DungeonLife.IsHome(request10.TownId);
								if (c.DungeonLifeReadyPending && run == null)
								{
									await DungeonLife.SyncAsync(c, ct);
									if (!Cn110TownOwnershipR704.Current(c, townOwnerR704)) return true;
								}
								if (Marriage != null && (request10.TownId == 101 || Marriage.CanEnterHome(id)))
								{
									await Marriage.AfterTownTravelAsync(c, id, request10.TownId, request10.AreaId, ct);
									if (!Cn110TownOwnershipR704.Current(c, townOwnerR704)) return true;
								}
								if (run != null)
								{
									await Cn115TownQuestRefresh.RestoreUserStateAsync(c, id, ct);
									if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
									{
										return true;
									}
								}
								if (storyHuntChanged)
								{
									(long, uint) valueOrDefault6 = teleport.GetValueOrDefault();
									await Send(c, 0, 364, TownTeleportCn115.Cooldown(300u), ct);
									if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
									{
										return true;
									}
									_characters.CompleteTownTeleportR704(account, id, valueOrDefault6.Item2);
								}
								else if (run == null && Cn110TownTravel.HasPortalArrivalMarker(request10.Trailer))
								{
									await Send(c, 0, 365, TownTeleportCn115.Arrive((ushort)id, _teleportSkin), ct);
									if (!Cn110TownOwnershipR704.Current(c, townOwnerR704))
									{
										return true;
									}
								}
								if (first)
								{
									await _progression.SendProgressAsync(c, character, ct);
								}
								_log.Write(ProtocolLogLevel.Info, "TOWN", $"Moved character={id} to town={request10.TownId} area={request10.AreaId} pos=({c.QuestTownX},{c.QuestTownY}) trailer={Convert.ToHexString(request10.Trailer)} persisted={!syncedBeforeN30}", c.ConnectionId);
								if (!ClosePaidDungeonAfterReturnR1770(c, character, run))
								{
									throw new InvalidDataException("Paid dungeon checkpoint did not close after committed return");
								}
								CloseDurableOrdinaryPartyR175(run);
								if (run != null)
								{
									ReleaseTunerRecoveryR129(character, run);
								}
								c.QuestAdventure = null;
								ResetOrdinaryMonsterBaseline(c);
								c.QuestDungeonMenu = false;
								c.QuestContinuationRetryRequested = false;
								await RestoreRetryBag(c, run, character, ct);
								if (wasWarmedBeforeN30)
								{
									await ShowParadoxTownBoard(c, character, ct);
								}
								await ResumeNpcRangeCallbacks(c, character, ct);
								await TryEnterTownCinematicAsync(c, character, ct);
								return true;
							}
						}
						goto IL_1c4b5;
					}
				}
				if (op == 35 && frame.Length == 21 && run == null)
				{
					byte[] array35 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
					c.QuestTownX = BinaryPrimitives.ReadUInt16LittleEndian(array35);
					c.QuestTownY = BinaryPrimitives.ReadUInt16LittleEndian(array35.AsSpan(2));
					if (!c.QuestDungeonMenu)
					{
						uint? questTownId = c.QuestTownId;
						if (questTownId.HasValue)
						{
							uint valueOrDefault7 = questTownId.GetValueOrDefault();
							if (_runtime?.Town(character, new PvfQuestObjectives.Placement((int)valueOrDefault7, (int)c.QuestTownArea, c.QuestTownX, c.QuestTownY)) ?? false)
							{
								await _progression.SendProgressAsync(c, character, ct);
							}
						}
					}
					await ResumeNpcRangeCallbacks(c, character, ct);
					if (c.DungeonLifeReadyPending && DungeonLife != null && c.QuestTownId is 136 or 150)
					{
						c.DungeonLifeReadyPending = false;
						await DungeonLife.SyncAsync(c, ct);
					}
					await TryEnterTownCinematicAsync(c, character, ct);
					return true;
				}
				if (op == 33 && frame.Length == 29)
				{
					c.QuestProgressChanged = false;
					if (QuestTriggerCn115.TryParse(Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false), out var request11) && !c.QuestDungeonMenu)
					{
						PvfQuestChain chain = _progression.Chain;
						if (chain != null)
						{
							ushort quest = request11.Quest;
							QuestRecord questRecord2 = _characters.ActiveQuests(account, id).SingleOrDefault((QuestRecord q) => q.Id == quest);
							if ((object)questRecord2 != null && chain.CanAccept(character, quest, _characters.CompletedQuests(account, id)))
							{
								PvfQuestObjectives.Run? run5 = run2;
								if (run == null)
								{
									QuestAdventureProfile returnedQuestCinematic = c.ReturnedQuestCinematic;
									if ((object)returnedQuestCinematic != null && returnedQuestCinematic.Quest == quest)
									{
										run5 = new PvfQuestObjectives.Run((int)returnedQuestCinematic.Id, 0, (int)returnedQuestCinematic.ObjectiveMap);
									}
								}
								bool flag16 = run == null || ((!run.Profile.Rooms[run.Room].ReturnToBase) ? (run.Layer >= run.Profile.Rooms[run.Room].Layers.Length - 1 || (run.Layer < 0 && run.Profile.Rooms[run.Room].ConditionalLayerEntry)) : (run.ReturnedScenes.Contains(run.Room) || (run.Layer < 0 && run.Profile.Rooms[run.Room].ConditionalLayerEntry)));
								PvfQuestObjectives.Objective objective = chain.Objective(quest);
								flag8 = ((objective is PvfQuestObjectives.Cinematic || objective is PvfQuestObjectives.NpcRange { Scenario: not null }) ? true : false);
								bool flag17 = flag8;
								int num18;
								if ((run == null || run.Loaded) && (!flag17 | flag16))
								{
									Cn115QuestRuntime runtime = _runtime;
									if (runtime == null)
									{
										num18 = 0;
									}
									else
									{
										CharacterRecord character2 = character;
										ushort quest2 = quest;
										uint? questTownId2 = c.QuestTownId;
										PvfQuestObjectives.Placement? position;
										if (questTownId2.HasValue)
										{
											uint valueOrDefault8 = questTownId2.GetValueOrDefault();
											position = new PvfQuestObjectives.Placement((int)valueOrDefault8, (int)c.QuestTownArea, c.QuestTownX, c.QuestTownY);
										}
										else
										{
											position = null;
										}
										num18 = (runtime.Callback(character2, quest2, position, run5, c.QuestObservedCinematics, c.QuestDungeonMenu, request11.Value, request11.Mode) ? 1 : 0);
									}
								}
								else
								{
									num18 = 0;
								}
								bool flag18 = (byte)num18 != 0;
								c.QuestProgressChanged = flag18 && questRecord2.Remaining != 0;
								if (flag18)
								{
									c.PendingNpcRangeCallbacks.Remove(quest);
								}
								else if (run == null && chain.Objective(quest) is PvfQuestObjectives.TownRange { Scenario: null, Town: >=0, Area: >=0 } townRange && Cn115QuestRuntime.AcceptsTrigger(townRange, request11.Value, request11.Mode))
								{
									c.PendingNpcRangeCallbacks[quest] = new PendingNpcRangeCallback(id, quest, (uint)townRange.Town, (uint)townRange.Area, frame.ToArray());
								}
								else if (run == null && chain.Objective(quest) is PvfQuestObjectives.NpcRange { Scenario: null })
								{
									uint? questTownId3 = c.QuestTownId;
									if (questTownId3.HasValue)
									{
										uint valueOrDefault9 = questTownId3.GetValueOrDefault();
										if (Cn115QuestRuntime.AcceptsTrigger(chain.Objective(quest), request11.Value, request11.Mode))
										{
											c.PendingNpcRangeCallbacks[quest] = new PendingNpcRangeCallback(id, quest, valueOrDefault9, c.QuestTownArea, frame.ToArray());
										}
									}
								}
								_log.Write(ProtocolLogLevel.Info, "QUEST", $"Objective callback quest={quest} completed={flag18}; position={c.QuestTownX},{c.QuestTownY}", c.ConnectionId);
							}
							else
							{
								_log.Write(ProtocolLogLevel.Warn, "QUEST", $"Rejected NPC callback quest={quest}; no eligible active quest", c.ConnectionId);
							}
						}
					}
					return false;
				}
				GameConnectionState gameConnectionState;
				object obj;
				int num19;
				(LogicalSession.IdentityStamp Owner, uint Town, uint Area, DateTimeOffset Until)? returnPlacement;
				switch (op)
				{
				case 42:
				{
					if (run != null && !OwnsOrdinaryPartyMemberR351(c, run))
					{
						return true;
					}
					if (frame.Length != 13 || c.QuestDungeonMenu)
					{
						return true;
					}
					if (run != null)
					{
						SaveWeiyang(c, run, closed: true);
						if (run.Profile.IsBoostUpTraining && (Training?.Owns(c, character) ?? false))
						{
							BoostUpTrainingState boostUpTrainingState = Training.State(character);
							if ((object)boostUpTrainingState != null && boostUpTrainingState.Completed)
							{
								c.QuestTownId = character.TownId;
								c.QuestTownArea = character.AreaId;
								c.QuestTownX = character.X;
								c.QuestTownY = character.Y;
							}
						}
						RestoreTownPlacement(c, character);
						PlaceParadoxReturnTown(c, run);
						returnPlacement = c.QuestTownId is uint destination
							? (townOwnerR704.Identity, destination, c.QuestTownArea, Clock.GetUtcNow().AddSeconds(30))
							: null;
						await Send(c, 0, 36, run.Profile.IsWeiyang ? AdventureStatus(run, run.CurrentRoom) : Convert.FromHexString(_options.TutorialReturnHex), ct);
						await Send(c, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
						await Cn115TownQuestRefresh.SendAsync(c, id, character.TownState, _options, ct);
						await Cn115TownQuestRefresh.RestoreUserStateAsync(c, id, ct);
						gameConnectionState = c;
						if (run != null && run.Loaded)
						{
							QuestAdventureProfile profile7 = run.Profile;
							if ((object)profile7 != null && profile7.CinematicScene > 0 && profile7.CinematicAutoExit)
							{
								obj = run.Profile;
								goto IL_15e24;
							}
						}
						obj = null;
						goto IL_15e24;
					}
					// A late C42 may refresh the original area once, never a later town or selection.
					var recent = c.RecentDungeonAbandon;
					c.RecentDungeonAbandon = null;
					await Send(c, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
					if (recent is { } placement && placement.Owner.Character == id && c.Session.Owns(placement.Owner) &&
						placement.Town == c.QuestTownId && placement.Area == c.QuestTownArea &&
						Clock.GetUtcNow() < placement.Until && Cn110CharacterBulk.InTown(c))
					{
						await Cn115TownQuestRefresh.SendAsync(c, id, character.TownState, _options, ct);
						await Cn115TownQuestRefresh.RestoreUserStateAsync(c, id, ct);
						_log.Write(ProtocolLogLevel.Info, "TOWN", "Replayed town placement after repeated dungeon return", c.ConnectionId);
					}
					goto IL_1657a;
				}
				default:
					num19 = ((run != null) ? 1 : 0);
					break;
				case 33:
					{
						num19 = 0;
						break;
					}
					IL_15e24:
					gameConnectionState.ReturnedQuestCinematic = (QuestAdventureProfile)obj;
					run.PendingOdysseyExitRequest = null;
					await FinalizeOrdinaryTerminalR270Async(c, character, run, ct);
					await FinalizeAdventureTerminalR278Async(c, character, run, ct);
					Training?.ReleaseBattle(run);
					CloseBoostUpR246(run);
					CloseTournamentR254(run);
					CloseOrdinarySoloR302(run);
					CloseStorySoloR319(run);
					await LeaveOrdinarySeatR175Async(c, run, ct);
					CloseDurablePaidRecoveryR159(run);
					await FinalizeSpecialExitR262Async(c, character, run, ct);
					ReleaseDungeonRecoveryR121(c, character, run);
					ReleaseTunerRecoveryR129(character, run);
					c.QuestAdventure = null;
					ResetOrdinaryMonsterBaseline(c);
					c.PendingQuestContinuation = null;
					c.PreviousQuestSettlement = null;
					c.QuestDungeonMenu = false;
					c.QuestContinuationRetryRequested = false;
					await RestoreRetryBag(c, run, character, ct);
					if (run.ParadoxBattle != null)
					{
						await ShowParadoxTownBoard(c, character, ct);
					}
					c.RecentDungeonAbandon = returnPlacement;
					c.QuestObservedCinematics.Clear();
					_log.Write(ProtocolLogLevel.Info, "TOWN", $"Abandoned dungeon={run.Profile.Id} quest={run.Profile.Quest} settled={run.Settled}; town={c.QuestTownId} area={c.QuestTownArea} pos=({c.QuestTownX},{c.QuestTownY}); no settlement reward", c.ConnectionId);
					goto IL_1657a;
					IL_1657a:
					return true;
				}
				return (byte)num19 != 0;
			}
			IL_125d9:
			if (op == 72 && frame.Length == 29)
			{
				byte[] array36 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
				if (array36.Length == 16 && array36[0] == 1 && array36[1] == 2 && array36[2] <= 1 && ((ReadOnlySpan<byte>)array36.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
				{
					if (!CanExitPaidSettlementR240(run, c.ConnectionId))
					{
						_log.Write(ProtocolLogLevel.Warn, "DUNGEON", "Rejected paid-dungeon exit before settlement replay delivery", c.ConnectionId);
						return true;
					}
					text2 = _options.SettlementExitHex;
				}
			}
			if (array33 != null || text2 != null)
			{
				ushort x = (ushort)((op == 1426) ? 71 : op);
				await Send(c, 1, x, array33 ?? Convert.FromHexString(text2), ct);
				if (op == 70)
				{
					await SendSettlementCardsClosed261Async(c, run.Profile.Id, ct, character, run);
				}
				if (x == 71 && run.ClearGoldClaimed)
				{
					await _inventory.SendBagsAsync(c, character, ct);
				}
				_log.Write(ProtocolLogLevel.Info, "QUEST", $"Settlement command={op} dungeon={run.Profile.Id}; no additional reward", c.ConnectionId);
				if (op == 72 && run.SubjugationParty != null && Subjugation != null && !Subjugation.AcknowledgeDeparture(character, run))
				{
					throw new InvalidDataException("Subjugation departure receipt changed");
				}
			}
			return true;
			IL_16591:
			weeklySettlementApplied = false;
			run6 = run4;
			if (run6.HasValue)
			{
				PvfQuestObjectives.Run valueOrDefault11 = run6.GetValueOrDefault();
				obj2 = _runtime?.ClearPlan(character, valueOrDefault11, ClearedLayerObjectiveMap(run)) ?? Array.Empty<DungeonQuestProgress>();
			}
			else
			{
				obj2 = Array.Empty<DungeonQuestProgress>();
			}
			quests = (DungeonQuestProgress[])obj2;
			if (run.Profile.IsPractice)
			{
				saved = character;
				areaId = 0u;
				run.ClearGold = 0u;
			}
			else if (Settlement != null)
			{
				Action<CharacterRecord> validate = _progression.PrepareExperienceValidation(c, character);
				DungeonSettlementResult dungeonSettlementResult = Settlement.Complete(character, run, quests, validate);
				if ((object)dungeonSettlementResult == null)
				{
					if (run.Profile.IsWeiyang)
					{
						c.QuestAdventure = _weiyang.Restore(character);
					}
					return true;
				}
				if (run.Profile.IsWeiyang && !dungeonSettlementResult.Applied)
				{
					QuestAdventureState questAdventureState3 = _weiyang.Restore(character);
					c.QuestAdventure = questAdventureState3;
					if (questAdventureState3?.RunId != run.RunId || !questAdventureState3.Settled)
					{
						return true;
					}
					run = questAdventureState3;
				}
				weeklySettlementApplied = dungeonSettlementResult.Applied;
				saved = dungeonSettlementResult.Character;
				areaId = dungeonSettlementResult.Experience;
			}
			else
			{
				areaId = run.Profile.Experience;
				long settledExperience = SaturateAdd(character.Experience, areaId);
				byte level = _rewards.Level(settledExperience);
				_progression.BuildExperienceFrame(c, character with
				{
					Level = level,
					Experience = settledExperience
				});
				PvfQuestObjectives.Objective objective2 = _progression.Chain?.Objective(run.Profile.Quest);
				flag8 = ((objective2 is PvfQuestObjectives.Collect || objective2 is PvfQuestObjectives.ClearDungeon || objective2 is PvfQuestObjectives.ClearRooms || objective2 is PvfQuestObjectives.Hunt || objective2 is PvfQuestObjectives.Checkpoints || objective2 is PvfQuestObjectives.Cinematic) ? true : false);
				bool flag19 = flag8;
				saved = ((run.Profile.Ordinary | flag19) ? _characters.CompleteOrdinaryDungeon(account, id, run.RunId, run.Profile.Id, areaId, level) : _characters.CompleteQuestDungeon(account, id, run.Profile.Quest, areaId, level));
				if ((object)saved == null)
				{
					return true;
				}
				if (run2.HasValue)
				{
					PvfQuestObjectives.Run valueOrDefault12 = run2.GetValueOrDefault();
					_runtime?.Clear(saved, valueOrDefault12);
				}
			}
			if (!run.Profile.IsPractice)
			{
				_runtime?.RefreshCollections(saved);
			}
			run.Settled = true;
			SaveDurablePaidRecoveryR159(run);
			SaveDurableOrdinarySoloR302(run);
			SaveDurableStorySoloR319(run);
			SaveTournamentR254(run);
			SaveBoostUpR246(run);
			SaveDurableTunerR167(run);
			SaveDurableOrdinaryPartyR175(run);
			RememberOrdinaryCompletionR102(run, weeklySettlementApplied);
			RememberStorySettlementR114(run, weeklySettlementApplied);
			SaveDurableStorySoloR319(run);
			SaveDurableOrdinaryPartyR175(run);
			if (AiCompanions != null && !run.Profile.IsPractice)
			{
				IReadOnlyList<AiCompanionXpAwardResult> readOnlyList = AiCompanions.OnLeaderDungeonClear(saved, run, ClearedLayerObjectiveMap(run));
				foreach (AiCompanionXpAwardResult item8 in readOnlyList)
				{
					if (item8.NewLevel > item8.OldLevel)
					{
						byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
						if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
						{
							string value4 = ((item8.NewAwakening > item8.OldAwakening) ? $" 并完成{item8.NewAwakening}觉" : string.Empty);
							string message = $"[假人陪玩] {item8.Name} 共同刷图升至 Lv.{item8.NewLevel}{value4}（已自动加点）";
							await Cn115RaidRecruitment.Send(c, 0, 488, Cn110RaidWave3.Notice(message), ct);
						}
					}
				}
			}
			if (run.Profile.IsWeiyang)
			{
				run.ClearGold = 0u;
				if (Settlement == null)
				{
					SaveWeiyang(c, run);
				}
			}
			array37 = (run.Profile.IsWeiyang ? WeiyangRewards(run) : Convert.FromHexString(run.Profile.RewardsHex));
			if (run.Profile.UsesGraph && !run.Profile.IsWeiyang && _ordinaryRewards != null)
			{
				QuestAdventureState questAdventureState4 = run;
				uint? clearGold = questAdventureState4.ClearGold;
				clearGold.GetValueOrDefault();
				if (!clearGold.HasValue)
				{
					uint value5 = ((!run.Profile.NoClearGold && (object)run.Abyss == null) ? _ordinaryRewards.ClearGold(run.Profile.BasisLevel, Random.Shared, run.Profile.Difficulty, run.Profile.Id) : 0u);
					questAdventureState4.ClearGold = value5;
				}
				array37 = DungeonRewardsCn115.Common(array37, run.MonsterKills, run.BossKills, run.ClearGold.Value);
				if (OrdinaryCards != null && (object)run.Abyss == null && !run.Profile.DisableCardReward)
				{
					questAdventureState4 = run;
					if ((object)questAdventureState4.Cards == null)
					{
						questAdventureState4.Cards = OrdinaryCards.Create(run, Random.Shared, character);
					}
					array37 = Cn115OrdinaryCards.View(run, array37);
				}
			}
			if (run.Profile.IsPractice || (object)run.Wisdom != null)
			{
				array37 = DungeonRewardsCn115.NoCardCompletion(run.MonsterKills, run.BossKills);
			}
			CheckpointSubjugationRestartR122(c, run);
			settlementOwnerR1520 = Cn110TownReturnOwnershipR780.Capture(c, run, account, id);
			if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
			{
				return true;
			}
			SaveDurablePaidRecoveryR159(run);
			SaveDurableOrdinarySoloR302(run);
			SaveDurableTunerR167(run);
			SaveDurableStorySoloR319(run);
			SaveDurableOrdinaryPartyR175(run);
			await Send(c, 0, 34, array31, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
			{
				return true;
			}
			await Send(c, 0, 35, array37, ct, compressed: true);
			if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
			{
				return true;
			}
			await RefreshOdysseyAwakeningAsync(c, character, saved, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
			{
				return true;
			}
			await _progression.SendExperienceAsync(c, saved, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
			{
				return true;
			}
			if (Odyssey != null && saved.IsOdyssey)
			{
				await Odyssey.SendProgressAsync(c, saved, ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
				if (saved.Level > character.Level && c.Cn115KeyMaterial is { Length: 334 })
				{
					await Handlers.Cn115StoryDigestHandler.SendSnapshotAsync(c, saved.Level, ct);
					if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
					{
						return true;
					}
				}
				await _progression.SendProgressAsync(c, saved, ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
				if (_inventory != null)
				{
					await _inventory.SendBagsAsync(c, saved, ct);
					if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
					{
						return true;
					}
				}
			}
			creatures = Settlement?.Creatures;
			if (creatures != null)
			{
				await creatures.SendListAsync(c, saved, ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
				await creatures.SendGrowthAsync(c, saved, ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
			}
			if (Settlement != null && ExplorerClub != null)
			{
				await ExplorerClub.SendSnapshotAsync(c, account, id, ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
			}
			readOnlyList2 = _progression.VisibleActive(account, id);
			if (readOnlyList2.Count > 0 && (weiyangQuestsBefore == null || !weiyangQuestsBefore.SequenceEqual(from q in readOnlyList2
				orderby q.Id
				select (Id: q.Id, Remaining: q.Remaining))))
			{
				await Send(c, 0, 291, QuestCompletionCn115.BuildProgress((from q in readOnlyList2
					orderby q.Id
					select (Id: q.Id, Remaining: q.Remaining)).ToArray()), ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
			}
			if (WeeklyActivity != null)
			{
				await WeeklyActivity.SendPeriodConnectionAsync(c, saved, ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
			}
			pendingObjectiveRequest = run.PendingObjectiveRequest;
			if (pendingObjectiveRequest != null)
			{
				await new Cn115QuestProgressHandler(_progression, _options).HandleAsync(c, pendingObjectiveRequest, ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
				run.PendingObjectiveRequest = null;
			}
			_log.Write(ProtocolLogLevel.Info, "DUNGEON", $"Cleared dungeon={run.Profile.Id} quest={run.Profile.Quest} ordinary={run.Profile.Ordinary} grantedExperience={areaId} totalExperience={saved.Experience}", c.ConnectionId);
			cn115SpecEvents = (run.Profile.IsPractice ? null : SpecEvents);
			if (cn115SpecEvents != null)
			{
				string text3 = Cn110DefaultSpecReceiptR72.DungeonRun(run);
				checked
				{
					if (text3 != null)
					{
						await cn115SpecEvents.RecordCompletionAsync(c, saved, "clear dungeon", new int[1] { (int)run.Profile.Id }, "ordinary", text3, ct);
						if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
						{
							return true;
						}
					}
					else
					{
						await cn115SpecEvents.RecordAsync(c, saved, "clear dungeon", new int[1] { (int)run.Profile.Id }, ct);
						if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
						{
							return true;
						}
					}
				}
			}
			if (WeeklyActivity != null)
			{
				await WeeklyActivity.RecordWeekClearAsync(c, saved, run, weeklySettlementApplied, ct);
			}
			if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
			{
				return true;
			}
			if (!run.Profile.IsPractice && NativeGuild != null)
			{
				await NativeGuild.RecordDungeonClearAsync(c, saved, ResolveGuildClearContent(run, saved), "adventure:" + ResolveGuildClearRunId(run), ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
			}
			if ((object)run.Abyss != null)
			{
				await Send(c, 0, 2165, Convert.FromHexString("000000000000000000000000000000000000ffffffff00000000010000002c0100000100000000000000000000000000000000000000000000000000000000000000000000000000000000000000580200000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000900100000f00000000000000000000000000000000000000000000000000000000000000000000000000000000000000a10f000000000000100000000000000000000000000000000000000000000000000000000000000001000000000000000000"), ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
				byte[] array38 = Convert.FromHexString("000000000100000000780000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000320000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000150000006c0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000");
				if (_inventory?.SeasonLevel != null)
				{
					uint num20 = _inventory.SeasonLevel.WeeklyDungeonCount(saved, run.Profile.Id);
					BinaryPrimitives.WriteUInt32LittleEndian(array38.AsSpan(157), num20 * 12);
				}
				await Send(c, 0, 2164, array38, ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
				if (_inventory?.SeasonLevel != null)
				{
					await _inventory.SeasonLevel.SendAsync(c, saved, ct, force: true);
					if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
					{
						return true;
					}
				}
				if (_inventory != null)
				{
					await _inventory.RefreshAsync(c, saved, ct, includeBuffSwap: false, includeOath: false);
					if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
					{
						return true;
					}
				}
				await Send(c, 0, 2257, Cn115FameMaximumWire.BuildForCharacter(_inventory, FameMaximum, saved), ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
				if (_inventory?.OathSelection != null)
				{
					await _inventory.OathSelection.SendAsync(c, saved, ct, force: true);
					if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
					{
						return true;
					}
				}
				if (_inventory?.BuffSwap != null)
				{
					await _inventory.BuffSwap.SendAsync(c, saved, force: true, ct);
					if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
					{
						return true;
					}
				}
				await Send(c, 0, 1363, BuildSettlementName1363(saved), ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
				await Send(c, 0, 364, Convert.FromHexString("0103000000000000"), ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
				if (_inventory != null)
				{
					await _inventory.Armory.SendAsync(c, saved, ct);
					if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
					{
						return true;
					}
				}
			}
			else
			{
				if (_inventory?.SeasonLevel != null)
				{
					await _inventory.SeasonLevel.SendAsync(c, saved, ct);
					if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
					{
						return true;
					}
					await _inventory.RefreshAsync(c, saved, ct, includeBuffSwap: false, includeOath: false);
					if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
					{
						return true;
					}
				}
				if (_inventory?.OathSelection != null)
				{
					await _inventory.OathSelection.SendAsync(c, saved, ct, force: true);
					if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
					{
						return true;
					}
				}
			}
			cn115PassEvents = (run.Profile.IsPractice ? null : Passes);
			if (cn115PassEvents != null)
			{
				await cn115PassEvents.RecordDungeonAsync(c, saved, run, ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
				{
					return true;
				}
			}
			RecordCn110OrdinaryPlayCompletion(saved, run);
			await ReplaySpecialSharedCompletionR120Async(c, saved, run, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, settlementOwnerR1520))
			{
				return true;
			}
			users = run.PendingOdysseyExitRequest;
			if (users != null)
			{
				LogicalSession.IdentityStamp settlementExitOwnerR1520 = c.Session.ReadIdentity();
				if (!c.Session.Owns(settlementExitOwnerR1520))
				{
					return true;
				}
				await HandleAsync(c, 72, users, ct);
				if (!c.Session.Owns(settlementExitOwnerR1520))
				{
					return true;
				}
				if (Odyssey != null)
				{
					await Odyssey.ReconcileTownAsync(c, users, _progression, ct);
					if (!c.Session.Owns(settlementExitOwnerR1520))
					{
						return true;
					}
				}
				run.PendingOdysseyExitRequest = null;
			}
			return true;
			IL_1bf4c:
			array39 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
			if (array39[0] != 1 || array39[1] != 2 || array39[2] > 1 || ((ReadOnlySpan<byte>)array39.AsSpan(3)).IndexOfAnyExcept((byte)0) >= 0)
			{
				return true;
			}
			await Send(c, 1, 72, Convert.FromHexString(_options.SettlementExitHex), ct);
			if (run == null)
			{
				return true;
			}
			RestoreTownPlacement(c, character);
			await Send(c, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
			await Cn115TownQuestRefresh.SendAsync(c, id, character.TownState, _options, ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, id, ct);
			c.ReturnedQuestCinematic = run.Profile;
			ReleaseTunerRecoveryR129(character, run);
			CloseDurableOrdinaryPartyR175(run);
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestDungeonMenu = false;
			c.QuestContinuationRetryRequested = false;
			c.QuestObservedCinematics.Clear();
			_log.Write(ProtocolLogLevel.Info, "TOWN", $"Cinematic exit dungeon={run.Profile.Id} quest={run.Profile.Quest}; town={c.QuestTownId} area={c.QuestTownArea}; no settlement reward", c.ConnectionId);
			return true;
			IL_123c0:
			flag20 = (byte)num21 != 0;
			flag21 = ((op == 71) & flag22) && DungeonCardSelectionCn115.FreeRequest(array40).HasValue;
			if (((uint)num22 | (flag20 ? 1u : 0u) | (flag21 ? 1u : 0u)) != 0)
			{
				Cn110TunerBattle tunerBattle2 = run.TunerBattle;
				if (tunerBattle2 != null)
				{
					List<Cn110TunerBattle.Participant> members = tunerBattle2.Members;
					if (members != null && members.Count > 1)
					{
						array33 = DungeonCardSelectionCn115.Selection((from seat in tunerBattle2.Members.Select((Cn110TunerBattle.Participant m) => m.State.PartySeat).Distinct()
							select new DungeonCardSelectionCn115.Member(seat, FreeClaimed: true, PaidClaimed: false, Dead: false, Array.Empty<DungeonCardSelectionCn115.Item>())).ToArray());
						goto IL_124c0;
					}
				}
				text2 = _options.SettlementFreeSelectionHex;
				goto IL_124c0;
			}
			goto IL_125d9;
			IL_191e9:
			if ((object)profile3 != null && (!profile3.IsBoostUpTraining || !(Training?.ManagesBattle(profile3.Id) ?? false) || (Training.Owns(c, character) && Training.CanEnterBattle(character, profile3.Id)) || HasBoostUpRecoveryR246(character, selection.Value)))
			{
				if (!profile3.IsBoostUpTraining)
				{
					Cn115Odyssey odyssey2 = Odyssey;
					if (odyssey2 != null && !odyssey2.CanEnter(character, profile3))
					{
						goto IL_1c725;
					}
				}
				if ((!profile3.Ordinary || character.Level >= profile3.MinimumLevel) && (profile3.Ordinary || _characters.ActiveQuests(account, id).Any((QuestRecord q) => q.Id == profile3.Quest && q.Remaining != 0)) && (profile3.CinematicScene <= 0 || !profile3.CinematicAutoExit || CanEnterCinematic(profile3, c, character)))
				{
					if (!profile3.EntryDifficulties.Contains(selection.Value.Difficulty))
					{
						await RefuseEntryAsync(c, $"Dungeon difficulty rejected dungeon={profile3.Id} quest={profile3.Quest} requested={selection.Value.Difficulty} supported=[{string.Join(',', profile3.EntryDifficulties)}]", ct, 4);
						return true;
					}
					if (selection.Value.Practice)
					{
						try
						{
							profile3 = Cn110OrdinaryPractice.Prepare(profile3);
						}
						catch (InvalidDataException ex5)
						{
							await RefuseEntryAsync(c, $"dungeon={selection.Value.Dungeon} difficulty={selection.Value.Difficulty}: {ex5.Message}", ct, 4);
							return true;
						}
					}
					bool flag3 = profile3.Tournament?.Admission != null;
					if (flag3)
					{
						flag3 = await ResumeTournamentR254Async(c, character, profile3, selection.Value, ct);
					}
					if (flag3)
					{
						return true;
					}
					QuestTournamentRun questTournamentRun = null;
					QuestTournament tournament3 = profile3.Tournament;
					if ((object)tournament3 != null)
					{
						if (_inventory == null || _ordinaryRewards == null || OperationGate == null)
						{
							return true;
						}
						questTournamentRun = new QuestTournamentRun(tournament3, profile3.BasisLevel, Random.Shared, Cn115GmMaterialRules.Capture(GmDrops?.Read().Profile(profile3.Id, selection.Value.Difficulty)));
						profile3 = questTournamentRun.Populate(profile3);
					}
					profile3 = profile3.SelectDifficulty(selection.Value.Difficulty);
					if (profile3.Id == Cn115Marriage.CoupleDungeonId)
					{
						// Never fall through to solo or AI entry, including when the party dissolves mid-request.
						if (Marriage == null || selection.Value.Quest != 0 || selection.Value.Mode != 0 ||
							selection.Value.Practice || selection.Value.Difficulty != 2 ||
							!await TryEnterOrdinaryPartyR175Async(c, character, profile3, selection.Value, OrdinaryPartyRequestR175(selection.Value), ct))
							await RefuseEntryAsync(c, "夫妻副本需要恰好两名在线夫妻，以指定难度进入。", ct, 4);
						return true;
					}
					if (IsRestoredSeaRoute(profile3.Id))
					{
						profile3 = profile3 with
						{
							DisableDrop = true,
							DisableCardReward = true
						};
					}
					string text4 = ValidateSpecialSharedR118(c, character, profile3);
					if (text4 != null)
					{
						await RefuseEntryAsync(c, $"dungeon={profile3.Id}: {text4}", ct, 4);
						return true;
					}
					if (profile3.IsBoostUpTraining)
					{
						profile3 = PrepareBoostUpActors(profile3, character.Level);
					}
					QuestAdventureProfile rawProfile3 = profile3;
					Cn115LegacyHell.Prepared prepared = null;
					string runId = Guid.NewGuid().ToString("N");
					if ((object)wisdomEntry == null && selection.Value.Mode == 1)
					{
						if (_inventory == null || _ordinaryRewards == null)
						{
							return true;
						}
						try
						{
							prepared = LegacyHell.Prepare(c, character, profile3, Random.Shared, Clock.GetUtcNow());
							profile3 = prepared.Profile;
						}
						catch (InvalidDataException ex6)
						{
							_log.Write(ProtocolLogLevel.Warn, "HELL", "Entry retained: " + ex6.Message, c.ConnectionId);
							return true;
						}
					}
					profile3 = RemapActors(c, profile3, id);
					if ((object)profile3 == null)
					{
						return true;
					}
					flag3 = profile3.IsBoostUpTraining;
					if (flag3)
					{
						flag3 = await ResumeBoostUpR246Async(c, character, profile3, selection.Value, ct);
					}
					if (flag3)
					{
						return true;
					}
					if (profile3.IsBoostUpTraining && (Training?.ManagesBattle(profile3.Id) ?? false) && (!Training.Owns(c, character) || !Training.CanEnterBattle(character, profile3.Id)))
					{
						return true;
					}
					if (await ResumeDurablePaidR159Async(c, character, profile3, selection.Value, ct))
					{
						return true;
					}
					await ReplayPendingSpecialTerminalR262Async(c, character, ct);
					await ReplayPendingOrdinaryTerminalR270Async(c, character, ct);
					await ReplayPendingAdventureTerminalR278Async(c, character, ct);
					await ReplayPendingCardClaimDeliveryR286Async(c, character, ct);
					if (await ResumeSpecialRulesR151Async(c, character, profile3, selection.Value, ct))
					{
						return true;
					}
					if (await ResumeOrdinarySoloR302Async(c, character, profile3, selection.Value, ct))
					{
						return true;
					}
					if (await ResumeStorySoloR319Async(c, character, profile3, selection.Value, ct))
					{
						return true;
					}
					if (await TryEnterPaidPartyR184Async(c, character, prepared, wisdomEntry, questTournamentRun, profile3, selection.Value, OrdinaryPartyRequestR175(selection.Value), ct))
					{
						return true;
					}
					QuestAdventureState prepaidRunR380 = null;
					if (prepared != null || wisdomEntry != null)
					{
						prepaidRunR380 = new QuestAdventureState(profile3)
						{
							RunId = runId,
							LegacyHell = prepared?.Run,
							Wisdom = wisdomEntry?.Run,
							Abyss = ((!profile3.IsPractice && _abyssRewards?.Dungeon == profile3.Id) ? _abyssRewards.Prepare(_inventory, Random.Shared) : null)
						};
					}
					if (prepared != null && !LegacyHell.PayAtomicR380(character, prepared, prepaidRunR380, selection.Value, PaidDungeonRulesHashR159(profile3, "legacy-hell")))
					{
						return true;
					}
					if (wisdomEntry != null && !Wisdom.PayAtomicR380(character, wisdomEntry, prepaidRunR380, selection.Value, PaidDungeonRulesHashR159(profile3, "wisdom")))
					{
						await RefuseEntryAsync(c, "Wisdom admission snapshot changed", ct, 4);
						return true;
					}
					Cn110OrdinaryTournament.Prepared tournamentEntry = null;
					if (profile3.Tournament?.Admission != null)
					{
						try
						{
							if (OrdinaryTournament == null || Fatigue == null || prepared != null || wisdomEntry != null)
							{
								throw new InvalidDataException("Ordinary tournament admission service unavailable");
							}
							tournamentEntry = OrdinaryTournament.Prepare(c, character, profile3, Fatigue, Clock.GetUtcNow());
							if (!OrdinaryTournament.Pay(character, tournamentEntry, runId))
							{
								throw new InvalidDataException("Tournament admission snapshot changed");
							}
						}
						catch (InvalidDataException ex7)
						{
							await RefuseEntryAsync(c, $"dungeon={selection.Value.Dungeon} difficulty={selection.Value.Difficulty}: {ex7.Message}", ct, 4);
							return true;
						}
					}
					Cn110Subjugation.Prepared subjugationEntry = null;
					try
					{
						if (prepared == null && wisdomEntry == null && Subjugation != null)
						{
							subjugationEntry = Subjugation.Prepare(character, profile3, Fatigue, Clock.GetUtcNow(), c);
						}
						if (subjugationEntry != null && !Subjugation.Pay(character, subjugationEntry, runId))
						{
							throw new InvalidDataException("Subjugation admission snapshot changed");
						}
					}
					catch (InvalidDataException ex8)
					{
						await RefuseEntryAsync(c, $"dungeon={selection.Value.Dungeon} difficulty={selection.Value.Difficulty}: {ex8.Message}", ct, 4);
						return true;
					}
					flag3 = prepared == null && wisdomEntry == null && tournamentEntry == null && subjugationEntry == null;
					if (flag3)
					{
						flag3 = await TryEnterOrdinaryPartyR175Async(c, character, profile3, selection.Value, OrdinaryPartyRequestR175(selection.Value), ct);
					}
					if (flag3)
					{
						return true;
					}
					Cn110OrdinaryFatigue.Rule rule = null;
					if (prepared == null && wisdomEntry == null && tournamentEntry == null && subjugationEntry == null && OrdinaryFatigue != null)
					{
						try
						{
							rule = OrdinaryFatigue.Find(profile3);
							if (rule != null && !OrdinaryFatigue.CanEnter(character, rule, Clock.GetUtcNow()))
							{
								throw new InvalidDataException("Ordinary dungeon entry fatigue is insufficient");
							}
						}
						catch (Exception ex9) when (ex9 is InvalidDataException || ex9 is OverflowException)
						{
							await RefuseEntryAsync(c, $"dungeon={selection.Value.Dungeon} difficulty={selection.Value.Difficulty}: {ex9.Message}", ct, 4);
							return true;
						}
					}
					c.PendingQuestContinuation = null;
					c.QuestContinuationRetryRequested = false;
					c.ReturnedQuestCinematic = null;
					run = prepaidRunR380 ?? new QuestAdventureState(profile3)
					{
						RunId = runId,
						Subjugation = subjugationEntry?.Progress,
						OrdinaryFatigue = rule,
						LegacyHell = prepared?.Run,
						Wisdom = wisdomEntry?.Run,
						Tournament = questTournamentRun,
						Abyss = ((!profile3.IsPractice && _abyssRewards?.Dungeon == profile3.Id) ? _abyssRewards.Prepare(_inventory, Random.Shared) : null)
					};
					c.QuestAdventure = run;
					Cn110SubjugationPartyRuntimeR119.Member[] subjugationParty = Cn110SubjugationPartyRuntimeR119.Bind(c, run, subjugationEntry);
					RememberOrdinaryEntryR98(run, selection.Value);
					RememberPaidOrdinaryEntryR104(run, selection.Value);
					RememberPaidDungeonRecoveryR121(c, character, run, selection.Value);
					RememberDurablePaidRecoveryR159(c, character, run, selection.Value);
					RememberTournamentR254(character, run, selection.Value);
					BindSpecialSharedR118(c, character, run);
					if (!Cn110SpecialSharedRunsR118.TryGetValue(run, out Cn110SpecialSharedBindingR118 _))
					{
						RememberOrdinarySoloR302(c, character, run, selection.Value);
					}
					RememberStorySoloR319(c, character, run, selection.Value);
					Cn110TownReturnOwnershipR780.Lease tunerClearOwner = Cn110TownReturnOwnershipR780.Capture(c, run, account, id);
					if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
					{
						return true;
					}
					c.QuestDungeonMenu = false;
					RememberTownCinematic(c, character, profile3);
					if (subjugationEntry != null && _inventory != null)
					{
						await _inventory.SendBagsAsync(c, character, ct);
						if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
						{
							return true;
						}
					}
					if (tournamentEntry != null && _inventory != null)
					{
						await _inventory.SendBagsAsync(c, character, ct);
						if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
						{
							return true;
						}
					}
					if ((object)prepared != null)
					{
						_log.Write(ProtocolLogLevel.Info, "HELL", $"本地非官方兼容规则：波次按当前PVF权重；掉落分母1001、每组末次击杀抽取{prepared.Run.Rolls}次；票数={prepared.Run.Route.Cost}来源={(prepared.Run.Route.LocalCost ? "本地等级公式" : "当前PVF")}；装备/稀有度/等级窗口取当前PVF", c.ConnectionId);
						await _inventory.SendBagsAsync(c, character, ct);
						if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
						{
							return true;
						}
					}
					if (profile3.IsBoostUpTraining && (Training?.ManagesBattle(profile3.Id) ?? false) && !Training.BindBattle(c, character, run))
					{
						c.QuestAdventure = null;
						c.QuestDungeonMenu = false;
						return true;
					}
					RememberBoostUpR246(c, character, run, selection.Value);
					await Send(c, 0, 28, Convert.FromHexString(profile3.InfoHex), ct);
					if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
					{
						return true;
					}
					if ((object)wisdomEntry != null)
					{
						await _inventory.SendBagsAsync(c, character, ct);
						if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
						{
							return true;
						}
						await Send(c, 0, 1766, wisdomEntry.Run.Preview, ct);
						if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
						{
							return true;
						}
						_log.Write(ProtocolLogLevel.Info, "WISDOM", $"Prepared map={wisdomEntry.Run.Waves.Route.Map} rarity={wisdomEntry.Run.Rarity} groundObjects={wisdomEntry.Run.Cores.Length}; {_options.Wisdom.Source}", c.ConnectionId);
					}
					await InstallRoom(c, run, ct, 0);
					if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
					{
						return true;
					}
					await SendDungeonUserStateAsync(c, id, ct);
					if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
					{
						return true;
					}
					await EnterSubjugationPartyR119Async(subjugationParty, ct);
					if (!Cn110TownReturnOwnershipR780.Current(c, tunerClearOwner))
					{
						return true;
					}
					RememberSubjugationRecoveryR120(subjugationParty, selection.Value);
					run.SubjugationParty?.Start();
					CheckpointSubjugationRestartR122(c, run);
					_log.Write(ProtocolLogLevel.Info, "QUEST", $"Entered dungeon={profile3.Id} quest={profile3.Quest} difficulty={profile3.Difficulty} abyss={(object)run.Abyss != null} primer={run.Abyss?.PrimerGrade} oath={run.Abyss?.OathGrade} plannedDrops={run.Abyss?.Cores.Length}", c.ConnectionId);
					return true;
				}
			}
			goto IL_1c725;
			IL_12252:
			flag22 = (byte)num17 != 0;
			flag23 = op == 1426 && run.ParadoxBattle != null;
			if (((op == 71 && frame.Length == 21) || (op == 1426 && frame.Length == 13)) && ((!run.Profile.DisableCardReward || IsRestoredSeaRoute(run.Profile.Id)) | flag22 | flag23))
			{
				array40 = ((op == 71) ? Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false) : Array.Empty<byte>());
				num22 = ((op == 1426 || ((ReadOnlySpan<byte>)array40).IndexOfAnyExcept((byte)0) < 0) ? 1 : 0);
				if (op == 71)
				{
					Cn110TunerBattle tunerBattle3 = run.TunerBattle;
					if (tunerBattle3 != null)
					{
						List<Cn110TunerBattle.Participant> members = tunerBattle3.Members;
						if (members != null && members.Count > 1)
						{
							num21 = (DungeonCardSelectionCn115.FreeRequest(array40).HasValue ? 1 : 0);
							goto IL_123c0;
						}
					}
				}
				num21 = 0;
				goto IL_123c0;
			}
			goto IL_125d9;
			IL_124c0:
			if (run.Profile.UsesGraph && !run.Profile.IsWeiyang && run.ParadoxBattle == null && _ordinaryRewards != null && !run.ClearGoldClaimed)
			{
				if (!_inventory.ApplyOrdinaryReward(character, "ordinary:" + run.RunId + ":free-card", 0u, character.Level, run.ClearGold.GetValueOrDefault()))
				{
					return true;
				}
				run.ClearGoldClaimed = true;
			}
			goto IL_125d9;
			IL_1c4b5:
			if (teleport.HasValue)
			{
				(long, uint) valueOrDefault13 = teleport.GetValueOrDefault();
				if (Cn110TownTeleportRetryR60.Cancel(c, teleport, id))
				{
					_characters.CancelTownTeleportR1737(account, id, valueOrDefault13.Item2);
					await Send(c, 1, 462, TownTeleportCn115.Rejected(), ct);
					_log.Write(ProtocolLogLevel.Warn, "TOWN", $"Rolled back rejected C462 destination town={request10.TownId} area={request10.AreaId}; no cooldown committed", c.ConnectionId);
				}
			}
			_log.Write(ProtocolLogLevel.Warn, "TOWN", $"Rejected C36 destination town={request10.TownId} area={request10.AreaId} level={character.Level}", c.ConnectionId);
			return true;
			IL_1c725:
			await RefuseEntryAsync(c, $"Dungeon entry rejected dungeon={selection.Value.Dungeon} quest={selection.Value.Quest}; " + ((selection.Value.Quest == 0) ? "no ordinary profile or unique eligible active quest-only route" : "no matching supported active quest"), ct, 4);
			return true;
		}
		async Task<bool> Valley(string family)
		{
			if (valleyEntry && c.QuestAdventure == null && c.QuestDungeonMenu)
			{
				await RefuseEntryAsync(c, family + " entry refused", ct, 4);
			}
			return true;
		}
	}

	private async Task EnterSubjugationPartyR119Async(IReadOnlyList<Cn110SubjugationPartyRuntimeR119.Member> members, CancellationToken ct)
	{
		foreach (Cn110SubjugationPartyRuntimeR119.Member member in members)
		{
			var memberConnectionR1400 = member.Connection;
			var entryOwnerR1400Subjugation = Cn110TownReturnOwnershipR780.Capture(memberConnectionR1400, member.State, member.Account, member.Character);
			if (!CurrentEntryMemberR())
			{
				continue;
			}
			try
			{
				await Send(member.Connection, 0, 28, Convert.FromHexString(member.State.Profile.InfoHex), ct);
				if (CurrentEntryMemberR())
				{
					if (_inventory == null)
					{
						goto IL_02da;
					}
					CharacterRecord character = _characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Subjugation member disappeared after payment");
					await _inventory.SendBagsAsync(member.Connection, character, ct);
					if (CurrentEntryMemberR())
					{
						goto IL_02da;
					}
				}
				continue;
				IL_02da:
				await InstallRoom(member.Connection, member.State, ct, 0);
				if (CurrentEntryMemberR())
				{
					await SendDungeonUserStateAsync(member.Connection, member.Character, ct);
					if (CurrentEntryMemberR())
					{
						continue;
					}
				}
			}
			catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException error && Cn110PartySettlementRetentionR73.IsDisconnectedRecipient(error, member.Connection, ct)))
			{
				continue;
			}
			bool CurrentEntryMemberR()
			{
				if (member.Connection == memberConnectionR1400)
				{
					return Cn110TownReturnOwnershipR780.Current(memberConnectionR1400, entryOwnerR1400Subjugation);
				}
				return false;
			}
		}
	}

	internal DazzlementBattle PrepareDazzlement(GameConnectionState c, DazzlementRun run, Cn115DazzlementPreparation preparation)
	{
		if (!run.Owns(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), c.ConnectionId) || run.ActorAttempt != run.Attempt)
		{
			throw new InvalidDataException("Dazzlement scene ownership changed");
		}
		c.NextOrdinaryMonster = run.ActorStart;
		QuestAdventureProfile profile = RemapActors(c, run.Encounter.Scene.Profile, run.Owner.Character) ?? throw new InvalidDataException("Dazzlement actor reservation exhausted");
		DazzlementBattle dazzlementBattle = new DazzlementBattle(run.Id.ToString("N"), run.Attempt, c, profile, preparation)
		{
			Floor = run.Floor,
			FromMenu = c.QuestDungeonMenu
		};
		dazzlementBattle.State.Dazzlement = dazzlementBattle;
		c.QuestAdventure = dazzlementBattle.State;
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		RefreshDazzlement(dazzlementBattle, run);
		return dazzlementBattle;
	}

	internal static void RefreshDazzlement(DazzlementBattle battle, DazzlementRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("Dazzlement scene generation changed");
		}
		QuestAdventureState state = battle.State;
		foreach (SemiraidEncounter.Death death in run.Encounter.Deaths)
		{
			state.Room = death.Room;
			state.Layer = death.Layer;
			state.Dead.Add(BinaryPrimitives.ReadUInt16LittleEndian(state.CurrentRoom.Map.Records[death.Slot].AsSpan(6)));
		}
		state.Room = run.Encounter.Room;
		state.Layer = run.Encounter.Layer;
		bool clear = (uint)(run.State - 3) <= 1u;
		state.Clear = clear;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterDazzlementAsync(DazzlementBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Dazzlement owner");
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1300EnterDazzlementAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterDazzlementAsync))
		{
			return;
		}
		await EnterSpecialGateAsync(c, player, battle.FromMenu, Convert.FromHexString(profile.SelectionHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterDazzlementAsync))
		{
			return;
		}
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterDazzlementAsync))
		{
			return;
		}
		await SendDazzlementRoomAsync(battle, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterDazzlementAsync))
		{
			byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)player.Id));
			await Send(c, 0, 3, array, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterDazzlementAsync))
			{
				battle.EntrySent = true;
			}
		}
	}

	internal async Task SendDazzlementRoomAsync(DazzlementBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1300SendDazzlementRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, battle.Connection.Session.AccountId.Value, battle.Connection.Session.SelectedCharacterId.Value);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendDazzlementRoomAsync))
		{
			await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendDazzlementRoomAsync))
			{
				battle.RoomSent = true;
				battle.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadDazzlementAsync(DazzlementBattle battle, CancellationToken ct)
	{
		await Send(battle.Connection, 1, 37, Convert.FromHexString(battle.State.Profile.LoadingAckHex), ct);
		await Send(battle.Connection, 0, 30, Convert.FromHexString(battle.State.Profile.LoadingResultHex), ct);
		battle.State.Loaded = true;
	}

	internal async Task ReturnDazzlementAsync(DazzlementBattle battle, DazzlementRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Dazzlement return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR780ReturnDazzlementAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnDazzlementAsync))
		{
			return;
		}
		await NotifyCn110ContentCompletionAsync(c, player.AccountId, player.Id, battle.State, "dazzlement", ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnDazzlementAsync))
		{
			return;
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnDazzlementAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnDazzlementAsync))
		{
			c.PreviousQuestSettlement = battle.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		}
	}

	internal SpecialDungeonQuestProgress[] DazzlementQuestPlan(DazzlementRun run, uint monster, string key, bool clear)
	{
		if (_runtime == null)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		CharacterRecord character = _characters.Find(run.Owner.Account, run.Owner.Character) ?? throw new InvalidDataException("Missing Dazzlement quest owner");
		return checked(_runtime.SpecialEventPlan(character, new PvfQuestObjectives.Run(run.Encounter.Dungeon, run.Encounter.Scene.Profile.Difficulty, (int)run.Encounter.Current.Map.MapId), (int)monster, key, run.Encounter.Cleared, clear));
	}

	private bool DeferBaseDeath(GameConnectionState c, QuestAdventureState run, ushort actor, ReadOnlyMemory<byte> frame)
	{
		QuestAdventureRoom questAdventureRoom = run.Profile.Rooms[run.Room];
		if (!questAdventureRoom.ReturnToBase || !run.Visited.Contains((run.Room, -1)) || run.Settled || (run.Layer < 0 && (run.Loaded || !run.ReturnedScenes.Contains(run.Room))) || run.IsDead(run.Room, -1, actor))
		{
			return false;
		}
		byte[] array = questAdventureRoom.Map.Records.SingleOrDefault((byte[] row) => BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)) == actor);
		if (array == null || (array[13] == 5 && questAdventureRoom.NonBlockingEntities.Contains(actor)))
		{
			return false;
		}
		if (run.DeferredBaseDeaths.TryAdd((run.Room, actor), frame.ToArray()))
		{
			_log.Write(ProtocolLogLevel.Info, "QUEST-DEFERRED-DEATH", $"quest={run.Profile.Quest} room={run.Room} actor={actor}; wait for base C37", c.ConnectionId);
		}
		return true;
	}

	private async Task ReplayBaseDeaths(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		if (run.Layer >= 0 || !run.Loaded || (!run.ReturnedScenes.Contains(run.Room) && !run.ReturnedWarps.Contains(run.Room)))
		{
			return;
		}
		Cn110TownReturnOwnershipR780.Lease baseDeathOwnerR1480 = Cn110TownReturnOwnershipR780.Capture(c, run, c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (!Cn110TownReturnOwnershipR780.Current(c, baseDeathOwnerR1480))
		{
			return;
		}
		KeyValuePair<(int Room, ushort Actor), byte[]>[] array = run.DeferredBaseDeaths.Where((KeyValuePair<(int Room, ushort Actor), byte[]> p) => p.Key.Room == run.Room).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<(int Room, ushort Actor), byte[]> entry = array[num];
			if (!run.Dead.Contains(entry.Key.Actor))
			{
				await HandleAsync(c, 39, entry.Value, ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, baseDeathOwnerR1480))
				{
					break;
				}
			}
			if (run.Dead.Contains(entry.Key.Actor))
			{
				run.DeferredBaseDeaths.Remove(entry.Key);
			}
		}
	}

	private async Task SendGroundDeath(GameConnectionState c, QuestAdventureState run, ushort monster, IReadOnlyList<DungeonDropCn115.Drop> drops, byte[] actor, CancellationToken ct)
	{
		Cn110TownReturnOwnershipR780.Lease groundDeathOwnerR1480 = Cn110TownReturnOwnershipR780.Capture(c, run, c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (!Cn110TownReturnOwnershipR780.Current(c, groundDeathOwnerR1480))
		{
			return;
		}
		drops = drops.Where((DungeonDropCn115.Drop drop) => Cn110GroundProjection.NeedsReplay(c, run, drop.Key)).ToArray();
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(8));
		PvfAbyssRewards.Prepared abyss = run.Abyss;
		bool abyss2 = (object)abyss != null && (num == abyss.Boss || num == abyss.AuxiliaryBoss);
		IEnumerable<DungeonDropCn115.Drop[]> enumerable = ((drops.Count == 0) ? new DungeonDropCn115.Drop[1][] { Array.Empty<DungeonDropCn115.Drop>() } : drops.Chunk(255));
		IEnumerable<DungeonDropCn115.Drop[]> enumerable2 = enumerable;
		foreach (DungeonDropCn115.Drop[] item in enumerable2)
		{
			await Send(plain: run.Profile.IsWeiyang ? WeiyangDeath(monster, item, actor) : ((!abyss2) ? ((item.Length == 0) ? MonsterDeathCn115.Build(monster, Convert.FromHexString(_options.MonsterDeathTrailerHex)) : DungeonDropCn115.Death(monster, item, actor[13] == 3, Convert.FromHexString(_options.MonsterDeathTrailerHex))) : DungeonDropCn115.AbyssDeath(monster, item)), c: c, category: 0, op: 38, ct: ct, compressed: item.Length != 0);
			if (!Cn110TownReturnOwnershipR780.Current(c, groundDeathOwnerR1480))
			{
				return;
			}
			Cn110GroundProjection.Sent(c, run, item);
		}
	}

	private async Task StartElevator(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		QuestElevatorState currentElevator = run.CurrentElevator;
		if (currentElevator == null)
		{
			return;
		}
		if (currentElevator.Completed)
		{
			await Send(c, 0, 254, ElevatorCn115.Build(currentElevator.Counter, currentElevator.CompletionState), ct);
			return;
		}
		if (OperationGate == null || ElevatorInterval <= TimeSpan.Zero)
		{
			throw new InvalidOperationException("Elevator requires the dispatch operation gate and a positive interval");
		}
		int roomGeneration = run.RoomGeneration;
		long? selectedCharacterId = c.Session.SelectedCharacterId;
		run.ElevatorTask = AdvanceElevator(c, run, currentElevator, roomGeneration, selectedCharacterId, ct);
		_log.Write(ProtocolLogLevel.Info, "ELEVATOR", $"quest={run.Profile.Quest} map={run.CurrentRoom.Map.MapId} started counter={currentElevator.Counter}", c.ConnectionId);
	}

	private async Task AdvanceElevator(GameConnectionState c, QuestAdventureState run, QuestElevatorState elevator, int generation, long? character, CancellationToken ct)
	{
		using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, c.Disconnected);
		CancellationToken token = lifetime.Token;
		try
		{
			while (!elevator.Completed && elevator.Counter < elevator.Stages)
			{
				await Task.Delay(ElevatorInterval, Clock, token);
				await OperationGate.WaitAsync(token);
				try
				{
					if (!token.IsCancellationRequested && !c.StreamBroken && c.Session.State == SessionState.CharacterSelected && c.Session.SelectedCharacterId == character && c.QuestAdventure == run && run.RoomGeneration == generation && run.Loaded && !run.Clear && !run.Settled && run.CurrentElevator == elevator)
					{
						byte[] body = elevator.Tick();
						if (body == null)
						{
							break;
						}
						await Send(c, 0, 254, body, token);
						_log.Write(ProtocolLogLevel.Info, "ELEVATOR", $"quest={run.Profile.Quest} map={run.CurrentRoom.Map.MapId} counter={body[0]} state={body[1]}", c.ConnectionId);
						continue;
					}
					break;
				}
				finally
				{
					OperationGate.Release();
				}
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
		}
		catch (Exception ex2)
		{
			_log.Write(ProtocolLogLevel.Warn, "ELEVATOR", "Stopped timer: " + ex2.GetType().Name + ": " + ex2.Message, c.ConnectionId);
		}
	}

	private async Task<bool> MoveExternalScene(GameConnectionState c, QuestAdventureState run, byte[]? request, CancellationToken ct)
	{
		QuestAdventureRoom source = run.CurrentRoom;
		QuestExternalSceneExit exit = source.ExternalSceneExit;
		if ((object)exit == null || request == null || request.Length != 128 || request[10] != 1 || request[0] != source.Map.Prefix[0] || request[1] != source.Map.Prefix[1] || !run.Loaded || run.Clear || run.Settled)
		{
			return false;
		}
		DungeonCharacterLife life = run.Life;
		if (((object)life != null && life.Dead) || run.Layer != -1 || source.Layers.Length != 0 || (object)source.SceneVisit != null || !run.Visited.Contains((run.Room, -1)))
		{
			return false;
		}
		byte[][] records = source.Map.Records;
		if (records.Length == 0 || records.Any((byte[] r) =>
		{
			bool flag;
			switch (r[13])
			{
			case 0:
			case 2:
			case 3:
			case 5:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			return !flag || BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(17)) != 0 || !source.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))) || !run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)));
		}))
		{
			return false;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return false;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return false;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord == null || !_characters.ActiveQuests(valueOrDefault, valueOrDefault2).Any((QuestRecord q) => q.Id == run.Profile.Quest && q.Remaining != 0))
		{
			return false;
		}
		PvfQuestChain chain = _progression.Chain;
		if (chain == null || !chain.CanAccept(characterRecord, run.Profile.Quest, _characters.CompletedQuests(valueOrDefault, valueOrDefault2)))
		{
			return false;
		}
		(QuestAdventureRoom, int)[] array = (from p in run.Profile.Rooms.Select((QuestAdventureRoom room, int index) => (room: room, index: index))
			where !run.Visited.Any(((int Room, int Layer) v) => v.Room == p.index) && Connected(p.room)
			select p).ToArray();
		if (array.Length == 1)
		{
			uint previous = source.Map.MapId;
			short[] position = new short[2] { exit.PositionX, exit.PositionY };
			RememberExternalSceneR106(run, array[0].Item2, request[0], request[1], position);
			run.Room = array[0].Item2;
			run.Layer = -1;
			run.EntryDirection = null;
			run.DeferredLayerMove = false;
			await InstallRoom(c, run, ct, 0, position);
			_log.Write(ProtocolLogLevel.Info, "SCENE", $"External scene exit quest={run.Profile.Quest} cinematic={exit.Cinematic} map={previous}->{run.CurrentRoom.Map.MapId} position={exit.PositionX},{exit.PositionY}; actors retired, quest unchanged", c.ConnectionId);
			return true;
		}
		return false;
		bool Connected(QuestAdventureRoom target)
		{
			int num = target.Map.Prefix[0] - source.Map.Prefix[0];
			int num2 = target.Map.Prefix[1] - source.Map.Prefix[1];
			(int, int) tuple;
			switch (num)
			{
			case -1:
				if (num2 == 0)
				{
					tuple = (4, 1);
					break;
				}
				goto default;
			case 1:
				if (num2 == 0)
				{
					tuple = (1, 4);
					break;
				}
				goto default;
			case 0:
				if (num2 == -1)
				{
					tuple = (2, 8);
					break;
				}
				if (num2 == 1)
				{
					tuple = (8, 2);
					break;
				}
				goto default;
			default:
				tuple = (0, 0);
				break;
			}
			var (num3, num4) = tuple;
			if (num3 != 0 && (source.Doors & num3) != 0)
			{
				return (target.Doors & num4) != 0;
			}
			return false;
		}
	}

	private static bool BossEntranceReady(QuestAdventureState run)
	{
		QuestBossEntrance gate = run.Profile.BossEntrance;
		if ((object)gate != null)
		{
			return run.Profile.Rooms.SelectMany((QuestAdventureRoom room, int index) => room.Scenes.Select((QuestAdventureRoom scene, int layer) => (scene: scene, index: index, layer: layer - 1))).Any(((QuestAdventureRoom scene, int index, int layer) s) => s.scene.Map.Records.Any((byte[] row) => (uint)(row[13] - 5) > 4u && !s.scene.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6))) && BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8)) == gate.Monster && run.SceneDead(s.index, s.layer, BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)))));
		}
		return true;
	}

	private async Task SendBossEntrance(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		QuestBossEntrance gate = run.Profile.BossEntrance;
		if ((object)gate != null && BossEntranceReady(run))
		{
			await Send(c, 0, 312, DungeonGateCn115.Complete(Convert.FromHexString(_options.DungeonGateCompletionOpaqueHex)), ct);
			_log.Write(ProtocolLogLevel.Info, "DUNGEON", $"Boss entrance completed dungeon={run.Profile.Id} target={gate.X},{gate.Y} monster={gate.Monster}", c.ConnectionId);
		}
	}

	private static void ValidateBossEntrance(QuestAdventureProfile profile)
	{
		QuestBossEntrance gate = profile.BossEntrance;
		if ((object)gate == null || (profile.IsOdyssey && profile.UsesGraph && gate.Monster != 0 && profile.Rooms.Any((QuestAdventureRoom r) => r.Map.Prefix[0] == gate.X && r.Map.Prefix[1] == gate.Y) && profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom scene) => scene.Map.Records.Any((byte[] row) => (uint)(row[13] - 5) > 4u && !scene.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6))) && BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8)) == gate.Monster))))
		{
			return;
		}
		throw new InvalidDataException("Invalid authored Odyssey boss entrance");
	}

	internal async Task CompleteGraveEntrance(GameConnectionState c, int passive, CancellationToken ct)
	{
		CharacterRecord characterRecord = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if ((object)characterRecord == null)
		{
			return;
		}
		PvfQuestChain chain = _progression.Chain;
		if (chain != null && chain.Supports(12476) && chain.Objective(12476) is PvfQuestObjectives.GraveEntrance graveEntrance && graveEntrance.Passive == passive && graveEntrance.Dungeon == c.QuestAdventure?.Profile.Id && chain.CanAccept(characterRecord, 12476, _characters.CompletedQuests(characterRecord.AccountId, characterRecord.Id)))
		{
			QuestRecord questRecord = _characters.ActiveQuests(characterRecord.AccountId, characterRecord.Id).SingleOrDefault((QuestRecord q) => q.Id == 12476);
			if ((object)questRecord != null && questRecord.Remaining != 0 && _characters.CompleteQuestObjective(characterRecord.AccountId, characterRecord.Id, 12476))
			{
				c.QuestProgressChanged = true;
				await PublishTayberrsQuests(c, ct);
			}
		}
	}

	internal GraveBattle PrepareGrave(GameConnectionState c, GraveRun run, Cn115GravePreparation preparation)
	{
		if (!run.Owns(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), c.ConnectionId) || run.ActorAttempt != run.Attempt)
		{
			throw new InvalidDataException("Grave scene ownership changed");
		}
		c.NextOrdinaryMonster = run.ActorStart;
		QuestAdventureProfile profile = RemapActors(c, run.Encounter.Scene.Profile, run.Owner.Character) ?? throw new InvalidDataException("Grave actor reservation exhausted");
		GraveBattle graveBattle = new GraveBattle(run.Id.ToString("N"), run.Attempt, c, profile, preparation)
		{
			Stage = run.Stage,
			FromMenu = c.QuestDungeonMenu
		};
		graveBattle.State.Grave = graveBattle;
		c.QuestAdventure = graveBattle.State;
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		RefreshGrave(graveBattle, run);
		return graveBattle;
	}

	internal static void RefreshGrave(GraveBattle battle, GraveRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("Grave scene generation changed");
		}
		QuestAdventureState state = battle.State;
		foreach (SemiraidEncounter.Death death in run.Encounter.Deaths)
		{
			state.Room = death.Room;
			state.Layer = death.Layer;
			state.Dead.Add(BinaryPrimitives.ReadUInt16LittleEndian(state.CurrentRoom.Map.Records[death.Slot].AsSpan(6)));
		}
		state.Room = run.Encounter.Room;
		state.Layer = run.Encounter.Layer;
		bool clear = (uint)(run.State - 3) <= 1u;
		state.Clear = clear;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterGraveAsync(GraveBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Grave owner");
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1300EnterGraveAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterGraveAsync))
		{
			return;
		}
		await EnterSpecialGateAsync(c, player, battle.FromMenu, Convert.FromHexString(profile.SelectionHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterGraveAsync))
		{
			return;
		}
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterGraveAsync))
		{
			return;
		}
		await battle.Preparation.PublishProgressAsync(battle, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterGraveAsync))
		{
			return;
		}
		await SendGraveRoomAsync(battle, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterGraveAsync))
		{
			byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)player.Id));
			await Send(c, 0, 3, array, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterGraveAsync))
			{
				battle.EntrySent = true;
			}
		}
	}

	internal async Task SendGraveRoomAsync(GraveBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1300SendGraveRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, battle.Connection.Session.AccountId.Value, battle.Connection.Session.SelectedCharacterId.Value);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendGraveRoomAsync))
		{
			await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendGraveRoomAsync))
			{
				battle.RoomSent = true;
				battle.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadGraveAsync(GraveBattle battle, CancellationToken ct)
	{
		await Send(battle.Connection, 1, 37, Convert.FromHexString(battle.State.Profile.LoadingAckHex), ct);
		await Send(battle.Connection, 0, 30, Convert.FromHexString(battle.State.Profile.LoadingResultHex), ct);
		battle.State.Loaded = true;
	}

	internal async Task ReturnGraveAsync(GraveBattle battle, GraveRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Grave return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR780ReturnGraveAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnGraveAsync))
		{
			return;
		}
		await NotifyCn110ContentCompletionAsync(c, player.AccountId, player.Id, battle.State, "grave", ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnGraveAsync))
		{
			return;
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnGraveAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR780ReturnGraveAsync))
		{
			c.PreviousQuestSettlement = battle.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		}
	}

	internal SpecialDungeonQuestProgress[] GraveQuestPlan(GraveRun run, uint monster, string key, bool clear)
	{
		if (_runtime == null)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		CharacterRecord character = _characters.Find(run.Owner.Account, run.Owner.Character) ?? throw new InvalidDataException("Missing Grave quest owner");
		return checked(_runtime.SpecialEventPlan(character, new PvfQuestObjectives.Run(run.Encounter.Dungeon, run.Encounter.Scene.Profile.Difficulty, (int)run.Encounter.Current.Map.MapId), (int)monster, key, run.Encounter.Cleared, clear));
	}

	internal async Task MenuGriefAsync(GameConnectionState c, QuestAdventureProfile profile, int floor, bool cleared, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Grief menu owner");
		c.QuestDungeonMenu = true;
		c.QuestContinuationRetryRequested = false;
		await EnterDungeonGateAsync(c, character, ct);
		await Send(c, 0, 1291, GriefCn115.State(cleared), ct);
		await Send(c, 0, 27, GriefCn115.Selection(GateSelection(profile), floor), ct);
	}

	internal GriefBattle PrepareGrief(GameConnectionState c, GriefRun run, Cn115GriefPreparation preparation)
	{
		if (!run.Owns(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), c.ConnectionId) || run.ActorAttempt != run.Attempt)
		{
			throw new InvalidDataException("Grief scene ownership changed");
		}
		c.NextOrdinaryMonster = run.ActorStart;
		QuestAdventureProfile profile = RemapActors(c, run.Encounter.Scene.Profile, run.Owner.Character) ?? throw new InvalidDataException("Grief actor reservation exhausted");
		GriefBattle griefBattle = new GriefBattle(run.Id.ToString("N"), run.Attempt, c, profile, preparation)
		{
			Floor = run.Floor,
			FromMenu = c.QuestDungeonMenu
		};
		griefBattle.State.Grief = griefBattle;
		c.QuestAdventure = griefBattle.State;
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		RefreshGrief(griefBattle, run);
		return griefBattle;
	}

	internal static void RefreshGrief(GriefBattle battle, GriefRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("Grief scene generation changed");
		}
		QuestAdventureState state = battle.State;
		foreach (SemiraidEncounter.Death death in run.Encounter.Deaths)
		{
			state.Room = death.Room;
			state.Layer = death.Layer;
			state.Dead.Add(BinaryPrimitives.ReadUInt16LittleEndian(state.CurrentRoom.Map.Records[death.Slot].AsSpan(6)));
		}
		state.Room = run.Encounter.Room;
		state.Layer = run.Encounter.Layer;
		bool clear = (uint)(run.State - 3) <= 1u;
		state.Clear = clear;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterGriefAsync(GriefBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Grief owner");
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1300EnterGriefAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterGriefAsync))
		{
			return;
		}
		await EnterSpecialGateAsync(c, player, battle.FromMenu, GriefCn115.Selection(Convert.FromHexString(profile.SelectionHex), battle.Floor), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterGriefAsync))
		{
			return;
		}
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterGriefAsync))
		{
			return;
		}
		await SendGriefRoomAsync(battle, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterGriefAsync))
		{
			byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)player.Id));
			await Send(c, 0, 3, array, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterGriefAsync))
			{
				battle.EntrySent = true;
			}
		}
	}

	internal async Task SendGriefRoomAsync(GriefBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1300SendGriefRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, battle.Connection.Session.AccountId.Value, battle.Connection.Session.SelectedCharacterId.Value);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendGriefRoomAsync))
		{
			await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendGriefRoomAsync))
			{
				battle.RoomSent = true;
				battle.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadGriefAsync(GriefBattle battle, CancellationToken ct)
	{
		await Send(battle.Connection, 1, 37, Convert.FromHexString(battle.State.Profile.LoadingAckHex), ct);
		await Send(battle.Connection, 0, 30, Convert.FromHexString(battle.State.Profile.LoadingResultHex), ct);
		battle.State.Loaded = true;
	}

	internal async Task ReturnGriefAsync(GriefBattle battle, GriefRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Grief return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR1000ReturnGriefAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnGriefAsync))
		{
			return;
		}
		await NotifyCn110ContentCompletionAsync(c, player.AccountId, player.Id, battle.State, "grief", ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnGriefAsync))
		{
			return;
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnGriefAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnGriefAsync))
		{
			c.PreviousQuestSettlement = battle.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		}
	}

	internal SpecialDungeonQuestProgress[] GriefQuestPlan(GriefRun run, uint monster, string key, bool clear)
	{
		if (_runtime == null)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		CharacterRecord character = _characters.Find(run.Owner.Account, run.Owner.Character) ?? throw new InvalidDataException("Missing Grief quest owner");
		return checked(_runtime.SpecialEventPlan(character, new PvfQuestObjectives.Run(run.Encounter.Dungeon, run.Encounter.Scene.Profile.Difficulty, (int)run.Encounter.Current.Map.MapId), (int)monster, key, run.Encounter.Cleared, clear));
	}

	internal async Task EnterInaeRaidAsync(RaidBattle.Participant p, bool preserve, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		QuestAdventureState state = p.State;
		if (!preserve)
		{
			CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Inae owner");
			await EnterDungeonGateAsync(c, character, ct);
		}
		byte[] array = Convert.FromHexString(state.Profile.SelectionHex);
		array[0] = 0;
		array[1] = (preserve ? ((byte)1) : ((byte)0));
		array[2] = (byte)(preserve ? 125u : 0u);
		await Send(c, 0, 27, array, ct);
		await Send(c, 0, 28, Convert.FromHexString(state.Profile.InfoHex), ct);
		await SendRaidRoomAsync(p, retry: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(c, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal InflorescenceBattle PrepareInflorescence(GameConnectionState c, InflorescenceRun run, QuestAdventureProfile profile, Cn115InflorescencePreparation preparation)
	{
		if (!run.Owns(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), c.ConnectionId))
		{
			throw new InvalidDataException("Infinite Inflorescence scene ownership changed");
		}
		InflorescenceBattle inflorescenceBattle = new InflorescenceBattle(run.Id.ToString("N"), run.Generation, c, profile, preparation);
		inflorescenceBattle.State.Inflorescence = inflorescenceBattle;
		c.QuestAdventure = inflorescenceBattle.State;
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		RefreshInflorescence(inflorescenceBattle, run);
		return inflorescenceBattle;
	}

	internal static void RefreshInflorescence(InflorescenceBattle battle, InflorescenceRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Generation != run.Generation)
		{
			throw new InvalidDataException("Infinite Inflorescence scene generation changed");
		}
		foreach (InflorescenceRun.Actor item in run.Actors.Where((InflorescenceRun.Actor a) => a.Dead))
		{
			battle.State.Dead.Add(checked((ushort)item.Sequence));
		}
		battle.State.Clear = run.Finished == InflorescenceRun.Outcome.Cleared;
		battle.State.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
		battle.Connection.NextOrdinaryMonster = Math.Max(battle.Connection.NextOrdinaryMonster, run.LastSequence + 1);
	}

	internal async Task EnterInflorescenceAsync(InflorescenceBattle b, CancellationToken ct)
	{
		CharacterRecord player = _characters.Find(b.Owner.Account, b.Owner.Character) ?? throw new InvalidDataException("Missing Infinite Inflorescence owner");
		GameConnectionState c = b.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1300EnterInflorescenceAsync = Cn110TownReturnOwnershipR780.Capture(c, b.State, b.Owner.Account, b.Owner.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterInflorescenceAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(b.Connection, player, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterInflorescenceAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(b.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(b.Connection, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterInflorescenceAsync))
		{
			return;
		}
		await Send(b.Connection, 0, 28, Convert.FromHexString(b.State.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterInflorescenceAsync))
		{
			return;
		}
		await SendInflorescenceRoomAsync(b, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterInflorescenceAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)player.Id));
			await Send(b.Connection, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterInflorescenceAsync))
			{
				b.EntrySent = true;
			}
		}
	}

	internal async Task SendInflorescenceRoomAsync(InflorescenceBattle b, CancellationToken ct)
	{
		GameConnectionState c = b.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1300SendInflorescenceRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, b.State, b.Owner.Account, b.Owner.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendInflorescenceRoomAsync))
		{
			await InstallRoom(b.Connection, b.State, ct, 0, null, forceFull: true, b.Placement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendInflorescenceRoomAsync))
			{
				b.RoomSent = true;
				b.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadInflorescenceAsync(InflorescenceBattle b, CancellationToken ct)
	{
		await Send(b.Connection, 1, 37, Convert.FromHexString(b.State.Profile.LoadingAckHex), ct);
		await Send(b.Connection, 0, 30, Convert.FromHexString(b.State.Profile.LoadingResultHex), ct);
		b.State.Loaded = true;
	}

	internal Task SpawnInflorescenceAsync(InflorescenceBattle b, byte[] rows, CancellationToken ct)
	{
		return Send(b.Connection, 0, 2194, rows, ct);
	}

	internal Task InflorescenceDeathAsync(InflorescenceBattle b, ushort actor, CancellationToken ct)
	{
		return LegionDeathAsync(b.Connection, actor, ct);
	}

	internal Task ClearInflorescenceAsync(InflorescenceBattle b, CancellationToken ct)
	{
		return Send(b.Connection, 0, 31, Convert.FromHexString(b.State.Profile.ClearHex), ct);
	}

	internal async Task CardsInflorescenceAsync(InflorescenceBattle b, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(b.State.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)b.Owner.Character));
		await Send(b.Connection, 0, 34, array, ct);
		await Send(b.Connection, 0, 35, DungeonRewardsCn115.NoCardCompletion(0u, 0u), ct, compressed: true);
		b.State.Settled = true;
		await NotifyCn110ContentCompletionAsync(b.Connection, b.Owner.Account, b.Owner.Character, b.State, "inflorescence", ct);
	}

	internal async Task ReturnInflorescenceAsync(InflorescenceBattle b, InflorescenceRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = b.Connection;
		if (c.QuestAdventure != b.State || c.Session.SelectedCharacterId != b.Owner.Character || c.Session.AccountId != b.Owner.Account)
		{
			return;
		}
		CharacterRecord player = _characters.Find(b.Owner.Account, b.Owner.Character) ?? throw new InvalidDataException("Missing Infinite Inflorescence return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR1000ReturnInflorescenceAsync = Cn110TownReturnOwnershipR780.Capture(c, b.State, b.Owner.Account, b.Owner.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnInflorescenceAsync))
		{
			return;
		}
		if (!_characters.SaveLocation(b.Owner.Account, b.Owner.Character, new CharacterLocation(town.Town, town.Area, town.X, town.Y, player.TownState)))
		{
			throw new InvalidDataException("Infinite Inflorescence return location conflict");
		}
		byte? exitOption = b.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await NavigateTayberrsAsync(c, valueOrDefault, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnInflorescenceAsync))
			{
				return;
			}
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnInflorescenceAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(b.State, b.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnInflorescenceAsync))
		{
			c.PreviousQuestSettlement = b.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		}
	}

	internal SpecialDungeonQuestProgress[] InflorescenceQuestPlan(InflorescenceBattle b, InflorescenceRun run, int monster, string key)
	{
		if (_runtime == null)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		CharacterRecord character = _characters.Find(run.Owner.Account, run.Owner.Character) ?? throw new InvalidDataException("Missing Infinite Inflorescence quest owner");
		return _runtime.SpecialEventPlan(character, checked(new PvfQuestObjectives.Run((int)b.State.Profile.Id, b.State.Profile.Difficulty, (int)b.State.CurrentRoom.Map.MapId)), monster, key, roomCleared: true, dungeonCleared: true);
	}

	private static int? ClearedLayerObjectiveMap(QuestAdventureState run)
	{
		if (!run.Profile.Graph || run.Profile.ObjectiveMap == 0 || run.Profile.ObjectiveMap == run.Profile.ClearMap || run.Room != run.Profile.Rooms.Length - 1)
		{
			return null;
		}
		foreach (var item in run.Profile.Rooms[run.Room].Scenes.Select((QuestAdventureRoom item, int i) => (scene: item, i - 1)))
		{
			var (scene, layer) = item;
			if (scene.Map.MapId == run.Profile.ObjectiveMap && run.Visited.Contains((run.Room, layer)))
			{
				byte[][] array = scene.Map.Records.Where((byte[] r) => !scene.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))).ToArray();
				if (array.Length != 0 && array.All((byte[] r) => run.SceneDead(run.Room, layer, BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))
				{
					return checked((int)scene.Map.MapId);
				}
			}
		}
		return null;
	}

	private static void ValidateLiveReturnVisits(QuestAdventureProfile profile)
	{
		QuestAdventureRoom[] rooms = profile.Rooms;
		foreach (QuestAdventureRoom questAdventureRoom in rooms)
		{
			QuestSceneVisit visit = questAdventureRoom.SceneVisit;
			if ((object)visit != null && visit.LiveReturnSignal && (!profile.IsOdyssey || profile.HuntMonster == 0 || questAdventureRoom.Map.MapId != profile.ClearMap || questAdventureRoom.Layers.Length != 0 || visit.TriggerDeaths.Length != 0 || !visit.ReturnDeaths.SequenceEqual(new uint[1] { profile.HuntMonster }) || visit.OutPosition.Length != 2 || visit.ReturnPosition.Length != 2 || visit.OutPosition.Concat(visit.ReturnPosition).Any((short p) => p < 0) || !questAdventureRoom.WarpTargets.Any((int[] w) => w.Length == 2 && w[0] == visit.X && w[1] == visit.Y) || !profile.Rooms.Any((QuestAdventureRoom r) => r.Map.MapId == visit.Map && r.Map.Prefix[0] == visit.X && r.Map.Prefix[1] == visit.Y)))
			{
				throw new InvalidDataException("Live return signal requires an authored Odyssey terminal visit");
			}
		}
	}

	private static void ValidateLayers(QuestAdventureProfile profile)
	{
		ValidateLiveReturnVisits(profile);
		QuestAdventureRoom[] rooms = profile.Rooms;
		foreach (QuestAdventureRoom room in rooms)
		{
			if ((room.ConditionalLayerEntry && (!profile.Graph || room.Layers.Length == 0)) || room.Layers.Any((QuestAdventureRoom layer) => layer.ConditionalLayerEntry))
			{
				throw new InvalidDataException("Conditional entry must belong to a graph base room with layers");
			}
			QuestAdventureRoom[] array = room.Scenes.ToArray();
			if (array.Any((QuestAdventureRoom scene) =>
			{
				QuestExternalSceneExit externalSceneExit = scene.ExternalSceneExit;
				return (object)externalSceneExit != null && (!profile.Graph || scene != room || room.Layers.Length != 0 || (object)room.SceneVisit != null || externalSceneExit.Cinematic <= 0 || externalSceneExit.PositionX < 0 || externalSceneExit.PositionY < 0 || room.Map.Records.Length == 0 || room.Map.Records.Any((byte[] r) =>
				{
					bool flag;
					switch (r[13])
					{
					case 0:
					case 2:
					case 3:
					case 5:
						flag = true;
						break;
					default:
						flag = false;
						break;
					}
					return !flag || BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(17)) != 0 || !room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)));
				}));
			}))
			{
				throw new InvalidDataException($"Invalid PVF external scene exit quest={profile.Quest} map={room.Map.MapId}");
			}
			if (room.WarpTargets.Any((int[] cell) => cell.Length != 2 || (cell[0] == room.Map.Prefix[0] && cell[1] == room.Map.Prefix[1]) || !profile.Rooms.Any((QuestAdventureRoom target) => target.Map.Prefix[0] == cell[0] && target.Map.Prefix[1] == cell[1])))
			{
				throw new InvalidDataException("Invalid PVF warp destination");
			}
			if (room.Layers.Any((QuestAdventureRoom layer) => layer.Layers.Length != 0 || layer.ReturnToBase || layer.Map.Prefix[0] != room.Map.Prefix[0] || layer.Map.Prefix[1] != room.Map.Prefix[1]) || (room.ReturnToBase && room.Layers.Length == 0) || array.Select((QuestAdventureRoom r) => r.Map.MapId).Distinct().Count() != array.Length || array.Any((QuestAdventureRoom scene) =>
			{
				int num = scene.NextPosition.Length;
				return (num != 0 && num != 2) || scene.NextPosition.Any((short n) => n < 0) || scene.TransitionDeaths.Any((uint code) => code == 0);
			}))
			{
				throw new InvalidDataException($"Invalid PVF scene route quest={profile.Quest} map={room.Map.MapId}");
			}
		}
		QuestAdventureRoom questAdventureRoom = profile.Rooms[^1];
		if ((profile.ClearMap != 0 && !questAdventureRoom.Scenes.Any((QuestAdventureRoom r) => r.Map.MapId == profile.ClearMap)) || (profile.ObjectiveMap != 0 && !questAdventureRoom.Scenes.Any((QuestAdventureRoom r) => r.Map.MapId == profile.ObjectiveMap)))
		{
			throw new InvalidDataException("Quest clear map is outside its final cell");
		}
	}

	private static byte[]? RequestPlacement(byte[]? request)
	{
		if (request == null || request.Length != 128)
		{
			return null;
		}
		byte[] array = MoveMapCn115.Placement(request);
		if (((ReadOnlySpan<byte>)array.AsSpan()).IndexOfAnyExcept((byte)0) < 0)
		{
			return null;
		}
		return array;
	}

	private static bool TransitionDeathsComplete(QuestAdventureState run)
	{
		return run.CurrentRoom.TransitionDeaths.All((uint code) => run.CurrentRoom.Map.Records.Where((byte[] row) => BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8)) == code).All((byte[] row) => run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)))));
	}

	private Task RejectMoveMapAsync(GameConnectionState c, CancellationToken ct, string? reason = null, QuestAdventureState? run = null, byte[]? request = null)
	{
		if (run != null && reason != null)
		{
			QuestAdventureRoom cur = run.CurrentRoom;
			string value = string.Join(",", from r in cur.Map.Records.Where((byte[] r) => !cur.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))) && !run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))).Take(6)
				select $"{BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))}:{BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))}");
			string value2 = ((request != null && request.Length >= 11) ? $"({request[0]},{request[1]},layered={request[10]})" : "none");
			_log.Write(ProtocolLogLevel.Warn, "QUEST", $"Rejected C45 reason={reason} quest={run.Profile.Quest} dungeon={run.Profile.Id} room={run.Room} layer={run.Layer} map={cur.Map.MapId} req={value2} aliveBlocking=[{value}]", c.ConnectionId);
		}
		return Send(c, 1, 45, MoveMapCn115.Failure(0), ct);
	}

	private async Task<bool> MoveLayer(GameConnectionState c, QuestAdventureState run, CancellationToken ct, byte[]? request = null)
	{
		QuestAdventureRoom questAdventureRoom = run.Profile.Rooms[run.Room];
		if (!run.Profile.Graph || run.ReturnedScenes.Contains(run.Room))
		{
			return false;
		}
		if (questAdventureRoom.Layers.Length == 0)
		{
			return await MoveExternalScene(c, run, request, ct);
		}
		int num = run.Layer + 1;
		bool flag = num == questAdventureRoom.Layers.Length && questAdventureRoom.ReturnToBase;
		if (num == questAdventureRoom.Layers.Length && !flag && !run.TerminalSceneReached && run.Room == run.Profile.Rooms.Length - 1 && run.CurrentRoom.Map.MapId == run.Profile.ClearMap)
		{
			QuestTerminalScene terminal = run.Profile.TerminalScene;
			if ((object)terminal != null && request != null && request.Length >= 11 && PvfTerminalScene.Contains(terminal, BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(2)), BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(6))))
			{
				(QuestAdventureRoom scene, int layer) source = questAdventureRoom.Scenes.Select((QuestAdventureRoom scene, int i) => (scene: scene, layer: i - 1)).Single(((QuestAdventureRoom scene, int layer) s) => s.scene.Map.MapId == terminal.ObjectiveMap);
				if (run.Visited.Contains((run.Room, source.layer)) && !source.scene.Map.Records.Any((byte[] r) => !source.scene.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))) && !run.SceneDead(run.Room, source.layer, BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))
				{
					short[] position = new short[2]
					{
						(short)((terminal.XMin + terminal.XMax) / 2),
						(short)((terminal.YMin + terminal.YMax) / 2)
					};
					RememberLayerMoveR96(run, run.Room, run.Layer, 2, position);
					RememberStoryLayerMoveR111(run, run.Room, run.Layer, 2, position);
					run.TerminalSceneReached = true;
					await InstallRoom(c, run, ct, 2, position);
					return true;
				}
				return false;
			}
		}
		if (num >= questAdventureRoom.Layers.Length && !flag)
		{
			return false;
		}
		if (!TransitionDeathsComplete(run) || (!RoomClear(run) && !run.CurrentRoom.AllowsLiveTransition))
		{
			run.DeferredLayerMove = true;
			run.DeferredLayerPlacement = RequestPlacement(request) ?? run.DeferredLayerPlacement;
			return true;
		}
		short[] nextPosition = run.CurrentRoom.NextPosition;
		byte[] nativePlacement = ((nextPosition.Length == 0) ? (RequestPlacement(request) ?? run.DeferredLayerPlacement) : null);
		RememberLayerMoveR96(run, run.Room, flag ? (-1) : num, (byte)((!flag) ? 1u : 2u), nextPosition, nativePlacement);
		RememberStoryLayerMoveR111(run, run.Room, flag ? (-1) : num, (byte)((!flag) ? 1u : 2u), nextPosition, nativePlacement);
		run.DeferredLayerMove = false;
		run.DeferredLayerPlacement = null;
		run.EntryDirection = null;
		run.Layer = (flag ? (-1) : num);
		if (flag)
		{
			run.ReturnedScenes.Add(run.Room);
		}
		await InstallRoom(c, run, ct, (byte)((!flag) ? 1u : 2u), nextPosition, forceFull: false, nativePlacement);
		return true;
	}

	internal void SaveLegacyDeparture(long account, long character, RaidTownPosition p)
	{
		SaveLegacyLocation(account, character, checked(new CharacterLocation((uint)p.TownId, (uint)p.AreaId, (ushort)p.X, (ushort)p.Y, 0)));
	}

	private void SaveLegacyLocation(long account, long character, CharacterLocation position)
	{
		if (!(ChannelOwnsTown(position.TownId) ? ((object)_characters.Find(account, character) != null) : _characters.SaveLocation(account, character, position)))
		{
			throw new InvalidDataException("Missing legacy town owner");
		}
	}

	internal bool CanEnterLegacyWaitingRoom(GameConnectionState c)
	{
		CharacterRecord characterRecord = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if ((object)characterRecord == null)
		{
			return false;
		}
		return CanMoveLegacyTown(c, new Cn115TownAreaRequest(c.QuestTownId ?? characterRecord.TownId, (!c.QuestTownId.HasValue) ? characterRecord.AreaId : c.QuestTownArea, characterRecord.X, characterRecord.Y, characterRecord.TownState, Array.Empty<byte>()));
	}

	internal bool CanMoveLegacyTown(GameConnectionState c, Cn115TownAreaRequest request)
	{
		CharacterRecord characterRecord = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if ((object)characterRecord == null || c.QuestAdventure != null || c.QuestDungeonMenu)
		{
			return false;
		}
		HashSet<ushort> completed = (from q in _characters.CompletedQuests(characterRecord.AccountId, characterRecord.Id)
			where q <= 65535
			select (ushort)q).ToHashSet();
		return _towns?.CanEnter(request.TownId, request.AreaId, characterRecord, completed) ?? false;
	}

	internal async Task MoveLegacyTownAsync(GameConnectionState c, Cn115TownAreaRequest request, CancellationToken ct)
	{
		long value = c.Session.SelectedCharacterId.Value;
		Cn110TownOwnershipR704.Lease ownerR740 = Cn110TownOwnershipR704.Capture(c, c.Session.AccountId.Value, value);
		if (Cn110TownOwnershipR704.Current(c, ownerR740))
		{
			SaveLegacyLocation(c.Session.AccountId.Value, value, new CharacterLocation(request.TownId, request.AreaId, request.X, request.Y, request.Direction));
			if (Cn110TownOwnershipR704.Current(c, ownerR740))
			{
				c.QuestTownId = request.TownId;
				c.QuestTownArea = request.AreaId;
				c.QuestTownX = request.X;
				c.QuestTownY = request.Y;
				await Cn115TownQuestRefresh.SendAsync(c, value, request.Direction, _options, ct);
				Cn110TownOwnershipR704.Current(c, ownerR740);
			}
		}
	}

	internal async Task ReturnLegacyRaidAsync(RaidBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		GameConnectionState connection = p.Connection;
		if (connection.QuestAdventure == p.State)
		{
			uint? questTownId = connection.QuestTownId;
			if (questTownId.HasValue)
			{
				uint valueOrDefault = questTownId.GetValueOrDefault();
				SaveLegacyLocation(p.Account, p.Character, new CharacterLocation(valueOrDefault, connection.QuestTownArea, connection.QuestTownX, connection.QuestTownY, 0));
			}
			await ReturnRaidAsync(p, acknowledge, ct);
		}
	}

	internal async Task OpenLegacyRaidAsync(GameConnectionState c, QuestAdventureProfile profile, CancellationToken ct)
	{
		CharacterRecord characterRecord = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing legacy raid character");
		if (characterRecord.Level < profile.MinimumLevel)
		{
			throw new InvalidDataException("Legacy dungeon minimum level is not met");
		}
		await EnterDungeonGateAsync(c, characterRecord, ct);
		await Send(c, 0, 27, Convert.FromHexString(profile.SelectionHex), ct);
		c.QuestDungeonMenu = true;
	}

	internal void ValidateLegacyRaidMember(GameConnectionState c, QuestAdventureProfile profile)
	{
		CharacterRecord characterRecord = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if ((object)characterRecord == null || characterRecord.Level < profile.MinimumLevel)
		{
			throw new InvalidDataException("Legacy dungeon minimum level is not met");
		}
	}

	internal async Task CancelLegacyRaidMenuAsync(GameConnectionState c, CancellationToken ct)
	{
		if (!c.QuestDungeonMenu || c.QuestAdventure != null)
		{
			return;
		}
		CharacterRecord character = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing legacy selection owner");
		Cn110TownOwnershipR704.Lease cancelOwnerR740 = Cn110TownOwnershipR704.Capture(c, character.AccountId, character.Id);
		if (!Cn110TownOwnershipR704.Current(c, cancelOwnerR740))
		{
			return;
		}
		await Send(c, 0, 132, new byte[1], ct);
		if (!Cn110TownOwnershipR704.Current(c, cancelOwnerR740))
		{
			return;
		}
		await Cn115TownQuestRefresh.SendAsync(c, character.Id, character.TownState, _options, ct);
		if (Cn110TownOwnershipR704.Current(c, cancelOwnerR740))
		{
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, character.Id, ct);
			if (Cn110TownOwnershipR704.Current(c, cancelOwnerR740))
			{
				c.QuestDungeonMenu = false;
			}
		}
	}

	internal async Task EnterLegacyRaidAsync(RaidBattle.Participant p, CancellationToken ct, byte? difficultyOverride = null)
	{
		GameConnectionState c = p.Connection;
		QuestAdventureState state = p.State;
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing legacy raid owner");
		await EnterDungeonGateAsync(c, character, ct);
		byte[] array = Convert.FromHexString(state.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(c, 0, 27, array, ct);
		byte[] array2 = Convert.FromHexString(state.Profile.InfoHex);
		await Send(c, 0, 28, (!difficultyOverride.HasValue) ? array2 : OzmaRaidCn115.WithChaosDifficulty(chaos: difficultyOverride.GetValueOrDefault(), info: array2), ct);
		await SendRaidRoomAsync(p, retry: true, ct);
		byte[] array3 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array3.AsSpan(1), checked((ushort)p.Character));
		await Send(c, 0, 3, array3, ct);
		p.EntrySent = true;
	}

	internal Task AcknowledgeLegionResult(GameConnectionState c, byte state, byte option, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(_options.SettlementExitHex);
		array[1] = state;
		array[2] = option;
		return Send(c, 1, 72, array, ct);
	}

	internal LegionBattle PrepareLegion(Cn115PartyDirectory.Snapshot party, PvfLegionStageProfile rules, string id, long attempt, int hpMultiplier = 1)
	{
		if (party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535) || attempt <= 0)
		{
			throw new InvalidDataException("Legion battle requires all owned seats online");
		}
		checked
		{
			long maxLegionChar = party.Members.Max((Cn115PartyDirectory.Member m) => m.Character);
			int num2 = rules.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length) + rules.DynamicMonsters.Length;
			int num = ResolveActorStart(party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster), maxLegionChar, num2);
			if (num > unchecked(65535 - num2 + 1))
			{
				throw new InvalidDataException("Legion actor ID budget exhausted; reconnect required");
			}
			GameConnectionState connection = party.Members.Single((Cn115PartyDirectory.Member m) => m.Character == party.Leader).Connection;
			connection.NextOrdinaryMonster = num;
			QuestAdventureProfile questAdventureProfile = RemapActors(connection, rules.Profile, maxLegionChar) ?? throw new InvalidDataException("Cannot reserve legion actors");
			LegionBattle legionBattle = new LegionBattle(id, attempt, rules with
			{
				Profile = questAdventureProfile
			}, hpMultiplier);
			PvfLegionStageProfile.DynamicMonster[] dynamicMonsters = rules.DynamicMonsters;
			foreach (PvfLegionStageProfile.DynamicMonster dynamicMonster in dynamicMonsters)
			{
				if (dynamicMonster.Room < 0 || dynamicMonster.Room >= questAdventureProfile.Rooms.Length || dynamicMonster.Code == 0 || dynamicMonster.Rank != 3)
				{
					throw new InvalidDataException("Invalid authored legion dynamic monster");
				}
				if (connection.NextOrdinaryMonster < 0 || connection.NextOrdinaryMonster > 65535)
				{
					throw new InvalidDataException("Legion dynamic actor ID budget exhausted; reconnect required");
				}
				legionBattle.DynamicActors.Add(new LegionBattle.DynamicActor(dynamicMonster.Room, (ushort)connection.NextOrdinaryMonster++, dynamicMonster.Code, dynamicMonster.Level, dynamicMonster.Rank));
			}
			legionBattle.InitializeMonsters();
			Cn115PartyDirectory.Member[] members = party.Members;
			foreach (Cn115PartyDirectory.Member member in members)
			{
				GameConnectionState connection2 = member.Connection;
				connection2.NextOrdinaryMonster = connection.NextOrdinaryMonster;
				QuestAdventureState state = new QuestAdventureState(questAdventureProfile)
				{
					RunId = $"{id}:{attempt}",
					Legion = legionBattle,
					PartySeat = member.Seat
				};
				legionBattle.Roster.Add(new LegionBattle.Participant(member.Account, member.Character, member.Seat, connection2, state));
			}
			return legionBattle;
		}
	}

	internal static void BindLegion(LegionBattle battle)
	{
		foreach (LegionBattle.Participant member in battle.Members)
		{
			BindLegionMember(member);
		}
	}

	private static void BindLegionMember(LegionBattle.Participant p)
	{
		GameConnectionState connection = p.Connection;
		connection.QuestAdventure = p.State;
		connection.QuestDungeonMenu = false;
		connection.PendingQuestContinuation = null;
		connection.PreviousQuestSettlement = null;
		connection.QuestContinuationRetryRequested = false;
		connection.ReturnedQuestCinematic = null;
	}

	internal static LegionBattle.Participant RebindLegion(LegionBattle battle, Cn115PartyDirectory.Member member, LegionRun run)
	{
		GameConnectionState gameConnectionState = member.Connection ?? throw new InvalidDataException("Missing legion reconnect connection");
		if (run.Attempt != battle.Attempt || !run.Owns(member.Account, member.Character, gameConnectionState.ConnectionId) || run.Id.ToString("N") != battle.RunId || gameConnectionState.QuestAdventure != null)
		{
			throw new InvalidDataException("Legion reconnect identity changed");
		}
		LegionBattle.Participant participant = battle.Members.SingleOrDefault((LegionBattle.Participant p) => p.Character == member.Character);
		if ((object)participant != null && (participant.Account != member.Account || participant.Seat != member.Seat))
		{
			throw new InvalidDataException("Legion reconnect roster changed");
		}
		LegionRun.Life life = run.MemberLife(member.Character);
		QuestAdventureState questAdventureState = new QuestAdventureState(battle.Rules.Profile)
		{
			RunId = $"{battle.RunId}:{battle.Attempt}",
			Legion = battle,
			PartySeat = member.Seat,
			Room = (participant?.State.Room ?? 0),
			Clear = (run.State != LegionRun.RunState.Fighting),
			LegionPlacement = (participant?.State.LegionPlacement.ToArray() ?? Array.Empty<byte>())
		};
		LegionRun.RunState state = run.State;
		bool flag = (questAdventureState.Settled = ((state == LegionRun.RunState.Result || state == LegionRun.RunState.PhaseComplete) ? true : false));
		questAdventureState.Life = (((object)life == null) ? null : new DungeonCharacterLife(member.Character, life.Generation, life.Dead && !flag, life.X, life.Y));
		QuestAdventureState questAdventureState2 = questAdventureState;
		if ((object)participant != null)
		{
			foreach (KeyValuePair<int, int> layerCursor in participant.State.LayerCursors)
			{
				questAdventureState2.LayerCursors.Add(layerCursor.Key, layerCursor.Value);
			}
			if (participant.Connection == gameConnectionState)
			{
				questAdventureState2.LifeRequests.UnionWith(participant.State.LifeRequests);
			}
			if (participant.Connection.QuestAdventure == participant.State)
			{
				participant.Connection.QuestAdventure = null;
			}
			battle.Roster.Remove(participant);
		}
		int num = battle.Rules.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records).Select((Func<byte[], int>)((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))))
			.Concat(((IEnumerable<LegionBattle.DynamicActor>)battle.Monsters).Select((Func<LegionBattle.DynamicActor, int>)((LegionBattle.DynamicActor m) => m.Actor)))
			.DefaultIfEmpty(0)
			.Max();
		gameConnectionState.NextOrdinaryMonster = Math.Max(gameConnectionState.NextOrdinaryMonster, checked(num + 1));
		LegionBattle.Participant participant2 = new LegionBattle.Participant(member.Account, member.Character, member.Seat, gameConnectionState, questAdventureState2);
		battle.Roster.Add(participant2);
		BindLegionMember(participant2);
		return participant2;
	}

	internal async Task EnterLegionAsync(LegionBattle.Participant member, CancellationToken ct, Func<Task>? nativeState = null)
	{
		GameConnectionState c = member.Connection;
		QuestAdventureState run = member.State;
		CharacterRecord character = _characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Missing legion character");
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1340EnterLegionAsync = Cn110TownReturnOwnershipR780.Capture(c, run, member.Account, member.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterLegionAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(c, character, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterLegionAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(run.Profile.SelectionHex);
		if (array.Length < 3)
		{
			throw new InvalidDataException("Missing CN dungeon selection envelope");
		}
		array[0] = 1;
		array[1] = 0;
		if (member.PreservePreviousScene)
		{
			array[1] = 1;
			array[2] = run.Legion.Rules.ContinuationPreservationMask;
		}
		await Send(c, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterLegionAsync))
		{
			return;
		}
		if (nativeState != null)
		{
			await nativeState();
			if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterLegionAsync))
			{
				return;
			}
		}
		await Send(c, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterLegionAsync))
		{
			return;
		}
		await InstallRoom(c, run, ct, (run.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, run.LegionPlacement);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterLegionAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)member.Character));
			await Send(c, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterLegionAsync))
			{
				member.EntrySent = true;
				member.RoomSent = true;
			}
		}
	}

	internal Task LegionDeathAsync(GameConnectionState c, ushort actor, CancellationToken ct)
	{
		return Send(c, 0, 38, MonsterDeathCn115.Build(actor, Convert.FromHexString(_options.MonsterDeathTrailerHex)), ct);
	}

	internal async Task LegionLoadedAsync(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		if (run.Layer == -1)
		{
			LegionBattle.DynamicActor[] dynamic = run.Legion.Monsters.Where((LegionBattle.DynamicActor m) => m.Room == run.Room).ToArray();
			if (dynamic != null && dynamic.Length != 0)
			{
				await Send(c, 0, 2194, BakalBattleCn115.EncodeMonsters(dynamic.Select((LegionBattle.DynamicActor m) => m.Native()).ToArray()), ct);
				foreach (LegionBattle.DynamicActor item in dynamic.Where((LegionBattle.DynamicActor m) => run.Dead.Contains(m.Actor)))
				{
					await LegionDeathAsync(c, item.Actor, ct);
				}
			}
		}
		foreach (ushort item2 in run.CurrentRoom.Map.Records.Select((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).Where(run.Dead.Contains))
		{
			await LegionDeathAsync(c, item2, ct);
		}
		if (Legions != null)
		{
			await Legions.LoadedAsync(c, run, ct);
		}
	}

	internal async Task MoveLegionAsync(GameConnectionState c, QuestAdventureState run, int target, byte? direction, byte[] placement, CancellationToken ct)
	{
		LegionBattle legion = run.Legion;
		LegionBattle.Participant[] array = (legion.Rules.IndividualMovement ? legion.Members.Where((LegionBattle.Participant participant) => participant.Connection == c).ToArray() : legion.Members.ToArray());
		if (array.Length == 0 || array.Any((LegionBattle.Participant participant) => participant.Connection.QuestAdventure != participant.State || !participant.State.Loaded || participant.State.Clear || (participant.State.Life?.Dead ?? false)))
		{
			return;
		}
		LegionBattle.Participant[] array2 = array;
		foreach (LegionBattle.Participant obj in array2)
		{
			obj.State.EntryDirection = direction;
			obj.State.Room = target;
			obj.State.Loaded = false;
			obj.State.LegionPlacement = placement.ToArray();
			obj.RoomSent = false;
		}
		Legions?.PersistBattleSceneR208(c, legion, "move");
		LegionBattle.Participant[] array3 = array;
		LegionBattle.Participant[] array4 = array3;
		foreach (LegionBattle.Participant p in array4)
		{
			try
			{
				await SendLegionRoomAsync(p, retry: false, ct);
			}
			catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException error && Cn110PartyRoomMoveIsolationR65.IsDisconnectedRecipient(error, p.Connection, ct)))
			{
				_log.Write(ProtocolLogLevel.Warn, "LEGION", "Committed movement send failed: " + ex.Message, p.Connection.ConnectionId);
			}
		}
	}

	internal async Task SendLegionRoomAsync(LegionBattle.Participant member, bool retry, CancellationToken ct)
	{
		GameConnectionState c = member.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1340SendLegionRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, member.State, member.Account, member.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1340SendLegionRoomAsync))
		{
			GameConnectionState[]? observers = (member.State.Legion.Rules.IndividualMovement && member.EntrySent)
				? (from m in member.State.Legion.Members
					where m != member && m.EntrySent && m.RoomSent && m.Connection.QuestAdventure == m.State && !m.Connection.Disconnected.IsCancellationRequested
					select m.Connection).ToArray()
				: null;
			await InstallRoom(member.Connection, member.State, ct, (member.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, retry, member.State.LegionPlacement, observers);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1340SendLegionRoomAsync))
			{
				member.RoomSent = true;
			}
		}
	}

	internal async Task ReturnLegionAsync(LegionBattle.Participant member, bool acknowledgeExit, CancellationToken ct, bool townBeforeReturn = false)
	{
		GameConnectionState c = member.Connection;
		if (c.QuestAdventure != member.State || c.Session.AccountId != member.Account || c.Session.SelectedCharacterId != member.Character)
		{
			return;
		}
		CharacterRecord character = _characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Missing legion owner on return");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR1040ReturnLegionAsync = Cn110TownReturnOwnershipR780.Capture(c, member.State, member.Account, member.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnLegionAsync))
		{
			return;
		}
		RestoreTownPlacement(c, character);
		if (townBeforeReturn)
		{
			await Cn115TownQuestRefresh.SendAsync(c, member.Character, character.TownState, _options, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnLegionAsync))
			{
				return;
			}
		}
		await Send(c, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnLegionAsync))
		{
			return;
		}
		if (acknowledgeExit)
		{
			await Send(c, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnLegionAsync))
			{
				return;
			}
		}
		if (!townBeforeReturn)
		{
			await Cn115TownQuestRefresh.SendAsync(c, member.Character, character.TownState, _options, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnLegionAsync))
			{
				return;
			}
		}
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnLegionAsync))
		{
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, member.Character, ct);
		}
	}

	internal async Task ReturnLegionCampAsync(Cn115PartyDirectory.Member member, PvfLegionCatalog.Area camp, CancellationToken ct)
	{
		GameConnectionState c = member.Connection;
		LogicalSession.IdentityStamp identity2;
		checked
		{
			if (c != null)
			{
				LogicalSession.IdentityStamp? identity = member.Identity;
				if (identity.HasValue)
				{
					identity2 = identity.GetValueOrDefault();
					if (!Current())
					{
						throw new IOException("Camp recipient changed");
					}
					CharacterRecord characterRecord = _characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Missing legion camp owner");
					if (c.QuestAdventure != null)
					{
						throw new InvalidDataException("Return battle before leaving the legion camp");
					}
					c.QuestTownId = (uint)camp.Town;
					c.QuestTownArea = (uint)camp.Index;
					c.QuestTownX = (ushort)camp.X;
					c.QuestTownY = (ushort)camp.Y;
					await Cn115TownQuestRefresh.SendAsync(c, member.Character, characterRecord.TownState, _options, ct);
					if (!Current() || c.QuestAdventure != null)
					{
						throw new IOException("Camp recipient changed during transfer");
					}
					await Cn115TownQuestRefresh.RestoreUserStateAsync(c, member.Character, ct);
					return;
				}
			}
			throw new IOException("Camp recipient disconnected");
		}
		bool Current()
		{
			if (!c.StreamBroken && !c.Disconnected.IsCancellationRequested && c.Session.Owns(identity2) && identity2.Account == member.Account)
			{
				return identity2.Character == member.Character;
			}
			return false;
		}
	}

	internal MeisterBattle PrepareMeister(Cn115PartyDirectory.Snapshot party, QuestAdventureProfile source, MeisterRun run)
	{
		bool flag = party.RunId != run.Id.ToString("N");
		if (!flag)
		{
			MeisterRun.RunState state = run.State;
			flag = (state != MeisterRun.RunState.Fighting && (uint)(state - 3) > 2u) || 1 == 0;
		}
		if (flag || party.Members.Length == 0 || party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Laboratory requires its owned roster");
		}
		GameConnectionState connection = party.Members.First().Connection;
		long maxMeisterChar = run.Members.Max((MeisterRun.Member m) => m.Character);
		int meisterActors = source.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		int num = ResolveActorStart(party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster), maxMeisterChar, meisterActors);
		if (num > 65535 - meisterActors + 1)
		{
			throw new InvalidDataException("Laboratory actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile profile = RemapActors(connection, source, maxMeisterChar) ?? throw new InvalidDataException("Cannot reserve laboratory actors");
		MeisterBattle meisterBattle = new MeisterBattle(run.Id.ToString("N"), run.Attempt, run.Phase, profile);
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			member.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindMeister(meisterBattle, member, run);
		}
		return meisterBattle;
	}

	internal static void RebindMeister(MeisterBattle battle, Cn115PartyDirectory.Member member, MeisterRun run)
	{
		GameConnectionState c = member.Connection ?? throw new InvalidDataException("Offline laboratory member");
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Laboratory reconnect owner changed");
		}
		if (!battle.Roster.Any((MeisterBattle.Participant p) => p.Connection == c && p.Character == member.Character))
		{
			battle.Roster.RemoveAll((MeisterBattle.Participant p) => p.Character == member.Character);
			int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => MeisterBattle.Cell(r) == run.Position);
			if (num < 0)
			{
				throw new InvalidDataException("Laboratory location is missing");
			}
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max());
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				Meister = battle,
				PartySeat = member.Seat,
				Room = num
			};
			battle.Roster.Add(new MeisterBattle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState));
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshMeister(battle, run);
		}
	}

	internal static void RefreshMeister(MeisterBattle battle, MeisterRun run)
	{
		if (run.Id.ToString("N") != battle.RunId || run.Attempt != battle.Attempt || run.Phase != battle.Phase)
		{
			throw new InvalidDataException("Laboratory battle generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			QuestAdventureRoom questAdventureRoom = battle.Profile.Rooms[i];
			byte[][] records = questAdventureRoom.Map.Records;
			if (!battle.Deaths.TryGetValue((i, -1), out HashSet<ushort> value))
			{
				HashSet<ushort> hashSet = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
				value = hashSet;
			}
			for (int j = 0; j < records.Length; j++)
			{
				if (!run.ActorAlive(run.Phase, MeisterBattle.Cell(questAdventureRoom), j))
				{
					value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[j].AsSpan(6)));
				}
			}
		}
		foreach (MeisterBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			Cn110AdvancedResultReplayR136.RestoreCurrentDeaths(state, battle.Deaths);
			QuestAdventureState questAdventureState = state;
			if (questAdventureState.AdvancedResult == null)
			{
				Cn110AdvancedResult cn110AdvancedResult = (questAdventureState.AdvancedResult = new Cn110AdvancedResult());
			}
			bool flag = !p.EntrySent;
			if (flag)
			{
				MeisterRun.RunState state2 = run.State;
				bool flag2 = (uint)(state2 - 4) <= 1u;
				flag = flag2;
			}
			if (flag)
			{
				PvfMeisterCatalog.Cell cell = MeisterBattle.Cell(state.CurrentRoom);
				state.AdvancedResult.RestoreActors(state.CurrentRoom.Map.Records, from d in run.GroundDrops
					where d.Character == p.Character && d.Cell == cell && d.Phase == run.Phase && !d.PickedSlot.HasValue
					select d.MonsterSlot);
			}
			bool clear = (uint)(run.State - 4) <= 2u;
			state.Clear = clear;
			MeisterRun.Member member = run.Members.Single((MeisterRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead && run.State != MeisterRun.RunState.Result, member.X, member.Y));
		}
	}

	internal async Task EnterMeisterAsync(MeisterBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing laboratory character");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1340EnterMeisterAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterMeisterAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(p.Connection, character, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterMeisterAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterMeisterAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterMeisterAsync))
		{
			return;
		}
		await SendMeisterRoomAsync(p, full: true, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterMeisterAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
			await Send(p.Connection, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterMeisterAsync))
			{
				p.EntrySent = true;
			}
		}
	}

	internal async Task SendMeisterRoomAsync(MeisterBattle.Participant p, bool full, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1340SendMeisterRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1340SendMeisterRoomAsync))
		{
			if (full)
			{
				p.State.AdvancedResult?.StartFullRoom();
			}
			await InstallRoom(p.Connection, p.State, ct, 0, null, full, p.State.MeisterPlacement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1340SendMeisterRoomAsync))
			{
				p.RoomSent = true;
			}
		}
	}

	internal async Task LoadMeisterAsync(MeisterBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal async Task MoveMeisterAsync(MeisterBattle battle, int room, byte? direction, byte[] placement, CancellationToken ct)
	{
		foreach (MeisterBattle.Participant member in battle.Members)
		{
			member.State.Room = room;
			member.State.EntryDirection = direction;
			member.State.MeisterPlacement = placement.ToArray();
			member.State.Loaded = false;
			member.RoomSent = false;
		}
		foreach (MeisterBattle.Participant p in battle.Members)
		{
			try
			{
				await SendMeisterRoomAsync(p, full: false, ct);
			}
			catch (IOException ex)
			{
				_log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed move retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyRoomMoveIsolationR65.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				_log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed move retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
	}

	internal async Task ReturnMeisterAsync(MeisterBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		if (p.Connection.QuestAdventure != p.State || p.Connection.Session.AccountId != p.Account || p.Connection.Session.SelectedCharacterId != p.Character)
		{
			return;
		}
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing laboratory return owner");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease returnOwnerR1040ReturnMeisterAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnMeisterAsync))
		{
			return;
		}
		await NotifyCn110ContentCompletionAsync(p.Connection, p.Account, p.Character, p.State, "meister", ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnMeisterAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnMeisterAsync))
		{
			return;
		}
		if (acknowledge)
		{
			await Send(p.Connection, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnMeisterAsync))
			{
				return;
			}
		}
		await Cn115TownQuestRefresh.SendAsync(p.Connection, p.Character, character.TownState, _options, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnMeisterAsync))
		{
			p.Connection.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(p.Connection);
			p.Connection.QuestDungeonMenu = false;
			p.Connection.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(p.Connection, p.Character, ct);
		}
	}

	internal async Task PresentMeisterCardsAsync(GameConnectionState c, QuestAdventureProfile profile, byte[] cards, CancellationToken ct)
	{
		byte[] result = Convert.FromHexString(profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(9), checked((ushort)c.Session.SelectedCharacterId.Value));
		await Send(c, 0, 31, Convert.FromHexString(profile.ClearHex), ct);
		await Send(c, 0, 34, result, ct);
		await Send(c, 0, 35, cards, ct, compressed: true);
	}

	internal Task EchoMeisterMovieAsync(GameConnectionState c, byte edge, CancellationToken ct)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt16LittleEndian(array, checked((ushort)c.Session.SelectedCharacterId.Value));
		array[2] = edge;
		array[3] = 1;
		Convert.FromHexString(_options.StoryEchoTrailerHex).CopyTo(array, 4);
		return Send(c, 0, 170, array, ct);
	}

	internal async Task AcknowledgeMeisterCardAsync(GameConnectionState c, ushort opcode, CancellationToken ct)
	{
		ushort op = opcode;
		await Send(c, 1, op, Convert.FromHexString(opcode switch
		{
			69 => _options.SettlementReadyHex, 
			70 => _options.SettlementLayoutHex, 
			71 => _options.SettlementFreeSelectionHex, 
			_ => throw new InvalidDataException("Unsupported laboratory card acknowledgement"), 
		}), ct);
		if (opcode == 70)
		{
			await SendSettlementCardsClosed261Async(c, c.QuestAdventure?.Profile.Id ?? 0, ct);
		}
	}

	internal Task SendMistDeathAsync(GameConnectionState c, ushort actor, string type, CancellationToken ct)
	{
		ushort monster = actor;
		IReadOnlyList<DungeonDropCn115.Drop> drops = Array.Empty<DungeonDropCn115.Drop>();
		bool boss;
		switch (type)
		{
		case "mu":
		case "terminus":
		case "terminus2":
			boss = true;
			break;
		default:
			boss = false;
			break;
		}
		return Send(c, 0, 38, DungeonDropCn115.CompactDeath(monster, drops, boss), ct);
	}

	internal async Task EnterMistRaidAsync(RaidBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Mist owner");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		await Send(p.Connection, 0, 27, Convert.FromHexString(p.State.Profile.SelectionHex), ct);
		await Send(p.Connection, 0, 28, MistRaidCn115.EntryInfo(Convert.FromHexString(p.State.Profile.InfoHex)), ct);
		await SendRaidRoomAsync(p, retry: true, ct);
		await SendRaidSceneUsersAsync(p, ct);
		p.EntrySent = true;
	}

	internal Task LeaveMistCrossingSceneAsync(RaidBattle.Participant p, CancellationToken ct)
	{
		return Send(p.Connection, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
	}

	internal async Task EnterMistCrossingAsync(RaidBattle.Participant p, byte continuationMask, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Mist crossing owner");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		if (array.Length < 3)
		{
			throw new InvalidDataException("Missing Mist crossing loading envelope");
		}
		array[0] = 0;
		array[1] = 1;
		array[2] = continuationMask;
		await Send(p.Connection, 0, 27, array, ct);
		await Send(p.Connection, 0, 28, MistRaidCn115.EntryInfo(Convert.FromHexString(p.State.Profile.InfoHex)), ct);
		await SendRaidRoomAsync(p, retry: true, ct, sendStatus: false);
		p.EntrySent = true;
	}

	internal Task FinishMistCrossingAsync(RaidBattle.Participant p, CancellationToken ct)
	{
		return SendRaidSceneUsersAsync(p, ct);
	}

	private async Task ResumeNpcRangeCallbacks(GameConnectionState c, CharacterRecord character, CancellationToken ct)
	{
		PendingNpcRangeCallback[] array = c.PendingNpcRangeCallbacks.Values.ToArray();
		PendingNpcRangeCallback[] array2 = array;
		foreach (PendingNpcRangeCallback pending in array2)
		{
			PvfQuestChain chain = _progression.Chain;
			if (pending.Character == character.Id && !c.QuestDungeonMenu && c.QuestAdventure == null && (c.QuestTownId != pending.Town || c.QuestTownArea != pending.Area) && chain?.Objective(pending.Quest) is PvfQuestObjectives.TownRange { Scenario: null } && _characters.ActiveQuests(character.AccountId, character.Id).Any((QuestRecord q) => q.Id == pending.Quest))
			{
				continue;
			}
			if (pending.Character != character.Id || c.QuestTownId != pending.Town || c.QuestTownArea != pending.Area || c.QuestDungeonMenu || c.QuestAdventure != null || chain == null || !chain.CanAccept(character, pending.Quest, _characters.CompletedQuests(character.AccountId, character.Id)) || !_characters.ActiveQuests(character.AccountId, character.Id).Any((QuestRecord q) => q.Id == pending.Quest))
			{
				c.PendingNpcRangeCallbacks.Remove(pending.Quest);
				continue;
			}
			Cn115QuestRuntime runtime = _runtime;
			if (runtime != null && runtime.Callback(character, pending.Quest, new PvfQuestObjectives.Placement((int)pending.Town, (int)pending.Area, c.QuestTownX, c.QuestTownY), null, c.QuestObservedCinematics, menu: false, 0u, 0))
			{
				c.QuestProgressChanged = true;
				await new Cn115QuestProgressHandler(_progression, _options).HandleAsync(c, pending.Frame, ct);
				c.PendingNpcRangeCallbacks.Remove(pending.Quest);
				_log.Write(ProtocolLogLevel.Info, "QUEST", $"Resumed NPC range callback quest={pending.Quest}; town={pending.Town}/{pending.Area} position={c.QuestTownX},{c.QuestTownY}", c.ConnectionId);
			}
		}
	}

	internal uint OculusClearGold(QuestAdventureProfile profile, SpecialDungeonOwner owner, Random random)
	{
		CharacterRecord characterRecord = _characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing Oculus reward owner");
		if (!profile.DisableCardReward)
		{
			return _ordinaryRewards?.ClearGold(characterRecord.Level, random, profile.Difficulty, profile.Id) ?? 0;
		}
		return 0u;
	}

	internal OculusBattle PrepareOculus(Cn115PartyDirectory.Snapshot party, QuestAdventureProfile source, OculusRun run, Cn115OculusPreparation preparation)
	{
		bool flag = party.RunId != run.Id.ToString("N");
		if (!flag)
		{
			OculusRun.RunState state = run.State;
			flag = (state != OculusRun.RunState.Fighting && (uint)(state - 4) > 1u) || 1 == 0;
		}
		if (flag || party.Members.Length == 0 || party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Oculus requires its owned roster");
		}
		GameConnectionState connection = party.Members.First().Connection;
		long maxOculusChar = run.Members.Max((OculusRun.Member m) => m.Character);
		int oculusActors = source.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		int num = ResolveActorStart(party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster), maxOculusChar, oculusActors);
		if (num > 65535 - oculusActors + 1)
		{
			throw new InvalidDataException("Oculus actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile profile = RemapActors(connection, source, maxOculusChar) ?? throw new InvalidDataException("Cannot reserve Oculus actors");
		OculusBattle oculusBattle = new OculusBattle(run.Id.ToString("N"), run.Attempt, profile, preparation);
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			member.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindOculus(oculusBattle, member, run);
		}
		return oculusBattle;
	}

	internal static void RebindOculus(OculusBattle battle, Cn115PartyDirectory.Member member, OculusRun run)
	{
		GameConnectionState c = member.Connection ?? throw new InvalidDataException("Offline Oculus member");
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Oculus reconnect owner changed");
		}
		if (!battle.Roster.Any((OculusBattle.Participant p) => p.Connection == c && p.Character == member.Character))
		{
			battle.Roster.RemoveAll((OculusBattle.Participant p) => p.Character == member.Character);
			int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => OculusBattle.Cell(r) == run.Encounter.Cell);
			if (num < 0)
			{
				throw new InvalidDataException("Oculus location is missing");
			}
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max());
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				Oculus = battle,
				PartySeat = member.Seat,
				Room = num
			};
			battle.Roster.Add(new OculusBattle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState));
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshOculus(battle, run);
		}
	}

	internal static void RefreshOculus(OculusBattle battle, OculusRun run)
	{
		if (run.Id.ToString("N") != battle.RunId || run.Attempt != battle.Attempt)
		{
			throw new InvalidDataException("Oculus battle generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			byte[][] records = battle.Profile.Rooms[i].Map.Records;
			if (!battle.Deaths.TryGetValue((i, -1), out HashSet<ushort> value))
			{
				HashSet<ushort> hashSet = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
				value = hashSet;
			}
			for (int j = 0; j < records.Length; j++)
			{
				if (!run.Encounter.ActorAlive(i, j))
				{
					value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[j].AsSpan(6)));
				}
			}
		}
		foreach (OculusBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			bool clear = (uint)(run.State - 4) <= 2u;
			state.Clear = clear;
			OculusRun.Member member = run.Members.Single((OculusRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead && run.State != OculusRun.RunState.Result, member.X, member.Y));
		}
	}

	internal async Task EnterOculusAsync(OculusBattle.Participant p, OculusRun run, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Oculus character");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await p.State.Oculus.Preparation.Fields(p.Connection, run, ct, enteringRoom: true);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await SendOculusRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendOculusRoomAsync(OculusBattle.Participant p, bool full, CancellationToken ct)
	{
		await InstallRoom(p.Connection, p.State, ct, 0, null, full, p.State.OculusPlacement);
		p.RoomSent = true;
	}

	internal async Task LoadOculusAsync(OculusBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal async Task MoveOculusAsync(OculusBattle battle, int room, byte? direction, byte[] placement, CancellationToken ct)
	{
		foreach (OculusBattle.Participant member in battle.Members)
		{
			member.State.Room = room;
			member.State.EntryDirection = direction;
			member.State.OculusPlacement = placement.ToArray();
			member.State.Loaded = false;
			member.RoomSent = false;
		}
		foreach (OculusBattle.Participant p in battle.Members)
		{
			try
			{
				await SendOculusRoomAsync(p, full: false, ct);
			}
			catch (IOException ex)
			{
				_log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed move retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyRoomMoveIsolationR65.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				_log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed move retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
	}

	internal Task ReturnOculusAsync(OculusBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		return ReturnPartyMovieScene(p.Connection, p.State, p.Account, p.Character, p.Delivery, p.State.Oculus.Preparation.WaitingArea(p.State.Profile.Id), acknowledge, ct);
	}

	private async Task RefreshOdysseyAwakeningAsync(GameConnectionState c, CharacterRecord previous, CharacterRecord saved, CancellationToken ct)
	{
		if (Odyssey == null || !previous.IsOdyssey || saved.Awakening <= previous.Awakening || _inventory == null)
		{
			return;
		}
		Cn115Skills skills = _progression.Skills;
		if (skills != null && c.SkillSlotsReadyCharacter == saved.Id)
		{
			byte[][] refresh = _inventory.BuildRefresh(c, saved);
			await c.Sink.SendAsync(refresh[0], "CN115 Odyssey awakened character identity", ct);
			await skills.SendAsync(c, saved, "CN115 Odyssey awakened skill pages and SP", ct);
			await c.Sink.SendAsync(refresh[1], "CN115 Odyssey awakened character skill stats", ct);
			if (refresh.Length == 3)
			{
				await c.Sink.SendAsync(refresh[2], "CN115 restore scene state after Odyssey awakening", ct);
			}
			c.SkillLevelSent = saved.Level;
			c.CombatLevelSent = saved.Level;
			_log.Write(ProtocolLogLevel.Info, "ODYSSEY", $"Synced awakening stage={previous.Awakening}->{saved.Awakening} level={saved.Level}", c.ConnectionId);
		}
	}

	private async Task<bool> CrossOdysseyAsync(GameConnectionState c, CharacterRecord character, QuestAdventureState previous, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 61 || Odyssey == null || !character.IsOdyssey || !previous.Settled || !previous.Clear || !Cn115Odyssey.ClearReady(previous))
		{
			return true;
		}
		BakalBattleCn115.Crossing request = BakalBattleCn115.ParseCrossing(Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 2062, frame.Span.Slice(13), encrypt: false));
		if (request.Dungeon <= 0)
		{
			return true;
		}
		QuestAdventureProfile questAdventureProfile = PvfMazeSelection.Choose(OrdinaryProfiles.Where((QuestAdventureProfile p) => p.IsOdyssey && p.Id == (uint)request.Dungeon).ToArray(), Random.Shared);
		bool flag = (object)questAdventureProfile == null || !Odyssey.CanEnter(character, questAdventureProfile);
		if (!flag)
		{
			int difficulty = request.Difficulty;
			flag = ((difficulty < 0 || difficulty > 255) ? true : false);
		}
		if (flag || !questAdventureProfile.EntryDifficulties.Contains((byte)request.Difficulty))
		{
			return true;
		}
		QuestAdventureProfile profile = RemapActors(c, questAdventureProfile.SelectDifficulty((byte)request.Difficulty), character.Id);
		if ((object)profile == null)
		{
			return true;
		}
		QuestAdventureState questAdventureState = (c.QuestAdventure = new QuestAdventureState(profile));
		QuestAdventureState next = questAdventureState;
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		c.PendingTownTeleport = null;
		await Send(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct);
		await Send(c, 0, 27, Convert.FromHexString(profile.SelectionHex), ct);
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		await InstallRoom(c, next, ct, 0);
		byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)character.Id));
		await Send(c, 0, 3, array, ct);
		_log.Write(ProtocolLogLevel.Info, "ODYSSEY", $"Direct next dungeon={previous.Profile.Id}->{profile.Id}; awaiting native loading", c.ConnectionId);
		return true;
	}

	private async Task<bool> CrossEndkeeperAsync(GameConnectionState c, CharacterRecord character, QuestAdventureState previous, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 61 || Fatigue == null || _inventory == null || _ordinaryRewards == null || TunerAdmission == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "ENDKEEPER", $"Reentry ignored frameLength={frame.Length} settled={previous.Settled} clear={previous.Clear}", c.ConnectionId);
			return true;
		}
		byte[] array = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 2062, frame.Span.Slice(13), encrypt: false);
		if (array.Length != 48)
		{
			_log.Write(ProtocolLogLevel.Warn, "ENDKEEPER", $"Reentry invalid bodyLength={array.Length}", c.ConnectionId);
			return true;
		}
		BakalBattleCn115.Crossing crossing = BakalBattleCn115.ParseCrossing(array);
		_log.Write(ProtocolLogLevel.Info, "ENDKEEPER", $"Reentry request dungeon={crossing.Dungeon} difficulty={crossing.Difficulty} prefix={crossing.NativePrefix} mode={crossing.NativeMode} xy=({crossing.X},{crossing.Y}) spawn=({crossing.SpawnX},{crossing.SpawnY}) size=({crossing.Width},{crossing.Height}) previous={previous.Profile.Id}", c.ConnectionId);
		if (crossing.NativePrefix != 254)
		{
			_log.Write(ProtocolLogLevel.Warn, "ENDKEEPER", $"Reentry rejected prefix={crossing.NativePrefix}", c.ConnectionId);
			return true;
		}
		if (crossing.Dungeon != 0 && crossing.Dungeon != (int)previous.Profile.Id)
		{
			_log.Write(ProtocolLogLevel.Warn, "ENDKEEPER", $"Reentry rejected dungeon={crossing.Dungeon} previous={previous.Profile.Id}", c.ConnectionId);
			return true;
		}
		Cn110TunerBattle tunerBattle = previous.TunerBattle;
		if (tunerBattle != null)
		{
			List<Cn110TunerBattle.Participant> members = tunerBattle.Members;
			if (members != null && members.Count > 1)
			{
				_log.Write(ProtocolLogLevel.Warn, "ENDKEEPER", $"Reentry rejected for multiplayer party size={previous.TunerBattle.Members.Count}", c.ConnectionId);
				await AbortTunerReentryToTownAsync(c, character, previous, "组队模式不支持无缝再次挑战", sendCrossingFailure: true, ct);
				return true;
			}
		}
		RestoreTownPlacement(c, character);
		ReleaseTunerRecoveryR129(character, previous);
		previous.FreeRetryCosts = null;
		c.QuestAdventure = null;
		ResetOrdinaryMonsterBaseline(c);
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		c.PendingTownTeleport = null;
		byte[] array2 = Convert.FromHexString(previous.Profile.RequestHex);
		array2[4] = previous.Profile.Difficulty;
		string reentryFailure = null;
		List<Cn110TunerBattle.Participant> list = await TryEnterTunerCoreAsync(c, array2, sendEntry: false, refuseOnFailure: false, ct, (string msg) =>
		{
			reentryFailure = msg;
		});
		if (list == null || list.Count == 0)
		{
			string reason = ((reentryFailure != null) ? FormatTunerDenialMessage(reentryFailure) : "当前入场条件不满足");
			await AbortTunerReentryToTownAsync(c, character, previous, reason, sendCrossingFailure: true, ct);
			return true;
		}
		Cn110TunerBattle.Participant participant = list[0];
		QuestAdventureState next = participant.State;
		QuestAdventureProfile profile = next.Profile;
		await Send(c, 0, 2281, Convert.FromHexString(_options.EndkeeperReentryStateHex), ct);
		await Cn115TownQuestRefresh.SendAsync(c, character.Id, character.TownState, _options, ct);
		await Send(c, 0, 36, AdventureStatus(next, next.CurrentRoom), ct);
		byte[] array3 = Convert.FromHexString(_options.DungeonGateAreaHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array3, checked((ushort)character.Id));
		BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(2), c.QuestTownId.Value);
		BinaryPrimitives.WriteUInt16LittleEndian(array3.AsSpan(10), c.QuestTownX);
		BinaryPrimitives.WriteUInt16LittleEndian(array3.AsSpan(12), c.QuestTownY);
		array3[14] = character.TownState;
		await Send(c, 0, 23, array3, ct);
		await Send(c, 0, 27, Convert.FromHexString(profile.SelectionHex), ct);
		await _inventory.SendBagsAsync(c, character, ct);
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		await SendBoundaryAttunementReward2853Async(c, next, ct);
		await InstallRoom(c, next, ct, 0);
		await Send(c, 1, 2062, Convert.FromHexString("01000000000000000000000000000000"), ct);
		await SendDungeonUserStateAsync(c, character.Id, ct);
		if (_inventory.BuffSwap != null)
		{
			await _inventory.BuffSwap.SendAsync(c, character, force: true, ct);
		}
		participant.EntrySent = participant.Current;
		_log.Write(ProtocolLogLevel.Info, "ENDKEEPER", $"Reentry accepted dungeon={profile.Id} difficulty={profile.Difficulty} boost={next.Abyss?.RewardBoostIndex} plannedDrops={next.Abyss?.Cores.Length}", c.ConnectionId);
		return true;
	}

	internal OriginBattle PrepareOrigin(GameConnectionState c, OriginRun run, Cn115OriginPreparation preparation)
	{
		if (!run.Owns(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), c.ConnectionId) || run.ActorAttempt != run.Attempt)
		{
			throw new InvalidDataException("Tower of Origin scene ownership changed");
		}
		c.NextOrdinaryMonster = run.ActorStart;
		QuestAdventureProfile profile = RemapActors(c, run.Encounter.Scene.Profile, run.Owner.Character) ?? throw new InvalidDataException("Tower of Origin actor reservation exhausted");
		OriginBattle originBattle = new OriginBattle(run.Id.ToString("N"), run.Attempt, c, profile, preparation)
		{
			FromMenu = c.QuestDungeonMenu
		};
		originBattle.State.Origin = originBattle;
		c.QuestAdventure = originBattle.State;
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		RefreshOrigin(originBattle, run);
		return originBattle;
	}

	internal static void RefreshOrigin(OriginBattle battle, OriginRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("Tower of Origin scene generation changed");
		}
		QuestAdventureState state = battle.State;
		foreach (SemiraidEncounter.Death death in run.Encounter.Deaths)
		{
			state.Room = death.Room;
			state.Layer = death.Layer;
			state.Dead.Add(BinaryPrimitives.ReadUInt16LittleEndian(state.CurrentRoom.Map.Records[death.Slot].AsSpan(6)));
		}
		state.Room = run.Encounter.Room;
		state.Layer = run.Encounter.Layer;
		bool clear = (uint)(run.State - 3) <= 1u;
		state.Clear = clear;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterOriginAsync(OriginBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Tower of Origin owner");
		await EnterSpecialGateAsync(c, player, battle.FromMenu, Convert.FromHexString(profile.SelectionHex), ct);
		await battle.Preparation.PublishInfoAsync(battle, ct);
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		await SendOriginRoomAsync(battle, ct);
		byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)player.Id));
		await Send(c, 0, 3, array, ct);
		battle.EntrySent = true;
	}

	internal async Task SendOriginRoomAsync(OriginBattle battle, CancellationToken ct)
	{
		await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
		battle.RoomSent = true;
		battle.LoadingRequested = false;
	}

	internal async Task LoadOriginAsync(OriginBattle battle, CancellationToken ct)
	{
		await Send(battle.Connection, 1, 37, Convert.FromHexString(battle.State.Profile.LoadingAckHex), ct);
		await Send(battle.Connection, 0, 30, Convert.FromHexString(battle.State.Profile.LoadingResultHex), ct);
		battle.State.Loaded = true;
	}

	internal async Task ReturnOriginAsync(OriginBattle battle, OriginRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Tower of Origin return owner");
		Cn110TownOwnershipR704.Lease originReturnOwnerR740 = Cn110TownOwnershipR704.Capture(c, player.AccountId, player.Id);
		if (!Cn110TownOwnershipR704.Current(c, originReturnOwnerR740))
		{
			return;
		}
		await NotifyCn110ContentCompletionAsync(c, player.AccountId, player.Id, battle.State, "origin", ct);
		if (!Cn110TownOwnershipR704.Current(c, originReturnOwnerR740))
		{
			return;
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		if (!Cn110TownOwnershipR704.Current(c, originReturnOwnerR740))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		if (Cn110TownOwnershipR704.Current(c, originReturnOwnerR740))
		{
			c.PreviousQuestSettlement = battle.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		}
	}

	internal SpecialDungeonQuestProgress[] OriginQuestPlan(OriginRun run, uint monster, string key, bool clear)
	{
		if (_runtime == null)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		CharacterRecord character = _characters.Find(run.Owner.Account, run.Owner.Character) ?? throw new InvalidDataException("Missing Tower of Origin quest owner");
		return checked(_runtime.SpecialEventPlan(character, new PvfQuestObjectives.Run(run.Encounter.Dungeon, run.Encounter.Scene.Profile.Difficulty, (int)run.Encounter.Current.Map.MapId), (int)monster, key, run.Encounter.Cleared, clear));
	}

	private async Task AutoPickupAsync(GameConnectionState c, QuestAdventureState run, CharacterRecord character, IReadOnlyList<DungeonDropCn115.Drop> drops, CancellationToken ct)
	{
		if (!_options.LocalAutoPickup || _inventory == null || _ordinaryRewards == null)
		{
			return;
		}
		foreach (DungeonDropCn115.Drop drop in drops)
		{
			if (c.QuestAdventure == run)
			{
				try
				{
					await PickupGroundAsync(c, run, character, drop.Key, acknowledge: false, ct);
				}
				catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
				{
					_log.Write(ProtocolLogLevel.Warn, "AUTO-PICKUP", $"key={drop.Key} committed={run.PickedDrops.Contains(drop.Key)}: {ex.Message}", c.ConnectionId);
				}
				continue;
			}
			break;
		}
	}

	private async Task<bool> PickupGroundAsync(GameConnectionState c, QuestAdventureState run, CharacterRecord character, uint key, bool acknowledge, CancellationToken ct)
	{
		if (!OwnsOrdinaryPartyMemberR351(c, run))
		{
			_log.Write(ProtocolLogLevel.Warn, "DUNGEON", $"Pickup skipped: stale ordinary party ownership run={run.RunId} key={key}", c.ConnectionId);
			return false;
		}
		if (acknowledge && run.PlayerDrops.TryGetValue(key, out var scene))
			return await PickupPlayerDrop(c, run, character, key, scene, ct);
		if (acknowledge && run.Loaded && run.PickedDrops.Contains(key) && run.Drops.TryGetValue(key, out (int, DungeonDropCn115.Drop) value) && value.Item1 == run.Room && (run.Profile.IsWeiyang || run.DropLayers.GetValueOrDefault(key, -1) == run.Layer) && run.PickupReplies.TryGetValue(key, out byte[] value2))
		{
			await ReplayCommittedGroundPickupR89Async(c, character, value2, ct);
			return true;
		}
		if (!run.Loaded || !run.Drops.TryGetValue(key, out (int, DungeonDropCn115.Drop) value3) || value3.Item1 != run.Room || (!run.Profile.IsWeiyang && run.DropLayers.GetValueOrDefault(key, -1) != run.Layer) || run.PickedDrops.Contains(key))
		{
			_log.Write(ProtocolLogLevel.Warn, "DUNGEON", $"Pickup rejected(21) run={run.RunId} key={key} loaded={run.Loaded} hasDrop={run.Drops.ContainsKey(key)} room={run.Room} layer={run.Layer} dropLayer={run.DropLayers.GetValueOrDefault(key, -1)} picked={run.PickedDrops.Contains(key)}", c.ConnectionId);
			return await Reject(21);
		}
		uint item = BinaryPrimitives.ReadUInt32LittleEndian(value3.Item2.Core.AsSpan(2));
		uint gold = ((item == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(value3.Item2.Core.AsSpan(6)) : 0u);
		Cn115Inventory.GroundPickup groundPickup = ((item == 0) ? null : _inventory.PlanGroundPickup(character, value3.Item2.Core));
		if (item != 0 && (object)groundPickup == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "DUNGEON", "Ground pickup retained: item compartment full or unsupported item", c.ConnectionId);
			return await Reject(4);
		}
		AdventureCheckpoint adventureCheckpoint = (run.Profile.IsWeiyang ? run.Checkpoint(closed: false, (QuestAdventureState next) =>
		{
			next.PickedDrops.Add(key);
		}) : null);
		if (!_inventory.ApplyGroundPickup(character, $"ordinary:{run.RunId}:pickup:{key}", gold, groundPickup, adventureCheckpoint))
		{
			if (run.Profile.IsWeiyang)
			{
				c.QuestAdventure = _weiyang.Restore(character);
			}
			return await Reject(4);
		}
		if ((object)adventureCheckpoint != null)
		{
			run.Revision++;
		}
		run.PickedDrops.Add(key);
		SaveDurablePaidRecoveryR159(run);
		SaveDurableOrdinarySoloR302(run);
		SaveDurableStorySoloR319(run);
		SaveTournamentR254(run);
		SaveBoostUpR246(run);
		SaveDurableTunerR167(run);
		SaveDurableOrdinaryPartyR175(run);
		byte[] array = Convert.FromHexString((gold != 0) ? _options.OrdinaryGoldPickupTrailerHex : _options.OrdinaryItemPickupTrailerHex);
		ushort pickupActor = SaturateUInt16(character.Id);
		byte[] array2 = ((gold != 0) ? DungeonDropCn115.GoldPickedUp(key, pickupActor, gold, array) : DungeonDropCn115.ItemPickedUp(key, pickupActor, SaturateUInt16(groundPickup.Slot), array));
		run.PickupReplies[key] = array2;
		await Send(c, 0, 39, array2, ct);
		if (acknowledge)
		{
			await Send(c, 1, 43, Convert.FromHexString("01b2ce8d59400000"), ct);
		}
		await _inventory.AfterGroundPickupAsync(c, character, groundPickup, ct);
		if (gold == 0 || run.Profile.IsWeiyang)
		{
			await _inventory.RefreshPickup(c, character, groundPickup, ct);
		}
		else
		{
			await _inventory.SendGroundGoldAsync(c, character, ct);
		}
		if (_runtime?.RefreshCollections(character) ?? false)
		{
			await _progression.SendProgressAsync(c, character, ct);
		}
		_log.Write(ProtocolLogLevel.Info, "DUNGEON", $"Pickup committed run={run.RunId} key={key} item={item} gold={gold} automatic={!acknowledge}", c.ConnectionId);
		return true;
		async Task<bool> Reject(ushort error)
		{
			if (acknowledge)
			{
				await Send(c, 1, 43, DungeonDropCn115.PickupFailure(error), ct);
			}
			return false;
		}
	}

	private static bool IsSeria(uint town, uint area)
	{
		if (town == 38)
		{
			return area == 1;
		}
		return false;
	}

	private bool ChannelAllowsTown(GameConnectionState c, uint town)
	{
		Cn115AsrahanPrePreparation asrahanPre = AsrahanPre;
		if (asrahanPre == null || asrahanPre.Channel.AllowsTown(c, town))
		{
			Cn115BlackPurgatoryChannel blackPurgatoryChannel = BlackPurgatoryChannel;
			if (blackPurgatoryChannel == null || blackPurgatoryChannel.AllowsTown(c, town))
			{
				Cn115OculusChannel oculusChannel = OculusChannel;
				if (oculusChannel == null || oculusChannel.AllowsTown(c, town))
				{
					return SpecialChannelTown?.AllowsTown(c, town) ?? true;
				}
			}
		}
		return false;
	}

	private bool ChannelOwnsTown(uint town)
	{
		Cn115AsrahanPrePreparation asrahanPre = AsrahanPre;
		if (asrahanPre == null || !asrahanPre.Channel.Contains(town))
		{
			Cn115BlackPurgatoryChannel blackPurgatoryChannel = BlackPurgatoryChannel;
			if (blackPurgatoryChannel == null || !blackPurgatoryChannel.Contains(town))
			{
				Cn115OculusChannel oculusChannel = OculusChannel;
				if (oculusChannel == null || !oculusChannel.Contains(town))
				{
					return SpecialChannelTown?.Contains(town) ?? false;
				}
			}
		}
		return true;
	}

	private CharacterLocation? PreviousVillageLocation(GameConnectionState c, CharacterRecord character)
	{
		uint? questTownId = c.QuestTownId;
		if (questTownId.HasValue)
		{
			uint valueOrDefault = questTownId.GetValueOrDefault();
			if (!Cn115DungeonLife.IsHome(valueOrDefault) && !IsSeria(valueOrDefault, c.QuestTownArea) && !ChannelOwnsTown(valueOrDefault))
			{
				PvfTownCatalog towns = _towns;
				if (towns == null || !towns.DisablesSavePoint(valueOrDefault))
				{
					return new CharacterLocation(valueOrDefault, c.QuestTownArea, c.QuestTownX, c.QuestTownY, character.TownState);
				}
				if (!Cn115DungeonLife.IsHome(character.TownId) && !IsSeria(character.TownId, character.AreaId) && !ChannelOwnsTown(character.TownId))
				{
					PvfTownCatalog towns2 = _towns;
					if (towns2 == null || !towns2.DisablesSavePoint(character.TownId))
					{
						return new CharacterLocation(character.TownId, character.AreaId, character.X, character.Y, character.TownState);
					}
				}
				return null;
			}
		}
		return null;
	}

	private async Task<bool> ReturnPreviousVillage(GameConnectionState c, CharacterRecord character, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		HashSet<ushort> completed;
		if (frame.Length == 13 && c.QuestAdventure == null && !c.QuestDungeonMenu && (!c.SceneEntrySent || c.TutorialReturnSent))
		{
			uint? questTownId = c.QuestTownId;
			if (questTownId.HasValue && IsSeria(questTownId.GetValueOrDefault(), c.QuestTownArea))
			{
				Cn110TownOwnershipR704.Lease villageOwnerR740 = Cn110TownOwnershipR704.Capture(c, character.AccountId, character.Id);
				if (!Cn110TownOwnershipR704.Current(c, villageOwnerR740))
				{
					return true;
				}
				CharacterLocation? characterLocation = _characters.PreviousVillage(character.AccountId, character.Id);
				completed = (from q in _characters.CompletedQuests(character.AccountId, character.Id)
					where q <= 65535
					select (ushort)q).ToHashSet();
				if (!characterLocation.HasValue || !Allowed(characterLocation.Value))
				{
					characterLocation = new CharacterLocation(38u, 0u, 1677, 222, 5);
				}
				if (!Allowed(characterLocation.Value))
				{
					return true;
				}
				CharacterLocation destination = characterLocation.Value;
				if (!Cn110TownOwnershipR704.Current(c, villageOwnerR740))
				{
					return true;
				}
				if (!_characters.SaveLocation(character.AccountId, character.Id, destination))
				{
					return true;
				}
				if (!Cn110TownOwnershipR704.Current(c, villageOwnerR740))
				{
					return true;
				}
				c.QuestTownId = destination.TownId;
				c.QuestTownArea = destination.AreaId;
				c.QuestTownX = destination.X;
				c.QuestTownY = destination.Y;
				c.PendingTownTeleport = null;
				c.QuestObservedCinematics.Clear();
				c.PendingNpcRangeCallbacks.Clear();
				await Cn115TownQuestRefresh.SendAsync(c, character.Id, destination.State, _options, ct);
				if (!Cn110TownOwnershipR704.Current(c, villageOwnerR740))
				{
					return true;
				}
				if (_runtime?.Town(character, new PvfQuestObjectives.Placement((int)destination.TownId, (int)destination.AreaId, destination.X, destination.Y)) ?? false)
				{
					await _progression.SendProgressAsync(c, character, ct);
					if (!Cn110TownOwnershipR704.Current(c, villageOwnerR740))
					{
						return true;
					}
				}
				await ResumeNpcRangeCallbacks(c, character, ct);
				if (!Cn110TownOwnershipR704.Current(c, villageOwnerR740))
				{
					return true;
				}
				_log.Write(ProtocolLogLevel.Info, "TOWN", $"C1418 returned to town={destination.TownId} area={destination.AreaId} pos=({destination.X},{destination.Y}); persisted N23/N24", c.ConnectionId);
				return true;
			}
		}
		return true;
		bool Allowed(CharacterLocation p)
		{
			if (!Cn115DungeonLife.IsHome(p.TownId) && !IsSeria(p.TownId, p.AreaId))
			{
				PvfTownCatalog towns = _towns;
				if (towns == null || !towns.DisablesSavePoint(p.TownId))
				{
					PvfTownCatalog towns2 = _towns;
					bool flag;
					if (towns2 == null)
					{
						if (p.TownId != 38)
						{
							goto IL_0088;
						}
						flag = p.AreaId == 0;
					}
					else
					{
						flag = towns2.CanEnter(p.TownId, p.AreaId, character, completed);
					}
					if (flag)
					{
						return ChannelAllowsTown(c, p.TownId);
					}
				}
			}
			goto IL_0088;
			IL_0088:
			return false;
		}
	}

	internal RaidBattle PrepareRaid(Cn115RaidDirectory.Member[] members, QuestAdventureProfile source, string id, byte party, int reservedCharacters, bool preserveSeats = false)
	{
		if (members.Length == 0 || members.Any((Cn115RaidDirectory.Member m) => m.Connection == null || m.Character > 65535 || m.Party != party))
		{
			throw new InvalidDataException("Raid room requires its owned online party");
		}
		long maxRaidChar = members.Max((Cn115RaidDirectory.Member m) => m.Character);
		int raidActors = source.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		int preferredRaidStart = Math.Max(reservedCharacters, members.Max((Cn115RaidDirectory.Member m) => m.Connection.NextOrdinaryMonster));
		int num = ResolveActorStart(preferredRaidStart, maxRaidChar, raidActors);
		GameConnectionState connection = members.OrderBy((Cn115RaidDirectory.Member m) => m.Seat).First().Connection;
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile questAdventureProfile = RemapActors(connection, source, maxRaidChar) ?? throw new InvalidDataException("Raid actor budget exhausted");
		RaidBattle raidBattle = new RaidBattle(id, party, questAdventureProfile);
		long battleSeq = Interlocked.Increment(ref _raidBattleSequence);
		byte b = 0;
		foreach (Cn115RaidDirectory.Member item in members.OrderBy((Cn115RaidDirectory.Member m) => m.Seat))
		{
			byte b2 = (preserveSeats ? item.Seat : b++);
			item.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			QuestAdventureState state = new QuestAdventureState(questAdventureProfile)
			{
				RunId = $"{id}:{party}:{questAdventureProfile.Id}:{num}:{battleSeq}",
				Raid = raidBattle,
				PartySeat = b2
			};
			raidBattle.Roster.Add(new RaidBattle.Participant(item.Account, item.Character, b2, item.Connection, state));
		}
		return raidBattle;
	}

	internal static void BindRaid(RaidBattle battle, int room, byte[] placement)
	{
		foreach (RaidBattle.Participant member in battle.Members)
		{
			member.State.Room = room;
			member.State.RaidPlacement = placement.ToArray();
			member.State.Loaded = false;
			member.EntrySent = false;
			member.RoomSent = false;
			member.ClearSent = false;
			member.Spawned.Clear();
			GameConnectionState connection = member.Connection;
			connection.QuestAdventure = member.State;
			connection.QuestDungeonMenu = false;
			connection.PendingQuestContinuation = null;
			connection.PreviousQuestSettlement = null;
			connection.QuestContinuationRetryRequested = false;
			connection.ReturnedQuestCinematic = null;
		}
	}

	private async Task SendRaidSceneUsersAsync(RaidBattle.Participant p, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		byte[] selfWire = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(selfWire.AsSpan(1), checked((ushort)p.Character));
		await Send(c, 0, 3, selfWire, ct);
		if (p.State.Raid is { Members.Count: > 1 } raid)
		{
			foreach (RaidBattle.Participant peer in raid.Members)
			{
				if (peer.Character == p.Character)
				{
					continue;
				}
				byte[] peerWire = Convert.FromHexString(_options.SceneUserStateHex);
				BinaryPrimitives.WriteUInt16LittleEndian(peerWire.AsSpan(1), checked((ushort)peer.Character));
				await Send(c, 0, 3, peerWire, ct);
			}
		}
	}

	internal async Task EnterNabelRaidAsync(RaidBattle.Participant p, bool fromTown, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		QuestAdventureState run = p.State;
		if (fromTown)
		{
			CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Nabel owner");
			await EnterDungeonGateAsync(c, character, ct);
		}
		byte[] selection = Convert.FromHexString(run.Profile.SelectionHex);
		if (selection.Length >= 3)
		{
			selection[0] = 0;
			selection[1] = 0;
			selection[2] = 0;
		}
		await Send(c, 0, 27, selection, ct);
		byte[] preUserWire = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(preUserWire.AsSpan(1), checked((ushort)p.Character));
		await Send(c, 0, 3, preUserWire, ct);
		await Send(c, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
		await SendRaidRoomAsync(p, retry: true, ct);
		await SendRaidSceneUsersAsync(p, ct);
		p.EntrySent = true;
	}

	internal async Task EnterRaidAsync(RaidBattle.Participant p, CancellationToken ct, byte? difficultyOverride = null)
	{
		GameConnectionState c = p.Connection;
		QuestAdventureState run = p.State;
		byte[] plain = BakalBattleCn115.Loading(Convert.FromHexString(run.Profile.SelectionHex));
		await Send(c, 0, 27, plain, ct);
		byte[] array = Convert.FromHexString(run.Profile.InfoHex);
		await Send(c, 0, 28, (!difficultyOverride.HasValue) ? array : OzmaRaidCn115.WithChaosDifficulty(chaos: difficultyOverride.GetValueOrDefault(), info: array), ct);
		await SendRaidRoomAsync(p, retry: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(c, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendRaidRoomAsync(RaidBattle.Participant p, bool retry, CancellationToken ct, bool sendStatus = true)
	{
		p.Spawned.Clear();
		await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, retry, p.State.RaidPlacement, p.State.Raid.IndependentRooms ? (from m in p.State.Raid.Members
			where m != p && m.Connection.QuestAdventure == m.State && !m.Connection.Disconnected.IsCancellationRequested
			select m.Connection).ToArray() : null, sendStatus);
		p.RoomSent = true;
	}

	internal Task AcknowledgeRaidLoadingAsync(RaidBattle.Participant p, CancellationToken ct)
	{
		return Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
	}

	internal async Task FinishRaidLoadingAsync(RaidBattle.Participant p, CancellationToken ct, bool sendDeaths = true, bool spawnActors = true)
	{
		QuestAdventureState state = p.State;
		await Send(p.Connection, 0, 30, Convert.FromHexString(state.Profile.LoadingResultHex), ct);
		if (sendDeaths)
		{
			foreach (ushort item in state.CurrentRoom.Map.Records.Select((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).Where(state.Dead.Contains))
			{
				await LegionDeathAsync(p.Connection, item, ct);
			}
		}
		if (spawnActors)
		{
			await SpawnRaidActorsAsync(p, ct);
		}
		state.Loaded = true;
	}

	internal async Task LoadRaidAsync(RaidBattle.Participant p, CancellationToken ct, bool sendDeaths = true, bool spawnActors = true)
	{
		await AcknowledgeRaidLoadingAsync(p, ct);
		await FinishRaidLoadingAsync(p, ct, sendDeaths, spawnActors);
	}

	internal async Task NotifyRaidClearAsync(RaidBattle.Participant p, CancellationToken ct)
	{
		if (p.State.Clear && p.State.Loaded && p.EntrySent)
		{
			if (!p.ClearSent)
			{
				await Send(p.Connection, 0, 31, Convert.FromHexString(p.State.Profile.ClearHex), ct);
				p.ClearSent = true;
			}
			if (!HasRaidClearCompletionR76(p))
			{
				await NotifyCn110ContentCompletionAsync(p.Connection, p.Account, p.Character, p.State, "raid-stage", ct);
			}
		}
	}

	internal async Task SpawnRaidActorsAsync(RaidBattle.Participant p, CancellationToken ct)
	{
		QuestAdventureState state = p.State;
		RaidBattle.Actor[] actors = state.Raid.Actors.Where((RaidBattle.Actor a) => a.Room == state.Room && !a.Defeated && !p.Spawned.Contains((state.RoomGeneration, a.Wire.Actor))).ToArray();
		if (actors.Length != 0)
		{
			await Cn115RaidRecruitment.Send(p.Connection, 0, 2194, BakalBattleCn115.EncodeMonsters(actors.Select((RaidBattle.Actor a) => a.Wire).ToArray()), ct);
			RaidBattle.Actor[] array = actors;
			foreach (RaidBattle.Actor actor in array)
			{
				p.Spawned.Add((state.RoomGeneration, actor.Wire.Actor));
			}
		}
	}

	internal async Task MoveRaidAsync(RaidBattle battle, int room, byte[] placement, CancellationToken ct)
	{
		foreach (RaidBattle.Participant member in battle.Members)
		{
			member.State.Room = room;
			member.State.RaidPlacement = placement.ToArray();
			member.State.Loaded = false;
			member.RoomSent = false;
		}
		await DeliverCommittedRaidRoomMoveR70(battle.Members, ct);
	}

	internal static RaidBattle.Participant RebindRaid(RaidBattle battle, GameConnectionState c, bool bind = true)
	{
		RaidBattle.Participant participant = battle.Members.Single((RaidBattle.Participant p) => p.Account == c.Session.AccountId && p.Character == c.Session.SelectedCharacterId);
		QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
		{
			RunId = participant.State.RunId,
			Raid = battle,
			PartySeat = participant.Seat,
			Room = participant.State.Room,
			RaidPlacement = participant.State.RaidPlacement.ToArray(),
			Life = participant.State.Life,
			Clear = participant.State.Clear,
			Settled = participant.State.Settled,
			EntryDirection = participant.State.EntryDirection
		};
		foreach (KeyValuePair<int, int> layerCursor in participant.State.LayerCursors)
		{
			questAdventureState.LayerCursors.Add(layerCursor.Key, layerCursor.Value);
		}
		if (participant.Connection.QuestAdventure == participant.State)
		{
			participant.Connection.QuestAdventure = null;
		}
		int num = battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records).Select((Func<byte[], int>)((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))))
			.Concat(battle.Actors.Select((RaidBattle.Actor a) => a.Wire.Actor))
			.DefaultIfEmpty(0)
			.Max();
		c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, checked(num + 1));
		RaidBattle.Participant participant2 = new RaidBattle.Participant(participant.Account, participant.Character, participant.Seat, c, questAdventureState);
		battle.Roster.Remove(participant);
		battle.Roster.Add(participant2);
		if (bind)
		{
			c.QuestAdventure = questAdventureState;
			c.QuestTownId = participant.Connection.QuestTownId;
			c.QuestTownArea = participant.Connection.QuestTownArea;
			c.QuestTownX = participant.Connection.QuestTownX;
			c.QuestTownY = participant.Connection.QuestTownY;
		}
		return participant2;
	}

	internal async Task MoveRaidCampAsync(GameConnectionState c, long account, long actor, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(account, actor) ?? throw new InvalidDataException("Missing raid camp owner");
		await Send(c, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
		await Cn115TownQuestRefresh.SendAsync(c, actor, character.TownState, _options, ct);
		await Cn115TownQuestRefresh.RestoreUserStateAsync(c, actor, ct);
	}

	internal async Task ReturnRaidAsync(RaidBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure != p.State)
		{
			return;
		}
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing raid return owner");
		Cn110TownOwnershipR704.Lease raidReturnOwnerR740 = Cn110TownOwnershipR704.Capture(c, p.Account, p.Character);
		if (!Cn110TownOwnershipR704.Current(c, raidReturnOwnerR740))
		{
			return;
		}
		await Send(c, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
		if (!Cn110TownOwnershipR704.Current(c, raidReturnOwnerR740))
		{
			return;
		}
		if (acknowledge)
		{
			await Send(c, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			if (!Cn110TownOwnershipR704.Current(c, raidReturnOwnerR740))
			{
				return;
			}
		}
		await Cn115TownQuestRefresh.SendAsync(c, p.Character, character.TownState, _options, ct);
		if (Cn110TownOwnershipR704.Current(c, raidReturnOwnerR740))
		{
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
		}
	}

	private async Task CountClearedRoom(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		if (run.Profile.IsPractice || run.Profile.IsBoostUpTraining || _runtime == null || !run.Loaded || !RoomClear(run) || run.ClearedPhysicalRooms.Contains(run.Room))
		{
			return;
		}
		QuestAdventureRoom questAdventureRoom = run.Profile.Rooms[run.Room];
		QuestAdventureRoom room = run.CurrentRoom;
		if ((questAdventureRoom.Layers.Length != 0 && ((!questAdventureRoom.ReturnToBase) ? (run.Layer != questAdventureRoom.Layers.Length - 1) : (run.Layer >= 0 || !run.ReturnedScenes.Contains(run.Room)))) || (!room.Map.Records.Any((byte[] a) => !room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(6)))) && (room.ClearSignalEntities.Length == 0 || room.ClearSignalEntities.Any((ushort id) => !run.Dead.Contains(id)))))
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord != null)
		{
			int cleared = run.ClearedPhysicalRooms.Count + 1;
			bool num = _runtime.ClearedRooms(characterRecord, new PvfQuestObjectives.Run((int)run.Profile.Id, run.Profile.Difficulty, (int)room.Map.MapId), cleared) | _runtime.SideRoomCleared(characterRecord, new PvfQuestObjectives.Run((int)run.Profile.Id, run.Profile.Difficulty, (int)room.Map.MapId));
			run.ClearedPhysicalRooms.Add(run.Room);
			if (num)
			{
				await _progression.SendProgressAsync(c, characterRecord, ct);
			}
		}
	}

	internal RubyCurseBattle PrepareRubyCurse(GameConnectionState c, RubyCurseRun run, Cn115RubyCursePreparation preparation)
	{
		if (!run.Owns(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), c.ConnectionId) || run.ActorAttempt != run.Attempt)
		{
			throw new InvalidDataException("Ruby scene ownership changed");
		}
		c.NextOrdinaryMonster = run.ActorStart;
		QuestAdventureProfile profile = RemapActors(c, run.Encounter.Scene.Profile, run.Owner.Character) ?? throw new InvalidDataException("Ruby actor reservation exhausted");
		RubyCurseBattle rubyCurseBattle = new RubyCurseBattle(run.Id.ToString("N"), run.Attempt, c, profile, preparation);
		rubyCurseBattle.State.RubyCurse = rubyCurseBattle;
		c.QuestAdventure = rubyCurseBattle.State;
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		RefreshRubyCurse(rubyCurseBattle, run);
		return rubyCurseBattle;
	}

	internal static void RefreshRubyCurse(RubyCurseBattle battle, RubyCurseRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("Ruby scene generation changed");
		}
		QuestAdventureState state = battle.State;
		foreach (SemiraidEncounter.Death death in run.Encounter.Deaths)
		{
			state.Room = death.Room;
			state.Layer = death.Layer;
			state.Dead.Add(BinaryPrimitives.ReadUInt16LittleEndian(state.CurrentRoom.Map.Records[death.Slot].AsSpan(6)));
		}
		state.Room = run.Encounter.Room;
		state.Layer = run.Encounter.Layer;
		state.Clear = run.State == RubyCurseRun.RunState.Cleared;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterRubyCurseAsync(RubyCurseBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Ruby owner");
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1300EnterRubyCurseAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterRubyCurseAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(c, player, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterRubyCurseAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(c, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterRubyCurseAsync))
		{
			return;
		}
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterRubyCurseAsync))
		{
			return;
		}
		await SendRubyCurseRoomAsync(battle, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterRubyCurseAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)player.Id));
			await Send(c, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterRubyCurseAsync))
			{
				battle.EntrySent = true;
			}
		}
	}

	internal async Task SendRubyCurseRoomAsync(RubyCurseBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1300SendRubyCurseRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, battle.Connection.Session.AccountId.Value, battle.Connection.Session.SelectedCharacterId.Value);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendRubyCurseRoomAsync))
		{
			await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendRubyCurseRoomAsync))
			{
				battle.RoomSent = true;
				battle.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadRubyCurseAsync(RubyCurseBattle battle, CancellationToken ct)
	{
		await Send(battle.Connection, 1, 37, Convert.FromHexString(battle.State.Profile.LoadingAckHex), ct);
		await Send(battle.Connection, 0, 30, Convert.FromHexString(battle.State.Profile.LoadingResultHex), ct);
		battle.State.Loaded = true;
	}

	internal Task ClearRubyCurseAsync(RubyCurseBattle battle, CancellationToken ct)
	{
		return Send(battle.Connection, 0, 31, Convert.FromHexString(battle.State.Profile.ClearHex), ct);
	}

	internal async Task ReturnRubyCurseAsync(RubyCurseBattle battle, RubyCurseRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Ruby return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR1000ReturnRubyCurseAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnRubyCurseAsync))
		{
			return;
		}
		await NotifyCn110ContentCompletionAsync(c, player.AccountId, player.Id, battle.State, "ruby-curse", ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnRubyCurseAsync))
		{
			return;
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnRubyCurseAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnRubyCurseAsync))
		{
			c.PreviousQuestSettlement = battle.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		}
	}

	internal SpecialDungeonExperience? RubyCurseKillExperience(RubyCurseBattle battle, RubyCurseRun run, byte[] record)
	{
		CharacterRecord characterRecord = _characters.Find(run.Owner.Account, run.Owner.Character) ?? throw new InvalidDataException("Missing Ruby experience owner");
		bool flag = characterRecord.Level >= 115 || battle.State.Profile.DisableExperience;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag || battle.State.CurrentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return null;
		}
		uint num;
		byte level;
		long? expectedAccountExperience;
		checked
		{
			num = (uint)Math.Min((_ordinaryRewards ?? throw new InvalidDataException("Missing Ruby experience table")).Experience(record[12]), Math.Max(0L, _rewards.MaximumExperience(115) - characterRecord.Experience));
			level = Math.Min((byte)115, _rewards.Level(characterRecord.Experience + num));
			expectedAccountExperience = null;
			if (run.State == RubyCurseRun.RunState.Cleared)
			{
				SpecialDungeonExperience specialDungeonExperience = (Settlement ?? throw new InvalidDataException("Missing Ruby clear experience")).PrepareSpecial(characterRecord with
				{
					Experience = unchecked(characterRecord.Experience + num),
					Level = level
				}, battle.State.Profile);
				if ((object)specialDungeonExperience != null)
				{
					num += specialDungeonExperience.Amount;
					level = specialDungeonExperience.Level;
					expectedAccountExperience = specialDungeonExperience.ExpectedAccountExperience;
				}
			}
			if (num == 0)
			{
				return null;
			}
		}
		_progression.PrepareExperienceValidation(battle.Connection, characterRecord)(characterRecord with
		{
			Experience = characterRecord.Experience + num,
			Level = level
		});
		return new SpecialDungeonExperience(characterRecord.Experience, characterRecord.Level, num, level, expectedAccountExperience);
	}

	internal SpecialDungeonQuestProgress[] RubyCurseQuestPlan(RubyCurseBattle battle, RubyCurseRun run, byte[] record, string key)
	{
		QuestAdventureRoom currentRoom = battle.State.CurrentRoom;
		bool flag = _runtime == null;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag || currentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		CharacterRecord character = _characters.Find(run.Owner.Account, run.Owner.Character) ?? throw new InvalidDataException("Missing Ruby quest owner");
		return _runtime.SpecialEventPlan(character, checked(new PvfQuestObjectives.Run((int)battle.State.Profile.Id, battle.State.Profile.Difficulty, (int)currentRoom.Map.MapId)), BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), key, run.Encounter.Cleared, run.State == RubyCurseRun.RunState.Cleared).ToArray();
	}

	internal SeonBattle PrepareSeon(Cn115PartyDirectory.Snapshot party, QuestAdventureProfile source, SeonRun run, Cn115SeonPreparation preparation)
	{
		bool flag = party.RunId != run.Id.ToString("N");
		if (!flag)
		{
			SeonRun.RunState state = run.State;
			flag = (state != SeonRun.RunState.Fighting && (uint)(state - 3) > 1u) || 1 == 0;
		}
		if (flag || party.Members.Length == 0 || party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Seon requires its owned roster");
		}
		GameConnectionState connection = party.Members.First().Connection;
		long maxSeonChar = run.Members.Max((SeonRun.Member m) => m.Character);
		int seonActors = source.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		int num = ResolveActorStart(party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster), maxSeonChar, seonActors);
		if (num > 65535 - seonActors + 1)
		{
			throw new InvalidDataException("Seon actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile profile = RemapActors(connection, source, maxSeonChar) ?? throw new InvalidDataException("Cannot reserve seon actors");
		SeonBattle seonBattle = new SeonBattle(run.Id.ToString("N"), run.Attempt, profile, preparation);
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			member.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindSeon(seonBattle, member, run);
		}
		return seonBattle;
	}

	internal static void RebindSeon(SeonBattle battle, Cn115PartyDirectory.Member member, SeonRun run)
	{
		GameConnectionState c = member.Connection ?? throw new InvalidDataException("Offline seon member");
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Seon reconnect owner changed");
		}
		if (!battle.Roster.Any((SeonBattle.Participant p) => p.Connection == c && p.Character == member.Character))
		{
			battle.Roster.RemoveAll((SeonBattle.Participant p) => p.Character == member.Character);
			int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => SeonBattle.Cell(r) == run.Position);
			if (num < 0)
			{
				throw new InvalidDataException("Seon location is missing");
			}
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max());
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				Seon = battle,
				PartySeat = member.Seat,
				Room = num
			};
			battle.Roster.Add(new SeonBattle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState));
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshSeon(battle, run);
		}
	}

	internal static void RefreshSeon(SeonBattle battle, SeonRun run)
	{
		if (run.Id.ToString("N") != battle.RunId || run.Attempt != battle.Attempt)
		{
			throw new InvalidDataException("Seon battle generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			QuestAdventureRoom questAdventureRoom = battle.Profile.Rooms[i];
			byte[][] records = questAdventureRoom.Map.Records;
			if (!battle.Deaths.TryGetValue((i, -1), out HashSet<ushort> value))
			{
				HashSet<ushort> hashSet = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
				value = hashSet;
			}
			for (int j = 0; j < records.Length; j++)
			{
				if (!run.ActorAlive(SeonBattle.Cell(questAdventureRoom), j))
				{
					value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[j].AsSpan(6)));
				}
			}
		}
		foreach (SeonBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			Cn110AdvancedResultReplayR136.RestoreCurrentDeaths(state, battle.Deaths);
			QuestAdventureState questAdventureState = state;
			if (questAdventureState.AdvancedResult == null)
			{
				Cn110AdvancedResult cn110AdvancedResult = (questAdventureState.AdvancedResult = new Cn110AdvancedResult());
			}
			bool flag = !p.EntrySent;
			if (flag)
			{
				SeonRun.RunState state2 = run.State;
				bool flag2 = (uint)(state2 - 3) <= 1u;
				flag = flag2;
			}
			if (flag)
			{
				PvfSeonDungeon.Cell cell = SeonBattle.Cell(state.CurrentRoom);
				state.AdvancedResult.RestoreActors(state.CurrentRoom.Map.Records, from d in run.GroundDrops
					where d.Character == p.Character && d.Cell == cell && !d.PickedSlot.HasValue
					select d.MonsterSlot);
			}
			bool clear = (uint)(run.State - 3) <= 2u;
			state.Clear = clear;
			SeonRun.Member member = run.Members.Single((SeonRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead && run.State != SeonRun.RunState.Result, member.X, member.Y));
		}
	}

	internal async Task EnterSeonAsync(SeonBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing seon character");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1340EnterSeonAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterSeonAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(p.Connection, character, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterSeonAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterSeonAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterSeonAsync))
		{
			return;
		}
		await SendSeonRoomAsync(p, full: true, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterSeonAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
			await Send(p.Connection, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterSeonAsync))
			{
				p.EntrySent = true;
			}
		}
	}

	internal async Task SendSeonRoomAsync(SeonBattle.Participant p, bool full, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1340SendSeonRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1340SendSeonRoomAsync))
		{
			if (full)
			{
				p.State.AdvancedResult?.StartFullRoom();
			}
			await InstallRoom(p.Connection, p.State, ct, 0, null, full, p.State.SeonPlacement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1340SendSeonRoomAsync))
			{
				p.RoomSent = true;
			}
		}
	}

	internal async Task LoadSeonAsync(SeonBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal async Task MoveSeonAsync(SeonBattle battle, int room, byte? direction, byte[] placement, CancellationToken ct)
	{
		foreach (SeonBattle.Participant member in battle.Members)
		{
			member.State.Room = room;
			member.State.EntryDirection = direction;
			member.State.SeonPlacement = placement.ToArray();
			member.State.Loaded = false;
			member.RoomSent = false;
		}
		foreach (SeonBattle.Participant p in battle.Members)
		{
			try
			{
				await SendSeonRoomAsync(p, full: false, ct);
			}
			catch (IOException ex)
			{
				_log.Write(ProtocolLogLevel.Warn, "SEON", "Committed move retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyRoomMoveIsolationR65.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				_log.Write(ProtocolLogLevel.Warn, "SEON", "Committed move retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
	}

	internal async Task ReturnSeonAsync(SeonBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		Cn110AdvancedResult advancedResult = p.State.AdvancedResult;
		if (advancedResult != null && (advancedResult.ExitCommand != 0 || p.State.Settled))
		{
			await LeaveAdvancedResult(p, acknowledge, ct);
		}
		else
		{
			if (p.Connection.QuestAdventure != p.State || p.Connection.Session.AccountId != p.Account || p.Connection.Session.SelectedCharacterId != p.Character)
			{
				return;
			}
			CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing seon return owner");
			GameConnectionState c = p.Connection;
			Cn110TownReturnOwnershipR780.Lease returnOwnerR1040ReturnSeonAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnSeonAsync))
			{
				return;
			}
			await NotifyCn110ContentCompletionAsync(p.Connection, p.Account, p.Character, p.State, "seon", ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnSeonAsync))
			{
				return;
			}
			await Send(p.Connection, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnSeonAsync))
			{
				return;
			}
			if (acknowledge)
			{
				await Send(p.Connection, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
				if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnSeonAsync))
				{
					return;
				}
			}
			await Cn115TownQuestRefresh.SendAsync(p.Connection, p.Character, character.TownState, _options, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1040ReturnSeonAsync))
			{
				p.Connection.QuestAdventure = null;
				ResetOrdinaryMonsterBaseline(p.Connection);
				p.Connection.QuestDungeonMenu = false;
				p.Connection.QuestObservedCinematics.Clear();
				await Cn115TownQuestRefresh.RestoreUserStateAsync(p.Connection, p.Character, ct);
			}
		}
	}

	internal async Task PresentSeonCardsAsync(GameConnectionState c, QuestAdventureProfile profile, byte[] cards, CancellationToken ct)
	{
		byte[] result = Convert.FromHexString(profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(9), checked((ushort)c.Session.SelectedCharacterId.Value));
		await Send(c, 0, 31, Convert.FromHexString(profile.ClearHex), ct);
		await Send(c, 0, 34, result, ct);
		await Send(c, 0, 35, cards, ct, compressed: true);
	}

	internal async Task AcknowledgeSeonCardAsync(GameConnectionState c, ushort opcode, CancellationToken ct, bool sendClosed261 = true)
	{
		ushort op = opcode;
		await Send(c, 1, op, Convert.FromHexString(opcode switch
		{
			69 => _options.SettlementReadyHex, 
			70 => _options.SettlementLayoutHex, 
			71 => _options.SettlementFreeSelectionHex, 
			_ => throw new InvalidDataException("Unsupported seon card acknowledgement"), 
		}), ct);
		if ((opcode == 70) & sendClosed261)
		{
			await SendSettlementCardsClosed261Async(c, c.QuestAdventure?.Profile.Id ?? 0, ct);
		}
	}

	internal SpiritHeavenBattle PrepareSpiritHeaven(GameConnectionState c, SpiritHeavenRun run, Cn115SpiritHeavenPreparation preparation)
	{
		if (!run.Owns(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), c.ConnectionId) || run.ActorAttempt != run.Attempt)
		{
			throw new InvalidDataException("SpiritHeaven scene ownership changed");
		}
		c.NextOrdinaryMonster = run.ActorStart;
		QuestAdventureProfile profile = RemapActors(c, run.Encounter.Scene.Profile, run.Owner.Character) ?? throw new InvalidDataException("SpiritHeaven actor reservation exhausted");
		SpiritHeavenBattle spiritHeavenBattle = new SpiritHeavenBattle(run.Id.ToString("N"), run.Attempt, c, profile, preparation)
		{
			Cells = run.Battle.Plan.Cells,
			FromMenu = c.QuestDungeonMenu
		};
		spiritHeavenBattle.State.SpiritHeaven = spiritHeavenBattle;
		c.QuestAdventure = spiritHeavenBattle.State;
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		RefreshSpiritHeaven(spiritHeavenBattle, run);
		return spiritHeavenBattle;
	}

	internal static void RefreshSpiritHeaven(SpiritHeavenBattle battle, SpiritHeavenRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("SpiritHeaven scene generation changed");
		}
		QuestAdventureState state = battle.State;
		foreach (SemiraidEncounter.Death death in run.Encounter.Deaths)
		{
			state.Room = death.Room;
			state.Layer = death.Layer;
			state.Dead.Add(BinaryPrimitives.ReadUInt16LittleEndian(state.CurrentRoom.Map.Records[death.Slot].AsSpan(6)));
		}
		state.Room = run.Encounter.Room;
		state.Layer = run.Encounter.Layer;
		bool clear = (uint)(run.State - 3) <= 1u;
		state.Clear = clear;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterSpiritHeavenAsync(SpiritHeavenBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing SpiritHeaven owner");
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1300EnterSpiritHeavenAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterSpiritHeavenAsync))
		{
			return;
		}
		await EnterSpecialGateAsync(c, player, battle.FromMenu, Convert.FromHexString(profile.SelectionHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterSpiritHeavenAsync))
		{
			return;
		}
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterSpiritHeavenAsync))
		{
			return;
		}
		await Send(c, 0, 1476, SpiritHeavenCn115.Rooms(battle.Cells), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterSpiritHeavenAsync))
		{
			return;
		}
		await SendSpiritHeavenRoomAsync(battle, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterSpiritHeavenAsync))
		{
			byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)player.Id));
			await Send(c, 0, 3, array, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterSpiritHeavenAsync))
			{
				battle.EntrySent = true;
			}
		}
	}

	internal async Task SendSpiritHeavenRoomAsync(SpiritHeavenBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1300SendSpiritHeavenRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, battle.Connection.Session.AccountId.Value, battle.Connection.Session.SelectedCharacterId.Value);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendSpiritHeavenRoomAsync))
		{
			await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendSpiritHeavenRoomAsync))
			{
				battle.RoomSent = true;
				battle.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadSpiritHeavenAsync(SpiritHeavenBattle battle, CancellationToken ct)
	{
		await Send(battle.Connection, 1, 37, Convert.FromHexString(battle.State.Profile.LoadingAckHex), ct);
		await Send(battle.Connection, 0, 30, Convert.FromHexString(battle.State.Profile.LoadingResultHex), ct);
		battle.State.Loaded = true;
	}

	internal async Task ReturnSpiritHeavenAsync(SpiritHeavenBattle battle, SpiritHeavenRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing SpiritHeaven return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR1000ReturnSpiritHeavenAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnSpiritHeavenAsync))
		{
			return;
		}
		await NotifyCn110ContentCompletionAsync(c, player.AccountId, player.Id, battle.State, "spirit-heaven", ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnSpiritHeavenAsync))
		{
			return;
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnSpiritHeavenAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnSpiritHeavenAsync))
		{
			c.PreviousQuestSettlement = battle.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		}
	}

	internal SpecialDungeonQuestProgress[] SpiritHeavenQuestPlan(SpiritHeavenRun run, uint monster, string key, bool clear)
	{
		if (_runtime == null)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		CharacterRecord character = _characters.Find(run.Owner.Account, run.Owner.Character) ?? throw new InvalidDataException("Missing Spirit Heaven quest owner");
		return checked(_runtime.SpecialEventPlan(character, new PvfQuestObjectives.Run(run.Encounter.Dungeon, run.Encounter.Scene.Profile.Difficulty, (int)run.Encounter.Current.Map.MapId), (int)monster, key, run.Encounter.Cleared, clear));
	}

	internal StormBattle PrepareStorm(IReadOnlyList<Cn115PartyDirectory.Member> roster, StormRun run, Cn115StormPreparation preparation)
	{
		QuestAdventureProfile profile = run.Encounter.Scene.Profile;
		if (roster.Count == 0 || roster.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Storm scene requires owned members");
		}
		GameConnectionState connection = roster[0].Connection;
		int actorStart = run.ActorStart;
		int num = profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		if (run.ActorAttempt != run.Attempt || actorStart > 65535 - num + 1)
		{
			throw new InvalidDataException("Storm actor IDs exhausted");
		}
		connection.NextOrdinaryMonster = actorStart;
		QuestAdventureProfile profile2 = RemapActors(connection, profile, run.Members.Max((StormRun.Member m) => m.Character)) ?? throw new InvalidDataException("Storm actor reservation failed");
		StormBattle stormBattle = new StormBattle(run.Id.ToString("N"), run.Attempt, profile2, preparation);
		foreach (Cn115PartyDirectory.Member item in roster)
		{
			item.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindStorm(stormBattle, item, run);
		}
		return stormBattle;
	}

	internal static void RebindStorm(StormBattle battle, Cn115PartyDirectory.Member member, StormRun run)
	{
		GameConnectionState c = member.Connection;
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Storm connection changed");
		}
		if (!battle.Roster.Any((StormBattle.Participant p) => p.Connection == c && p.Character == member.Character && c.QuestAdventure == p.State))
		{
			battle.Roster.RemoveAll((StormBattle.Participant p) => p.Character == member.Character);
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max());
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				Storm = battle,
				PartySeat = member.Seat,
				Room = run.Encounter.Room,
				Layer = run.Encounter.Layer
			};
			battle.Roster.Add(new StormBattle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState));
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshStorm(battle, run);
		}
	}

	internal static void RefreshStorm(StormBattle battle, StormRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("Storm scene generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			for (int j = -1; j < battle.Profile.Rooms[i].Layers.Length; j++)
			{
				byte[][] records = ((j < 0) ? battle.Profile.Rooms[i] : battle.Profile.Rooms[i].Layers[j]).Map.Records;
				if (!battle.Deaths.TryGetValue((i, j), out HashSet<ushort> value))
				{
					HashSet<ushort> hashSet = (battle.Deaths[(i, j)] = new HashSet<ushort>());
					value = hashSet;
				}
				for (int k = 0; k < records.Length; k++)
				{
					if (!run.Encounter.ActorAlive(i, j, k))
					{
						value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[k].AsSpan(6)));
					}
				}
			}
		}
		foreach (StormBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			bool clear = (uint)(run.State - 3) <= 1u;
			state.Clear = clear;
			StormRun.Member member = run.Members.Single((StormRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterStormAsync(StormBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Storm owner");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1300EnterStormAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterStormAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(p.Connection, character, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterStormAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterStormAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterStormAsync))
		{
			return;
		}
		await SendStormRoomAsync(p, full: true, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterStormAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
			await Send(p.Connection, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1300EnterStormAsync))
			{
				p.EntrySent = true;
			}
		}
	}

	internal async Task SendStormRoomAsync(StormBattle.Participant p, bool full, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1300SendStormRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendStormRoomAsync))
		{
			await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.StormPlacement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1300SendStormRoomAsync))
			{
				p.RoomSent = true;
				p.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadStormAsync(StormBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal Task ClearStormAsync(StormBattle.Participant p, CancellationToken ct)
	{
		return Send(p.Connection, 0, 31, Convert.FromHexString(p.State.Profile.ClearHex), ct);
	}

	internal async Task CardsStormAsync(StormBattle.Participant p, byte[] cards, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(p.State.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)p.Character));
		await Send(p.Connection, 0, 34, array, ct);
		await Send(p.Connection, 0, 35, cards, ct, compressed: true);
		p.State.Settled = true;
		await NotifyCn110ContentCompletionAsync(p.Connection, p.Account, p.Character, p.State, "storm", ct);
	}

	internal async Task ReturnStormAsync(StormBattle.Participant p, StormRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure != p.State || c.Session.AccountId != p.Account || c.Session.SelectedCharacterId != p.Character)
		{
			return;
		}
		CharacterRecord player = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Storm return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR1000ReturnStormAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnStormAsync))
		{
			return;
		}
		byte? exitOption = p.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await NavigateTayberrsAsync(c, valueOrDefault, ct);
			if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnStormAsync))
			{
				return;
			}
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, p.Character, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnStormAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnStormAsync))
		{
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
		}
	}

	internal async Task MenuTayberrsAsync(GameConnectionState c, QuestAdventureProfile profile, CancellationToken ct)
	{
		CharacterRecord owner = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Tayberrs menu owner");
		c.QuestDungeonMenu = true;
		c.QuestContinuationRetryRequested = false;
		await EnterDungeonGateAsync(c, owner, ct);
		await Send(c, 0, 27, GateSelection(profile), ct);
		await SendDungeonUserStateAsync(c, owner.Id, ct);
	}

	private byte[] GateSelection(QuestAdventureProfile family)
	{
		byte[] array = Convert.FromHexString((Profiles.Count > 0) ? Profiles[0].SelectionHex : family.SelectionHex);
		array.AsSpan(0, 3).Clear();
		return array;
	}

	internal uint TayberrsClearGold(CharacterRecord player, QuestAdventureProfile profile, Random random)
	{
		if (!profile.NoClearGold && !profile.DisableCardReward)
		{
			return _ordinaryRewards?.ClearGold(player.Level, random, profile.Difficulty, profile.Id) ?? 0;
		}
		return 0u;
	}

	internal TayberrsBattle PrepareTayberrs(IReadOnlyList<Cn115PartyDirectory.Member> roster, TayberrsRun run, Cn115TayberrsPreparation preparation)
	{
		QuestAdventureProfile profile = run.Encounter.Scene.Profile;
		if (roster.Count == 0 || roster.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Tayberrs scene requires owned members");
		}
		GameConnectionState connection = roster[0].Connection;
		int actorStart = run.ActorStart;
		int num = profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		if (run.ActorAttempt != run.Attempt || actorStart > 65535 - num + 1)
		{
			throw new InvalidDataException("Tayberrs actor IDs exhausted");
		}
		connection.NextOrdinaryMonster = actorStart;
		QuestAdventureProfile profile2 = RemapActors(connection, profile, run.Members.Max((TayberrsRun.Member m) => m.Character)) ?? throw new InvalidDataException("Tayberrs actor reservation failed");
		TayberrsBattle tayberrsBattle = new TayberrsBattle(run.Id.ToString("N"), run.Attempt, profile2, preparation);
		foreach (Cn115PartyDirectory.Member item in roster)
		{
			item.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			RebindTayberrs(tayberrsBattle, item, run);
		}
		return tayberrsBattle;
	}

	internal static void RebindTayberrs(TayberrsBattle battle, Cn115PartyDirectory.Member member, TayberrsRun run)
	{
		GameConnectionState c = member.Connection;
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Tayberrs connection changed");
		}
		if (!battle.Roster.Any((TayberrsBattle.Participant p) => p.Connection == c && p.Character == member.Character && c.QuestAdventure == p.State))
		{
			battle.Roster.RemoveAll((TayberrsBattle.Participant p) => p.Character == member.Character);
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).DefaultIfEmpty(0).Max());
			QuestAdventureState questAdventureState = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				Tayberrs = battle,
				PartySeat = member.Seat,
				Room = run.Encounter.Room,
				Layer = run.Encounter.Layer
			};
			battle.Roster.Add(new TayberrsBattle.Participant(member.Account, member.Character, member.Seat, c, questAdventureState));
			c.QuestAdventure = questAdventureState;
			c.QuestDungeonMenu = false;
			c.PendingQuestContinuation = null;
			c.PreviousQuestSettlement = null;
			c.QuestContinuationRetryRequested = false;
			c.ReturnedQuestCinematic = null;
			RefreshTayberrs(battle, run);
		}
	}

	internal static void RefreshTayberrs(TayberrsBattle battle, TayberrsRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("Tayberrs scene generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			for (int j = -1; j < battle.Profile.Rooms[i].Layers.Length; j++)
			{
				byte[][] records = ((j < 0) ? battle.Profile.Rooms[i] : battle.Profile.Rooms[i].Layers[j]).Map.Records;
				if (!battle.Deaths.TryGetValue((i, j), out HashSet<ushort> value))
				{
					HashSet<ushort> hashSet = (battle.Deaths[(i, j)] = new HashSet<ushort>());
					value = hashSet;
				}
				for (int k = 0; k < records.Length; k++)
				{
					if (!run.Encounter.ActorAlive(i, j, k))
					{
						value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[k].AsSpan(6)));
					}
				}
			}
		}
		foreach (TayberrsBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			bool clear = (uint)(run.State - 3) <= 1u;
			state.Clear = clear;
			TayberrsRun.Member member = run.Members.Single((TayberrsRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterTayberrsAsync(TayberrsBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Tayberrs owner");
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1340EnterTayberrsAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterTayberrsAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(p.Connection, character, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterTayberrsAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterTayberrsAsync))
		{
			return;
		}
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterTayberrsAsync))
		{
			return;
		}
		await SendTayberrsRoomAsync(p, full: true, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterTayberrsAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
			await Send(p.Connection, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterTayberrsAsync))
			{
				p.EntrySent = true;
			}
		}
	}

	internal async Task SendTayberrsRoomAsync(TayberrsBattle.Participant p, bool full, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1340SendTayberrsRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1340SendTayberrsRoomAsync))
		{
			await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.TayberrsPlacement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1340SendTayberrsRoomAsync))
			{
				p.RoomSent = true;
				p.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadTayberrsAsync(TayberrsBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal Task ClearTayberrsAsync(TayberrsBattle.Participant p, CancellationToken ct)
	{
		return Send(p.Connection, 0, 31, Convert.FromHexString(p.State.Profile.ClearHex), ct);
	}

	internal async Task CardsTayberrsAsync(TayberrsBattle.Participant p, byte[] cards, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(p.State.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)p.Character));
		await Send(p.Connection, 0, 34, array, ct);
		await Send(p.Connection, 0, 35, cards, ct, compressed: true);
		p.State.Settled = true;
		await NotifyCn110ContentCompletionAsync(p.Connection, p.Account, p.Character, p.State, "tayberrs", ct);
	}

	internal Task NavigateTayberrsAsync(GameConnectionState c, byte option, CancellationToken ct)
	{
		return Send(c, 1, 72, OrdinaryNavigation(option), ct);
	}

	internal async Task ReturnTayberrsAsync(TayberrsBattle.Participant p, TayberrsRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure != p.State || c.Session.AccountId != p.Account || c.Session.SelectedCharacterId != p.Character)
		{
			return;
		}
		CharacterRecord characterRecord = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Tayberrs return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR1000ReturnTayberrsAsync = Cn110TownReturnOwnershipR780.Capture(c, p.State, p.Account, p.Character);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnTayberrsAsync))
		{
			return;
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, p.Character, characterRecord.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnTayberrsAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnTayberrsAsync))
		{
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
		}
	}

	internal byte[][] RollTotalWarGround(QuestAdventureProfile profile, byte[] record, bool goldOnly = false)
	{
		if (_ordinaryRewards == null || _inventory == null || profile.DisableDrop)
		{
			return Array.Empty<byte[]>();
		}
		List<byte[]> list = new List<byte[]>();
		foreach (PvfOrdinaryRewards.Reward item in _ordinaryRewards.Roll(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)), record[12], record[13], profile.Difficulty, profile.BasisLevel, profile.Id, Random.Shared, !goldOnly))
		{
			bool flag = item.Item != 0 && (object)_inventory.Rule(item.Item) != null;
			uint num = ((!flag) ? 1u : item.Count);
			if (num > 2048 || list.Count + num > 2048)
			{
				throw new InvalidDataException("Excessive Total War loot");
			}
			for (uint num2 = 0u; num2 < num; num2++)
			{
				byte[] array = ((item.Item == 0) ? new byte[212] : _inventory.NewGroundState(item.Item, flag ? 1u : item.Count));
				if (item.Item == 0)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), item.Count);
				}
				list.Add(array);
			}
		}
		return list.ToArray();
	}

	internal async Task SendTotalWarLootDeath(GameConnectionState c, ushort actor, DungeonDropCn115.Drop[] drops, bool boss, CancellationToken ct)
	{
		if (drops.Length == 0)
		{
			await LegionDeathAsync(c, actor, ct);
			return;
		}
		foreach (DungeonDropCn115.Drop[] item in drops.Chunk(255))
		{
			await Send(c, 0, 38, DungeonDropCn115.Death(actor, item, boss, Convert.FromHexString(_options.MonsterDeathTrailerHex)), ct);
		}
	}

	internal byte[] TotalWarPickupBody(uint key, ushort character, uint gold, short slot)
	{
		if (gold == 0)
		{
			return DungeonDropCn115.ItemPickedUp(key, character, checked((ushort)slot), Convert.FromHexString(_options.OrdinaryItemPickupTrailerHex));
		}
		return DungeonDropCn115.GoldPickedUp(key, character, gold, Convert.FromHexString(_options.OrdinaryGoldPickupTrailerHex));
	}

	internal async Task SendTotalWarPickup(GameConnectionState c, byte[] body, CancellationToken ct)
	{
		await Send(c, 0, 39, body, ct);
		await Send(c, 1, 43, Convert.FromHexString("01b2ce8d59400000"), ct);
	}

	internal void ValidateTotalWarScenes(QuestAdventureProfile source, TotalWarRun run)
	{
		if (Convert.FromHexString(_options.DungeonGateAreaHex).Length < 15 || Convert.FromHexString(_options.SceneUserStateHex).Length < 3 || Convert.FromHexString(_options.TutorialAreaHex).Length < 15 || Convert.FromHexString(_options.TutorialAreaUsersHex).Length < 17 || Convert.FromHexString(source.SelectionHex).Length < 3)
		{
			throw new InvalidDataException("Total War entry/return envelopes are unavailable");
		}
		TotalWarRun.SceneSet scenes = run.Scenes;
		if ((object)scenes == null)
		{
			throw new InvalidDataException("Total War requires its scene manifest");
		}
		if (source.Rooms.Length != scenes.Rooms.Length)
		{
			throw new InvalidDataException("Total War scene count changed");
		}
		QuestAdventureRoom[] rooms = source.Rooms;
		foreach (QuestAdventureRoom room in rooms)
		{
			TotalWarRun.Scene scene = scenes.Rooms.Single((TotalWarRun.Scene r) => r.Cell == TotalWarBattle.Cell(room));
			StartMapCn115.Body map = room.Map;
			if (room.Layers.Length != 0 || scene.Map != map.MapId || scene.Actors.Length != map.Records.Length || scene.Actors.Any((TotalWarRun.SceneActor a) => a.Monster != BinaryPrimitives.ReadUInt32LittleEndian(map.Records[a.Slot].AsSpan(8)) || a.Blocking == room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(map.Records[a.Slot].AsSpan(6)))))
			{
				throw new InvalidDataException("Total War actors differ from the frozen scene");
			}
		}
	}

	internal TotalWarBattle PrepareTotalWar(Cn115PartyDirectory.Snapshot party, QuestAdventureProfile source, TotalWarRun run, PvfTotalWarCatalog rules, bool restoring = false)
	{
		ValidateTotalWarScenes(source, run);
		if (party.RunId != run.Id.ToString("N") || run.State != TotalWarRun.RunState.Fighting || party.Members.Length == 0 || party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)) || (!restoring && !party.Members.Select((Cn115PartyDirectory.Member m) => m.Character).ToHashSet().SetEquals(from m in run.Members
			where !m.Expired
			select m.Character)))
		{
			throw new InvalidDataException("Total War requires its owned roster");
		}
		GameConnectionState connection = party.Members.First().Connection;
		long maxTwChar = run.Members.Max((TotalWarRun.Member m) => m.Character);
		int twActors = source.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length) + rules.Brutes.Count;
		int num = ResolveActorStart(party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster), maxTwChar, twActors);
		if (num > 65535 - twActors + 1)
		{
			throw new InvalidDataException("Total War actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile questAdventureProfile = RemapActors(connection, source, maxTwChar) ?? throw new InvalidDataException("Cannot reserve Total War actors");
		TotalWarBattle totalWarBattle = new TotalWarBattle(run.Id.ToString("N"), run.Attempt, questAdventureProfile);
		ReserveTotalWarPatrols(totalWarBattle, connection, rules);
		int room = Array.FindIndex(questAdventureProfile.Rooms, (QuestAdventureRoom r) => TotalWarBattle.Cell(r) == run.Position);
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			member.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			QuestAdventureState state = new QuestAdventureState(questAdventureProfile)
			{
				RunId = $"{totalWarBattle.RunId}:{totalWarBattle.Attempt}",
				TotalWar = totalWarBattle,
				PartySeat = member.Seat,
				Room = room
			};
			totalWarBattle.Roster.Add(new TotalWarBattle.Participant(member.Account, member.Character, member.Seat, member.Connection, state));
		}
		RefreshTotalWar(totalWarBattle, run);
		return totalWarBattle;
	}

	internal static void RebindTotalWar(TotalWarBattle battle, Cn115PartyDirectory.Member member, TotalWarRun run)
	{
		GameConnectionState c = member.Connection ?? throw new InvalidDataException("Offline Total War member");
		if (!run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Total War reconnect owner changed");
		}
		if (!battle.Roster.Any((TotalWarBattle.Participant p) => p.Connection == c && p.Character == member.Character))
		{
			battle.Roster.RemoveAll((TotalWarBattle.Participant p) => p.Character == member.Character);
			int room = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => TotalWarBattle.Cell(r) == run.Position);
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, (from r in battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Map.Records)
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) + 1).Concat(battle.PatrolActors.Select((TotalWarBattle.PatrolActor a) => a.Actor + 1)).DefaultIfEmpty(0).Max());
			QuestAdventureState state = new QuestAdventureState(battle.Profile)
			{
				RunId = $"{battle.RunId}:{battle.Attempt}",
				TotalWar = battle,
				PartySeat = member.Seat,
				Room = room
			};
			battle.Roster.Add(new TotalWarBattle.Participant(member.Account, member.Character, member.Seat, c, state));
			RefreshTotalWar(battle, run);
			BindTotalWar(battle);
		}
	}

	internal static void RefreshTotalWar(TotalWarBattle battle, TotalWarRun run)
	{
		if (run.Id.ToString("N") != battle.RunId || run.Attempt != battle.Attempt)
		{
			throw new InvalidDataException("Total War battle generation changed");
		}
		for (int i = 0; i < battle.Profile.Rooms.Length; i++)
		{
			QuestAdventureRoom questAdventureRoom = battle.Profile.Rooms[i];
			PvfTotalWarCatalog.Cell cell = TotalWarBattle.Cell(questAdventureRoom);
			byte[][] records = questAdventureRoom.Map.Records;
			if (!battle.Deaths.TryGetValue((i, -1), out HashSet<ushort> value))
			{
				HashSet<ushort> hashSet = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
				value = hashSet;
			}
			for (int j = 0; j < records.Length; j++)
			{
				if (!run.SceneActorAlive(cell, j))
				{
					value.Add(BinaryPrimitives.ReadUInt16LittleEndian(records[j].AsSpan(6)));
				}
			}
			foreach (TotalWarBattle.PatrolActor item in battle.PatrolActors.Where((TotalWarBattle.PatrolActor a) => run.SceneDeaths.Contains(new TotalWarRun.SceneDeath(cell, a.Slot))))
			{
				value.Add(item.Actor);
			}
		}
		foreach (TotalWarBattle.Participant p in battle.Members)
		{
			QuestAdventureState state = p.State;
			bool clear = (uint)(run.State - 3) <= 2u;
			state.Clear = clear;
			TotalWarRun.Member member = run.Members.Single((TotalWarRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal static void BindTotalWar(TotalWarBattle battle)
	{
		foreach (TotalWarBattle.Participant member in battle.Members)
		{
			GameConnectionState connection = member.Connection;
			connection.QuestAdventure = member.State;
			connection.QuestDungeonMenu = false;
			connection.PendingQuestContinuation = null;
			connection.PreviousQuestSettlement = null;
			connection.QuestContinuationRetryRequested = false;
			connection.ReturnedQuestCinematic = null;
		}
	}

	internal async Task SendTotalWarRoomAsync(TotalWarBattle.Participant p, bool full, CancellationToken ct)
	{
		p.Spawned.Clear();
		await InstallRoom(p.Connection, p.State, ct, 0, null, full, p.State.TotalWarPlacement);
		p.RoomSent = true;
	}

	internal async Task LoadTotalWarAsync(TotalWarBattle.Participant p, CancellationToken ct)
	{
		await Send(p.Connection, 1, 37, Convert.FromHexString(p.State.Profile.LoadingAckHex), ct);
		await Send(p.Connection, 0, 30, Convert.FromHexString(p.State.Profile.LoadingResultHex), ct);
		p.State.Loaded = true;
	}

	internal async Task MoveTotalWarAsync(TotalWarBattle battle, int room, byte direction, byte[] placement, CancellationToken ct)
	{
		foreach (TotalWarBattle.Participant member in battle.Members)
		{
			member.State.Room = room;
			member.State.EntryDirection = direction;
			member.State.TotalWarPlacement = placement.ToArray();
			member.State.Loaded = false;
			member.RoomSent = false;
		}
		foreach (TotalWarBattle.Participant p in battle.Members)
		{
			try
			{
				await SendTotalWarRoomAsync(p, full: false, ct);
			}
			catch (IOException ex)
			{
				_log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed move retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyRoomMoveIsolationR65.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				_log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed move retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
	}

	private static void ReserveTotalWarPatrols(TotalWarBattle battle, GameConnectionState leader, PvfTotalWarCatalog rules)
	{
		int count = rules.Brutes.Count;
		if (leader.NextOrdinaryMonster < 0 || leader.NextOrdinaryMonster > 65535 - count + 1)
		{
			throw new InvalidDataException("Total War patrol actor ID budget exhausted");
		}
		checked
		{
			foreach (PvfTotalWarCatalog.Actor brute in rules.Brutes.Values.OrderBy((PvfTotalWarCatalog.Actor b) => b.Id))
			{
				byte[] array = battle.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Map.Records).Single((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == brute.Monster).ToArray();
				ushort num = (ushort)leader.NextOrdinaryMonster++;
				BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), num);
				array[12] = (byte)rules.BasisLevel;
				battle.PatrolRoster.Add(new TotalWarBattle.PatrolActor(brute.Id, num, array, rules.BruteEntryPosition[0], rules.BruteEntryPosition[1]));
			}
		}
	}

	internal async Task SpawnTotalWarPatrolsAsync(TotalWarBattle.Participant p, TotalWarRun run, CancellationToken ct)
	{
		QuestAdventureState state = p.State;
		PvfTotalWarCatalog.Cell cell = TotalWarBattle.Cell(state.CurrentRoom);
		if (run.State != TotalWarRun.RunState.Fighting || run.Position != cell || !state.Loaded)
		{
			return;
		}
		TotalWarBattle.PatrolActor[] actors = state.TotalWar.PatrolActors.Where((TotalWarBattle.PatrolActor a) => run.SceneActorAlive(cell, a.Slot) && !p.Spawned.Contains((state.RoomGeneration, a.Actor))).ToArray();
		if (actors.Length != 0)
		{
			BakalBattleCn115.Monster[] monsters = actors.Select((TotalWarBattle.PatrolActor a) => checked(new BakalBattleCn115.Monster((sbyte)cell.X, (sbyte)cell.Y, a.Actor, a.Monster, a.Record[12], a.Record[13], a.SpawnX, a.SpawnY))).ToArray();
			await Send(p.Connection, 0, 2194, BakalBattleCn115.EncodeMonsters(monsters), ct);
			TotalWarBattle.PatrolActor[] array = actors;
			foreach (TotalWarBattle.PatrolActor patrolActor in array)
			{
				p.Spawned.Add((state.RoomGeneration, patrolActor.Actor));
			}
		}
	}

	private async Task ClearTournament(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		QuestTournamentRun tournament = run.Tournament;
		if (run.Settled || tournament.CompletedRounds != 4 || !RoomClear(run))
		{
			return;
		}
		long value = c.Session.AccountId.Value;
		long value2 = c.Session.SelectedCharacterId.Value;
		CharacterRecord characterRecord = _characters.Find(value, value2);
		if ((object)characterRecord == null)
		{
			return;
		}
		CharacterRecord saved = ((run.Profile.Quest == 0) ? characterRecord : _characters.CompleteQuestDungeon(value, value2, run.Profile.Quest, 0u, characterRecord.Level));
		if ((object)saved != null)
		{
			run.Clear = true;
			SaveDurablePaidRecoveryR159(run);
			SaveDurableOrdinarySoloR302(run);
			SaveDurableStorySoloR319(run);
			SaveTournamentR254(run);
			SaveBoostUpR246(run);
			SaveDurableTunerR167(run);
			SaveDurableOrdinaryPartyR175(run);
			run.Settled = true;
			SaveDurablePaidRecoveryR159(run);
			SaveDurableOrdinarySoloR302(run);
			SaveDurableStorySoloR319(run);
			SaveTournamentR254(run);
			SaveBoostUpR246(run);
			SaveDurableTunerR167(run);
			SaveDurableOrdinaryPartyR175(run);
			await NotifyCn110ContentCompletionAsync(c, value, value2, run, "tournament", ct);
			await Send(c, 0, 374, Cn110TournamentRounds.Rewards(tournament), ct);
			if (run.Profile.Quest != 0)
			{
				await _progression.SendProgressAsync(c, saved, ct);
			}
			byte[] pendingObjectiveRequest = run.PendingObjectiveRequest;
			if (pendingObjectiveRequest != null)
			{
				await new Cn115QuestProgressHandler(_progression, _options).HandleAsync(c, pendingObjectiveRequest, ct);
				run.PendingObjectiveRequest = null;
			}
			_log.Write(ProtocolLogLevel.Info, "TOURNAMENT", $"Four rounds completed quest={run.Profile.Quest}; manual rewards available", c.ConnectionId);
		}
	}

	private async Task<bool> HandleTournament(GameConnectionState c, CharacterRecord character, QuestAdventureState run, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		QuestTournamentRun tournament = run.Tournament;
		ushort num = op;
		if (((num == 45 || (uint)(num - 69) <= 2u) ? 1 : 0) != 0)
		{
			return true;
		}
		num = op;
		if (((num == 36 || num == 72) ? 1 : 0) != 0 && !tournament.Claimed)
		{
			return true;
		}
		switch (op)
		{
		case 46:
			if (Cn110SettlementRequest.HasSupportedFrameLength(frame.Length) && run.Settled)
			{
				await Send(c, 0, 374, Cn110TournamentRounds.Rewards(tournament), ct);
			}
			return true;
		case 449:
			if (frame.Length != 13 || !run.Settled)
			{
				return true;
			}
			tournament.CardsOpened = true;
			SaveTournamentR254(run);
			await SendTournamentSelection(c, tournament, ct);
			if (!tournament.Claimed && (tournament.RefreshTask == null || tournament.RefreshTask.IsCompleted))
			{
				tournament.RefreshTask = RefreshTournament(c, run, character.Id, ct);
			}
			return true;
		default:
			return false;
		case 450:
		{
			if (frame.Length != 29 || !run.Settled || !tournament.CardsOpened)
			{
				return true;
			}
			byte[] array = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, frame.Span.Slice(13), encrypt: false);
			byte group = array[0];
			byte index = array[1];
			if (group > 1 || index > 1)
			{
				return true;
			}
			if (tournament.Selected[group] >= 0)
			{
				await Send(c, 1, 450, TournamentCn115.Selection(tournament.Selected[0], tournament.Selected[1]), ct);
				return true;
			}
			try
			{
				TournamentCard tournamentCard = tournament.Cards[group][index];
				Cn115Inventory.GroundPickup groundPickup = ((tournamentCard.Item == 0) ? null : _inventory.PlanGroundPickup(character, _inventory.NewGroundState(tournamentCard.Item, tournamentCard.Count)));
				if (tournamentCard.Item != 0 && (object)groundPickup == null)
				{
					throw new InvalidDataException("Tournament material bag full");
				}
				if (!_inventory.ApplyGroundPickup(character, $"ordinary:{run.RunId}:tournament:{group}", (tournamentCard.Item == 0) ? tournamentCard.Count : 0u, groundPickup))
				{
					throw new InvalidDataException("Tournament reward state changed");
				}
				tournament.Selected[group] = index;
				SaveTournamentR254(run);
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
			{
				tournament.CardsOpened = false;
				await Send(c, 1, 450, TournamentCn115.Failure(_options.AvatarChangeFailureCode), ct);
				await Send(c, 0, 374, Cn110TournamentRounds.Rewards(tournament), ct);
				_log.Write(ProtocolLogLevel.Warn, "TOURNAMENT", "Reward retained for retry: " + ex.Message, c.ConnectionId);
				return true;
			}
			await _inventory.SendBagsAsync(c, _characters.Find(character.AccountId, character.Id), ct);
			await Send(c, 1, 450, TournamentCn115.Selection(tournament.Selected[0], tournament.Selected[1]), ct);
			_log.Write(ProtocolLogLevel.Info, "TOURNAMENT", $"Reward committed quest={run.Profile.Quest} group={group} card={index}", c.ConnectionId);
			return true;
		}
		}
	}

	private async Task SendTournamentSelection(GameConnectionState c, QuestTournamentRun tournament, CancellationToken ct)
	{
		await Send(c, 1, 449, TournamentCn115.Open(), ct);
		if (tournament.Selected.Any((int i) => i >= 0))
		{
			await Send(c, 1, 450, TournamentCn115.Selection(tournament.Selected[0], tournament.Selected[1]), ct);
		}
	}

	private async Task RefreshTournament(GameConnectionState c, QuestAdventureState run, long character, CancellationToken ct)
	{
		using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, c.Disconnected);
		CancellationToken token = lifetime.Token;
		try
		{
			if (OperationGate == null || TournamentRefreshInterval <= TimeSpan.Zero)
			{
				throw new InvalidOperationException("Tournament requires dispatch gate and positive interval");
			}
			while (true)
			{
				await Task.Delay(TournamentRefreshInterval, Clock, token);
				await OperationGate.WaitAsync(token);
				try
				{
					token.ThrowIfCancellationRequested();
					if (c.StreamBroken || c.Session.State != SessionState.CharacterSelected || c.Session.SelectedCharacterId != character || c.QuestAdventure != run || !run.Settled || run.Tournament.Claimed)
					{
						break;
					}
					if (run.Tournament.CardsOpened)
					{
						await SendTournamentSelection(c, run.Tournament, token);
					}
				}
				finally
				{
					OperationGate.Release();
				}
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
		}
		catch (Exception ex2)
		{
			_log.Write(ProtocolLogLevel.Warn, "TOURNAMENT", "Stopped selection refresh: " + ex2.Message, c.ConnectionId);
		}
	}

	public async Task<bool> TryEnterTownCinematicAsync(GameConnectionState c, CharacterRecord character, CancellationToken ct)
	{
		if (c.Session.State == SessionState.CharacterSelected && c.Session.AccountId == character.AccountId && c.Session.SelectedCharacterId == character.Id && character.TutorialCompleted)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				uint? questTownId = c.QuestTownId;
				if (questTownId.HasValue)
				{
					uint town = questTownId.GetValueOrDefault();
					if (c.QuestAdventure == null && !c.QuestDungeonMenu && !c.PendingTownTeleport.HasValue && (!c.SceneEntrySent || c.TutorialReturnSent))
					{
						(long, uint, uint, ushort)? enteredTownCinematic = c.EnteredTownCinematic;
						if (enteredTownCinematic.HasValue)
						{
							(long, uint, uint, ushort) valueOrDefault = enteredTownCinematic.GetValueOrDefault();
							if (valueOrDefault.Item1 != character.Id || valueOrDefault.Item2 != town || valueOrDefault.Item3 != c.QuestTownArea)
							{
								c.EnteredTownCinematic = null;
							}
						}
						QuestAdventureProfile[] array = Profiles.Where((QuestAdventureProfile p) => p.CinematicAutoExit && CanEnterCinematic(p, c, character)).Take(2).ToArray();
						if (array.Length != 1 || c.EnteredTownCinematic?.Quest == array[0].Quest)
						{
							return false;
						}
						QuestAdventureProfile profile = RemapActors(c, array[0].SelectDifficulty(0), character.Id);
						if ((object)profile == null)
						{
							return false;
						}
						c.PendingQuestContinuation = null;
						c.PreviousQuestSettlement = null;
						c.QuestContinuationRetryRequested = false;
						c.ReturnedQuestCinematic = null;
						c.PendingNpcRangeCallbacks.Clear();
						foreach (int item in _characters.TownCinematicsR136(character.AccountId, character.Id, profile.Quest))
						{
							c.QuestObservedCinematics.Add(item);
						}
						QuestAdventureState run = new QuestAdventureState(profile);
						c.QuestAdventure = run;
						RememberTownCinematic(c, character, profile);
						await EnterDungeonGateAsync(c, character, ct);
						await Send(c, 0, 27, Convert.FromHexString(profile.SelectionHex), ct);
						await SendDungeonUserStateAsync(c, character.Id, ct);
						await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
						await InstallRoom(c, run, ct, 0);
						await SendDungeonUserStateAsync(c, character.Id, ct);
						_log.Write(ProtocolLogLevel.Info, "QUEST", $"Entered town cinematic dungeon={profile.Id} quest={profile.Quest}; town={town} area={c.QuestTownArea}; awaiting loading and objective callback", c.ConnectionId);
						return true;
					}
				}
			}
		}
		return false;
	}

	private void RememberTownCinematic(GameConnectionState c, CharacterRecord character, QuestAdventureProfile profile)
	{
		if (profile.CinematicAutoExit && CanEnterCinematic(profile, c, character))
		{
			c.EnteredTownCinematic = (character.Id, c.QuestTownId ?? character.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : character.AreaId, profile.Quest);
		}
	}

	private async Task<bool> OpenTrainingRoomAsync(GameConnectionState c, CharacterRecord character, byte[] request, CancellationToken ct)
	{
		if (request.Length != 8 || ((ReadOnlySpan<byte>)request.AsSpan(4)).IndexOfAnyExcept((byte)0) >= 0 || !Cn110TrainingRooms.IsTrainingId(BinaryPrimitives.ReadUInt32LittleEndian(request)))
		{
			return false;
		}
		QuestAdventureProfile profile = OrdinaryProfiles.SingleOrDefault((QuestAdventureProfile p) => p.IsTrainingRoom && p.Id == BinaryPrimitives.ReadUInt32LittleEndian(request));
		if ((object)profile == null || character.Level < profile.MinimumLevel || c.QuestAdventure != null || c.QuestDungeonMenu)
		{
			return true;
		}
		c.QuestDungeonMenu = true;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		await EnterDungeonGateAsync(c, character, ct);
		await Send(c, 0, 27, Convert.FromHexString(profile.SelectionHex), ct);
		await SendDungeonUserStateAsync(c, character.Id, ct);
		return true;
	}

	private bool DeferAuthoredWarp(GameConnectionState c, QuestAdventureState run, ReadOnlyMemory<byte> frame)
	{
		QuestAdventureRoom currentRoom = run.CurrentRoom;
		if (run.Profile.IsOdyssey && !run.Settled && run.Layer < 0 && currentRoom.Layers.Length == 0 && (object)currentRoom.SceneVisit == null && !run.VisitingWarpRoom.HasValue && (object)run.PendingWarpMove == null)
		{
			run.PendingWarpMove = new DeferredQuestWarp(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, run.Room, run.Layer, run.RoomGeneration, run.LifeRequests.Count, frame.ToArray());
			SaveDurableStorySoloR319(run);
			SaveDurableOrdinaryPartyR175(run);
			_log.Write(ProtocolLogLevel.Info, "SCENE", $"Deferred authored warp dungeon={run.Profile.Id} map={currentRoom.Map.MapId}; current-room deaths still required", c.ConnectionId);
			return true;
		}
		return false;
	}

	private async Task ResumeAuthoredWarp(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		DiscardStaleAuthoredWarp(c, run);
		DeferredQuestWarp pendingWarpMove = run.PendingWarpMove;
		if ((object)pendingWarpMove != null && RoomClear(run))
		{
			run.PendingWarpMove = null;
			await HandleAsync(c, 45, pendingWarpMove.Frame, ct);
		}
	}

	private static void DiscardStaleAuthoredWarp(GameConnectionState c, QuestAdventureState? run)
	{
		DeferredQuestWarp deferredQuestWarp = run?.PendingWarpMove;
		if ((object)deferredQuestWarp == null)
		{
			return;
		}
		if (c.QuestAdventure == run && c.Session.AccountId == deferredQuestWarp.Account && c.Session.SelectedCharacterId == deferredQuestWarp.Character && run.Loaded && !run.Clear && !run.Settled && run.Room == deferredQuestWarp.Room && run.Layer == deferredQuestWarp.Layer && run.RoomGeneration == deferredQuestWarp.Generation)
		{
			DungeonCharacterLife life = run.Life;
			if (((object)life == null || !life.Dead) && run.LifeRequests.Count == deferredQuestWarp.LifeRequests)
			{
				return;
			}
		}
		run.PendingWarpMove = null;
	}

	private static bool VisitDeathsComplete(QuestAdventureState run, QuestSceneVisit visit)
	{
		return visit.TriggerDeaths.All((uint code) => run.CurrentRoom.Map.Records.Where((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == code).All((byte[] r) => run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))));
	}

	private static bool VisitSourceClear(QuestAdventureState run, QuestSceneVisit visit)
	{
		if (!RoomClear(run))
		{
			if (visit.LiveReturnSignal && run.Profile.IsOdyssey && run.CurrentRoom.Map.MapId == run.Profile.ClearMap && run.Profile.HuntMonster != 0 && visit.ReturnDeaths.SequenceEqual(new uint[1] { run.Profile.HuntMonster }))
			{
				return run.CurrentRoom.Map.Records.All((byte[] r) => run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))) || run.CurrentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))) || (r[13] == 3 && BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == run.Profile.HuntMonster));
			}
			return false;
		}
		return true;
	}

	private async Task<bool> MoveSceneVisit(GameConnectionState c, QuestAdventureState run, int target, CancellationToken ct)
	{
		if (target < 0)
		{
			return false;
		}
		QuestAdventureRoom source = run.CurrentRoom;
		QuestAdventureRoom destination = run.Profile.Rooms[target];
		int? visitingWarpRoom = run.VisitingWarpRoom;
		if (visitingWarpRoom.HasValue)
		{
			int valueOrDefault = visitingWarpRoom.GetValueOrDefault();
			QuestSceneVisit sceneVisit = run.Profile.Rooms[valueOrDefault].SceneVisit;
			if (target != valueOrDefault || source.Map.MapId != sceneVisit.Map || !RoomClear(run))
			{
				return false;
			}
			RememberSceneVisitR105(run, valueOrDefault, sceneVisit.ReturnPosition);
			RememberStorySceneVisitR112(run, valueOrDefault, sceneVisit.ReturnPosition);
			run.Room = valueOrDefault;
			run.EntryDirection = null;
			run.ReturnedWarps.Add(valueOrDefault);
			await InstallRoom(c, run, ct, 0, sceneVisit.ReturnPosition);
			return true;
		}
		QuestSceneVisit outbound = source.SceneVisit;
		if ((object)outbound == null || run.ReturnedWarps.Contains(run.Room) || destination.Map.MapId != outbound.Map || !VisitDeathsComplete(run, outbound) || !VisitSourceClear(run, outbound))
		{
			return false;
		}
		run.VisitingWarpRoom = run.Room;
		RememberSceneVisitR105(run, target, outbound.OutPosition);
		RememberStorySceneVisitR112(run, target, outbound.OutPosition);
		run.Room = target;
		run.EntryDirection = null;
		await InstallRoom(c, run, ct, 0, outbound.OutPosition);
		_log.Write(ProtocolLogLevel.Info, "SCENE", $"Started authored scene visit dungeon={run.Profile.Id} source={source.Map.MapId} target={destination.Map.MapId} liveReturnSignal={outbound.LiveReturnSignal}; terminal death still required", c.ConnectionId);
		return true;
	}

	private bool DeferWarpDeath(QuestAdventureState run, ushort actor, ReadOnlyMemory<byte> frame)
	{
		int? visitingWarpRoom = run.VisitingWarpRoom;
		if (visitingWarpRoom.HasValue)
		{
			int valueOrDefault = visitingWarpRoom.GetValueOrDefault();
			if (!run.Settled && !run.IsDead(valueOrDefault, -1, actor) && (run.Room != valueOrDefault || !run.Loaded))
			{
				QuestAdventureRoom battle = run.Profile.Rooms[valueOrDefault];
				if (!battle.Map.Records.Any((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor && battle.NonBlockingEntities.Contains(actor) && battle.SceneVisit.ReturnDeaths.Contains(BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)))))
				{
					return false;
				}
				run.DeferredBaseDeaths.TryAdd((valueOrDefault, actor), frame.ToArray());
				return true;
			}
		}
		return false;
	}

	internal WatcherBattle PrepareWatcher(GameConnectionState c, WatcherRun run, Cn115WatcherPreparation preparation)
	{
		if (!run.Owns(new WatcherRun.Character(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), c.ConnectionId) || run.ActorAttempt != run.Attempt)
		{
			throw new InvalidDataException("Watcher scene ownership changed");
		}
		c.NextOrdinaryMonster = run.ActorStart;
		QuestAdventureProfile profile = RemapActors(c, run.Encounter.Scene.Profile, run.Owner.Id) ?? throw new InvalidDataException("Watcher actor reservation exhausted");
		WatcherBattle watcherBattle = new WatcherBattle(run.Id.ToString("N"), run.Attempt, c, profile, preparation)
		{
			IntruderRoom = run.Battle.IntruderRoom,
			IntruderSlot = run.Battle.IntruderSlot
		};
		watcherBattle.State.Watcher = watcherBattle;
		c.QuestAdventure = watcherBattle.State;
		c.QuestDungeonMenu = false;
		c.PendingQuestContinuation = null;
		c.PreviousQuestSettlement = null;
		c.QuestContinuationRetryRequested = false;
		c.ReturnedQuestCinematic = null;
		RefreshWatcher(watcherBattle, run);
		return watcherBattle;
	}

	internal static void RefreshWatcher(WatcherBattle battle, WatcherRun run)
	{
		if (battle.RunId != run.Id.ToString("N") || battle.Attempt != run.Attempt)
		{
			throw new InvalidDataException("Watcher scene generation changed");
		}
		QuestAdventureState state = battle.State;
		foreach (SemiraidEncounter.Death death in run.Encounter.Deaths)
		{
			state.Room = death.Room;
			state.Layer = death.Layer;
			state.Dead.Add(BinaryPrimitives.ReadUInt16LittleEndian(state.CurrentRoom.Map.Records[death.Slot].AsSpan(6)));
		}
		state.Room = run.Encounter.Room;
		state.Layer = run.Encounter.Layer;
		bool clear = (uint)(run.State - 3) <= 1u;
		state.Clear = clear;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Id, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterWatcherAsync(WatcherBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Watcher owner");
		Cn110TownReturnOwnershipR780.Lease entryOwnerR1340EnterWatcherAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterWatcherAsync))
		{
			return;
		}
		await EnterDungeonGateAsync(c, player, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterWatcherAsync))
		{
			return;
		}
		byte[] array = Convert.FromHexString(profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(c, 0, 27, array, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterWatcherAsync))
		{
			return;
		}
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterWatcherAsync))
		{
			return;
		}
		await SendWatcherRoomAsync(battle, ct);
		if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterWatcherAsync))
		{
			byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)player.Id));
			await Send(c, 0, 3, array2, ct);
			if (Cn110TownReturnOwnershipR780.Current(c, entryOwnerR1340EnterWatcherAsync))
			{
				battle.EntrySent = true;
			}
		}
	}

	internal async Task SendWatcherRoomAsync(WatcherBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		Cn110TownReturnOwnershipR780.Lease roomOwnerR1340SendWatcherRoomAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, battle.Connection.Session.AccountId.Value, battle.Connection.Session.SelectedCharacterId.Value);
		if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1340SendWatcherRoomAsync))
		{
			await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
			if (Cn110TownReturnOwnershipR780.Current(c, roomOwnerR1340SendWatcherRoomAsync))
			{
				battle.RoomSent = true;
				battle.LoadingRequested = false;
			}
		}
	}

	internal async Task LoadWatcherAsync(WatcherBattle battle, CancellationToken ct)
	{
		await Send(battle.Connection, 1, 37, Convert.FromHexString(battle.State.Profile.LoadingAckHex), ct);
		await Send(battle.Connection, 0, 30, Convert.FromHexString(battle.State.Profile.LoadingResultHex), ct);
		battle.State.Loaded = true;
	}

	internal Task ClearWatcherAsync(WatcherBattle battle, CancellationToken ct)
	{
		return Send(battle.Connection, 0, 31, Convert.FromHexString(battle.State.Profile.ClearHex), ct);
	}

	internal async Task ReturnWatcherAsync(WatcherBattle battle, WatcherRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Watcher return owner");
		Cn110TownReturnOwnershipR780.Lease returnOwnerR1000ReturnWatcherAsync = Cn110TownReturnOwnershipR780.Capture(c, battle.State, player.AccountId, player.Id);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnWatcherAsync))
		{
			return;
		}
		await NotifyCn110ContentCompletionAsync(c, player.AccountId, player.Id, battle.State, "watcher", ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnWatcherAsync))
		{
			return;
		}
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		if (!Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnWatcherAsync))
		{
			return;
		}
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		if (Cn110TownReturnOwnershipR780.Current(c, returnOwnerR1000ReturnWatcherAsync))
		{
			c.PreviousQuestSettlement = battle.State.Profile;
			c.QuestAdventure = null;
			ResetOrdinaryMonsterBaseline(c);
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		}
	}

	internal SpecialDungeonExperience? WatcherKillExperience(WatcherBattle battle, WatcherRun run, byte[] record)
	{
		CharacterRecord characterRecord = _characters.Find(run.Owner.Account, run.Owner.Id) ?? throw new InvalidDataException("Missing Watcher experience owner");
		bool flag = characterRecord.Level >= 115 || battle.State.Profile.DisableExperience;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag || battle.State.CurrentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return null;
		}
		uint num;
		byte level;
		long? expectedAccountExperience;
		checked
		{
			num = (uint)Math.Min((_ordinaryRewards ?? throw new InvalidDataException("Missing Watcher experience table")).Experience(record[12]), Math.Max(0L, _rewards.MaximumExperience(115) - characterRecord.Experience));
			level = Math.Min((byte)115, _rewards.Level(characterRecord.Experience + num));
			expectedAccountExperience = null;
			if (run.State == WatcherRun.RunState.Cleared && !run.Variant.DisableClearReward)
			{
				SpecialDungeonExperience specialDungeonExperience = (Settlement ?? throw new InvalidDataException("Missing Watcher clear experience")).PrepareSpecial(characterRecord with
				{
					Experience = unchecked(characterRecord.Experience + num),
					Level = level
				}, battle.State.Profile);
				if ((object)specialDungeonExperience != null)
				{
					num += specialDungeonExperience.Amount;
					level = specialDungeonExperience.Level;
					expectedAccountExperience = specialDungeonExperience.ExpectedAccountExperience;
				}
			}
			if (num == 0)
			{
				return null;
			}
		}
		_progression.PrepareExperienceValidation(battle.Connection, characterRecord)(characterRecord with
		{
			Experience = characterRecord.Experience + num,
			Level = level
		});
		run.AddExperience(num, record[13] == 3);
		return new SpecialDungeonExperience(characterRecord.Experience, characterRecord.Level, num, level, expectedAccountExperience);
	}

	internal SpecialDungeonQuestProgress[] WatcherQuestPlan(WatcherBattle battle, WatcherRun run, byte[] record, string key)
	{
		QuestAdventureRoom currentRoom = battle.State.CurrentRoom;
		bool flag = _runtime == null;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag || currentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		CharacterRecord character = _characters.Find(run.Owner.Account, run.Owner.Id) ?? throw new InvalidDataException("Missing Watcher quest owner");
		return _runtime.SpecialEventPlan(character, checked(new PvfQuestObjectives.Run((int)battle.State.Profile.Id, battle.State.Profile.Difficulty, (int)currentRoom.Map.MapId)), BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), key, run.Encounter.Cleared, run.State == WatcherRun.RunState.Cleared).ToArray();
	}

	internal byte[][] RollWatcherGround(QuestAdventureProfile profile, byte[] record)
	{
		if (_ordinaryRewards == null || _inventory == null || profile.DisableDrop)
		{
			return Array.Empty<byte[]>();
		}
		IReadOnlyList<PvfOrdinaryRewards.Reward> readOnlyList = _ordinaryRewards.RollAuthored(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)), record[12], profile.Difficulty, profile.BasisLevel, profile.Id, Random.Shared);
		List<byte[]> list = new List<byte[]>();
		foreach (PvfOrdinaryRewards.Reward item in readOnlyList)
		{
			bool flag = (object)_inventory.Rule(item.Item) != null;
			uint num = ((!flag) ? 1u : item.Count);
			if (num > 2048 || list.Count + num > 2048)
			{
				throw new InvalidDataException("Excessive Watcher loot");
			}
			for (int i = 0; i < num; i++)
			{
				list.Add(_inventory.NewGroundState(item.Item, flag ? 1u : item.Count));
			}
		}
		return list.ToArray();
	}

	private static StartMapCn115.Body WatcherMap(QuestAdventureState state, StartMapCn115.Body map)
	{
		WatcherBattle b = state.Watcher;
		if (b == null || b.IntruderSlot < 0 || state.Room != b.IntruderRoom || state.Layer != -1)
		{
			return map;
		}
		return map with
		{
			Records = map.Records.Where((byte[] _, int slot) => slot != b.IntruderSlot).ToArray()
		};
	}

	internal async Task CardsWatcherAsync(WatcherBattle battle, WatcherRun run, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(battle.State.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), SaturateUInt16(run.Owner.Id));
		byte[] array2;
		if (run.Variant.RewardCard)
		{
			byte[] template = Convert.FromHexString(battle.State.Profile.RewardsHex);
			uint kills = SaturateAdd(run.MonsterExperience, run.BossExperience);
			uint bossExperience = run.BossExperience;
			IReadOnlyList<DungeonRewardsCn115.FreeCard> free = (run.Variant.RewardCard ? ((IReadOnlyList<DungeonRewardsCn115.FreeCard>)new _003C_003Ez__ReadOnlySingleElementList<DungeonRewardsCn115.FreeCard>(new DungeonRewardsCn115.FreeCard(0, 0u, run.ClearGold.GetValueOrDefault(), new byte[21]))) : ((IReadOnlyList<DungeonRewardsCn115.FreeCard>)Array.Empty<DungeonRewardsCn115.FreeCard>()));
			array2 = DungeonRewardsCn115.Cards(template, kills, bossExperience, 0u, free, Array.Empty<DungeonRewardsCn115.AdditionalCard>());
		}
		else
		{
			array2 = DungeonRewardsCn115.NoCardCompletion(SaturateAdd(run.MonsterExperience, run.BossExperience), run.BossExperience);
		}
		byte[] cards = array2;
		await Send(battle.Connection, 0, 34, array, ct);
		await Send(battle.Connection, 0, 35, cards, ct, compressed: true);
		battle.State.Settled = true;
		battle.RewardSent = true;
		await NotifyCn110ContentCompletionAsync(battle.Connection, run.Owner.Account, run.Owner.Id, battle.State, "watcher", ct);
	}

	private byte[] AdventureStatus(QuestAdventureState run, QuestAdventureRoom room)
	{
		return Convert.FromHexString(run.Profile.IsWeiyang ? _options.SceneStatusHex : room.StatusHex);
	}

	private byte[] WeiyangDeath(ushort monster, IReadOnlyList<DungeonDropCn115.Drop> drops, byte[] actor)
	{
		if (actor[13] != 3 && actor[15] != 1)
		{
			if (drops.Count != 0)
			{
				return DungeonDropCn115.Death(monster, drops, boss: false, Convert.FromHexString(_options.MonsterDeathTrailerHex));
			}
			return MonsterDeathCn115.Build(monster, Convert.FromHexString(_options.MonsterDeathTrailerHex));
		}
		return DungeonDropCn115.CompactDeath(monster, drops, actor[13] == 3);
	}

	private void ValidateWeiyangEntry(CharacterRecord character, QuestAdventureState run)
	{
		QuestAdventureProfile profile = run.Profile;
		(string, int)[] array = new (string, int)[12]
		{
			(profile.SelectionHex, 56),
			(profile.InfoHex, 64),
			(profile.LoadingAckHex, 16),
			(profile.LoadingResultHex, 16),
			(profile.ClearHex, 16),
			(profile.ResultHex, 40),
			(profile.RewardsHex, 373),
			(_weiyang.Wire.GateNoticeHex, 16),
			(_weiyang.Wire.RemovedCompassTrailerHex, 5),
			(_options.DungeonGateAreaHex, 32),
			(_options.SceneUserStateHex, 16),
			(_options.SceneStatusHex, 16)
		};
		for (int i = 0; i < array.Length; i++)
		{
			(string, int) tuple = array[i];
			if (Convert.FromHexString(tuple.Item1).Length != tuple.Item2)
			{
				throw new InvalidDataException("Incomplete Weiyang wire configuration");
			}
		}
		if (!profile.IsWeiyang || profile.Rooms.Length == 0 || BinaryPrimitives.ReadUInt32LittleEndian(Convert.FromHexString(profile.InfoHex)) != profile.Id || profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom r) => Convert.FromHexString(r.StatusHex).Length != 16))
		{
			throw new InvalidDataException("Invalid prepared Weiyang profile");
		}
		checked
		{
			_ = (ushort)character.Id;
			WeiyangRewards(run);
			AdventureCheckpoint adventureCheckpoint = run.Checkpoint();
			QuestAdventureState.Restore(new SavedAdventure(adventureCheckpoint.RunId, 0L, adventureCheckpoint.Payload, Closed: false));
		}
	}

	private static byte[] WeiyangRewards(QuestAdventureState run)
	{
		return DungeonRewardsCn115.Common(Convert.FromHexString(run.Profile.RewardsHex), run.MonsterExperience, run.BossExperience, 0u);
	}

	private async Task SendWeiyangSettlement(GameConnectionState c, CharacterRecord character, QuestAdventureState run, CancellationToken ct)
	{
		byte[] array = Convert.FromHexString(run.Profile.ResultHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)character.Id));
		await Send(c, 0, 34, array, ct);
		await Send(c, 0, 35, WeiyangRewards(run), ct, compressed: true);
	}

	private void SaveWeiyang(GameConnectionState c, QuestAdventureState run, bool closed = false)
	{
		if (run.Profile.IsWeiyang)
		{
			CharacterRecord character = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Weiyang character is no longer owned");
			Cn115WeiyangRuntime weiyang = _weiyang;
			if (weiyang == null || !weiyang.Save(character, run.Checkpoint(closed)))
			{
				c.QuestAdventure = _weiyang?.Restore(character);
				throw new InvalidDataException("Adventure checkpoint conflicted; restored the committed state");
			}
			run.Revision++;
			if (closed)
			{
				c.WeiyangRequests.Clear();
			}
		}
	}

	public async Task RestoreWeiyangAsync(GameConnectionState c, CharacterRecord character, CancellationToken ct)
	{
		QuestAdventureState saved = _weiyang?.Restore(character);
		if (saved != null)
		{
			c.QuestAdventure = saved;
			c.SelectedWeiyangCompass = null;
			c.WeiyangRecoveryPending = true;
			AdvanceRestoredAdventureCounters(c, saved);
			await SendWeiyangEntry(c, character, saved, consumed: false, ct);
			_log.Write(ProtocolLogLevel.Info, "WEIYANG", $"Restored run={saved.RunId} room={saved.Room} cleared={saved.Clear} settled={saved.Settled}; no ticket consumption", c.ConnectionId);
		}
	}

	private async Task SendWeiyangEntry(GameConnectionState c, CharacterRecord character, QuestAdventureState run, bool consumed, CancellationToken ct)
	{
		WeiyangRunInfo info = run.Weiyang;
		await EnterDungeonGateAsync(c, character, ct, _weiyang.Wire.GateNoticeHex);
		await Send(c, 0, 27, Convert.FromHexString(run.Profile.SelectionHex), ct);
		if (consumed)
		{
			await Send(c, 0, 14, WeiyangCn115.RemovedCompass(info.Compass.Address.Slot, Convert.FromHexString(_weiyang.Wire.RemovedCompassTrailerHex)), ct, compressed: true);
		}
		checked
		{
			await Send(c, 0, 1918, WeiyangCn115.BuildRunState(new WeiyangCn115.RunState(info.Compass.State.AsSpan(128, 8).ToArray(), info.CommonCount, info.FollowerCount, (uint)info.Floor, info.UnverifiedTail)), ct);
			await Send(c, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
			await InstallRoom(c, run, ct, 0, null, forceFull: true);
			if (consumed)
			{
				await Send(c, 1, 1783, WeiyangCn115.BuildResult(new WeiyangCn115.CompassResult(0, 2, info.Compass.Address.Slot)), ct);
			}
			byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), (ushort)character.Id);
			await Send(c, 0, 3, array, ct);
		}
	}

	private async Task<bool> HandleWeiyang(GameConnectionState c, CharacterRecord character, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (_weiyang == null)
		{
			return false;
		}
		if (frame.Length != 21)
		{
			return true;
		}
		WeiyangCn115.CompassAction request;
		try
		{
			request = WeiyangCn115.ParseAction(Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 1783, frame.Span.Slice(13), encrypt: false));
		}
		catch (InvalidDataException)
		{
			return true;
		}
		ushort item = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		(long Id, ushort sequence) key = (Id: character.Id, sequence: item);
		if (c.WeiyangRequests.TryGetValue(key, out (sbyte, int, byte[]) value))
		{
			int num2;
			bool flag;
			int num;
			switch (value.Item1)
			{
			case 0:
			{
				(long, InventoryItemRecord)? selectedWeiyangCompass = c.SelectedWeiyangCompass;
				if (selectedWeiyangCompass.HasValue)
				{
					(long, InventoryItemRecord) valueOrDefault = selectedWeiyangCompass.GetValueOrDefault();
					if (valueOrDefault.Item1 == character.Id)
					{
						num2 = ((valueOrDefault.Item2.Address.Slot == value.Item2) ? 1 : 0);
						goto IL_01e5;
					}
				}
				num2 = 0;
				goto IL_01e5;
			}
			case 1:
				flag = !c.SelectedWeiyangCompass.HasValue;
				break;
			case 2:
			{
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure != null)
				{
					QuestAdventureProfile profile = questAdventure.Profile;
					if ((object)profile != null && profile.IsWeiyang)
					{
						num = ((questAdventure.Weiyang.Compass.Address.Slot == value.Item2) ? 1 : 0);
						goto IL_01ef;
					}
				}
				num = 0;
				goto IL_01ef;
			}
			default:
				{
					flag = false;
					break;
				}
				IL_01e5:
				flag = (byte)num2 != 0;
				break;
				IL_01ef:
				flag = (byte)num != 0;
				break;
			}
			if (flag)
			{
				if (value.Item1 == request.Mode && value.Item2 == request.Slot)
				{
					await Send(c, 1, 1783, value.Item3, ct);
				}
				return true;
			}
			c.WeiyangRequests.Remove(key);
		}
		bool entryCommitted = false;
		Exception ex3 = default;
		try
		{
			if (request.Mode == 0)
			{
				QuestAdventureState questAdventure2 = c.QuestAdventure;
				if (questAdventure2 != null && !questAdventure2.Settled)
				{
					throw new InvalidDataException("Cannot change compass during an active run");
				}
				c.SelectedWeiyangCompass = (character.Id, _weiyang.Select(character, request.Slot));
				await Send(c, 0, 2043, WeiyangCn115.BuildSelectionState(new WeiyangCn115.SelectionState(0, 0, 0, 0)), ct);
			}
			else
			{
				if (request.Mode != 1)
				{
					QuestAdventureState questAdventure3 = c.QuestAdventure;
					if (questAdventure3 != null)
					{
						QuestAdventureProfile profile2 = questAdventure3.Profile;
						if ((object)profile2 != null && profile2.IsWeiyang && !questAdventure3.Settled && questAdventure3.Weiyang.Compass.Address.Slot == request.Slot)
						{
							await Send(c, 1, 1783, WeiyangCn115.BuildResult(new WeiyangCn115.CompassResult(0, 2, request.Slot)), ct);
							return true;
						}
					}
					if (c.QuestAdventure == null)
					{
						(long, InventoryItemRecord)? selectedWeiyangCompass2 = c.SelectedWeiyangCompass;
						if (selectedWeiyangCompass2.HasValue)
						{
							(long Character, InventoryItemRecord Compass) selected = selectedWeiyangCompass2.GetValueOrDefault();
							if (selected.Character == character.Id && selected.Compass.Address.Slot == request.Slot)
							{
								if (ReleasePreviousOtherGroup != null && Cn110CharacterBulk.InTown(c))
								{
									LogicalSession.IdentityStamp weiyangOwner = c.Session.ReadIdentity();
									await ReleasePreviousOtherGroup(c, item, frame.Span.Slice(13).ToArray(), ct);
									if (!c.Session.Owns(weiyangOwner) || c.QuestAdventure != null)
									{
										return true;
									}
								}
								QuestAdventureState questAdventureState = _weiyang.Prepare(character, selected.Compass, Random.Shared);
								questAdventureState = new QuestAdventureState(RemapActors(c, questAdventureState.Profile, character.Id) ?? throw new InvalidDataException("Actor identity budget exhausted"))
								{
									RunId = questAdventureState.RunId,
									Weiyang = questAdventureState.Weiyang
								};
								ValidateWeiyangEntry(character, questAdventureState);
								QuestAdventureState committed = _weiyang.Begin(character, questAdventureState);
								entryCommitted = true;
								c.QuestAdventure = committed;
								c.SelectedWeiyangCompass = null;
								c.QuestDungeonMenu = false;
								c.PendingQuestContinuation = null;
								c.PreviousQuestSettlement = null;
								c.WeiyangRecoveryPending = false;
								byte[] item2 = WeiyangCn115.BuildResult(new WeiyangCn115.CompassResult(0, 2, request.Slot));
								c.WeiyangRequests.Add(key, (request.Mode, request.Slot, item2));
								await SendWeiyangEntry(c, character, committed, consumed: true, ct);
								_log.Write(ProtocolLogLevel.Info, "WEIYANG", $"Entered run={committed.RunId} floor={committed.Weiyang.Floor} dungeon={committed.Profile.Id} compass={selected.Compass.Instance}", c.ConnectionId);
								return true;
							}
						}
					}
					throw new InvalidDataException("Entry does not match the selected owned compass");
				}
				c.SelectedWeiyangCompass = null;
			}
			byte[] array = WeiyangCn115.BuildResult(new WeiyangCn115.CompassResult(0, request.Mode, request.Slot));
			c.WeiyangRequests.Add(key, (request.Mode, request.Slot, array));
			await Send(c, 1, 1783, array, ct);
		}
		catch (Exception ex2) when (((Func<bool>)delegate
		{
			// Could not convert BlockContainer to single expression
			ex3 = ex2;
			return ((Func<bool>)(() =>
			{
				bool flag2 = !entryCommitted;
				if (flag2)
				{
					flag2 = ((ex3 is InvalidDataException || ex3 is ArgumentException || ex3 is OverflowException || ex3 is FormatException) ? true : false);
				}
				return flag2;
			}))();
		}).Invoke())
		{
			_log.Write(ProtocolLogLevel.Warn, "WEIYANG", $"C1783 rejected mode={request.Mode} slot={request.Slot}: {ex3.Message}", c.ConnectionId);
			await Send(c, 1, 1783, WeiyangCn115.Failure(_weiyang.Wire.RejectionCode), ct);
		}
		return true;
	}

	internal SpecialDungeonQuestProgress[] SeonQuestPlan(SeonBattle battle, SeonRun run, byte[] record, string eventKey)
	{
		bool flag = _runtime == null;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom questAdventureRoom = battle.Profile.Rooms.Single((QuestAdventureRoom r) => SeonBattle.Cell(r) == run.Position);
		if (questAdventureRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)questAdventureRoom.Map.MapId));
		return battle.Members.Where((SeonBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && SeonBattle.Cell(m.State.CurrentRoom) == run.Position && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((SeonBattle.Participant m) =>
		{
			CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
			return ((object)characterRecord != null) ? _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.RoomClear(run.Position), run.State == SeonRun.RunState.Succeeded) : Array.Empty<SpecialDungeonQuestProgress>();
		}).ToArray();
	}

	internal async Task PublishSeonQuests(GameConnectionState c, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (accountId.HasValue)
		{
			long valueOrDefault2 = accountId.GetValueOrDefault();
			CharacterRecord characterRecord = _characters.Find(valueOrDefault, valueOrDefault2);
			if ((object)characterRecord != null)
			{
				_runtime?.RefreshCollections(characterRecord);
				await _progression.SendProgressAsync(c, characterRecord, ct);
			}
		}
	}

	internal Dictionary<SpecialDungeonOwner, SpecialDungeonExperience> StormKillExperience(StormBattle battle, StormRun run, byte[] record)
	{
		Dictionary<SpecialDungeonOwner, SpecialDungeonExperience> dictionary = new Dictionary<SpecialDungeonOwner, SpecialDungeonExperience>();
		bool flag = battle.Profile.DisableExperience;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag || battle.Profile.Rooms[run.Encounter.Room].NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return dictionary;
		}
		foreach (StormBattle.Participant item in battle.Members.Where((StormBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == run.Encounter.Room && m.State.Layer == run.Encounter.Layer && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			CharacterRecord characterRecord = _characters.Find(item.Account, item.Character) ?? throw new InvalidDataException("Missing Storm experience member");
			if (characterRecord.Level >= 115)
			{
				continue;
			}
			uint num;
			byte level;
			long? expectedAccountExperience;
			checked
			{
				num = (uint)Math.Min((_ordinaryRewards ?? throw new InvalidDataException("Missing Storm kill experience rules")).Experience(record[12]), Math.Max(0L, _rewards.MaximumExperience(115) - characterRecord.Experience));
				run.AddExperience(item.Character, num, record[13] == 3);
				level = Math.Min((byte)115, _rewards.Level(characterRecord.Experience + num));
				expectedAccountExperience = null;
				if (run.State == StormRun.RunState.Succeeded && !run.Variant.DisableClearReward)
				{
					CharacterRecord current2 = characterRecord with
					{
						Experience = unchecked(characterRecord.Experience + num),
						Level = level
					};
					SpecialDungeonExperience specialDungeonExperience = (Settlement ?? throw new InvalidDataException("Missing Storm clear experience rules")).PrepareSpecial(current2, battle.Profile);
					if ((object)specialDungeonExperience != null)
					{
						num += specialDungeonExperience.Amount;
						level = specialDungeonExperience.Level;
						expectedAccountExperience = specialDungeonExperience.ExpectedAccountExperience;
					}
				}
			}
			if (num != 0)
			{
				_progression.PrepareExperienceValidation(item.Connection, characterRecord)(characterRecord with
				{
					Experience = characterRecord.Experience + num,
					Level = level
				});
				dictionary.Add(new SpecialDungeonOwner(item.Account, item.Character), new SpecialDungeonExperience(characterRecord.Experience, characterRecord.Level, num, level, expectedAccountExperience));
			}
		}
		return dictionary;
	}

	internal SpecialDungeonQuestProgress[] StormQuestPlan(StormBattle battle, StormRun run, byte[] record, string eventKey)
	{
		bool flag = _runtime == null;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom currentRoom = battle.Members[0].State.CurrentRoom;
		if (currentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)currentRoom.Map.MapId));
		return battle.Members.Where((StormBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == run.Encounter.Room && m.State.Layer == run.Encounter.Layer && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((StormBattle.Participant m) =>
		{
			CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
			return ((object)characterRecord != null) ? _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == StormRun.RunState.Succeeded) : Array.Empty<SpecialDungeonQuestProgress>();
		}).ToArray();
	}

	internal async Task PublishStormQuests(GameConnectionState c, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord player = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)player != null)
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && !questAdventure.Profile.DisableExperience)
			{
				await _progression.SendExperienceAsync(c, player, ct);
			}
			_runtime?.RefreshCollections(player);
			await _progression.SendProgressAsync(c, player, ct);
		}
	}

	internal Dictionary<SpecialDungeonOwner, SpecialDungeonExperience> TayberrsKillExperience(TayberrsBattle battle, TayberrsRun run, byte[] record)
	{
		Dictionary<SpecialDungeonOwner, SpecialDungeonExperience> dictionary = new Dictionary<SpecialDungeonOwner, SpecialDungeonExperience>();
		bool flag = battle.Profile.DisableExperience;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag || battle.Profile.Rooms[run.Encounter.Room].NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return dictionary;
		}
		foreach (TayberrsBattle.Participant item in battle.Members.Where((TayberrsBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == run.Encounter.Room && m.State.Layer == run.Encounter.Layer && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			CharacterRecord characterRecord = _characters.Find(item.Account, item.Character) ?? throw new InvalidDataException("Missing Tayberrs experience member");
			if (characterRecord.Level >= 115)
			{
				continue;
			}
			uint num;
			byte level;
			long? expectedAccountExperience;
			checked
			{
				num = (uint)Math.Min((_ordinaryRewards ?? throw new InvalidDataException("Missing Tayberrs kill experience rules")).Experience(record[12]), Math.Max(0L, _rewards.MaximumExperience(115) - characterRecord.Experience));
				run.AddExperience(item.Character, num, record[13] == 3);
				level = Math.Min((byte)115, _rewards.Level(characterRecord.Experience + num));
				expectedAccountExperience = null;
				if (run.State == TayberrsRun.RunState.Succeeded)
				{
					CharacterRecord current2 = characterRecord with
					{
						Experience = unchecked(characterRecord.Experience + num),
						Level = level
					};
					SpecialDungeonExperience specialDungeonExperience = (Settlement ?? throw new InvalidDataException("Missing Tayberrs clear experience rules")).PrepareSpecial(current2, battle.Profile);
					if ((object)specialDungeonExperience != null)
					{
						num += specialDungeonExperience.Amount;
						level = specialDungeonExperience.Level;
						expectedAccountExperience = specialDungeonExperience.ExpectedAccountExperience;
					}
				}
			}
			if (num != 0)
			{
				_progression.PrepareExperienceValidation(item.Connection, characterRecord)(characterRecord with
				{
					Experience = characterRecord.Experience + num,
					Level = level
				});
				dictionary.Add(new SpecialDungeonOwner(item.Account, item.Character), new SpecialDungeonExperience(characterRecord.Experience, characterRecord.Level, num, level, expectedAccountExperience));
			}
		}
		return dictionary;
	}

	internal SpecialDungeonQuestProgress[] TayberrsQuestPlan(TayberrsBattle battle, TayberrsRun run, byte[] record, string eventKey)
	{
		bool flag = _runtime == null;
		if (!flag)
		{
			flag = (uint)(record[13] - 5) <= 4u;
		}
		if (flag)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		QuestAdventureRoom currentRoom = battle.Members[0].State.CurrentRoom;
		if (currentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)currentRoom.Map.MapId));
		return battle.Members.Where((TayberrsBattle.Participant m) => m.State.Loaded && m.Connection.QuestAdventure == m.State && m.State.Room == run.Encounter.Room && m.State.Layer == run.Encounter.Layer && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)).SelectMany((TayberrsBattle.Participant m) =>
		{
			CharacterRecord characterRecord = _characters.Find(m.Account, m.Character);
			return ((object)characterRecord != null) ? _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == TayberrsRun.RunState.Succeeded) : Array.Empty<SpecialDungeonQuestProgress>();
		}).ToArray();
	}

	internal async Task PublishTayberrsQuests(GameConnectionState c, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord player = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)player != null)
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && !questAdventure.Profile.DisableExperience)
			{
				await _progression.SendExperienceAsync(c, player, ct);
			}
			_runtime?.RefreshCollections(player);
			await _progression.SendProgressAsync(c, player, ct);
		}
	}

	private async Task ClearWisdom(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		WisdomRun wisdom = run.Wisdom;
		if ((object)wisdom == null)
		{
			return;
		}
		LegacyHellRun waves = wisdom.Waves;
		if (waves == null || waves.ClearSent || !wisdom.Final(run))
		{
			return;
		}
		byte[][] records = run.CurrentRoom.Map.Records;
		byte[][] array = records;
		foreach (byte[] array2 in array)
		{
			ushort num = BinaryPrimitives.ReadUInt16LittleEndian(array2.AsSpan(6));
			if (run.Dead.Add(num))
			{
				await SendGroundDeath(c, run, num, Array.Empty<DungeonDropCn115.Drop>(), array2, ct);
			}
		}
		await Send(c, 0, 777, Array.Empty<byte>(), ct);
		wisdom.Waves.ClearSent = true;
	}
}
