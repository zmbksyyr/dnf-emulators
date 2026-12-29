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

public sealed class Cn115RubyCursePreparation(RubyCurseRunStore runs, SqliteSpecialDungeonStore counters, PvfRubyCurseCatalog catalog, Func<int, uint, QuestAdventureProfile> template, Cn115RubyCurseAdmission admission, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115Inventory inventory, Cn115RubyCurseAwards awards, Cn115RubyCurseProjection projection, Func<DateTimeOffset, string> period, IProtocolLog log) : IAsyncDisposable
{
	private sealed record AccountReply(string Week, byte[] Identity, byte[] Response);

	private readonly Dictionary<(string Run, int Floor, bool Hidden, int Room, int Layer, int Slot), RubyCurseRun.GroundDrop[]> pendingLoot = new Dictionary<(string, int, bool, int, int, int), RubyCurseRun.GroundDrop[]>();

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, RubyCurseBattle> battles = new Dictionary<string, RubyCurseBattle>();

	private readonly Dictionary<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> pendingEntries = new Dictionary<string, (SpecialDungeonOwner, GameConnectionState)>();

	private readonly Dictionary<long, (long Character, string Period, long Revision)> views = new Dictionary<long, (long, string, long)>();

	private readonly Dictionary<(long Connection, long Character, ushort Opcode, ushort Sequence), AccountReply> replies = new Dictionary<(long, long, ushort, ushort), AccountReply>();

	private Cn115QuestAdventure? adventure;

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timer;

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; set; }

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public ushort FailureCode { get; set; }

	public Func<int, int, uint, int>? HiddenSelection { get; set; }

	public Cn115RubyCurseRandomPolicy LocalRandom { get; set; } = new Cn115RubyCurseRandomPolicy();

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			RubyCurseBattle battle = c.QuestAdventure?.RubyCurse;
			if (battle != null && battle.State == c.QuestAdventure)
			{
				RubyCurseRun rubyCurseRun = Owned(c, battle.RunId);
				if ((object)runs.Battle(rubyCurseRun.Owner, battle.RunId, target.Receipt, target.Identity, (RubyCurseRun next) => next.Move(c.ConnectionId, battle.Attempt, target.X, target.Y, nextLayer: false, allowUncleared: true) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) == null)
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
		SavedSpecialDungeon saved = counters.Find(owner.Account, owner.Character);
		bool flag3 = saved?.Content == "ruby-curse" || c.QuestAdventure?.RubyCurse != null;
		try
		{
			byte[] body = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			if (opcode == 15 && body.Length == 8 && (object)saved == null && c.QuestAdventure == null && admission.AtGate(c) && adventure != null && Cn115DungeonEntry.IsMenuRequest(body, c.PreviousQuestSettlement?.Id))
			{
				await Snapshot(c, ct, force: true);
				RubyCurseAccount state = runs.Account(owner, period(Clock.GetUtcNow())).State;
				int num = state.NextFloor(owner.Character);
				RubyCurseAccount.Route route = state.Character(owner.Character).Route;
				int num2 = (((object)route != null && route.HiddenEntered && !route.HiddenCompleted) ? route.HiddenDungeon : ((num <= catalog.MaximumFloor) ? catalog.Floors[num].Dungeon : 0));
				if (num2 != 0)
				{
					await adventure.MenuTayberrsAsync(c, template(num2, 0u), ct);
				}
				return true;
			}
			Cn115DungeonEntry? cn115DungeonEntry = ((opcode == 16 && frame.Length == 45) ? Cn115DungeonEntry.Parse(body) : ((Cn115DungeonEntry?)null));
			RubyCurseRun rubyCurseRun;
			RubyCurseBattle battle;
			ushort num3;
			checked
			{
				bool flag4 = cn115DungeonEntry.HasValue && ((object)catalog.FindFloor((int)cn115DungeonEntry.Value.Dungeon) != null || catalog.HiddenDungeons.ContainsKey((int)cn115DungeonEntry.Value.Dungeon));
				if (!flag3 && !flag4)
				{
					return false;
				}
				if (flag4 && cn115DungeonEntry.HasValue)
				{
					Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
					if (valueOrDefault.Quest == 0 && valueOrDefault.Difficulty == (catalog.FindFloor((int)valueOrDefault.Dungeon)?.Difficulty ?? template((int)valueOrDefault.Dungeon, 0u).Difficulty))
					{
						await Enter(c, (int)valueOrDefault.Dungeon, frame, ct);
						return true;
					}
				}
				if ((object)saved == null)
				{
					return true;
				}
				rubyCurseRun = Owned(c, saved.RunId);
				if (rubyCurseRun.Period != period(Clock.GetUtcNow()))
				{
					await ReconcileAsync(c, ct);
					return true;
				}
				await Advance(c, saved.RunId, ct);
				rubyCurseRun = Owned(c, saved.RunId);
				battle = c.QuestAdventure?.RubyCurse;
				if (battle == null || battle.RunId != saved.RunId || battle.Attempt != rubyCurseRun.Attempt || !battle.EntrySent || !battle.RoomSent)
				{
					return true;
				}
				if (opcode == 42 && frame.Length == 13)
				{
					if (!FreezeReward(rubyCurseRun))
					{
						return true;
					}
					if ((object)runs.Battle(owner, saved.RunId, "exit", new byte[1] { 1 }, (RubyCurseRun r) => r.Close(c.ConnectionId) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) == null)
					{
						return true;
					}
					await Send(c, 1, 42, new byte[1] { 1 }, ct);
					await Return(battle, runs.Find(owner, saved.RunId), ct);
					battles.Remove(saved.RunId);
					return true;
				}
				num3 = opcode;
			}
			bool flag5 = (((uint)(num3 - 69) <= 1u || num3 == 1426) ? true : false);
			if (flag5 && frame.Length == 13 && rubyCurseRun.State == RubyCurseRun.RunState.Cleared && adventure != null)
			{
				await adventure.AcknowledgeSeonCardAsync(c, (ushort)((opcode == 1426) ? 71 : opcode), ct);
				return true;
			}
			if (opcode == 72 && rubyCurseRun.State == RubyCurseRun.RunState.Cleared && body.Length == 16 && body[0] == 1 && body[1] <= 2 && body[2] <= 1 && ((ReadOnlySpan<byte>)body.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
			{
				if (!FreezeReward(rubyCurseRun))
				{
					return true;
				}
				if ((object)runs.Battle(owner, saved.RunId, "exit", new byte[1] { 1 }, (RubyCurseRun r) => r.Close(c.ConnectionId) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) == null)
				{
					return true;
				}
				battle.ExitOption = body[1];
				await Return(battle, runs.Find(owner, saved.RunId), ct);
				battles.Remove(saved.RunId);
				return true;
			}
			if (opcode == 37 && body.Length == 16 && ((ReadOnlySpan<byte>)body.AsSpan()).IndexOfAnyExcept((byte)0) < 0)
			{
				battle.LoadingRequested = true;
				await Advance(c, saved.RunId, ct);
				return true;
			}
			QuestAdventureState state2 = battle.State;
			if (!state2.Loaded || state2.Room != rubyCurseRun.Encounter.Room || state2.Layer != rubyCurseRun.Encounter.Layer)
			{
				return true;
			}
			if (opcode == 43 && body.Length == 24)
			{
				await PickLoot(c, rubyCurseRun, battle, body, ct);
				return true;
			}
			if (rubyCurseRun.State != RubyCurseRun.RunState.Fighting || rubyCurseRun.Dead)
			{
				return true;
			}
			if (opcode != 39)
			{
				goto IL_0df3;
			}
			int num4 = body.Length;
			if (num4 < 88 || num4 > 512 || body.Length % 8 != 0)
			{
				goto IL_0df3;
			}
			await MonsterDied(c, rubyCurseRun, battle, BinaryPrimitives.ReadUInt16LittleEndian(body), ct);
			goto end_IL_018c;
			IL_0df3:
			if (opcode == 45 && body.Length == 128)
			{
				await Move(c, rubyCurseRun, battle, frame, body, ct);
			}
			end_IL_018c:;
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "RUBY", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
		}
		return true;
	}

	private async Task MonsterDied(GameConnectionState c, RubyCurseRun run, RubyCurseBattle battle, ushort actor, CancellationToken ct)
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
		checked
		{
			if (run.Encounter.ActorAlive(room, layer, slot))
			{
				(string, int, bool, int, int, int) key = (battle.RunId, run.Floor, run.Hidden, room, layer, slot);
				if (!pendingLoot.TryGetValue(key, out RubyCurseRun.GroundDrop[] drops))
				{
					uint next = Math.Max(run.DropNext, c.NextOrdinaryDrop);
					byte[][] source = ((state.Profile.DisableDrop || state.CurrentRoom.NonBlockingEntities.Contains(actor)) ? Array.Empty<byte[]>() : (RollGround?.Invoke(state.Profile, record) ?? adventure.RollTotalWarGround(state.Profile, record)));
					source = source.Where((byte[] core) => !catalog.BoxItems.Contains((int)BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)))).ToArray();
					if (LocalRandom.Enabled && !state.Profile.DisableDrop && !state.CurrentRoom.NonBlockingEntities.Contains(actor))
					{
						HashSet<int> honor = catalog.HonorRewards.Select((int[] r) => r[1]).ToHashSet();
						source = source.Where((byte[] core) => !honor.Contains((int)BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)))).ToArray();
						int num = LocalRandom.Honor(catalog, run.Floor, record[13], run.Seed, room, layer, slot);
						if (num > 0)
						{
							byte[][] array = source;
							int num2 = 0;
							byte[][] array2;
							unchecked
							{
								array2 = new byte[1 + array.Length][];
								ReadOnlySpan<byte[]> readOnlySpan = new ReadOnlySpan<byte[]>(array);
								readOnlySpan.CopyTo(new Span<byte[]>(array2).Slice(num2, readOnlySpan.Length));
								num2 += readOnlySpan.Length;
							}
							array2[num2] = inventory.NewGroundState((uint)num, 1u);
							source = array2;
						}
					}
					drops = source.Select((byte[] core) => new RubyCurseRun.GroundDrop(next++, room, layer, slot, core)).ToArray();
					pendingLoot[key] = drops;
					c.NextOrdinaryDrop = next;
				}
				uint monster = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
				string key2 = $"kill:{run.Floor}:{run.Hidden}:{room}:{layer}:{slot}";
				if ((object)runs.Battle(run.Owner, battle.RunId, key2, Encoding.UTF8.GetBytes($"{key2}:{monster}"), (RubyCurseRun r) =>
				{
					if (!r.Kill(c.ConnectionId, battle.Attempt, room, layer, slot, monster))
					{
						return (RubyCurseRunStore.BattleChange?)null;
					}
					if (!state.Profile.DisableDrop)
					{
						r.AddGroundDrops(room, layer, slot, drops);
					}
					SpecialDungeonExperience specialDungeonExperience = adventure.RubyCurseKillExperience(battle, r, record);
					SpecialDungeonEconomy economy = (((object)specialDungeonExperience == null) ? null : new SpecialDungeonEconomy(r.Owner, (uint)storage.Gold(r.Owner.Account, r.Owner.Character), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
					{
						Experience = specialDungeonExperience
					});
					return new RubyCurseRunStore.BattleChange(new byte[1] { 1 }, economy)
					{
						Quests = adventure.RubyCurseQuestPlan(battle, r, record, battle.RunId + ":" + key2)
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
	}

	private async Task PickLoot(GameConnectionState c, RubyCurseRun run, RubyCurseBattle battle, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner owner = run.Owner;
		uint? key = DungeonDropCn115.PickupKey(body);
		RubyCurseRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((RubyCurseRun.GroundDrop d) => d.Key == key && d.Room == battle.State.Room && d.Layer == battle.State.Layer);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(owner.Account, owner.Character);
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(2));
		uint gold = ((num == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(6)) : 0u);
		Cn115Inventory.GroundPickup groundPickup = ((!groundDrop.PickedSlot.HasValue && num != 0) ? inventory.PlanGroundPickup(player, groundDrop.Core) : null);
		if (num != 0 && !groundDrop.PickedSlot.HasValue && (object)groundPickup == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		short slot = groundDrop.PickedSlot ?? groundPickup?.Slot ?? 0;
		byte[] response = adventure.TotalWarPickupBody(groundDrop.Key, checked((ushort)owner.Character), gold, slot);
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, battle.RunId, c.ConnectionId, battle.Attempt, groundDrop.Key, slot, groundPickup, response);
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

	private async Task Move(GameConnectionState c, RubyCurseRun run, RubyCurseBattle battle, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		string key = Operation(c, frame.Span, process + ":move");
		if ((object)counters.FindReceipt(run.Owner.Account, run.Owner.Character, battle.RunId, key, body) != null)
		{
			return;
		}
		QuestAdventureState state = battle.State;
		byte[] prefix = state.CurrentRoom.Map.Prefix;
		int x = body[0];
		int y = body[1];
		bool layer = x == prefix[0] && y == prefix[1];
		if ((object)runs.Battle(run.Owner, battle.RunId, key, body, (RubyCurseRun r) => r.Move(c.ConnectionId, battle.Attempt, x, y, layer) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) == null)
		{
			return;
		}
		int num = x - prefix[0];
		int num2 = y - prefix[1];
		byte? b;
		switch (num)
		{
		case -1:
			if (num2 == 0)
			{
				b = 0;
				break;
			}
			goto default;
		case 1:
			if (num2 == 0)
			{
				b = 1;
				break;
			}
			goto default;
		case 0:
			if (num2 != -1)
			{
				if (num2 == 1)
				{
					b = 3;
					break;
				}
				goto default;
			}
			b = 2;
			break;
		default:
			b = null;
			break;
		}
		byte? entryDirection = b;
		state.EntryDirection = entryDirection;
		battle.Placement = MoveMapCn115.Placement(body);
		state.Loaded = false;
		battle.RoomSent = false;
		battle.LoadingRequested = false;
		battle.DeathsSent.Clear();
		battle.LifeSent = null;
		await Advance(c, battle.RunId, ct);
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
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
			throw new InvalidOperationException("Ruby already attached");
		}
		adventure = engine;
		engine.RubyCurse = this;
	}

	private RubyCurseRun Owned(GameConnectionState c, string id)
	{
		RubyCurseRun rubyCurseRun = runs.Find(Owner(c), id);
		if (rubyCurseRun == null || !rubyCurseRun.Owns(Owner(c), c.ConnectionId))
		{
			throw new InvalidDataException("Ruby connection does not own run");
		}
		return rubyCurseRun;
	}

	private static string Operation(GameConnectionState c, ReadOnlySpan<byte> frame, string prefix)
	{
		return $"{prefix}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(11))}";
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Ruby", ct);
	}

	private async Task Snapshot(GameConnectionState c, CancellationToken ct, bool force = false)
	{
		SpecialDungeonOwner owner = Owner(c);
		string text = period(Clock.GetUtcNow());
		RubyCurseRunStore.AccountView view = runs.Account(owner, text);
		if (c.QuestAdventure == null && (object)counters.Find(owner.Account, owner.Character) == null && view.State.Character(owner.Character).Pending.Length != 0 && (view.State.Boxes.Count < 100 || view.State.Boxes.Contains(-1)))
		{
			string id = TownRun(c, text);
			try
			{
				RubyCurseAccount.Chest[] pending = view.State.Character(owner.Character).Pending;
				foreach (RubyCurseAccount.Chest chest in pending)
				{
					if ((object)runs.Collect(owner, id, $"chest:{chest.Floor}:{chest.HiddenDungeon}:{chest.Index}", JsonSerializer.SerializeToUtf8Bytes(chest), c.ConnectionId, chest, (RubyCurseRun _, RubyCurseAccount _) => new byte[1] { 1 }) == null)
					{
						break;
					}
				}
			}
			finally
			{
				CloseTown(c, id);
			}
			view = runs.Account(owner, text);
		}
		(long Character, string week, long Revision) stamp = (Character: owner.Character, week: text, Revision: view.Revision);
		if (!force && views.TryGetValue(c.ConnectionId, out (long, string, long) value))
		{
			(long, string, long) tuple = value;
			(long, string, long) tuple2 = stamp;
			if (tuple.Item1 == tuple2.Item1 && tuple.Item2 == tuple2.Item2 && tuple.Item3 == tuple2.Item3)
			{
				return;
			}
		}
		if (c.QuestAdventure?.RubyCurse == null)
		{
			await Send(c, 0, 1728, projection.Character(view.State, owner.Character), ct);
			await Send(c, 0, 1729, projection.Town(view.State, owner.Character), ct);
		}
		await Send(c, 0, 1730, projection.Account(view.State, 0), ct);
		views[c.ConnectionId] = stamp;
	}

	private string TownRun(GameConnectionState c, string week)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		if ((object)savedSpecialDungeon != null)
		{
			if (savedSpecialDungeon.Content != "ruby-curse")
			{
				throw new InvalidDataException("Another expedition owns character");
			}
			RubyCurseRun rubyCurseRun = Owned(c, savedSpecialDungeon.RunId);
			if (rubyCurseRun.State != RubyCurseRun.RunState.Town || rubyCurseRun.Period != week)
			{
				throw new InvalidDataException("Ruby is not in town");
			}
			return savedSpecialDungeon.RunId;
		}
		CharacterRecord characterRecord = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		RubyCurseRun rubyCurseRun2 = new RubyCurseRun(catalog, specialDungeonOwner, week, c.ConnectionId)
		{
			Return = checked(new RubyCurseRun.ReturnTown((ushort)(c.QuestTownId ?? characterRecord.TownId), (byte)(c.QuestTownId.HasValue ? c.QuestTownArea : characterRecord.AreaId), c.QuestTownId.HasValue ? c.QuestTownX : characterRecord.X, c.QuestTownId.HasValue ? c.QuestTownY : characterRecord.Y))
		};
		if ((object)runs.Create(rubyCurseRun2, "create", new byte[1] { 1 }) == null)
		{
			throw new InvalidDataException("Ruby creation conflict");
		}
		return rubyCurseRun2.Id.ToString("N");
	}

	private void CloseTown(GameConnectionState c, string id)
	{
		RubyCurseRun rubyCurseRun = runs.Find(Owner(c), id);
		if (rubyCurseRun == null || rubyCurseRun.State != RubyCurseRun.RunState.Town || (object)runs.Battle(Owner(c), id, "town-close", new byte[1] { 1 }, (RubyCurseRun r) => r.Close(c.ConnectionId) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) != null)
		{
			return;
		}
		throw new InvalidDataException("Ruby town close conflict");
	}

	public async Task HandleAccountAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		bool flag = !Live(c) || frame.Length < 13;
		if (!flag)
		{
			ushort num = opcode;
			flag = (num != 1720 && num != 1876) || 1 == 0;
		}
		if (flag)
		{
			return;
		}
		string town = null;
		try
		{
			byte[] array = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			int[] array2 = ((opcode == 1720) ? RubyCurseCn115.ParseClaim(array) : RubyCurseCn115.ParseCompound(array));
			SpecialDungeonOwner owner = Owner(c);
			string week = period(Clock.GetUtcNow());
			if (c.QuestDungeonMenu || (c.QuestAdventure != null && c.QuestAdventure.RubyCurse == null))
			{
				return;
			}
			if (array2.Length == 0)
			{
				await Snapshot(c, ct, force: true);
				return;
			}
			(long, long, ushort, ushort) key = (c.ConnectionId, owner.Character, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
			if (replies.TryGetValue(key, out AccountReply cached))
			{
				if (!((ReadOnlySpan<byte>)cached.Identity.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
				{
					throw new InvalidDataException("Ruby request sequence reused with different content");
				}
				if (cached.Response[0] == 1 && opcode == 1720)
				{
					await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
				}
				await Snapshot(c, ct, force: true);
				await Send(c, 1, opcode, (cached.Week == week) ? cached.Response : new byte[3]
				{
					0,
					(byte)FailureCode,
					(byte)(FailureCode >> 8)
				}, ct);
				return;
			}
			bool flag2 = views.TryGetValue(c.ConnectionId, out var view) && view.Character == owner.Character && view.Period == week;
			string text = c.QuestAdventure?.RubyCurse?.RunId;
			if (text != null && Owned(c, text).Period != week)
			{
				flag2 = false;
			}
			if (flag2 && text == null)
			{
				string text2;
				town = (text2 = TownRun(c, week));
				text = text2;
			}
			SpecialDungeonCommitResult specialDungeonCommitResult = null;
			string key2 = Operation(c, frame.Span, $"{process}:account:{opcode}");
			if (flag2 && text != null)
			{
				specialDungeonCommitResult = ((opcode == 1720) ? runs.Claim(owner, text, key2, array, c.ConnectionId, view.Revision, array2, (int[] items) => awards.Quote(owner, week, view.Revision, items, Clock.GetUtcNow()), (RubyCurseRun _, RubyCurseAccount _) => new byte[1] { 1 }) : runs.Compound(owner, text, key2, array, c.ConnectionId, view.Revision, array2, (RubyCurseRun _, RubyCurseAccount _) => new byte[1] { 1 }));
			}
			byte[] response = (((object)specialDungeonCommitResult != null) ? new byte[1] { 1 } : new byte[3]
			{
				0,
				(byte)FailureCode,
				(byte)(FailureCode >> 8)
			});
			if (replies.Count >= 512)
			{
				replies.Remove(replies.Keys.First());
			}
			replies[key] = new AccountReply(week, array.ToArray(), response);
			if (town != null)
			{
				CloseTown(c, town);
				town = null;
			}
			if ((object)specialDungeonCommitResult != null && opcode == 1720)
			{
				await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
			}
			await Snapshot(c, ct, force: true);
			await Send(c, 1, opcode, response, ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "RUBY", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
		}
		finally
		{
			if (town != null)
			{
				CloseTown(c, town);
			}
		}
	}

	private async Task Enter(GameConnectionState c, int requested, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (adventure == null)
		{
			return;
		}
		string text = period(Clock.GetUtcNow());
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		bool flag = c.QuestAdventure?.RubyCurse != null;
		string id;
		if (flag)
		{
			id = c.QuestAdventure.RubyCurse.RunId;
			RubyCurseRun rubyCurseRun = Owned(c, id);
			if (rubyCurseRun.Period != text)
			{
				return;
			}
			if (rubyCurseRun.State == RubyCurseRun.RunState.Cleared && !rubyCurseRun.RewardCommitted)
			{
				if (!FreezeReward(rubyCurseRun))
				{
					return;
				}
				rubyCurseRun = Owned(c, id);
			}
			requested = projection.ResolvePortal(rubyCurseRun, runs.Account(specialDungeonOwner, text).State, requested);
			if (requested == 0)
			{
				return;
			}
		}
		else
		{
			id = TownRun(c, text);
		}
		try
		{
			SpecialDungeonEconomy payment = admission.Quote(c, requested, flag, Clock.GetUtcNow());
			uint num = checked((uint)Random.Shared.NextInt64(4294967295L));
			QuestAdventureProfile profile = template(requested, num);
			string key = Operation(c, frame.Span, process + ":enter");
			if ((object)runs.Enter(specialDungeonOwner, id, key, frame.ToArray(), c.ConnectionId, profile, num, payment, (RubyCurseRun _, RubyCurseAccount _) => new byte[1] { 1 }) == null)
			{
				throw new InvalidDataException("Ruby admission conflict");
			}
		}
		finally
		{
			if (!flag)
			{
				CloseTown(c, id);
			}
		}
		battles.Remove(id);
		c.QuestAdventure = null;
		pendingEntries[id] = (specialDungeonOwner, c);
		StartTimer();
		await inventory.SendBagsAsync(c, characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character), ct);
		await Advance(c, id, ct);
	}

	private void StartTimer()
	{
		if (OperationGate != null && timer == null)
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
				await OperationGate.WaitAsync(stopping.Token);
				try
				{
					GameConnectionState[] array = battles.Values.Select((RubyCurseBattle b) => b.Connection).Concat(pendingEntries.Values.Select(((SpecialDungeonOwner Owner, GameConnectionState Connection) e) => e.Connection)).Distinct()
						.ToArray();
					GameConnectionState[] array2 = array;
					foreach (GameConnectionState c in array2)
					{
						try
						{
							await ReconcileAsync(c, stopping.Token);
						}
						catch (Exception ex) when (!(ex is OperationCanceledException))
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
		}
		catch (OperationCanceledException) when (stopping.IsCancellationRequested)
		{
		}
	}

	private void Warn(GameConnectionState c, Exception e)
	{
		log.Write(ProtocolLogLevel.Warn, "RUBY", "Committed projection retained: " + e.Message, c.ConnectionId);
	}

	public async ValueTask DisposeAsync()
	{
		await stopping.CancelAsync();
		if (timer != null)
		{
			await timer;
		}
		stopping.Dispose();
	}

	private RubyCurseRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		RubyCurseBattle rubyCurseBattle = state.RubyCurse ?? throw new InvalidDataException("Missing Ruby scene");
		RubyCurseRun rubyCurseRun = Owned(c, rubyCurseBattle.RunId);
		if (rubyCurseRun.State != RubyCurseRun.RunState.Fighting || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || rubyCurseRun.Attempt != rubyCurseBattle.Attempt || state.Room != rubyCurseRun.Encounter.Room || state.Layer != rubyCurseRun.Encounter.Layer)
		{
			throw new InvalidDataException("Ruby life scene changed");
		}
		return rubyCurseRun;
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing Ruby scene");
		RubyCurseRun run = OwnedScene(c, questAdventureState);
		return runs.PrepareBattleUse(run.Owner, questAdventureState.RubyCurse.RunId, (RubyCurseRun r) => r.Owns(run.Owner, c.ConnectionId) && r.Attempt == run.Attempt && !r.Dead);
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		RubyCurseRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Ruby death is not owned");
		}
		if ((object)runs.Battle(run.Owner, state.RubyCurse.RunId, $"death:{run.Attempt}:{death.Generation}", JsonSerializer.SerializeToUtf8Bytes(death), (RubyCurseRun r) => r.Die(c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) == null)
		{
			throw new InvalidDataException("Ruby death conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		RubyCurseRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Ruby revive is not owned");
		}
		return runs.PrepareBattleUse(run.Owner, state.RubyCurse.RunId, (RubyCurseRun r) => r.Revive(c.ConnectionId, run.Attempt, death.Generation));
	}

	public Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		return PublishLife(state.RubyCurse, OwnedScene(c, state), force: false, ct);
	}

	private async Task PublishLife(RubyCurseBattle battle, RubyCurseRun run, bool force, CancellationToken ct)
	{
		if (battle.State.Loaded && run.LifeGeneration != 0)
		{
			DungeonCharacterLife life = new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY);
			battle.State.Life = life;
			if (force || !(battle.LifeSent == life))
			{
				await Send(battle.Connection, 0, 32, CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y), ct);
				battle.LifeSent = life;
			}
		}
	}

	public Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		return ReconcileAsync(c, ct, null);
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct, ActiveSpecialDungeonLookup? activeRuns)
	{
		KeyValuePair<string, (SpecialDungeonOwner, GameConnectionState)>[] array = pendingEntries.Where((KeyValuePair<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> e) => e.Value.Connection == c).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			var (text2, tuple2) = array[num];
			if (Live(c) && Owner(c) == tuple2.Item1)
			{
				continue;
			}
			RubyCurseRun rubyCurseRun = runs.Find(tuple2.Item1, text2);
			if (rubyCurseRun != null && !rubyCurseRun.Closed && rubyCurseRun.Connection == c.ConnectionId)
			{
				string text3 = $"disconnect:{process}:{c.ConnectionId}:{rubyCurseRun.Attempt}";
				if ((object)runs.Battle(tuple2.Item1, text2, text3, Encoding.UTF8.GetBytes(text3), (RubyCurseRun r) => r.Disconnect(c.ConnectionId) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) == null)
				{
					continue;
				}
			}
			pendingEntries.Remove(text2);
		}
		RubyCurseBattle[] array2 = battles.Values.Where((RubyCurseBattle b) => b.Connection == c).ToArray();
		RubyCurseBattle[] array3 = array2;
		foreach (RubyCurseBattle battle in array3)
		{
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId ?? (-1), c.Session.SelectedCharacterId ?? (-1));
			RubyCurseRun rubyCurseRun2 = runs.Find(owner, battle.RunId);
			if (rubyCurseRun2 != null && rubyCurseRun2.Closed && Live(c))
			{
				await Return(battle, rubyCurseRun2, ct);
				battles.Remove(battle.RunId);
			}
			else
			{
				if (rubyCurseRun2 != null && Live(c))
				{
					continue;
				}
				SpecialDungeonOwner owner2 = battle.Owner;
				rubyCurseRun2 = runs.Find(owner2, battle.RunId);
				if (rubyCurseRun2 != null && !rubyCurseRun2.Closed && rubyCurseRun2.Connection == c.ConnectionId)
				{
					string text4 = $"disconnect:{process}:{c.ConnectionId}:{rubyCurseRun2.Attempt}";
					if ((object)runs.Battle(owner2, battle.RunId, text4, Encoding.UTF8.GetBytes(text4), (RubyCurseRun r) => r.Disconnect(c.ConnectionId) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) == null)
					{
						continue;
					}
				}
				battles.Remove(battle.RunId);
				views.Remove(c.ConnectionId);
				(long, long, ushort, ushort)[] array4 = replies.Keys.Where(((long Connection, long Character, ushort Opcode, ushort Sequence) k) => k.Connection == c.ConnectionId).ToArray();
				foreach ((long, long, ushort, ushort) key in array4)
				{
					replies.Remove(key);
				}
				if (c.QuestAdventure == battle.State)
				{
					c.QuestAdventure = null;
				}
			}
		}
		if (!Live(c) || adventure == null)
		{
			return;
		}
		SpecialDungeonOwner actor = Owner(c);
		ActiveSpecialDungeon saved = counters.FindActive(actor.Account, actor.Character, activeRuns);
		if (saved?.Content == "ruby-curse")
		{
			RubyCurseRun rubyCurseRun3 = runs.Find(actor, saved.RunId);
			if (rubyCurseRun3.Closed || (c.QuestAdventure != null && c.QuestAdventure.RubyCurse?.RunId != saved.RunId))
			{
				return;
			}
			if (!rubyCurseRun3.Owns(actor, c.ConnectionId))
			{
				if (rubyCurseRun3.Connection != 0L)
				{
					return;
				}
				string text5 = $"reconnect:{process}:{c.ConnectionId}:{rubyCurseRun3.Attempt}";
				if ((object)runs.Battle(actor, saved.RunId, text5, Encoding.UTF8.GetBytes(text5), (RubyCurseRun r) => r.Reconnect(actor, c.ConnectionId) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) == null)
				{
					return;
				}
				rubyCurseRun3 = Owned(c, saved.RunId);
			}
			if (rubyCurseRun3.State == RubyCurseRun.RunState.Suspended)
			{
				string text6 = $"resume:{process}:{c.ConnectionId}:{rubyCurseRun3.Attempt}";
				if ((object)runs.Battle(actor, saved.RunId, text6, Encoding.UTF8.GetBytes(text6), (RubyCurseRun r) => r.Resume(c.ConnectionId) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) == null)
				{
					return;
				}
				rubyCurseRun3 = Owned(c, saved.RunId);
			}
			if (rubyCurseRun3.Period != period(Clock.GetUtcNow()))
			{
				if (!FreezeReward(rubyCurseRun3) || (object)runs.Battle(actor, saved.RunId, "period-close", new byte[1] { 1 }, (RubyCurseRun r) => r.Close(c.ConnectionId) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) == null)
				{
					return;
				}
				if (battles.TryGetValue(saved.RunId, out RubyCurseBattle value))
				{
					await Return(value, runs.Find(actor, saved.RunId), ct);
				}
				battles.Remove(saved.RunId);
			}
			else if (rubyCurseRun3.State == RubyCurseRun.RunState.Town)
			{
				CloseTown(c, saved.RunId);
			}
			else
			{
				StartTimer();
				await Advance(c, saved.RunId, ct);
			}
		}
		if (c.QuestAdventure == null && admission.AtGate(c))
		{
			await Snapshot(c, ct);
		}
	}

	private bool FreezeReward(RubyCurseRun run)
	{
		if (run.State != RubyCurseRun.RunState.Cleared || run.RewardCommitted)
		{
			return true;
		}
		RubyCurseAccount state = runs.Account(run.Owner, run.Period).State;
		Random random = new Random((int)(run.Seed ^ 0x524F5554));
		int nextFloor = catalog.RollNextFloor(run.Floor, () => random.Next(100));
		int num = state.Character(run.Owner.Character).Route?.LastHiddenFloor ?? 0;
		int hiddenDungeon = ((!run.Hidden) ? (HiddenSelection?.Invoke(run.Floor, num, run.Seed) ?? LocalRandom.Hidden(catalog, run.Floor, num, run.Seed)) : 0);
		return (object)runs.Reward(run.Owner, run.Id.ToString("N"), $"reward:{run.Floor}:{run.Hidden}", BitConverter.GetBytes(run.Seed), nextFloor, hiddenDungeon, (RubyCurseRun _, RubyCurseAccount _) => new byte[1] { 1 }, (RubyCurseRun r) => awards.QuoteCustom(r, Clock.GetUtcNow())) != null;
	}

	private async Task Advance(GameConnectionState c, string id, CancellationToken ct)
	{
		if (adventure == null || !Live(c))
		{
			return;
		}
		RubyCurseRun run = Owned(c, id);
		RubyCurseRun.RunState state = run.State;
		if ((state != RubyCurseRun.RunState.Fighting && state != RubyCurseRun.RunState.Cleared) || 1 == 0 || !FreezeReward(run))
		{
			return;
		}
		run = Owned(c, id);
		if (run.ActorAttempt != run.Attempt)
		{
			int first = Math.Max(checked((int)run.Owner.Character + 1), c.NextOrdinaryMonster);
			string text = $"actors:{run.Attempt}";
			if ((object)runs.Battle(run.Owner, id, text, Encoding.UTF8.GetBytes(text), (RubyCurseRun r) => r.ReserveActors(c.ConnectionId, first) ? new RubyCurseRunStore.BattleChange(new byte[1] { 1 }) : null) == null)
			{
				return;
			}
			run = Owned(c, id);
		}
		if (!battles.TryGetValue(id, out RubyCurseBattle battle) || battle.Attempt != run.Attempt || battle.Connection != c)
		{
			Dictionary<string, RubyCurseBattle> dictionary = battles;
			RubyCurseBattle value;
			battle = (value = adventure.PrepareRubyCurse(c, run, this));
			dictionary[id] = value;
		}
		pendingEntries.Remove(id);
		Cn115QuestAdventure.RefreshRubyCurse(battle, run);
		RubyCurseAccount account = runs.Account(run.Owner, run.Period).State;
		if (!battle.EntrySent)
		{
			await Send(c, 0, 1728, projection.Character(account, run.Owner.Character, run), ct);
			await Send(c, 0, 1729, projection.Entry(run, account), ct);
			await adventure.EnterRubyCurseAsync(battle, ct);
		}
		else if (!battle.RoomSent)
		{
			await adventure.SendRubyCurseRoomAsync(battle, ct);
		}
		if (battle.LoadingRequested && !battle.State.Loaded)
		{
			await adventure.LoadRubyCurseAsync(battle, ct);
		}
		if (!battle.State.Loaded)
		{
			return;
		}
		await ProjectDeaths(battle, run, ct);
		if (run.State == RubyCurseRun.RunState.Cleared)
		{
			if (!battle.ClearSent)
			{
				if ((object)run.GmMaterials != null)
				{
					await inventory.SendBagsAsync(c, characters.Find(run.Owner.Account, run.Owner.Character), ct);
				}
				await adventure.ClearRubyCurseAsync(battle, ct);
				await Send(c, 0, 1729, projection.Clear(run, account), ct);
				battle.ClearSent = true;
			}
			await CollectChests(battle, run, ct);
		}
		await PublishLife(battle, run, force: false, ct);
		if (battle.QuestsPending)
		{
			await adventure.PublishTayberrsQuests(c, ct);
			battle.QuestsPending = false;
		}
		await Snapshot(c, ct);
	}

	private async Task ProjectDeaths(RubyCurseBattle battle, RubyCurseRun run, CancellationToken ct)
	{
		QuestAdventureState state = battle.State;
		GameConnectionState c = battle.Connection;
		SemiraidEncounter.Death[] pending = run.Encounter.Deaths.Where((SemiraidEncounter.Death d) => d.Room == state.Room && d.Layer == state.Layer && !battle.DeathsSent.Contains(d)).ToArray();
		for (int i = 0; i < pending.Length; i++)
		{
			SemiraidEncounter.Death death = pending[i];
			byte[] array = state.CurrentRoom.Map.Records[death.Slot];
			ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(6));
			ushort owner = checked((ushort)run.Owner.Character);
			List<DungeonDropCn115.Drop> list = (from d in run.GroundDrops
				where d.Room == death.Room && d.Layer == death.Layer && d.MonsterSlot == death.Slot && !d.PickedSlot.HasValue
				select new DungeonDropCn115.Drop(d.Key, d.Core, 0u, owner, owner)).ToList();
			List<RubyCurseAccount.Chest> announced = new List<RubyCurseAccount.Chest>();
			if (i == pending.Length - 1 && run.RewardCommitted)
			{
				RubyCurseAccount.Chest[] pending2 = runs.Account(run.Owner, run.Period).State.Character(run.Owner.Character).Pending;
				foreach (RubyCurseAccount.Chest chest in pending2)
				{
					if (!battle.Chests.TryGetValue(chest, out RubyCurseBattle.ChestView value))
					{
						uint num2 = Math.Max(c.NextOrdinaryDrop, run.DropNext);
						if (((num2 == 0 || num2 == uint.MaxValue) ? 1 : 0) != 0)
						{
							throw new InvalidDataException("Ruby chest object keys exhausted");
						}
						RubyCurseBattle.ChestView chestView = (battle.Chests[chest] = new RubyCurseBattle.ChestView(num2, null));
						value = chestView;
						c.NextOrdinaryDrop = num2 + 1;
					}
					if (!value.CollectAfter.HasValue)
					{
						list.Add(new DungeonDropCn115.Drop(value.Key, inventory.NewGroundState(checked((uint)chest.Item), 1u), 0u, owner, owner));
						announced.Add(chest);
					}
				}
			}
			await adventure.SendTotalWarLootDeath(c, actor, list.ToArray(), array[13] == 3, ct);
			foreach (RubyCurseAccount.Chest item in announced)
			{
				battle.Chests[item] = battle.Chests[item] with
				{
					CollectAfter = Clock.GetUtcNow().AddMilliseconds(2850.0)
				};
			}
			battle.DeathsSent.Add(death);
		}
	}

	private async Task CollectChests(RubyCurseBattle battle, RubyCurseRun run, CancellationToken ct)
	{
		KeyValuePair<RubyCurseAccount.Chest, RubyCurseBattle.ChestView>[] array = battle.Chests.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			var (chest2, chestView2) = array[i];
			DateTimeOffset? collectAfter = chestView2.CollectAfter;
			if (collectAfter.HasValue && !(collectAfter.GetValueOrDefault() > Clock.GetUtcNow()))
			{
				string key = $"chest:{chest2.Floor}:{chest2.HiddenDungeon}:{chest2.Index}";
				if ((object)runs.Collect(run.Owner, battle.RunId, key, JsonSerializer.SerializeToUtf8Bytes(chest2), battle.Connection.ConnectionId, chest2, (RubyCurseRun _, RubyCurseAccount _) => new byte[1] { 1 }) != null)
				{
					battle.Chests.Remove(chest2);
				}
			}
		}
		await Snapshot(battle.Connection, ct);
	}

	private async Task Return(RubyCurseBattle battle, RubyCurseRun run, CancellationToken ct)
	{
		RubyCurseRun.ReturnTown town = run.Return ?? throw new InvalidDataException("Missing Ruby return position");
		CharacterRecord characterRecord = characters.Find(run.Owner.Account, run.Owner.Character);
		if (!characters.SaveLocation(run.Owner.Account, run.Owner.Character, new CharacterLocation(town.Town, town.Area, town.X, town.Y, characterRecord.TownState)))
		{
			throw new InvalidDataException("Ruby return position conflict");
		}
		byte? exitOption = battle.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await adventure.NavigateTayberrsAsync(battle.Connection, valueOrDefault, ct);
		}
		await adventure.ReturnRubyCurseAsync(battle, town, ct);
		await Snapshot(battle.Connection, ct, force: true);
		(string, int, bool, int, int, int)[] array = pendingLoot.Keys.Where(((string Run, int Floor, bool Hidden, int Room, int Layer, int Slot) k) => k.Run == battle.RunId).ToArray();
		foreach ((string, int, bool, int, int, int) key in array)
		{
			pendingLoot.Remove(key);
		}
	}
}
