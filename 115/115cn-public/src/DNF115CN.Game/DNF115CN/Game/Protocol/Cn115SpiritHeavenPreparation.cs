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

public sealed class Cn115SpiritHeavenPreparation(SpiritHeavenRunStore runs, SqliteSpecialDungeonStore counters, PvfSpiritHeavenCatalog catalog, Func<uint, byte, SpiritHeavenScene> template, Cn115SpiritHeavenAdmission admission, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115ContentRewards rewards, int disconnectSeconds, IProtocolLog log) : IAsyncDisposable
{
	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, SpiritHeavenBattle> battles = new Dictionary<string, SpiritHeavenBattle>();

	private readonly Dictionary<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> pending = new Dictionary<string, (SpecialDungeonOwner, GameConnectionState)>();

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private Cn115QuestAdventure? adventure;

	private bool recovered;

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timer;

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			SpiritHeavenBattle battle = c.QuestAdventure?.SpiritHeaven;
			if (battle != null)
			{
				Owned(c, battle.RunId);
				if ((object)runs.Execute(Owner(c), battle.RunId, target.Receipt, target.Identity, Clock.GetUtcNow(), (SpiritHeavenRun next) =>
				{
					if (!next.Move(c.ConnectionId, battle.Attempt, target.X, target.Y, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("GM Spirit Heaven door is unavailable");
					}
					return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return false;
				}
				battle.State.EntryDirection = target.Direction;
				battle.Placement = target.Placement.ToArray();
				battle.State.Loaded = false;
				battle.RoomSent = false;
				battle.LoadingRequested = false;
				battle.DeathsSent.Clear();
				battle.LifeSent = null;
				battle.TimerSent = null;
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
			case 1519:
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
		bool flag3 = savedSpecialDungeon?.Content == "spirit-heaven" || c.QuestAdventure?.SpiritHeaven != null;
		try
		{
			byte[] body = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			if (opcode == 15 && (object)savedSpecialDungeon == null && c.QuestAdventure == null && admission.AtGate(c) && adventure != null && Cn115DungeonEntry.IsMenuRequest(body, c.PreviousQuestSettlement?.Id))
			{
				await adventure.MenuTayberrsAsync(c, template(0u, 0).Scene.Profile, ct);
				return true;
			}
			Cn115DungeonEntry? cn115DungeonEntry = ((opcode == 16 && frame.Length == 45) ? Cn115DungeonEntry.Parse(body) : ((Cn115DungeonEntry?)null));
			bool flag4 = cn115DungeonEntry?.Dungeon == catalog.Dungeon;
			if (!flag3 && !flag4)
			{
				return false;
			}
			if (flag4 && cn115DungeonEntry.HasValue)
			{
				Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
				if (catalog.Difficulties.Contains(valueOrDefault.Difficulty) && valueOrDefault.Quest == 0)
				{
					if ((object)savedSpecialDungeon != null)
					{
						SpiritHeavenRun spiritHeavenRun = runs.Find(owner, savedSpecialDungeon.RunId, Clock.GetUtcNow());
						if (spiritHeavenRun == null || spiritHeavenRun.State != SpiritHeavenRun.RunState.Ready)
						{
							goto IL_04e8;
						}
					}
					await Enter(c, valueOrDefault.Difficulty, frame, ct);
					return true;
				}
			}
			goto IL_04e8;
			IL_0ec4:
			string id;
			QuestAdventureState state;
			SpiritHeavenBattle battle;
			int num;
			if (opcode == 45 && body.Length == 128)
			{
				string key = $"move:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)counters.FindReceipt(owner.Account, owner.Character, id, key, body) != null)
				{
					return true;
				}
				byte[] prefix = state.CurrentRoom.Map.Prefix;
				int x = body[0];
				int y = body[1];
				if ((object)runs.Execute(owner, id, key, body, Clock.GetUtcNow(), (SpiritHeavenRun r) =>
				{
					if (!r.Move(c.ConnectionId, battle.Attempt, x, y, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Spirit Heaven door unavailable");
					}
					return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return true;
				}
				QuestAdventureState questAdventureState = state;
				num = x - prefix[0];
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
				battle.TimerSent = null;
				await Advance(c, id, ct);
			}
			else if (opcode == 1519 && body.Length == 8)
			{
				SpiritHeavenCn115.Report report = SpiritHeavenCn115.ParseReport(body);
				if (report.Passive == 0)
				{
					return true;
				}
				string text = $"pickup:{state.Room}";
				runs.Execute(owner, id, text, Encoding.UTF8.GetBytes($"{text}:{report.Passive}"), Clock.GetUtcNow(), (SpiritHeavenRun r) =>
				{
					if (!r.Pickup(c.ConnectionId, battle.Attempt, report.Passive, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Spirit Heaven pickup unavailable");
					}
					return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
				});
			}
			goto end_IL_0192;
			IL_04e8:
			if (savedSpecialDungeon?.Content != "spirit-heaven")
			{
				return true;
			}
			id = savedSpecialDungeon.RunId;
			SpiritHeavenRun spiritHeavenRun2 = Owned(c, id);
			if (opcode == 42 && frame.Length == 13 && spiritHeavenRun2.State == SpiritHeavenRun.RunState.Ready)
			{
				if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), (SpiritHeavenRun r) =>
				{
					if (!r.Abandon(c.ConnectionId))
					{
						throw new InvalidDataException("Spirit Heaven entry close changed");
					}
					return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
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
			spiritHeavenRun2 = Owned(c, id);
			battle = c.QuestAdventure?.SpiritHeaven;
			if (battle == null || battle.RunId != id || battle.Attempt != spiritHeavenRun2.Attempt || !battle.EntrySent || !battle.RoomSent)
			{
				return true;
			}
			ushort num3 = opcode;
			bool flag5 = (((uint)(num3 - 69) <= 1u || num3 == 1426) ? true : false);
			if (flag5 && frame.Length == 13 && spiritHeavenRun2.State == SpiritHeavenRun.RunState.Succeeded && adventure != null)
			{
				await adventure.AcknowledgeSeonCardAsync(c, (ushort)((opcode == 1426) ? 71 : opcode), ct);
				return true;
			}
			if ((opcode == 42 && frame.Length == 13) || (opcode == 72 && spiritHeavenRun2.State == SpiritHeavenRun.RunState.Succeeded && body.Length == 16 && body[0] == 1 && body[1] <= 2 && body[2] <= 1 && ((ReadOnlySpan<byte>)body.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0))
			{
				if (spiritHeavenRun2.State == SpiritHeavenRun.RunState.Succeeded && !spiritHeavenRun2.Claimed)
				{
					return true;
				}
				if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), (SpiritHeavenRun r) =>
				{
					if (!((r.State == SpiritHeavenRun.RunState.Succeeded) ? r.Exit(c.ConnectionId) : r.Abandon(c.ConnectionId)))
					{
						throw new InvalidDataException("Spirit Heaven exit changed");
					}
					return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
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
			state = battle.State;
			if (!state.Loaded || state.Room != spiritHeavenRun2.Encounter.Room || spiritHeavenRun2.State != SpiritHeavenRun.RunState.Fighting || spiritHeavenRun2.Dead)
			{
				return true;
			}
			if (opcode != 39)
			{
				goto IL_0ec4;
			}
			num = body.Length;
			if (num < 88 || num > 512 || body.Length % 8 != 0)
			{
				goto IL_0ec4;
			}
			ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(body);
			byte[][] records = state.CurrentRoom.Map.Records;
			int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
			if (slot < 0)
			{
				return true;
			}
			if (spiritHeavenRun2.Encounter.ActorAlive(state.Room, -1, slot))
			{
				uint monster = BinaryPrimitives.ReadUInt32LittleEndian(records[slot].AsSpan(8));
				string key2 = $"kill:{state.Room}:{slot}";
				if ((object)runs.Execute(owner, id, key2, Encoding.UTF8.GetBytes($"{key2}:{monster}"), Clock.GetUtcNow(), (SpiritHeavenRun r) =>
				{
					if (!r.Kill(c.ConnectionId, battle.Attempt, state.Room, slot, monster, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Spirit Heaven death changed");
					}
					return new SpiritHeavenRunStore.Transition(new byte[1] { 1 })
					{
						Quests = adventure.SpiritHeavenQuestPlan(r, monster, id + ":" + key2, clear: false)
					};
				}) == null)
				{
					return true;
				}
				battle.QuestsPending = true;
			}
			await Advance(c, id, ct);
			end_IL_0192:;
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "SPIRIT-HEAVEN", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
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
			throw new InvalidOperationException("Spirit Heaven already attached");
		}
		adventure = engine;
		engine.SpiritHeaven = this;
	}

	private SpiritHeavenRun Owned(GameConnectionState c, string id)
	{
		SpiritHeavenRun spiritHeavenRun = runs.Find(Owner(c), id, Clock.GetUtcNow());
		if (spiritHeavenRun == null || !spiritHeavenRun.Owns(Owner(c), c.ConnectionId))
		{
			throw new InvalidDataException("Spirit Heaven connection does not own run");
		}
		return spiritHeavenRun;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Spirit Heaven", ct);
	}

	private async Task Enter(GameConnectionState c, byte difficulty, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (adventure == null || !c.QuestDungeonMenu || c.QuestAdventure != null)
		{
			return;
		}
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		DateTimeOffset now = Clock.GetUtcNow();
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		SpiritHeavenRun spiritHeavenRun;
		if ((object)savedSpecialDungeon == null)
		{
			uint arg = (uint)Random.Shared.NextInt64();
			CharacterRecord characterRecord = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
			spiritHeavenRun = new SpiritHeavenRun(catalog, template(arg, difficulty), specialDungeonOwner, c.ConnectionId, new SpiritHeavenRun.ReturnTown(c.QuestTownId ?? characterRecord.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : characterRecord.AreaId, c.QuestTownId.HasValue ? c.QuestTownX : characterRecord.X, c.QuestTownId.HasValue ? c.QuestTownY : characterRecord.Y), c.Cn115ServerNo, c.Cn115ChannelNo, disconnectSeconds);
			admission.Validate(c, spiritHeavenRun);
			string key = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if ((object)runs.Create(specialDungeonOwner, spiritHeavenRun, key, frame.ToArray(), new byte[1] { 1 }, now) == null)
			{
				throw new InvalidDataException("Spirit Heaven creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "spirit-heaven")
			{
				throw new InvalidDataException("Another expedition owns character");
			}
			spiritHeavenRun = Owned(c, savedSpecialDungeon.RunId);
			if (spiritHeavenRun.State != SpiritHeavenRun.RunState.Ready || spiritHeavenRun.Battle.Plan.Difficulty != difficulty)
			{
				throw new InvalidDataException("Spirit Heaven entry changed");
			}
		}
		string text = spiritHeavenRun.Id.ToString("N");
		active[text] = specialDungeonOwner;
		pending[text] = (specialDungeonOwner, c);
		admission.Validate(c, spiritHeavenRun);
		if ((object)runs.Execute(specialDungeonOwner, text, "entry", "entry"u8.ToArray(), now, (SpiritHeavenRun r) =>
		{
			if (!r.Start(c.ConnectionId, now))
			{
				throw new InvalidDataException("Spirit Heaven start changed");
			}
			return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
		}) == null)
		{
			throw new InvalidDataException("Spirit Heaven admission conflict");
		}
		StartTimer();
		await Advance(c, text, ct);
	}

	private void Warn(GameConnectionState c, Exception e)
	{
		log.Write(ProtocolLogLevel.Warn, "SPIRIT-HEAVEN", "Committed projection retained: " + e.Message, c.ConnectionId);
	}

	private void StartTimer()
	{
		if (OperationGate != null && !stopping.IsCancellationRequested && timer == null)
		{
			timer = Tick();
		}
	}

	private async Task Tick()
	{
		using PeriodicTimer ticks = new PeriodicTimer(TimeSpan.FromMilliseconds(250L), Clock);
		try
		{
			while (await ticks.WaitForNextTickAsync(stopping.Token))
			{
				await OperationGate.WaitAsync(stopping.Token);
				try
				{
					SettleActive();
					GameConnectionState[] array = battles.Values.Select((SpiritHeavenBattle b) => b.Connection).Concat(pending.Values.Select(((SpecialDungeonOwner Owner, GameConnectionState Connection) p) => p.Connection)).Distinct()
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
				catch (Exception ex) when (!(ex is OperationCanceledException && stopping.IsCancellationRequested))
				{
					log.Write(ProtocolLogLevel.Error, "SPIRIT-HEAVEN", "Timer tick failed: " + ex.Message, 0L);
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
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Error, "SPIRIT-HEAVEN", "Timer loop terminated unexpectedly: " + ex.Message, 0L);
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

	private SpiritHeavenRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		SpiritHeavenBattle spiritHeavenBattle = state.SpiritHeaven ?? throw new InvalidDataException("Missing SpiritHeaven scene");
		SpiritHeavenRun spiritHeavenRun = Owned(c, spiritHeavenBattle.RunId);
		if (spiritHeavenRun.State != SpiritHeavenRun.RunState.Fighting || spiritHeavenRun.Battle.ReadyToComplete(Clock.GetUtcNow()) || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || spiritHeavenRun.Attempt != spiritHeavenBattle.Attempt || state.Room != spiritHeavenRun.Encounter.Room || state.Layer != spiritHeavenRun.Encounter.Layer)
		{
			throw new InvalidDataException("SpiritHeaven life scene changed");
		}
		return spiritHeavenRun;
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing SpiritHeaven scene");
		SpiritHeavenRun run = OwnedScene(c, questAdventureState);
		return runs.PrepareBattleUse(run.Owner, questAdventureState.SpiritHeaven.RunId, Clock.GetUtcNow(), (SpiritHeavenRun r) => r.Owns(run.Owner, c.ConnectionId) && r.Attempt == run.Attempt && !r.Dead);
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		SpiritHeavenRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("SpiritHeaven death is not owned");
		}
		if ((object)runs.Execute(run.Owner, state.SpiritHeaven.RunId, $"death:{run.Attempt}:{death.Generation}", JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (SpiritHeavenRun r) =>
		{
			if (!r.Die(c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("SpiritHeaven death changed");
			}
			return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
		}) == null)
		{
			throw new InvalidDataException("SpiritHeaven death conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		SpiritHeavenRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("SpiritHeaven revive is not owned");
		}
		return runs.PrepareBattleUse(run.Owner, state.SpiritHeaven.RunId, Clock.GetUtcNow(), (SpiritHeavenRun r) => r.Revive(c.ConnectionId, run.Attempt, death.Generation));
	}

	public Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		return PublishLife(state.SpiritHeaven, OwnedScene(c, state), force: false, ct);
	}

	private async Task PublishLife(SpiritHeavenBattle battle, SpiritHeavenRun run, bool force, CancellationToken ct)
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
				throw new InvalidOperationException("Spirit Heaven composition incomplete");
			}
			SpiritHeavenRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
			foreach (SpiritHeavenRun spiritHeavenRun in array)
			{
				active[spiritHeavenRun.Id.ToString("N")] = spiritHeavenRun.Owner;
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
			var (id, actor) = array[i];
			try
			{
				SpiritHeavenRun spiritHeavenRun = runs.Find(actor, id, now);
				if (spiritHeavenRun == null || spiritHeavenRun.Closed)
				{
					active.Remove(id);
					continue;
				}
				if (spiritHeavenRun.Battle.Completed || !spiritHeavenRun.Battle.ReadyToComplete(now))
				{
					goto IL_0156;
				}
				if ((object)runs.Execute(actor, id, "finish", "finish"u8.ToArray(), now, (SpiritHeavenRun r) =>
				{
					if (!r.Finish(now))
					{
						throw new InvalidDataException("Spirit Heaven completion changed");
					}
					return new SpiritHeavenRunStore.Transition(new byte[1] { 1 })
					{
						Quests = adventure.SpiritHeavenQuestPlan(r, 0u, id + ":finish", clear: true)
					};
				}) == null)
				{
					continue;
				}
				spiritHeavenRun = runs.Find(actor, id, now);
				if (battles.TryGetValue(id, out SpiritHeavenBattle value))
				{
					value.QuestsPending = true;
				}
				goto IL_0156;
				IL_0156:
				if (spiritHeavenRun.State == SpiritHeavenRun.RunState.Succeeded && !spiritHeavenRun.Claimed)
				{
					runs.Claim(actor, id, rewards, now);
					spiritHeavenRun = runs.Find(actor, id, now) ?? spiritHeavenRun;
				}
				if (spiritHeavenRun.Battle.LoadedAt.HasValue && !(spiritHeavenRun.State == SpiritHeavenRun.RunState.Succeeded && spiritHeavenRun.Claimed))
				{
					continue;
				}
				DateTimeOffset? disconnectedAt = spiritHeavenRun.DisconnectedAt;
				if (disconnectedAt.HasValue)
				{
					DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
					if (now >= valueOrDefault.AddSeconds(disconnectSeconds) && (object)runs.Execute(actor, id, "expire", "expire"u8.ToArray(), now, (SpiritHeavenRun r) =>
					{
						r.Expire(now);
						return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
					}) != null)
					{
						active.Remove(id);
					}
				}
			}
			catch (Exception ex) when (!(ex is OperationCanceledException))
			{
				log.Write(ProtocolLogLevel.Warn, "SPIRIT-HEAVEN", "Pending settlement retained: " + ex.Message);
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
		SpiritHeavenBattle[] array2 = battles.Values.Where((SpiritHeavenBattle spiritHeavenBattle) => spiritHeavenBattle.Connection == c).ToArray();
		SpiritHeavenBattle[] array3 = array2;
		foreach (SpiritHeavenBattle b in array3)
		{
			if (Live(c) && Owner(c) == b.Owner)
			{
				SpiritHeavenRun spiritHeavenRun = runs.Find(b.Owner, b.RunId, Clock.GetUtcNow());
				if (spiritHeavenRun != null && spiritHeavenRun.Closed)
				{
					await Return(b, spiritHeavenRun, ct);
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
		if (activeSpecialDungeon?.Content != "spirit-heaven")
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		SpiritHeavenRun spiritHeavenRun2 = runs.Find(owner, activeSpecialDungeon.RunId, now);
		if (spiritHeavenRun2.Closed || spiritHeavenRun2.Server != c.Cn115ServerNo || spiritHeavenRun2.Channel != c.Cn115ChannelNo || (c.QuestAdventure != null && c.QuestAdventure.SpiritHeaven?.RunId != activeSpecialDungeon.RunId))
		{
			return;
		}
		active[activeSpecialDungeon.RunId] = owner;
		if (!spiritHeavenRun2.Owns(owner, c.ConnectionId))
		{
			if (spiritHeavenRun2.Connection != 0L)
			{
				return;
			}
			string text3 = $"reconnect:{process}:{c.ConnectionId}:{spiritHeavenRun2.Attempt}:{spiritHeavenRun2.DisconnectedAt?.UtcTicks}";
			if ((object)runs.Execute(owner, activeSpecialDungeon.RunId, text3, Encoding.UTF8.GetBytes(text3), now, (SpiritHeavenRun r) =>
			{
				if (!r.Reconnect(owner, c.ConnectionId, now))
				{
					throw new InvalidDataException("Spirit Heaven reconnect expired");
				}
				return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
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
		SpiritHeavenRun spiritHeavenRun = runs.Find(owner, id, now);
		if (spiritHeavenRun == null || spiritHeavenRun.Closed || spiritHeavenRun.Connection != connection)
		{
			return true;
		}
		string text = $"disconnect:{process}:{connection}:{spiritHeavenRun.Attempt}";
		return (object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (SpiritHeavenRun r) =>
		{
			if (!r.Disconnect(connection, now))
			{
				throw new InvalidDataException("Spirit Heaven disconnect changed");
			}
			return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
		}) != null;
	}

	private async Task Advance(GameConnectionState c, string id, CancellationToken ct)
	{
		if (adventure == null || !Live(c))
		{
			return;
		}
		SettleActive();
		SpiritHeavenRun run = Owned(c, id);
		SpecialDungeonOwner owner = run.Owner;
		active[id] = owner;
		SpiritHeavenRun.RunState state = run.State;
		if (state != SpiritHeavenRun.RunState.Fighting && state != SpiritHeavenRun.RunState.Succeeded)
		{
			return;
		}
		if (run.ActorAttempt != run.Attempt)
		{
			int first = Math.Max(run.ActorNext, Math.Max(checked((int)owner.Character + 1), c.NextOrdinaryMonster));
			string text = $"actors:{run.Attempt}";
			if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (SpiritHeavenRun r) =>
			{
				if (!r.ReserveActors(first))
				{
					throw new InvalidDataException("Spirit Heaven actor reservation failed");
				}
				return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
			}) == null)
			{
				return;
			}
			run = Owned(c, id);
		}
		if (!battles.TryGetValue(id, out SpiritHeavenBattle battle) || battle.Attempt != run.Attempt || battle.Connection != c)
		{
			battles[id] = (battle = adventure.PrepareSpiritHeaven(c, run, this));
		}
		pending.Remove(id);
		Cn115QuestAdventure.RefreshSpiritHeaven(battle, run);
		if (!battle.EntrySent)
		{
			await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
			await adventure.EnterSpiritHeavenAsync(battle, ct);
		}
		else if (!battle.RoomSent)
		{
			await adventure.SendSpiritHeavenRoomAsync(battle, ct);
		}
		if (battle.LoadingRequested && !battle.State.Loaded)
		{
			if (!run.Battle.Completed)
			{
				string text2 = $"load:{run.Attempt}:{run.Battle.Visit}";
				if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (SpiritHeavenRun r) =>
				{
					if (!r.Load(c.ConnectionId, battle.Attempt, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Spirit Heaven load changed");
					}
					return new SpiritHeavenRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return;
				}
				run = Owned(c, id);
			}
			await adventure.LoadSpiritHeavenAsync(battle, ct);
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
		int seconds = run.Battle.RemainingSeconds(Clock.GetUtcNow());
		if (!run.Battle.Completed && battle.TimerSent != seconds)
		{
			await Send(c, 0, 1474, SpiritHeavenCn115.Timer((uint)seconds, 0u), ct);
			battle.TimerSent = seconds;
		}
		if (run.State == SpiritHeavenRun.RunState.Succeeded && run.Claimed && !battle.RewardSent)
		{
			await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
			PvfSpiritHeavenCatalog.Reward reward = run.Battle.Reward;
			GameConnectionState c2 = c;
			byte rank = run.Battle.Rank;
			int score = run.Battle.Score;
			IReadOnlyList<SpiritHeavenCn115.Reward> readOnlyList = (((object)reward == null) ? ((IReadOnlyList<SpiritHeavenCn115.Reward>)Array.Empty<SpiritHeavenCn115.Reward>()) : ((IReadOnlyList<SpiritHeavenCn115.Reward>)new _003C_003Ez__ReadOnlySingleElementList<SpiritHeavenCn115.Reward>(new SpiritHeavenCn115.Reward((uint)reward.Item, (uint)reward.Count))));
			await Send(c2, 0, 1477, SpiritHeavenCn115.Result(0, rank, (uint)score, readOnlyList), ct);
			battle.RewardSent = true;
			battle.State.Settled = true;
			await adventure.NotifyCn110ContentCompletionAsync(c, owner.Account, owner.Character, battle.State, "spirit-heaven", ct);
		}
		await PublishLife(battle, run, force: false, ct);
		if (battle.QuestsPending)
		{
			await adventure.PublishTayberrsQuests(c, ct);
			battle.QuestsPending = false;
		}
	}

	private async Task Return(SpiritHeavenBattle battle, SpiritHeavenRun run, CancellationToken ct)
	{
		SpecialDungeonOwner owner = run.Owner;
		CharacterRecord characterRecord = characters.Find(owner.Account, owner.Character);
		SpiritHeavenRun.ReturnTown town = run.Town;
		if (!characters.SaveLocation(owner.Account, owner.Character, new CharacterLocation(town.Town, town.Area, town.X, town.Y, characterRecord.TownState)))
		{
			throw new InvalidDataException("Spirit Heaven return conflict");
		}
		byte? exitOption = battle.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await adventure.NavigateTayberrsAsync(battle.Connection, valueOrDefault, ct);
		}
		await adventure.ReturnSpiritHeavenAsync(battle, town, ct);
		pending.Remove(battle.RunId);
		active.Remove(battle.RunId);
	}
}
