using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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

public sealed partial class Cn115TotalWarPreparation(Cn115PartyDirectory parties, TotalWarRunStore runs, SqliteSpecialDungeonStore counters, PvfTotalWarCatalog rules, IProtocolLog log) : IAsyncDisposable
{
	private sealed class Departure(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member member)
	{
		public Cn115PartyDirectory.Snapshot Party = party;

		public Cn115PartyDirectory.Member Member = member;

		public int Step;
	}

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, TotalWarBattle> battles = new Dictionary<string, TotalWarBattle>();

	private readonly Dictionary<(string Run, long Character), ushort> returning = new Dictionary<(string, long), ushort>();

	private Cn115QuestAdventure? adventure;

	private Func<TotalWarRun, QuestAdventureProfile>? scenes;

	private readonly Dictionary<(long Connection, long Character), Departure> departures = new Dictionary<(long, long), Departure>();

	private readonly HashSet<string> dirtyRosters = new HashSet<string>();

	private readonly HashSet<(string Run, long Attempt, long Connection, long Epoch)> potionViews = new HashSet<(string, long, long, long)>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timerLoop;

	private bool recovered;

	private readonly Dictionary<(string Run, long Connection, ushort Opcode), byte[]> projected = new Dictionary<(string, long, ushort), byte[]>();

	private readonly HashSet<(string Run, long Connection)> resultViews = new HashSet<(string, long)>();

	private readonly Dictionary<(string Run, PvfTotalWarCatalog.Cell Cell, int Slot), TotalWarRun.GroundDrop[]> pendingLoot = new Dictionary<(string, PvfTotalWarCatalog.Cell, int), TotalWarRun.GroundDrop[]>();

	public SemaphoreSlim? OperationGate { get; set; }

	public PvfSpecialChannelCatalog? Channels { get; set; }

	public SqliteCharacterStore? Characters { get; set; }

	public Cn115Inventory? Inventory { get; set; }

	public Cn115TotalWarWireOptions Wire { get; set; } = new Cn115TotalWarWireOptions();

	public TimeSpan GameUtcOffset { get; set; } = TimeSpan.FromHours(8);

	public TimeSpan ResetClock { get; set; }

	public Cn115TotalWarAwards? Awards { get; set; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; set; }

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public Func<TotalWarRun, CancellationToken, Task>? Publish { get; set; }

	public PvfDungeonPotionCatalog? PotionRules { get; set; }

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; set; }

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			TotalWarBattle battle = c.QuestAdventure?.TotalWar;
			if (battle != null && GmRoomTarget.PartyReady(c, battle.Members.Select((TotalWarBattle.Participant p) => (Connection: p.Connection, State: p.State, Account: p.Account, Character: p.Character))))
			{
				SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
				TotalWarRun run = OwnedRun(c, battle.RunId);
				if (owner.Character != run.Leader || battle.Members.Any((TotalWarBattle.Participant p) => !run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
				{
					return false;
				}
				if ((object)runs.Execute(owner, battle.RunId, target.Receipt, target.Identity, Clock.GetUtcNow(), (TotalWarRun next) =>
				{
					if (!next.Owns(owner.Account, owner.Character, c.ConnectionId) || !next.Move(owner.Character, battle.Attempt, new PvfTotalWarCatalog.Cell(target.X, target.Y), Clock.GetUtcNow(), allowUncleared: true))
					{
						throw new InvalidDataException("GM Total War door is unavailable");
					}
					return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return false;
				}
				run = OwnedRun(c, battle.RunId);
				Cn115QuestAdventure.RefreshTotalWar(battle, run);
				await adventure.MoveTotalWarAsync(battle, target.Room, target.Direction, target.Placement, ct);
				if (Publish != null)
				{
					await Publish(run, ct);
				}
				return true;
			}
		}
		return false;
	}

	private static bool TryTotalWarRecord(TotalWarRun run, QuestAdventureState state, ushort actor, out int slot, out byte[] record)
	{
		TotalWarBattle totalWar = state.TotalWar;
		PvfTotalWarCatalog.Cell cell = TotalWarBattle.Cell(state.CurrentRoom);
		TotalWarBattle.PatrolActor patrolActor = totalWar.PatrolActors.SingleOrDefault((TotalWarBattle.PatrolActor a) => a.Actor == actor);
		if ((object)patrolActor != null)
		{
			slot = patrolActor.Slot;
			record = patrolActor.Record;
			if (!run.SceneActorAlive(cell, slot))
			{
				return run.SceneDeaths.Contains(new TotalWarRun.SceneDeath(cell, slot));
			}
			return true;
		}
		byte[][] records = state.CurrentRoom.Map.Records;
		slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		record = ((slot < 0) ? Array.Empty<byte>() : records[slot]);
		uint monster = ((slot >= 0) ? BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)) : 0u);
		if (slot >= 0)
		{
			return !totalWar.PatrolActors.Any((TotalWarBattle.PatrolActor a) => a.Monster == monster);
		}
		return false;
	}

	public void AttachRewards(SqliteInventoryStore storage, Cn115ContentRewards rewards)
	{
		Awards = new Cn115TotalWarAwards(rules, runs, storage, rewards);
	}

	public string Period(DateTimeOffset now)
	{
		return (Channels ?? throw new InvalidOperationException("Missing special channel catalog")).Week(now, GameUtcOffset, ResetClock, rules.WeeklyResetDay);
	}

	public async Task HandleStartAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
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
		long character = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party == null)
		{
			return;
		}
		PartyCn115.CreateRequest options = party.Options;
		if ((object)options == null || options.Mode != 12)
		{
			return;
		}
		try
		{
			if (frame.Length != 13 || party.Closing || party.Leader != character || OperationGate == null || adventure == null || scenes == null || Awards == null)
			{
				throw new InvalidDataException("Total War start is unavailable");
			}
			DateTimeOffset now = Clock.GetUtcNow();
			SpecialDungeonOwner actor = new SpecialDungeonOwner(valueOrDefault, character);
			string runId = party.RunId;
			if (runId != null)
			{
				TotalWarRun totalWarRun = OwnedRun(c, runId);
				if (totalWarRun.State == TotalWarRun.RunState.Suspended)
				{
					ValidateAdmission(party, initial: false);
					string text = $"resume:{totalWarRun.Attempt}";
					if ((object)runs.Execute(actor, runId, text, Encoding.UTF8.GetBytes(text), now, (TotalWarRun next) =>
					{
						if (!next.Resume(character, now))
						{
							throw new InvalidDataException("Total War retry is unavailable");
						}
						return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						throw new InvalidDataException("Total War retry changed");
					}
				}
				else if ((uint)totalWarRun.State > 1u)
				{
					throw new InvalidDataException("Total War already ended");
				}
			}
			else
			{
				ValidateAdmission(party, initial: true);
				TotalWarRun totalWarRun2 = new TotalWarRun(rules, character, party.Members.Select((Cn115PartyDirectory.Member m) => new TotalWarRun.Member(m.Account, m.Character, m.Connection.ConnectionId, m.Seat)).ToArray(), BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8)), now)
				{
					SquadFriendly = runs.SquadFriendly,
					Recruitment = new TotalWarRun.RecruitmentState(party.Server, party.Channel, party.Options)
				};
				QuestAdventureProfile source = scenes(totalWarRun2);
				adventure.ValidateTotalWarScenes(source, totalWarRun2);
				Cn115TotalWarState.Build(totalWarRun2, now, Wire);
				string text2 = $"start:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)runs.Start(actor, totalWarRun2, Period(now), text2, Encoding.UTF8.GetBytes(text2), new byte[1] { 1 }) == null)
				{
					throw new InvalidDataException("Total War weekly admission exhausted");
				}
				party = parties.BindRun(c, totalWarRun2.Id.ToString("N"));
				Cn115PartyDirectory.Member[] members = party.Members;
				foreach (Cn115PartyDirectory.Member member in members)
				{
					if (member.Connection != null)
					{
						member.Connection.TotalWarEntryView = null;
					}
				}
			}
			await SendResponse(c, 2065, new byte[1] { 1 }, ct);
			await AdvanceAsync(party, ct);
			StartTimer();
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "C2065 rejected: " + ex.Message, c.ConnectionId);
			await SendResponse(c, 2065, TotalWarCn115.StartFailure(Wire.StartFailureCode, Wire.StartFailureReason, Wire.StartMemberReasons), ct);
		}
	}

	private void ValidateAdmission(Cn115PartyDirectory.Snapshot party, bool initial)
	{
		if (Characters == null || Inventory == null || Channels == null || !Channels.Entries.TryGetValue(rules.Channel, out PvfSpecialChannelCatalog.Entry value) || !Channels.Towns.TryGetValue(rules.Channel, out var value2) || value2 != rules.Recruiting.Town || party.Members.Length < 1 || party.Members.Length > rules.PartyMaximum || party.Options.Capacity > rules.PartyMaximum || rules.Fatigue != 0)
		{
			throw new InvalidDataException("Total War admission catalog is unavailable");
		}
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			GameConnectionState connection = member.Connection;
			CharacterRecord characterRecord = Characters.Find(member.Account, member.Character);
			if (connection != null && !connection.Disconnected.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected && connection.Session.AccountId == member.Account && connection.Session.SelectedCharacterId == member.Character)
			{
				byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && connection.QuestAdventure == null && !connection.QuestDungeonMenu && (!connection.SceneEntrySent || connection.TutorialReturnSent) && connection.QuestTownId == rules.Waiting.Town && connection.QuestTownArea == rules.Waiting.Index && (object)characterRecord != null && characterRecord.TutorialCompleted && characterRecord.Level >= rules.MinimumLevel && !(characterRecord.Level < value.MinimumLevel) && (!initial || Inventory.Fame(characterRecord) >= rules.MinimumFame))
				{
					int? unlockQuest = value.UnlockQuest;
					if (!unlockQuest.HasValue)
					{
						continue;
					}
					int valueOrDefault = unlockQuest.GetValueOrDefault();
					if (Characters.CompletedQuests(member.Account, member.Character).Contains(checked((ushort)valueOrDefault)))
					{
						continue;
					}
				}
			}
			throw new InvalidDataException("Total War member is not eligible in the waiting area");
		}
	}

	private static async Task SendResponse(GameConnectionState c, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 1 : 0) != 0) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		await c.Sink.SendAsync(GamePacketCn115.Seal(1, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 Total War S{opcode}", ct);
	}

	public void AttachAdventure(Cn115QuestAdventure engine, Func<TotalWarRun, QuestAdventureProfile> scene)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Total War engine already attached");
		}
		adventure = engine;
		scenes = scene;
		engine.TotalWar = this;
		if (Publish == null)
		{
			Func<TotalWarRun, CancellationToken, Task> func = (Publish = PublishState);
		}
	}

	private TotalWarRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		TotalWarRun totalWarRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (totalWarRun == null || !totalWarRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Missing owned Total War run");
		}
		return totalWarRun;
	}

	public async Task EnterCommittedAsync(Cn115PartyDirectory.Snapshot party, CancellationToken ct)
	{
		string runId = party.RunId;
		if (runId == null || adventure == null || scenes == null)
		{
			throw new InvalidDataException("Total War scene adapter unavailable");
		}
		GameConnectionState c = party.Members.Single((Cn115PartyDirectory.Member m) => m.Character == party.Leader).Connection ?? throw new InvalidDataException("Total War leader is offline");
		TotalWarRun totalWarRun = OwnedRun(c, runId);
		if (totalWarRun.State != TotalWarRun.RunState.Fighting)
		{
			throw new InvalidDataException("Total War is not fighting");
		}
		if (!battles.TryGetValue(runId, out TotalWarBattle value) || value.Attempt != totalWarRun.Attempt)
		{
			value = adventure.PrepareTotalWar(party, scenes(totalWarRun), totalWarRun, rules);
			battles[runId] = value;
			Cn115QuestAdventure.BindTotalWar(value);
		}
		await RetryRooms(totalWarRun, ct);
	}

	public async Task<bool> HandleBattleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if (party?.Options.Mode == 12)
		{
			string id = party.RunId;
			if (id != null)
			{
				byte[] keys = c.Cn115KeyMaterial;
				if (keys != null && keys.Length == 334)
				{
					bool flag;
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
						flag = true;
						break;
					default:
						flag = false;
						break;
					}
					if (!flag)
					{
						return false;
					}
					try
					{
						await AdvanceAsync(party, ct);
						TotalWarRun run = OwnedRun(c, id);
						await RetryReturns(run, ct);
						await RetryRooms(run, ct);
						if (opcode == 46)
						{
							await HandleTotalWarClearAsync(c, party, run, frame, ct);
							return true;
						}
						switch (opcode)
						{
						case 72:
							await HandleNavigation(c, party, run, frame, ct);
							return true;
						case 69:
						case 70:
						case 71:
						case 1426:
							if (run.State == TotalWarRun.RunState.Result && resultViews.Contains((id, c.ConnectionId)) && adventure != null)
							{
								ushort num = opcode;
								bool flag2 = (((uint)(num - 69) <= 1u || num == 1426) ? true : false);
								if (flag2 && frame.Length == 13)
								{
									await adventure.AcknowledgeSeonCardAsync(c, (ushort)((opcode == 1426) ? 71 : opcode), ct);
								}
								else if (opcode == 71 && frame.Length == 21 && ((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false).AsSpan()).IndexOfAnyExcept((byte)0) < 0)
								{
									await adventure.AcknowledgeSeonCardAsync(c, 71, ct);
								}
							}
							return true;
						case 42:
							if (frame.Length == 13 && run.State == TotalWarRun.RunState.Result && resultViews.Contains((id, c.ConnectionId)))
							{
								SpecialDungeonOwner resultOwner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
								Cn115PartyDirectory.Member[] resultFanout = ((party.Leader == resultOwner.Character) ? party.Members.Where((Cn115PartyDirectory.Member m) => m.Character != resultOwner.Character && m.Connection != null && !m.Connection.Disconnected.IsCancellationRequested && m.Connection.Session.AccountId == m.Account && m.Connection.Session.SelectedCharacterId == m.Character && resultViews.Contains((id, m.Connection.ConnectionId))).ToArray() : Array.Empty<Cn115PartyDirectory.Member>());
								string text2 = $"result-return:{resultOwner.Character}";
								if ((object)runs.Execute(resultOwner, id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (TotalWarRun next) =>
								{
									if (!next.Acknowledge(resultOwner.Character))
									{
										throw new InvalidDataException("Total War result owner changed");
									}
									Cn115PartyDirectory.Member[] array3 = resultFanout;
									foreach (Cn115PartyDirectory.Member member2 in array3)
									{
										if (next.State == TotalWarRun.RunState.Result)
										{
											next.Acknowledge(member2.Character);
										}
									}
									return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
								}) != null)
								{
									returning[(id, resultOwner.Character)] = 42;
									await AdvanceAsync(party, ct);
									await RetryReturns(OwnedRun(c, id), ct);
								}
								return true;
							}
							break;
						case 15:
						{
							if (frame.Length != 21 || adventure == null || scenes == null)
							{
								return true;
							}
							byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
							if (BinaryPrimitives.ReadInt32LittleEndian(array) != rules.Dungeon || ((ReadOnlySpan<byte>)array.AsSpan(4)).ContainsAnyExcept((byte)0) || c.Session.SelectedCharacterId != run.Leader)
							{
								return true;
							}
							if (run.State == TotalWarRun.RunState.Suspended)
							{
								ValidateAdmission(party, initial: false);
								SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
								string text = $"resume:{run.Attempt}";
								if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (TotalWarRun next) =>
								{
									if (!next.Resume(owner.Character, Clock.GetUtcNow()))
									{
										throw new InvalidDataException("Total War retry is unavailable");
									}
									return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
								}) == null)
								{
									return true;
								}
							}
							await AdvanceAsync(party, ct);
							return true;
						}
						}
						if (run.State != TotalWarRun.RunState.Fighting && (opcode != 43 || run.State != TotalWarRun.RunState.Succeeded))
						{
							goto IL_1344;
						}
						DateTimeOffset utcNow = Clock.GetUtcNow();
						DateTimeOffset? deadline = run.Deadline;
						if (utcNow >= deadline)
						{
							goto IL_1344;
						}
						QuestAdventureState state = c.QuestAdventure;
						if (state == null)
						{
							goto IL_1344;
						}
						TotalWarBattle totalWar = state.TotalWar;
						if (totalWar == null || totalWar.RunId != id || totalWar.Attempt != run.Attempt || !totalWar.Members.Any((TotalWarBattle.Participant p) => p.Connection == c && p.State == state) || adventure == null || frame.Length < 13)
						{
							goto IL_1344;
						}
						if (opcode == 42 && frame.Length == 13)
						{
							await Retreat(c, run, totalWar, ct, 42);
							return true;
						}
						switch (opcode)
						{
						case 37:
						case 39:
						case 43:
						case 45:
							flag = true;
							break;
						default:
							flag = false;
							break;
						}
						if (!flag)
						{
							return true;
						}
						byte[] array2 = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
						TotalWarBattle.Participant member = totalWar.Members.Single((TotalWarBattle.Participant p) => p.Connection == c);
						if (!member.EntrySent || !member.RoomSent)
						{
							return true;
						}
						if (opcode == 37 && array2.Length == 16)
						{
							Cn115QuestAdventure.RefreshTotalWar(totalWar, run);
							await adventure.LoadTotalWarAsync(member, ct);
							foreach (ushort item in member.State.Dead)
							{
								await SendLootDeath(run, member, item, ct);
							}
							await adventure.SpawnTotalWarPatrolsAsync(member, run, ct);
							await RestoreLife(run, member, ct);
							return true;
						}
						if (!state.Loaded || run.Members.Single((TotalWarRun.Member m) => m.Character == member.Character).Dead || TotalWarBattle.Cell(state.CurrentRoom) != run.Position)
						{
							return true;
						}
						if (opcode != 39)
						{
							goto IL_11fa;
						}
						int num2 = array2.Length;
						if (num2 < 88 || num2 > 512 || array2.Length % 8 != 0)
						{
							goto IL_11fa;
						}
						await MonsterDied(c, run, state, BinaryPrimitives.ReadUInt16LittleEndian(array2), ct);
						goto end_IL_01d5;
						IL_11fa:
						if (opcode == 45 && array2.Length == 128)
						{
							await Move(c, run, state, frame, array2, ct);
						}
						else if (opcode == 43 && array2.Length == 24)
						{
							await PickLoot(c, run, state, array2, ct);
						}
						goto end_IL_01d5;
						IL_1344:
						return true;
						end_IL_01d5:;
					}
					catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
					{
						log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
					}
					return true;
				}
			}
		}
		return false;
	}

	private async Task MonsterDied(GameConnectionState c, TotalWarRun run, QuestAdventureState state, ushort actorId, CancellationToken ct)
	{
		if (!TryTotalWarRecord(run, state, actorId, out int slot, out byte[] record))
		{
			return;
		}
		TotalWarBattle battle = state.TotalWar;
		PvfTotalWarCatalog.Cell cell = TotalWarBattle.Cell(state.CurrentRoom);
		if (slot < 0 && run.SceneActorAlive(cell, slot) && !battle.Members.Single((TotalWarBattle.Participant participant) => participant.Connection == c).Spawned.Contains((state.RoomGeneration, actorId)))
		{
			return;
		}
		int monster = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)));
		HashSet<ushort> before = state.Dead.ToHashSet();
		if (run.SceneActorAlive(cell, slot))
		{
			TotalWarRun.GroundDrop[] loot = RollLoot(run, battle, cell, slot, record);
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			string text = $"monster:{cell.X}:{cell.Y}:{slot}";
			if ((object)runs.Execute(owner, battle.RunId, text, Encoding.UTF8.GetBytes($"{text}:{monster}"), Clock.GetUtcNow(), (TotalWarRun next) =>
			{
				if (!next.Owns(owner.Account, owner.Character, c.ConnectionId) || !next.RecordSceneKill(owner.Character, battle.Attempt, cell, slot, monster, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Total War monster ownership changed");
				}
				next.AddGroundDrops(cell, slot, loot);
				return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			run = OwnedRun(c, battle.RunId);
			pendingLoot.Remove((battle.RunId, cell, slot));
		}
		Cn115QuestAdventure.RefreshTotalWar(battle, run);
		if (rules.PotionResetMonsters.Contains(monster) && !before.Contains(actorId))
		{
			foreach (TotalWarBattle.Participant item in battle.Members.Where((TotalWarBattle.Participant participant) => participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				await RestoreLife(run, item, ct);
			}
		}
		foreach (TotalWarBattle.Participant p in battle.Members.Where((TotalWarBattle.Participant participant) => participant.State.Room == state.Room && participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			foreach (ushort item2 in p.State.Dead.Where((ushort d) => !before.Contains(d) || (d == actorId && p.Connection == c)))
			{
				try
				{
					await SendLootDeath(run, p, item2, ct);
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed death retained: " + ex.Message, p.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110SharedDeathFanoutR67.IsDisconnectedRecipient(ex2, p.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed death retained: " + ex2.Message, p.Connection.ConnectionId);
				}
			}
		}
		if (Publish != null)
		{
			await Publish(run, ct);
		}
	}

	private async Task Move(GameConnectionState c, TotalWarRun run, QuestAdventureState state, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		TotalWarBattle battle = state.TotalWar;
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		string key = $"move:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		if ((object)counters.FindReceipt(owner.Account, owner.Character, battle.RunId, key, body) != null)
		{
			await RetryRooms(run, ct);
		}
		else
		{
			if (owner.Character != run.Leader || body[10] != 0 || battle.Members.Any((TotalWarBattle.Participant p) => !p.State.Loaded || p.State.Room != state.Room || p.Connection.QuestAdventure != p.State || !run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
			{
				return;
			}
			PvfTotalWarCatalog.Cell destination = new PvfTotalWarCatalog.Cell(body[0], body[1]);
			int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => TotalWarBattle.Cell(r) == destination);
			if (num < 0)
			{
				return;
			}
			int num2 = destination.X - run.Position.X;
			int num3 = destination.Y - run.Position.Y;
			int num4;
			switch (num2)
			{
			case -1:
				if (num3 == 0)
				{
					num4 = 0;
					break;
				}
				goto default;
			case 1:
				if (num3 == 0)
				{
					num4 = 1;
					break;
				}
				goto default;
			case 0:
				if (num3 != -1)
				{
					if (num3 == 1)
					{
						num4 = 3;
						break;
					}
					goto default;
				}
				num4 = 2;
				break;
			default:
				num4 = -1;
				break;
			}
			int num5 = num4;
			if (num5 >= 0 && (object)runs.Execute(owner, battle.RunId, key, body, Clock.GetUtcNow(), (TotalWarRun next) =>
			{
				if (!next.Owns(owner.Account, owner.Character, c.ConnectionId) || !next.Move(owner.Character, battle.Attempt, destination, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Total War door is not open");
				}
				return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null)
			{
				run = OwnedRun(c, battle.RunId);
				Cn115QuestAdventure.RefreshTotalWar(battle, run);
				await adventure.MoveTotalWarAsync(battle, num, (byte)num5, MoveMapCn115.Placement(body), ct);
				if (Publish != null)
				{
					await Publish(run, ct);
				}
			}
		}
	}

	private async Task Retreat(GameConnectionState c, TotalWarRun run, TotalWarBattle battle, CancellationToken ct, ushort acknowledge = 42)
	{
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (owner.Character != run.Leader)
		{
			return;
		}
		string text = $"retreat:{battle.Attempt}";
		if ((object)runs.Execute(owner, battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (TotalWarRun next) =>
		{
			if (!next.Owns(owner.Account, owner.Character, c.ConnectionId) || !next.Retreat(owner.Character, battle.Attempt, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Total War retreat changed");
			}
			return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		foreach (TotalWarBattle.Participant member in battle.Members)
		{
			returning[(battle.RunId, member.Character)] = (ushort)((member.Connection == c) ? acknowledge : 0);
		}
		run = OwnedRun(c, battle.RunId);
		await RetryReturns(run, ct);
		if (Publish != null)
		{
			await Publish(run, ct);
		}
	}

	public async Task RetryAsync(Cn115PartyDirectory.Snapshot party, CancellationToken ct)
	{
		if (party.Options.Mode != 12)
		{
			return;
		}
		string runId = party.RunId;
		if (runId == null)
		{
			return;
		}
		Cn115PartyDirectory.SavedMember runOwner = party.RunOwner;
		if ((object)runOwner != null)
		{
			TotalWarRun run = runs.Find(new SpecialDungeonOwner(runOwner.Account, runOwner.Character), runId, Clock.GetUtcNow());
			if (run != null)
			{
				await RetryReturns(run, ct);
				await RetryRooms(run, ct);
			}
		}
	}

	private async Task RetryRooms(TotalWarRun run, CancellationToken ct)
	{
		if (run.State != TotalWarRun.RunState.Fighting || !battles.TryGetValue(run.Id.ToString("N"), out TotalWarBattle value) || value.Attempt != run.Attempt)
		{
			return;
		}
		foreach (TotalWarBattle.Participant p in value.Members.Where((TotalWarBattle.Participant participant) => participant.Connection.QuestAdventure == participant.State && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			try
			{
				if (!p.EntrySent)
				{
					await adventure.EnterTotalWarAsync(p, Cn115TotalWarState.Build(run, Clock.GetUtcNow(), Wire), TotalWarCn115.Gauges(run.Battlefield.Gauges), ct);
				}
				else if (!p.RoomSent)
				{
					await adventure.SendTotalWarRoomAsync(p, full: true, ct);
				}
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed room retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartySceneProjectionR79.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed room retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
	}

	private async Task RetryReturns(TotalWarRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		(string, long)[] array = returning.Keys.Where(((string Run, long Character) k) => k.Run == id && !run.Members.Any((TotalWarRun.Member m) => m.Character == k.Character && !m.Expired && m.Connection > 0 && !m.DisconnectedAt.HasValue)).ToArray();
		foreach ((string, long) key in array)
		{
			returning.Remove(key);
		}
		if (!battles.TryGetValue(id, out TotalWarBattle battle))
		{
			return;
		}
		foreach (TotalWarBattle.Participant p in battle.Members)
		{
			if (!returning.TryGetValue((battle.RunId, p.Character), out var ack))
			{
				continue;
			}
			try
			{
				if (run.Owns(p.Account, p.Character, p.Connection.ConnectionId) && !p.Connection.Disconnected.IsCancellationRequested)
				{
					if (ack == 72)
					{
						await adventure.AcknowledgeLegionResult(p.Connection, 1, 2, ct);
					}
					await adventure.ReturnTotalWarAsync(p, ack == 42, ct);
				}
				returning.Remove((battle.RunId, p.Character));
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed retreat retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyResultIsolationR63.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed retreat retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
	}

	public async Task HandleLeaveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 13)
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
		long character = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || c.QuestAdventure != null || adventure == null)
		{
			return;
		}
		(long, long) key = (c.ConnectionId, character);
		if (departures.ContainsKey(key))
		{
			await RetryDepartures(ct);
			return;
		}
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party == null)
		{
			return;
		}
		PartyCn115.CreateRequest options = party.Options;
		if ((object)options == null || options.Mode != 12 || c.QuestTownId != rules.Recruiting.Town)
		{
			return;
		}
		string runId = party.RunId;
		if (runId != null)
		{
			TotalWarRun totalWarRun = OwnedRun(c, runId);
			if (totalWarRun.State == TotalWarRun.RunState.Result && !resultViews.Contains((runId, c.ConnectionId)))
			{
				return;
			}
			bool flag;
			switch (totalWarRun.State)
			{
			case TotalWarRun.RunState.Countdown:
			case TotalWarRun.RunState.Suspended:
			case TotalWarRun.RunState.Result:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				return;
			}
			string text = $"leave:{character}";
			if ((object)runs.Execute(new SpecialDungeonOwner(valueOrDefault, character), runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (TotalWarRun next) =>
			{
				if (!next.LeaveCamp(character, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Total War departure changed");
				}
				return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			dirtyRosters.Add(runId);
		}
		else
		{
			parties.Leave(c);
		}
		departures[key] = new Departure(party, party.Members.Single((Cn115PartyDirectory.Member m) => m.Character == character));
		StartTimer();
		await RetryDepartures(ct);
		if (party.RunId != null)
		{
			await AdvanceAsync(party, ct);
		}
	}

	private async Task RetryDepartures(CancellationToken ct)
	{
		KeyValuePair<(long Connection, long Character), Departure>[] array = departures.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<(long Connection, long Character), Departure> entry = array[i];
			Departure d = entry.Value;
			Cn115PartyDirectory.Member m = d.Member;
			GameConnectionState c = m.Connection;
			if (c.Disconnected.IsCancellationRequested || c.Session.AccountId != m.Account || c.Session.SelectedCharacterId != m.Character)
			{
				d.Step = 3;
			}
			try
			{
				if (d.Step == 0)
				{
					await SendResponse(c, 13, new byte[1] { 1 }, ct);
					d.Step++;
				}
				if (d.Step != 1)
				{
					goto IL_02cf;
				}
				if (!(await TrySend(c, 9, PartyCn115.EncodeDisband(d.Party.Id, d.Party.Server, d.Party.Channel), ct)))
				{
					continue;
				}
				d.Step++;
				goto IL_02cf;
				IL_02cf:
				if (d.Step == 2)
				{
					await adventure.ReturnLegionCampAsync(m, new PvfLegionCatalog.Area(rules.Recruiting.Town, rules.Recruiting.Index, rules.Recruiting.X, rules.Recruiting.Y), ct);
					d.Step++;
				}
				if (d.Party.RunId == null && PublishParty != null)
				{
					Cn115PartyDirectory.Snapshot snapshot = (from p in d.Party.Members
						where p.Character != m.Character && p.Connection != null
						select parties.Find(p.Connection)).FirstOrDefault((Cn115PartyDirectory.Snapshot p) => p?.Id == d.Party.Id);
					if ((object)snapshot != null)
					{
						await PublishParty(snapshot, ct);
					}
				}
				departures.Remove(entry.Key);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Departure retained: " + ex.Message, c.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyDepartureRecoveryR77.IsDisconnectedRecipient(ex2, c, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Departure retained: " + ex2.Message, c.ConnectionId);
			}
		}
	}

	private TotalWarRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		TotalWarBattle totalWarBattle = state.TotalWar ?? throw new InvalidDataException("Missing Total War scene");
		TotalWarRun totalWarRun = OwnedRun(c, totalWarBattle.RunId);
		if (totalWarRun.State != TotalWarRun.RunState.Fighting || totalWarRun.Deadline <= Clock.GetUtcNow() || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || totalWarRun.Attempt != totalWarBattle.Attempt || TotalWarBattle.Cell(state.CurrentRoom) != totalWarRun.Position || !totalWarBattle.Members.Any((TotalWarBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("Total War life belongs to another scene");
		}
		return totalWarRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		TotalWarRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Total War death is not owned");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.TotalWar.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (TotalWarRun next) =>
		{
			if (!next.Owns(owner.Account, owner.Character, c.ConnectionId) || !next.Die(owner.Character, run.Attempt, Clock.GetUtcNow(), death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("Total War death generation changed");
			}
			return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Total War death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		TotalWarRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Total War revive is not owned");
		}
		return runs.PrepareBattleUse(owner, state.TotalWar.RunId, Clock.GetUtcNow(), (TotalWarRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, run.Attempt, Clock.GetUtcNow(), death.Generation));
	}

	public SpecialDungeonCheckpoint? PreparePotion(GameConnectionState c, uint item)
	{
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (questAdventure == null || questAdventure.TotalWar == null)
		{
			return null;
		}
		TotalWarRun run = OwnedScene(c, questAdventure);
		PvfDungeonPotionCatalog pvfDungeonPotionCatalog = PotionRules ?? throw new InvalidDataException("Total War potion catalog unavailable");
		if (!pvfDungeonPotionCatalog.Items.Contains(item))
		{
			return null;
		}
		if (pvfDungeonPotionCatalog.Limit(rules.Dungeon) != rules.PotionLimit)
		{
			throw new InvalidDataException("Total War potion catalog changed");
		}
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		return runs.PrepareBattleUse(owner, questAdventure.TotalWar.RunId, Clock.GetUtcNow(), (TotalWarRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.UsePotion(owner.Character, run.Attempt, Clock.GetUtcNow()));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		TotalWarRun run = OwnedScene(c, state);
		foreach (TotalWarBattle.Participant item in state.TotalWar.Members.Where((TotalWarBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await TrySend(item.Connection, 32, CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y), ct);
		}
		if (Publish != null)
		{
			await Publish(run, ct);
		}
	}

	private async Task RestoreLife(TotalWarRun run, TotalWarBattle.Participant p, CancellationToken ct)
	{
		foreach (TotalWarRun.Member item in run.Members.Where((TotalWarRun.Member m) => !m.Expired && m.LifeGeneration > 0))
		{
			await TrySend(p.Connection, 32, CharacterLifeCn115.State(checked((ushort)item.Character), !item.Dead, item.X, item.Y), ct);
		}
		await NotifyPotion(run, p, ct);
	}

	private async Task NotifyPotion(TotalWarRun run, TotalWarBattle.Participant p, CancellationToken ct)
	{
		if (PotionRules == null || !p.State.Loaded || run.State != TotalWarRun.RunState.Fighting)
		{
			return;
		}
		(string RunId, long Attempt, long ConnectionId, long PotionEpoch) key = (RunId: p.State.TotalWar.RunId, Attempt: run.Attempt, ConnectionId: p.Connection.ConnectionId, PotionEpoch: run.PotionEpoch);
		if (!potionViews.Contains(key))
		{
			byte[] array = new byte[4];
			BinaryPrimitives.WriteInt32LittleEndian(array, rules.PotionLimit - run.Members.Single((TotalWarRun.Member m) => m.Character == p.Character).PotionsUsed);
			if (await TrySend(p.Connection, 1584, array, ct))
			{
				potionViews.Add(key);
			}
		}
	}

	private async Task<bool> TrySend(GameConnectionState c, ushort opcode, byte[] body, CancellationToken ct)
	{
		try
		{
			int num = opcode % 14;
			int num2 = (((((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 1 : 0) != 0) ? 16 : 8);
			byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
			body.CopyTo(array, 0);
			await c.Sink.SendAsync(GamePacketCn115.Seal(0, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 Total War N{opcode}", ct);
			return true;
		}
		catch (IOException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed state retained: " + ex.Message, c.ConnectionId);
			return false;
		}
		catch (OperationCanceledException ex2) when (Cn110PendingActionRecoveryR80.IsDisconnectedRecipient(ex2, c, ct))
		{
			log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed state retained: " + ex2.Message, c.ConnectionId);
			return false;
		}
	}

	public void Recover()
	{
		if (recovered)
		{
			return;
		}
		if (adventure == null || Awards == null || OperationGate == null)
		{
			throw new InvalidOperationException("Total War recovery requires its runtime composition");
		}
		TotalWarRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (TotalWarRun totalWarRun in array)
		{
			TotalWarRun.RecruitmentState recruitmentState = totalWarRun.Recruitment ?? throw new InvalidDataException("Missing Total War recruitment");
			TotalWarRun.Member member = totalWarRun.Members.First();
			parties.RestoreDormantRun(totalWarRun.Id.ToString("N"), new Cn115PartyDirectory.SavedMember(member.Account, member.Character, member.Seat), recruitmentState.Server, recruitmentState.Channel, totalWarRun.Leader, recruitmentState.Options, (from m in totalWarRun.Members
				where !m.Expired
				select new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray());
		}
		recovered = true;
		StartTimer();
	}

	public async Task AdvanceAsync(Cn115PartyDirectory.Snapshot party, CancellationToken ct)
	{
		await RetryDepartures(ct);
		if (party.Options.Mode != 12)
		{
			return;
		}
		string id = party.RunId;
		if (id == null)
		{
			return;
		}
		Cn115PartyDirectory.SavedMember runOwner = party.RunOwner;
		if ((object)runOwner == null)
		{
			return;
		}
		SpecialDungeonOwner owner = new SpecialDungeonOwner(runOwner.Account, runOwner.Character);
		DateTimeOffset now = Clock.GetUtcNow();
		TotalWarRun run = runs.Find(owner, id, now);
		if (run == null)
		{
			return;
		}
		if (!run.Closed)
		{
			TotalWarRun totalWarRun = TotalWarRun.Restore(rules, run.Capture(), now, disconnect: false, runs.SquadFriendly);
			bool flag = totalWarRun.Tick(now);
			bool starting = totalWarRun.State == TotalWarRun.RunState.Countdown && totalWarRun.Start(totalWarRun.Leader, now);
			if (flag | starting)
			{
				long revision = counters.Find(owner.Account, owner.Character, id).Revision;
				string text = $"advance:{revision}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (TotalWarRun next) =>
				{
					next.Tick(now);
					if (starting && !next.Start(next.Leader, now))
					{
						throw new InvalidDataException("Total War countdown changed");
					}
					return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return;
				}
				run = runs.Find(owner, id, now);
			}
		}
		Cn115PartyDirectory.Snapshot snapshot = party;
		party = parties.PruneRun(id, run.Leader, (from m in run.Members
			where !m.Expired
			select m.Character).ToHashSet());
		if (snapshot.Leader != party.Leader || snapshot.Members.Length != party.Members.Length)
		{
			dirtyRosters.Add(id);
		}
		if (dirtyRosters.Contains(id) && PublishParty != null && party.Members.Length != 0)
		{
			await PublishParty(party, ct);
			dirtyRosters.Remove(id);
		}
		if (battles.TryGetValue(id, out TotalWarBattle battle))
		{
			battle.Roster.RemoveAll((TotalWarBattle.Participant participant) => !run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId));
		}
		if (run.State == TotalWarRun.RunState.Fighting)
		{
			Cn115PartyDirectory.Member[] array = party.Members.Where((Cn115PartyDirectory.Member m) =>
			{
				GameConnectionState connection2 = m.Connection;
				return connection2 != null && run.Owns(m.Account, m.Character, connection2.ConnectionId);
			}).ToArray();
			if (array.Length != 0 && adventure != null && scenes != null)
			{
				if (battle == null || battle.Attempt != run.Attempt)
				{
					battle = adventure.PrepareTotalWar(party with
					{
						Members = array
					}, scenes(run), run, rules, restoring: true);
					battles[id] = battle;
					Cn115QuestAdventure.BindTotalWar(battle);
				}
				Cn115PartyDirectory.Member[] array2 = array;
				foreach (Cn115PartyDirectory.Member member in array2)
				{
					Cn115QuestAdventure.RebindTotalWar(battle, member, run);
				}
				Cn115QuestAdventure.RefreshTotalWar(battle, run);
				await RetryRooms(run, ct);
			}
		}
		if (run.State == TotalWarRun.RunState.Succeeded && run.ResultReady(now) && Awards != null && Awards.Complete(owner, id, now, Random.Shared))
		{
			run = runs.Find(owner, id, now);
		}
		if (run.State == TotalWarRun.RunState.Result)
		{
			Cn115PartyDirectory.Member[] members = party.Members;
			Cn115PartyDirectory.Member[] array3 = members;
			foreach (Cn115PartyDirectory.Member member2 in array3)
			{
				GameConnectionState connection = member2.Connection;
				if (connection != null && run.Owns(member2.Account, member2.Character, connection.ConnectionId))
				{
					try
					{
						await PresentResult(connection, run, ct);
					}
					catch (OperationCanceledException ex) when (Cn110PartyResultIsolationR63.IsDisconnectedRecipient(ex, connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed result retained: " + ex.Message, connection.ConnectionId);
					}
				}
			}
		}
		else
		{
			if ((uint)(run.State - 5) <= 1u && battles.TryGetValue(id, out battle))
			{
				foreach (TotalWarBattle.Participant member3 in battle.Members)
				{
					returning.TryAdd((id, member3.Character), 0);
				}
			}
			await RetryReturns(run, ct);
			await PublishState(run, ct);
			if (run.State == TotalWarRun.RunState.Fighting && battle != null && adventure != null)
			{
				foreach (TotalWarBattle.Participant p in battle.Members.Where((TotalWarBattle.Participant participant) => participant.EntrySent && participant.RoomSent && participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
				{
					try
					{
						await adventure.SpawnTotalWarPatrolsAsync(p, run, ct);
					}
					catch (IOException ex2)
					{
						log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed patrol retained: " + ex2.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex3) when (Cn110PartySceneProjectionR79.IsDisconnectedRecipient(ex3, p.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed patrol retained: " + ex3.Message, p.Connection.ConnectionId);
					}
				}
			}
		}
		if (run.Closed && !returning.Keys.Any(((string Run, long Character) k) => k.Run == id) && !departures.Values.Any((Departure d) => d.Party.RunId == id) && party.Members.All((Cn115PartyDirectory.Member m) =>
		{
			GameConnectionState connection2 = m.Connection;
			byte[] value;
			return connection2 == null || !run.Owns(m.Account, m.Character, connection2.ConnectionId) || connection2.Disconnected.IsCancellationRequested || (projected.TryGetValue((id, connection2.ConnectionId, 2282), out value) && ((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)Cn115TotalWarState.Build(run, now, Wire)));
		}))
		{
			parties.ReleaseRun(id, party.Members.Length == 0);
			battles.Remove(id);
			(string, long, ushort)[] array4 = projected.Keys.Where(((string Run, long Connection, ushort Opcode) k) => k.Run == id).ToArray();
			foreach ((string, long, ushort) key in array4)
			{
				projected.Remove(key);
			}
			resultViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
			potionViews.RemoveWhere(((string Run, long Attempt, long Connection, long Epoch) k) => k.Run == id);
			dirtyRosters.Remove(id);
			(string, PvfTotalWarCatalog.Cell, int)[] array5 = pendingLoot.Keys.Where(((string Run, PvfTotalWarCatalog.Cell Cell, int Slot) k) => k.Run == id).ToArray();
			foreach ((string, PvfTotalWarCatalog.Cell, int) key2 in array5)
			{
				pendingLoot.Remove(key2);
			}
		}
	}

	public Task ReconcileAsync(GameConnectionState connection, CancellationToken ct)
	{
		return ReconcileAsync(connection, ct, null);
	}

	public async Task ReconcileAsync(GameConnectionState connection, CancellationToken ct, ActiveSpecialDungeonLookup? activeRuns)
	{
		await RetryDepartures(ct);
		DateTimeOffset now = Clock.GetUtcNow();
		foreach (Cn115PartyDirectory.Snapshot item in from p in parties.PaidRuns()
			where p.Options.Mode == 12
			select p)
		{
			SpecialDungeonOwner actor = new SpecialDungeonOwner(item.RunOwner.Account, item.RunOwner.Character);
			TotalWarRun run = runs.Find(actor, item.RunId, now);
			if (run == null)
			{
				continue;
			}
			foreach (TotalWarRun.Member m in run.Members.Where((TotalWarRun.Member member2) => member2.Connection > 0 && !run.Closed))
			{
				GameConnectionState gameConnectionState = item.Members.SingleOrDefault((Cn115PartyDirectory.Member p) => p.Character == m.Character)?.Connection;
				if (gameConnectionState == null || gameConnectionState.ConnectionId != m.Connection || gameConnectionState.Disconnected.IsCancellationRequested || gameConnectionState.Session.State != SessionState.CharacterSelected || gameConnectionState.Session.AccountId != m.Account || gameConnectionState.Session.SelectedCharacterId != m.Character)
				{
					string text = $"disconnect:{process}:{m.Character}:{m.Connection}";
					if ((object)runs.Execute(actor, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (TotalWarRun next) =>
					{
						if (!next.Disconnect(m.Account, m.Character, m.Connection, now))
						{
							throw new InvalidDataException("Total War disconnect changed");
						}
						return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						throw new InvalidDataException("Total War disconnect was not saved");
					}
				}
			}
			await AdvanceAsync(item, ct);
		}
		if (connection.Disconnected.IsCancellationRequested || connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long character = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || connection.QuestAdventure != null)
		{
			return;
		}
		SpecialDungeonOwner actor2 = new SpecialDungeonOwner(account, character);
		if (connection.QuestTownId == rules.Recruiting.Town && (connection.QuestTownArea == rules.Recruiting.Index || connection.QuestTownArea == rules.Waiting.Index))
		{
			LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
			(LogicalSession.IdentityStamp stamp, string, int) view = (stamp: stamp, Period(now), runs.Access.WeeklyLimit(rules.WeeklyEntries));
			(LogicalSession.IdentityStamp, string, int)? totalWarEntryView = connection.TotalWarEntryView;
			(LogicalSession.IdentityStamp, string, int) tuple = view;
			bool hasValue = totalWarEntryView.HasValue;
			int num;
			if (!hasValue)
			{
				num = 1;
			}
			else if (!hasValue)
			{
				num = 0;
			}
			else
			{
				(LogicalSession.IdentityStamp, string, int) valueOrDefault = totalWarEntryView.GetValueOrDefault();
				num = ((valueOrDefault.Item1 != tuple.Item1 || valueOrDefault.Item2 != tuple.Item2 || valueOrDefault.Item3 != tuple.Item3) ? 1 : 0);
			}
			if (num != 0)
			{
				byte[] body = Cn110TotalWarEntries.Build(counters, actor2, rules.Dungeon, view.Item2, view.Item3);
				hasValue = connection.Session.Owns(stamp);
				if (hasValue)
				{
					hasValue = await TrySend(connection, 537, body, ct);
				}
				if (hasValue && connection.Session.Owns(stamp))
				{
					connection.TotalWarEntryView = view;
				}
			}
		}
		else
		{
			connection.TotalWarEntryView = null;
		}
		ActiveSpecialDungeon activeSpecialDungeon = counters.FindActive(account, character, activeRuns);
		if (activeSpecialDungeon?.Content != "special:TotalWar")
		{
			return;
		}
		TotalWarRun totalWarRun = runs.Find(actor2, activeSpecialDungeon.RunId, now);
		if (totalWarRun.Closed)
		{
			return;
		}
		TotalWarRun.RecruitmentState recruitment = totalWarRun.Recruitment;
		if ((object)recruitment == null || recruitment.Server != connection.Cn115ServerNo || recruitment.Channel != connection.Cn115ChannelNo || connection.QuestTownId != rules.Recruiting.Town)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(connection);
		if (totalWarRun.Owns(account, character, connection.ConnectionId) && snapshot?.RunId == activeSpecialDungeon.RunId)
		{
			await AdvanceAsync(snapshot, ct);
			return;
		}
		if ((object)snapshot != null && snapshot.RunId != activeSpecialDungeon.RunId)
		{
			throw new InvalidDataException("Total War recovery conflicts with recruitment");
		}
		TotalWarRun.Member member = totalWarRun.Members.Single((TotalWarRun.Member member2) => member2.Account == account && member2.Character == character);
		if (!member.Expired)
		{
			if (!member.DisconnectedAt.HasValue)
			{
				throw new InvalidDataException("Total War is owned by another connection");
			}
			Cn115PartyDirectory.Snapshot restored = parties.RestoreRun(connection, activeSpecialDungeon.RunId, recruitment.Server, recruitment.Channel, totalWarRun.Leader, recruitment.Options, (from member2 in totalWarRun.Members
				where !member2.Expired
				select new Cn115PartyDirectory.SavedMember(member2.Account, member2.Character, member2.Seat)).ToArray());
			string text2 = $"reconnect:{process}:{character}:{connection.ConnectionId}:{member.DisconnectedAt.Value.UtcTicks}";
			if ((object)runs.Execute(actor2, activeSpecialDungeon.RunId, text2, Encoding.UTF8.GetBytes(text2), now, (TotalWarRun next) =>
			{
				if (!next.Reconnect(account, character, connection.ConnectionId, now))
				{
					throw new InvalidDataException("Total War reconnect expired");
				}
				return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Total War reconnect was not saved");
			}
			if (PublishParty != null)
			{
				await PublishParty(restored, ct);
			}
			await AdvanceAsync(restored, ct);
			StartTimer();
		}
	}

	public async Task<bool> HandleMovieAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot != null)
		{
			PartyCn115.CreateRequest options = snapshot.Options;
			if ((object)options != null && options.Mode == 12)
			{
				string runId = snapshot.RunId;
				if (runId != null)
				{
					if (frame.Length == 21)
					{
						byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
						if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && Cn115PacketCipher.Transform(cn115KeyMaterial, 1646, frame.Span.Slice(13), encrypt: false)[0] == 1)
						{
							TotalWarRun totalWarRun = OwnedRun(c, runId);
							SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
							if (totalWarRun.State != TotalWarRun.RunState.Succeeded || !projected.TryGetValue((runId, c.ConnectionId, 2282), out byte[] value) || BinaryPrimitives.ReadInt32LittleEndian(value) != 3)
							{
								return true;
							}
							string text = $"movie:{owner.Character}";
							runs.Execute(owner, runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (TotalWarRun next) =>
							{
								if (!next.MovieEnd(owner.Character, Clock.GetUtcNow()))
								{
									throw new InvalidDataException("Total War movie changed");
								}
								return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							});
							await AdvanceAsync(snapshot, ct);
							return true;
						}
					}
					return true;
				}
			}
		}
		return false;
	}

	private void StartTimer()
	{
		if (OperationGate != null && !stopping.IsCancellationRequested && timerLoop == null)
		{
			timerLoop = TickLoop();
		}
	}

	private async Task TickLoop()
	{
		using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromSeconds(1L), Clock);
		_ = 3;
		try
		{
			while (await timer.WaitForNextTickAsync(stopping.Token))
			{
				await OperationGate.WaitAsync(stopping.Token);
				try
				{
					await RetryDepartures(stopping.Token);
					foreach (Cn115PartyDirectory.Snapshot party in from p in parties.PaidRuns()
						where p.Options.Mode == 12
						select p)
					{
						try
						{
							await AdvanceAsync(party, stopping.Token);
						}
						catch (Exception ex) when (!(ex is OperationCanceledException))
						{
							log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Timer " + party.RunId + ": " + ex.Message, 0L);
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
		if (timerLoop != null)
		{
			await timerLoop;
		}
		projected.Clear();
		resultViews.Clear();
		battles.Clear();
		returning.Clear();
		potionViews.Clear();
		departures.Clear();
		dirtyRosters.Clear();
		pendingLoot.Clear();
		stopping.Dispose();
	}

	private TotalWarRun.GroundDrop[] RollLoot(TotalWarRun run, TotalWarBattle battle, PvfTotalWarCatalog.Cell cell, int slot, byte[] record)
	{
		(string, PvfTotalWarCatalog.Cell, int) key = (battle.RunId, cell, slot);
		if (pendingLoot.TryGetValue(key, out TotalWarRun.GroundDrop[] value))
		{
			return value;
		}
		List<TotalWarRun.GroundDrop> list = new List<TotalWarRun.GroundDrop>();
		uint num = Math.Max(1u, Math.Max(checked(run.GroundDrops.Select((TotalWarRun.GroundDrop d) => d.Key).DefaultIfEmpty(0u).Max() + 1), battle.Members.Max((TotalWarBattle.Participant m) => m.Connection.NextOrdinaryDrop)));
		foreach (TotalWarBattle.Participant item in battle.Members.Where((TotalWarBattle.Participant p) => p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			byte[][] array = (rules.DisableDrop ? Array.Empty<byte[]>() : (RollGround?.Invoke(battle.Profile, record) ?? adventure.RollTotalWarGround(battle.Profile, record)));
			foreach (byte[] core in array)
			{
				if (num == uint.MaxValue)
				{
					throw new InvalidDataException("Total War ground object keys exhausted");
				}
				list.Add(new TotalWarRun.GroundDrop(item.Character, num++, cell, slot, core));
			}
		}
		foreach (TotalWarBattle.Participant member in battle.Members)
		{
			member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, num);
		}
		return pendingLoot[key] = list.ToArray();
	}

	private Task SendLootDeath(TotalWarRun run, TotalWarBattle.Participant p, ushort actor, CancellationToken ct)
	{
		if (!TryTotalWarRecord(run, p.State, actor, out int slot, out byte[] record))
		{
			return Task.CompletedTask;
		}
		PvfTotalWarCatalog.Cell cell = TotalWarBattle.Cell(p.State.CurrentRoom);
		DungeonDropCn115.Drop[] drops = (from d in run.GroundDrops
			where d.Character == p.Character && d.Cell == cell && d.MonsterSlot == slot && !d.PickedSlot.HasValue
			select checked(new DungeonDropCn115.Drop(d.Key, d.Core, 0u, (ushort)p.Character, (ushort)p.Character))).ToArray();
		return adventure.SendTotalWarLootDeath(p.Connection, actor, drops, record[13] == 3, ct);
	}

	private async Task PickLoot(GameConnectionState c, TotalWarRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		if (Characters == null || Inventory == null)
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
		long character = accountId.GetValueOrDefault();
		uint? key = DungeonDropCn115.PickupKey(body);
		TotalWarRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((TotalWarRun.GroundDrop d) => d.Key == key && d.Character == character && d.Cell == run.Position);
		if ((object)groundDrop == null)
		{
			await SendResponse(c, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		SpecialDungeonOwner actor = new SpecialDungeonOwner(valueOrDefault, character);
		CharacterRecord player = Characters.Find(valueOrDefault, character) ?? throw new InvalidDataException("Missing loot owner");
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(2));
		uint gold = ((num == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(6)) : 0u);
		Cn115Inventory.GroundPickup groundPickup = ((!groundDrop.PickedSlot.HasValue && num != 0) ? Inventory.PlanGroundPickup(player, groundDrop.Core) : null);
		if (num != 0 && !groundDrop.PickedSlot.HasValue && (object)groundPickup == null)
		{
			await SendResponse(c, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		short slot = groundDrop.PickedSlot ?? groundPickup?.Slot ?? 0;
		byte[] response = adventure.TotalWarPickupBody(groundDrop.Key, checked((ushort)character), gold, slot);
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(actor, state.TotalWar.RunId, c.ConnectionId, state.TotalWar.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
		if ((object)specialDungeonCommitResult == null)
		{
			await SendResponse(c, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		await adventure.SendTotalWarPickup(c, specialDungeonCommitResult.Response, ct);
		await Inventory.AfterGroundPickupAsync(c, player, groundPickup, ct);
		await Inventory.SendBagsAsync(c, player, ct);
	}

	public async Task HandleAbandonAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 13 || c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot == null)
		{
			return;
		}
		PartyCn115.CreateRequest options = snapshot.Options;
		if ((object)options == null || options.Mode != 12 || snapshot.Leader != c.Session.SelectedCharacterId || c.QuestAdventure != null || c.QuestTownId != rules.Waiting.Town || c.QuestTownArea != rules.Waiting.Index)
		{
			return;
		}
		try
		{
			string runId = snapshot.RunId;
			if (runId != null)
			{
				TotalWarRun totalWarRun = OwnedRun(c, runId);
				if (!totalWarRun.Closed)
				{
					SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
					string text = $"abandon:{totalWarRun.Attempt}";
					if ((object)runs.Execute(owner, runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (TotalWarRun next) =>
					{
						if (!next.AbandonFromCamp(owner.Character))
						{
							throw new InvalidDataException("Total War is not suspended in camp");
						}
						return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						return;
					}
				}
				await AdvanceAsync(snapshot, ct);
			}
			await SendResponse(c, 1736, new byte[1] { 1 }, ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "C1736 rejected: " + ex.Message, c.ConnectionId);
		}
	}

	private async Task HandleNavigation(GameConnectionState c, Cn115PartyDirectory.Snapshot party, TotalWarRun run, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 29 || adventure == null)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 72, frame.Span.Slice(13), encrypt: false);
		bool flag = (uint)(array[0] - 1) > 1u;
		if (!flag)
		{
			flag = (uint)(array[1] - 2) > 1u;
		}
		if (flag || array[2] > 1 || ((ReadOnlySpan<byte>)array.AsSpan(3)).ContainsAnyExcept((byte)0))
		{
			return;
		}
		if (run.State == TotalWarRun.RunState.Fighting)
		{
			if (array[0] == 1 && array[1] == 2)
			{
				TotalWarBattle totalWarBattle = c.QuestAdventure?.TotalWar;
				if (totalWarBattle != null && totalWarBattle.RunId == party.RunId && totalWarBattle.Attempt == run.Attempt)
				{
					await Retreat(c, run, totalWarBattle, ct, 72);
				}
			}
			return;
		}
		if (run.State == TotalWarRun.RunState.Suspended && c.Session.SelectedCharacterId == run.Leader && array[0] == 1 && array[1] == 2)
		{
			await adventure.AcknowledgeLegionResult(c, 1, 2, ct);
			return;
		}
		string text = run.Id.ToString("N");
		if (run.State != TotalWarRun.RunState.Result || !resultViews.Contains((text, c.ConnectionId)))
		{
			return;
		}
		if (array[0] == 2 || array[1] == 3)
		{
			await adventure.AcknowledgeLegionResult(c, array[0], array[1], ct);
			return;
		}
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		Cn115PartyDirectory.Member[] fanout = ((party.Leader == owner.Character) ? party.Members.Where((Cn115PartyDirectory.Member m) => m.Character != owner.Character && m.Connection != null && !m.Connection.Disconnected.IsCancellationRequested && m.Connection.Session.AccountId == m.Account && m.Connection.Session.SelectedCharacterId == m.Character && resultViews.Contains((text, m.Connection.ConnectionId))).ToArray() : Array.Empty<Cn115PartyDirectory.Member>());
		string text2 = $"result-return:{owner.Character}";
		if ((object)runs.Execute(owner, text, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (TotalWarRun next) =>
		{
			if (!next.Acknowledge(owner.Character))
			{
				throw new InvalidDataException("Total War result owner changed");
			}
			Cn115PartyDirectory.Member[] array3 = fanout;
			foreach (Cn115PartyDirectory.Member member2 in array3)
			{
				if (next.State == TotalWarRun.RunState.Result)
				{
					next.Acknowledge(member2.Character);
				}
			}
			return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		await adventure.AcknowledgeLegionResult(c, array[0], array[1], ct);
		Cn115PartyDirectory.Member[] array2 = fanout;
		foreach (Cn115PartyDirectory.Member member in array2)
		{
			GameConnectionState tc = member.Connection;
			try
			{
				await adventure.AcknowledgeLegionResult(tc, array[0], array[1], ct);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed return ACK retained: " + ex.Message, tc.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyResultIsolationR63.IsDisconnectedRecipient(ex2, tc, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "TOTAL-WAR", "Committed return ACK retained: " + ex2.Message, tc.ConnectionId);
			}
		}
		await AdvanceAsync(party, ct);
	}
}
