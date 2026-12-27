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

public sealed class Cn115DazzlementPreparation(DazzlementRunStore runs, SqliteSpecialDungeonStore counters, PvfDazzlementCatalog catalog, Func<int, PvfLegacyRaidScene> template, Cn115DazzlementAdmission admission, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115ContentRewards rewards, Cn115DazzlementOptions options, IProtocolLog log) : IAsyncDisposable
{
	private sealed record RewardView(SpecialDungeonOwner Owner, string Period, long Revision, string CurrentWeek);

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, DazzlementBattle> battles = new Dictionary<string, DazzlementBattle>();

	private readonly Dictionary<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> pending = new Dictionary<string, (SpecialDungeonOwner, GameConnectionState)>();

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private readonly Dictionary<string, (byte[] Placement, int? Direction)> pendingMoves = new Dictionary<string, (byte[], int?)>();

	private readonly Dictionary<long, RewardView> rewardViews = new Dictionary<long, RewardView>();

	private readonly Dictionary<long, byte[]> rostersSent = new Dictionary<long, byte[]>();

	private Cn115QuestAdventure? adventure;

	private bool recovered;

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timer;

	private int disconnectSeconds => options.DisconnectSeconds;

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
			case 1426:
			case 1584:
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
		bool owns = saved?.Content == "dazzlement" || c.QuestAdventure?.Dazzlement != null;
		try
		{
			byte[] body = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			switch (opcode)
			{
			case 1584:
				await ClaimRewards(c, body, ct);
				return true;
			case 33:
				await QuestCallback(c, body, ct);
				return false;
			case 15:
				if ((object)saved == null && c.QuestAdventure == null && admission.AtGate(c) && Cn115DungeonEntry.IsMenuRequest(body, c.PreviousQuestSettlement?.Id))
				{
					await PublishRoster(c, ct, force: true);
					await PublishStash(c, runs.TownStash(owner, Clock.GetUtcNow()), ct, force: true);
				}
				break;
			}
			Cn115DungeonEntry? cn115DungeonEntry = ((opcode == 16 && frame.Length == 45) ? Cn115DungeonEntry.Parse(body) : ((Cn115DungeonEntry?)null));
			int num;
			if (cn115DungeonEntry.HasValue)
			{
				Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
				num = (catalog.Variants.ContainsKey(checked((int)valueOrDefault.Dungeon)) ? 1 : 0);
			}
			else
			{
				num = 0;
			}
			bool flag3 = (byte)num != 0;
			if (!owns && !flag3)
			{
				return false;
			}
			if (flag3 && cn115DungeonEntry.HasValue)
			{
				Cn115DungeonEntry valueOrDefault2 = cn115DungeonEntry.GetValueOrDefault();
				if (valueOrDefault2.Difficulty == 0 && valueOrDefault2.Quest == 0)
				{
					if ((object)saved != null)
					{
						DazzlementRun dazzlementRun = runs.Find(owner, saved.RunId, Clock.GetUtcNow());
						if (dazzlementRun == null || dazzlementRun.State != DazzlementRun.RunState.Ready)
						{
							goto IL_0653;
						}
					}
					await Enter(c, checked((int)valueOrDefault2.Dungeon), frame, ct);
					return true;
				}
			}
			goto IL_0653;
			IL_1040:
			string id;
			QuestAdventureState state;
			DazzlementBattle battle;
			int num2;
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
				if ((object)runs.Execute(owner, id, key, body, Clock.GetUtcNow(), (DazzlementRun r) =>
				{
					if (!r.Move(c.ConnectionId, battle.Attempt, x, y))
					{
						throw new InvalidDataException("Dazzlement door unavailable");
					}
					return new DazzlementRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return true;
				}
				Dictionary<string, (byte[], int?)> dictionary = pendingMoves;
				string key2 = id;
				byte[] item = MoveMapCn115.Placement(body);
				num2 = x - prefix[0];
				int num3 = y - prefix[1];
				int? item2;
				switch (num2)
				{
				case -1:
					if (num3 == 0)
					{
						item2 = 0;
						break;
					}
					goto default;
				case 1:
					if (num3 == 0)
					{
						item2 = 1;
						break;
					}
					goto default;
				case 0:
					if (num3 != -1)
					{
						if (num3 == 1)
						{
							item2 = 3;
							break;
						}
						goto default;
					}
					item2 = 2;
					break;
				default:
					item2 = null;
					break;
				}
				dictionary[key2] = (item, item2);
				await Advance(c, id, ct);
			}
			goto end_IL_01b9;
			IL_0653:
			if (saved?.Content != "dazzlement")
			{
				return true;
			}
			id = saved.RunId;
			DazzlementRun dazzlementRun2 = Owned(c, id);
			if (opcode == 42 && frame.Length == 13 && dazzlementRun2.State == DazzlementRun.RunState.Ready)
			{
				if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), (DazzlementRun r) =>
				{
					if (!r.Abandon(c.ConnectionId))
					{
						throw new InvalidDataException("Dazzlement entry close changed");
					}
					return new DazzlementRunStore.Transition(new byte[1] { 1 });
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
			dazzlementRun2 = Owned(c, id);
			battle = c.QuestAdventure?.Dazzlement;
			if (battle == null || battle.RunId != id || battle.Attempt != dazzlementRun2.Attempt || !battle.EntrySent || !battle.RoomSent)
			{
				return true;
			}
			ushort num4 = opcode;
			bool flag4 = (((uint)(num4 - 69) <= 1u || num4 == 1426) ? true : false);
			if (flag4 && frame.Length == 13 && dazzlementRun2.State == DazzlementRun.RunState.Succeeded && battle.RewardSent && adventure != null)
			{
				await adventure.AcknowledgeSeonCardAsync(c, (ushort)((opcode == 1426) ? 71 : opcode), ct);
				return true;
			}
			if ((opcode == 42 && frame.Length == 13) || (opcode == 72 && dazzlementRun2.State == DazzlementRun.RunState.Succeeded && body.Length == 16 && body[0] == 1 && body[1] <= 2 && body[2] <= 1 && ((ReadOnlySpan<byte>)body.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0))
			{
				if (dazzlementRun2.State == DazzlementRun.RunState.Succeeded && !dazzlementRun2.Claimed)
				{
					return true;
				}
				if (!Cn110LegacyAdvancedExitGuardR234.CanExitEarnedResult(dazzlementRun2.State == DazzlementRun.RunState.Succeeded, battle.RewardSent))
				{
					return true;
				}
				if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), (DazzlementRun r) =>
				{
					if (!((r.State == DazzlementRun.RunState.Succeeded) ? r.Exit(c.ConnectionId) : r.Abandon(c.ConnectionId)))
					{
						throw new InvalidDataException("Dazzlement exit changed");
					}
					return new DazzlementRunStore.Transition(new byte[1] { 1 });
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
			if (!state.Loaded || state.Room != dazzlementRun2.Encounter.Room || dazzlementRun2.State != DazzlementRun.RunState.Fighting || dazzlementRun2.Dead)
			{
				return true;
			}
			if (opcode != 39)
			{
				goto IL_1040;
			}
			num2 = body.Length;
			if (num2 < 88 || num2 > 512 || body.Length % 8 != 0)
			{
				goto IL_1040;
			}
			ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(body);
			byte[][] records = state.CurrentRoom.Map.Records;
			int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
			if (slot < 0)
			{
				return true;
			}
			if (dazzlementRun2.Encounter.ActorAlive(state.Room, -1, slot))
			{
				uint monster = BinaryPrimitives.ReadUInt32LittleEndian(records[slot].AsSpan(8));
				string key3 = $"kill:{state.Room}:{slot}";
				if ((object)runs.Execute(owner, id, key3, Encoding.UTF8.GetBytes($"{key3}:{monster}"), Clock.GetUtcNow(), (DazzlementRun r) =>
				{
					if (!r.Kill(c.ConnectionId, battle.Attempt, slot, monster, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Dazzlement death changed");
					}
					return new DazzlementRunStore.Transition(new byte[1] { 1 })
					{
						Quests = adventure.DazzlementQuestPlan(r, monster, id + ":" + key3, r.State == DazzlementRun.RunState.Succeeded)
					};
				}) == null)
				{
					return true;
				}
				battle.QuestsPending = true;
			}
			await Advance(c, id, ct);
			end_IL_01b9:;
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "DAZZLEMENT", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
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
			throw new InvalidOperationException("Dazzlement already attached");
		}
		adventure = engine;
		engine.Dazzlement = this;
	}

	private DazzlementRun Owned(GameConnectionState c, string id)
	{
		DazzlementRun dazzlementRun = runs.Find(Owner(c), id, Clock.GetUtcNow());
		if (dazzlementRun == null || !dazzlementRun.Owns(Owner(c), c.ConnectionId))
		{
			throw new InvalidDataException("Dazzlement connection does not own run");
		}
		return dazzlementRun;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Dazzlement", ct);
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
		DazzlementRun dazzlementRun;
		if ((object)savedSpecialDungeon == null)
		{
			uint seed = (uint)Random.Shared.NextInt64();
			CharacterRecord characterRecord = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
			DazzlementStash state = runs.Stash(specialDungeonOwner, DazzlementStash.Week(utcNow)).State;
			int cleared = state.Cleared;
			if (cleared >= catalog.MaxLayer || !catalog.Variants.ContainsKey(dungeon))
			{
				throw new InvalidDataException("Dazzlement floor selection changed");
			}
			dazzlementRun = new DazzlementRun(catalog, template(state.NextDungeon), specialDungeonOwner, c.ConnectionId, new DazzlementRun.ReturnTown(c.QuestTownId ?? characterRecord.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : characterRecord.AreaId, c.QuestTownId.HasValue ? c.QuestTownX : characterRecord.X, c.QuestTownId.HasValue ? c.QuestTownY : characterRecord.Y), c.Cn115ServerNo, c.Cn115ChannelNo, disconnectSeconds, state.Period, cleared, state.NextDungeon, seed);
			admission.Validate(c, dazzlementRun);
			string key = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if ((object)runs.Create(specialDungeonOwner, dazzlementRun, key, frame.ToArray(), new byte[1] { 1 }, utcNow) == null)
			{
				throw new InvalidDataException("Dazzlement creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "dazzlement")
			{
				throw new InvalidDataException("Another expedition owns character");
			}
			dazzlementRun = Owned(c, savedSpecialDungeon.RunId);
			if (dazzlementRun.State != DazzlementRun.RunState.Ready || dazzlementRun.Before != runs.Stash(specialDungeonOwner, dazzlementRun.Period).State.Cleared)
			{
				throw new InvalidDataException("Dazzlement entry changed");
			}
		}
		string id = dazzlementRun.Id.ToString("N");
		active[id] = specialDungeonOwner;
		pending[id] = (specialDungeonOwner, c);
		admission.Validate(c, dazzlementRun);
		if ((object)runs.Admit(specialDungeonOwner, id, c.ConnectionId, utcNow) == null)
		{
			throw new InvalidDataException("Dazzlement admission conflict");
		}
		await PublishRoster(c, ct);
		StartTimer();
		await Advance(c, id, ct);
	}

	private void Warn(GameConnectionState c, Exception e)
	{
		log.Write(ProtocolLogLevel.Warn, "DAZZLEMENT", "Committed projection retained: " + e.Message, c.ConnectionId);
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
					GameConnectionState[] array = battles.Values.Select((DazzlementBattle b) => b.Connection).Concat(pending.Values.Select(((SpecialDungeonOwner Owner, GameConnectionState Connection) p) => p.Connection)).Distinct()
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
					log.Write(ProtocolLogLevel.Error, "DAZZLEMENT", "Timer tick failed: " + ex.Message, 0L);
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
			log.Write(ProtocolLogLevel.Error, "DAZZLEMENT", "Timer loop terminated unexpectedly: " + ex.Message, 0L);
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

	private DazzlementRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		DazzlementBattle dazzlementBattle = state.Dazzlement ?? throw new InvalidDataException("Missing Dazzlement scene");
		DazzlementRun dazzlementRun = Owned(c, dazzlementBattle.RunId);
		if (dazzlementRun.State != DazzlementRun.RunState.Fighting || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || dazzlementRun.Attempt != dazzlementBattle.Attempt || state.Room != dazzlementRun.Encounter.Room || state.Layer != dazzlementRun.Encounter.Layer)
		{
			throw new InvalidDataException("Dazzlement life scene changed");
		}
		return dazzlementRun;
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing Dazzlement scene");
		DazzlementRun run = OwnedScene(c, questAdventureState);
		return runs.PrepareBattleUse(run.Owner, questAdventureState.Dazzlement.RunId, Clock.GetUtcNow(), (DazzlementRun r) => r.Owns(run.Owner, c.ConnectionId) && r.Attempt == run.Attempt && !r.Dead);
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		DazzlementRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Dazzlement death is not owned");
		}
		if ((object)runs.Execute(run.Owner, state.Dazzlement.RunId, $"death:{run.Attempt}:{death.Generation}", JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (DazzlementRun r) =>
		{
			if (!r.Die(c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("Dazzlement death changed");
			}
			return new DazzlementRunStore.Transition(new byte[1] { 1 });
		}) == null)
		{
			throw new InvalidDataException("Dazzlement death conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		DazzlementRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Dazzlement revive owner changed");
		}
		return runs.PrepareBattleUse(run.Owner, state.Dazzlement.RunId, Clock.GetUtcNow(), (DazzlementRun r) => r.Revive(c.ConnectionId, run.Attempt, death.Generation));
	}

	public Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		return PublishLife(state.Dazzlement, OwnedScene(c, state), force: false, ct);
	}

	private async Task PublishLife(DazzlementBattle battle, DazzlementRun run, bool force, CancellationToken ct)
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
				throw new InvalidOperationException("Dazzlement composition incomplete");
			}
			DazzlementRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
			foreach (DazzlementRun dazzlementRun in array)
			{
				active[dazzlementRun.Id.ToString("N")] = dazzlementRun.Owner;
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
			var (text2, specialDungeonOwner2) = array[i];
			try
			{
				DazzlementRun dazzlementRun = runs.Find(specialDungeonOwner2, text2, now);
				if (dazzlementRun == null || dazzlementRun.Closed)
				{
					active.Remove(text2);
					continue;
				}
				if (dazzlementRun.State == DazzlementRun.RunState.Succeeded && !dazzlementRun.Claimed)
				{
					runs.Deposit(specialDungeonOwner2, text2, rewards, now, adventure.DazzlementEventPlan(specialDungeonOwner2, 6402, catalog.OpenSlots(dazzlementRun.Floor) > catalog.OpenSlots(dazzlementRun.Before)));
					dazzlementRun = runs.Find(specialDungeonOwner2, text2, now) ?? dazzlementRun;
				}
				if (dazzlementRun.State == DazzlementRun.RunState.Succeeded && !dazzlementRun.Claimed)
				{
					continue;
				}
				DateTimeOffset? disconnectedAt = dazzlementRun.DisconnectedAt;
				if (disconnectedAt.HasValue)
				{
					DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
					if (now >= valueOrDefault.AddSeconds(disconnectSeconds) && (object)runs.Execute(specialDungeonOwner2, text2, "expire", "expire"u8.ToArray(), now, (DazzlementRun r) =>
					{
						r.Expire(now);
						return new DazzlementRunStore.Transition(new byte[1] { 1 });
					}) != null)
					{
						active.Remove(text2);
					}
				}
			}
			catch (Exception ex) when (!(ex is OperationCanceledException))
			{
				log.Write(ProtocolLogLevel.Warn, "DAZZLEMENT", "Pending settlement retained: " + ex.Message);
			}
		}
	}

	public Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		return ReconcileAsync(c, ct, null);
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct, ActiveSpecialDungeonLookup? activeRuns)
	{
		if (!Live(c))
		{
			rewardViews.Remove(c.ConnectionId);
			rostersSent.Remove(c.ConnectionId);
		}
		KeyValuePair<string, (SpecialDungeonOwner, GameConnectionState)>[] array = pending.Where((KeyValuePair<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> p) => p.Value.Connection == c).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			var (text2, tuple2) = array[num];
			if ((!Live(c) || !(Owner(c) == tuple2.Item1)) && Disconnect(tuple2.Item1, text2, c.ConnectionId))
			{
				pending.Remove(text2);
			}
		}
		DazzlementBattle[] array2 = battles.Values.Where((DazzlementBattle dazzlementBattle) => dazzlementBattle.Connection == c).ToArray();
		DazzlementBattle[] array3 = array2;
		foreach (DazzlementBattle b in array3)
		{
			if (Live(c) && Owner(c) == b.Owner)
			{
				DazzlementRun dazzlementRun = runs.Find(b.Owner, b.RunId, Clock.GetUtcNow());
				if (dazzlementRun != null && dazzlementRun.Closed)
				{
					await Return(b, dazzlementRun, ct);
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
		if (activeSpecialDungeon?.Content != "dazzlement")
		{
			if ((object)activeSpecialDungeon == null && c.QuestAdventure == null)
			{
				await PublishRoster(c, ct);
				await PublishStash(c, runs.TownStash(owner, Clock.GetUtcNow()), ct);
			}
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		DazzlementRun dazzlementRun2 = runs.Find(owner, activeSpecialDungeon.RunId, now);
		if (dazzlementRun2.Closed || dazzlementRun2.Server != c.Cn115ServerNo || dazzlementRun2.Channel != c.Cn115ChannelNo || (c.QuestAdventure != null && c.QuestAdventure.Dazzlement?.RunId != activeSpecialDungeon.RunId))
		{
			return;
		}
		active[activeSpecialDungeon.RunId] = owner;
		if (!dazzlementRun2.Owns(owner, c.ConnectionId))
		{
			if (dazzlementRun2.Connection != 0L)
			{
				return;
			}
			string text3 = $"reconnect:{process}:{c.ConnectionId}:{dazzlementRun2.Attempt}:{dazzlementRun2.DisconnectedAt?.UtcTicks}";
			if ((object)runs.Execute(owner, activeSpecialDungeon.RunId, text3, Encoding.UTF8.GetBytes(text3), now, (DazzlementRun r) =>
			{
				if (!r.Reconnect(owner, c.ConnectionId, now))
				{
					throw new InvalidDataException("Dazzlement reconnect expired");
				}
				return new DazzlementRunStore.Transition(new byte[1] { 1 });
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
		DazzlementRun dazzlementRun = runs.Find(owner, id, now);
		if (dazzlementRun == null || dazzlementRun.Closed || dazzlementRun.Connection != connection)
		{
			return true;
		}
		string text = $"disconnect:{process}:{connection}:{dazzlementRun.Attempt}";
		return (object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (DazzlementRun r) =>
		{
			if (!r.Disconnect(connection, now))
			{
				throw new InvalidDataException("Dazzlement disconnect changed");
			}
			return new DazzlementRunStore.Transition(new byte[1] { 1 });
		}) != null;
	}

	private async Task Advance(GameConnectionState c, string id, CancellationToken ct)
	{
		if (adventure == null || !Live(c))
		{
			return;
		}
		SettleActive();
		DazzlementRun run = Owned(c, id);
		SpecialDungeonOwner owner = run.Owner;
		active[id] = owner;
		DazzlementRun.RunState state = run.State;
		if (state != DazzlementRun.RunState.Fighting && state != DazzlementRun.RunState.Succeeded)
		{
			return;
		}
		DazzlementBattle battle;
		checked
		{
			if (run.ActorAttempt != run.Attempt)
			{
				int first = Math.Max(run.ActorNext, Math.Max((int)owner.Character + 1, c.NextOrdinaryMonster));
				string text = $"actors:{run.Attempt}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (DazzlementRun r) =>
				{
					if (!r.ReserveActors(first))
					{
						throw new InvalidDataException("Dazzlement actor reservation failed");
					}
					return new DazzlementRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return;
				}
				run = Owned(c, id);
			}
			if (!battles.TryGetValue(id, out battle) || battle.Attempt != run.Attempt || battle.Connection != c)
			{
				battles[id] = (battle = adventure.PrepareDazzlement(c, run, this));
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
			Cn115QuestAdventure.RefreshDazzlement(battle, run);
			if (!battle.EntrySent)
			{
				await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
				await adventure.EnterDazzlementAsync(battle, ct);
			}
			else if (!battle.RoomSent)
			{
				await adventure.SendDazzlementRoomAsync(battle, ct);
			}
			if (battle.LoadingRequested && !battle.State.Loaded)
			{
				if (run.State == DazzlementRun.RunState.Fighting)
				{
					string text2 = $"load:{run.Attempt}";
					if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (DazzlementRun r) =>
					{
						if (!r.Load(c.ConnectionId, battle.Attempt, Clock.GetUtcNow()))
						{
							throw new InvalidDataException("Dazzlement load changed");
						}
						return new DazzlementRunStore.Transition(new byte[1] { 1 });
					}) == null)
					{
						return;
					}
					run = Owned(c, id);
				}
				await adventure.LoadDazzlementAsync(battle, ct);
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
		}
		if (run.State == DazzlementRun.RunState.Succeeded && run.Claimed && !battle.RewardSent)
		{
			await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
			await PublishRoster(c, ct);
			await PublishStash(c, runs.Stash(owner, run.Period), ct, force: true);
			DazzlementStash.Roll roll = run.DrawRewards();
			List<DazzlementCn115.Item> list = new List<DazzlementCn115.Item>();
			if (roll.Material > 0)
			{
				list.Add(new DazzlementCn115.Item((uint)catalog.Material, (uint)roll.Material));
			}
			list.AddRange(run.Rewards.Select((PvfDazzlementCatalog.Reward r) => new DazzlementCn115.Item((uint)r.Item, (uint)r.Count)));
			int num = catalog.OpenSlots(run.Floor) - catalog.OpenSlots(run.Before);
			if (num > 0)
			{
				list.Add(new DazzlementCn115.Item((uint)catalog.KeyItem, (uint)num));
			}
			await Send(c, 0, 1595, DazzlementCn115.Result(run.ElapsedMilliseconds, (uint)run.Floor, list), ct);
			battle.RewardSent = true;
			battle.State.Settled = true;
			await adventure.NotifyCn110ContentCompletionAsync(c, owner.Account, owner.Character, battle.State, "dazzlement", ct);
		}
		await PublishLife(battle, run, force: false, ct);
		if (battle.QuestsPending)
		{
			await adventure.PublishTayberrsQuests(c, ct);
			battle.QuestsPending = false;
		}
	}

	private async Task Return(DazzlementBattle battle, DazzlementRun run, CancellationToken ct)
	{
		SpecialDungeonOwner owner = run.Owner;
		CharacterRecord characterRecord = characters.Find(owner.Account, owner.Character);
		DazzlementRun.ReturnTown town = run.Town;
		if (!characters.SaveLocation(owner.Account, owner.Character, new CharacterLocation(town.Town, town.Area, town.X, town.Y, characterRecord.TownState)))
		{
			throw new InvalidDataException("Dazzlement return conflict");
		}
		byte? exitOption = battle.ExitOption;
		if (exitOption.HasValue)
		{
			byte valueOrDefault = exitOption.GetValueOrDefault();
			await adventure.NavigateTayberrsAsync(battle.Connection, valueOrDefault, ct);
		}
		await adventure.ReturnDazzlementAsync(battle, town, ct);
		pending.Remove(battle.RunId);
		active.Remove(battle.RunId);
	}

	private async Task PublishRoster(GameConnectionState c, CancellationToken ct, bool force = false)
	{
		SpecialDungeonOwner owner = Owner(c);
		DateTimeOffset now = Clock.GetUtcNow();
		DazzlementCn115.Bound[] array = (from p in (from id in runs.Roster(owner.Account, DazzlementStash.Week(now))
				select characters.Find(owner.Account, id)).OfType<CharacterRecord>()
			select new DazzlementCn115.Bound(p.NameBytes, (runs.DailyClears(new SpecialDungeonOwner(owner.Account, p.Id), now) > 0) ? ((byte)1) : ((byte)0))).ToArray();
		byte[] body = DazzlementCn115.Roster(array);
		if (force || !rostersSent.TryGetValue(c.ConnectionId, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
		{
			await Send(c, 0, 1596, body, ct);
			rostersSent[c.ConnectionId] = body;
		}
	}

	private async Task PublishStash(GameConnectionState c, DazzlementRunStore.StashView view, CancellationToken ct, bool force = false)
	{
		if (view.State.Owner != Owner(c))
		{
			throw new InvalidDataException("Dazzlement reward view changed owner");
		}
		DateTimeOffset now = Clock.GetUtcNow();
		RewardView stamp = new RewardView(view.State.Owner, view.State.Period, view.Revision, DazzlementStash.Week(now));
		await adventure.SynchronizeDazzlementQuests(c, view.State, ct);
		if (force || !(rewardViews.GetValueOrDefault(c.ConnectionId) == stamp))
		{
			await Send(c, 0, 1593, view.State.Info(now, options.ReservedState, options.ReservedValue), ct);
			rewardViews[c.ConnectionId] = stamp;
		}
	}

	private async Task ClaimRewards(GameConnectionState c, byte[] body, CancellationToken ct)
	{
		if (c.QuestDungeonMenu || !rewardViews.TryGetValue(c.ConnectionId, out RewardView viewed) || viewed.Owner != Owner(c))
		{
			return;
		}
		DazzlementCn115.Choice[] choices = DazzlementCn115.ParseClaim(body);
		DateTimeOffset utcNow = Clock.GetUtcNow();
		string activeRun = null;
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(viewed.Owner.Account, viewed.Owner.Character);
		if ((object)savedSpecialDungeon != null)
		{
			if (savedSpecialDungeon.Content != "dazzlement")
			{
				return;
			}
			DazzlementRun dazzlementRun = Owned(c, savedSpecialDungeon.RunId);
			if (dazzlementRun.State != DazzlementRun.RunState.Succeeded || !dazzlementRun.Claimed)
			{
				return;
			}
			activeRun = savedSpecialDungeon.RunId;
		}
		SpecialDungeonQuestProgress[] quests = adventure.DazzlementEventPlan(viewed.Owner, 6403, occurred: true);
		if ((object)runs.ClaimRewards(viewed.Owner, viewed.Period, viewed.Revision, choices, rewards, utcNow, activeRun, quests) != null)
		{
			await inventory.SendBagsAsync(c, characters.Find(viewed.Owner.Account, viewed.Owner.Character), ct);
			await PublishStash(c, runs.Stash(viewed.Owner, viewed.Period), ct, force: true);
			await Send(c, 1, 1584, new byte[1] { 1 }, ct);
			await adventure.PublishTayberrsQuests(c, ct);
		}
	}

	private async Task QuestCallback(GameConnectionState c, byte[] body, CancellationToken ct)
	{
		if (!QuestTriggerCn115.TryParse(body, out var request) || request.Quest != 6401 || request.Value != 16 || request.Mode != 0 || !rewardViews.TryGetValue(c.ConnectionId, out RewardView value) || value.Owner != Owner(c) || c.QuestDungeonMenu)
		{
			return;
		}
		int num;
		if (c.QuestAdventure != null)
		{
			DazzlementBattle dazzlement = c.QuestAdventure.Dazzlement;
			if (dazzlement != null)
			{
				DazzlementRun dazzlementRun = Owned(c, dazzlement.RunId);
				num = ((dazzlementRun != null && dazzlementRun.State == DazzlementRun.RunState.Succeeded && dazzlementRun.Claimed) ? 1 : 0);
			}
			else
			{
				num = 0;
			}
		}
		else
		{
			num = (admission.AtGate(c) ? 1 : 0);
		}
		if (num != 0)
		{
			await adventure.CompleteDazzlementEvent(c, 6401, ct);
		}
	}
}
