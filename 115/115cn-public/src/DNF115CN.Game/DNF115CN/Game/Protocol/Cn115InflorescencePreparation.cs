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

public sealed class Cn115InflorescencePreparation(InflorescenceRunStore runs, SqliteSpecialDungeonStore counters, PvfInflorescenceCatalog catalog, Func<PvfLegacyRaidScene> template, Cn115InflorescenceAdmission admission, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115Fatigue fatigue, Cn115ContentRewards rewards, int disconnectSeconds, IProtocolLog log) : IAsyncDisposable
{
	public const ushort MoveRejected = 19;

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, InflorescenceBattle> battles = new Dictionary<string, InflorescenceBattle>();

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
			case 16:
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
			case 2302:
			case 2303:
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
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		bool flag3 = savedSpecialDungeon?.Content == "infinite-inflorescence" || c.QuestAdventure?.Inflorescence != null;
		try
		{
			byte[] body = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			Cn115DungeonEntry? cn115DungeonEntry = ((opcode == 16 && frame.Length == 45) ? Cn115DungeonEntry.Parse(body, allowLegacyHell: true) : ((Cn115DungeonEntry?)null));
			bool flag4 = cn115DungeonEntry.HasValue && cn115DungeonEntry.GetValueOrDefault().Dungeon == catalog.Dungeon;
			if (!flag3 && !flag4)
			{
				return false;
			}
			if (flag4 && c.QuestDungeonMenu && c.QuestAdventure == null)
			{
				await TryEnter(c, cn115DungeonEntry.Value, ct);
				return true;
			}
			string id = c.QuestAdventure?.Inflorescence?.RunId ?? ((savedSpecialDungeon?.Content == "infinite-inflorescence") ? savedSpecialDungeon.RunId : null);
			if (id == null)
			{
				goto IL_097e;
			}
			InflorescenceRun inflorescenceRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
			if (inflorescenceRun == null || !inflorescenceRun.Owns(specialDungeonOwner, c.ConnectionId))
			{
				goto IL_097e;
			}
			await Advance(c, id, ct);
			InflorescenceRun inflorescenceRun2 = Owned(c, id);
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure == null)
			{
				goto IL_0977;
			}
			InflorescenceBattle inflorescence = questAdventure.Inflorescence;
			if (inflorescence == null || inflorescence.RunId != id || inflorescence.Generation != inflorescenceRun2.Generation || !inflorescence.EntrySent || !inflorescence.RoomSent)
			{
				goto IL_0977;
			}
			if (opcode == 42 && frame.Length == 13)
			{
				await Leave(inflorescence, null, ct);
				return true;
			}
			if (opcode == 37 && body.Length == 16 && ((ReadOnlySpan<byte>)body.AsSpan()).IndexOfAnyExcept((byte)0) < 0)
			{
				inflorescence.LoadingRequested = true;
				await Advance(c, id, ct);
				return true;
			}
			if (!questAdventure.Loaded || !inflorescenceRun2.Loaded)
			{
				return true;
			}
			switch (opcode)
			{
			case 2302:
				await Move(inflorescence, body, ct);
				goto end_IL_0153;
			case 2303:
				await GiveUp(inflorescence, ct);
				goto end_IL_0153;
			case 39:
			{
				int num = body.Length;
				if (num < 88 || num > 512 || body.Length % 8 != 0)
				{
					break;
				}
				await Died(inflorescence, BinaryPrimitives.ReadUInt16LittleEndian(body), ct);
				goto end_IL_0153;
			}
			}
			if (inflorescenceRun2.Finished == InflorescenceRun.Outcome.Cleared && inflorescence.ClearSent)
			{
				if (opcode == 46 && Cn110SettlementRequest.HasSupportedBodyLength(body.Length) && !questAdventure.Settled)
				{
					await adventure.CardsInflorescenceAsync(inflorescence, ct);
				}
				else
				{
					ushort num2 = opcode;
					bool flag5 = (((uint)(num2 - 69) <= 1u || num2 == 1426) ? true : false);
					if (flag5 && frame.Length == 13 && adventure != null)
					{
						await adventure.AcknowledgeSeonCardAsync(c, (ushort)((opcode == 1426) ? 71 : opcode), ct);
					}
					else if (opcode == 72 && body.Length == 16 && body[0] == 1 && body[1] <= 2 && body[2] <= 1 && ((ReadOnlySpan<byte>)body.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
					{
						await Leave(inflorescence, body[1], ct);
					}
				}
			}
			goto end_IL_0153;
			IL_0977:
			return true;
			IL_097e:
			return true;
			end_IL_0153:;
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "INFLORESCENCE", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
		}
		return true;
	}

	private async Task TryEnter(GameConnectionState c, Cn115DungeonEntry choice, CancellationToken ct)
	{
		string reason = "Infinite Inflorescence entry refused";
		try
		{
			if (choice.Quest != 0 || choice.Difficulty != 0)
			{
				throw new InvalidDataException("Infinite Inflorescence entry shape");
			}
			await Enter(c, ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			reason = ex.Message;
		}
		if (c.QuestAdventure == null && c.QuestDungeonMenu)
		{
			await adventure.RefuseEntryAsync(c, reason, ct, 4);
		}
	}

	private async Task Move(InflorescenceBattle b, byte[] body, CancellationToken ct)
	{
		GameConnectionState c = b.Connection;
		ushort node = 0;
		try
		{
			node = InfiniteInflorescenceCn115.ParseMove(body);
			InflorescenceRun inflorescenceRun = Owned(c, b.RunId);
			int first = Math.Max(inflorescenceRun.LastSequence + 1, Math.Max(checked((int)inflorescenceRun.Owner.Character + 1), c.NextOrdinaryMonster));
			string text = $"move:{inflorescenceRun.Moves}:{node}";
			ushort target = node;
			if ((object)runs.Execute(inflorescenceRun.Owner, b.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (InflorescenceRun r) =>
			{
				if (!r.Move(c.ConnectionId, b.Generation, target, first))
				{
					throw new InvalidDataException("Infinite Inflorescence node is not offered");
				}
				return new InflorescenceRunStore.Transition(new byte[1] { 1 });
			}) == null)
			{
				throw new InvalidDataException("Infinite Inflorescence move conflict");
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			await Send(c, 1, 2302, InfiniteInflorescenceCn115.Failure(19), ct);
			log.Write(ProtocolLogLevel.Warn, "INFLORESCENCE", $"C2302 node={node} rejected: {ex.Message}", c.ConnectionId);
			return;
		}
		InflorescenceRun moved = Owned(c, b.RunId);
		Cn115QuestAdventure.RefreshInflorescence(b, moved);
		await PublishInfo(b, moved, ct, force: true);
		await SpawnActors(b, moved, ct);
		await Send(c, 1, 2302, InfiniteInflorescenceCn115.Success(), ct);
		log.Write(ProtocolLogLevel.Info, "INFLORESCENCE", $"Node {moved.Node} level={moved.Level} type={moved.Current.Type} actors=[{string.Join(',', moved.Actors.Select((InflorescenceRun.Actor a) => $"{a.Sequence}:{a.Monster}"))}] next=[{string.Join(',', moved.Next)}]", c.ConnectionId);
	}

	private async Task Died(InflorescenceBattle b, ushort actor, CancellationToken ct)
	{
		GameConnectionState c = b.Connection;
		InflorescenceRun run = Owned(c, b.RunId);
		string id = b.RunId;
		InflorescenceRun.Actor registered = run.Actors.SingleOrDefault((InflorescenceRun.Actor a) => a.Sequence == actor);
		if ((object)registered == null || !b.ActorsSent.Contains(actor) || (!registered.Dead && run.State != InflorescenceRun.RunState.Exploring))
		{
			if (b.PhaseDeaths.Add(actor))
			{
				await adventure.InflorescenceDeathAsync(b, actor, ct);
				log.Write(ProtocolLogLevel.Info, "INFLORESCENCE", $"C39 {(((object)registered == null) ? "phase" : "late")} actor={actor} node={run.Node} answered", c.ConnectionId);
			}
			return;
		}
		string key;
		DateTimeOffset now;
		if (!registered.Dead && run.State == InflorescenceRun.RunState.Exploring)
		{
			key = $"kill:{actor}";
			now = Clock.GetUtcNow();
			if ((object)((registered.Role == InflorescenceRun.Role.Final) ? runs.Finish(run.Owner, id, key, Encoding.UTF8.GetBytes(key), now, rewards, Kill) : runs.Execute(run.Owner, id, key, Encoding.UTF8.GetBytes(key), now, Kill)) == null)
			{
				return;
			}
			b.QuestsPending |= registered.Role == InflorescenceRun.Role.Final;
			InflorescenceRun inflorescenceRun = Owned(c, id);
			log.Write(ProtocolLogLevel.Info, "INFLORESCENCE", $"Actor {actor} ({registered.Role}) died node={inflorescenceRun.Node} cleared={inflorescenceRun.NodeCleared} state={inflorescenceRun.State} rewards=[{string.Join(',', inflorescenceRun.Rewards.Select((PvfInflorescenceCatalog.Award a) => $"{a.Item}x{a.Count}"))}]", c.ConnectionId);
		}
		await Advance(c, id, ct);
		InflorescenceRunStore.Transition Kill(InflorescenceRun r)
		{
			InflorescenceRun.Role role = r.Kill(c.ConnectionId, b.Generation, actor, now) ?? throw new InvalidDataException("Infinite Inflorescence actor changed");
			return new InflorescenceRunStore.Transition(new byte[1] { 1 })
			{
				Quests = ((role == InflorescenceRun.Role.Final) ? adventure.InflorescenceQuestPlan(b, r, registered.Monster, id + ":" + key) : Array.Empty<SpecialDungeonQuestProgress>())
			};
		}
	}

	private async Task GiveUp(InflorescenceBattle b, CancellationToken ct)
	{
		GameConnectionState c = b.Connection;
		InflorescenceRun inflorescenceRun = Owned(c, b.RunId);
		if (inflorescenceRun.State == InflorescenceRun.RunState.Exploring)
		{
			if ((object)runs.Finish(inflorescenceRun.Owner, b.RunId, "give-up", Encoding.UTF8.GetBytes("give-up"), Clock.GetUtcNow(), rewards, (InflorescenceRun r) =>
			{
				if (!r.GiveUp(c.ConnectionId, b.Generation, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Infinite Inflorescence give-up changed");
				}
				return new InflorescenceRunStore.Transition(new byte[1] { 1 });
			}) == null)
			{
				await Send(c, 1, 2303, InfiniteInflorescenceCn115.Failure(19), ct);
				return;
			}
			log.Write(ProtocolLogLevel.Info, "INFLORESCENCE", $"Gave up at node {inflorescenceRun.Node}", c.ConnectionId);
		}
		await Send(c, 1, 2303, InfiniteInflorescenceCn115.Success(), ct);
		await Advance(c, b.RunId, ct);
	}

	private async Task Leave(InflorescenceBattle b, byte? option, CancellationToken ct)
	{
		GameConnectionState c = b.Connection;
		InflorescenceRun inflorescenceRun = Owned(c, b.RunId);
		SpecialDungeonOwner owner = inflorescenceRun.Owner;
		string id = b.RunId;
		DateTimeOffset now = Clock.GetUtcNow();
		if (inflorescenceRun.State == InflorescenceRun.RunState.Exploring)
		{
			if ((object)runs.Finish(owner, id, "leave", "leave"u8.ToArray(), now, rewards, Exit) == null)
			{
				return;
			}
		}
		else if (!inflorescenceRun.ExitRequested && (object)runs.Execute(owner, id, "exit", "exit"u8.ToArray(), now, Exit) == null)
		{
			return;
		}
		if ((object)runs.Execute(owner, id, "close", "close"u8.ToArray(), now, (InflorescenceRun r) =>
		{
			if (!r.Close())
			{
				throw new InvalidDataException("Infinite Inflorescence close changed");
			}
			return new InflorescenceRunStore.Transition(new byte[1] { 1 });
		}) != null)
		{
			InflorescenceRun closed = runs.Find(owner, id, now);
			log.Write(ProtocolLogLevel.Info, "INFLORESCENCE", $"Returned outcome={closed.Finished} node={closed.Node} rewards={closed.Rewards.Length}", c.ConnectionId);
			if (!option.HasValue)
			{
				await Send(c, 1, 42, new byte[1] { 1 }, ct);
			}
			else
			{
				b.ExitOption = option;
			}
			await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
			await adventure.ReturnInflorescenceAsync(b, closed.Town, ct);
			battles.Remove(id);
			pending.Remove(id);
			active.Remove(id);
		}
		InflorescenceRunStore.Transition Exit(InflorescenceRun r)
		{
			if (!r.Leave(c.ConnectionId, now))
			{
				throw new InvalidDataException("Infinite Inflorescence exit changed");
			}
			return new InflorescenceRunStore.Transition(new byte[1] { 1 });
		}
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
			throw new InvalidOperationException("Infinite Inflorescence already attached");
		}
		adventure = engine;
		engine.Inflorescence = this;
		if (engine.Fatigue == null)
		{
			Cn115Fatigue cn115Fatigue = (engine.Fatigue = fatigue);
		}
	}

	private InflorescenceRun Owned(GameConnectionState c, string id)
	{
		InflorescenceRun inflorescenceRun = runs.Find(Owner(c), id, Clock.GetUtcNow());
		if (inflorescenceRun == null || !inflorescenceRun.Owns(Owner(c), c.ConnectionId))
		{
			throw new InvalidDataException("Infinite Inflorescence connection does not own run");
		}
		return inflorescenceRun;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2;
		if ((uint)(num - 2) > 2u && num != 9 && num != 12)
		{
			num2 = ((opcode % 14 == 10) ? 4 : 8);
		}
		else
		{
			num2 = 16;
		}
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Infinite Inflorescence", ct);
	}

	private async Task Enter(GameConnectionState c, CancellationToken ct)
	{
		if (adventure == null || !c.QuestDungeonMenu || c.QuestAdventure != null)
		{
			return;
		}
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		DateTimeOffset utcNow = Clock.GetUtcNow();
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		InflorescenceRun inflorescenceRun;
		if ((object)savedSpecialDungeon == null)
		{
			CharacterRecord characterRecord = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character) ?? throw new InvalidDataException("Missing Infinite Inflorescence entry owner");
			inflorescenceRun = new InflorescenceRun(catalog, specialDungeonOwner, c.ConnectionId, new InflorescenceRun.ReturnTown(c.QuestTownId ?? characterRecord.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : characterRecord.AreaId, c.QuestTownId.HasValue ? c.QuestTownX : characterRecord.X, c.QuestTownId.HasValue ? c.QuestTownY : characterRecord.Y), c.Cn115ServerNo, c.Cn115ChannelNo, (uint)Random.Shared.NextInt64(), disconnectSeconds);
			admission.Quote(c, inflorescenceRun, utcNow);
			if ((object)runs.Create(specialDungeonOwner, inflorescenceRun, utcNow) == null)
			{
				throw new InvalidDataException("Infinite Inflorescence creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "infinite-inflorescence")
			{
				throw new InvalidDataException("Another special run owns this character");
			}
			inflorescenceRun = Owned(c, savedSpecialDungeon.RunId);
			if (inflorescenceRun.State != InflorescenceRun.RunState.Ready)
			{
				throw new InvalidDataException("Infinite Inflorescence run already started");
			}
		}
		string text = inflorescenceRun.Id.ToString("N");
		active[text] = specialDungeonOwner;
		pending[text] = (specialDungeonOwner, c);
		try
		{
			if ((object)runs.Admit(specialDungeonOwner, text, c.ConnectionId, admission.Quote(c, inflorescenceRun, utcNow), utcNow) == null)
			{
				throw new InvalidDataException("Infinite Inflorescence admission conflict");
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			Cancel(specialDungeonOwner, text);
			throw;
		}
		log.Write(ProtocolLogLevel.Info, "INFLORESCENCE", $"Entered run={text} stones={runs.StoneCost} fatigue={catalog.Fatigue}", c.ConnectionId);
		StartTimer();
		await Advance(c, text, ct);
	}

	private void Cancel(SpecialDungeonOwner owner, string id)
	{
		if ((object)runs.Execute(owner, id, "cancel-ready", Encoding.UTF8.GetBytes("cancel-ready"), Clock.GetUtcNow(), (InflorescenceRun r) =>
		{
			if (!r.CancelReady())
			{
				throw new InvalidDataException("Infinite Inflorescence ready entry changed");
			}
			return new InflorescenceRunStore.Transition(new byte[1] { 1 });
		}) != null)
		{
			pending.Remove(id);
			active.Remove(id);
		}
	}

	private void Warn(GameConnectionState c, Exception e)
	{
		log.Write(ProtocolLogLevel.Warn, "INFLORESCENCE", "Committed projection retained: " + e.Message, c.ConnectionId);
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
		using PeriodicTimer ticks = new PeriodicTimer(TimeSpan.FromSeconds(1L), Clock);
		_ = 2;
		try
		{
			while (await ticks.WaitForNextTickAsync(stopping.Token))
			{
				await OperationGate.WaitAsync(stopping.Token);
				try
				{
					SettleActive();
					GameConnectionState[] array = battles.Values.Select((InflorescenceBattle b) => b.Connection).Concat(pending.Values.Select(((SpecialDungeonOwner Owner, GameConnectionState Connection) p) => p.Connection)).Distinct()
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

	public async ValueTask DisposeAsync()
	{
		await stopping.CancelAsync();
		if (timer != null)
		{
			await timer;
		}
		stopping.Dispose();
	}

	private InflorescenceRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		InflorescenceBattle inflorescenceBattle = state.Inflorescence ?? throw new InvalidDataException("Missing Infinite Inflorescence scene");
		InflorescenceRun inflorescenceRun = Owned(c, inflorescenceBattle.RunId);
		bool flag = c.QuestAdventure != state || inflorescenceBattle.Connection != c || inflorescenceBattle.Generation != inflorescenceRun.Generation || !state.Loaded || !inflorescenceRun.Loaded || state.Settled;
		if (!flag)
		{
			flag = (uint)(inflorescenceRun.State - 1) > 1u;
		}
		if (flag)
		{
			throw new InvalidDataException("Infinite Inflorescence life belongs to another scene");
		}
		return inflorescenceRun;
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing Infinite Inflorescence scene");
		InflorescenceRun run = OwnedScene(c, questAdventureState);
		return runs.PrepareBattleUse(run.Owner, questAdventureState.Inflorescence.RunId, Clock.GetUtcNow(), (InflorescenceRun r) => r.Owns(run.Owner, c.ConnectionId) && r.Generation == run.Generation && !r.Dead);
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		InflorescenceRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Infinite Inflorescence death is not owned");
		}
		string key = $"death:{run.Generation}:{death.Generation}";
		if ((object)runs.Execute(run.Owner, state.Inflorescence.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (InflorescenceRun r) =>
		{
			if (!r.Die(c.ConnectionId, run.Generation, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("Infinite Inflorescence death changed");
			}
			return new InflorescenceRunStore.Transition(new byte[1] { 1 });
		}) == null)
		{
			throw new InvalidDataException("Infinite Inflorescence death conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		InflorescenceRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Infinite Inflorescence revive is not owned");
		}
		return runs.PrepareBattleUse(run.Owner, state.Inflorescence.RunId, Clock.GetUtcNow(), (InflorescenceRun r) => r.Revive(c.ConnectionId, run.Generation, death.Generation));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		InflorescenceRun run = OwnedScene(c, state);
		await PublishLife(state.Inflorescence, run, ct);
	}

	private async Task PublishLife(InflorescenceBattle b, InflorescenceRun run, CancellationToken ct)
	{
		if (b.State.Loaded && run.LifeGeneration != 0)
		{
			DungeonCharacterLife life = new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY);
			b.State.Life = life;
			if (!(b.LifeSent == life))
			{
				await Send(b.Connection, 0, 32, CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y), ct);
				b.LifeSent = life;
			}
		}
	}

	public void Recover()
	{
		if (!recovered)
		{
			if (adventure == null)
			{
				throw new InvalidOperationException("Infinite Inflorescence composition incomplete");
			}
			InflorescenceRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
			foreach (InflorescenceRun inflorescenceRun in array)
			{
				active[inflorescenceRun.Id.ToString("N")] = inflorescenceRun.Owner;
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
			var (text2, owner) = array[i];
			try
			{
				InflorescenceRun inflorescenceRun = runs.Find(owner, text2, now);
				if (inflorescenceRun == null || inflorescenceRun.Closed)
				{
					active.Remove(text2);
				}
				else
				{
					if (inflorescenceRun.Connection != 0L)
					{
						continue;
					}
					if (inflorescenceRun.State == InflorescenceRun.RunState.Ready)
					{
						Cancel(owner, text2);
						continue;
					}
					if (inflorescenceRun.State != InflorescenceRun.RunState.Exploring)
					{
						goto IL_0143;
					}
					if (inflorescenceRun.DisconnectExpired(now) || inflorescenceRun.TimedOut(now))
					{
						string text3 = $"abort:{inflorescenceRun.Generation}";
						if ((object)runs.Finish(owner, text2, text3, Encoding.UTF8.GetBytes(text3), now, rewards, (InflorescenceRun r) =>
						{
							if (!r.Abort(now))
							{
								throw new InvalidDataException("Infinite Inflorescence abort changed");
							}
							return new InflorescenceRunStore.Transition(new byte[1] { 1 });
						}) != null)
						{
							goto IL_0143;
						}
					}
					continue;
				}
				continue;
				IL_0143:
				Close(owner, text2, now);
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "INFLORESCENCE", "Pending settlement retained: " + ex.Message);
			}
		}
	}

	private bool Close(SpecialDungeonOwner owner, string id, DateTimeOffset now)
	{
		if ((object)runs.Execute(owner, id, "close", Encoding.UTF8.GetBytes("close"), now, (InflorescenceRun r) =>
		{
			if (!r.Close())
			{
				throw new InvalidDataException("Infinite Inflorescence close changed");
			}
			return new InflorescenceRunStore.Transition(new byte[1] { 1 });
		}) == null)
		{
			return false;
		}
		active.Remove(id);
		pending.Remove(id);
		battles.Remove(id);
		return true;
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
		InflorescenceBattle[] array2 = battles.Values.Where((InflorescenceBattle b) => b.Connection == c).ToArray();
		InflorescenceBattle[] array3 = array2;
		foreach (InflorescenceBattle inflorescenceBattle in array3)
		{
			if (Live(c) && Owner(c) == inflorescenceBattle.Owner)
			{
				await Advance(c, inflorescenceBattle.RunId, ct);
			}
			else if (Disconnect(inflorescenceBattle.Owner, inflorescenceBattle.RunId, c.ConnectionId))
			{
				battles.Remove(inflorescenceBattle.RunId);
				if (c.QuestAdventure == inflorescenceBattle.State)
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
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		ActiveSpecialDungeon activeSpecialDungeon = counters.FindActive(specialDungeonOwner.Account, specialDungeonOwner.Character, activeRuns);
		if (!(activeSpecialDungeon?.Content != "infinite-inflorescence"))
		{
			DateTimeOffset utcNow = Clock.GetUtcNow();
			InflorescenceRun inflorescenceRun = runs.Find(specialDungeonOwner, activeSpecialDungeon.RunId, utcNow);
			if (!inflorescenceRun.Closed && !inflorescenceRun.Owns(specialDungeonOwner, c.ConnectionId) && inflorescenceRun.Connection == 0L && (c.QuestAdventure == null || !(c.QuestAdventure.Inflorescence?.RunId != activeSpecialDungeon.RunId)))
			{
				await CloseOnLogin(c, specialDungeonOwner, activeSpecialDungeon.RunId, inflorescenceRun, utcNow, ct);
			}
		}
	}

	private async Task CloseOnLogin(GameConnectionState c, SpecialDungeonOwner owner, string id, InflorescenceRun run, DateTimeOffset now, CancellationToken ct)
	{
		active[id] = owner;
		if (run.State == InflorescenceRun.RunState.Ready)
		{
			Cancel(owner, id);
			return;
		}
		if (run.State == InflorescenceRun.RunState.Exploring)
		{
			string text = $"login-abort:{run.Generation}";
			if ((object)runs.Finish(owner, id, text, Encoding.UTF8.GetBytes(text), now, rewards, (InflorescenceRun r) =>
			{
				if (!r.Abort(now))
				{
					throw new InvalidDataException("Infinite Inflorescence login close changed");
				}
				return new InflorescenceRunStore.Transition(new byte[1] { 1 });
			}) == null)
			{
				return;
			}
		}
		if (Close(owner, id, now))
		{
			InflorescenceRun inflorescenceRun = runs.Find(owner, id, now);
			log.Write(ProtocolLogLevel.Warn, "INFLORESCENCE", $"Login after a disconnect closed the run outcome={inflorescenceRun.Finished} node={inflorescenceRun.Node} rewards={inflorescenceRun.Rewards.Length}", c.ConnectionId);
			await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
		}
	}

	private bool Disconnect(SpecialDungeonOwner owner, string id, long connection)
	{
		DateTimeOffset now = Clock.GetUtcNow();
		InflorescenceRun inflorescenceRun = runs.Find(owner, id, now);
		if (inflorescenceRun == null || inflorescenceRun.Closed || inflorescenceRun.Connection != connection)
		{
			return true;
		}
		string text = $"disconnect:{process}:{connection}:{inflorescenceRun.Generation}";
		return (object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (InflorescenceRun r) =>
		{
			if (!r.Disconnect(connection, now))
			{
				throw new InvalidDataException("Infinite Inflorescence disconnect changed");
			}
			return new InflorescenceRunStore.Transition(new byte[1] { 1 });
		}) != null;
	}

	private async Task Advance(GameConnectionState c, string id, CancellationToken ct)
	{
		try
		{
			await AdvanceCore(c, id, ct);
		}
		catch (IOException e)
		{
			Warn(c, e);
		}
		catch (OperationCanceledException ex) when (Cn110PendingActionRecoveryR80.IsDisconnectedRecipient(ex, c, ct))
		{
			Warn(c, ex);
		}
	}

	private async Task AdvanceCore(GameConnectionState c, string id, CancellationToken ct)
	{
		if (adventure == null || !Live(c))
		{
			return;
		}
		InflorescenceRun run = Owned(c, id);
		SpecialDungeonOwner owner = run.Owner;
		active[id] = owner;
		InflorescenceRun.RunState state = run.State;
		if ((state == InflorescenceRun.RunState.Ready || state == InflorescenceRun.RunState.Cancelled) ? true : false)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		if (run.TimedOut(now))
		{
			string text = $"expire:{run.Generation}";
			if ((object)runs.Finish(owner, id, text, Encoding.UTF8.GetBytes(text), now, rewards, (InflorescenceRun r) =>
			{
				if (!r.Expire(now))
				{
					throw new InvalidDataException("Infinite Inflorescence expiry changed");
				}
				return new InflorescenceRunStore.Transition(new byte[1] { 1 });
			}) != null)
			{
				log.Write(ProtocolLogLevel.Info, "INFLORESCENCE", $"Time limit reached at node {run.Node}", c.ConnectionId);
			}
			run = Owned(c, id);
		}
		if (!battles.TryGetValue(id, out InflorescenceBattle b) || b.Generation != run.Generation || b.Connection != c)
		{
			battles[id] = (b = adventure.PrepareInflorescence(c, run, template().Profile, this));
		}
		pending.Remove(id);
		Cn115QuestAdventure.RefreshInflorescence(b, run);
		if (!b.EntrySent)
		{
			await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
			await adventure.EnterInflorescenceAsync(b, ct);
			await PublishInfo(b, run, ct, force: true);
		}
		else if (!b.RoomSent)
		{
			await adventure.SendInflorescenceRoomAsync(b, ct);
		}
		if (b.LoadingRequested && !b.State.Loaded)
		{
			if (!run.Loaded)
			{
				string text2 = $"load:{run.Generation}";
				if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, (InflorescenceRun r) =>
				{
					if (!r.Load(c.ConnectionId, b.Generation))
					{
						throw new InvalidDataException("Infinite Inflorescence load changed");
					}
					return new InflorescenceRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return;
				}
				run = Owned(c, id);
			}
			await adventure.LoadInflorescenceAsync(b, ct);
			await PublishInfo(b, run, ct, force: true);
		}
		if (!b.State.Loaded)
		{
			return;
		}
		foreach (InflorescenceRun.Actor actor in run.Actors.Where((InflorescenceRun.Actor a) => a.Dead && b.ActorsSent.Contains(a.Sequence) && !b.DeathsSent.Contains(a.Sequence)))
		{
			await adventure.InflorescenceDeathAsync(b, checked((ushort)actor.Sequence), ct);
			b.DeathsSent.Add(actor.Sequence);
		}
		await PublishInfo(b, run, ct);
		await SpawnActors(b, run, ct);
		state = run.State;
		if ((uint)(state - 2) <= 1u && !b.RewardSent)
		{
			await Send(c, 0, 2677, InfiniteInflorescenceCn115.Reward(Shown(run)), ct);
			b.RewardSent = true;
			await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
		}
		if (run.Finished == InflorescenceRun.Outcome.Cleared && !b.ClearSent)
		{
			await adventure.ClearInflorescenceAsync(b, ct);
			b.ClearSent = true;
		}
		await PublishLife(b, run, ct);
		if (b.QuestsPending)
		{
			await adventure.PublishAsrahanLibraryQuests(c, ct);
			b.QuestsPending = false;
		}
	}

	private static InfiniteInflorescenceCn115.Award[] Shown(InflorescenceRun run)
	{
		return (from a in run.Rewards.Take(20)
			select new InfiniteInflorescenceCn115.Award(checked((uint)a.Item), a.Count)).ToArray();
	}

	private async Task PublishInfo(InflorescenceBattle b, InflorescenceRun run, CancellationToken ct, bool force = false)
	{
		byte[] view = InfiniteInflorescenceCn115.Build(Info(0u));
		if (force || b.InfoView == null || !((ReadOnlySpan<byte>)view.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)b.InfoView))
		{
			await Send(b.Connection, 0, 2676, InfiniteInflorescenceCn115.Build(Info(run.Elapsed(Clock.GetUtcNow()))), ct);
			b.InfoView = view;
		}
		InfiniteInflorescenceCn115.Info Info(uint elapsed)
		{
			checked
			{
				ushort node = (ushort)run.Node;
				byte level = (byte)run.Level;
				InfiniteInflorescenceCn115.Status status = run.Status;
				List<ushort> list = new List<ushort>();
				list.AddRange(run.Next.Select((int n) => (ushort)n));
				_003C_003Ez__ReadOnlyList<ushort> next = new _003C_003Ez__ReadOnlyList<ushort>(list);
				List<ushort> list2 = new List<ushort>();
				list2.AddRange(run.Path.Select((int n) => (ushort)n));
				return new InfiniteInflorescenceCn115.Info(node, level, status, next, new _003C_003Ez__ReadOnlyList<ushort>(list2), elapsed, Shown(run));
			}
		}
	}

	private async Task SpawnActors(InflorescenceBattle b, InflorescenceRun run, CancellationToken ct)
	{
		if (run.State != InflorescenceRun.RunState.Exploring)
		{
			return;
		}
		InflorescenceRun.Actor[] spawn = run.Actors.Where((InflorescenceRun.Actor a) => !a.Dead && !b.ActorsSent.Contains(a.Sequence)).ToArray();
		if (spawn.Length != 0)
		{
			BakalBattleCn115.Monster[] monsters = spawn.Select((InflorescenceRun.Actor a) => new BakalBattleCn115.Monster(-1, -1, a.Sequence, checked((uint)a.Monster), checked((byte)catalog.BasisLevel), (byte)((a.Role == InflorescenceRun.Role.Boss) ? 3u : 0u), -1, -1)
			{
				NativeTail = Convert.FromHexString("FFFFFFFF00000000")
			}).ToArray();
			await adventure.SpawnInflorescenceAsync(b, BakalBattleCn115.EncodeMonsters(monsters), ct);
			InflorescenceRun.Actor[] array = spawn;
			foreach (InflorescenceRun.Actor actor in array)
			{
				b.ActorsSent.Add(actor.Sequence);
			}
		}
	}
}
