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

public sealed class Cn115GriefPreparation(GriefRunStore runs, SqliteSpecialDungeonStore counters, PvfGriefCatalog catalog, Func<int, PvfLegacyRaidScene> template, Cn115GriefAdmission admission, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115ContentRewards rewards, int disconnectSeconds, IProtocolLog log) : IAsyncDisposable
{
	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, GriefBattle> battles = new Dictionary<string, GriefBattle>();

	private readonly Dictionary<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> pending = new Dictionary<string, (SpecialDungeonOwner, GameConnectionState)>();

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private Cn115QuestAdventure? adventure;

	private bool recovered;

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timer;

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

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
		bool flag3 = savedSpecialDungeon?.Content == "grief" || c.QuestAdventure?.Grief != null;
		try
		{
			byte[] body = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			if (opcode == 15 && (object)savedSpecialDungeon == null && c.QuestAdventure == null && admission.AtGate(c) && adventure != null && Cn115DungeonEntry.IsMenuRequest(body, c.PreviousQuestSettlement?.Id))
			{
				int num = Math.Min(catalog.Floors.Count, runs.Cleared(owner) + 1);
				await adventure.MenuGriefAsync(c, template(num).Profile, num, runs.DailyClears(owner, Clock.GetUtcNow()) > 0, ct);
				return true;
			}
			Cn115DungeonEntry? cn115DungeonEntry = ((opcode == 16 && frame.Length == 45) ? Cn115DungeonEntry.Parse(body) : ((Cn115DungeonEntry?)null));
			int num2;
			if (cn115DungeonEntry.HasValue)
			{
				Cn115DungeonEntry selected = cn115DungeonEntry.GetValueOrDefault();
				num2 = (catalog.Floors.Values.Any((PvfGriefCatalog.Floor f) => f.Dungeon == selected.Dungeon) ? 1 : 0);
			}
			else
			{
				num2 = 0;
			}
			bool flag4 = (byte)num2 != 0;
			if (!flag3 && !flag4)
			{
				return false;
			}
			if (flag4 && cn115DungeonEntry.HasValue)
			{
				Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
				if (valueOrDefault.Difficulty == 0 && valueOrDefault.Quest == 0)
				{
					if ((object)savedSpecialDungeon != null)
					{
						GriefRun griefRun = runs.Find(owner, savedSpecialDungeon.RunId, Clock.GetUtcNow());
						if (griefRun == null || griefRun.State != GriefRun.RunState.Ready)
						{
							goto IL_04eb;
						}
					}
					await Enter(c, checked((int)valueOrDefault.Dungeon), frame, ct);
					return true;
				}
			}
			goto IL_04eb;
			IL_04eb:
			if (savedSpecialDungeon?.Content != "grief")
			{
				return true;
			}
			string id = savedSpecialDungeon.RunId;
			GriefRun griefRun2 = Owned(c, id);
			if (opcode == 42 && frame.Length == 13 && griefRun2.State == GriefRun.RunState.Ready)
			{
				if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), (GriefRun r) =>
				{
					if (!r.Abandon(c.ConnectionId))
					{
						throw new InvalidDataException("Grief entry close changed");
					}
					return new GriefRunStore.Transition(new byte[1] { 1 });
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
			griefRun2 = Owned(c, id);
			GriefBattle battle = c.QuestAdventure?.Grief;
			if (battle == null || battle.RunId != id || battle.Attempt != griefRun2.Attempt || !battle.EntrySent || !battle.RoomSent)
			{
				return true;
			}
			ushort num3 = opcode;
			bool flag5 = (((uint)(num3 - 69) <= 1u || num3 == 1426) ? true : false);
			if (flag5 && frame.Length == 13 && griefRun2.State == GriefRun.RunState.Succeeded && battle.RewardSent && adventure != null)
			{
				await adventure.AcknowledgeSeonCardAsync(c, (ushort)((opcode == 1426) ? 71 : opcode), ct);
				return true;
			}
			if ((opcode == 42 && frame.Length == 13) || (opcode == 72 && griefRun2.State == GriefRun.RunState.Succeeded && body.Length == 16 && body[0] == 1 && body[1] <= 2 && body[2] <= 1 && ((ReadOnlySpan<byte>)body.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0))
			{
				if (griefRun2.State == GriefRun.RunState.Succeeded && !griefRun2.Claimed)
				{
					return true;
				}
				if (!Cn110LegacyAdvancedExitGuardR234.CanExitEarnedResult(griefRun2.State == GriefRun.RunState.Succeeded, battle.RewardSent))
				{
					return true;
				}
				if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), (GriefRun r) =>
				{
					if (!((r.State == GriefRun.RunState.Succeeded) ? r.Exit(c.ConnectionId) : r.Abandon(c.ConnectionId)))
					{
						throw new InvalidDataException("Grief exit changed");
					}
					return new GriefRunStore.Transition(new byte[1] { 1 });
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
			if (!state.Loaded || state.Room != griefRun2.Encounter.Room || griefRun2.State != GriefRun.RunState.Fighting || griefRun2.Dead)
			{
				return true;
			}
			if (opcode == 39)
			{
				int num4 = body.Length;
				if (num4 >= 88 && num4 <= 512 && body.Length % 8 == 0)
				{
					ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(body);
					byte[][] records = state.CurrentRoom.Map.Records;
					int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
					if (slot < 0)
					{
						return true;
					}
					if (griefRun2.Encounter.ActorAlive(state.Room, -1, slot))
					{
						uint monster = BinaryPrimitives.ReadUInt32LittleEndian(records[slot].AsSpan(8));
						string key = $"kill:{state.Room}:{slot}";
						if ((object)runs.Execute(owner, id, key, Encoding.UTF8.GetBytes($"{key}:{monster}"), Clock.GetUtcNow(), (GriefRun r) =>
						{
							if (!r.Kill(c.ConnectionId, battle.Attempt, slot, monster, Clock.GetUtcNow()))
							{
								throw new InvalidDataException("Grief death changed");
							}
							return new GriefRunStore.Transition(new byte[1] { 1 })
							{
								Quests = adventure.GriefQuestPlan(r, monster, id + ":" + key, r.State == GriefRun.RunState.Succeeded)
							};
						}) == null)
						{
							return true;
						}
						battle.QuestsPending = true;
					}
					await Advance(c, id, ct);
				}
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "GRIEF", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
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
			throw new InvalidOperationException("Grief already attached");
		}
		adventure = engine;
		engine.Grief = this;
	}

	private GriefRun Owned(GameConnectionState c, string id)
	{
		GriefRun griefRun = runs.Find(Owner(c), id, Clock.GetUtcNow());
		if (griefRun == null || !griefRun.Owns(Owner(c), c.ConnectionId))
		{
			throw new InvalidDataException("Grief connection does not own run");
		}
		return griefRun;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Grief", ct);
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
		GriefRun griefRun;
		if ((object)savedSpecialDungeon == null)
		{
			uint seed = (uint)Random.Shared.NextInt64();
			CharacterRecord characterRecord = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
			int num = runs.Cleared(specialDungeonOwner);
			if (!catalog.Floors.ContainsKey(num + 1) || !catalog.Floors.Values.Any((PvfGriefCatalog.Floor f) => f.Dungeon == dungeon))
			{
				throw new InvalidDataException("Grief floor selection changed");
			}
			griefRun = new GriefRun(catalog, template(num + 1), specialDungeonOwner, c.ConnectionId, new GriefRun.ReturnTown(c.QuestTownId ?? characterRecord.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : characterRecord.AreaId, c.QuestTownId.HasValue ? c.QuestTownX : characterRecord.X, c.QuestTownId.HasValue ? c.QuestTownY : characterRecord.Y), c.Cn115ServerNo, c.Cn115ChannelNo, disconnectSeconds, num, seed);
			admission.Validate(c, griefRun);
			string key = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if ((object)runs.Create(specialDungeonOwner, griefRun, key, frame.ToArray(), new byte[1] { 1 }, utcNow) == null)
			{
				throw new InvalidDataException("Grief creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "grief")
			{
				throw new InvalidDataException("Another expedition owns character");
			}
			griefRun = Owned(c, savedSpecialDungeon.RunId);
			if (griefRun.State != GriefRun.RunState.Ready || griefRun.Before != runs.Cleared(specialDungeonOwner))
			{
				throw new InvalidDataException("Grief entry changed");
			}
		}
		string text = griefRun.Id.ToString("N");
		active[text] = specialDungeonOwner;
		pending[text] = (specialDungeonOwner, c);
		admission.Validate(c, griefRun);
		Cn115EquipmentPayment.Plan payment = admission.Quote(c, griefRun, utcNow);
		if ((object)runs.Admit(specialDungeonOwner, text, c.ConnectionId, payment, utcNow) == null)
		{
			throw new InvalidDataException("Grief admission conflict");
		}
		StartTimer();
		await Advance(c, text, ct);
	}

	private void Warn(GameConnectionState c, Exception e)
	{
		log.Write(ProtocolLogLevel.Warn, "GRIEF", "Committed projection retained: " + e.Message, c.ConnectionId);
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
						SettleActive();
						GameConnectionState[] array = battles.Values.Select((GriefBattle b) => b.Connection).Concat(pending.Values.Select(((SpecialDungeonOwner Owner, GameConnectionState Connection) p) => p.Connection)).Distinct()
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
					log.Write(ProtocolLogLevel.Error, "GRIEF", "Tick loop exception: " + ex);
				}
			}
		}
		catch (OperationCanceledException) when (stopping.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Error, "GRIEF", "Tick loop terminated unexpectedly: " + ex);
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

	private GriefRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		GriefBattle griefBattle = state.Grief ?? throw new InvalidDataException("Missing Grief scene");
		GriefRun griefRun = Owned(c, griefBattle.RunId);
		if (griefRun.State != GriefRun.RunState.Fighting || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || griefRun.Attempt != griefBattle.Attempt || state.Room != griefRun.Encounter.Room || state.Layer != griefRun.Encounter.Layer)
		{
			throw new InvalidDataException("Grief life scene changed");
		}
		return griefRun;
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing Grief scene");
		GriefRun run = OwnedScene(c, questAdventureState);
		return runs.PrepareBattleUse(run.Owner, questAdventureState.Grief.RunId, Clock.GetUtcNow(), (GriefRun r) => r.Owns(run.Owner, c.ConnectionId) && r.Attempt == run.Attempt && !r.Dead);
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		GriefRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Grief death is not owned");
		}
		if ((object)runs.Execute(run.Owner, state.Grief.RunId, $"death:{run.Attempt}:{death.Generation}", JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (GriefRun r) =>
		{
			if (!r.Die(c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("Grief death changed");
			}
			return new GriefRunStore.Transition(new byte[1] { 1 });
		}) == null)
		{
			throw new InvalidDataException("Grief death conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		throw new InvalidDataException("Current Grief floors forbid resurrection coins");
	}

	public Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		return PublishLife(state.Grief, OwnedScene(c, state), force: false, ct);
	}

	private async Task PublishLife(GriefBattle battle, GriefRun run, bool force, CancellationToken ct)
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
				throw new InvalidOperationException("Grief composition incomplete");
			}
			GriefRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
			foreach (GriefRun griefRun in array)
			{
				active[griefRun.Id.ToString("N")] = griefRun.Owner;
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
			var (text2, actor) = array[i];
			try
			{
				GriefRun griefRun = runs.Find(actor, text2, now);
				if (griefRun == null || griefRun.Closed)
				{
					active.Remove(text2);
					continue;
				}
				if (griefRun.State == GriefRun.RunState.Succeeded && !griefRun.Claimed)
				{
					runs.Claim(actor, text2, rewards, now);
					griefRun = runs.Find(actor, text2, now) ?? griefRun;
				}
				if (griefRun.State == GriefRun.RunState.Succeeded && !griefRun.Claimed)
				{
					continue;
				}
				DateTimeOffset? disconnectedAt = griefRun.DisconnectedAt;
				if (disconnectedAt.HasValue)
				{
					DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
					if (now >= valueOrDefault.AddSeconds(disconnectSeconds) && (object)runs.Execute(actor, text2, "expire", "expire"u8.ToArray(), now, (GriefRun r) =>
					{
						r.Expire(now);
						return new GriefRunStore.Transition(new byte[1] { 1 });
					}) != null)
					{
						active.Remove(text2);
					}
				}
			}
			catch (Exception ex) when (!(ex is OperationCanceledException))
			{
				log.Write(ProtocolLogLevel.Warn, "GRIEF", "Pending settlement retained: " + ex.Message);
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
		GriefBattle[] array2 = battles.Values.Where((GriefBattle griefBattle) => griefBattle.Connection == c).ToArray();
		GriefBattle[] array3 = array2;
		foreach (GriefBattle b in array3)
		{
			if (Live(c) && Owner(c) == b.Owner)
			{
				GriefRun griefRun = runs.Find(b.Owner, b.RunId, Clock.GetUtcNow());
				if (griefRun != null && griefRun.Closed)
				{
					await Return(b, griefRun, ct);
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
		ActiveSpecialDungeon activeSpecialDungeon = counters.FindActive(owner.Account, owner.Character, activeRuns);
		if (activeSpecialDungeon?.Content != "grief")
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		GriefRun griefRun2 = runs.Find(owner, activeSpecialDungeon.RunId, now);
		if (griefRun2.Closed || griefRun2.Server != c.Cn115ServerNo || griefRun2.Channel != c.Cn115ChannelNo || (c.QuestAdventure != null && c.QuestAdventure.Grief?.RunId != activeSpecialDungeon.RunId))
		{
			return;
		}
		active[activeSpecialDungeon.RunId] = owner;
		if (!griefRun2.Owns(owner, c.ConnectionId))
		{
			if (griefRun2.Connection != 0L)
			{
				return;
			}
			string text3 = $"reconnect:{process}:{c.ConnectionId}:{griefRun2.Attempt}:{griefRun2.DisconnectedAt?.UtcTicks}";
			if ((object)runs.Execute(owner, activeSpecialDungeon.RunId, text3, Encoding.UTF8.GetBytes(text3), now, (GriefRun r) =>
			{
				if (!r.Reconnect(owner, c.ConnectionId, now))
				{
					throw new InvalidDataException("Grief reconnect expired");
				}
				return new GriefRunStore.Transition(new byte[1] { 1 });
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
		GriefRun griefRun = runs.Find(owner, id, now);
		if (griefRun == null || griefRun.Closed || griefRun.Connection != connection)
		{
			return true;
		}
		string text = $"disconnect:{process}:{connection}:{griefRun.Attempt}";
		return (object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (GriefRun r) =>
		{
			if (!r.Disconnect(connection, now))
			{
				throw new InvalidDataException("Grief disconnect changed");
			}
			return new GriefRunStore.Transition(new byte[1] { 1 });
		}) != null;
	}

	private async Task Advance(GameConnectionState c, string id, CancellationToken ct)
	{
		if (adventure == null || !Live(c))
		{
			return;
		}
		SettleActive();
		GriefRun run = Owned(c, id);
		SpecialDungeonOwner owner = run.Owner;
		active[id] = owner;
		GriefRun.RunState state = run.State;
		if (state != GriefRun.RunState.Fighting && state != GriefRun.RunState.Succeeded)
		{
			return;
		}
		if (run.ActorAttempt != run.Attempt)
		{
			int first = Math.Max(run.ActorNext, Math.Max(checked((int)owner.Character + 1), c.NextOrdinaryMonster));
			string text = $"actors:{run.Attempt}";
			if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (GriefRun r) =>
			{
				if (!r.ReserveActors(first))
				{
					throw new InvalidDataException("Grief actor reservation failed");
				}
				return new GriefRunStore.Transition(new byte[1] { 1 });
			}) == null)
			{
				return;
			}
			run = Owned(c, id);
		}
		if (!battles.TryGetValue(id, out GriefBattle battle) || battle.Attempt != run.Attempt || battle.Connection != c)
		{
			battles[id] = (battle = adventure.PrepareGrief(c, run, this));
		}
		pending.Remove(id);
		Cn115QuestAdventure.RefreshGrief(battle, run);
		if (!battle.EntrySent)
		{
			await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
			await adventure.EnterGriefAsync(battle, ct);
		}
		else if (!battle.RoomSent)
		{
			await adventure.SendGriefRoomAsync(battle, ct);
		}
		if (battle.LoadingRequested && !battle.State.Loaded)
		{
			if (run.State == GriefRun.RunState.Fighting)
			{
				string text2 = $"load:{run.Attempt}";
				if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (GriefRun r) =>
				{
					if (!r.Load(c.ConnectionId, battle.Attempt, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Grief load changed");
					}
					return new GriefRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return;
				}
				run = Owned(c, id);
			}
			await adventure.LoadGriefAsync(battle, ct);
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
		if (run.State == GriefRun.RunState.Succeeded && run.Claimed && !battle.RewardSent)
		{
			await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
			await Send(c, 0, 1291, GriefCn115.State(completed: true), ct);
			await Send(c, 0, 1255, GriefCn115.Result(run.ElapsedMilliseconds, run.Floor, run.Rewards.Select((PvfGriefCatalog.Reward r) => new GriefCn115.Reward((uint)r.Item, (uint)r.Count)).ToArray()), ct);
			battle.RewardSent = true;
			battle.State.Settled = true;
			await adventure.NotifyCn110ContentCompletionAsync(c, owner.Account, owner.Character, battle.State, "grief", ct);
		}
		await PublishLife(battle, run, force: false, ct);
		if (battle.QuestsPending)
		{
			await adventure.PublishTayberrsQuests(c, ct);
			battle.QuestsPending = false;
		}
	}

	private async Task Return(GriefBattle battle, GriefRun run, CancellationToken ct)
	{
		SpecialDungeonOwner owner = run.Owner;
		CharacterRecord characterRecord = characters.Find(owner.Account, owner.Character);
		GriefRun.ReturnTown town = run.Town;
		if (!characters.SaveLocation(owner.Account, owner.Character, new CharacterLocation(town.Town, town.Area, town.X, town.Y, characterRecord.TownState)))
		{
			throw new InvalidDataException("Grief return conflict");
		}
		byte? exitOption = battle.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await adventure.NavigateTayberrsAsync(battle.Connection, valueOrDefault, ct);
		}
		await adventure.ReturnGriefAsync(battle, town, ct);
		pending.Remove(battle.RunId);
		active.Remove(battle.RunId);
	}
}
