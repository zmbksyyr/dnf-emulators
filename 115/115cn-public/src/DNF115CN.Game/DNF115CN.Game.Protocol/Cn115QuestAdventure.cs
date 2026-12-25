using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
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
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115QuestAdventure
{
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

	public static readonly ushort[] OpCodes = new ushort[36]
	{
		15, 16, 35, 36, 37, 39, 42, 43, 45, 46,
		69, 70, 71, 72, 132, 191, 33, 449, 450, 1519,
		1584, 1893, 1894, 1417, 1418, 1426, 1783, 2262, 2062, 2059,
		2293, 2420, 2433, 2434, 2302, 2303
	};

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

	public Cn115DungeonSettlement? Settlement { get; init; }

	public Cn115BoostUpTraining? Training { get; init; }

	public Cn115SpecEvents? SpecEvents { get; init; }

	public Cn115PassEvents? Passes { get; init; }

	public Cn115Odyssey? Odyssey { get; init; }

	public Cn115ExplorerClub? ExplorerClub { get; init; }

	public Cn115Fatigue? Fatigue { get; set; }

	public Cn115OrdinaryCards? OrdinaryCards { get; set; }

	public Cn115GmDropRules? GmDrops { get; init; }

	public Cn115DazzlementPreparation? Dazzlement { get; set; }

	public SemaphoreSlim? OperationGate { get; init; }

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public TimeSpan ElevatorInterval { get; init; } = TimeSpan.FromSeconds(15L);

	public Cn115GravePreparation? Grave { get; set; }

	public Cn115GriefPreparation? Grief { get; set; }

	public Cn115InflorescencePreparation? Inflorescence { get; set; }

	public Cn115LegacyHell? LegacyHell { get; init; }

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

	public TimeSpan TournamentRefreshInterval { get; init; } = TimeSpan.FromSeconds(1L);

	public Cn115WatcherPreparation? Watcher { get; set; }

	public Cn115Wisdom? Wisdom { get; init; }

	internal SpecialDungeonQuestProgress[] ArbitratorQuestPlan(ArbitratorBattle battle, ArbitratorRun run, byte[] record, string eventKey)
	{
		bool flag = _runtime == null;
		if (!flag)
		{
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			return ((object)characterRecord == null) ? Array.Empty<SpecialDungeonQuestProgress>() : _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == ArbitratorRun.RunState.Succeeded);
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
			QuestAdventureState? questAdventure = c.QuestAdventure;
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			return ((object)characterRecord == null) ? Array.Empty<SpecialDungeonQuestProgress>() : _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == AsrahanLibraryRun.RunState.Succeeded);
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
			QuestAdventureState? questAdventure = c.QuestAdventure;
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			return ((object)characterRecord == null) ? Array.Empty<SpecialDungeonQuestProgress>() : _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == AsrahanPreRun.RunState.Succeeded);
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
			QuestAdventureState? questAdventure = c.QuestAdventure;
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			return ((object)characterRecord == null) ? Array.Empty<SpecialDungeonQuestProgress>() : _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == AssaultRun.RunState.Succeeded);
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
			QuestAdventureState? questAdventure = c.QuestAdventure;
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			return ((object)characterRecord == null) ? Array.Empty<SpecialDungeonQuestProgress>() : _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == BlackPurgatoryRun.RunState.Succeeded);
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
			QuestAdventureState? questAdventure = c.QuestAdventure;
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
						if ((!run.Profile.Ordinary && !run.Profile.Graph && run.Grave == null) || run.Profile.CinematicScene != 0 || run.Arbitrator != null || run.AsrahanPre != null || run.AsrahanLibrary != null || run.AsrahanScriptorium != null || run.Grief != null || run.Dazzlement != null || run.Inflorescence != null || run.Tournament != null || run.DeferredLayerMove || run.VisitingWarpRoom.HasValue)
						{
							return new GmQuickRoomResult(Success: false, "当前副本使用专属阶段或剧情流程，请按正常方式继续。");
						}
						QuestAdventureRoom questAdventureRoom = run.Profile.Rooms[run.Room];
						byte[] cell = questAdventureRoom.Map.Prefix;
						if ((questAdventureRoom.Layers.Length != 0 && run.Layer < questAdventureRoom.Layers.Length - 1) || (questAdventureRoom.ReturnToBase && !run.ReturnedScenes.Contains(run.Room)) || (object)questAdventureRoom.SceneVisit != null || (object)questAdventureRoom.ExternalSceneExit != null)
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
								bool flag = Meister != null;
								if (flag)
								{
									flag = await Meister.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.Oculus != null)
							{
								bool flag = Oculus != null;
								if (flag)
								{
									flag = await Oculus.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.BlackPurgatory != null)
							{
								bool flag = BlackPurgatory != null;
								if (flag)
								{
									flag = await BlackPurgatory.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.Tayberrs != null)
							{
								bool flag = Tayberrs != null;
								if (flag)
								{
									flag = await Tayberrs.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.Storm != null)
							{
								bool flag = Storm != null;
								if (flag)
								{
									flag = await Storm.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.Assault != null)
							{
								bool flag = Assault != null;
								if (flag)
								{
									flag = await Assault.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.Watcher != null)
							{
								bool flag = Watcher != null;
								if (flag)
								{
									flag = await Watcher.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.RubyCurse != null)
							{
								bool flag = RubyCurse != null;
								if (flag)
								{
									flag = await RubyCurse.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.SpiritHeaven != null)
							{
								bool flag = SpiritHeaven != null;
								if (flag)
								{
									flag = await SpiritHeaven.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.Grave != null)
							{
								bool flag = Grave != null;
								if (flag)
								{
									flag = await Grave.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.TotalWar != null)
							{
								bool flag = TotalWar != null;
								if (flag)
								{
									flag = await TotalWar.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.Raid != null)
							{
								bool flag = Raids != null;
								if (flag)
								{
									flag = await Raids.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
							}
							else if (run.Seon != null)
							{
								Cn115SeonPreparation cn115SeonPreparation = Seon.FirstOrDefault((Cn115SeonPreparation f) => f.Owns(c));
								bool flag = cn115SeonPreparation != null;
								if (flag)
								{
									flag = await cn115SeonPreparation.GmMoveRoomAsync(c, move, delivery.Token);
								}
								flag2 = flag;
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
						catch (Exception ex2) when ((ex2 is IOException || ex2 is OperationCanceledException || ex2 is ObjectDisposedException) ? true : false)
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
			return ((object)characterRecord == null) ? Array.Empty<SpecialDungeonQuestProgress>() : _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, cleared, dungeonCleared: true);
		}).ToArray();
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			return ((object)characterRecord == null) ? Array.Empty<SpecialDungeonQuestProgress>() : _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == OculusRun.RunState.Succeeded);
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
			QuestAdventureState? questAdventure = c.QuestAdventure;
			if (questAdventure != null && !questAdventure.Profile.DisableExperience)
			{
				await _progression.SendExperienceAsync(c, player, ct);
			}
			_runtime?.RefreshCollections(player);
			await _progression.SendProgressAsync(c, player, ct);
		}
	}

	private QuestAdventureProfile? RemapActors(GameConnectionState c, QuestAdventureProfile profile, long id)
	{
		if (!profile.UsesGraph || profile.IsTrainingRoom)
		{
			return profile;
		}
		int num = profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		int num2 = Math.Max(c.NextOrdinaryMonster, checked((int)id + 1));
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
					value = (battle.Deaths[(i, j)] = new HashSet<ushort>());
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
			ArbitratorRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 3) <= 1u;
			state.Clear = clear;
			ArbitratorRun.Member member = run.Members.Single((ArbitratorRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterArbitratorAsync(ArbitratorBattle.Participant p, ArbitratorRun.Reward reward, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Arbitrator owner");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await Send(p.Connection, 0, 1766, ArbitratorCn115.PreparedDrop(reward.Rarity, reward.PreviewReserved), ct);
		await SendArbitratorRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendArbitratorRoomAsync(ArbitratorBattle.Participant p, bool full, CancellationToken ct)
	{
		await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.ArbitratorPlacement);
		p.RoomSent = true;
		p.LoadingRequested = false;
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
	}

	internal async Task ReturnArbitratorAsync(ArbitratorBattle.Participant p, ArbitratorRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure == p.State && c.Session.AccountId == p.Account && c.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord player = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Arbitrator return owner");
			byte? exitOption = p.ExitOption;
			if (exitOption.HasValue)
			{
				byte valueOrDefault = exitOption.GetValueOrDefault();
				await NavigateTayberrsAsync(c, valueOrDefault, ct);
			}
			c.QuestTownId = town.Town;
			c.QuestTownArea = town.Area;
			c.QuestTownX = town.X;
			c.QuestTownY = town.Y;
			await Cn115TownQuestRefresh.SendAsync(c, p.Character, player.TownState, _options, ct);
			await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
					value = (battle.Deaths[(i, j)] = new HashSet<ushort>());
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
			AsrahanLibraryRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 3) <= 1u;
			state.Clear = clear;
			AsrahanLibraryRun.Member member = run.Members.Single((AsrahanLibraryRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterAsrahanLibraryAsync(AsrahanLibraryBattle.Participant p, AsrahanLibraryRun.Reward reward, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing AsrahanLibrary owner");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await Send(p.Connection, 0, 1766, ArbitratorCn115.PreparedDrop(reward.Rarity, reward.PreviewReserved), ct);
		await SendAsrahanLibraryRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendAsrahanLibraryRoomAsync(AsrahanLibraryBattle.Participant p, bool full, CancellationToken ct)
	{
		await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.AsrahanLibraryPlacement);
		p.RoomSent = true;
		p.LoadingRequested = false;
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
	}

	internal async Task ReturnAsrahanLibraryAsync(AsrahanLibraryBattle.Participant p, AsrahanLibraryRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure == p.State && c.Session.AccountId == p.Account && c.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord player = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing AsrahanLibrary return owner");
			byte? exitOption = p.ExitOption;
			if (exitOption.HasValue)
			{
				byte valueOrDefault = exitOption.GetValueOrDefault();
				await NavigateTayberrsAsync(c, valueOrDefault, ct);
			}
			c.QuestTownId = town.Town;
			c.QuestTownArea = town.Area;
			c.QuestTownX = town.X;
			c.QuestTownY = town.Y;
			await Cn115TownQuestRefresh.SendAsync(c, p.Character, player.TownState, _options, ct);
			await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
					value = (battle.Deaths[(i, j)] = new HashSet<ushort>());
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
			AsrahanPreRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 6) <= 1u;
			state.Clear = clear;
			AsrahanPreRun.Member member = run.Members.Single((AsrahanPreRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterAsrahanPreAsync(AsrahanPreBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing AsrahanPre owner");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await SendAsrahanPreRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendAsrahanPreRoomAsync(AsrahanPreBattle.Participant p, bool full, CancellationToken ct)
	{
		await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.AsrahanPrePlacement);
		p.RoomSent = true;
		p.LoadingRequested = false;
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
		if (c.QuestAdventure == p.State && c.Session.AccountId == p.Account && c.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord characterRecord = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing AsrahanPre return owner");
			c.QuestTownId = town.Town;
			c.QuestTownArea = town.Area;
			c.QuestTownX = town.X;
			c.QuestTownY = town.Y;
			await Cn115TownQuestRefresh.SendAsync(c, p.Character, characterRecord.TownState, _options, ct);
			await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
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
		await EnterDungeonGateAsync(b.Connection, player, ct);
		byte[] array = Convert.FromHexString(b.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(b.Connection, 0, 27, array, ct);
		await Send(b.Connection, 0, 28, Convert.FromHexString(b.State.Profile.InfoHex), ct);
		await SendAsrahanScriptoriumRoomAsync(b, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)player.Id));
		await Send(b.Connection, 0, 3, array2, ct);
		b.EntrySent = true;
	}

	internal async Task SendAsrahanScriptoriumRoomAsync(AsrahanScriptoriumBattle b, CancellationToken ct)
	{
		await InstallRoom(b.Connection, b.State, ct, 0, null, forceFull: true, b.Placement);
		b.RoomSent = true;
		b.LoadingRequested = false;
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
	}

	internal async Task ReturnAsrahanScriptoriumAsync(AsrahanScriptoriumBattle b, AsrahanScriptoriumRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = b.Connection;
		if (c.QuestAdventure == b.State && c.Session.SelectedCharacterId == b.Owner.Character && c.Session.AccountId == b.Owner.Account)
		{
			CharacterRecord player = _characters.Find(b.Owner.Account, b.Owner.Character) ?? throw new InvalidDataException("Missing Scriptorium return owner");
			if (!_characters.SaveLocation(b.Owner.Account, b.Owner.Character, new CharacterLocation(town.Town, town.Area, town.X, town.Y, player.TownState)))
			{
				throw new InvalidDataException("Scriptorium return location conflict");
			}
			byte? exitOption = b.ExitOption;
			if (exitOption.HasValue)
			{
				byte valueOrDefault = exitOption.GetValueOrDefault();
				await NavigateTayberrsAsync(c, valueOrDefault, ct);
			}
			c.QuestTownId = town.Town;
			c.QuestTownArea = town.Area;
			c.QuestTownX = town.X;
			c.QuestTownY = town.Y;
			await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
			await Send(c, 0, 36, AdventureStatus(b.State, b.State.CurrentRoom), ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
			c.PreviousQuestSettlement = b.State.Profile;
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
					value = (battle.Deaths[(i, j)] = new HashSet<ushort>());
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
			AssaultRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 3) <= 1u;
			state.Clear = clear;
			AssaultRun.Member member = run.Members.Single((AssaultRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterAssaultAsync(AssaultBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Assault owner");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await SendAssaultRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendAssaultRoomAsync(AssaultBattle.Participant p, bool full, CancellationToken ct)
	{
		await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.AssaultPlacement);
		p.RoomSent = true;
		p.LoadingRequested = false;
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
	}

	internal async Task ReturnAssaultAsync(AssaultBattle.Participant p, AssaultRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure == p.State && c.Session.AccountId == p.Account && c.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord player = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Assault return owner");
			byte? exitOption = p.ExitOption;
			if (exitOption.HasValue)
			{
				byte valueOrDefault = exitOption.GetValueOrDefault();
				await NavigateTayberrsAsync(c, valueOrDefault, ct);
			}
			c.QuestTownId = town.Town;
			c.QuestTownArea = town.Area;
			c.QuestTownX = town.X;
			c.QuestTownY = town.Y;
			await Cn115TownQuestRefresh.SendAsync(c, p.Character, player.TownState, _options, ct);
			await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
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
			bool flag2 = ((state == BlackPurgatoryRun.RunState.Fighting || (uint)(state - 4) <= 1u) ? true : false);
			flag = !flag2;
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
		int num = Math.Max(checked((int)run.Members.Max((BlackPurgatoryRun.Member m) => m.Character) + 1), party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster));
		if (num > 65535 - source.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length) + 1)
		{
			throw new InvalidDataException("BlackPurgatory actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile profile = RemapActors(connection, source, run.Members.Max((BlackPurgatoryRun.Member m) => m.Character)) ?? throw new InvalidDataException("Cannot reserve BlackPurgatory actors");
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
				value = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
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
			BlackPurgatoryRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 4) <= 2u;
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
		}
	}

	internal async Task ReturnBlackPurgatoryAsync(BlackPurgatoryBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		if (p.Connection.QuestAdventure == p.State && p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing BlackPurgatory return owner");
			await Send(p.Connection, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
			if (acknowledge)
			{
				await Send(p.Connection, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			}
			PvfSeonDungeon.Area area = p.State.BlackPurgatory.Preparation.WaitingArea(p.State.Profile.Id);
			p.Connection.QuestTownId = (uint)area.Town;
			p.Connection.QuestTownArea = (uint)area.Index;
			checked
			{
				p.Connection.QuestTownX = (ushort)area.X;
				p.Connection.QuestTownY = (ushort)area.Y;
				await Cn115TownQuestRefresh.SendAsync(p.Connection, p.Character, character.TownState, _options, ct);
				await Cn115TownQuestRefresh.RestoreUserStateAsync(p.Connection, p.Character, ct);
				p.Connection.QuestAdventure = null;
				p.Connection.QuestDungeonMenu = false;
				p.Connection.QuestObservedCinematics.Clear();
			}
		}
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
		await EnterDungeonGateAsync(c, character, ct);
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
			await Send(c, 1, op, (op != 2293) ? new byte[16]
			{
				1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
				0, 0, 0, 0, 0, 0
			} : new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 }, ct);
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
		run.ClearGold = 0u;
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
			bool flag2 = ((state == CastleRun.RunState.Fighting || (uint)(state - 3) <= 1u) ? true : false);
			flag = !flag2;
		}
		if (flag || party.Members.Length == 0 || party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Castle requires its owned roster");
		}
		GameConnectionState connection = party.Members.First().Connection;
		int num = Math.Max(checked((int)run.Members.Max((CastleRun.Member m) => m.Character) + 1), party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster));
		if (num > 65535 - source.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length) + 1)
		{
			throw new InvalidDataException("Castle actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile profile = RemapActors(connection, source, run.Members.Max((CastleRun.Member m) => m.Character)) ?? throw new InvalidDataException("Cannot reserve castle actors");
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
				value = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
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
			CastleRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 3) <= 2u;
			state.Clear = clear;
			CastleRun.Member member = run.Members.Single((CastleRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead && run.State != CastleRun.RunState.Result, member.X, member.Y));
		}
	}

	internal async Task EnterCastleAsync(CastleBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing castle character");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await SendCastleRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendCastleRoomAsync(CastleBattle.Participant p, bool full, CancellationToken ct)
	{
		await InstallRoom(p.Connection, p.State, ct, 0, null, full, p.State.CastlePlacement);
		p.RoomSent = true;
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
		}
	}

	internal async Task ReturnCastleAsync(CastleBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		if (p.Connection.QuestAdventure == p.State && p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing castle return owner");
			await Send(p.Connection, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
			if (acknowledge)
			{
				await Send(p.Connection, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			}
			await Cn115TownQuestRefresh.SendAsync(p.Connection, p.Character, character.TownState, _options, ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(p.Connection, p.Character, ct);
			p.Connection.QuestAdventure = null;
			p.Connection.QuestDungeonMenu = false;
			p.Connection.QuestObservedCinematics.Clear();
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

	internal Task AcknowledgeCastleCardAsync(GameConnectionState c, ushort opcode, CancellationToken ct)
	{
		ushort op = opcode;
		return Send(c, 1, op, Convert.FromHexString(opcode switch
		{
			69 => _options.SettlementReadyHex,
			70 => _options.SettlementLayoutHex,
			71 => _options.SettlementFreeSelectionHex,
			_ => throw new InvalidDataException("Unsupported castle card acknowledgement"),
		}), ct);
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
		_runtime = (Cn115QuestRuntime?)obj;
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
		if (((supportedTownMaximumLevel < 9 || supportedTownMaximumLevel > 115) ? true : false) || options.QuestNpcInteractionDistance <= 0 || options.QuestNpcInteractionDistance > 450)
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
		int i = 0;
		QuestAdventureProfile[] array6 = new QuestAdventureProfile[array4.Length + array5.Length];
		ReadOnlySpan<QuestAdventureProfile> readOnlySpan = new ReadOnlySpan<QuestAdventureProfile>(array4);
		readOnlySpan.CopyTo(new Span<QuestAdventureProfile>(array6).Slice(i, readOnlySpan.Length));
		i += readOnlySpan.Length;
		ReadOnlySpan<QuestAdventureProfile> readOnlySpan2 = new ReadOnlySpan<QuestAdventureProfile>(array5);
		readOnlySpan2.CopyTo(new Span<QuestAdventureProfile>(array6).Slice(i, readOnlySpan2.Length));
		i += readOnlySpan2.Length;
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
						return ((doors < 0 || doors > 15) ? true : false) || Convert.FromHexString(r.StatusHex).Length != 16;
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
			throw new InvalidDataException("Invalid ordinary candidate profile");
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
		foreach (QuestAdventureProfile questAdventureProfile in array6)
		{
			if (progression.Chain?.DungeonMap(questAdventureProfile.Quest, questAdventureProfile.Id) != questAdventureProfile.Rooms.LastOrDefault()?.Map.MapId)
			{
				throw new InvalidDataException("Captured dungeon objective disagrees with PVF");
			}
			if (questAdventureProfile.Rooms.Length != 5 || questAdventureProfile.Experience == 0 || Convert.FromHexString(questAdventureProfile.InfoHex).Length != 64 || Convert.FromHexString(questAdventureProfile.SelectionHex).Length != 56 || Convert.FromHexString(questAdventureProfile.RequestHex).Length != 32 || Convert.FromHexString(questAdventureProfile.ResultHex).Length != 40 || Convert.FromHexString(questAdventureProfile.RewardsHex).Length != 373 || new string[3] { questAdventureProfile.LoadingAckHex, questAdventureProfile.LoadingResultHex, questAdventureProfile.ClearHex }.Any((string s) => Convert.FromHexString(s).Length != 16))
			{
				throw new InvalidDataException("Invalid adventure profile boundaries");
			}
			for (int num = 0; num < questAdventureProfile.Rooms.Length; num++)
			{
				QuestAdventureRoom questAdventureRoom = questAdventureProfile.Rooms[num];
				StartMapCn115.Body map = questAdventureRoom.Map;
				HashSet<ushort> ids = map.Records.Select((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).ToHashSet();
				if (ids.Count != map.Records.Length || questAdventureRoom.NonBlockingEntities.Any((ushort id) => !ids.Contains(id)) || Convert.FromHexString(questAdventureRoom.StatusHex).Length != 16)
				{
					throw new InvalidDataException("Invalid adventure room entities");
				}
				if (num > 0 && Math.Abs(map.Prefix[0] - questAdventureProfile.Rooms[num - 1].Map.Prefix[0]) + Math.Abs(map.Prefix[1] - questAdventureProfile.Rooms[num - 1].Map.Prefix[1]) != 1)
				{
					throw new InvalidDataException("Nonadjacent captured route");
				}
			}
		}
		array6 = array3;
		i = 0;
		while (i < array6.Length)
		{
			QuestAdventureProfile questAdventureProfile2 = array6[i];
			if (!questAdventureProfile2.Ordinary && questAdventureProfile2.Graph && questAdventureProfile2.Rooms.Length != 0 && questAdventureProfile2.Experience == 0)
			{
				Cn115DungeonEntry? cn115DungeonEntry = Cn115DungeonEntry.Parse(Convert.FromHexString(questAdventureProfile2.RequestHex));
				Cn115DungeonEntry cn115DungeonEntry2 = new Cn115DungeonEntry(questAdventureProfile2.Id, questAdventureProfile2.Quest, questAdventureProfile2.Difficulty, 0);
				if (cn115DungeonEntry.HasValue && !(cn115DungeonEntry.GetValueOrDefault() != cn115DungeonEntry2) && questAdventureProfile2.EntryDifficulties.Contains(questAdventureProfile2.Difficulty))
				{
					PvfQuestChain? chain2 = progression.Chain;
					if (chain2 != null && chain2.MatchesAdventure(questAdventureProfile2.Quest, questAdventureProfile2.Id, (questAdventureProfile2.ObjectiveMap == 0) ? questAdventureProfile2.Rooms.Last().Map.MapId : questAdventureProfile2.ObjectiveMap, questAdventureProfile2.CinematicScene, questAdventureProfile2.HuntMonster) && Convert.FromHexString(questAdventureProfile2.InfoHex).Length == 64 && Convert.FromHexString(questAdventureProfile2.ResultHex).Length == 40 && Convert.FromHexString(questAdventureProfile2.RewardsHex).Length == 373)
					{
						(byte, byte)[] array8 = questAdventureProfile2.Rooms.Select((QuestAdventureRoom r) => (r.Map.Prefix[0], r.Map.Prefix[1])).ToArray();
						if (array8.Distinct().Count() != array8.Length || questAdventureProfile2.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom r) =>
						{
							int doors = r.Doors;
							bool flag = ((doors < 0 || doors > 15) ? true : false);
							return flag || Convert.FromHexString(r.StatusHex).Length != 16 || r.NonBlockingEntities.Any((ushort id) => !r.Map.Records.Any((byte[] record) => BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6)) == id)) || r.ClearSignalEntities.Distinct().Count() != r.ClearSignalEntities.Length || r.ClearSignalEntities.Any((ushort id) => !r.NonBlockingEntities.Contains(id) || !r.Map.Records.Any((byte[] record) => BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6)) == id));
						}) || (from r in questAdventureProfile2.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records)
							select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).Distinct().Count() != questAdventureProfile2.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length))
						{
							throw new InvalidDataException("Invalid generated quest room graph");
						}
						ValidateLayers(questAdventureProfile2);
						i++;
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

	private async Task EnterDungeonGateAsync(GameConnectionState c, CharacterRecord character, CancellationToken ct, string? noticeHex = null)
	{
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
	}

	private async Task Send(GameConnectionState c, byte category, ushort op, byte[] plain, CancellationToken ct, bool compressed = false)
	{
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
		bool flag = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? true : false);
		int num2 = (flag ? 16 : 8);
		byte[] array = new byte[(plain.Length + num2 - 1) / num2 * num2];
		plain.CopyTo(array, 0);
		await c.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, array, encrypt: true), compressed), $"CN115 dungeon {category}/{op}", ct);
	}

	private static byte[] OrdinaryNavigation(byte option)
	{
		return Convert.FromHexString(option switch
		{
			0 => "010100047687c3380000000000000000",
			1 => "010101cc298ee2340000000000000000",
			2 => "010102c52024763f0000000000000000",
			_ => throw new ArgumentOutOfRangeException("option"),
		});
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

	private async Task TryClear(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		if (run.AsrahanScriptorium != null || run.AsrahanLibrary != null || run.AsrahanPre != null || run.Legion != null || run.Raid != null || run.TotalWar != null || run.Meister != null || run.Castle != null || run.Seon != null || run.Oculus != null || run.BlackPurgatory != null || run.Tayberrs != null || run.Arbitrator != null || run.Storm != null || run.Assault != null || run.RubyCurse != null || run.Watcher != null || run.SpiritHeaven != null || run.Grief != null || run.Dazzlement != null || run.Grave != null || run.Inflorescence != null || run.Profile.IsTrainingRoom)
		{
			return;
		}
		if (run.Tournament != null)
		{
			await ClearTournament(c, run, ct);
			return;
		}
		await CountClearedRoom(c, run, ct);
		if ((run.Profile.CinematicScene > 0 && run.Profile.CinematicAutoExit) || run.Clear || run.Room != run.Profile.Rooms.Length - 1 || (run.Profile.IsOdyssey ? (!Cn115Odyssey.ClearReady(run)) : (!RoomClear(run))))
		{
			return;
		}
		QuestAdventureRoom questAdventureRoom = run.Profile.Rooms[run.Room];
		QuestAdventureRoom room = run.CurrentRoom;
		QuestSceneVisit visit = questAdventureRoom.SceneVisit;
		if (((object)visit != null && (!run.ReturnedWarps.Contains(run.Room) || room.Map.Records.Any((byte[] r) => visit.ReturnDeaths.Contains(BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))) && !run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))) || room.Map.MapId != ((run.Profile.ClearMap == 0) ? questAdventureRoom.Map.MapId : run.Profile.ClearMap) || (questAdventureRoom.ReturnToBase && !run.ReturnedScenes.Contains(run.Room)))
		{
			return;
		}
		bool flag = room.Map.Records.Any((byte[] r) => !room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))));
		if (((object)run.Profile.TerminalScene == null || run.TerminalSceneReached) && (flag || run.TerminalSceneReached || (room.ClearSignalEntities.Length != 0 && !room.ClearSignalEntities.Any((ushort id) => !run.Dead.Contains(id)))))
		{
			run.Clear = true;
			SaveWeiyang(c, run);
			if (run.Profile.IsWeiyang)
			{
				await Send(c, 0, 35, WeiyangRewards(run), ct, compressed: true);
			}
			if ((object)run.Abyss != null)
			{
				byte[] array = new byte[69];
				array[68] = 1;
				await Send(c, 0, 2830, array, ct);
			}
			await Send(c, 0, 31, Convert.FromHexString(run.Profile.ClearHex), ct);
		}
	}

	private async Task InstallRoom(GameConnectionState c, QuestAdventureState run, CancellationToken ct, byte layered = 0, short[]? position = null, bool forceFull = false, byte[]? nativePlacement = null, IReadOnlyList<GameConnectionState>? observers = null, bool sendStatus = true)
	{
		run.PendingWarpMove = null;
		run.Loaded = false;
		run.RoomGeneration++;
		if (!run.Profile.UsesGraph)
		{
			run.Dead.Clear();
		}
		c.QuestObservedCinematics.Clear();
		QuestAdventureRoom room = run.CurrentRoom;
		StartMapCn115.Body map = WatcherMap(run, room.Map);
		if (run.AsrahanScriptorium != null || run.AsrahanLibrary != null || run.AsrahanPre != null || run.Legion != null || run.Raid != null || run.TotalWar != null || run.Meister != null || run.Castle != null || run.Seon != null || run.Oculus != null || run.BlackPurgatory != null || run.Tayberrs != null || run.Arbitrator != null || run.Storm != null || run.Assault != null)
		{
			map = map with
			{
				PartySlot = run.PartySeat
			};
		}
		map.Prefix[2] = layered;
		if (nativePlacement != null && nativePlacement.Length > 0)
		{
			MoveMapCn115.WritePlacement(map.Prefix, nativePlacement);
		}
		else if (position != null && position.Length == 2)
		{
			BinaryPrimitives.WriteInt16LittleEndian(map.Prefix.AsSpan(19), position[0]);
			BinaryPrimitives.WriteInt16LittleEndian(map.Prefix.AsSpan(21), position[1]);
		}
		bool revisit = run.Profile.Graph && !run.Visited.Add((run.Room, run.Layer)) && !forceFull;
		if (run.Profile.UsesGraph)
		{
			if (nativePlacement == null || nativePlacement.Length <= 0)
			{
				byte? entryDirection = run.EntryDirection;
				if (entryDirection.HasValue)
				{
					byte valueOrDefault = entryDirection.GetValueOrDefault();
					map.Prefix[17] = valueOrDefault;
					map.Prefix[18] = 5;
				}
			}
			map = map with
			{
				Records = map.Records.Where((byte[] r) => !run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))).ToArray()
			};
		}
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
			foreach (GameConnectionState observer in observers)
			{
				await Send(observer, 0, 29, mapBody, ct, !revisit && room.Compressed);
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
	}

	public async Task<bool> HandleAsync(GameConnectionState c, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		PvfQuestObjectives.Run valueOrDefault3 = default;
		long account;
		long id;
		byte[] keys;
		CharacterRecord character;
		QuestAdventureState run;
		bool valleyEntry;
		ushort num;
		bool flag;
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
							run = c.QuestAdventure;
							flag = run?.Profile.IsTrainingRoom ?? false;
							if (flag)
							{
								bool flag2;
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
									flag2 = true;
									break;
								default:
									flag2 = false;
									break;
								}
								flag = flag2;
							}
							if (flag)
							{
								return true;
							}
							if ((run?.Profile.IsBoostUpTraining ?? false) && op == 33)
							{
								return true;
							}
							flag = run?.Profile.IsBoostUpTraining ?? false;
							if (flag)
							{
								num = op;
								bool flag2 = ((num == 2293 || num == 2420) ? true : false);
								flag = flag2;
							}
							if (flag)
							{
								return await AcknowledgeBoostUpCallbackAsync(c, run, op, frame, ct);
							}
							DiscardStaleAuthoredWarp(c, run);
							if (op == 15 && Storm != null)
							{
								await Storm.RefreshEntranceAsync(c, frame, ct);
							}
							flag = AsrahanPre != null;
							if (flag)
							{
								flag = await AsrahanPre.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							valleyEntry = op == 16 && c.QuestDungeonMenu && run == null;
							flag = Origin != null;
							if (flag)
							{
								flag = await Origin.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = Grave != null;
							if (flag)
							{
								flag = await Grave.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return await Valley("Grave");
							}
							flag = Dazzlement != null;
							if (flag)
							{
								flag = await Dazzlement.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return await Valley("Dazzlement");
							}
							flag = Grief != null;
							if (flag)
							{
								flag = await Grief.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return await Valley("Grief");
							}
							flag = SpiritHeaven != null;
							if (flag)
							{
								flag = await SpiritHeaven.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return await Valley("SpiritHeaven");
							}
							flag = Arbitrator != null;
							if (flag)
							{
								flag = await Arbitrator.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return await Valley("Arbitrator");
							}
							flag = AsrahanLibrary != null;
							if (flag)
							{
								flag = await AsrahanLibrary.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = AsrahanScriptorium != null;
							if (flag)
							{
								flag = await AsrahanScriptorium.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = Inflorescence != null;
							if (flag)
							{
								flag = await Inflorescence.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = Watcher != null;
							if (flag)
							{
								flag = await Watcher.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return await Valley("Watcher");
							}
							flag = RubyCurse != null;
							if (flag)
							{
								flag = await RubyCurse.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = Assault != null;
							if (flag)
							{
								flag = await Assault.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = Storm != null;
							if (flag)
							{
								flag = await Storm.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return await Valley("Storm");
							}
							flag = Tayberrs != null;
							if (flag)
							{
								flag = await Tayberrs.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = Raids != null;
							if (flag)
							{
								flag = await Raids.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = TotalWar != null;
							if (flag)
							{
								flag = await TotalWar.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = BlackPurgatory != null;
							if (flag)
							{
								flag = await BlackPurgatory.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = Oculus != null;
							if (flag)
							{
								flag = await Oculus.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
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
							flag = Castle != null;
							if (flag)
							{
								flag = await Castle.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = Meister != null;
							if (flag)
							{
								flag = await Meister.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							flag = Legions != null;
							if (flag)
							{
								flag = await Legions.HandleBattleRequestAsync(c, op, frame, ct);
							}
							if (flag)
							{
								return true;
							}
							if (run == null && !c.QuestDungeonMenu)
							{
								(long, uint)? pendingTownTeleport = c.PendingTownTeleport;
								if (pendingTownTeleport.HasValue && pendingTownTeleport.GetValueOrDefault().Item1 == id)
								{
									goto IL_18b8;
								}
							}
							c.PendingTownTeleport = null;
							goto IL_18b8;
						}
					}
				}
			}
		}
		return false;
		IL_18b8:
		(long Character, uint Cosmetic)? teleport = ((op == 36) ? c.PendingTownTeleport : (((long, uint)?)null));
		if (op == 36)
		{
			c.PendingTownTeleport = null;
		}
		flag = (run?.Life)?.Dead ?? false;
		if (flag)
		{
			num = op;
			bool flag2 = ((num == 43 || num == 45) ? true : false);
			flag = flag2;
		}
		if (flag)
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
		flag = run?.Tournament != null;
		if (flag)
		{
			flag = await HandleTournament(c, character, run, op, frame, ct);
		}
		if (flag)
		{
			return true;
		}
		if (op == 2062 && (run?.Profile.IsOdyssey ?? false))
		{
			return await CrossOdysseyAsync(c, character, run, frame, ct);
		}
		num = op;
		if ((uint)(num - 449) <= 1u)
		{
			return true;
		}
		checked
		{
			PvfQuestObjectives.Run? run2;
			Cn115DungeonEntry? selection;
			Cn115Wisdom.Prepared wisdomEntry;
			QuestAdventureProfile profile2;
			(ushort Id, uint Remaining)[] weiyangQuestsBefore;
			byte[] array16;
			PvfQuestObjectives.Run? run3;
			Cn115TownAreaRequest request4;
			PvfQuestObjectives.Run? run5;
			object obj;
			DungeonQuestProgress[] quests;
			CharacterRecord saved;
			uint areaId;
			byte[] array21;
			Cn115Creatures creatures;
			IReadOnlyList<QuestRecord> readOnlyList2;
			byte[] pendingObjectiveRequest;
			Cn115SpecEvents specEvents;
			Cn115PassEvents passes;
			byte[] users;
			byte[] array22;
			switch (op)
			{
			case 1783:
				return await HandleWeiyang(c, character, frame, ct);
			case 1418:
				return await ReturnPreviousVillage(c, character, frame, ct);
			case 2262:
				if (frame.Length == 13 && run == null && !c.QuestDungeonMenu && c.QuestTownId.HasValue && (!c.SceneEntrySent || c.TutorialReturnSent))
				{
					c.PendingTownTeleport = (id, _teleportSkin);
					await Send(c, 0, 365, TownTeleportCn115.Depart((ushort)id, _teleportSkin), ct);
					await Send(c, 1, 2262, TownTeleportCn115.Accepted(), ct);
					_log.Write(ProtocolLogLevel.Info, "TOWN", $"Started teleport departure character={id} town={c.QuestTownId} area={c.QuestTownArea}; awaiting C36", c.ConnectionId);
				}
				return true;
			default:
				{
					run2 = ((run == null) ? ((PvfQuestObjectives.Run?)null) : new PvfQuestObjectives.Run?(new PvfQuestObjectives.Run((int)run.Profile.Id, run.Profile.Difficulty, (int)run.CurrentRoom.Map.MapId)));
					if (op == 1417 && frame.Length == 29)
					{
						byte[] array = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
						int num2 = BinaryPrimitives.ReadInt32LittleEndian(array);
						if (num2 > 0 && ((ReadOnlySpan<byte>)array.AsSpan(4)).IndexOfAnyExcept((byte)0) < 0 && ((run != null && run.Loaded) || (run == null && c.QuestTownId.HasValue)) && c.QuestObservedCinematics.Count < 64)
						{
							c.QuestObservedCinematics.Add(num2);
						}
						return true;
					}
					num = op;
					flag = ((num == 36 || num == 42) ? true : false);
					if (flag && run == null && c.TutorialSettlementSent && !c.TutorialReturnSent)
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
								goto IL_21c3;
							}
						}
						if (run == null && (object)c.ReturnedQuestCinematic != null)
						{
							goto IL_21c3;
						}
					}
					if (op == 72 && frame.Length == 29 && run != null && run.Loaded && run.Clear && !run.Settled)
					{
						QuestAdventureProfile profile = run.Profile;
						if ((object)profile != null && profile.IsOdyssey && character.IsOdyssey && Odyssey != null && Settlement != null && Cn115Odyssey.ClearReady(run))
						{
							byte[] array2 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
							if (array2[0] == 1 && array2[1] == 2 && array2[2] == 1 && ((ReadOnlySpan<byte>)array2.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
							{
								QuestAdventureState questAdventureState = run;
								if (questAdventureState.PendingOdysseyExitRequest == null)
								{
									questAdventureState.PendingOdysseyExitRequest = frame.ToArray();
								}
							}
							return true;
						}
					}
					unchecked
					{
						if (op == 72 && frame.Length == 29 && ((run != null && run.Settled) || (object)c.PreviousQuestSettlement != null))
						{
							byte[] request = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
							if (request[0] != 1 || request[2] != 1 || ((ReadOnlySpan<byte>)request.AsSpan(3)).IndexOfAnyExcept((byte)0) >= 0)
							{
								return true;
							}
							if (request[1] == 3 && _options.SettlementNoticeHex.Length != 0)
							{
								await Send(c, 1, 72, Convert.FromHexString(_options.SettlementNoticeHex), ct);
								return true;
							}
							byte b = request[1];
							flag = (uint)(b - 1) <= 1u;
							if ((flag || (request[1] == 0 && (run?.Profile.Ordinary ?? false))) && (request[1] == 2 || (run?.Profile.Ordinary ?? false) || _options.SettlementNextHex.Length != 0) && run != null && run.Settled)
							{
								SaveWeiyang(c, run, closed: true);
								IReadOnlyList<uint> completed = _characters.CompletedQuests(account, id);
								IReadOnlyList<QuestRecord> active = _characters.ActiveQuests(account, id);
								QuestAdventureProfile[] array3 = Profiles.Where((QuestAdventureProfile p) =>
								{
									if (request[1] == 1 && active.Any((QuestRecord q) => q.Id == p.Quest && q.Remaining != 0))
									{
										PvfQuestChain? chain2 = _progression.Chain;
										if (chain2 != null && chain2.Follows(p.Quest, run.Profile.Quest, completed))
										{
											return _progression.Chain.CanAccept(character, p.Quest, completed, active);
										}
									}
									return false;
								}).Take(2).ToArray();
								QuestAdventureProfile next = ((array3.Length == 1) ? array3[0] : null);
								c.PreviousQuestSettlement = run.Profile;
								c.PendingQuestContinuation = next;
								byte[] plain = Convert.FromHexString(((object)next == null) ? _options.SettlementExitHex : _options.SettlementNextHex);
								if (run.Profile.Ordinary)
								{
									plain = OrdinaryNavigation(request[1]);
								}
								await Send(c, 1, 72, plain, ct);
								RestoreTownPlacement(c, character);
								if (!run.Profile.Ordinary)
								{
									await Send(c, 0, 36, AdventureStatus(run, run.Profile.Rooms[^1]), ct);
								}
								await Cn115TownQuestRefresh.SendAsync(c, id, character.TownState, _options, ct);
								if (run.Profile.Ordinary)
								{
									await Send(c, 0, 36, AdventureStatus(run, run.Profile.Rooms[^1]), ct);
								}
								await Cn115TownQuestRefresh.RestoreUserStateAsync(c, id, ct);
								c.QuestAdventure = null;
								c.QuestDungeonMenu = false;
								c.QuestContinuationRetryRequested = false;
								c.QuestObservedCinematics.Clear();
								_log.Write(ProtocolLogLevel.Info, "QUEST", $"Settlement navigation option={request[1]}; successor={next?.Quest}; town notifications sent", c.ConnectionId);
								return true;
							}
							b = request[1];
							flag = (uint)(b - 1) <= 1u;
							if ((flag || (request[1] == 0 && (c.PreviousQuestSettlement?.Ordinary ?? false))) && run == null)
							{
								if (request[1] == 2)
								{
									c.PendingQuestContinuation = null;
									c.QuestDungeonMenu = false;
									c.QuestContinuationRetryRequested = false;
								}
								byte[] plain2 = Convert.FromHexString(((object)c.PendingQuestContinuation == null) ? _options.SettlementExitHex : _options.SettlementNextHex);
								if (c.PreviousQuestSettlement?.Ordinary ?? false)
								{
									plain2 = OrdinaryNavigation(request[1]);
								}
								await Send(c, 1, 72, plain2, ct);
								return true;
							}
						}
					}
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
						byte[] array4 = Convert.FromHexString(_options.TutorialAreaHex);
						users = Convert.FromHexString(_options.TutorialAreaUsersHex);
						BinaryPrimitives.WriteUInt16LittleEndian(array4, (ushort)id);
						BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(2), town);
						BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(6), areaId);
						BinaryPrimitives.WriteUInt16LittleEndian(array4.AsSpan(10), x);
						BinaryPrimitives.WriteUInt16LittleEndian(array4.AsSpan(12), y);
						array4[14] = character.TownState;
						BinaryPrimitives.WriteUInt32LittleEndian(users, town);
						BinaryPrimitives.WriteUInt32LittleEndian(users.AsSpan(4), areaId);
						BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(10), (ushort)id);
						array4.AsSpan(10, 5).CopyTo(users.AsSpan(12));
						c.QuestDungeonMenu = false;
						c.PendingQuestContinuation = null;
						c.PreviousQuestSettlement = null;
						c.QuestContinuationRetryRequested = false;
						c.QuestObservedCinematics.Clear();
						c.QuestTownId = town;
						c.QuestTownArea = areaId;
						c.QuestTownX = x;
						c.QuestTownY = y;
						await Send(c, 0, 23, array4, ct);
						await Send(c, 0, 24, users, ct);
						await Send(c, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
						await Cn115TownQuestRefresh.RestoreUserStateAsync(c, id, ct);
						await SendPartyMenuStateAsync(c, id, open: false, ct);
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
							await SendPartyMenuStateAsync(c, id, open: true, ct);
							return true;
						}
						if (Cn115DungeonEntry.IsMenuRequest(users, c.PreviousQuestSettlement?.Id))
						{
							c.QuestDungeonMenu = true;
							c.QuestContinuationRetryRequested = (object)c.PendingQuestContinuation != null && BinaryPrimitives.ReadUInt32LittleEndian(users) == c.PreviousQuestSettlement?.Id;
							await EnterDungeonGateAsync(c, character, ct);
							await Send(c, 0, 27, Convert.FromHexString(Profiles[0].SelectionHex), ct);
							await SendDungeonUserStateAsync(c, id, ct);
							await SendPartyMenuStateAsync(c, id, open: true, ct);
						}
						return true;
					}
					}
					if (op == 16 && frame.Length == 45 && run == null && c.QuestDungeonMenu)
					{
						byte[] request2 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
						selection = Cn115DungeonEntry.Parse(request2, allowLegacyHell: true, OrdinaryProfiles.Any((QuestAdventureProfile p) => p.IsTrainingRoom && p.Id == BinaryPrimitives.ReadUInt32LittleEndian(request2)));
						if (!selection.HasValue)
						{
							await RefuseEntryAsync(c, "Unsupported C16 entry shape", ct, 4);
							return true;
						}
						wisdomEntry = null;
						Cn115Wisdom wisdom = Wisdom;
						if (wisdom != null && selection.Value.Dungeon == wisdom.Catalog.Dungeon && selection.Value.Quest == 0)
						{
							try
							{
								if (Fatigue == null || _inventory == null || _ordinaryRewards == null)
								{
									throw new InvalidDataException("Wisdom services unavailable");
								}
								wisdomEntry = wisdom.Prepare(c, character, selection.Value.Difficulty, Fatigue, Random.Shared, Clock.GetUtcNow());
							}
							catch (InvalidDataException ex)
							{
								await RefuseEntryAsync(c, ex.Message, ct, 4);
								return true;
							}
						}
						profile2 = wisdomEntry?.Profile ?? Profiles.SingleOrDefault((QuestAdventureProfile p) => p.Id == selection.Value.Dungeon && p.Quest == selection.Value.Quest);
						if ((object)wisdomEntry == null && selection.Value.Mode == 1 && (selection.Value.Quest != 0 || LegacyHell == null || (object)c.PendingQuestContinuation != null))
						{
							return true;
						}
						if ((object)wisdomEntry == null && selection.Value.Quest == 0)
						{
							QuestAdventureProfile[] array5 = OrdinaryProfiles.Where((QuestAdventureProfile p) => p.Id == selection.Value.Dungeon).ToArray();
							if (selection.Value.Mode == 1)
							{
								array5 = LegacyHell.Available(array5);
							}
							profile2 = PvfMazeSelection.Choose(array5, Random.Shared);
							if (selection.Value.Mode == 0 && (object)profile2 == null)
							{
								profile2 = PvfMazeSelection.ImplicitQuest(Profiles, selection.Value.Dungeon, character.Level, (from q in _characters.ActiveQuests(account, id)
									where q.Remaining != 0
									select q.Id).ToHashSet());
							}
						}
						QuestAdventureProfile pendingQuestContinuation = c.PendingQuestContinuation;
						if ((object)pendingQuestContinuation != null)
						{
							if (selection.Value.Dungeon != pendingQuestContinuation.Id || selection.Value.Quest != pendingQuestContinuation.Quest)
							{
								QuestAdventureProfile previousQuestSettlement = c.PreviousQuestSettlement;
								if ((object)previousQuestSettlement == null || selection.Value.Dungeon != previousQuestSettlement.Id || (selection.Value.Quest != previousQuestSettlement.Quest && (selection.Value.Quest != 0 || !c.QuestContinuationRetryRequested)))
								{
									goto IL_433f;
								}
							}
							profile2 = pendingQuestContinuation;
						}
						goto IL_433f;
					}
					if (op == 37 && frame.Length == 29 && run != null && !run.Loaded)
					{
						if (((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false).AsSpan()).IndexOfAnyExcept((byte)0) >= 0)
						{
							return true;
						}
						run.Loaded = true;
						SaveWeiyang(c, run);
						await Send(c, 1, 37, Convert.FromHexString(run.Profile.LoadingAckHex), ct);
						PvfAbyssRewards.Prepared abyss = run.Abyss;
						if ((object)abyss != null)
						{
							await Send(c, 0, 2830, Convert.FromHexString(_options.AbyssPartyStateHex), ct);
							await Send(c, 0, 2831, Convert.FromHexString(_options.AbyssCounterStateHex), ct);
							await Send(c, 0, 2832, AbyssGradeCn115.Build(abyss.PrimerGrade, abyss.OathGrade), ct);
						}
						await Send(c, 0, 30, Convert.FromHexString(run.Profile.LoadingResultHex), ct);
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
								DungeonDropCn115.Drop[] array6 = (from k in death.Value
									where run.Drops[k].Room == run.Room && !run.PickedDrops.Contains(k)
									select run.Drops[k].Drop).ToArray();
								byte[] array7 = run.CurrentRoom.Map.Records.FirstOrDefault((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == death.Key);
								if (array6.Length != 0 && array7 != null)
								{
									await Send(c, 0, 38, WeiyangDeath(death.Key, array6, array7), ct, compressed: true);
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
								byte[] array8 = run.CurrentRoom.Map.Records.FirstOrDefault((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == death2.Key);
								if (array8 != null)
								{
									DungeonDropCn115.Drop[] array9 = (from k in death2.Value
										where run.Drops[k].Room == run.Room && run.DropLayers.GetValueOrDefault(k, -1) == run.Layer && !run.PickedDrops.Contains(k)
										select run.Drops[k].Drop).ToArray();
									if (array9.Length != 0)
									{
										await SendGroundDeath(c, run, death2.Key, array9, array8, ct);
									}
								}
							}
						}
						await ReplayBaseDeaths(c, run, ct);
						await SendBossEntrance(c, run, ct);
						await StartElevator(c, run, ct);
						if (run.Profile.Graph)
						{
							await TryClear(c, run, ct);
						}
						return true;
					}
					unchecked
					{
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
							users = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
							ushort monster = BinaryPrimitives.ReadUInt16LittleEndian(users);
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
								_log.Write(ProtocolLogLevel.Warn, "COMBAT", $"Rejected quest death dungeon={run.Profile.Id} room={run.Room} monster={monster} body={users.Length}; unknown current-room target", c.ConnectionId);
								return true;
							}
							LegacyHellRun? legacyHell = run.LegacyHell;
							if (legacyHell != null && !legacyHell.AllowsDeath(run, actorRecord))
							{
								return true;
							}
							WisdomRun? wisdom2 = run.Wisdom;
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
							bool first = !run.Dead.Contains(monster);
							List<DungeonDropCn115.Drop> dropped = new List<DungeonDropCn115.Drop>();
							areaId = BinaryPrimitives.ReadUInt32LittleEndian(actorRecord.AsSpan(8));
							if (!first && run.DeathDrops.TryGetValue(monster, out uint[] value))
							{
								dropped.AddRange(from k in value
									where !run.PickedDrops.Contains(k)
									select run.Drops[k].Drop);
							}
							if (room.NonBlockingEntities.Contains(monster))
							{
								flag = !run.Profile.IsBoostUpTraining;
								if (flag)
								{
									byte b = actorRecord[13];
									bool flag2 = (uint)(b - 5) <= 3u;
									flag = !flag2;
								}
								int num3;
								if (flag && run.Profile.HuntMonster != 0 && run.Profile.HuntMonster == areaId && room.ClearSignalEntities.Contains(monster) && run2.HasValue)
								{
									PvfQuestObjectives.Run valueOrDefault = run2.GetValueOrDefault();
									num3 = ((_runtime?.Monster(character, valueOrDefault, checked((int)areaId), $"{run.RunId}:{run.Room}:{run.Layer}:{monster}") ?? false) ? 1 : 0);
								}
								else
								{
									num3 = 0;
								}
								bool storyHuntChanged = (byte)num3 != 0;
								flag = first && run.Profile.CheckpointTargets.Length != 0 && room.ClearSignalEntities.Contains(monster);
								if (flag)
								{
									byte b = actorRecord[13];
									bool flag2 = (uint)(b - 5) <= 4u;
									flag = !flag2;
								}
								if (flag && run2.HasValue)
								{
									PvfQuestObjectives.Run valueOrDefault2 = run2.GetValueOrDefault();
									storyHuntChanged |= _runtime?.CheckpointRetired(character, valueOrDefault2, run.Profile.Quest, checked((int)areaId), room.Map.Prefix[0], room.Map.Prefix[1]) ?? false;
								}
								if (first)
								{
									QuestElevator? elevator = room.Elevator;
									if ((object)elevator != null && elevator.ControlMonster == areaId)
									{
										byte[] elevatorBody = run.CurrentElevator?.Complete();
										if (elevatorBody != null)
										{
											await Send(c, 0, 254, elevatorBody, ct);
											_log.Write(ProtocolLogLevel.Info, "ELEVATOR", $"quest={run.Profile.Quest} map={room.Map.MapId} control retired counter={elevatorBody[0]} state={elevatorBody[1]}", c.ConnectionId);
										}
									}
								}
								run.Dead.Add(monster);
								if (first)
								{
									SaveWeiyang(c, run);
								}
								await Send(c, 0, 38, MonsterDeathCn115.Build(monster, Convert.FromHexString(_options.MonsterDeathTrailerHex)), ct);
								_log.Write(ProtocolLogLevel.Info, "SCENE", $"Retired published actor quest={run.Profile.Quest} map={room.Map.MapId} actor={monster} template={areaId} first={first}; no combat reward", c.ConnectionId);
								if (room.ClearSignalEntities.Contains(monster) && Cn115CheckpointQuests.CapturedActor(areaId) && Cn115CheckpointQuests.Verified(run.Profile.Quest, _progression.Chain?.Objective(run.Profile.Quest)))
								{
									QuestRecord questRecord = _progression.VisibleActive(character.AccountId, character.Id).SingleOrDefault((QuestRecord q) => q.Id == run.Profile.Quest);
									if ((object)questRecord != null && (questRecord.Remaining & 0xFFFFFFB6u) == 0)
									{
										await Send(c, 1, 33, QuestTriggerCn115.BuildResponse(questRecord.Id, questRecord.Remaining, Convert.FromHexString(_options.QuestProgressTrailerHex)), ct);
									}
								}
								else if (storyHuntChanged)
								{
									await _progression.SendProgressAsync(c, character, ct);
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
							if (first && !run.Profile.IsBoostUpTraining && (run.Profile.CinematicScene <= 0 || !run.Profile.CinematicAutoExit) && (run.Profile.Ordinary || run.Profile.Graph) && _ordinaryRewards != null)
							{
								int num4;
								if (_runtime != null)
								{
									if (run2.HasValue)
									{
										valueOrDefault3 = run2.GetValueOrDefault();
										num4 = 1;
									}
									else
									{
										num4 = 0;
									}
								}
								else
								{
									num4 = 0;
								}
								flag = (byte)num4 != 0;
								if (flag)
								{
									byte b = actorRecord[13];
									bool flag2 = (uint)(b - 5) <= 4u;
									flag = !flag2;
								}
								uint experience;
								byte b2;
								AdventureCheckpoint adventureCheckpoint;
								checked
								{
									if (flag)
									{
										if (!run.PendingMaterialRolls.TryGetValue(monster, out QuestMaterialRoll[] value2))
										{
											value2 = (run.PendingMaterialRolls[monster] = _runtime.RollMaterials(character, valueOrDefault3, (int)areaId, Random.Shared));
										}
										materialPlan = _runtime.PlanMaterials(character, value2);
									}
									experience = 0u;
									if (!run.Profile.DisableExperience && (object)run.Abyss == null && character.Level < 115)
									{
										uint num5 = _ordinaryRewards.Experience(actorRecord[12]);
										uint num6 = (run.Profile.IsWeiyang ? num5 : (Settlement?.MonsterExperience(num5, run.Profile, character.AccountId) ?? num5));
										experience = (uint)Math.Min(num6, Math.Max(0L, _rewards.MaximumExperience(115) - character.Experience));
									}
									b2 = Math.Min((byte)115, _rewards.Level(character.Experience + experience));
									if (b2 > _options.SupportedTownMaximumLevel)
									{
										throw new InvalidDataException("Ordinary rewards exceed configured character restore range");
									}
									if (run.PendingDeathDrops.TryGetValue(monster, out DungeonDropCn115.Drop[] value3))
									{
										dropped.AddRange(value3);
									}
									else
									{
										IReadOnlyList<PvfOrdinaryRewards.Reward> source;
										if (run.Profile.DisableDrop || run.Profile.IsWeiyang || (object)run.Abyss != null || (object)run.Wisdom != null)
										{
											IReadOnlyList<PvfOrdinaryRewards.Reward> readOnlyList = Array.Empty<PvfOrdinaryRewards.Reward>();
											source = readOnlyList;
										}
										else
										{
											source = _ordinaryRewards.Roll(areaId, actorRecord[12], actorRecord[13], run.Profile.Difficulty, run.Profile.BasisLevel, run.Profile.Id, Random.Shared, includeItems: true, !run.Profile.ExcludeGoldDrop);
										}
										List<PvfOrdinaryRewards.Reward> list = source.ToList();
										if (!run.Profile.DisableDrop)
										{
											LegacyHellRun legacyHell2 = run.LegacyHell;
											if (legacyHell2 != null && legacyHell2.Reward(run, actorRecord))
											{
												list.AddRange(LegacyHell.Rewards.Roll(run.Profile, legacyHell2.Selection.Mode, legacyHell2.Rolls, Random.Shared));
											}
										}
										foreach (PvfOrdinaryRewards.Reward item5 in list)
										{
											bool flag3 = item5.Item != 0 && (object)_inventory.Rule(item5.Item) != null;
											uint num7 = ((!flag3) ? 1u : item5.Count);
											for (uint num8 = 0u; num8 < num7; num8 = unchecked(num8 + 1))
											{
												byte[] array11 = ((item5.Item == 0) ? new byte[212] : _inventory.NewGroundState(item5.Item, flag3 ? 1u : item5.Count));
												if (item5.Item == 0)
												{
													BinaryPrimitives.WriteUInt32LittleEndian(array11.AsSpan(6), item5.Count);
												}
												if (c.NextOrdinaryDrop == uint.MaxValue)
												{
													throw new InvalidOperationException("Ground object key budget exhausted");
												}
												dropped.Add(new DungeonDropCn115.Drop(unchecked(c.NextOrdinaryDrop++), array11, 0u, (ushort)id, (ushort)id));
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
													byte[][] array12 = cn115WeiyangLoot.Generate(weiyang, actorRecord);
													foreach (byte[] core in array12)
													{
														if (c.NextOrdinaryDrop == uint.MaxValue)
														{
															throw new InvalidOperationException("Ground object key budget exhausted");
														}
														dropped.Add(new DungeonDropCn115.Drop(unchecked(c.NextOrdinaryDrop++), core, 0u, (ushort)id, (ushort)id));
													}
												}
											}
										}
										PvfAbyssRewards.Prepared abyss2 = run.Abyss;
										if ((object)abyss2 != null && areaId == abyss2.Boss)
										{
											byte[][] array12 = abyss2.Cores;
											foreach (byte[] core2 in array12)
											{
												if (c.NextOrdinaryDrop == uint.MaxValue)
												{
													throw new InvalidOperationException("Ground object key budget exhausted");
												}
												dropped.Add(new DungeonDropCn115.Drop(unchecked(c.NextOrdinaryDrop++), core2, 0u, (ushort)id, (ushort)id));
											}
										}
										WisdomRun wisdom3 = run.Wisdom;
										if ((object)wisdom3 != null && areaId == wisdom3.FinalMonster)
										{
											byte[][] array12 = wisdom3.Cores;
											foreach (byte[] source2 in array12)
											{
												if (c.NextOrdinaryDrop == uint.MaxValue)
												{
													throw new InvalidOperationException("Ground object key budget exhausted");
												}
												dropped.Add(new DungeonDropCn115.Drop(unchecked(c.NextOrdinaryDrop++), source2.ToArray(), 0u, (ushort)id, (ushort)id));
											}
										}
										run.PendingDeathDrops.Add(monster, dropped.ToArray());
									}
									adventureCheckpoint = (run.Profile.IsWeiyang ? run.Checkpoint(closed: false, (QuestAdventureState questAdventureState3) =>
									{
										questAdventureState3.MonsterExperience += experience;
										if (actorRecord[13] == 3)
										{
											questAdventureState3.BossExperience += experience;
										}
										foreach (DungeonDropCn115.Drop item6 in dropped)
										{
											questAdventureState3.Drops.Add(item6.Key, (questAdventureState3.Room, item6));
										}
										questAdventureState3.DeathDrops.Add(monster, dropped.Select((DungeonDropCn115.Drop d) => d.Key).ToArray());
										questAdventureState3.Dead.Add(monster);
									}) : null);
									if (!_inventory.ApplyOrdinaryReward(character, $"ordinary:{run.RunId}:kill:{monster}", experience, b2, 0u, null, adventureCheckpoint, materialPlan))
									{
										if (run.Profile.IsWeiyang)
										{
											c.QuestAdventure = _weiyang.Restore(character);
										}
										return true;
									}
								}
								if ((object)adventureCheckpoint != null)
								{
									run.Revision++;
								}
								checked
								{
									character = character with
									{
										Experience = character.Experience + experience,
										Level = b2
									};
									run.MonsterExperience += experience;
									if (actorRecord[13] == 3)
									{
										run.BossExperience += experience;
									}
									foreach (DungeonDropCn115.Drop item7 in dropped)
									{
										run.Drops.Add(item7.Key, (run.Room, item7));
										run.DropLayers.Add(item7.Key, run.Layer);
									}
									run.DeathDrops.Add(monster, dropped.Select((DungeonDropCn115.Drop d) => d.Key).ToArray());
									run.PendingDeathDrops.Remove(monster);
									run.PendingMaterialRolls.Remove(monster);
								}
							}
							run.Dead.Add(monster);
							if (first)
							{
								QuestTournamentRun tournament2 = run.Tournament;
								if (tournament2 != null)
								{
									tournament2.CompletedRounds++;
								}
							}
							bool huntProgressChanged = false;
							flag = first && !run.Profile.IsBoostUpTraining;
							if (flag)
							{
								byte b = actorRecord[13];
								bool flag2 = (uint)(b - 5) <= 3u;
								flag = !flag2;
							}
							if (flag && run2.HasValue)
							{
								PvfQuestObjectives.Run valueOrDefault4 = run2.GetValueOrDefault();
								byte[] array13 = room.Map.Records.Single((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == monster);
								huntProgressChanged = _runtime?.Monster(character, valueOrDefault4, BinaryPrimitives.ReadInt32LittleEndian(array13.AsSpan(8)), $"{run.RunId}:{run.Room}:{run.Layer}:{monster}") ?? false;
							}
							await SendGroundDeath(c, run, monster, dropped, actorRecord, ct);
							if (first)
							{
								QuestBossEntrance? bossEntrance = run.Profile.BossEntrance;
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
								await Send(c, 0, 777, Array.Empty<byte>(), ct);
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
								huntProgressChanged |= _runtime.RefreshCollections(character);
							}
							if (first && (object)run.Abyss == null && (run.Profile.Ordinary || run.Profile.Graph) && _ordinaryRewards != null)
							{
								await _progression.SendExperienceAsync(c, character, ct);
							}
							if (huntProgressChanged)
							{
								await _progression.SendProgressAsync(c, character, ct);
							}
							_log.Write(ProtocolLogLevel.Info, "COMBAT", $"Quest death dungeon={run.Profile.Id} room={run.Room} monster={monster} body={users.Length} first={first} clear={RoomClear(run)}", c.ConnectionId);
							await TryClear(c, run, ct);
							if (run.DeferredLayerMove && !run.Clear)
							{
								await MoveLayer(c, run, ct);
							}
							await ResumeAuthoredWarp(c, run, ct);
							return true;
						}
						if (op == 43 && run != null && run.Loaded && _inventory != null && _ordinaryRewards != null)
						{
							if (frame.Length != 37)
							{
								return true;
							}
							uint? num10 = DungeonDropCn115.PickupKey(Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false));
							if (num10.HasValue)
							{
								await PickupGroundAsync(c, run, character, num10.Value, acknowledge: true, ct);
							}
							else
							{
								await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
							}
							return true;
						}
						if (op == 45 && frame.Length == 141 && run != null && run.Loaded && !run.Clear && run.Profile.UsesGraph)
						{
							byte[] request3 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
							QuestAdventureRoom source3 = run.Profile.Rooms[run.Room];
							if (request3[10] != 0)
							{
								if (request3[10] == 1 && request3[0] == source3.Map.Prefix[0] && request3[1] == source3.Map.Prefix[1])
								{
									await MoveLayer(c, run, ct, request3);
								}
								return true;
							}
							if (source3.ReturnToBase && !run.ReturnedScenes.Contains(run.Room))
							{
								return true;
							}
							if (source3.Layers.Length != 0 && run.Layer < source3.Layers.Length - 1 && !source3.ReturnToBase && (!run.Profile.IsOdyssey || run.Layer >= 0 || !source3.ConditionalLayerEntry) && source3.Map.Records.All((byte[] r) => source3.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))
							{
								return true;
							}
							int target = Array.FindIndex(run.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == request3[0] && r.Map.Prefix[1] == request3[1]);
							QuestBossEntrance bossEntrance2 = run.Profile.BossEntrance;
							if ((object)bossEntrance2 != null && bossEntrance2.X == request3[0] && bossEntrance2.Y == request3[1] && !BossEntranceReady(run))
							{
								return true;
							}
							if (await MoveSceneVisit(c, run, target, ct))
							{
								return true;
							}
							if ((run.VisitingWarpRoom.HasValue && !run.ReturnedWarps.Contains(run.VisitingWarpRoom.Value)) || ((object)source3.SceneVisit != null && !run.ReturnedWarps.Contains(run.Room)))
							{
								return true;
							}
							int num11 = request3[0] - source3.Map.Prefix[0];
							int num12 = request3[1] - source3.Map.Prefix[1];
							(int, int, int) tuple;
							switch (num11)
							{
							case -1:
								if (num12 != 0)
								{
									goto default;
								}
								tuple = (4, 1, 0);
								break;
							case 1:
								if (num12 != 0)
								{
									goto default;
								}
								tuple = (1, 4, 1);
								break;
							case 0:
								if (num12 != -1)
								{
									if (num12 != 1)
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
							bool flag4 = source3.WarpTargets.Any((int[] cell) => cell[0] == request3[0] && cell[1] == request3[1]);
							if (target < 0)
							{
								return true;
							}
							if (!RoomClear(run))
							{
								LegionBattle? legion = run.Legion;
								if (legion == null || !legion.Rules.MoveWithEnemies)
								{
									if (flag4)
									{
										DeferAuthoredWarp(c, run, frame);
									}
									return true;
								}
							}
							if (!flag4 && (item == 0 || (source3.Doors & item) == 0 || (run.Profile.Rooms[target].Doors & item2) == 0))
							{
								return true;
							}
							QuestAutoMove autoMove = source3.AutoMove;
							short[] position = (((object)autoMove == null || autoMove.X != request3[0] || autoMove.Y != request3[1]) ? null : new short[2] { autoMove.PositionX, autoMove.PositionY });
							if (run.Legion != null)
							{
								await MoveLegionAsync(c, run, target, flag4 ? ((byte?)null) : new byte?((byte)item3), MoveMapCn115.Placement(request3), ct);
								return true;
							}
							run.EntryDirection = (flag4 ? ((byte?)null) : new byte?((byte)item3));
							run.Room = target;
							await InstallRoom(c, run, ct, (run.Layer >= 0) ? ((byte)1) : ((byte)0), position);
							return true;
						}
						if (op == 45 && frame.Length == 141 && run != null && run.Loaded && !run.Clear && !run.Profile.UsesGraph && run.Room + 1 < run.Profile.Rooms.Length)
						{
							byte[] array14 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
							StartMapCn115.Body map = run.Profile.Rooms[run.Room + 1].Map;
							if (array14[0] != map.Prefix[0] || array14[1] != map.Prefix[1] || !RoomClear(run))
							{
								IEnumerable<ushort> values = run.Profile.Rooms[run.Room].Map.Records.Select((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).Except(run.Dead).Except(run.Profile.Rooms[run.Room].NonBlockingEntities);
								_log.Write(ProtocolLogLevel.Warn, "QUEST", $"Rejected room move dungeon={run.Profile.Id} room={run.Room} requested={array14[0]},{array14[1]} expected={map.Prefix[0]},{map.Prefix[1]} remaining=[{string.Join(',', values)}]", c.ConnectionId);
								return true;
							}
							run.Room++;
							await InstallRoom(c, run, ct, 0);
							return true;
						}
						if (op == 33 && frame.Length == 29 && run != null && !run.Settled)
						{
							QuestAdventureProfile profile = run.Profile;
							if ((object)profile != null && profile.CinematicScene == 0 && (run.Clear || (run.Loaded && ClearedLayerObjectiveMap(run).HasValue)))
							{
								byte[] array15 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
								if (BinaryPrimitives.ReadUInt16LittleEndian(array15) == 33 && BinaryPrimitives.ReadUInt16LittleEndian(array15.AsSpan(2)) == run.Profile.Quest && ((ReadOnlySpan<byte>)array15.AsSpan(4)).IndexOfAnyExcept((byte)0) < 0)
								{
									run.PendingObjectiveRequest = frame.ToArray();
								}
								return true;
							}
						}
						if (op == 46 && frame.Length == 77 && run != null)
						{
							QuestAdventureProfile profile = run.Profile;
							if ((object)profile != null && profile.IsWeiyang && run.Clear && run.Settled)
							{
								Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
								await SendWeiyangSettlement(c, character, run, ct);
								return true;
							}
						}
						if (op == 46 && frame.Length == 77 && run != null)
						{
							QuestAdventureProfile profile = run.Profile;
							if ((object)profile != null && profile.IsBoostUpTraining && run.Loaded && run.Clear)
							{
								return await CompleteBoostUpTrainingAsync(c, character, run, ct);
							}
						}
						if (op == 46 && frame.Length == 77 && run != null && run.Clear && !run.Settled)
						{
							Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
							weiyangQuestsBefore = (run.Profile.IsWeiyang ? (from q in _progression.VisibleActive(account, id)
								orderby q.Id
								select (Id: q.Id, Remaining: q.Remaining)).ToArray() : null);
							array16 = Convert.FromHexString(run.Profile.ResultHex);
							BinaryPrimitives.WriteUInt16LittleEndian(array16.AsSpan(9), checked((ushort)id));
							if (run.TerminalSceneReached)
							{
								QuestTerminalScene terminalScene = run.Profile.TerminalScene;
								if ((object)terminalScene != null)
								{
									run3 = new PvfQuestObjectives.Run((int)run.Profile.Id, run.Profile.Difficulty, (int)terminalScene.ObjectiveMap);
									goto IL_976c;
								}
							}
							run3 = run2;
							goto IL_976c;
						}
						num = op;
						flag = (uint)(num - 69) <= 3u;
						if (flag && run != null && run.Settled)
						{
							Cn115OrdinaryCards.Plan cards = run.Cards;
							if ((object)cards != null && OrdinaryCards != null)
							{
								if (op == 70 && frame.Length == 13)
								{
									await Send(c, 1, 70, DungeonCardSelectionCn115.Layout(PartySeats(c, run).Select(((byte Seat, GameConnectionState Connection) s) => s.Seat).ToArray()), ct);
									return true;
								}
								if (op == 71 && frame.Length == 21)
								{
									byte[] array17 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
									(byte Seat, GameConnectionState Connection)[] seats = PartySeats(c, run);
									byte ownSeat = seats.Single(((byte Seat, GameConnectionState Connection) s) => s.Connection == c).Seat;
									bool flag5 = DungeonCardSelectionCn115.PaidRequest(array17) == ownSeat;
									if (!flag5 && DungeonCardSelectionCn115.FreeRequest(array17) != ownSeat)
									{
										return true;
									}
									bool huntProgressChanged = OrdinaryCards.Claim(character, run, flag5);
									if (!huntProgressChanged)
									{
										await Send(c, 1, 71, Cn115OrdinaryCards.Selection(new (byte Seat, Cn115OrdinaryCards.Plan Cards)[1] { (ownSeat, cards) }, 4), ct);
										return true;
									}
									(byte Seat, Cn115OrdinaryCards.Plan Cards)[] flipped = (from s in seats
										where (object)s.Connection.QuestAdventure?.Cards != null
										select (s.Seat, s.Connection.QuestAdventure.Cards)).ToArray();
									foreach ((byte Seat, GameConnectionState Connection) item in seats.Where(((byte Seat, GameConnectionState Connection) s) => s.Connection.QuestAdventure?.Settled ?? false))
									{
										await Send(item.Connection, 1, 71, Cn115OrdinaryCards.Selection(flipped), ct);
									}
									await _inventory.SendBagsAsync(c, character, ct);
									return true;
								}
							}
							string text = null;
							if (op == 69 && frame.Length == 13)
							{
								text = _options.SettlementReadyHex;
							}
							if (op == 70 && frame.Length == 13 && run.Profile.IsWeiyang && run.Profile.DisableCardReward)
							{
								return true;
							}
							if (op == 70 && frame.Length == 13)
							{
								text = _options.SettlementLayoutHex;
							}
							if (op == 71 && !run.Profile.DisableCardReward && frame.Length == 21 && ((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false).AsSpan()).IndexOfAnyExcept((byte)0) < 0)
							{
								text = _options.SettlementFreeSelectionHex;
								if (run.Profile.UsesGraph && !run.Profile.IsWeiyang && _ordinaryRewards != null && !run.ClearGoldClaimed)
								{
									if (!_inventory.ApplyOrdinaryReward(character, "ordinary:" + run.RunId + ":free-card", 0u, character.Level, run.ClearGold.GetValueOrDefault()))
									{
										return true;
									}
									run.ClearGoldClaimed = true;
								}
							}
							if (op == 72 && frame.Length == 29 && ((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)Convert.FromHexString("01020100000000000000000000000000")))
							{
								text = _options.SettlementExitHex;
							}
							if (text != null)
							{
								await Send(c, 1, op, Convert.FromHexString(text), ct);
								if (op == 71 && run.ClearGoldClaimed)
								{
									await _inventory.SendBagsAsync(c, character, ct);
								}
								_log.Write(ProtocolLogLevel.Info, "QUEST", $"Settlement command={op} dungeon={run.Profile.Id}; no additional reward", c.ConnectionId);
							}
							return true;
						}
					}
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
						byte[] array18 = new byte[16];
						BinaryPrimitives.WriteUInt16LittleEndian(array18, (ushort)id);
						array18[2] = users[0];
						array18[3] = users[1];
						Convert.FromHexString(_options.StoryEchoTrailerHex).CopyTo(array18, 4);
						await Send(c, 0, 170, array18, ct);
						_log.Write(ProtocolLogLevel.Info, "QUEST", $"Story edge dungeon={run.Profile.Id} quest={run.Profile.Quest} map={run.CurrentRoom.Map.MapId} flag={users[0]} type={users[1]} loaded={run.Loaded}; pause echo sent", c.ConnectionId);
						return true;
					}
					if (op == 36 && frame.Length == 45 && (run == null || run.Settled))
					{
						byte[] array19 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
						if (!Cn115TownMovementRequests.TryParseSetUserArea(array19, out request4))
						{
							_log.Write(ProtocolLogLevel.Warn, "TOWN", "Rejected malformed C36 body=" + Convert.ToHexString(array19), c.ConnectionId);
							return true;
						}
						HashSet<ushort> completed2 = (from q in _characters.CompletedQuests(account, id)
							where q <= 65535
							select unchecked((ushort)q)).ToHashSet();
						Cn115LegionPreparation? legions = Legions;
						if (legions != null && !legions.CanEnterWaitingRoom(c, request4.TownId, request4.AreaId))
						{
							_log.Write(ProtocolLogLevel.Warn, "TOWN", "Rejected legion waiting-room entry without an owned party on this channel", c.ConnectionId);
							return true;
						}
						PvfOdysseyCatalog.Node node = ((!teleport.HasValue) ? null : Odyssey?.Destination(character, request4));
						bool flag6 = Training?.CanEnterTown(c, character, request4.TownId, request4.AreaId) ?? false;
						if (request4.TownId != Training?.Catalog.Town || flag6)
						{
							if (!flag6)
							{
								Cn115Odyssey? odyssey = Odyssey;
								if (odyssey != null && !odyssey.Catalog.CanEnterTown(character, request4.TownId, request4.AreaId))
								{
									goto IL_b626;
								}
							}
							if ((!character.IsOdyssey || !teleport.HasValue || request4.Direction != 5 || (object)node != null) && ChannelAllowsTown(c, request4.TownId) && (flag6 || (object)node != null || (_towns?.CanEnter(request4.TownId, request4.AreaId, character, completed2) ?? (request4.TownId == 38 && request4.AreaId <= 2))))
							{
								if (run == null && !teleport.HasValue && (SpecialChannelTown?.IsArrivalReport(c, request4) ?? false))
								{
									_log.Write(ProtocolLogLevel.Debug, "TOWN", $"Accepted initial channel-room report town={request4.TownId} area={request4.AreaId}; no position echo", c.ConnectionId);
									return true;
								}
								users = Convert.FromHexString(_options.TutorialAreaHex);
								byte[] elevatorBody = Convert.FromHexString(_options.TutorialAreaUsersHex);
								if ((object)node != null)
								{
									PvfOdysseyCatalog.Node node2 = node;
									request4 = request4 with
									{
										X = node2.X,
										Y = node2.Y
									};
								}
								BinaryPrimitives.WriteUInt16LittleEndian(users, (ushort)id);
								BinaryPrimitives.WriteUInt32LittleEndian(users.AsSpan(2), request4.TownId);
								BinaryPrimitives.WriteUInt32LittleEndian(users.AsSpan(6), request4.AreaId);
								BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(10), request4.X);
								BinaryPrimitives.WriteUInt16LittleEndian(users.AsSpan(12), request4.Y);
								users[14] = request4.Direction;
								BinaryPrimitives.WriteUInt16LittleEndian(elevatorBody.AsSpan(10), (ushort)id);
								BinaryPrimitives.WriteUInt32LittleEndian(elevatorBody, request4.TownId);
								BinaryPrimitives.WriteUInt32LittleEndian(elevatorBody.AsSpan(4), request4.AreaId);
								BinaryPrimitives.WriteUInt16LittleEndian(elevatorBody.AsSpan(12), request4.X);
								BinaryPrimitives.WriteUInt16LittleEndian(elevatorBody.AsSpan(14), request4.Y);
								elevatorBody[16] = request4.Direction;
								bool huntProgressChanged = !flag6 && (ChannelOwnsTown(request4.TownId) || (SpecialChannelTown?.Matches(c) ?? false) || (_towns?.DisablesSavePoint(request4.TownId) ?? false));
								CharacterLocation? previousVillage = ((IsSeria(request4.TownId, request4.AreaId) && run == null && c.QuestTownId != Training?.Catalog.Town) ? PreviousVillageLocation(c, character) : ((CharacterLocation?)null));
								if (!huntProgressChanged && !_characters.SaveLocation(account, id, new CharacterLocation(request4.TownId, request4.AreaId, request4.X, request4.Y, request4.Direction), previousVillage))
								{
									throw new InvalidDataException("Selected character disappeared while saving town location");
								}
								c.QuestTownArea = request4.AreaId;
								c.QuestTownX = request4.X;
								c.QuestTownY = request4.Y;
								c.QuestTownId = request4.TownId;
								c.QuestObservedCinematics.Clear();
								bool first = _runtime?.Town(character, unchecked(new PvfQuestObjectives.Placement((int)request4.TownId, (int)request4.AreaId, c.QuestTownX, c.QuestTownY))) ?? false;
								if (run != null)
								{
									SaveWeiyang(c, run, closed: true);
								}
								if (run != null)
								{
									await Send(c, 0, 36, AdventureStatus(run, run.Profile.Rooms[^1]), ct);
								}
								await Send(c, 0, 23, users, ct);
								await Send(c, 0, 24, elevatorBody, ct);
								if (run != null)
								{
									await Cn115TownQuestRefresh.RestoreUserStateAsync(c, id, ct);
								}
								if (teleport.HasValue)
								{
									(long, uint) valueOrDefault5 = teleport.GetValueOrDefault();
									await Send(c, 0, 365, TownTeleportCn115.Arrive((ushort)id, valueOrDefault5.Item2), ct);
								}
								if (first)
								{
									await _progression.SendProgressAsync(c, character, ct);
								}
								_log.Write(ProtocolLogLevel.Info, "TOWN", $"Moved character={id} to town={request4.TownId} area={request4.AreaId} pos=({c.QuestTownX},{c.QuestTownY}) trailer={Convert.ToHexString(request4.Trailer)} persisted={!huntProgressChanged}", c.ConnectionId);
								c.QuestAdventure = null;
								c.QuestDungeonMenu = false;
								c.QuestContinuationRetryRequested = false;
								await ResumeNpcRangeCallbacks(c, character, ct);
								await TryEnterTownCinematicAsync(c, character, ct);
								return true;
							}
						}
						goto IL_b626;
					}
					unchecked
					{
						if (op == 35 && frame.Length == 21 && run == null)
						{
							byte[] array20 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
							c.QuestTownX = BinaryPrimitives.ReadUInt16LittleEndian(array20);
							c.QuestTownY = BinaryPrimitives.ReadUInt16LittleEndian(array20.AsSpan(2));
							if (!c.QuestDungeonMenu)
							{
								uint? questTownId = c.QuestTownId;
								if (questTownId.HasValue)
								{
									uint valueOrDefault6 = questTownId.GetValueOrDefault();
									if (_runtime?.Town(character, new PvfQuestObjectives.Placement((int)valueOrDefault6, (int)c.QuestTownArea, c.QuestTownX, c.QuestTownY)) ?? false)
									{
										await _progression.SendProgressAsync(c, character, ct);
									}
								}
							}
							await ResumeNpcRangeCallbacks(c, character, ct);
							await TryEnterTownCinematicAsync(c, character, ct);
							return true;
						}
						if (op == 33 && frame.Length == 29)
						{
							c.QuestProgressChanged = false;
							if (QuestTriggerCn115.TryParse(Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false), out var request5) && !c.QuestDungeonMenu)
							{
								PvfQuestChain chain = _progression.Chain;
								if (chain != null)
								{
									ushort quest = request5.Quest;
									QuestRecord questRecord2 = _characters.ActiveQuests(account, id).SingleOrDefault((QuestRecord q) => q.Id == quest);
									if ((object)questRecord2 != null && chain.CanAccept(character, quest, _characters.CompletedQuests(account, id)))
									{
										PvfQuestObjectives.Run? run4 = run2;
										if (run == null)
										{
											QuestAdventureProfile returnedQuestCinematic = c.ReturnedQuestCinematic;
											if ((object)returnedQuestCinematic != null && returnedQuestCinematic.Quest == quest)
											{
												run4 = new PvfQuestObjectives.Run((int)returnedQuestCinematic.Id, 0, (int)returnedQuestCinematic.ObjectiveMap);
											}
										}
										bool flag7 = run == null || (run.Profile.Rooms[run.Room].ReturnToBase ? run.ReturnedScenes.Contains(run.Room) : (run.Layer >= run.Profile.Rooms[run.Room].Layers.Length - 1));
										PvfQuestObjectives.Objective objective = chain.Objective(quest);
										flag = ((objective is PvfQuestObjectives.Cinematic || objective is PvfQuestObjectives.NpcRange { Scenario: not null }) ? true : false);
										bool flag8 = flag;
										int num13;
										if ((run == null || run.Loaded) && (!flag8 | flag7))
										{
											Cn115QuestRuntime? runtime = _runtime;
											if (runtime == null)
											{
												num13 = 0;
											}
											else
											{
												CharacterRecord character2 = character;
												ushort quest2 = quest;
												uint? questTownId = c.QuestTownId;
												PvfQuestObjectives.Placement? position2;
												if (questTownId.HasValue)
												{
													uint valueOrDefault7 = questTownId.GetValueOrDefault();
													position2 = new PvfQuestObjectives.Placement((int)valueOrDefault7, (int)c.QuestTownArea, c.QuestTownX, c.QuestTownY);
												}
												else
												{
													position2 = null;
												}
												num13 = (runtime.Callback(character2, quest2, position2, run4, c.QuestObservedCinematics, c.QuestDungeonMenu, request5.Value, request5.Mode) ? 1 : 0);
											}
										}
										else
										{
											num13 = 0;
										}
										bool flag9 = (byte)num13 != 0;
										c.QuestProgressChanged = flag9 && questRecord2.Remaining != 0;
										if (flag9)
										{
											c.PendingNpcRangeCallbacks.Remove(quest);
										}
										else if (run == null && chain.Objective(quest) is PvfQuestObjectives.NpcRange { Scenario: null })
										{
											uint? questTownId = c.QuestTownId;
											if (questTownId.HasValue)
											{
												uint valueOrDefault8 = questTownId.GetValueOrDefault();
												if (Cn115QuestRuntime.AcceptsTrigger(chain.Objective(quest), request5.Value, request5.Mode))
												{
													c.PendingNpcRangeCallbacks[quest] = new PendingNpcRangeCallback(id, quest, valueOrDefault8, c.QuestTownArea, frame.ToArray());
												}
											}
										}
										_log.Write(ProtocolLogLevel.Info, "QUEST", $"Objective callback quest={quest} completed={flag9}; position={c.QuestTownX},{c.QuestTownY}", c.ConnectionId);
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
						object returnedQuestCinematic2;
						int result;
						switch (op)
						{
						case 42:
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
								await Send(c, 0, 36, run.Profile.IsWeiyang ? AdventureStatus(run, run.CurrentRoom) : Convert.FromHexString(_options.TutorialReturnHex), ct);
								await Send(c, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
								await Cn115TownQuestRefresh.SendAsync(c, id, character.TownState, _options, ct);
								await Cn115TownQuestRefresh.RestoreUserStateAsync(c, id, ct);
								gameConnectionState = c;
								if (run != null && run.Loaded)
								{
									QuestAdventureProfile profile = run.Profile;
									if ((object)profile != null && profile.CinematicScene > 0 && profile.CinematicAutoExit)
									{
										returnedQuestCinematic2 = run.Profile;
										goto IL_ce3d;
									}
								}
								returnedQuestCinematic2 = null;
								goto IL_ce3d;
							}
							await Send(c, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
							goto IL_d0ac;
						default:
							result = ((run != null) ? 1 : 0);
							break;
						case 33:
							{
								result = 0;
								break;
							}
							IL_ce3d:
							gameConnectionState.ReturnedQuestCinematic = (QuestAdventureProfile?)returnedQuestCinematic2;
							run.PendingOdysseyExitRequest = null;
							Training?.ReleaseBattle(run);
							c.QuestAdventure = null;
							c.PendingQuestContinuation = null;
							c.PreviousQuestSettlement = null;
							c.QuestDungeonMenu = false;
							c.QuestContinuationRetryRequested = false;
							c.QuestObservedCinematics.Clear();
							_log.Write(ProtocolLogLevel.Info, "TOWN", $"Abandoned dungeon={run.Profile.Id} quest={run.Profile.Quest} settled={run.Settled}; town={c.QuestTownId} area={c.QuestTownArea} pos=({c.QuestTownX},{c.QuestTownY}); no settlement reward", c.ConnectionId);
							goto IL_d0ac;
							IL_d0ac:
							return true;
						}
						return (byte)result != 0;
					}
				}
				IL_976c:
				run5 = run3;
				if (run5.HasValue)
				{
					PvfQuestObjectives.Run valueOrDefault9 = run5.GetValueOrDefault();
					obj = _runtime?.ClearPlan(character, valueOrDefault9, ClearedLayerObjectiveMap(run)) ?? Array.Empty<DungeonQuestProgress>();
				}
				else
				{
					obj = Array.Empty<DungeonQuestProgress>();
				}
				quests = (DungeonQuestProgress[])obj;
				if (Settlement != null)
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
						QuestAdventureState questAdventureState2 = _weiyang.Restore(character);
						c.QuestAdventure = questAdventureState2;
						if (questAdventureState2?.RunId != run.RunId || !questAdventureState2.Settled)
						{
							return true;
						}
						run = questAdventureState2;
					}
					saved = dungeonSettlementResult.Character;
					areaId = dungeonSettlementResult.Experience;
				}
				else
				{
					areaId = run.Profile.Experience;
					byte level = _rewards.Level(character.Experience + areaId);
					_progression.BuildExperienceFrame(c, character with
					{
						Level = level,
						Experience = unchecked(character.Experience + areaId)
					});
					PvfQuestObjectives.Objective objective = _progression.Chain?.Objective(run.Profile.Quest);
					flag = ((objective is PvfQuestObjectives.Collect || objective is PvfQuestObjectives.ClearRooms || objective is PvfQuestObjectives.Hunt || objective is PvfQuestObjectives.Checkpoints || objective is PvfQuestObjectives.Cinematic) ? true : false);
					bool flag10 = flag;
					saved = ((run.Profile.Ordinary | flag10) ? _characters.CompleteOrdinaryDungeon(account, id, run.RunId, run.Profile.Id, areaId, level) : _characters.CompleteQuestDungeon(account, id, run.Profile.Quest, areaId, level));
					if ((object)saved == null)
					{
						return true;
					}
					if (run2.HasValue)
					{
						PvfQuestObjectives.Run valueOrDefault10 = run2.GetValueOrDefault();
						_runtime?.Clear(saved, valueOrDefault10);
					}
				}
				_runtime?.RefreshCollections(saved);
				run.Settled = true;
				if (run.Profile.IsWeiyang)
				{
					run.ClearGold = 0u;
					if (Settlement == null)
					{
						SaveWeiyang(c, run);
					}
				}
				await Send(c, 0, 34, array16, ct);
				array21 = (run.Profile.IsWeiyang ? WeiyangRewards(run) : Convert.FromHexString(run.Profile.RewardsHex));
				if (run.Profile.UsesGraph && !run.Profile.IsWeiyang && _ordinaryRewards != null)
				{
					QuestAdventureState questAdventureState = run;
					uint? questTownId = questAdventureState.ClearGold;
					questTownId.GetValueOrDefault();
					if (!questTownId.HasValue)
					{
						uint value4 = ((!run.Profile.NoClearGold && (object)run.Abyss == null) ? _ordinaryRewards.ClearGold(run.Profile.BasisLevel, Random.Shared, run.Profile.Difficulty, run.Profile.Id) : 0u);
						questAdventureState.ClearGold = value4;
					}
					array21 = DungeonRewardsCn115.Common(array21, run.MonsterExperience, run.BossExperience, run.ClearGold.Value);
					if (OrdinaryCards != null && (object)run.Abyss == null && !run.Profile.DisableCardReward)
					{
						questAdventureState = run;
						if ((object)questAdventureState.Cards == null)
						{
							questAdventureState.Cards = OrdinaryCards.Create(run, Random.Shared, character);
						}
						array21 = Cn115OrdinaryCards.View(run, array21);
					}
				}
				if ((object)run.Wisdom != null)
				{
					array21 = DungeonRewardsCn115.NoCardCompletion(run.MonsterExperience, run.BossExperience);
				}
				await Send(c, 0, 35, array21, ct, compressed: true);
				await RefreshOdysseyAwakeningAsync(c, character, saved, ct);
				await _progression.SendExperienceAsync(c, saved, ct);
				if (Odyssey != null && saved.IsOdyssey)
				{
					await Odyssey.SendProgressAsync(c, saved, ct);
					await _progression.SendProgressAsync(c, saved, ct);
					if (_inventory != null)
					{
						await _inventory.SendBagsAsync(c, saved, ct);
					}
				}
				creatures = Settlement?.Creatures;
				if (creatures != null)
				{
					await creatures.SendListAsync(c, saved, ct);
					await creatures.SendGrowthAsync(c, saved, ct);
				}
				if (Settlement != null && ExplorerClub != null)
				{
					await ExplorerClub.SendSnapshotAsync(c, account, id, ct);
				}
				readOnlyList2 = _progression.VisibleActive(account, id);
				if (readOnlyList2.Count > 0 && (weiyangQuestsBefore == null || !weiyangQuestsBefore.SequenceEqual(from q in readOnlyList2
					orderby q.Id
					select (Id: q.Id, Remaining: q.Remaining))))
				{
					await Send(c, 0, 291, QuestCompletionCn115.BuildProgress((from q in readOnlyList2
						orderby q.Id
						select (Id: q.Id, Remaining: q.Remaining)).ToArray()), ct);
				}
				pendingObjectiveRequest = run.PendingObjectiveRequest;
				if (pendingObjectiveRequest != null)
				{
					await new Cn115QuestProgressHandler(_progression, _options).HandleAsync(c, pendingObjectiveRequest, ct);
					run.PendingObjectiveRequest = null;
				}
				_log.Write(ProtocolLogLevel.Info, "DUNGEON", $"Cleared dungeon={run.Profile.Id} quest={run.Profile.Quest} ordinary={run.Profile.Ordinary} grantedExperience={areaId} totalExperience={saved.Experience}", c.ConnectionId);
				specEvents = SpecEvents;
				if (specEvents != null)
				{
					await specEvents.RecordAsync(c, saved, "clear dungeon", new int[1] { (int)run.Profile.Id }, ct);
				}
				passes = Passes;
				if (passes != null)
				{
					await passes.RecordDungeonAsync(c, saved, run.Profile, ct);
				}
				users = run.PendingOdysseyExitRequest;
				if (users != null)
				{
					run.PendingOdysseyExitRequest = null;
					await HandleAsync(c, 72, users, ct);
					if (Odyssey != null)
					{
						await Odyssey.ReconcileTownAsync(c, users, _progression, ct);
					}
				}
				return true;
				IL_433f:
				if ((object)profile2 != null && (!profile2.IsBoostUpTraining || !(Training?.ManagesBattle(profile2.Id) ?? false) || (Training.Owns(c, character) && Training.CanEnterBattle(character, profile2.Id))))
				{
					if (!profile2.IsBoostUpTraining)
					{
						Cn115Odyssey? odyssey2 = Odyssey;
						if (odyssey2 != null && !odyssey2.CanEnter(character, profile2))
						{
							goto IL_44e7;
						}
					}
					if ((!profile2.Ordinary || character.Level >= profile2.MinimumLevel) && (profile2.Ordinary || _characters.ActiveQuests(account, id).Any((QuestRecord q) => q.Id == profile2.Quest && q.Remaining != 0)) && (profile2.CinematicScene <= 0 || !profile2.CinematicAutoExit || CanEnterCinematic(profile2, c, character)))
					{
						if (!profile2.EntryDifficulties.Contains(selection.Value.Difficulty))
						{
							await RefuseEntryAsync(c, $"Dungeon difficulty rejected dungeon={profile2.Id} quest={profile2.Quest} requested={selection.Value.Difficulty} supported=[{string.Join(',', profile2.EntryDifficulties)}]", ct, 4);
							return true;
						}
						QuestTournamentRun questTournamentRun = null;
						QuestTournament tournament3 = profile2.Tournament;
						if ((object)tournament3 != null)
						{
							if (_inventory == null || _ordinaryRewards == null || OperationGate == null)
							{
								return true;
							}
							questTournamentRun = new QuestTournamentRun(tournament3, profile2.BasisLevel, Random.Shared, Cn115GmMaterialRules.Capture(GmDrops?.Read().Profile(profile2.Id, selection.Value.Difficulty)));
							profile2 = questTournamentRun.Populate(profile2);
						}
						profile2 = profile2.SelectDifficulty(selection.Value.Difficulty);
						if (profile2.IsBoostUpTraining)
						{
							profile2 = PrepareBoostUpActors(profile2, character.Level);
						}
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
								prepared = LegacyHell.Prepare(c, character, profile2, Random.Shared, Clock.GetUtcNow());
								profile2 = prepared.Profile;
							}
							catch (InvalidDataException ex2)
							{
								_log.Write(ProtocolLogLevel.Warn, "HELL", "Entry retained: " + ex2.Message, c.ConnectionId);
								return true;
							}
						}
						profile2 = RemapActors(c, profile2, id);
						if ((object)profile2 == null)
						{
							return true;
						}
						if ((object)prepared != null && !LegacyHell.Pay(character, prepared, runId))
						{
							return true;
						}
						if ((object)wisdomEntry != null && !Wisdom.Pay(character, wisdomEntry, runId))
						{
							await RefuseEntryAsync(c, "Wisdom admission snapshot changed", ct, 4);
							return true;
						}
						c.PendingQuestContinuation = null;
						c.QuestContinuationRetryRequested = false;
						c.ReturnedQuestCinematic = null;
						run = new QuestAdventureState(profile2)
						{
							RunId = runId,
							LegacyHell = prepared?.Run,
							Wisdom = wisdomEntry?.Run,
							Tournament = questTournamentRun,
							Abyss = ((_abyssRewards?.Dungeon == profile2.Id) ? _abyssRewards.Prepare(_inventory, Random.Shared) : null)
						};
						c.QuestAdventure = run;
						c.QuestDungeonMenu = false;
						RememberTownCinematic(c, character, profile2);
						if ((object)prepared != null)
						{
							_log.Write(ProtocolLogLevel.Info, "HELL", $"本地非官方兼容规则：波次按当前PVF权重；掉落分母1001、每组末次击杀抽取{prepared.Run.Rolls}次；票数={prepared.Run.Route.Cost}来源={(prepared.Run.Route.LocalCost ? "本地等级公式" : "当前PVF")}；装备/稀有度/等级窗口取当前PVF", c.ConnectionId);
							await _inventory.SendBagsAsync(c, character, ct);
						}
						if (profile2.IsBoostUpTraining && (Training?.ManagesBattle(profile2.Id) ?? false) && !Training.BindBattle(c, character, run))
						{
							c.QuestAdventure = null;
							c.QuestDungeonMenu = false;
							return true;
						}
						await Send(c, 0, 28, Convert.FromHexString(profile2.InfoHex), ct);
						if ((object)wisdomEntry != null)
						{
							await _inventory.SendBagsAsync(c, character, ct);
							await Send(c, 0, 1766, wisdomEntry.Run.Preview, ct);
							_log.Write(ProtocolLogLevel.Info, "WISDOM", $"Prepared map={wisdomEntry.Run.Waves.Route.Map} rarity={wisdomEntry.Run.Rarity} groundObjects={wisdomEntry.Run.Cores.Length}; {_options.Wisdom.Source}", c.ConnectionId);
						}
						await InstallRoom(c, run, ct, 0);
						await SendDungeonUserStateAsync(c, id, ct);
						await EnterPartyAsync(c, run, ct);
						_log.Write(ProtocolLogLevel.Info, "QUEST", $"Entered dungeon={profile2.Id} quest={profile2.Quest} difficulty={profile2.Difficulty} abyss={(object)run.Abyss != null} primer={run.Abyss?.PrimerGrade} oath={run.Abyss?.OathGrade} plannedDrops={run.Abyss?.Cores.Length}", c.ConnectionId);
						return true;
					}
				}
				goto IL_44e7;
				IL_21c3:
				array22 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
				if (array22[0] != 1 || array22[1] != 2 || array22[2] != 1 || ((ReadOnlySpan<byte>)array22.AsSpan(3)).IndexOfAnyExcept((byte)0) >= 0)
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
				c.QuestAdventure = null;
				c.PendingQuestContinuation = null;
				c.PreviousQuestSettlement = null;
				c.QuestDungeonMenu = false;
				c.QuestContinuationRetryRequested = false;
				c.QuestObservedCinematics.Clear();
				_log.Write(ProtocolLogLevel.Info, "TOWN", $"Cinematic exit dungeon={run.Profile.Id} quest={run.Profile.Quest}; town={c.QuestTownId} area={c.QuestTownArea}; no settlement reward", c.ConnectionId);
				return true;
				IL_b626:
				_log.Write(ProtocolLogLevel.Warn, "TOWN", $"Rejected C36 destination town={request4.TownId} area={request4.AreaId} level={character.Level}", c.ConnectionId);
				return true;
				IL_44e7:
				await RefuseEntryAsync(c, $"Dungeon entry rejected dungeon={selection.Value.Dungeon} quest={selection.Value.Quest}; " + ((selection.Value.Quest == 0) ? "no ordinary profile or unique eligible active quest-only route" : "no matching supported active quest"), ct, 4);
				return true;
			}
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

	public Cn115PartyDungeon? PartyDungeon { get; set; }

	public async Task<bool> DispatchAsync(GameConnectionState c, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		QuestAdventureState run = c.QuestAdventure;
		Cn115PartyRun party = run?.Party;
		if (party == null)
		{
			return await HandleAsync(c, op, frame, ct);
		}
		if (op == 37 && frame.Length == 29 && !run.Loaded)
		{
			party.Loading[c] = frame.ToArray();
			await ReleasePartyLoadingAsync(c, ct);
			return true;
		}
		bool handled = await HandleAsync(c, op, frame, ct);
		// Going back to town before the end also leaves the party, otherwise the other client keeps waiting for this one.
		if (op == 42 && !run.Settled && c.QuestAdventure == null && PartyDungeon?.Leave != null)
		{
			await PartyDungeon.Leave(c, arg2: false, ct);
			return handled;
		}
		if ((op == 39 || op == 45 || op == 46) && c.Cn115KeyMaterial != null)
		{
			byte[] plain = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, frame.Span.Slice(13), encrypt: false);
			foreach (GameConnectionState member in party.Members.Where((GameConnectionState m) => m != c))
			{
				byte[] copy = new byte[frame.Length];
				frame.Span.Slice(0, 13).CopyTo(copy);
				Cn115PacketCipher.Transform(member.Cn115KeyMaterial, op, plain, encrypt: true).CopyTo(copy, 13);
				await HandleAsync(member, op, copy, ct);
			}
		}
		return handled;
	}

	public async Task ReleasePartyLoadingAsync(GameConnectionState c, CancellationToken ct)
	{
		Cn115PartyRun party = c.QuestAdventure?.Party;
		if (party == null)
		{
			return;
		}
		GameConnectionState[] members = party.Members;
		if (!members.All((GameConnectionState m) => party.Loading.ContainsKey(m) || m.QuestAdventure.Loaded))
		{
			return;
		}
		KeyValuePair<GameConnectionState, byte[]>[] waiting = party.Loading.Where((KeyValuePair<GameConnectionState, byte[]> w) => members.Contains(w.Key)).ToArray();
		party.Loading.Clear();
		foreach (KeyValuePair<GameConnectionState, byte[]> item in waiting)
		{
			await HandleAsync(item.Key, 37, item.Value, ct);
		}
	}

	// Who flips cards in this run: the party's seats, or seat 0 alone, which is all 1.0.3 ever sent.
	private (byte Seat, GameConnectionState Connection)[] PartySeats(GameConnectionState c, QuestAdventureState run)
	{
		GameConnectionState[] members = run.Party?.Members ?? Array.Empty<GameConnectionState>();
		Cn115PartyDirectory.Snapshot snapshot = (members.Length == 0) ? null : PartyDungeon?.Parties.Find(c);
		(byte Seat, GameConnectionState Connection)[] seats = (snapshot?.Members ?? Array.Empty<Cn115PartyDirectory.Member>()).Where((Cn115PartyDirectory.Member m) => members.Contains(m.Connection)).Select((Cn115PartyDirectory.Member m) => (m.Seat, m.Connection)).ToArray();
		if (!seats.Any(((byte Seat, GameConnectionState Connection) s) => s.Connection == c))
		{
			return new (byte, GameConnectionState)[1] { (0, c) };
		}
		return seats;
	}

	// The finished server tells the others that the leader opened or closed the dungeon list: N3 actor, state.
	private async Task SendPartyMenuStateAsync(GameConnectionState c, long id, bool open, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot snapshot = PartyDungeon?.Parties.Find(c);
		if ((object)snapshot == null || snapshot.Members.Length < 2)
		{
			return;
		}
		byte[] body = new byte[16];
		body[0] = 1;
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), checked((ushort)id));
		body[3] = (byte)(open ? 1 : 0);
		foreach (Cn115PartyDirectory.Member member in snapshot.Members)
		{
			GameConnectionState connection = member.Connection;
			if (connection != null && connection != c && !connection.Disconnected.IsCancellationRequested && connection.QuestAdventure == null)
			{
				await Send(connection, 0, 3, body, ct);
			}
		}
	}

	private async Task EnterPartyAsync(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		QuestAdventureProfile profile = run.Profile;
		Cn115PartyDirectory.Snapshot snapshot = PartyDungeon?.Parties.Find(c);
		if ((object)snapshot == null || snapshot.Members.Length < 2 || !profile.Ordinary || profile.Quest != 0 || profile.IsTrainingRoom || profile.IsBoostUpTraining || profile.IsWeiyang || profile.IsOdyssey || profile.CinematicScene > 0 || run.Tournament != null || run.LegacyHell != null || (object)run.Wisdom != null || (object)run.Abyss != null)
		{
			return;
		}
		List<(GameConnectionState Connection, CharacterRecord Character)> joining = new List<(GameConnectionState, CharacterRecord)>();
		foreach (Cn115PartyDirectory.Member member in snapshot.Members)
		{
			GameConnectionState connection = member.Connection;
			if (connection == null || connection == c || connection.Disconnected.IsCancellationRequested || connection.QuestAdventure != null || connection.Session.State != SessionState.CharacterSelected)
			{
				continue;
			}
			CharacterRecord character = _characters.Find(member.Account, member.Character);
			if ((object)character != null && character.TutorialCompleted && character.Level >= profile.MinimumLevel)
			{
				joining.Add((connection, character));
			}
		}
		if (joining.Count == 0)
		{
			return;
		}
		Cn115PartyRun party = new Cn115PartyRun(joining.Select(((GameConnectionState Connection, CharacterRecord Character) j) => j.Connection).Append(c).ToArray());
		run.Party = party;
		foreach (var (connection2, character2) in joining)
		{
			connection2.PendingQuestContinuation = null;
			connection2.QuestContinuationRetryRequested = false;
			connection2.ReturnedQuestCinematic = null;
			connection2.NextOrdinaryMonster = Math.Max(connection2.NextOrdinaryMonster, c.NextOrdinaryMonster);
			QuestAdventureState joined = new QuestAdventureState(profile)
			{
				RunId = Guid.NewGuid().ToString("N"),
				Party = party
			};
			connection2.QuestAdventure = joined;
			connection2.QuestDungeonMenu = false;
			await EnterDungeonGateAsync(connection2, character2, ct);
			await Send(connection2, 0, 27, Convert.FromHexString(profile.SelectionHex), ct);
			await Send(connection2, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
			await InstallRoom(connection2, joined, ct, 0);
			await SendDungeonUserStateAsync(connection2, character2.Id, ct);
			_log.Write(ProtocolLogLevel.Info, "PARTY", $"Joined dungeon={profile.Id} party={snapshot.Id} character={character2.Id}", connection2.ConnectionId);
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
		QuestAdventureState questAdventureState = state;
		DazzlementRun.RunState state2 = run.State;
		bool clear = (uint)(state2 - 3) <= 1u;
		questAdventureState.Clear = clear;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterDazzlementAsync(DazzlementBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Dazzlement owner");
		await EnterSpecialGateAsync(c, player, battle.FromMenu, Convert.FromHexString(profile.SelectionHex), ct);
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		await SendDazzlementRoomAsync(battle, ct);
		byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)player.Id));
		await Send(c, 0, 3, array, ct);
		battle.EntrySent = true;
	}

	internal async Task SendDazzlementRoomAsync(DazzlementBattle battle, CancellationToken ct)
	{
		await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
		battle.RoomSent = true;
		battle.LoadingRequested = false;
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
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		c.PreviousQuestSettlement = battle.State.Profile;
		c.QuestAdventure = null;
		c.QuestDungeonMenu = false;
		c.QuestObservedCinematics.Clear();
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
		KeyValuePair<(int Room, ushort Actor), byte[]>[] array = run.DeferredBaseDeaths.Where((KeyValuePair<(int Room, ushort Actor), byte[]> p) => p.Key.Room == run.Room).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<(int Room, ushort Actor), byte[]> entry = array[num];
			if (!run.Dead.Contains(entry.Key.Actor))
			{
				await HandleAsync(c, 39, entry.Value, ct);
			}
			if (run.Dead.Contains(entry.Key.Actor))
			{
				run.DeferredBaseDeaths.Remove(entry.Key);
			}
		}
	}

	private async Task SendGroundDeath(GameConnectionState c, QuestAdventureState run, ushort monster, IReadOnlyList<DungeonDropCn115.Drop> drops, byte[] actor, CancellationToken ct)
	{
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(8));
		PvfAbyssRewards.Prepared abyss = run.Abyss;
		bool abyss2 = (object)abyss != null && (num == abyss.Boss || num == abyss.AuxiliaryBoss);
		IEnumerable<DungeonDropCn115.Drop[]> enumerable;
		if (drops.Count != 0)
		{
			enumerable = drops.Chunk(255);
		}
		else
		{
			IEnumerable<DungeonDropCn115.Drop[]> enumerable2 = new DungeonDropCn115.Drop[1][] { Array.Empty<DungeonDropCn115.Drop>() };
			enumerable = enumerable2;
		}
		IEnumerable<DungeonDropCn115.Drop[]> enumerable3 = enumerable;
		foreach (DungeonDropCn115.Drop[] item in enumerable3)
		{
			byte[] plain;
			if (run.Profile.IsWeiyang)
			{
				plain = WeiyangDeath(monster, item, actor);
			}
			else if (abyss2)
			{
				plain = DungeonDropCn115.AbyssDeath(monster, item);
			}
			else
			{
				plain = ((item.Length == 0) ? MonsterDeathCn115.Build(monster, Convert.FromHexString(_options.MonsterDeathTrailerHex)) : DungeonDropCn115.Death(monster, item, actor[13] == 3, Convert.FromHexString(_options.MonsterDeathTrailerHex)));
			}
			await Send(c, 0, 38, plain, ct, item.Length != 0);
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

	private async Task MoveExternalScene(GameConnectionState c, QuestAdventureState run, byte[]? request, CancellationToken ct)
	{
		QuestAdventureRoom source = run.CurrentRoom;
		QuestExternalSceneExit exit = source.ExternalSceneExit;
		if ((object)exit == null || request == null || request.Length != 128 || request[10] != 1 || request[0] != source.Map.Prefix[0] || request[1] != source.Map.Prefix[1] || !run.Loaded || run.Clear || run.Settled)
		{
			return;
		}
		DungeonCharacterLife life = run.Life;
		if (((object)life != null && life.Dead) || run.Layer != -1 || source.Layers.Length != 0 || (object)source.SceneVisit != null || !run.Visited.Contains((run.Room, -1)))
		{
			return;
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
		if ((object)characterRecord == null || !_characters.ActiveQuests(valueOrDefault, valueOrDefault2).Any((QuestRecord q) => q.Id == run.Profile.Quest && q.Remaining != 0))
		{
			return;
		}
		PvfQuestChain chain = _progression.Chain;
		if (chain == null || !chain.CanAccept(characterRecord, run.Profile.Quest, _characters.CompletedQuests(valueOrDefault, valueOrDefault2)))
		{
			return;
		}
		(QuestAdventureRoom, int)[] array = (from p in run.Profile.Rooms.Select((QuestAdventureRoom room, int index) => (room: room, index: index))
			where !run.Visited.Any(((int Room, int Layer) v) => v.Room == p.index) && Connected(p.room)
			select p).ToArray();
		if (array.Length == 1)
		{
			uint previous = source.Map.MapId;
			run.Room = array[0].Item2;
			run.Layer = -1;
			run.EntryDirection = null;
			run.DeferredLayerMove = false;
			await InstallRoom(c, run, ct, 0, new short[2] { exit.PositionX, exit.PositionY });
			_log.Write(ProtocolLogLevel.Info, "SCENE", $"External scene exit quest={run.Profile.Quest} cinematic={exit.Cinematic} map={previous}->{run.CurrentRoom.Map.MapId} position={exit.PositionX},{exit.PositionY}; actors retired, quest unchanged", c.ConnectionId);
		}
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
			return run.Profile.Rooms.SelectMany((QuestAdventureRoom room, int index) => room.Scenes.Select((QuestAdventureRoom scene, int layer) => (scene: scene, index: index, layer: layer - 1))).Any(((QuestAdventureRoom scene, int index, int layer) s) => s.scene.Map.Records.Any((byte[] row) =>
			{
				byte b = row[13];
				bool flag = (uint)(b - 5) <= 4u;
				return !flag && !s.scene.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6))) && BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8)) == gate.Monster && run.SceneDead(s.index, s.layer, BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)));
			}));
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
		if ((object)gate == null || (profile.IsOdyssey && profile.UsesGraph && gate.Monster != 0 && profile.Rooms.Any((QuestAdventureRoom r) => r.Map.Prefix[0] == gate.X && r.Map.Prefix[1] == gate.Y) && profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom scene) => scene.Map.Records.Any((byte[] row) =>
		{
			byte b = row[13];
			bool flag = (uint)(b - 5) <= 4u;
			return !flag && !scene.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6))) && BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8)) == gate.Monster;
		}))))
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
		QuestAdventureState questAdventureState = state;
		GraveRun.RunState state2 = run.State;
		bool clear = (uint)(state2 - 3) <= 1u;
		questAdventureState.Clear = clear;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterGraveAsync(GraveBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Grave owner");
		await EnterSpecialGateAsync(c, player, battle.FromMenu, Convert.FromHexString(profile.SelectionHex), ct);
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		await battle.Preparation.PublishProgressAsync(battle, ct);
		await SendGraveRoomAsync(battle, ct);
		byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)player.Id));
		await Send(c, 0, 3, array, ct);
		battle.EntrySent = true;
	}

	internal async Task SendGraveRoomAsync(GraveBattle battle, CancellationToken ct)
	{
		await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
		battle.RoomSent = true;
		battle.LoadingRequested = false;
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
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		c.PreviousQuestSettlement = battle.State.Profile;
		c.QuestAdventure = null;
		c.QuestDungeonMenu = false;
		c.QuestObservedCinematics.Clear();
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
		QuestAdventureState questAdventureState = state;
		GriefRun.RunState state2 = run.State;
		bool clear = (uint)(state2 - 3) <= 1u;
		questAdventureState.Clear = clear;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterGriefAsync(GriefBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Grief owner");
		await EnterSpecialGateAsync(c, player, battle.FromMenu, GriefCn115.Selection(Convert.FromHexString(profile.SelectionHex), battle.Floor), ct);
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		await SendGriefRoomAsync(battle, ct);
		byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)player.Id));
		await Send(c, 0, 3, array, ct);
		battle.EntrySent = true;
	}

	internal async Task SendGriefRoomAsync(GriefBattle battle, CancellationToken ct)
	{
		await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
		battle.RoomSent = true;
		battle.LoadingRequested = false;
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
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		c.PreviousQuestSettlement = battle.State.Profile;
		c.QuestAdventure = null;
		c.QuestDungeonMenu = false;
		c.QuestObservedCinematics.Clear();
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
		array[2] = (byte)(preserve ? 125 : 0);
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
		await EnterDungeonGateAsync(b.Connection, player, ct);
		byte[] array = Convert.FromHexString(b.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(b.Connection, 0, 27, array, ct);
		await Send(b.Connection, 0, 28, Convert.FromHexString(b.State.Profile.InfoHex), ct);
		await SendInflorescenceRoomAsync(b, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)player.Id));
		await Send(b.Connection, 0, 3, array2, ct);
		b.EntrySent = true;
	}

	internal async Task SendInflorescenceRoomAsync(InflorescenceBattle b, CancellationToken ct)
	{
		await InstallRoom(b.Connection, b.State, ct, 0, null, forceFull: true, b.Placement);
		b.RoomSent = true;
		b.LoadingRequested = false;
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
	}

	internal async Task ReturnInflorescenceAsync(InflorescenceBattle b, InflorescenceRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = b.Connection;
		if (c.QuestAdventure == b.State && c.Session.SelectedCharacterId == b.Owner.Character && c.Session.AccountId == b.Owner.Account)
		{
			CharacterRecord player = _characters.Find(b.Owner.Account, b.Owner.Character) ?? throw new InvalidDataException("Missing Infinite Inflorescence return owner");
			if (!_characters.SaveLocation(b.Owner.Account, b.Owner.Character, new CharacterLocation(town.Town, town.Area, town.X, town.Y, player.TownState)))
			{
				throw new InvalidDataException("Infinite Inflorescence return location conflict");
			}
			byte? exitOption = b.ExitOption;
			if (exitOption.HasValue)
			{
				byte valueOrDefault = exitOption.GetValueOrDefault();
				await NavigateTayberrsAsync(c, valueOrDefault, ct);
			}
			c.QuestTownId = town.Town;
			c.QuestTownArea = town.Area;
			c.QuestTownX = town.X;
			c.QuestTownY = town.Y;
			await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
			await Send(c, 0, 36, AdventureStatus(b.State, b.State.CurrentRoom), ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
			c.PreviousQuestSettlement = b.State.Profile;
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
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
			if ((room.ConditionalLayerEntry && (!profile.IsOdyssey || room.Layers.Length == 0)) || room.Layers.Any((QuestAdventureRoom layer) => layer.ConditionalLayerEntry))
			{
				throw new InvalidDataException("Conditional entry must belong to an Odyssey base room with layers");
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
				bool flag = ((num == 0 || num == 2) ? true : false);
				return !flag || scene.NextPosition.Any((short n) => n < 0) || scene.TransitionDeaths.Any((uint code) => code == 0);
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

	private static bool TransitionDeathsComplete(QuestAdventureState run)
	{
		return run.CurrentRoom.TransitionDeaths.All((uint code) => run.CurrentRoom.Map.Records.Where((byte[] row) => BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8)) == code).All((byte[] row) => run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)))));
	}

	private async Task MoveLayer(GameConnectionState c, QuestAdventureState run, CancellationToken ct, byte[]? request = null)
	{
		QuestAdventureRoom questAdventureRoom = run.Profile.Rooms[run.Room];
		if (!run.Profile.Graph || run.ReturnedScenes.Contains(run.Room))
		{
			return;
		}
		if (questAdventureRoom.Layers.Length == 0)
		{
			await MoveExternalScene(c, run, request, ct);
			return;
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
					run.TerminalSceneReached = true;
					await InstallRoom(c, run, ct, 2, new short[2]
					{
						(short)((terminal.XMin + terminal.XMax) / 2),
						(short)((terminal.YMin + terminal.YMax) / 2)
					});
				}
				return;
			}
		}
		if (num >= questAdventureRoom.Layers.Length && !flag)
		{
			return;
		}
		if (!TransitionDeathsComplete(run) || (!RoomClear(run) && (flag || !run.CurrentRoom.AllowsLiveTransition)))
		{
			run.DeferredLayerMove = true;
			return;
		}
		short[] nextPosition = run.CurrentRoom.NextPosition;
		run.DeferredLayerMove = false;
		run.EntryDirection = null;
		run.Layer = (flag ? (-1) : num);
		if (flag)
		{
			run.ReturnedScenes.Add(run.Room);
		}
		await InstallRoom(c, run, ct, (byte)((!flag) ? 1 : 2), nextPosition);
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
		SaveLegacyLocation(c.Session.AccountId.Value, value, new CharacterLocation(request.TownId, request.AreaId, request.X, request.Y, request.Direction));
		c.QuestTownId = request.TownId;
		c.QuestTownArea = request.AreaId;
		c.QuestTownX = request.X;
		c.QuestTownY = request.Y;
		await Cn115TownQuestRefresh.SendAsync(c, value, request.Direction, _options, ct);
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
		if (c.QuestDungeonMenu && c.QuestAdventure == null)
		{
			CharacterRecord character = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing legacy selection owner");
			await Send(c, 0, 132, new byte[1], ct);
			await Cn115TownQuestRefresh.SendAsync(c, character.Id, character.TownState, _options, ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, character.Id, ct);
			c.QuestDungeonMenu = false;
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

	internal LegionBattle PrepareLegion(Cn115PartyDirectory.Snapshot party, PvfLegionStageProfile rules, string id, long attempt)
	{
		if (party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535) || attempt <= 0)
		{
			throw new InvalidDataException("Legion battle requires all owned seats online");
		}
		checked
		{
			int num = party.Members.Max((Cn115PartyDirectory.Member m) => Math.Max(m.Connection.NextOrdinaryMonster, (int)m.Character + 1));
			int num2 = rules.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length) + rules.DynamicMonsters.Length;
			if (num > unchecked(65535 - num2 + 1))
			{
				throw new InvalidDataException("Legion actor ID budget exhausted; reconnect required");
			}
			GameConnectionState connection = party.Members.Single((Cn115PartyDirectory.Member m) => m.Character == party.Leader).Connection;
			connection.NextOrdinaryMonster = num;
			QuestAdventureProfile questAdventureProfile = RemapActors(connection, rules.Profile, party.Leader) ?? throw new InvalidDataException("Cannot reserve legion actors");
			LegionBattle legionBattle = new LegionBattle(id, attempt, rules with
			{
				Profile = questAdventureProfile
			});
			PvfLegionStageProfile.DynamicMonster[] dynamicMonsters = rules.DynamicMonsters;
			foreach (PvfLegionStageProfile.DynamicMonster dynamicMonster in dynamicMonsters)
			{
				if (dynamicMonster.Room < 0 || dynamicMonster.Room >= questAdventureProfile.Rooms.Length || dynamicMonster.Code == 0 || dynamicMonster.Rank != 3)
				{
					throw new InvalidDataException("Invalid authored legion dynamic monster");
				}
				legionBattle.DynamicActors.Add(new LegionBattle.DynamicActor(dynamicMonster.Room, (ushort)connection.NextOrdinaryMonster++, dynamicMonster.Code, dynamicMonster.Level, dynamicMonster.Rank));
			}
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
		QuestAdventureState questAdventureState2 = questAdventureState;
		LegionRun.RunState state = run.State;
		bool settled = ((state == LegionRun.RunState.Result || state == LegionRun.RunState.PhaseComplete) ? true : false);
		questAdventureState2.Settled = settled;
		questAdventureState.Life = (((object)life == null) ? null : new DungeonCharacterLife(member.Character, life.Generation, life.Dead, life.X, life.Y));
		QuestAdventureState questAdventureState3 = questAdventureState;
		if ((object)participant != null)
		{
			foreach (KeyValuePair<int, int> layerCursor in participant.State.LayerCursors)
			{
				questAdventureState3.LayerCursors.Add(layerCursor.Key, layerCursor.Value);
			}
			if (participant.Connection == gameConnectionState)
			{
				questAdventureState3.LifeRequests.UnionWith(participant.State.LifeRequests);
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
		LegionBattle.Participant participant2 = new LegionBattle.Participant(member.Account, member.Character, member.Seat, gameConnectionState, questAdventureState3);
		battle.Roster.Add(participant2);
		BindLegionMember(participant2);
		return participant2;
	}

	internal async Task EnterLegionAsync(LegionBattle.Participant member, CancellationToken ct, Func<Task>? nativeState = null)
	{
		GameConnectionState c = member.Connection;
		QuestAdventureState run = member.State;
		CharacterRecord character = _characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Missing legion character");
		await EnterDungeonGateAsync(c, character, ct);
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
		if (nativeState != null)
		{
			await nativeState();
		}
		await Send(c, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
		await InstallRoom(c, run, ct, (run.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, run.LegionPlacement);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)member.Character));
		await Send(c, 0, 3, array2, ct);
		member.EntrySent = true;
		member.RoomSent = true;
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
			if (dynamic != null && dynamic.Length > 0)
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
		LegionBattle.Participant[] array3 = array;
		foreach (LegionBattle.Participant p in array3)
		{
			try
			{
				await SendLegionRoomAsync(p, retry: false, ct);
			}
			catch (IOException ex)
			{
				_log.Write(ProtocolLogLevel.Warn, "LEGION", "Committed movement send failed: " + ex.Message, p.Connection.ConnectionId);
			}
		}
	}

	internal async Task SendLegionRoomAsync(LegionBattle.Participant member, bool retry, CancellationToken ct)
	{
		await InstallRoom(member.Connection, member.State, ct, (member.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, retry, member.State.LegionPlacement);
		member.RoomSent = true;
	}

	internal async Task ReturnLegionAsync(LegionBattle.Participant member, bool acknowledgeExit, CancellationToken ct, bool townBeforeReturn = false)
	{
		GameConnectionState c = member.Connection;
		if (c.QuestAdventure == member.State && c.Session.AccountId == member.Account && c.Session.SelectedCharacterId == member.Character)
		{
			CharacterRecord character = _characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Missing legion owner on return");
			if (townBeforeReturn)
			{
				await Cn115TownQuestRefresh.SendAsync(c, member.Character, character.TownState, _options, ct);
			}
			await Send(c, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
			if (acknowledgeExit)
			{
				await Send(c, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			}
			if (!townBeforeReturn)
			{
				await Cn115TownQuestRefresh.SendAsync(c, member.Character, character.TownState, _options, ct);
			}
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, member.Character, ct);
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
		}
	}

	internal async Task ReturnLegionCampAsync(Cn115PartyDirectory.Member member, PvfLegionCatalog.Area camp, CancellationToken ct)
	{
		GameConnectionState c = member.Connection;
		CharacterRecord characterRecord = _characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Missing legion camp owner");
		if (c.QuestAdventure != null)
		{
			throw new InvalidDataException("Return battle before leaving the legion camp");
		}
		checked
		{
			c.QuestTownId = (uint)camp.Town;
			c.QuestTownArea = (uint)camp.Index;
			c.QuestTownX = (ushort)camp.X;
			c.QuestTownY = (ushort)camp.Y;
			await Cn115TownQuestRefresh.SendAsync(c, member.Character, characterRecord.TownState, _options, ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, member.Character, ct);
		}
	}

	internal MeisterBattle PrepareMeister(Cn115PartyDirectory.Snapshot party, QuestAdventureProfile source, MeisterRun run)
	{
		bool flag = party.RunId != run.Id.ToString("N");
		if (!flag)
		{
			MeisterRun.RunState state = run.State;
			bool flag2 = ((state == MeisterRun.RunState.Fighting || (uint)(state - 3) <= 2u) ? true : false);
			flag = !flag2;
		}
		if (flag || party.Members.Length == 0 || party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Laboratory requires its owned roster");
		}
		GameConnectionState connection = party.Members.First().Connection;
		int num = Math.Max(checked((int)run.Members.Max((MeisterRun.Member m) => m.Character) + 1), party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster));
		if (num > 65535 - source.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length) + 1)
		{
			throw new InvalidDataException("Laboratory actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile profile = RemapActors(connection, source, run.Members.Max((MeisterRun.Member m) => m.Character)) ?? throw new InvalidDataException("Cannot reserve laboratory actors");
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
				value = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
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
			MeisterRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 4) <= 2u;
			state.Clear = clear;
			MeisterRun.Member member = run.Members.Single((MeisterRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead && run.State != MeisterRun.RunState.Result, member.X, member.Y));
		}
	}

	internal async Task EnterMeisterAsync(MeisterBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing laboratory character");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await SendMeisterRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendMeisterRoomAsync(MeisterBattle.Participant p, bool full, CancellationToken ct)
	{
		await InstallRoom(p.Connection, p.State, ct, 0, null, full, p.State.MeisterPlacement);
		p.RoomSent = true;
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
		}
	}

	internal async Task ReturnMeisterAsync(MeisterBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		if (p.Connection.QuestAdventure == p.State && p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing laboratory return owner");
			await Send(p.Connection, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
			if (acknowledge)
			{
				await Send(p.Connection, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			}
			await Cn115TownQuestRefresh.SendAsync(p.Connection, p.Character, character.TownState, _options, ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(p.Connection, p.Character, ct);
			p.Connection.QuestAdventure = null;
			p.Connection.QuestDungeonMenu = false;
			p.Connection.QuestObservedCinematics.Clear();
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

	internal Task AcknowledgeMeisterCardAsync(GameConnectionState c, ushort opcode, CancellationToken ct)
	{
		ushort op = opcode;
		return Send(c, 1, op, Convert.FromHexString(opcode switch
		{
			69 => _options.SettlementReadyHex,
			70 => _options.SettlementLayoutHex,
			71 => _options.SettlementFreeSelectionHex,
			_ => throw new InvalidDataException("Unsupported laboratory card acknowledgement"),
		}), ct);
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
		byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array, ct);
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
		byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)p.Character));
		return Send(p.Connection, 0, 3, array, ct);
	}

	private async Task ResumeNpcRangeCallbacks(GameConnectionState c, CharacterRecord character, CancellationToken ct)
	{
		PendingNpcRangeCallback[] array = c.PendingNpcRangeCallbacks.Values.ToArray();
		foreach (PendingNpcRangeCallback pending in array)
		{
			PvfQuestChain chain = _progression.Chain;
			if (pending.Character != character.Id || c.QuestTownId != pending.Town || c.QuestTownArea != pending.Area || c.QuestDungeonMenu || c.QuestAdventure != null || chain == null || !chain.CanAccept(character, pending.Quest, _characters.CompletedQuests(character.AccountId, character.Id)) || !_characters.ActiveQuests(character.AccountId, character.Id).Any((QuestRecord q) => q.Id == pending.Quest))
			{
				c.PendingNpcRangeCallbacks.Remove(pending.Quest);
				continue;
			}
			Cn115QuestRuntime? runtime = _runtime;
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
			bool flag2 = ((state == OculusRun.RunState.Fighting || (uint)(state - 4) <= 1u) ? true : false);
			flag = !flag2;
		}
		if (flag || party.Members.Length == 0 || party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Oculus requires its owned roster");
		}
		GameConnectionState connection = party.Members.First().Connection;
		int num = Math.Max(checked((int)run.Members.Max((OculusRun.Member m) => m.Character) + 1), party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster));
		if (num > 65535 - source.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length) + 1)
		{
			throw new InvalidDataException("Oculus actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile profile = RemapActors(connection, source, run.Members.Max((OculusRun.Member m) => m.Character)) ?? throw new InvalidDataException("Cannot reserve Oculus actors");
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
				value = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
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
			OculusRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 4) <= 2u;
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
		await p.State.Oculus.Preparation.Fields(p.Connection, run, ct);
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
		}
	}

	internal async Task ReturnOculusAsync(OculusBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		if (p.Connection.QuestAdventure == p.State && p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Oculus return owner");
			await Send(p.Connection, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
			if (acknowledge)
			{
				await Send(p.Connection, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			}
			PvfSeonDungeon.Area area = p.State.Oculus.Preparation.WaitingArea(p.State.Profile.Id);
			p.Connection.QuestTownId = (uint)area.Town;
			p.Connection.QuestTownArea = (uint)area.Index;
			checked
			{
				p.Connection.QuestTownX = (ushort)area.X;
				p.Connection.QuestTownY = (ushort)area.Y;
				await Cn115TownQuestRefresh.SendAsync(p.Connection, p.Character, character.TownState, _options, ct);
				await Cn115TownQuestRefresh.RestoreUserStateAsync(p.Connection, p.Character, ct);
				p.Connection.QuestAdventure = null;
				p.Connection.QuestDungeonMenu = false;
				p.Connection.QuestObservedCinematics.Clear();
			}
		}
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
			bool flag2 = ((difficulty < 0 || difficulty > 255) ? true : false);
			flag = flag2;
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
		QuestAdventureState next = (c.QuestAdventure = new QuestAdventureState(profile));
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
		QuestAdventureState questAdventureState = state;
		OriginRun.RunState state2 = run.State;
		bool clear = (uint)(state2 - 3) <= 1u;
		questAdventureState.Clear = clear;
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
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		c.PreviousQuestSettlement = battle.State.Profile;
		c.QuestAdventure = null;
		c.QuestDungeonMenu = false;
		c.QuestObservedCinematics.Clear();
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
		if (!_options.LocalAutoPickup || !c.LocalPeer || _inventory == null || _ordinaryRewards == null)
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
				catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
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
		if (!run.Loaded || !run.Drops.TryGetValue(key, out (int, DungeonDropCn115.Drop) value) || value.Item1 != run.Room || (!run.Profile.IsWeiyang && run.DropLayers.GetValueOrDefault(key, -1) != run.Layer) || run.PickedDrops.Contains(key))
		{
			return await Reject(21);
		}
		uint item = BinaryPrimitives.ReadUInt32LittleEndian(value.Item2.Core.AsSpan(2));
		uint gold = ((item == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(value.Item2.Core.AsSpan(6)) : 0u);
		Cn115Inventory.GroundPickup groundPickup = ((item == 0) ? null : _inventory.PlanGroundPickup(character, value.Item2.Core));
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
		byte[] array = Convert.FromHexString((gold != 0) ? _options.OrdinaryGoldPickupTrailerHex : _options.OrdinaryItemPickupTrailerHex);
		byte[] plain = checked((gold != 0) ? DungeonDropCn115.GoldPickedUp(key, (ushort)character.Id, gold, array) : DungeonDropCn115.ItemPickedUp(key, (ushort)character.Id, (ushort)groundPickup.Slot, array));
		await Send(c, 0, 39, plain, ct);
		if (acknowledge)
		{
			await Send(c, 1, 43, Convert.FromHexString("01b2ce8d59400000"), ct);
		}
		await _inventory.SendBagsAsync(c, character, ct);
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
		Cn115AsrahanPrePreparation? asrahanPre = AsrahanPre;
		if (asrahanPre == null || asrahanPre.Channel.AllowsTown(c, town))
		{
			Cn115BlackPurgatoryChannel? blackPurgatoryChannel = BlackPurgatoryChannel;
			if (blackPurgatoryChannel == null || blackPurgatoryChannel.AllowsTown(c, town))
			{
				Cn115OculusChannel? oculusChannel = OculusChannel;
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
		Cn115AsrahanPrePreparation? asrahanPre = AsrahanPre;
		if (asrahanPre == null || !asrahanPre.Channel.Contains(town))
		{
			Cn115BlackPurgatoryChannel? blackPurgatoryChannel = BlackPurgatoryChannel;
			if (blackPurgatoryChannel == null || !blackPurgatoryChannel.Contains(town))
			{
				Cn115OculusChannel? oculusChannel = OculusChannel;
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
			if (!IsSeria(valueOrDefault, c.QuestTownArea) && !ChannelOwnsTown(valueOrDefault))
			{
				PvfTownCatalog? towns = _towns;
				if (towns == null || !towns.DisablesSavePoint(valueOrDefault))
				{
					return new CharacterLocation(valueOrDefault, c.QuestTownArea, c.QuestTownX, c.QuestTownY, character.TownState);
				}
				if (!IsSeria(character.TownId, character.AreaId) && !ChannelOwnsTown(character.TownId))
				{
					PvfTownCatalog? towns2 = _towns;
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
			if (questTownId.HasValue)
			{
				uint valueOrDefault = questTownId.GetValueOrDefault();
				if (IsSeria(valueOrDefault, c.QuestTownArea))
				{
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
					if (!_characters.SaveLocation(character.AccountId, character.Id, destination))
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
					if (_runtime?.Town(character, new PvfQuestObjectives.Placement((int)destination.TownId, (int)destination.AreaId, destination.X, destination.Y)) ?? false)
					{
						await _progression.SendProgressAsync(c, character, ct);
					}
					await ResumeNpcRangeCallbacks(c, character, ct);
					_log.Write(ProtocolLogLevel.Info, "TOWN", $"C1418 returned to town={destination.TownId} area={destination.AreaId} pos=({destination.X},{destination.Y}); persisted N23/N24", c.ConnectionId);
					return true;
				}
			}
		}
		return true;
		bool Allowed(CharacterLocation p)
		{
			if (!IsSeria(p.TownId, p.AreaId))
			{
				PvfTownCatalog? towns = _towns;
				if (towns == null || !towns.DisablesSavePoint(p.TownId))
				{
					PvfTownCatalog? towns2 = _towns;
					bool num;
					if (towns2 == null)
					{
						if (p.TownId != 38)
						{
							goto IL_008c;
						}
						num = p.AreaId == 0;
					}
					else
					{
						num = towns2.CanEnter(p.TownId, p.AreaId, character, completed);
					}
					if (num)
					{
						return ChannelAllowsTown(c, p.TownId);
					}
				}
			}
			goto IL_008c;
			IL_008c:
			return false;
		}
	}

	internal RaidBattle PrepareRaid(Cn115RaidDirectory.Member[] members, QuestAdventureProfile source, string id, byte party, int reservedCharacters, bool preserveSeats = false)
	{
		if (members.Length == 0 || members.Any((Cn115RaidDirectory.Member m) => m.Connection == null || m.Character > 65535 || m.Party != party))
		{
			throw new InvalidDataException("Raid room requires its owned online party");
		}
		int num = Math.Max(reservedCharacters, members.Max((Cn115RaidDirectory.Member m) => Math.Max(m.Connection.NextOrdinaryMonster, checked((int)m.Character + 1))));
		GameConnectionState connection = members.OrderBy((Cn115RaidDirectory.Member m) => m.Seat).First().Connection;
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile questAdventureProfile = RemapActors(connection, source, members.Max((Cn115RaidDirectory.Member m) => m.Character)) ?? throw new InvalidDataException("Raid actor budget exhausted");
		RaidBattle raidBattle = new RaidBattle(id, party, questAdventureProfile);
		byte b = 0;
		foreach (Cn115RaidDirectory.Member item in members.OrderBy((Cn115RaidDirectory.Member m) => m.Seat))
		{
			byte b2 = (preserveSeats ? item.Seat : b++);
			item.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			QuestAdventureState state = new QuestAdventureState(questAdventureProfile)
			{
				RunId = $"{id}:{party}:{questAdventureProfile.Id}:{num}",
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

	internal async Task LoadRaidAsync(RaidBattle.Participant p, CancellationToken ct, bool sendDeaths = true, bool spawnActors = true)
	{
		QuestAdventureState state = p.State;
		await Send(p.Connection, 1, 37, Convert.FromHexString(state.Profile.LoadingAckHex), ct);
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

	internal async Task NotifyRaidClearAsync(RaidBattle.Participant p, CancellationToken ct)
	{
		if (p.State.Clear && p.State.Loaded && p.EntrySent && !p.ClearSent)
		{
			await Send(p.Connection, 0, 31, Convert.FromHexString(p.State.Profile.ClearHex), ct);
			p.ClearSent = true;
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
		foreach (RaidBattle.Participant p in battle.Members)
		{
			try
			{
				await SendRaidRoomAsync(p, retry: false, ct);
			}
			catch (IOException ex)
			{
				_log.Write(ProtocolLogLevel.Warn, "RAID", "Committed room retained: " + ex.Message, p.Connection.ConnectionId);
			}
		}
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
		if (c.QuestAdventure == p.State)
		{
			CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing raid return owner");
			await Send(c, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
			if (acknowledge)
			{
				await Send(c, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			}
			await Cn115TownQuestRefresh.SendAsync(c, p.Character, character.TownState, _options, ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
		}
	}

	private async Task CountClearedRoom(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
	{
		if (run.Profile.IsBoostUpTraining || _runtime == null || !run.Loaded || !RoomClear(run) || run.ClearedPhysicalRooms.Contains(run.Room))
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
		await EnterDungeonGateAsync(c, player, ct);
		byte[] array = Convert.FromHexString(profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(c, 0, 27, array, ct);
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		await SendRubyCurseRoomAsync(battle, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)player.Id));
		await Send(c, 0, 3, array2, ct);
		battle.EntrySent = true;
	}

	internal async Task SendRubyCurseRoomAsync(RubyCurseBattle battle, CancellationToken ct)
	{
		await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
		battle.RoomSent = true;
		battle.LoadingRequested = false;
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
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		c.PreviousQuestSettlement = battle.State.Profile;
		c.QuestAdventure = null;
		c.QuestDungeonMenu = false;
		c.QuestObservedCinematics.Clear();
	}

	internal SpecialDungeonExperience? RubyCurseKillExperience(RubyCurseBattle battle, RubyCurseRun run, byte[] record)
	{
		CharacterRecord characterRecord = _characters.Find(run.Owner.Account, run.Owner.Character) ?? throw new InvalidDataException("Missing Ruby experience owner");
		bool flag = characterRecord.Level >= 115 || battle.State.Profile.DisableExperience;
		if (!flag)
		{
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			bool flag2 = ((state == SeonRun.RunState.Fighting || (uint)(state - 3) <= 1u) ? true : false);
			flag = !flag2;
		}
		if (flag || party.Members.Length == 0 || party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection == null || m.Character > 65535 || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Seon requires its owned roster");
		}
		GameConnectionState connection = party.Members.First().Connection;
		int num = Math.Max(checked((int)run.Members.Max((SeonRun.Member m) => m.Character) + 1), party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster));
		if (num > 65535 - source.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length) + 1)
		{
			throw new InvalidDataException("Seon actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile profile = RemapActors(connection, source, run.Members.Max((SeonRun.Member m) => m.Character)) ?? throw new InvalidDataException("Cannot reserve seon actors");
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
				value = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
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
			SeonRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 3) <= 2u;
			state.Clear = clear;
			SeonRun.Member member = run.Members.Single((SeonRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead && run.State != SeonRun.RunState.Result, member.X, member.Y));
		}
	}

	internal async Task EnterSeonAsync(SeonBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing seon character");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await SendSeonRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendSeonRoomAsync(SeonBattle.Participant p, bool full, CancellationToken ct)
	{
		await InstallRoom(p.Connection, p.State, ct, 0, null, full, p.State.SeonPlacement);
		p.RoomSent = true;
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
		}
	}

	internal async Task ReturnSeonAsync(SeonBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		if (p.Connection.QuestAdventure == p.State && p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing seon return owner");
			await Send(p.Connection, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
			if (acknowledge)
			{
				await Send(p.Connection, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			}
			await Cn115TownQuestRefresh.SendAsync(p.Connection, p.Character, character.TownState, _options, ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(p.Connection, p.Character, ct);
			p.Connection.QuestAdventure = null;
			p.Connection.QuestDungeonMenu = false;
			p.Connection.QuestObservedCinematics.Clear();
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

	internal Task AcknowledgeSeonCardAsync(GameConnectionState c, ushort opcode, CancellationToken ct)
	{
		ushort op = opcode;
		return Send(c, 1, op, Convert.FromHexString(opcode switch
		{
			69 => _options.SettlementReadyHex,
			70 => _options.SettlementLayoutHex,
			71 => _options.SettlementFreeSelectionHex,
			_ => throw new InvalidDataException("Unsupported seon card acknowledgement"),
		}), ct);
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
		QuestAdventureState questAdventureState = state;
		SpiritHeavenRun.RunState state2 = run.State;
		bool clear = (uint)(state2 - 3) <= 1u;
		questAdventureState.Clear = clear;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterSpiritHeavenAsync(SpiritHeavenBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing SpiritHeaven owner");
		await EnterSpecialGateAsync(c, player, battle.FromMenu, Convert.FromHexString(profile.SelectionHex), ct);
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		await Send(c, 0, 1476, SpiritHeavenCn115.Rooms(battle.Cells), ct);
		await SendSpiritHeavenRoomAsync(battle, ct);
		byte[] array = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), checked((ushort)player.Id));
		await Send(c, 0, 3, array, ct);
		battle.EntrySent = true;
	}

	internal async Task SendSpiritHeavenRoomAsync(SpiritHeavenBattle battle, CancellationToken ct)
	{
		await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
		battle.RoomSent = true;
		battle.LoadingRequested = false;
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
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		c.PreviousQuestSettlement = battle.State.Profile;
		c.QuestAdventure = null;
		c.QuestDungeonMenu = false;
		c.QuestObservedCinematics.Clear();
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
					value = (battle.Deaths[(i, j)] = new HashSet<ushort>());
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
			StormRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 3) <= 1u;
			state.Clear = clear;
			StormRun.Member member = run.Members.Single((StormRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterStormAsync(StormBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Storm owner");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await SendStormRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendStormRoomAsync(StormBattle.Participant p, bool full, CancellationToken ct)
	{
		await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.StormPlacement);
		p.RoomSent = true;
		p.LoadingRequested = false;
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
	}

	internal async Task ReturnStormAsync(StormBattle.Participant p, StormRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure == p.State && c.Session.AccountId == p.Account && c.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord player = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Storm return owner");
			byte? exitOption = p.ExitOption;
			if (exitOption.HasValue)
			{
				byte valueOrDefault = exitOption.GetValueOrDefault();
				await NavigateTayberrsAsync(c, valueOrDefault, ct);
			}
			c.QuestTownId = town.Town;
			c.QuestTownArea = town.Area;
			c.QuestTownX = town.X;
			c.QuestTownY = town.Y;
			await Cn115TownQuestRefresh.SendAsync(c, p.Character, player.TownState, _options, ct);
			await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
					value = (battle.Deaths[(i, j)] = new HashSet<ushort>());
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
			TayberrsRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 3) <= 1u;
			state.Clear = clear;
			TayberrsRun.Member member = run.Members.Single((TayberrsRun.Member m) => m.Character == p.Character);
			p.State.Life = ((member.LifeGeneration == 0) ? null : new DungeonCharacterLife(member.Character, member.LifeGeneration, member.Dead, member.X, member.Y));
		}
	}

	internal async Task EnterTayberrsAsync(TayberrsBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Tayberrs owner");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await SendTayberrsRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
	}

	internal async Task SendTayberrsRoomAsync(TayberrsBattle.Participant p, bool full, CancellationToken ct)
	{
		await InstallRoom(p.Connection, p.State, ct, (p.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, full, p.State.TayberrsPlacement);
		p.RoomSent = true;
		p.LoadingRequested = false;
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
	}

	internal Task NavigateTayberrsAsync(GameConnectionState c, byte option, CancellationToken ct)
	{
		return Send(c, 1, 72, OrdinaryNavigation(option), ct);
	}

	internal async Task ReturnTayberrsAsync(TayberrsBattle.Participant p, TayberrsRun.ReturnTown town, CancellationToken ct)
	{
		GameConnectionState c = p.Connection;
		if (c.QuestAdventure == p.State && c.Session.AccountId == p.Account && c.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord characterRecord = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Tayberrs return owner");
			c.QuestTownId = town.Town;
			c.QuestTownArea = town.Area;
			c.QuestTownX = town.X;
			c.QuestTownY = town.Y;
			await Cn115TownQuestRefresh.SendAsync(c, p.Character, characterRecord.TownState, _options, ct);
			await Send(c, 0, 36, AdventureStatus(p.State, p.State.CurrentRoom), ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, p.Character, ct);
			c.PreviousQuestSettlement = p.State.Profile;
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestObservedCinematics.Clear();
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
		int num = Math.Max(checked((int)run.Members.Max((TotalWarRun.Member m) => m.Character) + 1), party.Members.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster));
		if (num > 65535 - source.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length) - rules.Brutes.Count + 1)
		{
			throw new InvalidDataException("Total War actor ID budget exhausted");
		}
		connection.NextOrdinaryMonster = num;
		QuestAdventureProfile questAdventureProfile = RemapActors(connection, source, run.Members.Max((TotalWarRun.Member m) => m.Character)) ?? throw new InvalidDataException("Cannot reserve Total War actors");
		TotalWarBattle totalWarBattle = new TotalWarBattle(run.Id.ToString("N"), run.Attempt, questAdventureProfile);
		ReserveTotalWarPatrols(totalWarBattle, connection, rules);
		int room = Array.FindIndex(questAdventureProfile.Rooms, (QuestAdventureRoom r) => TotalWarBattle.Cell(r) == run.Position);
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			member.Connection.NextOrdinaryMonster = connection.NextOrdinaryMonster;
			QuestAdventureState state = new QuestAdventureState(questAdventureProfile)
			{
				RunId = $"{totalWarBattle.RunId}:{totalWarBattle.Attempt}:{num}",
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
				RunId = $"{battle.RunId}:{battle.Attempt}:{c.ConnectionId}",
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
				value = (battle.Deaths[(i, -1)] = new HashSet<ushort>());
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
			TotalWarRun.RunState state2 = run.State;
			bool clear = (uint)(state2 - 3) <= 2u;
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

	internal async Task EnterTotalWarAsync(TotalWarBattle.Participant p, CancellationToken ct)
	{
		CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Total War character");
		await EnterDungeonGateAsync(p.Connection, character, ct);
		byte[] array = Convert.FromHexString(p.State.Profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(p.Connection, 0, 27, array, ct);
		await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
		await SendTotalWarRoomAsync(p, full: true, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)p.Character));
		await Send(p.Connection, 0, 3, array2, ct);
		p.EntrySent = true;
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
		}
	}

	internal async Task ReturnTotalWarAsync(TotalWarBattle.Participant p, bool acknowledge, CancellationToken ct)
	{
		if (p.Connection.QuestAdventure == p.State && p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character)
		{
			CharacterRecord character = _characters.Find(p.Account, p.Character) ?? throw new InvalidDataException("Missing Total War return owner");
			await Send(p.Connection, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
			if (acknowledge)
			{
				await Send(p.Connection, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
			}
			await Cn115TownQuestRefresh.SendAsync(p.Connection, p.Character, character.TownState, _options, ct);
			await Cn115TownQuestRefresh.RestoreUserStateAsync(p.Connection, p.Character, ct);
			p.Connection.QuestAdventure = null;
			p.Connection.QuestDungeonMenu = false;
			p.Connection.QuestObservedCinematics.Clear();
		}
	}

	private static void ReserveTotalWarPatrols(TotalWarBattle battle, GameConnectionState leader, PvfTotalWarCatalog rules)
	{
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
		CharacterRecord saved = _characters.CompleteQuestDungeon(value, value2, run.Profile.Quest, 0u, characterRecord.Level);
		if ((object)saved != null)
		{
			run.Clear = true;
			run.Settled = true;
			await Send(c, 0, 374, TournamentCn115.Rewards(tournament.Cards), ct);
			await _progression.SendProgressAsync(c, saved, ct);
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
		if ((num == 45 || (uint)(num - 69) <= 2u) ? true : false)
		{
			return true;
		}
		num = op;
		bool flag = ((num == 36 || num == 72) ? true : false);
		if (flag && !tournament.Claimed)
		{
			return true;
		}
		switch (op)
		{
		case 46:
			if (frame.Length == 77 && run.Settled)
			{
				await Send(c, 0, 374, TournamentCn115.Rewards(tournament.Cards), ct);
			}
			return true;
		case 449:
			if (frame.Length != 13 || !run.Settled)
			{
				return true;
			}
			tournament.CardsOpened = true;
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
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is OverflowException || ex is SqliteException) ? true : false)
			{
				tournament.CardsOpened = false;
				await Send(c, 1, 450, TournamentCn115.Failure(_options.AvatarChangeFailureCode), ct);
				await Send(c, 0, 374, TournamentCn115.Rewards(tournament.Cards), ct);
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
		if (request.Length != 8 || ((ReadOnlySpan<byte>)request.AsSpan(4)).IndexOfAnyExcept((byte)0) >= 0 || BinaryPrimitives.ReadUInt32LittleEndian(request) != 5000)
		{
			return false;
		}
		QuestAdventureProfile profile = OrdinaryProfiles.SingleOrDefault((QuestAdventureProfile p) => p.IsTrainingRoom);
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

	private void DeferAuthoredWarp(GameConnectionState c, QuestAdventureState run, ReadOnlyMemory<byte> frame)
	{
		QuestAdventureRoom currentRoom = run.CurrentRoom;
		if (run.Profile.IsOdyssey && !run.Settled && run.Layer < 0 && currentRoom.Layers.Length == 0 && (object)currentRoom.SceneVisit == null && !run.VisitingWarpRoom.HasValue && (object)run.PendingWarpMove == null)
		{
			run.PendingWarpMove = new DeferredQuestWarp(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, run.Room, run.Layer, run.RoomGeneration, run.LifeRequests.Count, frame.ToArray());
			_log.Write(ProtocolLogLevel.Info, "SCENE", $"Deferred authored warp dungeon={run.Profile.Id} map={currentRoom.Map.MapId}; current-room deaths still required", c.ConnectionId);
		}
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
		QuestAdventureState questAdventureState = state;
		WatcherRun.RunState state2 = run.State;
		bool clear = (uint)(state2 - 3) <= 1u;
		questAdventureState.Clear = clear;
		state.Life = ((run.LifeGeneration == 0) ? null : new DungeonCharacterLife(run.Owner.Id, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY));
	}

	internal async Task EnterWatcherAsync(WatcherBattle battle, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		QuestAdventureProfile profile = battle.State.Profile;
		CharacterRecord player = _characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing Watcher owner");
		await EnterDungeonGateAsync(c, player, ct);
		byte[] array = Convert.FromHexString(profile.SelectionHex);
		array[0] = 1;
		array[1] = 0;
		await Send(c, 0, 27, array, ct);
		await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
		await SendWatcherRoomAsync(battle, ct);
		byte[] array2 = Convert.FromHexString(_options.SceneUserStateHex);
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)player.Id));
		await Send(c, 0, 3, array2, ct);
		battle.EntrySent = true;
	}

	internal async Task SendWatcherRoomAsync(WatcherBattle battle, CancellationToken ct)
	{
		await InstallRoom(battle.Connection, battle.State, ct, (battle.State.Layer >= 0) ? ((byte)1) : ((byte)0), null, forceFull: true, battle.Placement);
		battle.RoomSent = true;
		battle.LoadingRequested = false;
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
		c.QuestTownId = town.Town;
		c.QuestTownArea = town.Area;
		c.QuestTownX = town.X;
		c.QuestTownY = town.Y;
		await Cn115TownQuestRefresh.SendAsync(c, player.Id, player.TownState, _options, ct);
		await Send(c, 0, 36, AdventureStatus(battle.State, battle.State.CurrentRoom), ct);
		await Cn115TownQuestRefresh.RestoreUserStateAsync(c, player.Id, ct);
		c.PreviousQuestSettlement = battle.State.Profile;
		c.QuestAdventure = null;
		c.QuestDungeonMenu = false;
		c.QuestObservedCinematics.Clear();
	}

	internal SpecialDungeonExperience? WatcherKillExperience(WatcherBattle battle, WatcherRun run, byte[] record)
	{
		CharacterRecord characterRecord = _characters.Find(run.Owner.Account, run.Owner.Id) ?? throw new InvalidDataException("Missing Watcher experience owner");
		bool flag = characterRecord.Level >= 115 || battle.State.Profile.DisableExperience;
		if (!flag)
		{
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
		checked
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), (ushort)run.Owner.Id);
			byte[] array2;
			if (run.Variant.RewardCard)
			{
				byte[] template = Convert.FromHexString(battle.State.Profile.RewardsHex);
				uint kills = run.MonsterExperience + run.BossExperience;
				uint bossExperience = run.BossExperience;
				IReadOnlyList<DungeonRewardsCn115.FreeCard> free;
				if (!run.Variant.RewardCard)
				{
					IReadOnlyList<DungeonRewardsCn115.FreeCard> readOnlyList = Array.Empty<DungeonRewardsCn115.FreeCard>();
					free = readOnlyList;
				}
				else
				{
					IReadOnlyList<DungeonRewardsCn115.FreeCard> readOnlyList = new _003C_003Ez__ReadOnlySingleElementList<DungeonRewardsCn115.FreeCard>(new DungeonRewardsCn115.FreeCard(0, 0u, run.ClearGold.GetValueOrDefault(), new byte[21]));
					free = readOnlyList;
				}
				array2 = DungeonRewardsCn115.Cards(template, kills, bossExperience, 0u, free, Array.Empty<DungeonRewardsCn115.AdditionalCard>());
			}
			else
			{
				array2 = DungeonRewardsCn115.NoCardCompletion(run.MonsterExperience + run.BossExperience, run.BossExperience);
			}
			byte[] cards = array2;
			await Send(battle.Connection, 0, 34, array, ct);
			await Send(battle.Connection, 0, 35, cards, ct, compressed: true);
			battle.State.Settled = true;
			battle.RewardSent = true;
		}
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
			Cn115WeiyangRuntime? weiyang = _weiyang;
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
			IEnumerable<int> source = saved.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records).Select((Func<byte[], int>)((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))));
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, source.DefaultIfEmpty(0).Max() + 1);
			c.NextOrdinaryDrop = Math.Max(c.NextOrdinaryDrop, checked(saved.Drops.Keys.DefaultIfEmpty(0u).Max() + 1));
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
						goto IL_015d;
					}
				}
				num2 = 0;
				goto IL_015d;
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
						goto IL_01c9;
					}
				}
				num = 0;
				goto IL_01c9;
			}
			default:
				{
					flag = false;
					break;
				}
				IL_015d:
				flag = (byte)num2 != 0;
				break;
				IL_01c9:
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
						QuestAdventureProfile profile = questAdventure3.Profile;
						if ((object)profile != null && profile.IsWeiyang && !questAdventure3.Settled && questAdventure3.Weiyang.Compass.Address.Slot == request.Slot)
						{
							await Send(c, 1, 1783, WeiyangCn115.BuildResult(new WeiyangCn115.CompassResult(0, 2, request.Slot)), ct);
							return true;
						}
					}
					if (c.QuestAdventure == null)
					{
						(long, InventoryItemRecord)? selectedWeiyangCompass = c.SelectedWeiyangCompass;
						if (selectedWeiyangCompass.HasValue)
						{
							(long Character, InventoryItemRecord Compass) selected = selectedWeiyangCompass.GetValueOrDefault();
							if (selected.Character == character.Id && selected.Compass.Address.Slot == request.Slot)
							{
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
			bool flag = !entryCommitted;
			if (flag)
			{
				flag = ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException || ex2 is FormatException) ? true : false);
			}
			return flag;
		}).Invoke())
		{
			_log.Write(ProtocolLogLevel.Warn, "WEIYANG", $"C1783 rejected mode={request.Mode} slot={request.Slot}: {ex2.Message}", c.ConnectionId);
			await Send(c, 1, 1783, WeiyangCn115.Failure(_weiyang.Wire.RejectionCode), ct);
		}
		return true;
	}

	internal SpecialDungeonQuestProgress[] SeonQuestPlan(SeonBattle battle, SeonRun run, byte[] record, string eventKey)
	{
		bool flag = _runtime == null;
		if (!flag)
		{
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			return ((object)characterRecord == null) ? Array.Empty<SpecialDungeonQuestProgress>() : _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.RoomClear(run.Position), run.State == SeonRun.RunState.Succeeded);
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			return ((object)characterRecord == null) ? Array.Empty<SpecialDungeonQuestProgress>() : _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == StormRun.RunState.Succeeded);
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
			QuestAdventureState? questAdventure = c.QuestAdventure;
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			byte b = record[13];
			bool flag2 = (uint)(b - 5) <= 4u;
			flag = flag2;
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
			return ((object)characterRecord == null) ? Array.Empty<SpecialDungeonQuestProgress>() : _runtime.SpecialEventPlan(characterRecord, context, BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8)), eventKey, run.Encounter.Cleared, run.State == TayberrsRun.RunState.Succeeded);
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
			QuestAdventureState? questAdventure = c.QuestAdventure;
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
		foreach (byte[] array in records)
		{
			ushort num = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(6));
			if (run.Dead.Add(num))
			{
				await SendGroundDeath(c, run, num, Array.Empty<DungeonDropCn115.Drop>(), array, ct);
			}
		}
		await Send(c, 0, 777, Array.Empty<byte>(), ct);
		wisdom.Waves.ClearSent = true;
	}
}
