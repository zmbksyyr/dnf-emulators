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

public sealed class Cn115OriginPreparation(OriginRunStore runs, SqliteSpecialDungeonStore counters, PvfOriginCatalog catalog, Func<int, PvfLegacyRaidScene> template, Cn115OriginAdmission admission, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115ContentRewards rewards, int disconnectSeconds, IProtocolLog log) : IAsyncDisposable
{
	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, OriginBattle> battles = new Dictionary<string, OriginBattle>();

	private readonly Dictionary<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> pending = new Dictionary<string, (SpecialDungeonOwner, GameConnectionState)>();

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private readonly Dictionary<string, (byte[] Placement, int? Direction)> pendingMoves = new Dictionary<string, (byte[], int?)>();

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
			case 2433:
			case 2434:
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
		bool flag3 = savedSpecialDungeon?.Content == "origin" || c.QuestAdventure?.Origin != null;
		try
		{
			byte[] body = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			if (opcode == 15 && (object)savedSpecialDungeon == null && c.QuestAdventure == null && admission.AtGate(c) && Cn115DungeonEntry.IsMenuRequest(body, c.PreviousQuestSettlement?.Id))
			{
				await PublishEntryCounts(c, ct);
				return false;
			}
			Cn115DungeonEntry? cn115DungeonEntry = ((opcode == 16 && frame.Length == 45) ? Cn115DungeonEntry.Parse(body) : ((Cn115DungeonEntry?)null));
			bool flag4 = cn115DungeonEntry.HasValue && cn115DungeonEntry.GetValueOrDefault().Dungeon == catalog.Dungeon;
			if (!flag3 && !flag4)
			{
				return false;
			}
			if (flag4 && c.QuestDungeonMenu && c.QuestAdventure == null)
			{
				await TryEnter(c, cn115DungeonEntry.Value, savedSpecialDungeon, frame, ct);
				return true;
			}
			if (savedSpecialDungeon?.Content != "origin")
			{
				return true;
			}
			string id = savedSpecialDungeon.RunId;
			OriginRun originRun = Owned(c, id);
			if (opcode == 42 && frame.Length == 13 && originRun.State == OriginRun.RunState.Ready)
			{
				if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), (OriginRun r) =>
				{
					if (!r.Abandon(c.ConnectionId))
					{
						throw new InvalidDataException("Tower of Origin entry close changed");
					}
					return new OriginRunStore.Transition(new byte[1] { 1 });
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
			originRun = Owned(c, id);
			OriginBattle battle = c.QuestAdventure?.Origin;
			if (battle == null || battle.RunId != id || battle.Attempt != originRun.Attempt || !battle.EntrySent || !battle.RoomSent)
			{
				return true;
			}
			if (opcode == 37 && body.Length == 16 && ((ReadOnlySpan<byte>)body.AsSpan()).IndexOfAnyExcept((byte)0) < 0)
			{
				battle.LoadingRequested = true;
				await Advance(c, id, ct);
				return true;
			}
			switch (opcode)
			{
			case 2434:
				await Finish(battle, originRun, OriginCn115.ParseChoice(body), ct);
				return true;
			case 42:
				if (frame.Length == 13)
				{
					await Leave(battle, originRun, ct);
					return true;
				}
				break;
			case 69:
			case 70:
			case 1426:
				if (frame.Length == 13 && originRun.State == OriginRun.RunState.Result && adventure != null)
				{
					await adventure.AcknowledgeSeonCardAsync(c, (ushort)((opcode == 1426) ? 71 : opcode), ct);
					return true;
				}
				break;
			case 72:
			{
				bool flag5 = body.Length == 16;
				if (flag5)
				{
					byte b = body[0];
					bool flag6 = (uint)(b - 1) <= 1u;
					flag5 = flag6;
				}
				if (flag5 && body[1] <= 3 && body[2] <= 1 && ((ReadOnlySpan<byte>)body.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0 && adventure != null)
				{
					if (body[0] == 2 || body[1] == 3)
					{
						await adventure.AcknowledgeLegionResult(c, body[0], body[1], ct);
						return true;
					}
					byte b = body[1];
					if ((uint)(b - 1) <= 1u)
					{
						await Leave(battle, originRun, ct, body[1]);
						return true;
					}
				}
				break;
			}
			}
			QuestAdventureState state = battle.State;
			flag = !state.Loaded || state.Room != originRun.Encounter.Room;
			if (!flag)
			{
				OriginRun.RunState state2 = originRun.State;
				flag = (state2 != OriginRun.RunState.Fighting && state2 != OriginRun.RunState.Result) || 1 == 0;
			}
			if (flag || originRun.Dead)
			{
				return true;
			}
			if (originRun.State == OriginRun.RunState.Result && opcode != 39)
			{
				return true;
			}
			switch (opcode)
			{
			case 2433:
				await Choose(battle, originRun, OriginCn115.ParseChoice(body), ct);
				return true;
			case 39:
			{
				int num = body.Length;
				if (num < 88 || num > 512 || body.Length % 8 != 0)
				{
					break;
				}
				ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(body);
				byte[][] records = state.CurrentRoom.Map.Records;
				int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
				if (slot < 0)
				{
					return true;
				}
				if (originRun.Encounter.ActorAlive(state.Room, -1, slot))
				{
					uint monster = BinaryPrimitives.ReadUInt32LittleEndian(records[slot].AsSpan(8));
					string key = $"kill:{originRun.Attempt}:{originRun.Greed}:{slot}";
					if ((object)runs.Execute(owner, id, key, Encoding.UTF8.GetBytes($"{key}:{monster}"), Clock.GetUtcNow(), (OriginRun r) =>
					{
						if (!r.Kill(c.ConnectionId, battle.Attempt, slot, monster))
						{
							throw new InvalidDataException("Tower of Origin death changed");
						}
						return new OriginRunStore.Transition(new byte[1] { 1 })
						{
							Quests = adventure.OriginQuestPlan(r, monster, id + ":" + key, clear: false)
						};
					}) == null)
					{
						return true;
					}
					battle.QuestsPending = true;
				}
				await Advance(c, id, ct);
				goto end_IL_01a0;
			}
			}
			if (opcode == 45 && body.Length == 128)
			{
				string key2 = $"move:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)counters.FindReceipt(owner.Account, owner.Character, id, key2, body) != null)
				{
					return true;
				}
				int x = body[0];
				int y = body[1];
				if ((object)runs.Execute(owner, id, key2, body, Clock.GetUtcNow(), (OriginRun r) =>
				{
					if (!r.Move(c.ConnectionId, battle.Attempt, x, y))
					{
						throw new InvalidDataException("Tower of Origin cell unavailable");
					}
					return new OriginRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return true;
				}
				pendingMoves[id] = (MoveMapCn115.Placement(body), null);
				await Advance(c, id, ct);
			}
			end_IL_01a0:;
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "ORIGIN", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
		}
		return true;
	}

	private async Task TryEnter(GameConnectionState c, Cn115DungeonEntry choice, SavedSpecialDungeon? saved, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		ushort error = 4;
		string reason = "Tower of Origin entry refused";
		try
		{
			if (choice.Quest == 0)
			{
				if ((object)saved == null)
				{
					goto IL_00a3;
				}
				if (!(saved.Content != "origin"))
				{
					OriginRun originRun = runs.Find(Owner(c), saved.RunId, Clock.GetUtcNow());
					if (originRun != null && originRun.State == OriginRun.RunState.Ready)
					{
						goto IL_00a3;
					}
				}
			}
			throw new InvalidDataException("Tower of Origin entry shape or another expedition");
			IL_00a3:
			var (num, num2) = runs.Entries(Owner(c), Clock.GetUtcNow());
			if (num >= catalog.DailyLimit || num2 >= catalog.WeeklyLimit)
			{
				error = 19;
				throw new InvalidDataException("Tower of Origin entry count exhausted");
			}
			await Enter(c, frame, ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			reason = ex.Message;
		}
		if (c.QuestAdventure == null && c.QuestDungeonMenu)
		{
			await adventure.RefuseEntryAsync(c, reason, ct, error);
		}
	}

	private async Task Choose(OriginBattle battle, OriginRun run, int card, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		if (run.Offer.Count == 0 || (card != -1 && !run.Offer.Contains(card)))
		{
			ushort code = (ushort)((run.Offer.Count == 0) ? 19u : 21u);
			await Send(c, 1, 2433, OriginCn115.Failure(code), ct);
			log.Write(ProtocolLogLevel.Warn, "ORIGIN", $"C2433 rejected card={card} offer=[{string.Join(',', run.Offer)}]", c.ConnectionId);
			return;
		}
		string text = $"contract:{run.Carried.Cycle}:{run.Floors}:{run.Shown}";
		SpecialDungeonCommitResult committed = runs.Execute(run.Owner, battle.RunId, text, Encoding.UTF8.GetBytes($"{text}:{card}"), Clock.GetUtcNow(), (OriginRun r) =>
		{
			if (!r.Choose(c.ConnectionId, battle.Attempt, card))
			{
				throw new InvalidDataException("Tower of Origin contract changed");
			}
			return new OriginRunStore.Transition(OriginCn115.Success((uint)card));
		}) ?? throw new InvalidDataException("Tower of Origin contract conflict");
		battle.OfferSent = false;
		await PublishInfoAsync(battle, ct, OriginCn115.InfoType.Contracted);
		await Send(c, 1, 2433, committed.Response, ct);
		log.Write(ProtocolLogLevel.Info, "ORIGIN", $"Contract card={card} replay={committed.Replayed}", c.ConnectionId);
	}

	private async Task Finish(OriginBattle battle, OriginRun run, int option, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		OriginRun.Outcome outcome = option switch
		{
			1 => OriginRun.Outcome.Renewed, 
			2 => OriginRun.Outcome.Settled, 
			_ => OriginRun.Outcome.None, 
		};
		if (run.State != OriginRun.RunState.Result || !battle.State.Loaded || outcome == OriginRun.Outcome.None || (run.Finished != OriginRun.Outcome.None && run.Finished != outcome) || (outcome == OriginRun.Outcome.Settled && !run.HasReaper) || (outcome == OriginRun.Outcome.Renewed && !run.CanRenew && run.Finished == OriginRun.Outcome.None))
		{
			await Send(c, 1, 2434, OriginCn115.Failure(18), ct);
			log.Write(ProtocolLogLevel.Warn, "ORIGIN", $"C2434 rejected option={option} state={run.State} reaper={run.HasReaper} shown={run.Shown}", c.ConnectionId);
			return;
		}
		SpecialDungeonCommitResult committed = runs.Finish(run.Owner, battle.RunId, outcome, rewards, Response, Clock.GetUtcNow());
		if ((object)committed == null)
		{
			await Send(c, 1, 2434, OriginCn115.Failure(1), ct);
			log.Write(ProtocolLogLevel.Warn, "ORIGIN", $"C2434 {outcome} could not commit", c.ConnectionId);
			return;
		}
		await inventory.SendBagsAsync(c, characters.Find(run.Owner.Account, run.Owner.Character), ct);
		await Send(c, 1, 2434, committed.Response, ct);
		log.Write(ProtocolLogLevel.Info, "ORIGIN", $"Finished {outcome} soul={run.Soul} shown={run.Shown} replay={committed.Replayed}", c.ConnectionId);
	}

	private static byte[] Response(OriginRun.Outcome outcome, OriginRun.Award[] awards)
	{
		if (outcome != OriginRun.Outcome.Settled)
		{
			return OriginCn115.RewardSuccess(1u, Array.Empty<(uint, uint)>());
		}
		return OriginCn115.RewardSuccess(2u, (from a in awards.Take(3)
			select checked(((uint)a.Item, (uint)a.Count))).ToArray());
	}

	private async Task Leave(OriginBattle battle, OriginRun run, CancellationToken ct, byte? c72Option = null)
	{
		GameConnectionState c = battle.Connection;
		SpecialDungeonOwner owner = run.Owner;
		string id = battle.RunId;
		if (run.Finished == OriginRun.Outcome.None && run.AbnormalOutcome != OriginRun.Outcome.None)
		{
			if ((object)runs.Finish(owner, id, null, rewards, Response, Clock.GetUtcNow()) == null)
			{
				return;
			}
			log.Write(ProtocolLogLevel.Warn, "ORIGIN", $"C{(c72Option.HasValue ? 72 : 42)} before a choice: committed {run.AbnormalOutcome}", c.ConnectionId);
		}
		if ((object)runs.Execute(owner, id, "exit", new byte[1] { 1 }, Clock.GetUtcNow(), (OriginRun r) =>
		{
			if (!r.Exit(c.ConnectionId))
			{
				throw new InvalidDataException("Tower of Origin exit changed");
			}
			return new OriginRunStore.Transition(new byte[1] { 1 });
		}) != null)
		{
			if (!c72Option.HasValue || adventure == null)
			{
				await Send(c, 1, 42, new byte[1] { 1 }, ct);
			}
			else
			{
				await adventure.AcknowledgeLegionResult(c, 1, c72Option.Value, ct);
			}
			await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
			await Return(battle, runs.Find(owner, id, Clock.GetUtcNow()), ct);
			battles.Remove(id);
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
			throw new InvalidOperationException("Tower of Origin already attached");
		}
		adventure = engine;
		engine.Origin = this;
	}

	private OriginRun Owned(GameConnectionState c, string id)
	{
		OriginRun originRun = runs.Find(Owner(c), id, Clock.GetUtcNow());
		if (originRun == null || !originRun.Owns(Owner(c), c.ConnectionId))
		{
			throw new InvalidDataException("Tower of Origin connection does not own run");
		}
		return originRun;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Tower of Origin", ct);
	}

	private async Task Enter(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (adventure == null || !c.QuestDungeonMenu || c.QuestAdventure != null)
		{
			return;
		}
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		DateTimeOffset utcNow = Clock.GetUtcNow();
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		OriginRun originRun;
		if ((object)savedSpecialDungeon == null)
		{
			CharacterRecord characterRecord = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
			originRun = new OriginRun(catalog, template, specialDungeonOwner, c.ConnectionId, new OriginRun.ReturnTown(c.QuestTownId ?? characterRecord.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : characterRecord.AreaId, c.QuestTownId.HasValue ? c.QuestTownX : characterRecord.X, c.QuestTownId.HasValue ? c.QuestTownY : characterRecord.Y), c.Cn115ServerNo, c.Cn115ChannelNo, OriginRunStore.Day(utcNow), OriginRunStore.Week(utcNow), (uint)Random.Shared.NextInt64(), disconnectSeconds, runs.ReadKept(specialDungeonOwner));
			admission.Validate(c, originRun, utcNow);
			string key = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if ((object)runs.Create(specialDungeonOwner, originRun, key, frame.ToArray(), new byte[1] { 1 }, utcNow) == null)
			{
				throw new InvalidDataException("Tower of Origin creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "origin")
			{
				throw new InvalidDataException("Another expedition owns character");
			}
			originRun = Owned(c, savedSpecialDungeon.RunId);
			if (originRun.State != OriginRun.RunState.Ready)
			{
				throw new InvalidDataException("Tower of Origin entry changed");
			}
		}
		string text = originRun.Id.ToString("N");
		active[text] = specialDungeonOwner;
		pending[text] = (specialDungeonOwner, c);
		admission.Validate(c, originRun, utcNow);
		if ((object)runs.Admit(specialDungeonOwner, text, c.ConnectionId, utcNow) == null)
		{
			throw new InvalidDataException("Tower of Origin admission conflict");
		}
		StartTimer();
		await Advance(c, text, ct);
	}

	private void Warn(GameConnectionState c, Exception e)
	{
		log.Write(ProtocolLogLevel.Warn, "ORIGIN", "Committed projection retained: " + e.Message, c.ConnectionId);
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
					GameConnectionState[] array = battles.Values.Select((OriginBattle b) => b.Connection).Concat(pending.Values.Select(((SpecialDungeonOwner Owner, GameConnectionState Connection) p) => p.Connection)).Distinct()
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
					log.Write(ProtocolLogLevel.Error, "ORIGIN", "Timer tick failed: " + ex.Message, 0L);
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
			log.Write(ProtocolLogLevel.Error, "ORIGIN", "Timer loop terminated unexpectedly: " + ex.Message, 0L);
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

	private OriginCn115.Info Projection(OriginRun run, OriginCn115.InfoType type)
	{
		var (num, num2) = runs.Entries(run.Owner, Clock.GetUtcNow());
		return checked(new OriginCn115.Info(run.Slots.Select((int s) => (short)s).ToArray(), (uint)run.Soul, (sbyte)run.Shown, (short)run.Slots[3], (sbyte)run.MasteryRemain, !run.Carried.IsEmpty, (sbyte)Math.Min(127, run.Carried.Solidarity), (sbyte)num, (sbyte)num2, (sbyte)Math.Min(127, run.Carried.Cycle), (short)run.Solidarity, (uint)run.Greed, (uint)run.Next, (uint)run.Floors, type));
	}

	internal async Task PublishInfoAsync(OriginBattle battle, CancellationToken ct, OriginCn115.InfoType type = OriginCn115.InfoType.Refresh)
	{
		OriginRun run = Owned(battle.Connection, battle.RunId);
		byte[] body = OriginCn115.Build(Projection(run, type));
		await Send(battle.Connection, 0, 2925, body, ct);
		battle.InfoSent = body;
	}

	private Task PublishEntryCounts(GameConnectionState c, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		(int Daily, int Weekly) tuple = runs.Entries(owner, Clock.GetUtcNow());
		int item = tuple.Daily;
		int item2 = tuple.Weekly;
		OriginRun.Kept kept = runs.ReadKept(owner);
		byte[] body = OriginCn115.Build(checked(new OriginCn115.Info(kept.Slots.Select((int s) => (short)s).ToArray(), (uint)kept.Soul, (sbyte)kept.Shown, 0, 0, !kept.IsEmpty, (sbyte)Math.Min(127, kept.Solidarity), (sbyte)item, (sbyte)item2, (sbyte)Math.Min(127, kept.Cycle), (short)catalog.DefaultSolidarity, (uint)catalog.StartGreed, (uint)catalog.StartGreed, 0u, OriginCn115.InfoType.None)));
		return Send(c, 0, 2925, body, ct);
	}

	private async Task PublishProgressAsync(OriginBattle battle, OriginRun run, CancellationToken ct)
	{
		GameConnectionState c = battle.Connection;
		if (run.State == OriginRun.RunState.Fighting && run.CellCleared && !battle.ClearSent)
		{
			await PublishInfoAsync(battle, ct, OriginCn115.InfoType.Cleared);
			battle.ClearSent = true;
		}
		checked
		{
			if (run.State == OriginRun.RunState.Fighting && run.Offer.Count > 0 && !battle.OfferSent)
			{
				await Send(c, 0, 2926, OriginCn115.Offer(run.Offer.Select((int id) => (short)id).ToArray()), ct);
				battle.OfferSent = true;
			}
			if (run.State == OriginRun.RunState.Result && !battle.ReachSent)
			{
				var (num, num2, num3) = run.Coins();
				await Send(c, 0, 2927, OriginCn115.Reach((uint)num, (uint)num2, (uint)num3, (uint)run.Soul, 0), ct);
				battle.ReachSent = true;
			}
		}
	}

	private OriginRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		OriginBattle originBattle = state.Origin ?? throw new InvalidDataException("Missing Tower of Origin scene");
		OriginRun originRun = Owned(c, originBattle.RunId);
		if (originRun.State != OriginRun.RunState.Fighting || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || originRun.Attempt != originBattle.Attempt || state.Room != originRun.Encounter.Room || state.Layer != originRun.Encounter.Layer)
		{
			throw new InvalidDataException("Tower of Origin life scene changed");
		}
		return originRun;
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing Tower of Origin scene");
		OriginRun run = OwnedScene(c, questAdventureState);
		return runs.PrepareBattleUse(run.Owner, questAdventureState.Origin.RunId, Clock.GetUtcNow(), (OriginRun r) => r.Owns(run.Owner, c.ConnectionId) && r.Attempt == run.Attempt && !r.Dead);
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		OriginRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Tower of Origin death is not owned");
		}
		if ((object)runs.Execute(run.Owner, state.Origin.RunId, $"death:{run.Attempt}:{death.Generation}", JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (OriginRun r) =>
		{
			if (!r.Die(c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("Tower of Origin death changed");
			}
			return new OriginRunStore.Transition(new byte[1] { 1 });
		}) == null)
		{
			throw new InvalidDataException("Tower of Origin death conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		OriginRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Tower of Origin revive is not owned");
		}
		return runs.PrepareBattleUse(run.Owner, state.Origin.RunId, Clock.GetUtcNow(), (OriginRun r) => r.Revive(c.ConnectionId, run.Attempt, death.Generation));
	}

	public Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		return PublishLife(state.Origin, Owned(c, state.Origin.RunId), force: false, ct);
	}

	private async Task PublishLife(OriginBattle battle, OriginRun run, bool force, CancellationToken ct)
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
				throw new InvalidOperationException("Tower of Origin composition incomplete");
			}
			OriginRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
			foreach (OriginRun originRun in array)
			{
				active[originRun.Id.ToString("N")] = originRun.Owner;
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
				OriginRun originRun = runs.Find(actor, text2, now);
				if (originRun == null || originRun.Closed)
				{
					active.Remove(text2);
				}
				else if (originRun.Expired(now))
				{
					if (!originRun.StartedAt.HasValue || originRun.Finished != OriginRun.Outcome.None || originRun.AbnormalOutcome == OriginRun.Outcome.None)
					{
						goto IL_010b;
					}
					if ((object)runs.Finish(actor, text2, null, rewards, Response, now) != null)
					{
						originRun = runs.Find(actor, text2, now);
						goto IL_010b;
					}
				}
				continue;
				IL_010b:
				string text3 = $"expire:{originRun.Attempt}";
				runs.Execute(actor, text2, text3, Encoding.UTF8.GetBytes(text3), now, (OriginRun r) =>
				{
					if (!r.Expire(now))
					{
						throw new InvalidDataException("Tower of Origin expiry changed");
					}
					return new OriginRunStore.Transition(new byte[1] { 1 });
				});
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "ORIGIN", "Pending settlement retained: " + ex.Message);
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
		OriginBattle[] array2 = battles.Values.Where((OriginBattle originBattle) => originBattle.Connection == c).ToArray();
		OriginBattle[] array3 = array2;
		foreach (OriginBattle b in array3)
		{
			if (Live(c) && Owner(c) == b.Owner)
			{
				OriginRun originRun = runs.Find(b.Owner, b.RunId, Clock.GetUtcNow());
				if (originRun != null && originRun.Closed)
				{
					await Return(b, originRun, ct);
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
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		ActiveSpecialDungeon activeSpecialDungeon = counters.FindActive(specialDungeonOwner.Account, specialDungeonOwner.Character, activeRuns);
		if (activeSpecialDungeon?.Content != "origin")
		{
			return;
		}
		DateTimeOffset utcNow = Clock.GetUtcNow();
		OriginRun originRun2 = runs.Find(specialDungeonOwner, activeSpecialDungeon.RunId, utcNow);
		if (originRun2.Closed || originRun2.Server != c.Cn115ServerNo || originRun2.Channel != c.Cn115ChannelNo || (c.QuestAdventure != null && c.QuestAdventure.Origin?.RunId != activeSpecialDungeon.RunId))
		{
			return;
		}
		active[activeSpecialDungeon.RunId] = specialDungeonOwner;
		if (!originRun2.Owns(specialDungeonOwner, c.ConnectionId))
		{
			if (originRun2.Connection == 0L)
			{
				await CloseOnLogin(c, specialDungeonOwner, activeSpecialDungeon.RunId, originRun2, utcNow, ct);
			}
		}
		else
		{
			StartTimer();
			await Advance(c, activeSpecialDungeon.RunId, ct);
		}
	}

	private async Task CloseOnLogin(GameConnectionState c, SpecialDungeonOwner owner, string id, OriginRun run, DateTimeOffset now, CancellationToken ct)
	{
		bool flag = false;
		if (run.StartedAt.HasValue && run.Finished == OriginRun.Outcome.None && run.AbnormalOutcome != OriginRun.Outcome.None)
		{
			if ((object)runs.Finish(owner, id, null, rewards, Response, now) == null)
			{
				return;
			}
			run = runs.Find(owner, id, now);
			flag = true;
		}
		string text = $"login-close:{run.Attempt}:{run.DisconnectedAt?.UtcTicks}";
		if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (OriginRun r) =>
		{
			if (!r.CloseOnLogin(owner))
			{
				throw new InvalidDataException("Tower of Origin login close changed");
			}
			return new OriginRunStore.Transition(new byte[1] { 1 });
		}) != null)
		{
			active.Remove(id);
			pending.Remove(id);
			pendingMoves.Remove(id);
			battles.Remove(id);
			log.Write(ProtocolLogLevel.Warn, "ORIGIN", $"Login after a disconnect closed the run outcome={run.Finished} floors={run.Floors} shown={run.Shown}", c.ConnectionId);
			if (flag)
			{
				await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
			}
		}
	}

	private bool Disconnect(SpecialDungeonOwner owner, string id, long connection)
	{
		DateTimeOffset now = Clock.GetUtcNow();
		OriginRun originRun = runs.Find(owner, id, now);
		if (originRun == null || originRun.Closed || originRun.Connection != connection)
		{
			return true;
		}
		string text = $"disconnect:{process}:{connection}:{originRun.Attempt}";
		return (object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (OriginRun r) =>
		{
			if (!r.Disconnect(connection, now))
			{
				throw new InvalidDataException("Tower of Origin disconnect changed");
			}
			return new OriginRunStore.Transition(new byte[1] { 1 });
		}) != null;
	}

	private async Task Advance(GameConnectionState c, string id, CancellationToken ct)
	{
		if (adventure == null || !Live(c))
		{
			return;
		}
		SettleActive();
		OriginRun run = Owned(c, id);
		SpecialDungeonOwner owner = run.Owner;
		active[id] = owner;
		OriginRun.RunState state = run.State;
		if (state != OriginRun.RunState.Fighting && state != OriginRun.RunState.Result)
		{
			return;
		}
		checked
		{
			if (run.ActorAttempt != run.Attempt)
			{
				int first = Math.Max(run.ActorNext, Math.Max((int)owner.Character + 1, c.NextOrdinaryMonster));
				string text = $"actors:{run.Attempt}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (OriginRun r) =>
				{
					if (!r.ReserveActors(first))
					{
						throw new InvalidDataException("Tower of Origin actor reservation failed");
					}
					return new OriginRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return;
				}
				run = Owned(c, id);
			}
			bool moved = false;
			if (!battles.TryGetValue(id, out OriginBattle battle) || battle.Attempt != run.Attempt || battle.Connection != c)
			{
				battles[id] = (battle = adventure.PrepareOrigin(c, run, this));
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
				moved = true;
			}
			pending.Remove(id);
			Cn115QuestAdventure.RefreshOrigin(battle, run);
			if (!battle.EntrySent)
			{
				await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
				await adventure.EnterOriginAsync(battle, ct);
			}
			else if (!battle.RoomSent)
			{
				await adventure.SendOriginRoomAsync(battle, ct);
				if (moved)
				{
					await PublishInfoAsync(battle, ct, OriginCn115.InfoType.Moved);
				}
			}
			if (battle.LoadingRequested && !battle.State.Loaded)
			{
				if (!run.RoomLoaded)
				{
					string text2 = $"load:{run.Attempt}";
					if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (OriginRun r) =>
					{
						if (!r.Load(c.ConnectionId, battle.Attempt))
						{
							throw new InvalidDataException("Tower of Origin load changed");
						}
						return new OriginRunStore.Transition(new byte[1] { 1 });
					}) == null)
					{
						return;
					}
					run = Owned(c, id);
				}
				await adventure.LoadOriginAsync(battle, ct);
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
			await PublishProgressAsync(battle, run, ct);
			await PublishLife(battle, run, force: false, ct);
			if (battle.QuestsPending)
			{
				await adventure.PublishTayberrsQuests(c, ct);
				battle.QuestsPending = false;
			}
		}
	}

	private async Task Return(OriginBattle battle, OriginRun run, CancellationToken ct)
	{
		SpecialDungeonOwner owner = run.Owner;
		CharacterRecord characterRecord = characters.Find(owner.Account, owner.Character);
		OriginRun.ReturnTown town = run.Town;
		if (!characters.SaveLocation(owner.Account, owner.Character, new CharacterLocation(town.Town, town.Area, town.X, town.Y, characterRecord.TownState)))
		{
			throw new InvalidDataException("Tower of Origin return conflict");
		}
		await adventure.ReturnOriginAsync(battle, town, ct);
		pending.Remove(battle.RunId);
		pendingMoves.Remove(battle.RunId);
		active.Remove(battle.RunId);
	}
}
