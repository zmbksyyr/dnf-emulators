using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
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

public sealed class Cn115WatcherPreparation(WatcherRunStore runs, SqliteSpecialDungeonStore counters, PvfWatcherCatalog catalog, Func<int, int, PvfLegacyRaidScene> template, Cn115WatcherAdmission admission, SqliteCharacterStore characters, SqliteInventoryStore storage, SqliteWatcherGaugeStore gauges, Cn115Inventory inventory, Cn115WatcherGauge gaugeView, int disconnectSeconds, IProtocolLog log) : IAsyncDisposable
{
	private readonly Dictionary<(string Run, int Room, int Layer, int Slot), WatcherRun.GroundDrop[]> pendingLoot = new Dictionary<(string, int, int, int), WatcherRun.GroundDrop[]>();

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, WatcherBattle> battles = new Dictionary<string, WatcherBattle>();

	private readonly Dictionary<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> pending = new Dictionary<string, (SpecialDungeonOwner, GameConnectionState)>();

	private Cn115QuestAdventure? adventure;

	private bool recovered;

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timer;

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public Func<int, uint, int?>? ChooseIntruder { get; set; }

	public Cn115WatcherRandomPolicy LocalRandom { get; set; } = new Cn115WatcherRandomPolicy();

	public Cn115GmDropRules? GmDrops { get; set; }

	public Cn115WatcherRewards? Rewards { get; set; }

	public Func<WatcherRun, QuestAdventureProfile, byte[], byte[][]>? RollGround { get; set; }

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			WatcherBattle battle = c.QuestAdventure?.Watcher;
			if (battle != null && battle.State == c.QuestAdventure)
			{
				SpecialDungeonOwner actor = Owner(Owned(c, battle.RunId));
				if ((object)runs.Execute(actor, battle.RunId, target.Receipt, target.Identity, Clock.GetUtcNow(), (WatcherRun next) =>
				{
					if (!next.Move(c.ConnectionId, battle.Attempt, target.X, target.Y, layer: false, allowUncleared: true))
					{
						throw new InvalidDataException("GM Watcher door is unavailable");
					}
					return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return false;
				}
				battle.State.EntryDirection = target.Direction;
				battle.Placement = target.Placement;
				battle.State.Loaded = false;
				battle.RoomSent = false;
				battle.LoadingRequested = false;
				battle.DeathsSent.Clear();
				battle.LifeSent = null;
				battle.SpawnSent = false;
				await Advance(c, battle.RunId, ct);
				return true;
			}
		}
		return false;
	}

	public async Task<bool> HandleBattleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		bool flag = !Live(c) || frame.Length < 13;
		if (!flag)
		{
			bool flag2;
			switch (opcode)
			{
			case 15:
			case 16:
			case 36:
			case 37:
			case 39:
			case 42:
			case 43:
			case 45:
			case 46:
			case 69:
			case 70:
			case 71:
			case 72:
			case 1426:
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		SpecialDungeonOwner owner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		bool flag3 = savedSpecialDungeon?.Content == "watcher" || c.QuestAdventure?.Watcher != null;
		try
		{
			byte[] body = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			if (opcode == 15 && (object)savedSpecialDungeon == null && c.QuestAdventure == null && admission.AtGate(c) && adventure != null && Cn115DungeonEntry.IsMenuRequest(body, c.PreviousQuestSettlement?.Id))
			{
				await gaugeView.ReconcileAsync(c, ct);
				await adventure.MenuTayberrsAsync(c, template(catalog.BasicDungeon, 0).Profile, ct);
				return true;
			}
			Cn115DungeonEntry? cn115DungeonEntry = ((opcode == 16 && frame.Length == 45) ? Cn115DungeonEntry.Parse(body, allowLegacyHell: true) : ((Cn115DungeonEntry?)null));
			bool flag4 = cn115DungeonEntry.HasValue && cn115DungeonEntry.Value.Dungeon <= int.MaxValue && catalog.Variants.ContainsKey((int)cn115DungeonEntry.Value.Dungeon);
			if (!flag3 && !flag4)
			{
				return false;
			}
			if (flag4 && cn115DungeonEntry.HasValue)
			{
				Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
				if (valueOrDefault.Difficulty == catalog.Variants[(int)valueOrDefault.Dungeon].Difficulty && (valueOrDefault.Quest == 0 || (!catalog.Variants[(int)valueOrDefault.Dungeon].Paid && valueOrDefault.Quest == catalog.UnlockQuest)))
				{
					if ((object)savedSpecialDungeon != null)
					{
						WatcherRun watcherRun = runs.Find(owner, savedSpecialDungeon.RunId, Clock.GetUtcNow());
						if (watcherRun == null || watcherRun.State != WatcherRun.RunState.Ready)
						{
							goto IL_05e4;
						}
					}
					await Enter(c, (int)valueOrDefault.Dungeon, frame, ct);
					return true;
				}
			}
			goto IL_05e4;
			IL_0539:
			WatcherBattle battle;
			WatcherRun run;
			if (opcode == 45 && body.Length == 128)
			{
				await Move(c, run, battle, frame, body, ct);
			}
			goto end_IL_0194;
			IL_05e4:
			if (savedSpecialDungeon?.Content != "watcher")
			{
				return true;
			}
			string id = savedSpecialDungeon.RunId;
			run = Owned(c, id);
			if (opcode == 42 && frame.Length == 13 && run.State == WatcherRun.RunState.Ready)
			{
				if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), (WatcherRun r) =>
				{
					if (!r.Abandon(c.ConnectionId))
					{
						throw new InvalidDataException("Watcher entry close changed");
					}
					return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) != null)
				{
					pending.Remove(id);
					active.Remove(id);
					c.QuestDungeonMenu = false;
					await Send(c, 1, 42, new byte[1] { 1 }, ct);
				}
				return true;
			}
			await Advance(c, id, ct);
			run = Owned(c, id);
			battle = c.QuestAdventure?.Watcher;
			if (battle == null || battle.RunId != id || battle.Attempt != run.Attempt || !battle.EntrySent || !battle.RoomSent)
			{
				return true;
			}
			bool flag5 = opcode == 72 && run.State == WatcherRun.RunState.Cleared && body.Length == 16 && body[0] == 1 && body[1] <= 2 && body[2] <= 1 && ((ReadOnlySpan<byte>)body.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0;
			if ((opcode == 42 && frame.Length == 13) | flag5)
			{
				if (flag5 && !Cn110AdvancedResultExitGuardR216.CanExit(c, owner.Account, owner.Character, c.ConnectionId, id, run.Attempt, battle.RewardSent))
				{
					return true;
				}
				if (run.State == WatcherRun.RunState.Cleared && !Claim(run))
				{
					return true;
				}
				if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), (WatcherRun r) =>
				{
					if (!((r.State == WatcherRun.RunState.Cleared) ? r.Exit(c.ConnectionId) : r.Abandon(c.ConnectionId)))
					{
						throw new InvalidDataException("Watcher exit changed");
					}
					return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return true;
				}
				if (opcode != 72)
				{
					await Send(c, 1, 42, new byte[1] { 1 }, ct);
				}
				else
				{
					battle.ExitOption = body[1];
				}
				await Return(battle, runs.Find(owner, id, Clock.GetUtcNow()), ct);
				battles.Remove(id);
				return true;
			}
			if (opcode == 37 && body.Length == 16 && ((ReadOnlySpan<byte>)body.AsSpan()).IndexOfAnyExcept((byte)0) < 0)
			{
				battle.LoadingRequested = true;
				await Advance(c, id, ct);
				return true;
			}
			QuestAdventureState state = battle.State;
			if (!state.Loaded || state.Room != run.Encounter.Room || state.Layer != run.Encounter.Layer)
			{
				return true;
			}
			if (opcode == 43 && body.Length == 24)
			{
				await PickLoot(c, run, battle, body, ct);
				return true;
			}
			if (run.State == WatcherRun.RunState.Cleared && battle.ClearSent)
			{
				if (opcode == 46 && Cn110SettlementRequest.HasSupportedBodyLength(body.Length))
				{
					await adventure.CardsWatcherAsync(battle, run, ct);
				}
				else if (run.Variant.RewardCard && battle.RewardSent && opcode == 69 && body.Length == 0)
				{
					await adventure.AcknowledgeSeonCardAsync(c, 69, ct);
				}
				else if (run.Variant.RewardCard && battle.RewardSent && opcode == 70 && body.Length == 0)
				{
					await Send(c, 1, 70, DungeonCardSelectionCn115.Layout(new _003C_003Ez__ReadOnlySingleElementList<byte>(0)), ct);
					await adventure.SendSettlementCardsClosed261Async(c, state.Profile.Id, ct);
				}
				else if (run.Variant.RewardCard && battle.RewardSent && ((opcode == 71 && DungeonCardSelectionCn115.FreeRequest(body) == 0) || (opcode == 1426 && body.Length == 0)) && Claim(run))
				{
					await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
					await Send(c, 1, 71, DungeonCardSelectionCn115.Selection(new _003C_003Ez__ReadOnlySingleElementList<DungeonCardSelectionCn115.Member>(new DungeonCardSelectionCn115.Member(0, FreeClaimed: true, PaidClaimed: false, run.Dead, Array.Empty<DungeonCardSelectionCn115.Item>()))), ct);
				}
				return true;
			}
			if (run.State != WatcherRun.RunState.Fighting || run.Dead)
			{
				return true;
			}
			if (opcode != 39)
			{
				goto IL_0539;
			}
			int num = body.Length;
			if (num < 88 || num > 512 || body.Length % 8 != 0)
			{
				goto IL_0539;
			}
			await MonsterDied(c, run, battle, BinaryPrimitives.ReadUInt16LittleEndian(body), ct);
			end_IL_0194:;
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "WATCHER", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
		}
		return true;
	}

	private async Task MonsterDied(GameConnectionState c, WatcherRun run, WatcherBattle battle, ushort actor, CancellationToken ct)
	{
		QuestAdventureState state = battle.State;
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return;
		}
		int room = state.Room;
		int layer = state.Layer;
		byte[] record = records[slot];
		uint monster = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
		if (run.Encounter.ActorAlive(room, layer, slot))
		{
			if (WatcherRun.Restore(catalog, run.Capture(), Clock.GetUtcNow(), disconnect: false).Kill(c.ConnectionId, battle.Attempt, room, layer, slot, monster, Clock.GetUtcNow()).Length == 0)
			{
				return;
			}
			(string, int, int, int) key = (battle.RunId, room, layer, slot);
			if (!pendingLoot.TryGetValue(key, out WatcherRun.GroundDrop[] drops))
			{
				uint next = Math.Max(run.DropNext, c.NextOrdinaryDrop);
				byte[][] array;
				if (!state.Profile.DisableDrop && !catalog.Dummies.Contains((int)monster) && !state.CurrentRoom.NonBlockingEntities.Contains(actor))
				{
					array = RollGround?.Invoke(run, state.Profile, record);
					if (array == null)
					{
						byte[][] array2 = adventure.RollWatcherGround(state.Profile, record);
						byte[][] array3 = Rewards?.Roll(run, record) ?? Array.Empty<byte[]>();
						int num = 0;
						byte[][] array4 = new byte[array2.Length + array3.Length][];
						ReadOnlySpan<byte[]> readOnlySpan = new ReadOnlySpan<byte[]>(array2);
						readOnlySpan.CopyTo(new Span<byte[]>(array4).Slice(num, readOnlySpan.Length));
						num += readOnlySpan.Length;
						ReadOnlySpan<byte[]> readOnlySpan2 = new ReadOnlySpan<byte[]>(array3);
						readOnlySpan2.CopyTo(new Span<byte[]>(array4).Slice(num, readOnlySpan2.Length));
						_ = readOnlySpan2.Length;
						array = array4;
					}
				}
				else
				{
					array = Array.Empty<byte[]>();
				}
				byte[][] source = array;
				drops = source.Select((byte[] core) => new WatcherRun.GroundDrop(checked(next++), room, layer, slot, core)).ToArray();
				pendingLoot[key] = drops;
				c.NextOrdinaryDrop = next;
			}
			string key2 = $"kill:{room}:{layer}:{slot}";
			SpecialDungeonOwner owner = Owner(run);
			if ((object)runs.Execute(owner, battle.RunId, key2, Encoding.UTF8.GetBytes($"{key2}:{monster}"), Clock.GetUtcNow(), (WatcherRun r) =>
			{
				SemiraidEncounter.Death[] array5 = r.Kill(c.ConnectionId, battle.Attempt, room, layer, slot, monster, Clock.GetUtcNow());
				if (array5.Length == 0)
				{
					throw new InvalidDataException("Watcher death changed");
				}
				if (!state.Profile.DisableDrop)
				{
					r.AddGroundDrops(room, layer, slot, drops);
				}
				SpecialDungeonExperience experience = (catalog.Dummies.Contains((int)monster) ? null : adventure.WatcherKillExperience(battle, r, record));
				SavedWatcherGauge savedWatcherGauge = gauges.Read(owner) ?? throw new InvalidDataException("Missing Watcher gauge owner");
				SpecialDungeonEconomy item = checked(new SpecialDungeonEconomy(owner, (uint)storage.Gold(owner.Account, owner.Character), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
				{
					Experience = experience,
					WatcherGauge = (r.Variant.Paid ? new WatcherGaugeChange(savedWatcherGauge, (int)Math.Min(catalog.MaximumGauge, savedWatcherGauge.Gauge + r.Battle.GaugeGain(array5)), catalog.MaximumGauge) : null)
				});
				return new WatcherRunStore.Transition(new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item))
				{
					Quests = (catalog.Dummies.Contains((int)monster) ? Array.Empty<SpecialDungeonQuestProgress>() : adventure.WatcherQuestPlan(battle, r, record, battle.RunId + ":" + key2))
				};
			}) == null)
			{
				return;
			}
			pendingLoot.Remove(key);
			battle.QuestsPending = true;
		}
		await Advance(c, battle.RunId, ct);
	}

	private async Task PickLoot(GameConnectionState c, WatcherRun run, WatcherBattle battle, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(run);
		uint? key = DungeonDropCn115.PickupKey(body);
		WatcherRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((WatcherRun.GroundDrop d) => d.Key == key && d.Room == battle.State.Room && d.Layer == battle.State.Layer);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(2));
		uint gold = ((num == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(6)) : 0u);
		Cn115Inventory.GroundPickup groundPickup = ((!groundDrop.PickedSlot.HasValue && num != 0) ? inventory.PlanGroundPickup(player, groundDrop.Core) : null);
		if (num != 0 && !groundDrop.PickedSlot.HasValue && (object)groundPickup == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		short slot = groundDrop.PickedSlot ?? groundPickup?.Slot ?? 0;
		byte[] response = adventure.TotalWarPickupBody(groundDrop.Key, checked((ushort)specialDungeonOwner.Character), gold, slot);
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(specialDungeonOwner, battle.RunId, c.ConnectionId, battle.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
		if ((object)specialDungeonCommitResult == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		await adventure.SendTotalWarPickup(c, specialDungeonCommitResult.Response, ct);
		await inventory.AfterGroundPickupAsync(c, player, groundPickup, ct);
		await inventory.SendBagsAsync(c, player, ct);
		battle.QuestsPending = true;
		await Advance(c, battle.RunId, ct);
	}

	private async Task Move(GameConnectionState c, WatcherRun run, WatcherBattle battle, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		string key = $"move:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		SpecialDungeonOwner specialDungeonOwner = Owner(run);
		if ((object)counters.FindReceipt(specialDungeonOwner.Account, specialDungeonOwner.Character, battle.RunId, key, body) != null)
		{
			return;
		}
		QuestAdventureState state = battle.State;
		byte[] prefix = state.CurrentRoom.Map.Prefix;
		int x = body[0];
		int y = body[1];
		bool layer = x == prefix[0] && y == prefix[1];
		if ((object)runs.Execute(specialDungeonOwner, battle.RunId, key, body, Clock.GetUtcNow(), (WatcherRun r) =>
		{
			if (!r.Move(c.ConnectionId, battle.Attempt, x, y, layer))
			{
				throw new InvalidDataException("Watcher door unavailable");
			}
			return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		QuestAdventureState questAdventureState = state;
		int num = x - prefix[0];
		int num2 = y - prefix[1];
		byte? entryDirection;
		switch (num)
		{
		case -1:
			if (num2 == 0)
			{
				entryDirection = 0;
				break;
			}
			goto default;
		case 1:
			if (num2 == 0)
			{
				entryDirection = 1;
				break;
			}
			goto default;
		case 0:
			if (num2 != -1)
			{
				if (num2 == 1)
				{
					entryDirection = 3;
					break;
				}
				goto default;
			}
			entryDirection = 2;
			break;
		default:
			entryDirection = null;
			break;
		}
		questAdventureState.EntryDirection = entryDirection;
		battle.Placement = MoveMapCn115.Placement(body);
		state.Loaded = false;
		battle.RoomSent = false;
		battle.LoadingRequested = false;
		battle.DeathsSent.Clear();
		battle.LifeSent = null;
		battle.SpawnSent = false;
		await Advance(c, battle.RunId, ct);
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private static SpecialDungeonOwner Owner(WatcherRun r)
	{
		return new SpecialDungeonOwner(r.Owner.Account, r.Owner.Id);
	}

	private static bool Live(GameConnectionState c)
	{
		if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && c.Session.AccountId.HasValue && c.Session.SelectedCharacterId.HasValue)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null)
			{
				return cn115KeyMaterial.Length == 334;
			}
			return false;
		}
		return false;
	}

	public void Attach(Cn115QuestAdventure engine)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Watcher already attached");
		}
		adventure = engine;
		engine.Watcher = this;
	}

	private WatcherRun Owned(GameConnectionState c, string id)
	{
		WatcherRun watcherRun = runs.Find(Owner(c), id, Clock.GetUtcNow());
		if (watcherRun == null || !watcherRun.Owns(new WatcherRun.Character(Owner(c).Account, Owner(c).Character), c.ConnectionId))
		{
			throw new InvalidDataException("Watcher connection does not own run");
		}
		return watcherRun;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Watcher", ct);
	}

	private async Task Enter(GameConnectionState c, int dungeon, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (adventure == null || !c.QuestDungeonMenu || c.QuestAdventure != null)
		{
			return;
		}
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		DateTimeOffset now = Clock.GetUtcNow();
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		WatcherRun watcherRun;
		if ((object)savedSpecialDungeon == null)
		{
			uint num = (uint)Random.Shared.NextInt64();
			Random random = new Random((int)num);
			int[] mazeWeights = catalog.Variants[dungeon].MazeWeights;
			int num2 = 0;
			if (mazeWeights.Length != 0)
			{
				long num3 = random.NextInt64(((IEnumerable<int>)mazeWeights).Sum((Func<int, long>)((int w) => w)));
				for (; num2 < mazeWeights.Length - 1; num2++)
				{
					if ((num3 -= mazeWeights[num2]) < 0)
					{
						break;
					}
				}
			}
			CharacterRecord characterRecord = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
			PvfLegacyRaidScene pvfLegacyRaidScene = template(dungeon, num2);
			Cn115WatcherGmRewards cn115WatcherGmRewards = ((!catalog.Variants[dungeon].Paid) ? null : Cn115WatcherGmRewards.Capture(GmDrops?.Snapshot.Profile((uint)dungeon, pvfLegacyRaidScene.Profile.Difficulty), LocalRandom));
			watcherRun = new WatcherRun(catalog, pvfLegacyRaidScene, num2, num, (ChooseIntruder != null) ? ChooseIntruder(dungeon, num) : LocalRandom.Intruder(catalog, dungeon, num), new WatcherRun.Character(specialDungeonOwner.Account, specialDungeonOwner.Character), c.ConnectionId, new WatcherRun.ReturnTown(c.QuestTownId ?? characterRecord.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : characterRecord.AreaId, c.QuestTownId.HasValue ? c.QuestTownX : characterRecord.X, c.QuestTownId.HasValue ? c.QuestTownY : characterRecord.Y), c.Cn115ServerNo, c.Cn115ChannelNo, disconnectSeconds, catalog.Variants[dungeon].Paid ? (cn115WatcherGmRewards?.Tier(num) ?? LocalRandom.EquipmentTier(num, catalog.GuaranteedMaps.Contains(checked((int)pvfLegacyRaidScene.Profile.ClearMap)))) : 0, cn115WatcherGmRewards);
			admission.Quote(c, watcherRun, now);
			string key = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if ((object)runs.Create(specialDungeonOwner, watcherRun, key, frame.ToArray(), new byte[1] { 1 }, now) == null)
			{
				throw new InvalidDataException("Watcher creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "watcher")
			{
				throw new InvalidDataException("Another expedition owns character");
			}
			watcherRun = Owned(c, savedSpecialDungeon.RunId);
			if (watcherRun.State != WatcherRun.RunState.Ready || watcherRun.Encounter.Dungeon != dungeon)
			{
				throw new InvalidDataException("Watcher entry changed");
			}
		}
		string text = watcherRun.Id.ToString("N");
		active[text] = specialDungeonOwner;
		pending[text] = (specialDungeonOwner, c);
		SpecialDungeonEconomy payment = admission.Quote(c, watcherRun, now);
		if ((object)runs.Execute(specialDungeonOwner, text, "entry", "entry"u8.ToArray(), now, (WatcherRun r) =>
		{
			if (!r.Start(c.ConnectionId, now))
			{
				throw new InvalidDataException("Watcher start changed");
			}
			return new WatcherRunStore.Transition(new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(payment));
		}) == null)
		{
			throw new InvalidDataException("Watcher admission conflict");
		}
		StartTimer();
		await Advance(c, text, ct);
	}

	private void Warn(GameConnectionState c, Exception e)
	{
		log.Write(ProtocolLogLevel.Warn, "WATCHER", "Committed projection retained: " + e.Message, c.ConnectionId);
	}

	private void StartTimer()
	{
		if (OperationGate != null && timer == null && !stopping.IsCancellationRequested)
		{
			timer = Tick();
		}
	}

	private async Task Tick()
	{
		using PeriodicTimer ticks = new PeriodicTimer(TimeSpan.FromMilliseconds(250L), Clock);
		_ = 2;
		try
		{
			while (await ticks.WaitForNextTickAsync(stopping.Token))
			{
				try
				{
					await OperationGate.WaitAsync(stopping.Token);
					try
					{
						ExpireDisconnected();
						GameConnectionState[] array = battles.Values.Select((WatcherBattle b) => b.Connection).Concat(pending.Values.Select(((SpecialDungeonOwner Owner, GameConnectionState Connection) p) => p.Connection)).Distinct()
							.ToArray();
						GameConnectionState[] array2 = array;
						foreach (GameConnectionState c in array2)
						{
							try
							{
								await ReconcileAsync(c, stopping.Token);
							}
							catch (Exception ex) when (!(ex is OperationCanceledException && stopping.IsCancellationRequested))
							{
								Warn(c, ex);
							}
						}
					}
					finally
					{
						OperationGate.Release();
					}
				}
				catch (Exception ex) when (!(ex is OperationCanceledException && stopping.IsCancellationRequested))
				{
					log.Write(ProtocolLogLevel.Error, "WATCHER", "Tick loop exception: " + ex);
				}
			}
		}
		catch (OperationCanceledException) when (stopping.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Error, "WATCHER", "Tick loop terminated unexpectedly: " + ex);
		}
		finally
		{
			timer = null;
		}
	}

	public async ValueTask DisposeAsync()
	{
		await stopping.CancelAsync();
		Task? loop = timer;
		if (loop != null)
		{
			await loop;
		}
		stopping.Dispose();
	}

	private WatcherRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		WatcherBattle watcherBattle = state.Watcher ?? throw new InvalidDataException("Missing Watcher scene");
		WatcherRun watcherRun = Owned(c, watcherBattle.RunId);
		if (watcherRun.State != WatcherRun.RunState.Fighting || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || watcherRun.Attempt != watcherBattle.Attempt || state.Room != watcherRun.Encounter.Room || state.Layer != watcherRun.Encounter.Layer)
		{
			throw new InvalidDataException("Watcher life scene changed");
		}
		return watcherRun;
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing Watcher scene");
		WatcherRun run = OwnedScene(c, questAdventureState);
		return runs.PrepareBattleUse(Owner(run), questAdventureState.Watcher.RunId, Clock.GetUtcNow(), (WatcherRun r) => r.Owns(run.Owner, c.ConnectionId) && r.Attempt == run.Attempt && !r.Dead);
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		WatcherRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Id || !death.Dead)
		{
			throw new InvalidDataException("Watcher death is not owned");
		}
		if ((object)runs.Execute(Owner(run), state.Watcher.RunId, $"death:{run.Attempt}:{death.Generation}", JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (WatcherRun r) =>
		{
			if (!r.Die(c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("Watcher death changed");
			}
			return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Watcher death conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		WatcherRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Id || !death.Dead)
		{
			throw new InvalidDataException("Watcher revive is not owned");
		}
		return runs.PrepareBattleUse(Owner(run), state.Watcher.RunId, Clock.GetUtcNow(), (WatcherRun r) => r.Revive(c.ConnectionId, run.Attempt, death.Generation));
	}

	public Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		return PublishLife(state.Watcher, OwnedScene(c, state), force: false, ct);
	}

	private async Task PublishLife(WatcherBattle battle, WatcherRun run, bool force, CancellationToken ct)
	{
		if (battle.State.Loaded && run.LifeGeneration != 0)
		{
			DungeonCharacterLife life = new DungeonCharacterLife(run.Owner.Id, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY);
			battle.State.Life = life;
			if (force || !(battle.LifeSent == life))
			{
				await Send(battle.Connection, 0, 32, CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y), ct);
				battle.LifeSent = life;
			}
		}
	}

	public void Recover()
	{
		if (!recovered)
		{
			if (adventure == null)
			{
				throw new InvalidOperationException("Watcher composition incomplete");
			}
			WatcherRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
			foreach (WatcherRun watcherRun in array)
			{
				active[watcherRun.Id.ToString("N")] = Owner(watcherRun);
			}
			recovered = true;
			StartTimer();
		}
	}

	private void ExpireDisconnected()
	{
		DateTimeOffset now = Clock.GetUtcNow();
		KeyValuePair<string, SpecialDungeonOwner>[] array = active.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			var (text2, actor) = array[i];
			WatcherRun watcherRun = runs.Find(actor, text2, now);
			if (watcherRun == null || watcherRun.Closed)
			{
				active.Remove(text2);
			}
			else
			{
				if (watcherRun.State == WatcherRun.RunState.Cleared && !watcherRun.Claimed)
				{
					continue;
				}
				DateTimeOffset? disconnectedAt = watcherRun.DisconnectedAt;
				if (disconnectedAt.HasValue)
				{
					DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
					if (!(now < valueOrDefault.AddSeconds(watcherRun.DisconnectSeconds)) && (object)runs.Execute(actor, text2, "expire", "expire"u8.ToArray(), now, (WatcherRun r) =>
					{
						r.Advance(now);
						return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) != null)
					{
						active.Remove(text2);
					}
				}
			}
		}
	}

	public Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		return ReconcileAsync(c, ct, null);
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct, ActiveSpecialDungeonLookup? activeRuns)
	{
		KeyValuePair<string, (SpecialDungeonOwner, GameConnectionState)>[] array = pending.Where((KeyValuePair<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> p) => p.Value.Connection == c).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			var (text2, tuple2) = array[num];
			if ((!Live(c) || !(Owner(c) == tuple2.Item1)) && Disconnect(tuple2.Item1, text2, c.ConnectionId))
			{
				pending.Remove(text2);
			}
		}
		WatcherBattle[] array2 = battles.Values.Where((WatcherBattle b) => b.Connection == c).ToArray();
		WatcherBattle[] array3 = array2;
		foreach (WatcherBattle battle in array3)
		{
			if (Live(c) && Owner(c) == battle.Owner)
			{
				WatcherRun watcherRun = runs.Find(battle.Owner, battle.RunId, Clock.GetUtcNow());
				if (watcherRun != null && watcherRun.Closed)
				{
					await Return(battle, watcherRun, ct);
					battles.Remove(battle.RunId);
				}
			}
			else if (Disconnect(battle.Owner, battle.RunId, c.ConnectionId))
			{
				battles.Remove(battle.RunId);
				if (c.QuestAdventure == battle.State)
				{
					c.QuestAdventure = null;
				}
				(string, int, int, int)[] array4 = pendingLoot.Keys.Where(((string Run, int Room, int Layer, int Slot) k) => k.Run == battle.RunId).ToArray();
				foreach ((string, int, int, int) key in array4)
				{
					pendingLoot.Remove(key);
				}
			}
		}
		ExpireDisconnected();
		if (!Live(c) || adventure == null)
		{
			return;
		}
		SpecialDungeonOwner owner = Owner(c);
		ActiveSpecialDungeon activeSpecialDungeon = counters.FindActive(owner.Account, owner.Character, activeRuns);
		if (activeSpecialDungeon?.Content != "watcher")
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		WatcherRun watcherRun2 = runs.Find(owner, activeSpecialDungeon.RunId, now);
		if (watcherRun2.Closed || watcherRun2.Server != c.Cn115ServerNo || watcherRun2.Channel != c.Cn115ChannelNo || (c.QuestAdventure != null && c.QuestAdventure.Watcher?.RunId != activeSpecialDungeon.RunId))
		{
			return;
		}
		active[activeSpecialDungeon.RunId] = owner;
		if (!watcherRun2.Owns(new WatcherRun.Character(owner.Account, owner.Character), c.ConnectionId))
		{
			if (watcherRun2.Connection != 0L)
			{
				return;
			}
			string text3 = $"reconnect:{process}:{c.ConnectionId}:{watcherRun2.Attempt}:{watcherRun2.DisconnectedAt?.UtcTicks}";
			if ((object)runs.Execute(owner, activeSpecialDungeon.RunId, text3, Encoding.UTF8.GetBytes(text3), now, (WatcherRun r) =>
			{
				if (!r.Reconnect(new WatcherRun.Character(owner.Account, owner.Character), c.ConnectionId, now))
				{
					throw new InvalidDataException("Watcher reconnect expired");
				}
				return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			watcherRun2 = Owned(c, activeSpecialDungeon.RunId);
		}
		if (watcherRun2.State == WatcherRun.RunState.Suspended)
		{
			string text4 = $"resume:{watcherRun2.Attempt}:{c.ConnectionId}";
			if ((object)runs.Execute(owner, activeSpecialDungeon.RunId, text4, Encoding.UTF8.GetBytes(text4), now, (WatcherRun r) =>
			{
				if (!r.Resume(c.ConnectionId))
				{
					throw new InvalidDataException("Watcher resume changed");
				}
				return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
		}
		StartTimer();
		await Advance(c, activeSpecialDungeon.RunId, ct);
	}

	private bool Disconnect(SpecialDungeonOwner owner, string id, long connection)
	{
		DateTimeOffset now = Clock.GetUtcNow();
		WatcherRun watcherRun = runs.Find(owner, id, now);
		if (watcherRun == null || watcherRun.Closed || watcherRun.Connection != connection)
		{
			return true;
		}
		string text = $"disconnect:{process}:{connection}:{watcherRun.Attempt}";
		return (object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (WatcherRun r) =>
		{
			if (!r.Disconnect(connection, now))
			{
				throw new InvalidDataException("Watcher disconnect changed");
			}
			return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null;
	}

	private bool FreezeGold(WatcherRun run)
	{
		if (run.State != WatcherRun.RunState.Cleared || run.ClearGold.HasValue)
		{
			return true;
		}
		SpecialDungeonOwner specialDungeonOwner = Owner(run);
		CharacterRecord player = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		uint gold = adventure.TayberrsClearGold(player, run.Encounter.Scene.Profile, new Random((int)(run.Seed ^ 0x57434C52)));
		return (object)runs.Execute(specialDungeonOwner, run.Id.ToString("N"), "clear-gold", "clear-gold"u8.ToArray(), Clock.GetUtcNow(), (WatcherRun r) =>
		{
			r.FreezeGold(gold);
			return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null;
	}

	private bool Claim(WatcherRun run)
	{
		if (run.State != WatcherRun.RunState.Cleared || !FreezeGold(run))
		{
			return false;
		}
		SpecialDungeonOwner owner = Owner(run);
		string id = run.Id.ToString("N");
		run = runs.Find(owner, id, Clock.GetUtcNow());
		if (run.Claimed)
		{
			return true;
		}
		uint gold = checked((uint)storage.Gold(owner.Account, owner.Character));
		if ((ulong)((long)gold + (long)run.ClearGold.Value) > 4294967295uL)
		{
			return false;
		}
		return (object)runs.Execute(owner, id, "claim", "claim"u8.ToArray(), Clock.GetUtcNow(), (WatcherRun r) =>
		{
			if (!r.Claim())
			{
				throw new InvalidDataException("Watcher clear claim changed");
			}
			return new WatcherRunStore.Transition(new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(owner, gold, 0u, run.ClearGold.Value, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
		}) != null;
	}

	private async Task Advance(GameConnectionState c, string id, CancellationToken ct)
	{
		if (adventure == null || !Live(c))
		{
			return;
		}
		WatcherRun run = Owned(c, id);
		SpecialDungeonOwner owner = Owner(run);
		active[id] = owner;
		WatcherRun.RunState state = run.State;
		if ((state != WatcherRun.RunState.Fighting && state != WatcherRun.RunState.Cleared) || 1 == 0 || !FreezeGold(run))
		{
			return;
		}
		run = Owned(c, id);
		checked
		{
			if (run.ActorAttempt != run.Attempt)
			{
				int first = Math.Max(run.ActorNext, Math.Max((int)owner.Character + 1, c.NextOrdinaryMonster));
				string text = $"actors:{run.Attempt}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (WatcherRun r) =>
				{
					if (!r.ReserveActors(first))
					{
						throw new InvalidDataException("Watcher actor reservation failed");
					}
					return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return;
				}
				run = Owned(c, id);
			}
			if (!battles.TryGetValue(id, out WatcherBattle battle) || battle.Attempt != run.Attempt || battle.Connection != c)
			{
				battles[id] = (battle = adventure.PrepareWatcher(c, run, this));
			}
			pending.Remove(id);
			Cn115QuestAdventure.RefreshWatcher(battle, run);
			if (!battle.EntrySent)
			{
				await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
				await gaugeView.ReconcileAsync(c, ct);
				await adventure.EnterWatcherAsync(battle, ct);
			}
			else if (!battle.RoomSent)
			{
				await adventure.SendWatcherRoomAsync(battle, ct);
			}
			if (battle.LoadingRequested && !battle.State.Loaded)
			{
				await adventure.LoadWatcherAsync(battle, ct);
			}
			if (!battle.State.Loaded)
			{
				return;
			}
			PvfWatcherCatalog.Intruder intruder = run.Battle.Intruder;
			if ((object)intruder != null && battle.State.Room == battle.IntruderRoom && battle.State.Layer == -1 && !battle.SpawnSent)
			{
				if (!run.Battle.Spawned)
				{
					if ((object)runs.Execute(owner, id, "spawn", "spawn"u8.ToArray(), Clock.GetUtcNow(), (WatcherRun r) =>
					{
						if (!r.SpawnIntruder(c.ConnectionId, battle.Attempt))
						{
							throw new InvalidDataException("Watcher spawn changed");
						}
						return new WatcherRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						return;
					}
					run = Owned(c, id);
				}
				ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(battle.State.CurrentRoom.Map.Records[battle.IntruderSlot].AsSpan(6));
				await Send(c, 0, 2095, WatcherCn115.Spawn(new _003C_003Ez__ReadOnlySingleElementList<WatcherCn115.Actor>(new WatcherCn115.Actor((uint)intruder.Monster, sequence, intruder.Level, 0))), ct);
				battle.SpawnSent = true;
			}
			await ProjectDeaths(battle, run, ct);
			int gauge = gauges.Read(owner).Gauge;
			if (battle.GaugeSent != gauge)
			{
				await Send(c, 0, 2094, WatcherCn115.Sync(new _003C_003Ez__ReadOnlySingleElementList<WatcherCn115.Member>(new WatcherCn115.Member((ushort)owner.Character, gauge))), ct);
				battle.GaugeSent = gauge;
			}
			await gaugeView.ReconcileAsync(c, ct);
			if (run.State == WatcherRun.RunState.Cleared && !battle.ClearSent)
			{
				await adventure.ClearWatcherAsync(battle, ct);
				battle.ClearSent = true;
			}
			await PublishLife(battle, run, force: false, ct);
			if (battle.QuestsPending)
			{
				await adventure.PublishTayberrsQuests(c, ct);
				battle.QuestsPending = false;
			}
		}
	}

	private async Task ProjectDeaths(WatcherBattle battle, WatcherRun run, CancellationToken ct)
	{
		QuestAdventureState state = battle.State;
		foreach (SemiraidEncounter.Death death in from d in run.Encounter.Deaths
			where d.Room == state.Room && d.Layer == state.Layer && !battle.DeathsSent.Contains(d)
			orderby catalog.Dummies.Contains(BinaryPrimitives.ReadInt32LittleEndian(state.CurrentRoom.Map.Records[d.Slot].AsSpan(8)))
			select d)
		{
			byte[] array = state.CurrentRoom.Map.Records[death.Slot];
			ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(6));
			ushort owner = checked((ushort)run.Owner.Id);
			DungeonDropCn115.Drop[] drops = (from d in run.GroundDrops
				where d.Room == death.Room && d.Layer == death.Layer && d.MonsterSlot == death.Slot && !d.PickedSlot.HasValue
				select new DungeonDropCn115.Drop(d.Key, d.Core, 0u, owner, owner)).ToArray();
			await adventure.SendTotalWarLootDeath(battle.Connection, actor, drops, array[13] == 3, ct);
			battle.DeathsSent.Add(death);
		}
	}

	private async Task Return(WatcherBattle battle, WatcherRun run, CancellationToken ct)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(run);
		CharacterRecord characterRecord = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		WatcherRun.ReturnTown town = run.Town;
		if (!characters.SaveLocation(specialDungeonOwner.Account, specialDungeonOwner.Character, new CharacterLocation(town.Town, town.Area, town.X, town.Y, characterRecord.TownState)))
		{
			throw new InvalidDataException("Watcher return conflict");
		}
		byte? exitOption = battle.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await adventure.NavigateTayberrsAsync(battle.Connection, valueOrDefault, ct);
		}
		await adventure.ReturnWatcherAsync(battle, town, ct);
		await gaugeView.ReconcileAsync(battle.Connection, ct);
		pending.Remove(battle.RunId);
		active.Remove(battle.RunId);
		(string, int, int, int)[] array = pendingLoot.Keys.Where(((string Run, int Room, int Layer, int Slot) k) => k.Run == battle.RunId).ToArray();
		foreach ((string, int, int, int) key in array)
		{
			pendingLoot.Remove(key);
		}
	}
}
