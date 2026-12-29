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

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AsrahanScriptoriumPreparation(AsrahanScriptoriumRunStore runs, SqliteSpecialDungeonStore counters, PvfAsrahanScriptoriumCatalog catalog, Func<PvfLegacyRaidScene> template, Cn115AsrahanScriptoriumAdmission admission, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115Fatigue fatigue, Cn115ContentRewards delivery, Cn115AsrahanScriptoriumRewards rewards, Cn115AsrahanScriptoriumOptions options, IProtocolLog log) : IAsyncDisposable
{
	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, AsrahanScriptoriumBattle> battles = new Dictionary<string, AsrahanScriptoriumBattle>();

	private readonly Dictionary<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> pending = new Dictionary<string, (SpecialDungeonOwner, GameConnectionState)>();

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private Cn115QuestAdventure? adventure;

	private bool recovered;

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timer;

	private readonly HashSet<SpecialDungeonOwner> deliveryViewsPending = new HashSet<SpecialDungeonOwner>();

	private readonly Dictionary<string, int> townDeliveries = new Dictionary<string, int>();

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
			case 2200:
			case 2201:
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
		byte[] keys = c.Cn115KeyMaterial;
		bool flag3 = opcode == 16 && frame.Length == 45;
		Cn115DungeonEntry? cn115DungeonEntry = (flag3 ? Cn115DungeonEntry.Parse(Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false)) : ((Cn115DungeonEntry?)null));
		SpecialDungeonOwner owner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		if (opcode == 15 && frame.Length == 21)
		{
			if ((object)savedSpecialDungeon == null)
			{
				goto IL_14b7;
			}
			if (savedSpecialDungeon.Content == "asrahan-scriptorium")
			{
				AsrahanScriptoriumRun asrahanScriptoriumRun = runs.Find(owner, savedSpecialDungeon.RunId);
				if (asrahanScriptoriumRun != null && asrahanScriptoriumRun.State == AsrahanScriptoriumRun.RunState.Ready)
				{
					goto IL_14b7;
				}
			}
		}
		goto IL_0203;
		IL_0203:
		if (!(savedSpecialDungeon?.Content == "asrahan-scriptorium") && c.QuestAdventure?.AsrahanScriptorium == null && cn115DungeonEntry?.Dungeon != catalog.Dungeon)
		{
			return false;
		}
		try
		{
			if (flag3 && cn115DungeonEntry.HasValue)
			{
				Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
				if (valueOrDefault.Quest == 0 && valueOrDefault.Dungeon == catalog.Dungeon && valueOrDefault.Difficulty == catalog.Difficulty)
				{
					if ((object)savedSpecialDungeon != null)
					{
						AsrahanScriptoriumRun asrahanScriptoriumRun2 = runs.Find(owner, savedSpecialDungeon.RunId);
						if (asrahanScriptoriumRun2 == null || asrahanScriptoriumRun2.State != AsrahanScriptoriumRun.RunState.Ready)
						{
							goto IL_0416;
						}
					}
					await Enter(c, ct);
					return true;
				}
			}
			goto IL_0416;
			IL_040f:
			return true;
			IL_0416:
			string id = c.QuestAdventure?.AsrahanScriptorium?.RunId ?? ((savedSpecialDungeon?.Content == "asrahan-scriptorium") ? savedSpecialDungeon.RunId : null);
			if (id == null)
			{
				return true;
			}
			await Advance(c, id, ct);
			AsrahanScriptoriumRun run = Owned(c, id);
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure == null)
			{
				goto IL_040f;
			}
			AsrahanScriptoriumBattle b = questAdventure.AsrahanScriptorium;
			if (b == null || b.RunId != id || b.Generation != run.Generation || !b.EntrySent || !b.RoomSent)
			{
				goto IL_040f;
			}
			if (opcode == 42 && frame.Length == 13)
			{
				if (!questAdventure.Loaded)
				{
					return true;
				}
				if ((uint)(run.State - 5) > 1u)
				{
					string text = $"leave:{run.Generation}";
					if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), (AsrahanScriptoriumRun r) =>
					{
						if (!r.Leave(c.ConnectionId, b.Generation))
						{
							throw new InvalidDataException("Scriptorium leave is not available");
						}
						return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 });
					}) == null)
					{
						return true;
					}
				}
				else if (!run.Closed)
				{
					RequestExit(c, b);
				}
				b.ExitPending = true;
				await Send(c, 1, 42, new byte[1] { 1 }, ct);
				await Advance(c, id, ct);
				return true;
			}
			byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
			if (opcode == 37 && array.Length == 16 && ((ReadOnlySpan<byte>)array.AsSpan()).IndexOfAnyExcept((byte)0) < 0)
			{
				b.LoadingRequested = true;
				await Advance(c, id, ct);
				return true;
			}
			if (!questAdventure.Loaded || !run.Loaded)
			{
				return true;
			}
			switch (opcode)
			{
			case 2200:
			{
				AsrahanScriptoriumCn115.Choice choice = AsrahanScriptoriumCn115.ParseChoice(array);
				flag = !b.KeySent || run.Dead;
				if (!flag)
				{
					flag = (uint)(run.State - 2) > 2u;
				}
				if (flag)
				{
					return true;
				}
				string key2 = $"gate:{run.Floor}";
				if (run.State == AsrahanScriptoriumRun.RunState.Key && (object)runs.Execute(owner, id, key2, new byte[1] { choice.Continue ? ((byte)1) : ((byte)0) }, (AsrahanScriptoriumRun r) =>
				{
					if (!(choice.Continue ? r.Open(c.ConnectionId, b.Generation) : r.Leave(c.ConnectionId, b.Generation)))
					{
						throw new InvalidDataException("Scriptorium key changed");
					}
					return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return true;
				}
				run = Owned(c, id);
				if (!choice.Continue && !run.ExitRequested)
				{
					return true;
				}
				b.ChoiceSent = false;
				await Advance(c, id, ct);
				return true;
			}
			case 2201:
			{
				AsrahanScriptoriumCn115.ExclusionSelection exclusions = AsrahanScriptoriumCn115.ParseExclusions(array);
				flag = !b.ExclusionsSent;
				if (!flag)
				{
					flag = (uint)(run.State - 3) > 1u;
				}
				if (flag)
				{
					return true;
				}
				string text2 = $"exclude:{run.Floor}";
				if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2 + ":" + string.Join(',', exclusions.Keys)), (AsrahanScriptoriumRun r) =>
				{
					if (!r.Exclude(c.ConnectionId, b.Generation, exclusions.Keys))
					{
						throw new InvalidDataException("Scriptorium exclusions changed");
					}
					return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return true;
				}
				b.ExcludedSent = false;
				await Advance(c, id, ct);
				return true;
			}
			case 45:
				if (array.Length == 128 && run.State == AsrahanScriptoriumRun.RunState.Moving && b.ChoiceSent)
				{
					PvfAsrahanScriptoriumCatalog.Room room = catalog.Rooms.Single((PvfAsrahanScriptoriumCatalog.Room r) => r.Map == catalog.Floors[run.Floor + 1].Map);
					if (array[0] != room.X || array[1] != room.Y)
					{
						return true;
					}
					string key = $"move:{run.Generation}";
					if ((object)runs.Execute(owner, id, key, array, (AsrahanScriptoriumRun r) =>
					{
						if (!r.Move(c.ConnectionId, b.Generation, run.Floor + 1))
						{
							throw new InvalidDataException("Scriptorium floor changed");
						}
						return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 });
					}) == null)
					{
						return true;
					}
					AsrahanScriptoriumRun run2 = Owned(c, id);
					AsrahanScriptoriumBattle asrahanScriptoriumBattle = adventure.PrepareAsrahanScriptorium(c, run2, template().Profile, this);
					asrahanScriptoriumBattle.EntrySent = true;
					asrahanScriptoriumBattle.Placement = MoveMapCn115.Placement(array);
					asrahanScriptoriumBattle.State.EntryDirection = 1;
					battles[id] = asrahanScriptoriumBattle;
					await Advance(c, id, ct);
					return true;
				}
				break;
			}
			if (opcode == 39)
			{
				int num = array.Length;
				if (num >= 88 && num <= 512 && array.Length % 8 == 0 && run.State == AsrahanScriptoriumRun.RunState.Fighting && !run.Dead)
				{
					ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(array);
					AsrahanScriptoriumWaves.Actor killed = run.Encounter.Alive.SingleOrDefault((AsrahanScriptoriumWaves.Actor a) => a.Sequence == actor);
					if ((object)killed == null || !b.ActorsSent.Contains(actor))
					{
						return true;
					}
					string key3 = $"kill:{run.Floor}:{killed.Wave}:{killed.Slot}";
					if ((object)runs.Execute(owner, id, key3, Encoding.UTF8.GetBytes($"{key3}:{killed.Monster}"), (AsrahanScriptoriumRun r) =>
					{
						if (!r.Kill(c.ConnectionId, b.Generation, actor, killed.Monster, (AsrahanScriptoriumWaves encounter, AsrahanScriptoriumWaves.Actor death) => rewards.Prepare(r.Seed, encounter, death)))
						{
							throw new InvalidDataException("Scriptorium actor changed");
						}
						return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 })
						{
							Experience = adventure.AsrahanScriptoriumExperience(b),
							Quests = adventure.AsrahanScriptoriumQuestPlan(b, r, killed.Monster, id + ":" + key3)
						};
					}) != null)
					{
						b.QuestsPending = true;
						await Advance(c, id, ct);
					}
					return true;
				}
			}
			if (run.AllFloorsCleared && b.ClearSent)
			{
				if (opcode == 46 && Cn110SettlementRequest.HasSupportedBodyLength(array.Length))
				{
					await adventure.CardsAsrahanScriptoriumAsync(b, ct);
				}
				else
				{
					ushort num2 = opcode;
					bool flag4 = (((uint)(num2 - 69) <= 1u || num2 == 1426) ? true : false);
					if (flag4 && frame.Length == 13 && adventure != null)
					{
						await adventure.AcknowledgeSeonCardAsync(c, (ushort)((opcode == 1426) ? 71 : opcode), ct);
					}
					else if (opcode == 72 && array.Length == 16 && array[0] == 1 && array[1] <= 2 && array[2] <= 1 && ((ReadOnlySpan<byte>)array.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
					{
						if (!run.Closed)
						{
							RequestExit(c, b);
						}
						b.ExitPending = true;
						b.ExitOption = array[1];
						await Advance(c, id, ct);
					}
				}
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "SCRIPTORIUM", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
		}
		return true;
		IL_14b7:
		if (c.QuestAdventure == null && admission.AtGate(c) && adventure != null && Cn115DungeonEntry.IsMenuRequest(Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false), c.PreviousQuestSettlement?.Id))
		{
			await adventure.MenuTayberrsAsync(c, template().Profile, ct);
			return true;
		}
		goto IL_0203;
	}

	private void RequestExit(GameConnectionState c, AsrahanScriptoriumBattle b)
	{
		string text = $"exit:{b.Generation}";
		if ((object)runs.Execute(b.Owner, b.RunId, text, Encoding.UTF8.GetBytes(text), (AsrahanScriptoriumRun r) =>
		{
			if (!r.RequestExit(c.ConnectionId, b.Generation))
			{
				throw new InvalidDataException("Scriptorium result exit changed");
			}
			return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 });
		}) == null)
		{
			throw new InvalidDataException("Scriptorium exit conflict");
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
			throw new InvalidOperationException("Scriptorium already attached");
		}
		adventure = engine;
		engine.AsrahanScriptorium = this;
		engine.Fatigue = fatigue;
	}

	private AsrahanScriptoriumRun Owned(GameConnectionState c, string id)
	{
		AsrahanScriptoriumRun asrahanScriptoriumRun = runs.Find(Owner(c), id);
		if (asrahanScriptoriumRun == null || !asrahanScriptoriumRun.Owns(Owner(c), c.ConnectionId))
		{
			throw new InvalidDataException("Scriptorium connection does not own run");
		}
		return asrahanScriptoriumRun;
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
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Scriptorium", ct);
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
		AsrahanScriptoriumRun asrahanScriptoriumRun;
		if ((object)savedSpecialDungeon == null)
		{
			CharacterRecord characterRecord = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character) ?? throw new InvalidDataException("Missing Scriptorium entry owner");
			asrahanScriptoriumRun = new AsrahanScriptoriumRun(catalog, options, specialDungeonOwner, c.ConnectionId, new AsrahanScriptoriumRun.ReturnTown(c.QuestTownId ?? characterRecord.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : characterRecord.AreaId, c.QuestTownId.HasValue ? c.QuestTownX : characterRecord.X, c.QuestTownId.HasValue ? c.QuestTownY : characterRecord.Y), c.Cn115ServerNo, c.Cn115ChannelNo, Cn115AsrahanScriptoriumOptions.Week(utcNow), (uint)Random.Shared.NextInt64());
			admission.Quote(c, asrahanScriptoriumRun, utcNow);
			if ((object)runs.Create(specialDungeonOwner, asrahanScriptoriumRun, utcNow) == null)
			{
				throw new InvalidDataException("Scriptorium creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "asrahan-scriptorium")
			{
				throw new InvalidDataException("Another paid run owns this character");
			}
			asrahanScriptoriumRun = Owned(c, savedSpecialDungeon.RunId);
		}
		string text = asrahanScriptoriumRun.Id.ToString("N");
		active[text] = specialDungeonOwner;
		pending[text] = (specialDungeonOwner, c);
		if ((object)runs.Admit(specialDungeonOwner, text, c.ConnectionId, admission.Quote(c, asrahanScriptoriumRun, utcNow), utcNow) == null)
		{
			throw new InvalidDataException("Scriptorium admission conflict");
		}
		StartTimer();
		await Advance(c, text, ct);
	}

	private void Warn(GameConnectionState c, Exception e)
	{
		log.Write(ProtocolLogLevel.Warn, "SCRIPTORIUM", "Committed projection retained: " + e.Message, c.ConnectionId);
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
					GameConnectionState[] array = battles.Values.Select((AsrahanScriptoriumBattle b) => b.Connection).Concat(pending.Values.Select(((SpecialDungeonOwner Owner, GameConnectionState Connection) p) => p.Connection)).Distinct()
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

	private AsrahanScriptoriumRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		AsrahanScriptoriumBattle asrahanScriptoriumBattle = state.AsrahanScriptorium ?? throw new InvalidDataException("Missing Scriptorium scene");
		AsrahanScriptoriumRun asrahanScriptoriumRun = Owned(c, asrahanScriptoriumBattle.RunId);
		if (c.QuestAdventure != state || asrahanScriptoriumBattle.Connection != c || asrahanScriptoriumBattle.Generation != asrahanScriptoriumRun.Generation || !state.Loaded || !asrahanScriptoriumRun.Loaded || state.Clear || state.Settled || asrahanScriptoriumRun.State != AsrahanScriptoriumRun.RunState.Fighting)
		{
			throw new InvalidDataException("Scriptorium life belongs to another scene");
		}
		return asrahanScriptoriumRun;
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState state = c.QuestAdventure ?? throw new InvalidDataException("Missing Scriptorium scene");
		AsrahanScriptoriumRun run = OwnedScene(c, state);
		return runs.PrepareBattleUse(run.Owner, run.Id.ToString("N"), (AsrahanScriptoriumRun r) => r.Owns(run.Owner, c.ConnectionId) && r.Generation == run.Generation && !r.Dead);
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		AsrahanScriptoriumRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Scriptorium death not owned");
		}
		string key = $"death:{run.Generation}:{death.Generation}";
		if ((object)runs.Execute(run.Owner, run.Id.ToString("N"), key, JsonSerializer.SerializeToUtf8Bytes(death), (AsrahanScriptoriumRun r) =>
		{
			if (!r.Die(c.ConnectionId, run.Generation, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("Scriptorium death changed");
			}
			return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 });
		}) == null)
		{
			throw new InvalidDataException("Scriptorium death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		AsrahanScriptoriumRun run = OwnedScene(c, state);
		if (death.Character != run.Owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Scriptorium revive not owned");
		}
		return runs.PrepareBattleUse(run.Owner, run.Id.ToString("N"), (AsrahanScriptoriumRun r) => r.Owns(run.Owner, c.ConnectionId) && r.Revive(c.ConnectionId, run.Generation, death.Generation));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		AsrahanScriptoriumRun run = OwnedScene(c, state);
		await PublishLife(state.AsrahanScriptorium, run, ct);
	}

	private async Task PublishLife(AsrahanScriptoriumBattle b, AsrahanScriptoriumRun run, CancellationToken ct)
	{
		if (b.State.Loaded && run.LifeGeneration != 0)
		{
			DungeonCharacterLife life = new DungeonCharacterLife(run.Owner.Character, run.LifeGeneration, run.Dead, run.LifeX, run.LifeY);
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
				throw new InvalidOperationException("Scriptorium composition incomplete");
			}
			AsrahanScriptoriumRun[] array = runs.RecoverOpen();
			foreach (AsrahanScriptoriumRun asrahanScriptoriumRun in array)
			{
				active[asrahanScriptoriumRun.Id.ToString("N")] = asrahanScriptoriumRun.Owner;
			}
			recovered = true;
			StartTimer();
		}
	}

	private void SettleActive()
	{
		KeyValuePair<string, SpecialDungeonOwner>[] array = active.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			var (text2, specialDungeonOwner2) = array[i];
			try
			{
				AsrahanScriptoriumRun asrahanScriptoriumRun = runs.Find(specialDungeonOwner2, text2);
				if (asrahanScriptoriumRun == null)
				{
					active.Remove(text2);
					continue;
				}
				while (asrahanScriptoriumRun.State == AsrahanScriptoriumRun.RunState.Claimable && (object)runs.ClaimBatch(specialDungeonOwner2, text2, asrahanScriptoriumRun.Delivered, delivery, Clock.GetUtcNow()) != null)
				{
					deliveryViewsPending.Add(specialDungeonOwner2);
					asrahanScriptoriumRun = runs.Find(specialDungeonOwner2, text2);
				}
				if (asrahanScriptoriumRun.Closed && !battles.ContainsKey(text2) && !pending.ContainsKey(text2))
				{
					active.Remove(text2);
				}
			}
			catch (Exception ex) when (!(ex is OperationCanceledException))
			{
				log.Write(ProtocolLogLevel.Warn, "SCRIPTORIUM", "Pending delivery retained: " + ex.Message);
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
		string key;
		(SpecialDungeonOwner, GameConnectionState) value;
		foreach (KeyValuePair<string, (SpecialDungeonOwner, GameConnectionState)> keyValuePair in array)
		{
			keyValuePair.Deconstruct(out key, out value);
			string text = key;
			(SpecialDungeonOwner, GameConnectionState) tuple = value;
			if ((!Live(c) || Owner(c) != tuple.Item1) && Disconnect(tuple.Item1, text, c.ConnectionId))
			{
				pending.Remove(text);
			}
		}
		AsrahanScriptoriumBattle[] array2 = battles.Values.Where((AsrahanScriptoriumBattle b) => b.Connection == c).ToArray();
		AsrahanScriptoriumBattle[] array3 = array2;
		foreach (AsrahanScriptoriumBattle asrahanScriptoriumBattle in array3)
		{
			if (Live(c) && Owner(c) == asrahanScriptoriumBattle.Owner)
			{
				await Advance(c, asrahanScriptoriumBattle.RunId, ct);
			}
			else if (Disconnect(asrahanScriptoriumBattle.Owner, asrahanScriptoriumBattle.RunId, c.ConnectionId))
			{
				battles.Remove(asrahanScriptoriumBattle.RunId);
				if (c.QuestAdventure == asrahanScriptoriumBattle.State)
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
		if (deliveryViewsPending.Contains(owner))
		{
			await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
			deliveryViewsPending.Remove(owner);
		}
		KeyValuePair<string, (SpecialDungeonOwner, GameConnectionState)>[] array4 = pending.Where((KeyValuePair<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)> p) => p.Value.Connection == c && p.Value.Owner == owner).ToArray();
		KeyValuePair<string, (SpecialDungeonOwner Owner, GameConnectionState Connection)>[] array5 = array4;
		foreach (KeyValuePair<string, (SpecialDungeonOwner, GameConnectionState)> keyValuePair2 in array5)
		{
			keyValuePair2.Deconstruct(out key, out value);
			string id = key;
			AsrahanScriptoriumRun asrahanScriptoriumRun = runs.Find(owner, id);
			if (asrahanScriptoriumRun != null && asrahanScriptoriumRun.ExitRequested)
			{
				await Advance(c, id, ct);
			}
		}
		ActiveSpecialDungeon activeSpecialDungeon = counters.FindActive(owner.Account, owner.Character, activeRuns);
		if (activeSpecialDungeon?.Content != "asrahan-scriptorium")
		{
			return;
		}
		AsrahanScriptoriumRun asrahanScriptoriumRun2 = runs.Find(owner, activeSpecialDungeon.RunId);
		if (asrahanScriptoriumRun2.Closed || asrahanScriptoriumRun2.Server != c.Cn115ServerNo || asrahanScriptoriumRun2.Channel != c.Cn115ChannelNo || (c.QuestAdventure != null && c.QuestAdventure.AsrahanScriptorium?.RunId != activeSpecialDungeon.RunId))
		{
			return;
		}
		active[activeSpecialDungeon.RunId] = owner;
		if (asrahanScriptoriumRun2.State == AsrahanScriptoriumRun.RunState.Ready && asrahanScriptoriumRun2.Period != Cn115AsrahanScriptoriumOptions.Week(Clock.GetUtcNow()))
		{
			string text2 = "cancel-stale-ready";
			if ((object)runs.Execute(owner, activeSpecialDungeon.RunId, text2, Encoding.UTF8.GetBytes(text2), (AsrahanScriptoriumRun r) =>
			{
				if (!r.CancelReady())
				{
					throw new InvalidDataException("Scriptorium stale entry changed");
				}
				return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 });
			}) != null)
			{
				pending.Remove(activeSpecialDungeon.RunId);
				active.Remove(activeSpecialDungeon.RunId);
			}
			return;
		}
		if (!asrahanScriptoriumRun2.Owns(owner, c.ConnectionId))
		{
			if (asrahanScriptoriumRun2.Connection != 0L)
			{
				return;
			}
			string text3 = $"reconnect:{process}:{c.ConnectionId}:{asrahanScriptoriumRun2.Generation}";
			if ((object)runs.Execute(owner, activeSpecialDungeon.RunId, text3, Encoding.UTF8.GetBytes(text3), (AsrahanScriptoriumRun r) =>
			{
				if (!r.Reconnect(owner, c.ConnectionId))
				{
					throw new InvalidDataException("Scriptorium reconnect changed");
				}
				return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 });
			}) == null)
			{
				return;
			}
		}
		pending[activeSpecialDungeon.RunId] = (owner, c);
		StartTimer();
		await Advance(c, activeSpecialDungeon.RunId, ct);
	}

	private bool Disconnect(SpecialDungeonOwner owner, string id, long connection)
	{
		AsrahanScriptoriumRun asrahanScriptoriumRun = runs.Find(owner, id);
		if (asrahanScriptoriumRun == null || asrahanScriptoriumRun.Closed || asrahanScriptoriumRun.Connection != connection)
		{
			return true;
		}
		string text = $"disconnect:{process}:{connection}:{asrahanScriptoriumRun.Generation}";
		return (object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), (AsrahanScriptoriumRun r) =>
		{
			if (!r.Disconnect(connection))
			{
				throw new InvalidDataException("Scriptorium disconnect changed");
			}
			return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 });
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
		AsrahanScriptoriumRun run = Owned(c, id);
		active[id] = run.Owner;
		AsrahanScriptoriumRun.RunState state = run.State;
		if (((state == AsrahanScriptoriumRun.RunState.Ready || state == AsrahanScriptoriumRun.RunState.Cancelled) ? 1 : 0) != 0)
		{
			return;
		}
		SettleActive();
		run = Owned(c, id);
		if ((run.ExitRequested || run.Closed) && !battles.ContainsKey(id))
		{
			if (!townDeliveries.TryGetValue(id, out var value) || value != run.Delivered)
			{
				await inventory.SendBagsAsync(c, characters.Find(run.Owner.Account, run.Owner.Character), ct);
				townDeliveries[id] = run.Delivered;
			}
			if (run.Closed)
			{
				pending.Remove(id);
				active.Remove(id);
				townDeliveries.Remove(id);
			}
			return;
		}
		if (!battles.TryGetValue(id, out AsrahanScriptoriumBattle b) || b.Generation != run.Generation || b.Connection != c)
		{
			battles[id] = (b = adventure.PrepareAsrahanScriptorium(c, run, template().Profile, this));
		}
		pending.Remove(id);
		Cn115QuestAdventure.RefreshAsrahanScriptorium(b, run);
		if (!b.EntrySent)
		{
			await inventory.SendBagsAsync(c, characters.Find(run.Owner.Account, run.Owner.Character), ct);
			await adventure.EnterAsrahanScriptoriumAsync(b, ct);
		}
		else if (!b.RoomSent)
		{
			await adventure.SendAsrahanScriptoriumRoomAsync(b, ct);
		}
		if (b.LoadingRequested && !b.State.Loaded)
		{
			if (!run.Loaded)
			{
				int first = Math.Max(run.LastSequence + 1, Math.Max(checked((int)run.Owner.Character + 1), c.NextOrdinaryMonster));
				string text = $"load:{run.Generation}";
				if ((object)runs.Execute(run.Owner, id, text, Encoding.UTF8.GetBytes(text), (AsrahanScriptoriumRun r) =>
				{
					if (!r.Load(c.ConnectionId, b.Generation, first))
					{
						throw new InvalidDataException("Scriptorium load changed");
					}
					return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 });
				}) == null)
				{
					return;
				}
				run = Owned(c, id);
			}
			await adventure.LoadAsrahanScriptoriumAsync(b, ct);
		}
		if (!b.State.Loaded)
		{
			return;
		}
		if (run.State == AsrahanScriptoriumRun.RunState.Fighting && !run.Dead && run.Encounter.Alive.Length == 0)
		{
			int first2 = Math.Max(run.LastSequence + 1, Math.Max(checked((int)run.Owner.Character + 1), c.NextOrdinaryMonster));
			string text2 = $"wave:{run.Floor}:{run.Encounter.NextWave}";
			if ((object)runs.Execute(run.Owner, id, text2, Encoding.UTF8.GetBytes(text2), (AsrahanScriptoriumRun r) =>
			{
				if (r.Activate(c.ConnectionId, b.Generation, first2) == null)
				{
					throw new InvalidDataException("Scriptorium wave changed");
				}
				return new AsrahanScriptoriumRunStore.Transition(new byte[1] { 1 });
			}) == null)
			{
				return;
			}
			run = Owned(c, id);
		}
		Cn115QuestAdventure.RefreshAsrahanScriptorium(b, run);
		foreach (AsrahanScriptoriumWaves.Actor actor in run.Encounter.History.Where((AsrahanScriptoriumWaves.Actor a) => a.Dead && b.ActorsSent.Contains(a.Sequence) && !b.DeathsSent.Contains(a.Sequence)))
		{
			await adventure.SendTotalWarLootDeath(c, actor.Sequence, Array.Empty<DungeonDropCn115.Drop>(), catalog.ActorRank(actor.Monster) == 3, ct);
			b.DeathsSent.Add(actor.Sequence);
		}
		AsrahanScriptoriumLedger.Gate gate = run.Gate;
		HashSet<int> hashSet;
		if ((object)gate != null)
		{
			int[] choices = gate.Choices;
			if (choices != null && !b.ExcludedSent)
			{
				hashSet = gate.System.Concat(choices).ToHashSet();
				goto IL_0a6a;
			}
		}
		hashSet = new HashSet<int>();
		goto IL_0a6a;
		IL_0a6a:
		HashSet<int> restoredKeys = hashSet;
		await PublishRewards(b, run.Rewards.Rows.Where((AsrahanScriptoriumLedger.Row r) => !r.Returned || restoredKeys.Contains(r.Key)).ToArray(), ct);
		byte[] phase = AsrahanScriptoriumCn115.State(run.Encounter.SpecialCompleted, run.Encounter.NativeRareKind);
		if (b.PhaseView == null || !phase.SequenceEqual(b.PhaseView))
		{
			await Send(c, 0, 2527, phase, ct);
			b.PhaseView = phase;
		}
		AsrahanScriptoriumWaves.Actor[] spawn = run.Encounter.Alive.Where((AsrahanScriptoriumWaves.Actor a) => !b.ActorsSent.Contains(a.Sequence)).ToArray();
		if (spawn.Length != 0)
		{
			PvfAsrahanScriptoriumCatalog.Room cell = catalog.Rooms.Single((PvfAsrahanScriptoriumCatalog.Room r) => r.Map == run.Encounter.Map);
			byte[] body = BakalBattleCn115.EncodeMonsters(spawn.Select((AsrahanScriptoriumWaves.Actor a) => checked(new BakalBattleCn115.Monster((sbyte)cell.X, (sbyte)cell.Y, a.Sequence, (uint)a.Monster, (byte)catalog.BasisLevel, catalog.ActorRank(a.Monster), 0, 0))).ToArray());
			await Send(c, 0, 2194, body, ct);
			AsrahanScriptoriumWaves.Actor[] array = spawn;
			foreach (AsrahanScriptoriumWaves.Actor actor2 in array)
			{
				b.ActorsSent.Add(actor2.Sequence);
			}
		}
		state = run.State;
		if ((uint)(state - 2) <= 2u && !b.KeySent)
		{
			await Send(c, 0, 2524, AsrahanScriptoriumCn115.KeyReady(), ct);
			b.KeySent = true;
		}
		if (!b.ChoiceSent && ((object)run.Gate != null || (run.ExitRequested && b.KeySent)))
		{
			await Send(c, 1, 2200, AsrahanScriptoriumCn115.ChoiceAccepted(!run.ExitRequested, run.Gate?.Intact ?? true, options.GateReserved), ct);
			b.ChoiceSent = true;
		}
		AsrahanScriptoriumLedger.Gate gate2 = run.Gate;
		if ((object)gate2 != null && !gate2.Intact)
		{
			if (!b.ExclusionsSent)
			{
				await Send(c, 0, 2526, AsrahanScriptoriumCn115.Exclusions(gate2.Candidates, gate2.System, gate2.Required), ct);
				b.ExclusionsSent = true;
			}
			if (gate2.Choices != null && !b.ExcludedSent)
			{
				await Send(c, 1, 2201, AsrahanScriptoriumCn115.ExclusionsAccepted(), ct);
				b.ExcludedSent = true;
				await PublishRewards(b, run.Retained, ct);
			}
		}
		if (run.AllFloorsCleared && !b.ClearSent)
		{
			await Send(c, 0, 31, Convert.FromHexString(b.State.Profile.ClearHex), ct);
			b.ClearSent = true;
		}
		await PublishLife(b, run, ct);
		if (b.QuestsPending)
		{
			await adventure.PublishAsrahanLibraryQuests(c, ct);
			b.QuestsPending = false;
		}
		if (run.ExitRequested || b.ExitPending)
		{
			await inventory.SendBagsAsync(c, characters.Find(run.Owner.Account, run.Owner.Character), ct);
			await adventure.ReturnAsrahanScriptoriumAsync(b, run.Town, ct);
			battles.Remove(id);
			if (run.Closed)
			{
				active.Remove(id);
				pending.Remove(id);
			}
			else
			{
				pending[id] = (run.Owner, c);
			}
		}
	}

	private static async Task PublishRewards(AsrahanScriptoriumBattle b, AsrahanScriptoriumLedger.Row[] rows, CancellationToken ct)
	{
		byte[] preview = AsrahanScriptoriumCn115.Rewards(rows.Select((AsrahanScriptoriumLedger.Row row) =>
		{
			byte[] array = row.Reward.Item.State.ToArray();
			BinaryPrimitives.WriteInt16LittleEndian(array, checked((short)row.Key));
			return array;
		}).ToArray());
		if (b.RewardView == null || !preview.SequenceEqual(b.RewardView))
		{
			await Send(b.Connection, 0, 2525, preview, ct);
			b.RewardView = preview;
		}
	}
}
