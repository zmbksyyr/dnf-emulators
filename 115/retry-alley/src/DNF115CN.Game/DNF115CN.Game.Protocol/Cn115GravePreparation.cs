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

public sealed class Cn115GravePreparation(GraveRunStore runs, SqliteSpecialDungeonStore counters, PvfGraveCatalog catalog, Func<int, bool, PvfLegacyRaidScene> template, Cn115GraveAdmission admission, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115ContentRewards rewards, Cn115GraveOptions options, IProtocolLog log) : IAsyncDisposable
{
	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, GraveBattle> battles = new Dictionary<string, GraveBattle>();

	private readonly Dictionary<string, (byte[] Placement, int? Direction)> pendingMoves = new Dictionary<string, (byte[], int?)>();

	private readonly Dictionary<long, byte[]> rosterSent = new Dictionary<long, byte[]>();

	private readonly Dictionary<long, byte[]> bindingsSent = new Dictionary<long, byte[]>();

	private readonly Dictionary<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> pending = new Dictionary<string, (SpecialDungeonOwner, GameConnectionState)>();

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private Cn115QuestAdventure? adventure;

	private bool recovered;

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timer;

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; init; }

	public Cn115SingleDungeonBindings? AccountBindings { get; init; }

	public GmRoomTarget? GmRoomTarget(GameConnectionState c, string direction)
	{
		if (adventure != null && Live(c))
		{
			GraveBattle graveBattle = c.QuestAdventure?.Grave;
			if (graveBattle != null && !(direction != "up"))
			{
				GraveRun graveRun = runs.Find(Owner(c), graveBattle.RunId, Clock.GetUtcNow());
				if (graveRun == null || !graveRun.Owns(Owner(c), c.ConnectionId) || graveRun.Attempt != graveBattle.Attempt || !graveRun.RoomLoaded || graveRun.Stage != graveRun.Cleared || graveRun.PendingFloor || graveRun.Stage == catalog.MaxStage)
				{
					return null;
				}
				PvfGraveCatalog.Cell cell = catalog.StageCell(graveRun.Stage);
				byte[] array = template(graveRun.Stage + 1, graveRun.Bonus).Profile.Rooms[0].Map.Prefix.AsSpan(13, 18).ToArray();
				array[4] = 2;
				array[5] = 5;
				return new GmRoomTarget(0, 0, checked((byte)(cell.Y - 1)), 2, array, Encoding.UTF8.GetBytes($"{graveRun.Stage}:{graveRun.Attempt}:up"));
			}
		}
		return null;
	}

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			GraveBattle battle = c.QuestAdventure?.Grave;
			if (battle != null)
			{
				Owned(c, battle.RunId);
				if ((object)runs.Execute(Owner(c), battle.RunId, target.Receipt, target.Identity, Clock.GetUtcNow(), delegate(GraveRun next)
				{
					if (!next.Move(c.ConnectionId, battle.Attempt, target.X, target.Y, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("GM Grave stage is not cleared");
					}
					return new GraveRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return false;
				}
				pendingMoves[battle.RunId] = (target.Placement.ToArray(), target.Direction);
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
			case 33:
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
			case 1893:
			case 1894:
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
		bool owns = saved?.Content == "grave" || c.QuestAdventure?.Grave != null;
		try
		{
			byte[] body = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			switch (opcode)
			{
			case 33:
				if (owns)
				{
					GraveBattle graveBattle = c.QuestAdventure?.Grave;
					if (graveBattle != null && QuestTriggerCn115.TryParse(body, out var request) && request.Quest == 12476 && request.Value == 0 && request.Mode == 0 && graveBattle.State.Loaded)
					{
						GraveRun graveRun = Owned(c, graveBattle.RunId);
						if (graveRun != null && graveRun.Stage == 0 && graveRun.RoomLoaded && graveRun.State == GraveRun.RunState.Fighting)
						{
							await adventure.CompleteGraveEntrance(c, catalog.EntrancePassive, ct);
						}
					}
				}
				return false;
			case 15:
				if ((object)saved == null && c.QuestAdventure == null && admission.AtGate(c) && Cn115DungeonEntry.IsMenuRequest(body, c.PreviousQuestSettlement?.Id))
				{
					await PublishRoster(c, ct, force: true);
				}
				break;
			}
			Cn115DungeonEntry? cn115DungeonEntry = ((opcode == 16 && frame.Length == 45) ? Cn115DungeonEntry.Parse(body) : ((Cn115DungeonEntry?)null));
			bool flag3 = cn115DungeonEntry.HasValue && cn115DungeonEntry.GetValueOrDefault().Dungeon == catalog.Dungeon;
			if (!owns && !flag3)
			{
				return false;
			}
			if (flag3 && cn115DungeonEntry.HasValue)
			{
				Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
				if (valueOrDefault.Difficulty == catalog.Difficulty && valueOrDefault.Quest == 0)
				{
					if ((object)saved != null)
					{
						GraveRun? graveRun2 = runs.Find(owner, saved.RunId, Clock.GetUtcNow());
						if (graveRun2 == null || graveRun2.State != GraveRun.RunState.Ready)
						{
							goto IL_05f8;
						}
					}
					await Enter(c, checked((int)valueOrDefault.Dungeon), frame, ct);
					return true;
				}
			}
			goto IL_05f8;
			IL_0ed9:
			string id;
			GraveBattle battle;
			if (opcode == 45 && body.Length == 128)
			{
				string key = $"move:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)counters.FindReceipt(owner.Account, owner.Character, id, key, body) != null)
				{
					return true;
				}
				int x = body[0];
				int y = body[1];
				if ((object)runs.Execute(owner, id, key, body, Clock.GetUtcNow(), delegate(GraveRun r)
				{
					if (!r.Move(c.ConnectionId, battle.Attempt, x, y, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Grave door unavailable");
					}
					return new GraveRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return true;
				}
				pendingMoves[id] = (MoveMapCn115.Placement(body), 2);
				await Advance(c, id, ct);
			}
			goto end_IL_01aa;
			IL_05f8:
			if (saved?.Content != "grave")
			{
				return true;
			}
			id = saved.RunId;
			GraveRun graveRun3 = Owned(c, id);
			if (opcode == 42 && frame.Length == 13 && graveRun3.State == GraveRun.RunState.Ready)
			{
				if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(GraveRun r)
				{
					if (!r.Abandon(c.ConnectionId))
					{
						throw new InvalidDataException("Grave entry close changed");
					}
					return new GraveRunStore.Transition(new byte[1] { 1 });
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
			graveRun3 = Owned(c, id);
			battle = c.QuestAdventure?.Grave;
			if (battle == null || battle.RunId != id || battle.Attempt != graveRun3.Attempt || !battle.EntrySent || !battle.RoomSent)
			{
				return true;
			}
			if ((opcode == 1893 && frame.Length == 13) || (opcode == 42 && frame.Length == 13))
			{
				await Finish(battle, opcode, null, ct);
				return true;
			}
			switch (opcode)
			{
			case 1894:
				GraveCn115.ParseResultRequest(body);
				await Finish(battle, opcode, null, ct);
				return true;
			case 72:
				if (graveRun3.State == GraveRun.RunState.Finished && graveRun3.ResultCommitted && body.Length == 16 && body[0] == 1 && body[1] <= 2 && body[2] == 1 && ((ReadOnlySpan<byte>)body.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
				{
					await Finish(battle, opcode, body[1], ct);
					return true;
				}
				break;
			}
			if (opcode == 37 && body.Length == 16 && ((ReadOnlySpan<byte>)body.AsSpan()).IndexOfAnyExcept((byte)0) < 0)
			{
				battle.LoadingRequested = true;
				await Advance(c, id, ct);
				return true;
			}
			QuestAdventureState state = battle.State;
			if (!state.Loaded || state.Room != graveRun3.Encounter.Room || graveRun3.State != GraveRun.RunState.Fighting || graveRun3.Dead)
			{
				return true;
			}
			if (opcode != 39)
			{
				goto IL_0ed9;
			}
			int num = body.Length;
			if (num < 88 || num > 512 || body.Length % 8 != 0)
			{
				goto IL_0ed9;
			}
			ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(body);
			byte[][] records = state.CurrentRoom.Map.Records;
			int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
			if (slot < 0)
			{
				return true;
			}
			if (graveRun3.Encounter.ActorAlive(state.Room, -1, slot))
			{
				uint monster = BinaryPrimitives.ReadUInt32LittleEndian(records[slot].AsSpan(8));
				string key2 = $"kill:{graveRun3.Stage}:{slot}";
				if ((object)runs.Execute(owner, id, key2, Encoding.UTF8.GetBytes($"{key2}:{monster}"), Clock.GetUtcNow(), delegate(GraveRun r)
				{
					if (!r.Kill(c.ConnectionId, battle.Attempt, slot, monster, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Grave death changed");
					}
					return new GraveRunStore.Transition(new byte[1] { 1 })
					{
						Quests = adventure.GraveQuestPlan(r, monster, id + ":" + key2, r.Stage == catalog.MaxStage)
					};
				}) == null)
				{
					return true;
				}
				battle.QuestsPending = true;
			}
			await Advance(c, id, ct);
			end_IL_01aa:;
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "GRAVE", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
		}
		return true;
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
			throw new InvalidOperationException("Grave already attached");
		}
		adventure = engine;
		engine.Grave = this;
	}

	private GraveRun Owned(GameConnectionState c, string id)
	{
		GraveRun graveRun = runs.Find(Owner(c), id, Clock.GetUtcNow());
		if (graveRun == null || !graveRun.Owns(Owner(c), c.ConnectionId))
		{
			throw new InvalidDataException("Grave connection does not own run");
		}
		return graveRun;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		bool flag = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? true : false);
		int num2 = (flag ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Grave", ct);
	}

	private async Task Enter(GameConnectionState c, int dungeon, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (adventure == null || !c.QuestDungeonMenu || c.QuestAdventure != null)
		{
			return;
		}
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		DateTimeOffset utcNow = Clock.GetUtcNow();
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		GraveRun graveRun;
		if ((object)savedSpecialDungeon == null)
		{
			uint seed = (uint)Random.Shared.NextInt64();
			CharacterRecord characterRecord = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
			if (dungeon != catalog.Dungeon)
			{
				throw new InvalidDataException("Grave dungeon selection changed");
			}
			graveRun = new GraveRun(catalog, options, template, specialDungeonOwner, c.ConnectionId, new GraveRun.ReturnTown(c.QuestTownId ?? characterRecord.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : characterRecord.AreaId, c.QuestTownId.HasValue ? c.QuestTownX : characterRecord.X, c.QuestTownId.HasValue ? c.QuestTownY : characterRecord.Y), c.Cn115ServerNo, c.Cn115ChannelNo, GraveRun.Week(utcNow), seed);
			admission.Validate(c, graveRun);
			admission.CheckRoster(graveRun, utcNow);
			string key = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if ((object)runs.Create(specialDungeonOwner, graveRun, key, frame.ToArray(), new byte[1] { 1 }, utcNow) == null)
			{
				throw new InvalidDataException("Grave creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "grave")
			{
				throw new InvalidDataException("Another expedition owns character");
			}
			graveRun = Owned(c, savedSpecialDungeon.RunId);
			if (graveRun.State != GraveRun.RunState.Ready)
			{
				throw new InvalidDataException("Grave entry changed");
			}
		}
		string id = graveRun.Id.ToString("N");
		active[id] = specialDungeonOwner;
		pending[id] = (specialDungeonOwner, c);
		admission.Validate(c, graveRun);
		admission.CheckRoster(graveRun, utcNow);
		if ((object)runs.Admit(specialDungeonOwner, id, c.ConnectionId, utcNow) == null)
		{
			throw new InvalidDataException("Grave admission conflict");
		}
		await PublishAccountBindings(c, ct);
		StartTimer();
		await Advance(c, id, ct);
	}

	private void Warn(GameConnectionState c, Exception e)
	{
		log.Write(ProtocolLogLevel.Warn, "GRAVE", "Committed projection retained: " + e.Message, c.ConnectionId);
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
					SettleActive();
					GameConnectionState[] array = battles.Values.Select((GraveBattle b) => b.Connection).Concat(pending.Values.Select<(SpecialDungeonOwner, GameConnectionState), GameConnectionState>(((SpecialDungeonOwner Owner, GameConnectionState Connection) p) => p.Connection)).Distinct()
						.ToArray();
					foreach (GameConnectionState c in array)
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

	public async ValueTask DisposeAsync()
	{
		await stopping.CancelAsync();
		if (timer != null)
		{
			await timer;
		}
		stopping.Dispose();
	}

	private GraveRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		GraveBattle graveBattle = state.Grave ?? throw new InvalidDataException("Missing Grave scene");
		GraveRun graveRun = Owned(c, graveBattle.RunId);
		if (graveRun.State != GraveRun.RunState.Fighting || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || graveRun.Attempt != graveBattle.Attempt || state.Room != graveRun.Encounter.Room || state.Layer != graveRun.Encounter.Layer)
		{
			throw new InvalidDataException("Grave life scene changed");
		}
		return graveRun;
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		throw new InvalidDataException("Current Grave maps forbid consumable items");
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		GraveRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Grave death is not owned");
		}
		if ((object)runs.Execute(run.Owner, state.Grave.RunId, $"death:{run.Attempt}:{death.Generation}", JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), delegate(GraveRun r)
		{
			if (!r.Die(c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("Grave death changed");
			}
			return new GraveRunStore.Transition(new byte[1] { 1 });
		}) == null)
		{
			throw new InvalidDataException("Grave death conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		throw new InvalidDataException("Current Grave floors forbid resurrection coins");
	}

	public Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		return PublishLife(state.Grave, Owned(c, state.Grave.RunId), force: false, ct);
	}

	private async Task PublishLife(GraveBattle battle, GraveRun run, bool force, CancellationToken ct)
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

	public void Recover()
	{
		if (!recovered)
		{
			if (adventure == null)
			{
				throw new InvalidOperationException("Grave composition incomplete");
			}
			GraveRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
			foreach (GraveRun graveRun in array)
			{
				active[graveRun.Id.ToString("N")] = graveRun.Owner;
			}
			recovered = true;
			StartTimer();
		}
	}

	private void SettleActive()
	{
		DateTimeOffset now = Clock.GetUtcNow();
		KeyValuePair<string, SpecialDungeonOwner>[] array = active.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<string, SpecialDungeonOwner> keyValuePair = array[i];
			var (text2, actor) = keyValuePair;
			try
			{
				GraveRun graveRun = runs.Find(actor, text2, now);
				if (graveRun == null || graveRun.Closed)
				{
					active.Remove(text2);
					continue;
				}
				if (!graveRun.PendingFloor)
				{
					goto IL_00c1;
				}
				if ((object)runs.ClaimFloor(actor, text2, graveRun.Cleared, rewards, now) == null)
				{
					continue;
				}
				graveRun = runs.Find(actor, text2, now);
				goto IL_00c1;
				IL_0179:
				if (graveRun.State == GraveRun.RunState.Finished && !graveRun.ResultCommitted)
				{
					runs.ClaimResult(actor, text2, rewards, now);
				}
				goto end_IL_0045;
				IL_00c1:
				if (!graveRun.Settle(now))
				{
					goto IL_0179;
				}
				string text3 = $"settle:{graveRun.Attempt}:{graveRun.End}";
				if ((object)runs.Execute(actor, text2, text3, Encoding.UTF8.GetBytes(text3), now, delegate(GraveRun r)
				{
					r.Settle(now);
					return new GraveRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					continue;
				}
				graveRun = runs.Find(actor, text2, now);
				goto IL_0179;
				end_IL_0045:;
			}
			catch (Exception ex) when (!(ex is OperationCanceledException))
			{
				log.Write(ProtocolLogLevel.Warn, "GRAVE", "Pending settlement retained: " + ex.Message);
			}
		}
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		if (!Live(c))
		{
			rosterSent.Remove(c.ConnectionId);
			bindingsSent.Remove(c.ConnectionId);
		}
		KeyValuePair<string, (SpecialDungeonOwner, GameConnectionState)>[] array = pending.Where<KeyValuePair<string, (SpecialDungeonOwner, GameConnectionState)>>((KeyValuePair<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> p) => p.Value.Connection == c).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<string, (SpecialDungeonOwner, GameConnectionState)> keyValuePair = array[num];
			var (text2, tuple2) = keyValuePair;
			if ((!Live(c) || !(Owner(c) == tuple2.Item1)) && Disconnect(tuple2.Item1, text2, c.ConnectionId))
			{
				pending.Remove(text2);
			}
		}
		GraveBattle[] array2 = battles.Values.Where((GraveBattle graveBattle) => graveBattle.Connection == c).ToArray();
		foreach (GraveBattle b in array2)
		{
			if (Live(c) && Owner(c) == b.Owner)
			{
				GraveRun graveRun = runs.Find(b.Owner, b.RunId, Clock.GetUtcNow());
				if (graveRun != null && graveRun.Closed)
				{
					await Return(b, graveRun, ct);
					battles.Remove(b.RunId);
				}
			}
			else if (Disconnect(b.Owner, b.RunId, c.ConnectionId))
			{
				battles.Remove(b.RunId);
				if (c.QuestAdventure == b.State)
				{
					c.QuestAdventure = null;
				}
			}
		}
		SettleActive();
		if (!Live(c) || adventure == null)
		{
			return;
		}
		SpecialDungeonOwner owner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		if (savedSpecialDungeon?.Content != "grave")
		{
			if ((object)savedSpecialDungeon == null && c.QuestAdventure == null)
			{
				await PublishRoster(c, ct);
			}
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		GraveRun graveRun2 = runs.Find(owner, savedSpecialDungeon.RunId, now);
		if (graveRun2.Closed || graveRun2.Server != c.Cn115ServerNo || graveRun2.Channel != c.Cn115ChannelNo || (c.QuestAdventure != null && c.QuestAdventure.Grave?.RunId != savedSpecialDungeon.RunId))
		{
			return;
		}
		active[savedSpecialDungeon.RunId] = owner;
		if (!graveRun2.Owns(owner, c.ConnectionId))
		{
			if (graveRun2.Connection != 0L)
			{
				return;
			}
			string text3 = $"reconnect:{process}:{c.ConnectionId}:{graveRun2.Attempt}:{graveRun2.DisconnectedAt?.UtcTicks}";
			if ((object)runs.Execute(owner, savedSpecialDungeon.RunId, text3, Encoding.UTF8.GetBytes(text3), now, delegate(GraveRun r)
			{
				if (!r.Reconnect(owner, c.ConnectionId, now))
				{
					throw new InvalidDataException("Grave reconnect expired");
				}
				return new GraveRunStore.Transition(new byte[1] { 1 });
			}) == null)
			{
				return;
			}
		}
		StartTimer();
		await Advance(c, savedSpecialDungeon.RunId, ct);
	}

	private bool Disconnect(SpecialDungeonOwner owner, string id, long connection)
	{
		DateTimeOffset now = Clock.GetUtcNow();
		GraveRun graveRun = runs.Find(owner, id, now);
		if (graveRun == null || graveRun.Closed || graveRun.Connection != connection)
		{
			return true;
		}
		string text = $"disconnect:{process}:{connection}:{graveRun.Attempt}";
		return (object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, delegate(GraveRun r)
		{
			if (!r.Disconnect(connection, now))
			{
				throw new InvalidDataException("Grave disconnect changed");
			}
			return new GraveRunStore.Transition(new byte[1] { 1 });
		}) != null;
	}

	private async Task Advance(GameConnectionState c, string id, CancellationToken ct)
	{
		if (adventure == null || !Live(c))
		{
			return;
		}
		SettleActive();
		GraveRun run = Owned(c, id);
		SpecialDungeonOwner owner = run.Owner;
		active[id] = owner;
		GraveRun.RunState state = run.State;
		if ((state != GraveRun.RunState.Fighting && state != GraveRun.RunState.Finished) || 1 == 0)
		{
			return;
		}
		checked
		{
			if (run.ActorAttempt != run.Attempt)
			{
				int first = Math.Max(run.ActorNext, Math.Max((int)owner.Character + 1, c.NextOrdinaryMonster));
				string text = $"actors:{run.Attempt}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(GraveRun r)
				{
					if (!r.ReserveActors(first))
					{
						throw new InvalidDataException("Grave actor reservation failed");
					}
					return new GraveRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return;
				}
				run = Owned(c, id);
			}
			if (!battles.TryGetValue(id, out GraveBattle battle) || battle.Attempt != run.Attempt || battle.Connection != c)
			{
				battles[id] = (battle = adventure.PrepareGrave(c, run, this));
			}
			if (pendingMoves.Remove(id, out (byte[], int?) value))
			{
				battle.EntrySent = true;
				battle.Placement = value.Item1;
				QuestAdventureState state2 = battle.State;
				int? item = value.Item2;
				byte? entryDirection;
				if (item.HasValue)
				{
					int valueOrDefault = item.GetValueOrDefault();
					entryDirection = (byte)valueOrDefault;
				}
				else
				{
					entryDirection = null;
				}
				state2.EntryDirection = entryDirection;
			}
			pending.Remove(id);
			Cn115QuestAdventure.RefreshGrave(battle, run);
			if (!battle.EntrySent)
			{
				await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
				await adventure.EnterGraveAsync(battle, ct);
			}
			else if (!battle.RoomSent)
			{
				await adventure.SendGraveRoomAsync(battle, ct);
			}
			if (battle.LoadingRequested && !battle.State.Loaded)
			{
				if (!run.RoomLoaded)
				{
					string text2 = $"load:{run.Attempt}";
					if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), delegate(GraveRun r)
					{
						if (!r.Load(c.ConnectionId, battle.Attempt, Clock.GetUtcNow()))
						{
							throw new InvalidDataException("Grave load changed");
						}
						return new GraveRunStore.Transition(new byte[1] { 1 });
					}) == null)
					{
						return;
					}
					run = Owned(c, id);
				}
				await adventure.LoadGraveAsync(battle, ct);
			}
			if (!battle.State.Loaded)
			{
				return;
			}
			foreach (SemiraidEncounter.Death death in run.Encounter.Deaths.Where((SemiraidEncounter.Death d) => d.Room == battle.State.Room && !battle.DeathsSent.Contains(d)))
			{
				byte[] array = battle.State.CurrentRoom.Map.Records[death.Slot];
				ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(6));
				await adventure.SendTotalWarLootDeath(c, actor, Array.Empty<DungeonDropCn115.Drop>(), array[13] == 3, ct);
				battle.DeathsSent.Add(death);
			}
			if (run.Stage > 0 && run.Cleared == run.Stage && !run.PendingFloor && !battle.RewardSent)
			{
				await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
				await PublishFloor(c, run, run.Floors[^1].Granted, ct);
				battle.RewardSent = true;
			}
			if (run.State == GraveRun.RunState.Finished && run.ResultCommitted)
			{
				battle.State.Settled = true;
			}
			await PublishLife(battle, run, force: false, ct);
			if (battle.QuestsPending)
			{
				await adventure.PublishTayberrsQuests(c, ct);
				battle.QuestsPending = false;
			}
		}
	}

	private async Task Return(GraveBattle battle, GraveRun run, CancellationToken ct)
	{
		SpecialDungeonOwner owner = run.Owner;
		CharacterRecord characterRecord = characters.Find(owner.Account, owner.Character);
		GraveRun.ReturnTown town = run.Town;
		if (!characters.SaveLocation(owner.Account, owner.Character, new CharacterLocation(town.Town, town.Area, town.X, town.Y, characterRecord.TownState)))
		{
			throw new InvalidDataException("Grave return conflict");
		}
		byte? exitOption = battle.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await adventure.NavigateTayberrsAsync(battle.Connection, valueOrDefault, ct);
		}
		await adventure.ReturnGraveAsync(battle, town, ct);
		pending.Remove(battle.RunId);
		pendingMoves.Remove(battle.RunId);
		active.Remove(battle.RunId);
		await PublishRoster(battle.Connection, ct, force: true);
	}

	private async Task PublishAccountBindings(GameConnectionState c, CancellationToken ct, bool force = false)
	{
		if (AccountBindings != null)
		{
			SpecialDungeonOwner owner = Owner(c);
			DateTimeOffset now = Clock.GetUtcNow();
			AccountSingleDungeonCn115.Bound[] rows = (from r in AccountBindings.Bound(owner.Account, now, (PvfSingleDungeonCatalog.Group g) => (!g.Dungeons.Contains(catalog.Dungeon)) ? null : runs.Roster(owner.Account, GraveRun.Week(now)))
				select (Group: r.Group, Player: characters.Find(owner.Account, r.Character)) into r
				where (object)r.Player != null
				select new AccountSingleDungeonCn115.Bound(checked((uint)r.Group), r.Player.NameBytes)).ToArray();
			byte[] body = AccountSingleDungeonCn115.Info(rows);
			if (force || !bindingsSent.TryGetValue(c.ConnectionId, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				await Send(c, 0, 1615, body, ct);
				bindingsSent[c.ConnectionId] = body;
			}
		}
	}

	private async Task PublishRoster(GameConnectionState c, CancellationToken ct, bool force = false)
	{
		await PublishAccountBindings(c, ct, force);
		SpecialDungeonOwner owner = Owner(c);
		string period = GraveRun.Week(Clock.GetUtcNow());
		checked
		{
			GraveCn115.Character[] array = (from p in (from id in runs.Roster(owner.Account, period)
					select characters.Find(owner.Account, id)).OfType<CharacterRecord>()
				select new GraveCn115.Character(p.NameBytes, (byte)runs.Best(new SpecialDungeonOwner(owner.Account, p.Id), period))).ToArray();
			byte[] body = GraveCn115.Info(array, (ushort)runs.Coins(owner.Account, period), options.RosterReservedState);
			if (force || !rosterSent.TryGetValue(c.ConnectionId, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				await Send(c, 0, 2044, body, ct);
				rosterSent[c.ConnectionId] = body;
			}
		}
	}

	internal Task PublishProgressAsync(GraveBattle battle, CancellationToken ct)
	{
		return PublishFloor(battle.Connection, Owned(battle.Connection, battle.RunId), Array.Empty<GraveRun.Award>(), ct);
	}

	private Task PublishFloor(GameConnectionState c, GraveRun run, GraveRun.Award[] awards, CancellationToken ct)
	{
		CharacterRecord characterRecord = characters.Find(run.Owner.Account, run.Owner.Character) ?? throw new InvalidDataException("Missing Grave reward owner");
		checked
		{
			return Send(c, 0, 2045, GraveCn115.Clear(characterRecord.NameBytes, (byte)run.Cleared, (byte)runs.Best(run.Owner, run.Period), (ushort)runs.Coins(run.Owner.Account, run.Period), awards.Select((GraveRun.Award r) => unchecked(new GraveCn115.Item((uint)r.Item, (uint)r.Count))).ToArray()), ct);
		}
	}

	private async Task Finish(GraveBattle battle, ushort opcode, byte? exit, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		SpecialDungeonOwner owner = Owner(c);
		string id = battle.RunId;
		GraveRun run = Owned(c, id);
		if (run.PendingFloor || (run.State == GraveRun.RunState.Fighting && (object)runs.Execute(owner, id, "finish", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(GraveRun r)
		{
			if (!r.Finish(c.ConnectionId, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Grave completion changed");
			}
			return new GraveRunStore.Transition(new byte[1] { 1 });
		}) == null))
		{
			return;
		}
		SettleActive();
		run = Owned(c, id);
		if (run.State != GraveRun.RunState.Finished || !run.ResultCommitted)
		{
			return;
		}
		await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
		if (opcode == 1894)
		{
			await Send(c, 1, opcode, GraveCn115.Result(run.RankGrants.Select((GraveRun.Award r) => ((object)r != null) ? new GraveCn115.Item((uint)r.Item, (uint)r.Count) : null).ToArray()), ct);
			battle.State.Settled = true;
		}
		else if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(GraveRun r)
		{
			if (!r.Exit(c.ConnectionId))
			{
				throw new InvalidDataException("Grave exit changed");
			}
			return new GraveRunStore.Transition(new byte[1] { 1 });
		}) != null)
		{
			battle.ExitOption = exit;
			if (opcode != 72)
			{
				await Send(c, 1, opcode, new byte[1] { 1 }, ct);
			}
			await Return(battle, runs.Find(owner, id, Clock.GetUtcNow()), ct);
			battles.Remove(id);
		}
	}
}
