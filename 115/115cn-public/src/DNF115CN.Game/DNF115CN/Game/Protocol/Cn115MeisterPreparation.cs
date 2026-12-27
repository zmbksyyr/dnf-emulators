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

public sealed class Cn115MeisterPreparation(Cn115PartyDirectory parties, MeisterRunStore runs, SqliteSpecialDungeonStore counters, PvfMeisterCatalog rules, Func<byte, PvfMeisterPhaseProfile[]> phases, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115Inventory inventory, PvfContentStore stackables, Cn115Fatigue fatigue, IProtocolLog log) : IAsyncDisposable
{
	private sealed class Departure(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member member)
	{
		public Cn115PartyDirectory.Snapshot Party = party;

		public Cn115PartyDirectory.Member Member = member;

		public int Step;
	}

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, MeisterBattle> battles = new Dictionary<string, MeisterBattle>();

	private Cn115QuestAdventure? adventure;

	private readonly Dictionary<(long Connection, long Character), Departure> departures = new Dictionary<(long, long), Departure>();

	private readonly HashSet<string> dirtyRosters = new HashSet<string>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timerLoop;

	private bool recovered;

	private readonly Dictionary<(string Run, long Connection), byte[]> projected = new Dictionary<(string, long), byte[]>();

	private readonly HashSet<(string Run, long Connection)> resultViews = new HashSet<(string, long)>();

	private readonly HashSet<(string Run, long Character)> returned = new HashSet<(string, long)>();

	private readonly HashSet<(string Run, long Connection)> admissionViews = new HashSet<(string, long)>();

	private readonly Dictionary<(string Run, int Phase, PvfMeisterCatalog.Cell Cell, int Slot), MeisterRun.GroundDrop[]> pendingLoot = new Dictionary<(string, int, PvfMeisterCatalog.Cell, int), MeisterRun.GroundDrop[]>();

	private Cn115SpecialGroundRewards? groundRewards;

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public bool NeverExpire { get; set; }

	public ushort StartFailureCode { get; set; } = 1;

	public Cn115MeisterAwards? Awards { get; private set; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; set; }

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; set; }

	public Random GroundRandom { get; set; } = Random.Shared;

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			MeisterBattle battle = c.QuestAdventure?.Meister;
			if (battle != null && GmRoomTarget.PartyReady(c, battle.Members.Select((MeisterBattle.Participant p) => (Connection: p.Connection, State: p.State, Account: p.Account, Character: p.Character))))
			{
				SpecialDungeonOwner owner = Owner(c);
				MeisterRun meisterRun = OwnedRun(c, battle.RunId);
				if (meisterRun.Leader != owner.Character || meisterRun.Attempt != battle.Attempt)
				{
					return false;
				}
				if ((object)runs.Execute(owner, battle.RunId, target.Receipt, target.Identity, Clock.GetUtcNow(), (MeisterRun next) =>
				{
					if (!next.Move(owner.Character, battle.Attempt, new PvfMeisterCatalog.Cell(target.X, target.Y), Clock.GetUtcNow(), allowUncleared: true))
					{
						throw new InvalidDataException("GM Meister phase/door is unavailable");
					}
					return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return false;
				}
				await adventure.MoveMeisterAsync(battle, target.Room, target.Direction, target.Placement, ct);
				return true;
			}
		}
		return false;
	}

	public async Task<bool> HandleBattleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party != null && Matches(party))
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
					case 191:
					case 1426:
					case 1991:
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
						MeisterRun run = OwnedRun(c, id);
						SpecialDungeonOwner owner = Owner(c);
						DateTimeOffset now = Clock.GetUtcNow();
						switch (opcode)
						{
						case 15:
							if (frame.Length != 21 || owner.Character != run.Leader)
							{
								return true;
							}
							if (BinaryPrimitives.ReadUInt32LittleEndian(Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false)) != rules.Phases[run.Phase].Dungeon)
							{
								return true;
							}
							if (run.State == MeisterRun.RunState.Suspended)
							{
								Admission(party, now, initial: false);
								string text3 = $"resume:{run.Attempt}";
								runs.Execute(owner, id, text3, Encoding.UTF8.GetBytes(text3), now, (MeisterRun next) =>
								{
									if (!next.Resume(owner.Character, now))
									{
										throw new InvalidDataException("Laboratory retry is unavailable");
									}
									return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
								});
								await AdvanceAsync(party, ct);
							}
							return true;
						case 1991:
						{
							if (frame.Length != 13 || !battles.TryGetValue(id, out MeisterBattle value) || value.Attempt != run.Attempt || value.Members.Any((MeisterBattle.Participant p) => !p.EntrySent || !p.RoomSent || !p.State.Loaded))
							{
								return true;
							}
							string text2 = $"skip:{run.Attempt}";
							if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, (MeisterRun next) =>
							{
								if (!next.SkipFirstPhase(owner.Character, run.Attempt, now))
								{
									throw new InvalidDataException("Laboratory skip is unavailable");
								}
								return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) != null)
							{
								await Send(c, 1, opcode, new byte[1] { 1 }, ct);
							}
							await AdvanceAsync(party, ct);
							return true;
						}
						case 191:
						{
							flag = frame.Length != 29;
							if (!flag)
							{
								flag = (uint)(run.State - 3) > 1u;
							}
							if (flag)
							{
								return true;
							}
							byte[] body = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
							if (body[0] > 1 || body[1] != 1)
							{
								return true;
							}
							string key = $"movie:{run.Attempt}:{owner.Character}:{body[0]}";
							if ((object)runs.Execute(owner, id, key, body[..2], now, (MeisterRun next) =>
							{
								if (!next.MovieEdge(owner.Character, run.Attempt, body[0] == 1, now))
								{
									throw new InvalidDataException("Laboratory movie edge is out of order");
								}
								return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) != null)
							{
								await adventure.EchoMeisterMovieAsync(c, body[0], ct);
							}
							await AdvanceAsync(party, ct);
							return true;
						}
						default:
						{
							ushort num = opcode;
							bool flag2 = opcode == 42 && frame.Length == 13 && run.State == MeisterRun.RunState.Result;
							if (flag2 || num == 46 || (uint)(num - 69) <= 3u || num == 1426)
							{
								flag = opcode == 72 && frame.Length == 29;
								if (flag)
								{
									flag = (uint)(run.State - 1) <= 1u;
								}
								if (flag)
								{
									byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
									if (array[0] == 1 && array[1] == 2 && array[2] <= 1)
									{
										await Retreat(c, party, run, opcode, ct);
									}
									return true;
								}
								if (run.State != MeisterRun.RunState.Result || !resultViews.Contains((id, c.ConnectionId)))
								{
									return true;
								}
								switch (opcode)
								{
								case 46:
									return true;
								case 42:
								case 72:
								{
									if (!flag2 && frame.Length != 29)
									{
										return true;
									}
									byte[] array2 = (flag2 ? Array.Empty<byte>() : Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false));
									if (!flag2 && (array2[0] != 1 || array2[1] != 2 || array2[2] > 1))
									{
										return true;
									}
									Cn115PartyDirectory.Member[] fanout = ((!flag2 && party.Leader == owner.Character) ? party.Members.Where((Cn115PartyDirectory.Member m) => m.Character != owner.Character && m.Connection != null && !m.Connection.Disconnected.IsCancellationRequested && m.Connection.Session.AccountId == m.Account && m.Connection.Session.SelectedCharacterId == m.Character && resultViews.Contains((id, m.Connection.ConnectionId)) && !run.HasAcknowledged(m.Character)).ToArray() : Array.Empty<Cn115PartyDirectory.Member>());
									string text = $"ack:{owner.Character}";
									if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (MeisterRun next) =>
									{
										if (!next.Acknowledge(owner.Character))
										{
											throw new InvalidDataException("Laboratory result owner changed");
										}
										Cn115PartyDirectory.Member[] array5 = fanout;
										foreach (Cn115PartyDirectory.Member member3 in array5)
										{
											if (next.State == MeisterRun.RunState.Result && !next.HasAcknowledged(member3.Character))
											{
												next.Acknowledge(member3.Character);
											}
										}
										return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
									}) == null)
									{
										return true;
									}
									try
									{
										if (!flag2)
										{
											goto IL_0d2d;
										}
										MeisterBattle meisterBattle = c.QuestAdventure?.Meister;
										if (meisterBattle == null)
										{
											goto IL_0d2d;
										}
										MeisterBattle.Participant participant = meisterBattle.Members.SingleOrDefault((MeisterBattle.Participant m) => m.Connection == c && m.State == c.QuestAdventure);
										if (participant != null)
										{
											await adventure.ReturnMeisterAsync(participant, acknowledge: true, ct);
										}
										goto end_IL_0c50;
										IL_0d2d:
										if (!flag2)
										{
											await adventure.AcknowledgeLegionResult(c, array2[0], array2[1], ct);
										}
										end_IL_0c50:;
									}
									catch (IOException ex)
									{
										log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed return ACK retained: " + ex.Message, c.ConnectionId);
									}
									catch (OperationCanceledException ex2) when (Cn110CommittedReturnAckR82.IsDisconnectedRecipient(ex2, c, ct))
									{
										log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed return ACK retained: " + ex2.Message, c.ConnectionId);
									}
									Cn115PartyDirectory.Member[] array3 = fanout;
									foreach (Cn115PartyDirectory.Member member in array3)
									{
										GameConnectionState tc = member.Connection;
										try
										{
											await adventure.AcknowledgeLegionResult(tc, array2[0], array2[1], ct);
										}
										catch (IOException ex3)
										{
											log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed return ACK retained: " + ex3.Message, tc.ConnectionId);
										}
										catch (OperationCanceledException ex4) when (Cn110CommittedReturnAckR82.IsDisconnectedRecipient(ex4, tc, ct))
										{
											log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed return ACK retained: " + ex4.Message, tc.ConnectionId);
										}
									}
									await AdvanceAsync(party, ct);
									return true;
								}
								default:
									num = opcode;
									flag = (uint)(num - 69) <= 1u;
									if (opcode == 1426 && frame.Length == 13)
									{
										await adventure.AcknowledgeMeisterCardAsync(c, 71, ct);
									}
									else if ((flag && frame.Length == 13) || (opcode == 71 && frame.Length == 21 && ((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false).AsSpan()).IndexOfAnyExcept((byte)0) < 0))
									{
										await adventure.AcknowledgeMeisterCardAsync(c, opcode, ct);
									}
									return true;
								}
							}
							flag = opcode == 37;
							if (flag)
							{
								flag = (uint)(run.State - 3) <= 2u;
							}
							bool flag3 = flag || run.State == MeisterRun.RunState.Fighting;
							if (!flag3)
							{
								bool flag4 = opcode == 43 && !run.HasAcknowledged(owner.Character);
								if (flag4)
								{
									MeisterRun.RunState state = run.State;
									bool flag5 = (uint)(state - 4) <= 1u;
									flag4 = flag5;
								}
								flag3 = flag4;
							}
							if (flag3 && (run.State != MeisterRun.RunState.Fighting || !(run.Deadline <= now)))
							{
								QuestAdventureState state2 = c.QuestAdventure;
								if (state2 != null)
								{
									MeisterBattle meister = state2.Meister;
									if (meister != null && !(meister.RunId != id) && meister.Attempt == run.Attempt && adventure != null && frame.Length >= 13)
									{
										MeisterBattle.Participant member2 = meister.Members.SingleOrDefault((MeisterBattle.Participant p) => p.Connection == c && p.State == state2);
										if ((object)member2 == null || !member2.EntrySent || !member2.RoomSent)
										{
											return true;
										}
										if (opcode == 42 && frame.Length == 13)
										{
											await Retreat(c, party, run, opcode, ct);
											return true;
										}
										byte[] array4 = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
										if (opcode == 37 && array4.Length == 16)
										{
											Cn115QuestAdventure.RefreshMeister(meister, run);
											await adventure.LoadMeisterAsync(member2, ct);
											foreach (ushort item in state2.Dead)
											{
												await SendLootDeath(run, member2, item, ct);
											}
											foreach (MeisterRun.Member item2 in run.Members.Where((MeisterRun.Member m) => !m.Expired && m.LifeGeneration > 0))
											{
												await Send(c, 0, 32, CharacterLifeCn115.State(checked((ushort)item2.Character), !item2.Dead || run.State == MeisterRun.RunState.Result, item2.X, item2.Y), ct);
											}
											await AdvanceAsync(party, ct);
											return true;
										}
										if (!state2.Loaded || (run.Members.Single((MeisterRun.Member m) => m.Character == owner.Character).Dead && run.State != MeisterRun.RunState.Result) || MeisterBattle.Cell(state2.CurrentRoom) != run.Position)
										{
											return true;
										}
										if (opcode == 39)
										{
											int num3 = array4.Length;
											if (num3 >= 88 && num3 <= 512 && array4.Length % 8 == 0)
											{
												await MonsterDied(c, run, state2, BinaryPrimitives.ReadUInt16LittleEndian(array4), ct);
												break;
											}
										}
										if (opcode == 43 && array4.Length == 24)
										{
											await PickLoot(c, run, state2, array4, ct);
										}
										else if (opcode == 45 && array4.Length == 128)
										{
											await Move(c, run, state2, frame, array4, ct);
										}
										break;
									}
								}
							}
							return true;
						}
						}
					}
					catch (Exception ex5) when (((ex5 is InvalidDataException || ex5 is ArgumentException || ex5 is OverflowException) ? 1 : 0) != 0)
					{
						log.Write(ProtocolLogLevel.Warn, "MEISTER", $"C{opcode} rejected: {ex5.Message}", c.ConnectionId);
					}
					return true;
				}
			}
		}
		return false;
	}

	private async Task MonsterDied(GameConnectionState c, MeisterRun run, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return;
		}
		MeisterBattle battle = state.Meister;
		PvfMeisterCatalog.Cell cell = MeisterBattle.Cell(state.CurrentRoom);
		byte[] array = records[slot];
		if (run.ActorAlive(run.Phase, cell, slot))
		{
			MeisterRun.GroundDrop[] drops = RollLoot(run, battle, cell, slot, array);
			SpecialDungeonOwner owner = Owner(c);
			string text = $"kill:{run.Phase}:{((run.Phase == 0) ? run.Attempt : 0)}:{cell.X}:{cell.Y}:{slot}";
			uint monster = BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(8));
			if ((object)runs.Execute(owner, battle.RunId, text, Encoding.UTF8.GetBytes($"{text}:{monster}"), Clock.GetUtcNow(), (MeisterRun next) =>
			{
				if (!next.Kill(owner.Character, run.Attempt, cell, slot, monster, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Laboratory actor ownership changed");
				}
				if (!battle.Profile.DisableDrop)
				{
					next.AddGroundDrops(cell, slot, drops);
				}
				return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			run = OwnedRun(c, battle.RunId);
			pendingLoot.Remove((battle.RunId, battle.Phase, cell, slot));
		}
		Cn115QuestAdventure.RefreshMeister(battle, run);
		foreach (MeisterBattle.Participant p in battle.Members.Where((MeisterBattle.Participant participant) => participant.State.Loaded && participant.State.Room == state.Room && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			try
			{
				await SendLootDeath(run, p, actor, ct);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed death retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyDeathFanoutR66.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed death retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
		await PublishState(run, ct);
	}

	private async Task Move(GameConnectionState c, MeisterRun run, QuestAdventureState state, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		MeisterBattle battle = state.Meister;
		SpecialDungeonOwner owner = Owner(c);
		string key = $"move:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		if ((object)counters.FindReceipt(owner.Account, owner.Character, battle.RunId, key, body) != null || owner.Character != run.Leader || battle.Members.Any((MeisterBattle.Participant p) => !p.State.Loaded || p.State.Room != state.Room || p.Connection.QuestAdventure != p.State))
		{
			return;
		}
		PvfMeisterCatalog.Cell target = new PvfMeisterCatalog.Cell(body[0], body[1]);
		int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => MeisterBattle.Cell(r) == target);
		if (num < 0)
		{
			return;
		}
		int num2 = target.X - run.Position.X;
		int num3 = target.Y - run.Position.Y;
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
		int direction = num4;
		if ((object)runs.Execute(owner, battle.RunId, key, body, Clock.GetUtcNow(), (MeisterRun next) =>
		{
			if ((direction < 0 || !next.Move(owner.Character, battle.Attempt, target, Clock.GetUtcNow())) && !next.Warp(owner.Character, battle.Attempt, target, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Laboratory door/warp is unavailable");
			}
			return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null)
		{
			await adventure.MoveMeisterAsync(battle, num, (direction < 0) ? ((byte?)null) : new byte?((byte)direction), MoveMapCn115.Placement(body), ct);
		}
	}

	public bool Matches(Cn115PartyDirectory.Snapshot party)
	{
		return rules.Phases.Any((PvfMeisterCatalog.Phase p) => p.Dungeon == party.Options.Info);
	}

	public void AttachRewards(Cn115ContentRewards rewards)
	{
		Awards = new Cn115MeisterAwards(rules, runs, storage, rewards);
	}

	public void Attach(Cn115QuestAdventure engine, Cn115ContentRewards? rewards = null)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Laboratory engine already attached");
		}
		adventure = engine;
		if (rewards != null)
		{
			AttachRewards(rewards);
		}
		engine.Meister = this;
		engine.Fatigue = fatigue;
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private MeisterRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		MeisterRun meisterRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (meisterRun == null || !meisterRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Missing owned laboratory run");
		}
		return meisterRun;
	}

	private SpecialDungeonEconomy[] Admission(Cn115PartyDirectory.Snapshot party, DateTimeOffset now, bool initial)
	{
		bool flag = !Matches(party);
		if (!flag)
		{
			byte capacity = party.Options.Capacity;
			flag = ((capacity < 1 || capacity > 4) ? true : false);
		}
		bool flag2 = flag;
		int num;
		if (!flag2)
		{
			num = party.Members.Length;
			flag2 = ((num < 1 || num > 4) ? true : false);
		}
		if (flag2 || !rules.Phases.All((PvfMeisterCatalog.Phase p) => p.Difficulties.Contains(party.Options.NativeByte5)))
		{
			throw new InvalidDataException("Unregistered laboratory selection/difficulty");
		}
		List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
		Cn115PartyDirectory.Member[] members = party.Members;
		num = 0;
		checked
		{
			while (num < members.Length)
			{
				Cn115PartyDirectory.Member member = members[num];
				GameConnectionState connection = member.Connection;
				CharacterRecord characterRecord = characters.Find(member.Account, member.Character);
				if ((object)characterRecord != null && connection != null && !connection.Disconnected.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected && connection.Session.AccountId == member.Account && connection.Session.SelectedCharacterId == member.Character)
				{
					byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && connection.QuestAdventure == null && !connection.QuestDungeonMenu && (!connection.SceneEntrySent || connection.TutorialReturnSent) && connection.QuestTownId == rules.Waiting.Town && connection.QuestTownArea == rules.Waiting.Index && characterRecord.TutorialCompleted && characterRecord.Level >= rules.Phases.Max((PvfMeisterCatalog.Phase p) => p.MinimumLevel) && characters.CompletedQuests(member.Account, member.Character).Contains((ushort)rules.RequiredQuest) && (!initial || inventory.Fame(characterRecord) >= rules.Admission.MinimumFame(rules.CounterDungeon, party.Options.NativeByte5)))
					{
						if (initial)
						{
							Cn115EquipmentPayment.Plan plan = null;
							IReadOnlyList<InventoryItemRecord> items = storage.List(member.Account, member.Character);
							if (runs.Access.FreeEntryMaterials)
							{
								plan = Cn115EquipmentPayment.Quote(storage, characterRecord, stackables, items, new Dictionary<uint, uint>(), NeverExpire, now);
							}
							else
							{
								foreach (PvfHigherDungeonAdmission.Ticket item in from t in rules.Admission.Tickets("MEISTER LABORATORY", party.Options.NativeByte5)
									orderby t.Preferred descending
									select t)
								{
									try
									{
										plan = Cn115EquipmentPayment.Quote(storage, characterRecord, stackables, items, new Dictionary<uint, uint> { [(uint)item.Item] = (uint)item.Count }, NeverExpire, now);
									}
									catch (InvalidDataException)
									{
										continue;
									}
									break;
								}
							}
							CharacterFatigueConsumption characterFatigueConsumption = fatigue.Quote(member.Account, member.Character, (ushort)rules.Fatigue, now);
							if ((object)plan == null || (object)characterFatigueConsumption == null)
							{
								throw new InvalidDataException("Laboratory requires a current ticket and the full PVF fatigue cost");
							}
							list.Add(new SpecialDungeonEconomy(new SpecialDungeonOwner(member.Account, member.Character), plan.GoldBefore, 0u, 0u, plan.Materials, plan.Shared, Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
							{
								Fatigue = characterFatigueConsumption
							});
						}
						num = unchecked(num + 1);
						continue;
					}
				}
				throw new InvalidDataException("Laboratory member is not eligible in the waiting area");
			}
			return list.ToArray();
		}
	}

	public async Task HandleStartAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected || !c.Session.AccountId.HasValue || !c.Session.SelectedCharacterId.HasValue)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party == null || !Matches(party))
		{
			return;
		}
		try
		{
			if (frame.Length != 13 || party.Leader != c.Session.SelectedCharacterId || party.Closing || adventure == null || Awards == null || OperationGate == null)
			{
				throw new InvalidDataException("Laboratory start is unavailable");
			}
			DateTimeOffset now = Clock.GetUtcNow();
			SpecialDungeonOwner owner = Owner(c);
			string runId = party.RunId;
			if (runId != null)
			{
				MeisterRun meisterRun = OwnedRun(c, runId);
				if (meisterRun.State == MeisterRun.RunState.Suspended)
				{
					Admission(party, now, initial: false);
					string text = $"resume:{meisterRun.Attempt}";
					if ((object)runs.Execute(owner, runId, text, Encoding.UTF8.GetBytes(text), now, (MeisterRun next) =>
					{
						if (!next.Resume(owner.Character, now))
						{
							throw new InvalidDataException("Laboratory retry is unavailable");
						}
						return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						throw new InvalidDataException("Laboratory retry changed");
					}
				}
				else if ((uint)meisterRun.State > 1u)
				{
					throw new InvalidDataException("Laboratory already ended");
				}
			}
			else
			{
				Admission(party, now, initial: true);
				MeisterRun meisterRun2 = new MeisterRun(rules, phases(party.Options.NativeByte5), party.Options.NativeByte5, owner.Character, party.Members.Select((Cn115PartyDirectory.Member m) => new MeisterRun.Member(m.Account, m.Character, m.Connection.ConnectionId, m.Seat)).ToArray(), now)
				{
					Recruitment = new MeisterRun.RecruitmentState(party.Server, party.Channel, party.Options)
				};
				string text2 = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)runs.Create(owner, meisterRun2, text2, Encoding.UTF8.GetBytes(text2), new byte[1] { 1 }) == null)
				{
					throw new InvalidDataException("Laboratory recruitment conflicted");
				}
				party = parties.BindRun(c, meisterRun2.Id.ToString("N"));
			}
			await Send(c, 1, 1987, new byte[1] { 1 }, ct);
			await AdvanceAsync(party, ct);
			StartTimer();
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "MEISTER", "C1987 rejected: " + ex.Message, c.ConnectionId);
			await Send(c, 1, 1987, MeisterCn115.StartFailure(StartFailureCode, new _003C_003Ez__ReadOnlyArray<int>(new int[4])), ct);
		}
	}

	private static async Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 1 : 0) != 0) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		await c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 laboratory {category}/{opcode}", ct);
	}

	public async Task<bool> HandleLeaveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot == null || !Matches(snapshot))
		{
			return false;
		}
		await HandleLeaveCoreAsync(c, frame, ct);
		return true;
	}

	public async Task HandleLeaveCoreAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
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
		if ((object)party == null || !Matches(party) || c.QuestTownId != rules.Recruiting.Town)
		{
			return;
		}
		string runId = party.RunId;
		if (runId != null)
		{
			MeisterRun meisterRun = OwnedRun(c, runId);
			if (meisterRun.State == MeisterRun.RunState.Result && !resultViews.Contains((runId, c.ConnectionId)) && !meisterRun.HasAcknowledged(character))
			{
				return;
			}
			MeisterRun.RunState state = meisterRun.State;
			if (state != MeisterRun.RunState.Countdown && state != MeisterRun.RunState.Suspended && state != MeisterRun.RunState.Result)
			{
				return;
			}
			string text = $"leave:{character}";
			if ((object)runs.Execute(new SpecialDungeonOwner(valueOrDefault, character), runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (MeisterRun next) =>
			{
				if (!next.LeaveCamp(character, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Laboratory departure changed");
				}
				return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
					await Send(c, 1, 13, new byte[1] { 1 }, ct);
					d.Step++;
				}
				if (d.Step == 1)
				{
					await Send(c, 0, 9, PartyCn115.EncodeDisband(d.Party.Id, d.Party.Server, d.Party.Channel), ct);
					d.Step++;
				}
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
				log.Write(ProtocolLogLevel.Warn, "MEISTER", "Departure retained: " + ex.Message, c.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyDepartureRecoveryR77.IsDisconnectedRecipient(ex2, c, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "MEISTER", "Departure retained: " + ex2.Message, c.ConnectionId);
			}
		}
	}

	private MeisterRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		MeisterBattle meisterBattle = state.Meister ?? throw new InvalidDataException("Missing laboratory scene");
		MeisterRun meisterRun = OwnedRun(c, meisterBattle.RunId);
		if (meisterRun.State != MeisterRun.RunState.Fighting || meisterRun.Deadline <= Clock.GetUtcNow() || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || meisterRun.Attempt != meisterBattle.Attempt || MeisterBattle.Cell(state.CurrentRoom) != meisterRun.Position || !meisterBattle.Members.Any((MeisterBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("Laboratory life belongs to another scene");
		}
		return meisterRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		MeisterRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Laboratory death is not owned");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.Meister.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (MeisterRun next) =>
		{
			if (!next.Die(owner.Character, run.Attempt, death.Generation, Clock.GetUtcNow(), death.X, death.Y))
			{
				throw new InvalidDataException("Laboratory death generation changed");
			}
			return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Laboratory death checkpoint conflict");
		}
	}

	internal bool AllowsVehicleRebirth(GameConnectionState c, QuestAdventureState state)
	{
		MeisterRun meisterRun = OwnedScene(c, state);
		return Cn110MeisterRebirth.IsVehicleRoom(meisterRun.Phase, phases(meisterRun.Difficulty), state.Profile.Id, state.CurrentRoom.Map.MapId, meisterRun.Position);
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		MeisterRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Laboratory revive is not owned");
		}
		return runs.PrepareBattleUse(owner, state.Meister.RunId, Clock.GetUtcNow(), (MeisterRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, run.Attempt, death.Generation, Clock.GetUtcNow()));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		MeisterRun run = OwnedScene(c, state);
		foreach (MeisterBattle.Participant item in state.Meister.Members.Where((MeisterBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			try
			{
				await Send(item.Connection, 0, 32, CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y), ct);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed live life state retained: " + ex.Message, item.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110MeisterLifeFanoutR85.IsDisconnectedRecipient(ex2, item.Connection, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed live life state retained: " + ex2.Message, item.Connection.ConnectionId);
			}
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
			throw new InvalidOperationException("Laboratory recovery requires its runtime composition");
		}
		MeisterRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (MeisterRun meisterRun in array)
		{
			MeisterRun.RecruitmentState recruitmentState = meisterRun.Recruitment ?? throw new InvalidDataException("Missing laboratory recruitment");
			MeisterRun.Member member = meisterRun.Members.First();
			parties.RestoreDormantRun(meisterRun.Id.ToString("N"), new Cn115PartyDirectory.SavedMember(member.Account, member.Character, member.Seat), recruitmentState.Server, recruitmentState.Channel, meisterRun.Leader, recruitmentState.Options, (from m in meisterRun.Members
				where !m.Expired
				select new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray());
		}
		recovered = true;
		StartTimer();
	}

	public async Task AdvanceAsync(Cn115PartyDirectory.Snapshot party, CancellationToken ct)
	{
		await RetryDepartures(ct);
		if (!Matches(party))
		{
			return;
		}
		string id = party.RunId;
		if (id == null)
		{
			return;
		}
		Cn115PartyDirectory.SavedMember runOwner = party.RunOwner;
		if ((object)runOwner == null || adventure == null || Awards == null)
		{
			return;
		}
		SpecialDungeonOwner owner = new SpecialDungeonOwner(runOwner.Account, runOwner.Character);
		DateTimeOffset now = Clock.GetUtcNow();
		MeisterRun run = runs.Find(owner, id, now);
		if (run == null)
		{
			return;
		}
		if (!run.Closed)
		{
			MeisterRun meisterRun = MeisterRun.Restore(rules, phases(run.Difficulty), run.Capture(), now, disconnect: false);
			bool flag = meisterRun.Tick(now);
			bool starting = meisterRun.State == MeisterRun.RunState.Countdown && meisterRun.Start(meisterRun.Leader, now);
			bool advancing = meisterRun.AdvancePhase(now);
			if (flag | starting | advancing)
			{
				SpecialDungeonEconomy[] payment = Array.Empty<SpecialDungeonEconomy>();
				bool rejected = false;
				if (starting)
				{
					try
					{
						payment = Admission(party, now, initial: true);
					}
					catch (InvalidDataException ex)
					{
						rejected = true;
						log.Write(ProtocolLogLevel.Warn, "MEISTER", "Unpaid admission cancelled: " + ex.Message, 0L);
					}
				}
				long revision = counters.Find(owner.Account, owner.Character, id).Revision;
				string text = $"advance:{revision}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (MeisterRun next) =>
				{
					next.Tick(now);
					if (rejected)
					{
						if (!next.Abandon(next.Leader))
						{
							throw new InvalidDataException("Laboratory cancellation changed");
						}
					}
					else if ((starting && !next.Start(next.Leader, now)) || (advancing && !next.AdvancePhase(now)))
					{
						throw new InvalidDataException("Laboratory transition changed");
					}
					return new MeisterRunStore.Transition(new byte[1] { 1 }, payment);
				}) == null)
				{
					return;
				}
				run = runs.Find(owner, id, now);
			}
		}
		Cn115PartyDirectory.Snapshot snapshot = party;
		party = parties.PruneRun(id, run.Leader, (from member2 in run.Members
			where !member2.Expired
			select member2.Character).ToHashSet());
		if (snapshot.Leader != party.Leader || snapshot.Members.Length != party.Members.Length)
		{
			dirtyRosters.Add(id);
		}
		if (dirtyRosters.Contains(id) && PublishParty != null && party.Members.Length != 0)
		{
			await PublishParty(party, ct);
			dirtyRosters.Remove(id);
		}
		if (run.StartedAt.HasValue)
		{
			foreach (Cn115PartyDirectory.Member m in party.Members.Where((Cn115PartyDirectory.Member member2) =>
			{
				GameConnectionState connection = member2.Connection;
				return connection != null && run.Owns(member2.Account, member2.Character, connection.ConnectionId);
			}))
			{
				(string id, long ConnectionId) key = (id: id, ConnectionId: m.Connection.ConnectionId);
				if (!admissionViews.Contains(key))
				{
					try
					{
						await inventory.SendBagsAsync(m.Connection, characters.Find(m.Account, m.Character), ct);
						admissionViews.Add(key);
					}
					catch (IOException ex2)
					{
						log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed admission snapshot retained: " + ex2.Message, m.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex3) when (Cn110PartyDepartureRecoveryR77.IsDisconnectedRecipient(ex3, m.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed admission snapshot retained: " + ex3.Message, m.Connection.ConnectionId);
					}
				}
			}
		}
		if (battles.TryGetValue(id, out MeisterBattle battle))
		{
			battle.Roster.RemoveAll((MeisterBattle.Participant participant) => !run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId));
		}
		MeisterRun.RunState state = run.State;
		if (((state == MeisterRun.RunState.Fighting || (uint)(state - 3) <= 2u) ? 1 : 0) != 0)
		{
			Cn115PartyDirectory.Member[] array = party.Members.Where((Cn115PartyDirectory.Member member2) =>
			{
				GameConnectionState connection = member2.Connection;
				return connection != null && run.Owns(member2.Account, member2.Character, connection.ConnectionId) && !run.HasAcknowledged(member2.Character);
			}).ToArray();
			if (array.Length != 0)
			{
				if (battle == null || battle.Attempt != run.Attempt)
				{
					battle = adventure.PrepareMeister(party with
					{
						Members = array
					}, phases(run.Difficulty)[run.Phase].Profile, run);
					battles[id] = battle;
					returned.RemoveWhere(((string Run, long Character) k) => k.Run == id);
				}
				Cn115PartyDirectory.Member[] array2 = array;
				foreach (Cn115PartyDirectory.Member member in array2)
				{
					Cn115QuestAdventure.RebindMeister(battle, member, run);
				}
				Cn115QuestAdventure.RefreshMeister(battle, run);
				foreach (MeisterBattle.Participant p in battle.Members.Where((MeisterBattle.Participant participant) => !run.HasAcknowledged(participant.Character)))
				{
					try
					{
						if (!p.EntrySent)
						{
							await adventure.EnterMeisterAsync(p, ct);
						}
						else if (!p.RoomSent)
						{
							await adventure.SendMeisterRoomAsync(p, full: true, ct);
						}
					}
					catch (IOException ex4)
					{
						log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed entry retained: " + ex4.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex5) when (Cn110PartyEntryProjectionR71.IsDisconnectedRecipient(ex5, p.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed entry retained: " + ex5.Message, p.Connection.ConnectionId);
					}
				}
			}
		}
		if (run.State == MeisterRun.RunState.Succeeded && run.ResultReady(now) && Awards.Complete(owner, id, now, Random.Shared))
		{
			run = runs.Find(owner, id, now);
		}
		bool stateDelivered = await PublishState(run, ct);
		if (run.State == MeisterRun.RunState.Result)
		{
			foreach (Cn115PartyDirectory.Member m in party.Members.Where((Cn115PartyDirectory.Member member2) =>
			{
				GameConnectionState connection = member2.Connection;
				return connection != null && run.Owns(member2.Account, member2.Character, connection.ConnectionId);
			}))
			{
				GameConnectionState c = m.Connection;
				(string id, long ConnectionId) key = (id: id, ConnectionId: c.ConnectionId);
				if (run.HasAcknowledged(m.Character) || resultViews.Contains(key))
				{
					continue;
				}
				QuestAdventureState state2 = c.QuestAdventure;
				if (state2 == null)
				{
					continue;
				}
				MeisterBattle meister = state2.Meister;
				if (meister == null || !state2.Loaded || meister.RunId != id || meister.Attempt != run.Attempt)
				{
					continue;
				}
				try
				{
					foreach (MeisterRun.Member item in run.Members.Where((MeisterRun.Member member2) => !member2.Expired && member2.Dead))
					{
						await Send(c, 0, 32, CharacterLifeCn115.State(checked((ushort)item.Character), alive: true, item.X, item.Y), ct);
					}
					DungeonCharacterLife life = state2.Life;
					if ((object)life != null && life.Dead)
					{
						state2.Life = life with
						{
							Dead = false
						};
					}
					await inventory.SendBagsAsync(c, characters.Find(m.Account, m.Character), ct);
					QuestAdventureProfile profile = phases(run.Difficulty)[1].Profile;
					await adventure.PresentMeisterCardsAsync(c, profile, Awards.View(run, Convert.FromHexString(profile.RewardsHex)), ct);
					state2.Settled = true;
					await adventure.NotifyCn110ContentCompletionAsync(c, m.Account, m.Character, state2, "meister", ct);
					resultViews.Add(key);
				}
				catch (IOException ex6)
				{
					log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed cards retained: " + ex6.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex7) when (Cn110PartySettlementRetentionR73.IsDisconnectedRecipient(ex7, c, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed cards retained: " + ex7.Message, c.ConnectionId);
				}
			}
		}
		if (run.State == MeisterRun.RunState.Result && battle != null)
		{
			foreach (MeisterBattle.Participant p in battle.Members.Where((MeisterBattle.Participant participant) => run.HasAcknowledged(participant.Character) && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				if (!returned.Contains((id, p.Character)))
				{
					try
					{
						await adventure.ReturnMeisterAsync(p, acknowledge: false, ct);
						returned.Add((id, p.Character));
					}
					catch (IOException ex8)
					{
						log.Write(ProtocolLogLevel.Warn, "MEISTER", "Acknowledged return retained: " + ex8.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex9) when (Cn110PartySettlementRetentionR73.IsDisconnectedRecipient(ex9, p.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "MEISTER", "Acknowledged return retained: " + ex9.Message, p.Connection.ConnectionId);
					}
				}
			}
		}
		state = run.State;
		if (state != MeisterRun.RunState.Suspended && (uint)(state - 6) > 1u)
		{
			return;
		}
		bool pending = !stateDelivered;
		if (battle != null)
		{
			foreach (MeisterBattle.Participant p in battle.Members.Where((MeisterBattle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				if (!returned.Contains((id, p.Character)))
				{
					try
					{
						await adventure.ReturnMeisterAsync(p, acknowledge: false, ct);
						returned.Add((id, p.Character));
					}
					catch (IOException ex10)
					{
						pending = true;
						log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed return retained: " + ex10.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex11) when (Cn110PartySettlementRetentionR73.IsDisconnectedRecipient(ex11, p.Connection, ct))
					{
						pending = true;
						log.Write(ProtocolLogLevel.Warn, "MEISTER", "Committed return retained: " + ex11.Message, p.Connection.ConnectionId);
					}
				}
			}
		}
		if (!run.Closed | pending)
		{
			return;
		}
		parties.ReleaseRun(id, disband: false);
		battles.Remove(id);
		projected.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToList().ForEach(((string Run, long Connection) k) =>
		{
			projected.Remove(k);
		});
		resultViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		returned.RemoveWhere(((string Run, long Character) k) => k.Run == id);
		admissionViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		pendingLoot.Keys.Where(((string Run, int Phase, PvfMeisterCatalog.Cell Cell, int Slot) k) => k.Run == id).ToList().ForEach(((string Run, int Phase, PvfMeisterCatalog.Cell Cell, int Slot) k) =>
		{
			pendingLoot.Remove(k);
		});
		dirtyRosters.Remove(id);
		if (PublishParty == null)
		{
			return;
		}
		GameConnectionState gameConnectionState = party.Members.FirstOrDefault((Cn115PartyDirectory.Member member2) => member2.Connection != null)?.Connection;
		if (gameConnectionState != null)
		{
			Cn115PartyDirectory.Snapshot snapshot2 = parties.Find(gameConnectionState);
			if ((object)snapshot2 != null)
			{
				await PublishParty(snapshot2, ct);
			}
		}
	}

	private async Task<bool> PublishState(MeisterRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		Cn115PartyDirectory.Snapshot snapshot = parties.FindRun(id);
		if ((object)snapshot == null)
		{
			return true;
		}
		bool delivered = true;
		byte[] body = Cn115MeisterState.Build(run, rules, Clock.GetUtcNow());
		Cn115PartyDirectory.Member[] members = snapshot.Members;
		Cn115PartyDirectory.Member[] array = members;
		foreach (Cn115PartyDirectory.Member member in array)
		{
			GameConnectionState c = member.Connection;
			if (c == null || !run.Owns(member.Account, member.Character, c.ConnectionId) || run.HasAcknowledged(member.Character))
			{
				continue;
			}
			if ((uint)(run.State - 3) <= 2u)
			{
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure == null)
				{
					continue;
				}
				MeisterBattle meister = questAdventure.Meister;
				if (meister == null || !questAdventure.Loaded || meister.RunId != id || meister.Attempt != run.Attempt)
				{
					continue;
				}
			}
			(string id, long ConnectionId) key = (id: id, ConnectionId: c.ConnectionId);
			if (!projected.TryGetValue(key, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				try
				{
					await Send(c, 0, 2173, body, ct);
					projected[key] = body;
				}
				catch (IOException ex)
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "MEISTER", "State retained: " + ex.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartySettlementProjectionR74.IsDisconnectedRecipient(ex2, c, ct))
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "MEISTER", "State retained: " + ex2.Message, c.ConnectionId);
				}
			}
		}
		return delivered;
	}

	public Task ReconcileAsync(GameConnectionState connection, CancellationToken ct)
	{
		return ReconcileAsync(connection, ct, null);
	}

	public async Task ReconcileAsync(GameConnectionState connection, CancellationToken ct, ActiveSpecialDungeonLookup? activeRuns)
	{
		await RetryDepartures(ct);
		DateTimeOffset now = Clock.GetUtcNow();
		foreach (Cn115PartyDirectory.Snapshot item in parties.PaidRuns().Where(Matches))
		{
			Cn115PartyDirectory.SavedMember runOwner = item.RunOwner;
			if ((object)runOwner == null)
			{
				continue;
			}
			SpecialDungeonOwner actor = new SpecialDungeonOwner(runOwner.Account, runOwner.Character);
			MeisterRun meisterRun = runs.Find(actor, item.RunId, now);
			if (meisterRun == null || meisterRun.Closed)
			{
				await AdvanceAsync(item, ct);
				continue;
			}
			foreach (MeisterRun.Member m in meisterRun.Members.Where((MeisterRun.Member member2) => !member2.Expired && !member2.DisconnectedAt.HasValue))
			{
				GameConnectionState gameConnectionState = item.Members.SingleOrDefault((Cn115PartyDirectory.Member p) => p.Character == m.Character)?.Connection;
				if (gameConnectionState == null || gameConnectionState.ConnectionId != m.Connection || gameConnectionState.Disconnected.IsCancellationRequested || gameConnectionState.Session.State != SessionState.CharacterSelected || gameConnectionState.Session.AccountId != m.Account || gameConnectionState.Session.SelectedCharacterId != m.Character)
				{
					string text = $"disconnect:{process}:{m.Character}:{m.Connection}";
					if ((object)runs.Execute(actor, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (MeisterRun next) =>
					{
						if (!next.Disconnect(m.Account, m.Character, m.Connection, now))
						{
							throw new InvalidDataException("Laboratory disconnect changed");
						}
						return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						throw new InvalidDataException("Laboratory disconnect was not saved");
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
		ActiveSpecialDungeon activeSpecialDungeon = counters.FindActive(account, character, activeRuns);
		if (activeSpecialDungeon?.Content != "special:Meister")
		{
			return;
		}
		MeisterRun meisterRun2 = runs.Find(actor2, activeSpecialDungeon.RunId, now);
		if (meisterRun2.Closed)
		{
			return;
		}
		MeisterRun.RecruitmentState recruitment = meisterRun2.Recruitment;
		if ((object)recruitment == null || recruitment.Server != connection.Cn115ServerNo || recruitment.Channel != connection.Cn115ChannelNo || connection.QuestTownId != rules.Recruiting.Town)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(connection);
		if (meisterRun2.Owns(account, character, connection.ConnectionId) && snapshot?.RunId == activeSpecialDungeon.RunId)
		{
			await AdvanceAsync(snapshot, ct);
			return;
		}
		if ((object)snapshot != null && snapshot.RunId != activeSpecialDungeon.RunId)
		{
			throw new InvalidDataException("Laboratory recovery conflicts with recruitment");
		}
		MeisterRun.Member member = meisterRun2.Members.Single((MeisterRun.Member member2) => member2.Account == account && member2.Character == character);
		if (!member.Expired && member.DisconnectedAt.HasValue)
		{
			Cn115PartyDirectory.Snapshot restored = parties.RestoreRun(connection, activeSpecialDungeon.RunId, recruitment.Server, recruitment.Channel, meisterRun2.Leader, recruitment.Options, (from member2 in meisterRun2.Members
				where !member2.Expired
				select new Cn115PartyDirectory.SavedMember(member2.Account, member2.Character, member2.Seat)).ToArray());
			string text2 = $"reconnect:{process}:{character}:{connection.ConnectionId}:{member.DisconnectedAt.Value.UtcTicks}";
			if ((object)runs.Execute(actor2, activeSpecialDungeon.RunId, text2, Encoding.UTF8.GetBytes(text2), now, (MeisterRun next) =>
			{
				if (!next.Reconnect(account, character, connection.ConnectionId, now))
				{
					throw new InvalidDataException("Laboratory reconnect expired");
				}
				return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Laboratory reconnect was not saved");
			}
			if (PublishParty != null)
			{
				await PublishParty(restored, ct);
			}
			await AdvanceAsync(restored, ct);
			StartTimer();
		}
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
		_ = 2;
		try
		{
			while (await timer.WaitForNextTickAsync(stopping.Token))
			{
				await OperationGate.WaitAsync(stopping.Token);
				try
				{
					foreach (Cn115PartyDirectory.Snapshot party in parties.PaidRuns().Where(Matches))
					{
						try
						{
							await AdvanceAsync(party, stopping.Token);
						}
						catch (Exception ex) when (!(ex is OperationCanceledException))
						{
							log.Write(ProtocolLogLevel.Warn, "MEISTER", "Timer " + party.RunId + ": " + ex.Message, 0L);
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
		returned.Clear();
		admissionViews.Clear();
		pendingLoot.Clear();
		departures.Clear();
		dirtyRosters.Clear();
		stopping.Dispose();
	}

	public void AttachGroundRewards(PvfSpecialGroundDrops drops, Cn115ContentRewards rewards, Func<uint, bool> isRecipe, Func<uint, PvfContentRewardRecipe> recipe)
	{
		if (drops.Dungeon != rules.Phases[1].Dungeon)
		{
			throw new InvalidDataException("Different laboratory drop dungeon");
		}
		groundRewards = new Cn115SpecialGroundRewards(drops, rewards, isRecipe, recipe);
	}

	private byte[][] RollGroundCores(QuestAdventureProfile profile, byte[] record, CharacterRecord recipient)
	{
		if (RollGround != null)
		{
			return RollGround(profile, record);
		}
		if (groundRewards == null || profile.Id != rules.Phases[1].Dungeon)
		{
			throw new InvalidDataException("Laboratory dedicated ground rewards are not attached to this phase");
		}
		byte[][] array = adventure.RollTotalWarGround(profile, record, goldOnly: true);
		byte[][] array2 = groundRewards.Roll(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)), record[13], profile.Difficulty, GroundRandom, recipient);
		int num = 0;
		byte[][] array3 = new byte[array.Length + array2.Length][];
		ReadOnlySpan<byte[]> readOnlySpan = new ReadOnlySpan<byte[]>(array);
		readOnlySpan.CopyTo(new Span<byte[]>(array3).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		ReadOnlySpan<byte[]> readOnlySpan2 = new ReadOnlySpan<byte[]>(array2);
		readOnlySpan2.CopyTo(new Span<byte[]>(array3).Slice(num, readOnlySpan2.Length));
		num += readOnlySpan2.Length;
		return array3;
	}

	private MeisterRun.GroundDrop[] RollLoot(MeisterRun run, MeisterBattle battle, PvfMeisterCatalog.Cell cell, int slot, byte[] record)
	{
		if (battle.Profile.DisableDrop)
		{
			return Array.Empty<MeisterRun.GroundDrop>();
		}
		(string, int, PvfMeisterCatalog.Cell, int) key = (battle.RunId, run.Phase, cell, slot);
		if (pendingLoot.TryGetValue(key, out MeisterRun.GroundDrop[] value))
		{
			return value;
		}
		List<MeisterRun.GroundDrop> list = new List<MeisterRun.GroundDrop>();
		uint num = Math.Max(1u, Math.Max(checked(run.GroundDrops.Select((MeisterRun.GroundDrop d) => d.Key).DefaultIfEmpty(0u).Max() + 1), battle.Members.Max((MeisterBattle.Participant m) => m.Connection.NextOrdinaryDrop)));
		foreach (MeisterBattle.Participant item in battle.Members.Where((MeisterBattle.Participant p) => p.State.Loaded && p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			CharacterRecord recipient = characters.Find(item.Account, item.Character) ?? throw new InvalidDataException("Missing advanced dungeon drop recipient");
			byte[][] array = RollGroundCores(battle.Profile, record, recipient);
			foreach (byte[] core in array)
			{
				if (num == uint.MaxValue)
				{
					throw new InvalidDataException("Laboratory ground object keys exhausted");
				}
				list.Add(new MeisterRun.GroundDrop(item.Character, num++, run.Phase, cell, slot, core));
			}
		}
		foreach (MeisterBattle.Participant member in battle.Members)
		{
			member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, num);
		}
		return pendingLoot[key] = list.ToArray();
	}

	private Task SendLootDeath(MeisterRun run, MeisterBattle.Participant p, ushort actor, CancellationToken ct)
	{
		byte[][] records = p.State.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return Task.CompletedTask;
		}
		PvfMeisterCatalog.Cell cell = MeisterBattle.Cell(p.State.CurrentRoom);
		DungeonDropCn115.Drop[] drops = (from d in run.GroundDrops
			where d.Character == p.Character && d.Phase == p.State.Meister.Phase && d.Cell == cell && d.MonsterSlot == slot && !d.PickedSlot.HasValue
			select checked(new DungeonDropCn115.Drop(d.Key, d.Core, 0u, (ushort)p.Character, (ushort)p.Character))).ToArray();
		QuestAdventureState state = p.State;
		return (state.AdvancedResult ?? (state.AdvancedResult = new Cn110AdvancedResult())).ShowDeath(adventure, p.Connection, actor, drops, records[slot][13] == 3, ct);
	}

	private async Task PickLoot(GameConnectionState c, MeisterRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		uint? key = DungeonDropCn115.PickupKey(body);
		MeisterRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((MeisterRun.GroundDrop d) => d.Key == key && d.Character == owner.Character && d.Phase == run.Phase && d.Cell == run.Position);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing laboratory loot owner");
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
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, state.Meister.RunId, c.ConnectionId, state.Meister.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
		if ((object)specialDungeonCommitResult == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		await adventure.SendTotalWarPickup(c, specialDungeonCommitResult.Response, ct);
		await inventory.AfterGroundPickupAsync(c, player, groundPickup, ct);
		await inventory.RefreshPickup(c, player, specialDungeonCommitResult.Replayed ? null : groundPickup, ct);
	}

	public async Task<bool> HandleAbandonAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot == null || !Matches(snapshot))
		{
			return false;
		}
		if (frame.Length == 13 && c.Session.State == SessionState.CharacterSelected)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && snapshot.Leader == c.Session.SelectedCharacterId && c.QuestAdventure == null && c.QuestTownId == rules.Waiting.Town && c.QuestTownArea == rules.Waiting.Index)
			{
				try
				{
					string runId = snapshot.RunId;
					if (runId != null)
					{
						MeisterRun run = OwnedRun(c, runId);
						if (!run.Closed)
						{
							string text = $"abandon:{run.Attempt}";
							if ((object)runs.Execute(Owner(c), runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (MeisterRun next) =>
							{
								if (!next.Abandon(run.Leader))
								{
									throw new InvalidDataException("Laboratory is not waiting in camp");
								}
								return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) == null)
							{
								return true;
							}
						}
						await AdvanceAsync(snapshot, ct);
					}
					await Send(c, 1, 1736, new byte[1] { 1 }, ct);
				}
				catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "MEISTER", "C1736 rejected: " + ex.Message, c.ConnectionId);
				}
				return true;
			}
		}
		return true;
	}

	private async Task Retreat(GameConnectionState c, Cn115PartyDirectory.Snapshot party, MeisterRun run, ushort opcode, CancellationToken ct)
	{
		if (c.Session.SelectedCharacterId != run.Leader || adventure == null)
		{
			return;
		}
		if (run.State == MeisterRun.RunState.Fighting)
		{
			MeisterBattle meisterBattle = c.QuestAdventure?.Meister;
			if (meisterBattle == null || meisterBattle.RunId != party.RunId || meisterBattle.Attempt != run.Attempt)
			{
				return;
			}
			string text = $"retreat:{run.Attempt}";
			if ((object)runs.Execute(Owner(c), meisterBattle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (MeisterRun next) =>
			{
				if (!next.Retreat(run.Leader, run.Attempt, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Laboratory retreat changed");
				}
				return new MeisterRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
		}
		else if (run.State != MeisterRun.RunState.Suspended)
		{
			return;
		}
		if (opcode == 72)
		{
			await adventure.AcknowledgeLegionResult(c, 1, 2, ct);
		}
		else
		{
			await Send(c, 1, 42, new byte[1] { 1 }, ct);
		}
		await AdvanceAsync(party, ct);
	}
}
