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

public sealed class Cn115SeonPreparation(Cn115PartyDirectory parties, SeonRunStore runs, SqliteSpecialDungeonStore counters, PvfSeonCatalog catalog, Func<byte, Random, PvfSeonProfile> scene, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115Inventory inventory, PvfContentStore stackables, Cn115Fatigue fatigue, IProtocolLog log) : IAsyncDisposable
{
	private sealed class Departure(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member member)
	{
		public Cn115PartyDirectory.Snapshot Party = party;

		public Cn115PartyDirectory.Member Member = member;

		public int Step;
	}

	private sealed record PendingBuff(GameConnectionState Connection, long Attempt, DateTimeOffset Deadline, byte[] Response);

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, SeonBattle> battles = new Dictionary<string, SeonBattle>();

	private Cn115QuestAdventure? adventure;

	private readonly Dictionary<(long Connection, long Character), Departure> departures = new Dictionary<(long, long), Departure>();

	private readonly HashSet<string> dirtyRosters = new HashSet<string>();

	private readonly Dictionary<(string Run, long Attempt, long Connection, long Character), DungeonCharacterLife> lifeViews = new Dictionary<(string, long, long, long), DungeonCharacterLife>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timerLoop;

	private bool recovered;

	private readonly Dictionary<(string Run, long Connection), byte[]> projected = new Dictionary<(string, long), byte[]>();

	private readonly HashSet<(string Run, long Connection)> resultViews = new HashSet<(string, long)>();

	private readonly HashSet<(string Run, long Connection, long Character)> returned = new HashSet<(string, long, long)>();

	private readonly HashSet<(string Run, long Connection)> admissionViews = new HashSet<(string, long)>();

	private readonly Dictionary<(string Run, PvfSeonDungeon.Cell Cell, int Slot), SeonRun.GroundDrop[]> pendingLoot = new Dictionary<(string, PvfSeonDungeon.Cell, int), SeonRun.GroundDrop[]>();

	private Cn115SpecialGroundRewards? groundRewards;

	private readonly HashSet<(string Run, string Receipt)> buffReplies = new HashSet<(string, string)>();

	private readonly Dictionary<(string Run, string Receipt), PendingBuff> pendingBuffs = new Dictionary<(string, string), PendingBuff>();

	private readonly HashSet<(string Run, long Connection)> pendingQuests = new HashSet<(string, long)>();

	private PvfSeonDungeon rules => catalog.Common;

	internal PvfSeonDungeon.Area WaitingArea => rules.Waiting;

	public uint Dungeon => checked((uint)rules.Dungeon);

	public ushort StartCommand
	{
		get
		{
			if (catalog.Dusk == null)
			{
				if (catalog.WhiteCloud == null)
				{
					return 2132;
				}
				return 2130;
			}
			return 2084;
		}
	}

	public ushort StateNotification
	{
		get
		{
			if (catalog.Dusk == null)
			{
				if (catalog.WhiteCloud == null)
				{
					return 2416;
				}
				return 2414;
			}
			return 2317;
		}
	}

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public bool NeverExpire { get; set; }

	public ushort StartFailureCode { get; set; } = 1;

	public Cn115SeonAwards? Awards { get; private set; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; set; }

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; set; }

	public Random GroundRandom { get; set; } = Random.Shared;

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null && Owns(c))
		{
			SeonBattle battle = c.QuestAdventure?.Seon;
			if (battle != null && GmRoomTarget.PartyReady(c, battle.Members.Select((SeonBattle.Participant p) => (Connection: p.Connection, State: p.State, Account: p.Account, Character: p.Character))))
			{
				SpecialDungeonOwner owner = Owner(c);
				SeonRun seonRun = OwnedRun(c, battle.RunId);
				if (seonRun.Leader != owner.Character || seonRun.Attempt != battle.Attempt)
				{
					return false;
				}
				byte b = target.Direction;
				PvfSolidarisCatalog solidaris = catalog.Solidaris;
				if (solidaris != null)
				{
					int num = SolidarisRoute.Restore(solidaris, seonRun.Solidaris).MovementDirection(new PvfSeonDungeon.Cell(target.X, target.Y));
					if (num < 0)
					{
						return false;
					}
					b = checked((byte)num);
					target.Placement[4] = b;
					target.Placement[5] = 5;
				}
				if ((object)runs.Execute(owner, battle.RunId, target.Receipt, target.Identity, Clock.GetUtcNow(), (SeonRun next) =>
				{
					if (!next.Move(owner.Character, battle.Attempt, new PvfSeonDungeon.Cell(target.X, target.Y), Clock.GetUtcNow(), allowUncleared: true))
					{
						throw new InvalidDataException("GM Seon route/door is unavailable");
					}
					return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return false;
				}
				await adventure.MoveSeonAsync(battle, target.Room, b, target.Placement, ct);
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
					case 1426:
					case 1646:
					case 2131:
					case 2133:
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
						SeonRun run = OwnedRun(c, id);
						SpecialDungeonOwner owner = Owner(c);
						DateTimeOffset now = Clock.GetUtcNow();
						switch (opcode)
						{
						case 15:
							if (frame.Length != 21 || owner.Character != run.Leader)
							{
								return true;
							}
							if (BinaryPrimitives.ReadUInt32LittleEndian(Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false)) != rules.Dungeon)
							{
								return true;
							}
							if (run.State == SeonRun.RunState.Suspended)
							{
								Admission(party, now, initial: false);
								string text3 = $"resume:{run.Attempt}";
								runs.Execute(owner, id, text3, Encoding.UTF8.GetBytes(text3), now, (SeonRun next) =>
								{
									if (!next.Resume(owner.Character, now))
									{
										throw new InvalidDataException("Seon retry is unavailable");
									}
									return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
								});
								await AdvanceAsync(party, ct);
							}
							return true;
						case 1646:
							if (frame.Length == 21 && Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false)[0] == 1 && run.State == SeonRun.RunState.Succeeded)
							{
								QuestAdventureState questAdventure = c.QuestAdventure;
								if (questAdventure != null)
								{
									SeonBattle seon2 = questAdventure.Seon;
									if (seon2 != null && questAdventure.Loaded && !(seon2.RunId != id) && seon2.Attempt == run.Attempt)
									{
										string text2 = $"movie:{run.Attempt}:{owner.Character}";
										runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, (SeonRun next) =>
										{
											if (!next.MovieFinished(owner.Character))
											{
												throw new InvalidDataException("Seon movie owner changed");
											}
											return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
										});
										await AdvanceAsync(party, ct);
										return true;
									}
								}
							}
							return true;
						default:
						{
							ushort num = opcode;
							bool resultExit = opcode == 42 && frame.Length == 13 && run.State == SeonRun.RunState.Result;
							if (resultExit || num == 46 || (uint)(num - 69) <= 3u || num == 1426)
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
								if (run.State != SeonRun.RunState.Result || !resultViews.Contains((id, c.ConnectionId)))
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
									if (!resultExit && frame.Length != 29)
									{
										return true;
									}
									byte[] array2 = (resultExit ? Array.Empty<byte>() : Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false));
									if (!resultExit && (array2[0] != 1 || array2[1] != 2 || array2[2] > 1))
									{
										return true;
									}
									Cn110AdvancedResult flow = c.QuestAdventure?.AdvancedResult;
									if (flow == null)
									{
										return true;
									}
									Cn115PartyDirectory.Member[] fanout = ((!resultExit && party.Leader == owner.Character) ? party.Members.Where((Cn115PartyDirectory.Member m) => m.Character != owner.Character && m.Connection != null && !m.Connection.Disconnected.IsCancellationRequested && m.Connection.Session.AccountId == m.Account && m.Connection.Session.SelectedCharacterId == m.Character && resultViews.Contains((id, m.Connection.ConnectionId)) && m.Connection.QuestAdventure?.AdvancedResult != null && !run.HasAcknowledged(m.Character)).ToArray() : Array.Empty<Cn115PartyDirectory.Member>());
									string text = $"ack:{owner.Character}";
									if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (SeonRun next) =>
									{
										if (!next.Acknowledge(owner.Character))
										{
											throw new InvalidDataException("Seon result owner changed");
										}
										Cn115PartyDirectory.Member[] array5 = fanout;
										foreach (Cn115PartyDirectory.Member member3 in array5)
										{
											if (next.State == SeonRun.RunState.Result && !next.HasAcknowledged(member3.Character))
											{
												next.Acknowledge(member3.Character);
											}
										}
										return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
									}) == null)
									{
										return true;
									}
									try
									{
										flow.ExitCommand = opcode;
										if (resultExit)
										{
											SeonBattle seonBattle = c.QuestAdventure?.Seon;
											if (seonBattle != null)
											{
												SeonBattle.Participant participant = seonBattle.Members.SingleOrDefault((SeonBattle.Participant m) => m.Connection == c && m.State == c.QuestAdventure);
												if (participant != null)
												{
													await adventure.ReturnSeonAsync(participant, acknowledge: true, ct);
												}
												goto IL_0ba3;
											}
										}
										if (!resultExit)
										{
											await adventure.AcknowledgeLegionResult(c, array2[0], array2[1], ct);
										}
										goto IL_0ba3;
										IL_0ba3:
										if (!resultExit)
										{
											flow.Delivery.ReturnAckSent = true;
										}
										if (resultExit && c.QuestAdventure == null)
										{
											returned.Add((id, c.ConnectionId, owner.Character));
										}
									}
									catch (IOException ex)
									{
										log.Write(ProtocolLogLevel.Warn, "SEON", "Committed return ACK retained: " + ex.Message, c.ConnectionId);
									}
									catch (OperationCanceledException ex2) when (Cn110CommittedReturnAckR82.IsDisconnectedRecipient(ex2, c, ct))
									{
										log.Write(ProtocolLogLevel.Warn, "SEON", "Committed return ACK retained: " + ex2.Message, c.ConnectionId);
									}
									Cn115PartyDirectory.Member[] array3 = fanout;
									foreach (Cn115PartyDirectory.Member member in array3)
									{
										GameConnectionState tc = member.Connection;
										Cn110AdvancedResult tflow = tc.QuestAdventure?.AdvancedResult;
										try
										{
											if (tflow != null)
											{
												tflow.ExitCommand = opcode;
											}
											await adventure.AcknowledgeLegionResult(tc, array2[0], array2[1], ct);
											if (tflow != null)
											{
												tflow.Delivery.ReturnAckSent = true;
											}
										}
										catch (IOException ex3)
										{
											log.Write(ProtocolLogLevel.Warn, "SEON", "Committed return ACK retained: " + ex3.Message, tc.ConnectionId);
										}
										catch (OperationCanceledException ex4) when (Cn110CommittedReturnAckR82.IsDisconnectedRecipient(ex4, tc, ct))
										{
											log.Write(ProtocolLogLevel.Warn, "SEON", "Committed return ACK retained: " + ex4.Message, tc.ConnectionId);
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
										await adventure.AcknowledgeSeonCardAsync(c, 71, ct);
									}
									else if ((flag && frame.Length == 13) || (opcode == 71 && frame.Length == 21 && ((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false).AsSpan()).IndexOfAnyExcept((byte)0) < 0))
									{
										await adventure.AcknowledgeSeonCardAsync(c, opcode, ct);
									}
									return true;
								}
							}
							flag = opcode == 37;
							if (flag)
							{
								flag = (uint)(run.State - 3) <= 1u;
							}
							bool flag2 = flag || run.State == SeonRun.RunState.Fighting;
							if (!flag2)
							{
								bool flag3 = opcode == 43 && !run.HasAcknowledged(owner.Character);
								if (flag3)
								{
									SeonRun.RunState state = run.State;
									bool flag4 = (uint)(state - 3) <= 1u;
									flag3 = flag4;
								}
								flag2 = flag3;
							}
							if (flag2 && (run.State != SeonRun.RunState.Fighting || !(run.Deadline <= now)))
							{
								QuestAdventureState state2 = c.QuestAdventure;
								if (state2 != null)
								{
									SeonBattle seon = state2.Seon;
									if (seon != null && !(seon.RunId != id) && seon.Attempt == run.Attempt && adventure != null && frame.Length >= 13)
									{
										SeonBattle.Participant member2 = seon.Members.SingleOrDefault((SeonBattle.Participant p) => p.Connection == c && p.State == state2);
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
											Cn115QuestAdventure.RefreshSeon(seon, run);
											await adventure.LoadSeonAsync(member2, ct);
											pendingQuests.Add((id, c.ConnectionId));
											foreach (ushort item in state2.Dead)
											{
												await SendLootDeath(run, member2, item, ct);
											}
											await PublishLife(run, member2, force: true, ct);
											await AdvanceAsync(party, ct);
											return true;
										}
										if (!state2.Loaded || (run.Members.Single((SeonRun.Member m) => m.Character == owner.Character).Dead && run.State != SeonRun.RunState.Result) || SeonBattle.Cell(state2.CurrentRoom) != run.Position)
										{
											return true;
										}
										num = opcode;
										if (((num == 2131 || num == 2133) ? 1 : 0) != 0)
										{
											await SpecialRequest(c, run, frame, array4, opcode, ct);
											break;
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
						log.Write(ProtocolLogLevel.Warn, "SEON", $"C{opcode} rejected: {ex5.Message}", c.ConnectionId);
					}
					return true;
				}
			}
		}
		return false;
	}

	private async Task MonsterDied(GameConnectionState c, SeonRun run, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return;
		}
		SeonBattle battle = state.Seon;
		PvfSeonDungeon.Cell cell = SeonBattle.Cell(state.CurrentRoom);
		byte[] record = records[slot];
		if (run.ActorAlive(cell, slot))
		{
			SeonRun.GroundDrop[] drops = RollLoot(run, battle, cell, slot, record);
			SpecialDungeonOwner owner = Owner(c);
			string text = $"kill:{cell.X}:{cell.Y}:{slot}";
			uint monster = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
			if ((object)runs.Execute(owner, battle.RunId, text, Encoding.UTF8.GetBytes($"{text}:{monster}"), Clock.GetUtcNow(), (SeonRun next) =>
			{
				if (!next.Kill(owner.Character, run.Attempt, cell, slot, monster, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Seon actor ownership changed");
				}
				if (!battle.Profile.DisableDrop)
				{
					next.AddGroundDrops(cell, slot, drops);
				}
				return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())
				{
					Quests = adventure.SeonQuestPlan(battle, next, record, $"{battle.RunId}:seon:{cell.X}:{cell.Y}:{slot}")
				};
			}) == null)
			{
				return;
			}
			run = OwnedRun(c, battle.RunId);
			pendingLoot.Remove((battle.RunId, cell, slot));
			foreach (SeonBattle.Participant member in battle.Members)
			{
				pendingQuests.Add((battle.RunId, member.Connection.ConnectionId));
			}
		}
		Cn115QuestAdventure.RefreshSeon(battle, run);
		foreach (SeonBattle.Participant p in battle.Members.Where((SeonBattle.Participant participant) => participant.State.Loaded && participant.State.Room == state.Room && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			try
			{
				await SendLootDeath(run, p, actor, ct);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "SEON", "Committed death retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyDeathFanoutR66.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "SEON", "Committed death retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
		await PublishState(run, ct);
		await PublishQuests(run, ct);
	}

	private async Task Move(GameConnectionState c, SeonRun run, QuestAdventureState state, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		SeonBattle battle = state.Seon;
		SpecialDungeonOwner owner = Owner(c);
		string key = $"move:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		if ((object)counters.FindReceipt(owner.Account, owner.Character, battle.RunId, key, body) != null || owner.Character != run.Leader || battle.Members.Any((SeonBattle.Participant p) => !p.State.Loaded || p.State.Room != state.Room || p.Connection.QuestAdventure != p.State))
		{
			return;
		}
		PvfSeonDungeon.Cell target = new PvfSeonDungeon.Cell(body[0], body[1]);
		int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => SeonBattle.Cell(r) == target);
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
		int num5 = num4;
		byte[] array = MoveMapCn115.Placement(body);
		PvfWhiteCloudCatalog whiteCloud = catalog.WhiteCloud;
		bool flag = whiteCloud != null && (run.Position == whiteCloud.Center || target == whiteCloud.Center);
		PvfSolidarisCatalog solidaris = catalog.Solidaris;
		if (solidaris != null)
		{
			num5 = SolidarisRoute.Restore(solidaris, run.Solidaris).MovementDirection(target);
			array[4] = (byte)num5;
			array[5] = 5;
		}
		if ((object)runs.Execute(owner, battle.RunId, key, body, Clock.GetUtcNow(), (SeonRun next) =>
		{
			if (!next.Move(owner.Character, battle.Attempt, target, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Seon door/portal is unavailable");
			}
			return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null)
		{
			await adventure.MoveSeonAsync(battle, num, (flag || num5 < 0) ? ((byte?)null) : new byte?((byte)num5), array, ct);
		}
	}

	public bool Owns(GameConnectionState c)
	{
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot != null)
		{
			return Matches(snapshot);
		}
		return false;
	}

	private byte[] StartFailure()
	{
		if (catalog.Dusk == null)
		{
			if (catalog.WhiteCloud == null)
			{
				return SolidarisCn115.StartFailure(StartFailureCode, new _003C_003Ez__ReadOnlyArray<int>(new int[4]));
			}
			return WhiteCloudCn115.StartFailure(StartFailureCode, new _003C_003Ez__ReadOnlyArray<int>(new int[4]));
		}
		return NoblesseDuskCn115.StartFailure(StartFailureCode, 0, new _003C_003Ez__ReadOnlyArray<int>(new int[4]));
	}

	public bool Matches(Cn115PartyDirectory.Snapshot party)
	{
		return party.Options.Info == rules.Dungeon;
	}

	private static byte SelectedDifficulty(Cn115PartyDirectory.Snapshot party)
	{
		return party.Options.NativeByte5;
	}

	public void AttachRewards(Cn115ContentRewards rewards)
	{
		Awards = new Cn115SeonAwards(catalog, runs, storage, rewards);
	}

	public void Attach(Cn115QuestAdventure engine, Cn115ContentRewards? rewards = null)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Seon engine already attached");
		}
		adventure = engine;
		if (rewards != null)
		{
			AttachRewards(rewards);
		}
		engine.Seon.Add(this);
		engine.Fatigue = fatigue;
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private SeonRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		SeonRun seonRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (seonRun == null || !seonRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Missing owned seon run");
		}
		return seonRun;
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
		if (flag2 || !rules.Difficulties.Contains(SelectedDifficulty(party)))
		{
			throw new InvalidDataException("Unregistered seon selection/difficulty");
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
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && connection.QuestAdventure == null && !connection.QuestDungeonMenu && (!connection.SceneEntrySent || connection.TutorialReturnSent) && connection.QuestTownId == rules.Waiting.Town && connection.QuestTownArea == rules.Waiting.Index && characterRecord.TutorialCompleted && characterRecord.Level >= rules.MinimumLevel && characters.CompletedQuests(member.Account, member.Character).Contains((ushort)rules.RequiredQuest) && (!initial || inventory.Fame(characterRecord) >= rules.Admission.MinimumFame(rules.Dungeon, SelectedDifficulty(party))))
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
								foreach (PvfHigherDungeonAdmission.Ticket item in from t in rules.Admission.Tickets(rules.TicketContent, SelectedDifficulty(party))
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
								throw new InvalidDataException("Seon requires a current ticket and the full PVF fatigue cost");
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
				throw new InvalidDataException("Seon member is not eligible in the waiting area");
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
				throw new InvalidDataException("Seon start is unavailable");
			}
			DateTimeOffset now = Clock.GetUtcNow();
			SpecialDungeonOwner owner = Owner(c);
			string runId = party.RunId;
			if (runId != null)
			{
				SeonRun seonRun = OwnedRun(c, runId);
				if (seonRun.State == SeonRun.RunState.Suspended)
				{
					Admission(party, now, initial: false);
					string text = $"resume:{seonRun.Attempt}";
					if ((object)runs.Execute(owner, runId, text, Encoding.UTF8.GetBytes(text), now, (SeonRun next) =>
					{
						if (!next.Resume(owner.Character, now))
						{
							throw new InvalidDataException("Seon retry is unavailable");
						}
						return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						throw new InvalidDataException("Seon retry changed");
					}
				}
				else if ((uint)seonRun.State > 1u)
				{
					throw new InvalidDataException("Seon already ended");
				}
			}
			else
			{
				Admission(party, now, initial: true);
				SeonRun seonRun2 = new SeonRun(catalog, scene(SelectedDifficulty(party), Random.Shared), owner.Character, party.Members.Select((Cn115PartyDirectory.Member m) => new SeonRun.Member(m.Account, m.Character, m.Connection.ConnectionId, m.Seat)).ToArray(), now, Random.Shared)
				{
					Recruitment = new SeonRun.RecruitmentState(party.Server, party.Channel, party.Options)
				};
				string text2 = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)runs.Create(owner, seonRun2, text2, Encoding.UTF8.GetBytes(text2), new byte[1] { 1 }) == null)
				{
					throw new InvalidDataException("Seon recruitment conflicted");
				}
				party = parties.BindRun(c, seonRun2.Id.ToString("N"));
			}
			await Send(c, 1, StartCommand, new byte[1] { 1 }, ct);
			await AdvanceAsync(party, ct);
			StartTimer();
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "SEON", $"C{StartCommand} rejected: {ex.Message}", c.ConnectionId);
			await Send(c, 1, StartCommand, StartFailure(), ct);
		}
	}

	private static async Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 1 : 0) != 0) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		await c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 seon {category}/{opcode}", ct);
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
			SeonRun seonRun = OwnedRun(c, runId);
			if (seonRun.State == SeonRun.RunState.Result && !resultViews.Contains((runId, c.ConnectionId)) && !seonRun.HasAcknowledged(character))
			{
				return;
			}
			bool flag;
			switch (seonRun.State)
			{
			case SeonRun.RunState.Countdown:
			case SeonRun.RunState.Suspended:
			case SeonRun.RunState.Result:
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
			if ((object)runs.Execute(new SpecialDungeonOwner(valueOrDefault, character), runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (SeonRun next) =>
			{
				if (!next.LeaveCamp(character, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Seon departure changed");
				}
				return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
				log.Write(ProtocolLogLevel.Warn, "SEON", "Departure retained: " + ex.Message, c.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyDepartureRecoveryR77.IsDisconnectedRecipient(ex2, c, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "SEON", "Departure retained: " + ex2.Message, c.ConnectionId);
			}
		}
	}

	private SeonRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		SeonBattle seonBattle = state.Seon ?? throw new InvalidDataException("Missing seon scene");
		SeonRun seonRun = OwnedRun(c, seonBattle.RunId);
		if (seonRun.State != SeonRun.RunState.Fighting || seonRun.Deadline <= Clock.GetUtcNow() || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || seonRun.Attempt != seonBattle.Attempt || SeonBattle.Cell(state.CurrentRoom) != seonRun.Position || !seonBattle.Members.Any((SeonBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("Seon life belongs to another scene");
		}
		return seonRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		SeonRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Seon death is not owned");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.Seon.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (SeonRun next) =>
		{
			if (!next.Die(owner.Character, run.Attempt, death.Generation, Clock.GetUtcNow(), death.X, death.Y))
			{
				throw new InvalidDataException("Seon death generation changed");
			}
			return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Seon death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		SeonRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Seon revive is not owned");
		}
		return runs.PrepareBattleUse(owner, state.Seon.RunId, Clock.GetUtcNow(), (SeonRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, run.Attempt, death.Generation, Clock.GetUtcNow()));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		SeonRun run = OwnedScene(c, state);
		foreach (SeonBattle.Participant item in state.Seon.Members.Where((SeonBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await PublishLife(run, item, force: false, ct);
		}
	}

	private async Task PublishLife(SeonRun run, SeonBattle.Participant recipient, bool force, CancellationToken ct)
	{
		if (!recipient.State.Loaded || !run.Owns(recipient.Account, recipient.Character, recipient.Connection.ConnectionId))
		{
			return;
		}
		foreach (SeonRun.Member item in run.Members.Where((SeonRun.Member m) => !m.Expired && m.LifeGeneration > 0))
		{
			DungeonCharacterLife life = new DungeonCharacterLife(item.Character, item.LifeGeneration, item.Dead && run.State != SeonRun.RunState.Result, item.X, item.Y);
			(string, long Attempt, long ConnectionId, long Character) key = (run.Id.ToString("N"), Attempt: run.Attempt, ConnectionId: recipient.Connection.ConnectionId, Character: item.Character);
			if (force || !(lifeViews.GetValueOrDefault(key) == life))
			{
				try
				{
					await Send(recipient.Connection, 0, 32, CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y), ct);
					lifeViews[key] = life;
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "SEON", "Committed life retained: " + ex.Message, recipient.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyLifeProjectionR70.IsDisconnectedRecipient(ex2, recipient.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "SEON", "Committed life retained: " + ex2.Message, recipient.Connection.ConnectionId);
				}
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
			throw new InvalidOperationException("Seon recovery requires its runtime composition");
		}
		SeonRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (SeonRun seonRun in array)
		{
			SeonRun.RecruitmentState recruitmentState = seonRun.Recruitment ?? throw new InvalidDataException("Missing seon recruitment");
			SeonRun.Member member = seonRun.Members.First();
			parties.RestoreDormantRun(seonRun.Id.ToString("N"), new Cn115PartyDirectory.SavedMember(member.Account, member.Character, member.Seat), recruitmentState.Server, recruitmentState.Channel, seonRun.Leader, recruitmentState.Options, (from m in seonRun.Members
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
		SeonRun run = runs.Find(owner, id, now);
		if (run == null)
		{
			return;
		}
		if (!run.Closed)
		{
			SeonRun seonRun = SeonRun.Restore(catalog, run.Capture(), now, disconnect: false);
			bool flag = seonRun.Tick(now);
			bool starting = seonRun.State == SeonRun.RunState.Countdown && seonRun.Start(seonRun.Leader, now);
			if (flag | starting)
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
						log.Write(ProtocolLogLevel.Warn, "SEON", "Unpaid admission cancelled: " + ex.Message, 0L);
					}
				}
				long revision = counters.Find(owner.Account, owner.Character, id).Revision;
				string text = $"advance:{revision}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (SeonRun next) =>
				{
					next.Tick(now);
					if (rejected)
					{
						if (!next.Abandon(next.Leader))
						{
							throw new InvalidDataException("Seon cancellation changed");
						}
					}
					else if (starting && !next.Start(next.Leader, now))
					{
						throw new InvalidDataException("Seon transition changed");
					}
					return new SeonRunStore.Transition(new byte[1] { 1 }, payment);
				}) == null)
				{
					return;
				}
				run = runs.Find(owner, id, now);
			}
		}
		Cn115PartyDirectory.Snapshot snapshot = party;
		party = parties.PruneRun(id, run.Leader, (from member3 in run.Members
			where !member3.Expired
			select member3.Character).ToHashSet());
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
			foreach (Cn115PartyDirectory.Member m in party.Members.Where((Cn115PartyDirectory.Member member3) =>
			{
				GameConnectionState connection2 = member3.Connection;
				return connection2 != null && run.Owns(member3.Account, member3.Character, connection2.ConnectionId);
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
						log.Write(ProtocolLogLevel.Warn, "SEON", "Committed admission snapshot retained: " + ex2.Message, m.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex3) when (Cn110PartyDepartureRecoveryR77.IsDisconnectedRecipient(ex3, m.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "SEON", "Committed admission snapshot retained: " + ex3.Message, m.Connection.ConnectionId);
					}
				}
			}
		}
		if (battles.TryGetValue(id, out SeonBattle battle))
		{
			battle.Roster.RemoveAll((SeonBattle.Participant participant) => !run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId));
		}
		SeonRun.RunState state = run.State;
		if (((state == SeonRun.RunState.Fighting || (uint)(state - 3) <= 1u) ? 1 : 0) != 0)
		{
			Cn115PartyDirectory.Member[] array = party.Members.Where((Cn115PartyDirectory.Member member3) =>
			{
				GameConnectionState connection2 = member3.Connection;
				return connection2 != null && run.Owns(member3.Account, member3.Character, connection2.ConnectionId) && !run.HasAcknowledged(member3.Character);
			}).ToArray();
			if (array.Length != 0)
			{
				if (battle == null || battle.Attempt != run.Attempt)
				{
					battle = adventure.PrepareSeon(party with
					{
						Members = array
					}, run.Profile.Profile, run, this);
					battles[id] = battle;
					returned.RemoveWhere(((string Run, long Connection, long Character) k) => k.Run == id);
				}
				Cn115PartyDirectory.Member[] array2 = array;
				foreach (Cn115PartyDirectory.Member member in array2)
				{
					Cn115QuestAdventure.RebindSeon(battle, member, run);
				}
				Cn115QuestAdventure.RefreshSeon(battle, run);
				foreach (SeonBattle.Participant p in battle.Members.Where((SeonBattle.Participant participant) => !run.HasAcknowledged(participant.Character)))
				{
					try
					{
						if (!p.EntrySent)
						{
							await adventure.EnterSeonAsync(p, ct);
						}
						else if (!p.RoomSent)
						{
							await adventure.SendSeonRoomAsync(p, full: true, ct);
						}
						if (p.State.Loaded)
						{
							await PublishLife(run, p, force: false, ct);
						}
					}
					catch (IOException ex4)
					{
						log.Write(ProtocolLogLevel.Warn, "SEON", "Committed entry retained: " + ex4.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex5) when (Cn110PartyEntryProjectionR71.IsDisconnectedRecipient(ex5, p.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "SEON", "Committed entry retained: " + ex5.Message, p.Connection.ConnectionId);
					}
				}
			}
		}
		if (run.State == SeonRun.RunState.Succeeded && run.ResultReady(now) && Awards.Complete(owner, id, now, Random.Shared))
		{
			run = runs.Find(owner, id, now);
		}
		await RetryBuffs(run, ct);
		bool stateDelivered = await PublishState(run, ct);
		await PublishQuests(run, ct);
		if (run.State == SeonRun.RunState.Result)
		{
			foreach (Cn115PartyDirectory.Member m2 in party.Members.Where((Cn115PartyDirectory.Member member3) =>
			{
				GameConnectionState connection2 = member3.Connection;
				return connection2 != null && run.Owns(member3.Account, member3.Character, connection2.ConnectionId);
			}))
			{
				GameConnectionState c = m2.Connection;
				(string id, long ConnectionId) key = (id: id, ConnectionId: c.ConnectionId);
				if (run.HasAcknowledged(m2.Character) || resultViews.Contains(key))
				{
					continue;
				}
				QuestAdventureState state2 = c.QuestAdventure;
				if (state2 == null)
				{
					continue;
				}
				SeonBattle seon = state2.Seon;
				if (seon == null || !state2.Loaded || seon.RunId != id || seon.Attempt != run.Attempt)
				{
					continue;
				}
				try
				{
					foreach (SeonRun.Member item in run.Members.Where((SeonRun.Member member3) => !member3.Expired && member3.Dead))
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
					QuestAdventureState questAdventureState = state2;
					Cn110AdvancedResult cn110AdvancedResult = questAdventureState.AdvancedResult ?? (questAdventureState.AdvancedResult = new Cn110AdvancedResult());
					QuestAdventureProfile profile = run.Profile.Profile;
					if (await adventure.PresentPartyMovieResult(c, state2, m2.Account, m2.Character, cn110AdvancedResult.Delivery, Clock, 0, movieFinished: true, () => inventory.SendBagsAsync(c, characters.Find(m2.Account, m2.Character), ct), () => Awards.View(run, Convert.FromHexString(profile.RewardsHex)), ct))
					{
						state2.Settled = true;
						await adventure.NotifyCn110ContentCompletionAsync(c, m2.Account, m2.Character, state2, "seon", ct);
						resultViews.Add(key);
					}
				}
				catch (IOException ex6)
				{
					log.Write(ProtocolLogLevel.Warn, "SEON", "Committed cards retained: " + ex6.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex7) when (Cn110PartyResultIsolationR63.IsDisconnectedRecipient(ex7, c, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "SEON", "Committed cards retained: " + ex7.Message, c.ConnectionId);
				}
			}
		}
		SeonRun.RunState state3 = run.State;
		if ((uint)(state3 - 4) <= 1u)
		{
			Cn115PartyDirectory.Member[] members = party.Members;
			foreach (Cn115PartyDirectory.Member member2 in members)
			{
				GameConnectionState connection = member2.Connection;
				if (connection == null || connection.QuestAdventure != null || !run.HasAcknowledged(member2.Character) || !run.Owns(member2.Account, member2.Character, connection.ConnectionId))
				{
					continue;
				}
				(string id, long ConnectionId, long Character) departure = (id: id, ConnectionId: connection.ConnectionId, Character: member2.Character);
				if (returned.Contains(departure))
				{
					continue;
				}
				try
				{
					if (await adventure.RestoreMovieWaitingRoom(member2, rules.Recruiting.Town, rules.Waiting, ct))
					{
						returned.Add(departure);
					}
				}
				catch (IOException ex8)
				{
					stateDelivered = false;
					log.Write(ProtocolLogLevel.Warn, "SEON", "Waiting room return retained: " + ex8.Message, connection.ConnectionId);
				}
				catch (OperationCanceledException ex9) when (Cn110PartyResultIsolationR63.IsDisconnectedRecipient(ex9, connection, ct))
				{
					stateDelivered = false;
					log.Write(ProtocolLogLevel.Warn, "SEON", "Waiting room return retained: " + ex9.Message, connection.ConnectionId);
				}
			}
		}
		if (run.State == SeonRun.RunState.Result && battle != null)
		{
			foreach (SeonBattle.Participant p in battle.Members.Where((SeonBattle.Participant participant) => run.HasAcknowledged(participant.Character) && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				if (p.Connection.QuestAdventure == p.State && !returned.Contains((id, p.Connection.ConnectionId, p.Character)))
				{
					try
					{
						await adventure.ReturnSeonAsync(p, acknowledge: false, ct);
						returned.Add((id, p.Connection.ConnectionId, p.Character));
					}
					catch (IOException ex10)
					{
						log.Write(ProtocolLogLevel.Warn, "SEON", "Acknowledged return retained: " + ex10.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex11) when (Cn110PartyResultIsolationR63.IsDisconnectedRecipient(ex11, p.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "SEON", "Acknowledged return retained: " + ex11.Message, p.Connection.ConnectionId);
					}
				}
			}
		}
		state = run.State;
		if (state != SeonRun.RunState.Suspended && (uint)(state - 5) > 1u)
		{
			return;
		}
		bool pending = !stateDelivered;
		if (battle != null)
		{
			foreach (SeonBattle.Participant p in battle.Members.Where((SeonBattle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				if (p.Connection.QuestAdventure == p.State && !returned.Contains((id, p.Connection.ConnectionId, p.Character)))
				{
					try
					{
						await adventure.ReturnSeonAsync(p, acknowledge: false, ct);
						returned.Add((id, p.Connection.ConnectionId, p.Character));
					}
					catch (IOException ex12)
					{
						pending = true;
						log.Write(ProtocolLogLevel.Warn, "SEON", "Committed return retained: " + ex12.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex13) when (Cn110PartyResultIsolationR63.IsDisconnectedRecipient(ex13, p.Connection, ct))
					{
						pending = true;
						log.Write(ProtocolLogLevel.Warn, "SEON", "Committed return retained: " + ex13.Message, p.Connection.ConnectionId);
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
		lifeViews.Keys.Where(((string Run, long Attempt, long Connection, long Character) k) => k.Run == id).ToList().ForEach(((string Run, long Attempt, long Connection, long Character) k) =>
		{
			lifeViews.Remove(k);
		});
		resultViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		returned.RemoveWhere(((string Run, long Connection, long Character) k) => k.Run == id);
		admissionViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		pendingLoot.Keys.Where(((string Run, PvfSeonDungeon.Cell Cell, int Slot) k) => k.Run == id).ToList().ForEach(((string Run, PvfSeonDungeon.Cell Cell, int Slot) k) =>
		{
			pendingLoot.Remove(k);
		});
		dirtyRosters.Remove(id);
		buffReplies.RemoveWhere(((string Run, string Receipt) k) => k.Run == id);
		pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		(string, string)[] array3 = pendingBuffs.Keys.Where(((string Run, string Receipt) k) => k.Run == id).ToArray();
		foreach ((string, string) key2 in array3)
		{
			pendingBuffs.Remove(key2);
		}
		if (PublishParty == null)
		{
			return;
		}
		GameConnectionState gameConnectionState = party.Members.FirstOrDefault((Cn115PartyDirectory.Member member3) => member3.Connection != null)?.Connection;
		if (gameConnectionState != null)
		{
			Cn115PartyDirectory.Snapshot snapshot2 = parties.Find(gameConnectionState);
			if ((object)snapshot2 != null)
			{
				await PublishParty(snapshot2, ct);
			}
		}
	}

	private async Task<bool> PublishState(SeonRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		Cn115PartyDirectory.Snapshot snapshot = parties.FindRun(id);
		if ((object)snapshot == null)
		{
			return true;
		}
		bool delivered = true;
		byte[] body = Cn115SeonState.Build(run, catalog, Clock.GetUtcNow());
		Cn115PartyDirectory.Member[] members = snapshot.Members;
		Cn115PartyDirectory.Member[] array = members;
		foreach (Cn115PartyDirectory.Member member in array)
		{
			GameConnectionState c = member.Connection;
			if (c == null || !run.Owns(member.Account, member.Character, c.ConnectionId) || run.HasAcknowledged(member.Character))
			{
				continue;
			}
			if ((uint)(run.State - 3) <= 1u)
			{
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure == null)
				{
					continue;
				}
				SeonBattle seon = questAdventure.Seon;
				if (seon == null || !questAdventure.Loaded || seon.RunId != id || seon.Attempt != run.Attempt)
				{
					continue;
				}
			}
			(string id, long ConnectionId) key = (id: id, ConnectionId: c.ConnectionId);
			if (!projected.TryGetValue(key, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				try
				{
					await Send(c, 0, StateNotification, body, ct);
					projected[key] = body;
				}
				catch (IOException ex)
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "SEON", "State retained: " + ex.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartySettlementProjectionR74.IsDisconnectedRecipient(ex2, c, ct))
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "SEON", "State retained: " + ex2.Message, c.ConnectionId);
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
			SeonRun seonRun = runs.Find(actor, item.RunId, now);
			if (seonRun == null || seonRun.Closed)
			{
				await AdvanceAsync(item, ct);
				continue;
			}
			foreach (SeonRun.Member m in seonRun.Members.Where((SeonRun.Member member2) => !member2.Expired && !member2.DisconnectedAt.HasValue))
			{
				GameConnectionState gameConnectionState = item.Members.SingleOrDefault((Cn115PartyDirectory.Member p) => p.Character == m.Character)?.Connection;
				if (gameConnectionState == null || gameConnectionState.ConnectionId != m.Connection || gameConnectionState.Disconnected.IsCancellationRequested || gameConnectionState.Session.State != SessionState.CharacterSelected || gameConnectionState.Session.AccountId != m.Account || gameConnectionState.Session.SelectedCharacterId != m.Character)
				{
					string text = $"disconnect:{process}:{m.Character}:{m.Connection}";
					if ((object)runs.Execute(actor, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (SeonRun next) =>
					{
						if (!next.Disconnect(m.Account, m.Character, m.Connection, now))
						{
							throw new InvalidDataException("Seon disconnect changed");
						}
						return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						throw new InvalidDataException("Seon disconnect was not saved");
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
		if (activeSpecialDungeon?.Content != runs.Content)
		{
			return;
		}
		SeonRun seonRun2 = runs.Find(actor2, activeSpecialDungeon.RunId, now);
		if (seonRun2.Closed)
		{
			return;
		}
		SeonRun.RecruitmentState recruitment = seonRun2.Recruitment;
		if ((object)recruitment == null || recruitment.Server != connection.Cn115ServerNo || recruitment.Channel != connection.Cn115ChannelNo || (connection.QuestTownId != rules.Recruiting.Town && connection.QuestTownId != rules.Waiting.Town))
		{
			return;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(connection);
		if (seonRun2.Owns(account, character, connection.ConnectionId) && snapshot?.RunId == activeSpecialDungeon.RunId)
		{
			await AdvanceAsync(snapshot, ct);
			return;
		}
		if ((object)snapshot != null && snapshot.RunId != activeSpecialDungeon.RunId)
		{
			throw new InvalidDataException("Seon recovery conflicts with recruitment");
		}
		SeonRun.Member member = seonRun2.Members.Single((SeonRun.Member member2) => member2.Account == account && member2.Character == character);
		if (!member.Expired && member.DisconnectedAt.HasValue)
		{
			Cn115PartyDirectory.Snapshot restored = parties.RestoreRun(connection, activeSpecialDungeon.RunId, recruitment.Server, recruitment.Channel, seonRun2.Leader, recruitment.Options, (from member2 in seonRun2.Members
				where !member2.Expired
				select new Cn115PartyDirectory.SavedMember(member2.Account, member2.Character, member2.Seat)).ToArray());
			string text2 = $"reconnect:{process}:{character}:{connection.ConnectionId}:{member.DisconnectedAt.Value.UtcTicks}";
			if ((object)runs.Execute(actor2, activeSpecialDungeon.RunId, text2, Encoding.UTF8.GetBytes(text2), now, (SeonRun next) =>
			{
				if (!next.Reconnect(account, character, connection.ConnectionId, now))
				{
					throw new InvalidDataException("Seon reconnect expired");
				}
				return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Seon reconnect was not saved");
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
		_ = 3;
		try
		{
			while (await timer.WaitForNextTickAsync(stopping.Token))
			{
				await OperationGate.WaitAsync(stopping.Token);
				try
				{
					await RetryDepartures(stopping.Token);
					foreach (Cn115PartyDirectory.Snapshot party in parties.PaidRuns().Where(Matches))
					{
						try
						{
							await AdvanceAsync(party, stopping.Token);
						}
						catch (Exception ex) when (!(ex is OperationCanceledException))
						{
							log.Write(ProtocolLogLevel.Warn, "SEON", "Timer " + party.RunId + ": " + ex.Message, 0L);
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
		lifeViews.Clear();
		buffReplies.Clear();
		pendingBuffs.Clear();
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
		if (drops.Dungeon != rules.Dungeon)
		{
			throw new InvalidDataException("Different Seon drop dungeon");
		}
		groundRewards = new Cn115SpecialGroundRewards(drops, rewards, isRecipe, recipe);
	}

	private byte[][] RollGroundCores(QuestAdventureProfile profile, byte[] record, CharacterRecord recipient)
	{
		if (RollGround != null)
		{
			return RollGround(profile, record);
		}
		if (groundRewards == null)
		{
			throw new InvalidDataException("Seon dedicated ground rewards are not attached");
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

	private SeonRun.GroundDrop[] RollLoot(SeonRun run, SeonBattle battle, PvfSeonDungeon.Cell cell, int slot, byte[] record)
	{
		if (battle.Profile.DisableDrop)
		{
			return Array.Empty<SeonRun.GroundDrop>();
		}
		(string, PvfSeonDungeon.Cell, int) key = (battle.RunId, cell, slot);
		if (pendingLoot.TryGetValue(key, out SeonRun.GroundDrop[] value))
		{
			return value;
		}
		List<SeonRun.GroundDrop> list = new List<SeonRun.GroundDrop>();
		uint num = Math.Max(1u, Math.Max(checked(run.GroundDrops.Select((SeonRun.GroundDrop d) => d.Key).DefaultIfEmpty(0u).Max() + 1), battle.Members.Max((SeonBattle.Participant m) => m.Connection.NextOrdinaryDrop)));
		foreach (SeonBattle.Participant item in battle.Members.Where((SeonBattle.Participant p) => p.State.Loaded && p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			CharacterRecord recipient = characters.Find(item.Account, item.Character) ?? throw new InvalidDataException("Missing advanced dungeon drop recipient");
			byte[][] array = RollGroundCores(battle.Profile, record, recipient);
			foreach (byte[] core in array)
			{
				if (num == uint.MaxValue)
				{
					throw new InvalidDataException("Seon ground object keys exhausted");
				}
				list.Add(new SeonRun.GroundDrop(item.Character, num++, cell, slot, core));
			}
		}
		foreach (SeonBattle.Participant member in battle.Members)
		{
			member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, num);
		}
		return pendingLoot[key] = list.ToArray();
	}

	private Task SendLootDeath(SeonRun run, SeonBattle.Participant p, ushort actor, CancellationToken ct)
	{
		byte[][] records = p.State.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return Task.CompletedTask;
		}
		PvfSeonDungeon.Cell cell = SeonBattle.Cell(p.State.CurrentRoom);
		DungeonDropCn115.Drop[] drops = (from d in run.GroundDrops
			where d.Character == p.Character && d.Cell == cell && d.MonsterSlot == slot && !d.PickedSlot.HasValue
			select checked(new DungeonDropCn115.Drop(d.Key, d.Core, 0u, (ushort)p.Character, (ushort)p.Character))).ToArray();
		QuestAdventureState state = p.State;
		return (state.AdvancedResult ?? (state.AdvancedResult = new Cn110AdvancedResult())).ShowDeath(adventure, p.Connection, actor, drops, records[slot][13] == 3, ct);
	}

	private async Task PickLoot(GameConnectionState c, SeonRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		uint? key = DungeonDropCn115.PickupKey(body);
		SeonRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((SeonRun.GroundDrop d) => d.Key == key && d.Character == owner.Character && d.Cell == run.Position);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing seon loot owner");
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
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, state.Seon.RunId, c.ConnectionId, state.Seon.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
		if ((object)specialDungeonCommitResult == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		await adventure.SendTotalWarPickup(c, specialDungeonCommitResult.Response, ct);
		await inventory.AfterGroundPickupAsync(c, player, groundPickup, ct);
		await inventory.RefreshPickup(c, player, specialDungeonCommitResult.Replayed ? null : groundPickup, ct);
		pendingQuests.Add((run.Id.ToString("N"), c.ConnectionId));
		await PublishQuests(run, ct);
	}

	private async Task RetryBuffs(SeonRun run, CancellationToken ct)
	{
		KeyValuePair<(string Run, string Receipt), PendingBuff>[] array = pendingBuffs.Where((KeyValuePair<(string Run, string Receipt), PendingBuff> p) => p.Key.Run == run.Id.ToString("N")).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			(string Run, string Receipt) key;
			PendingBuff pendingBuff2;
			(key, pendingBuff2) = array[num];
			GameConnectionState c = pendingBuff2.Connection;
			if (run.State == SeonRun.RunState.Fighting && run.Attempt == pendingBuff2.Attempt && !(pendingBuff2.Deadline <= Clock.GetUtcNow()))
			{
				long? accountId = c.Session.AccountId;
				if (accountId.HasValue)
				{
					long valueOrDefault = accountId.GetValueOrDefault();
					accountId = c.Session.SelectedCharacterId;
					if (accountId.HasValue)
					{
						long valueOrDefault2 = accountId.GetValueOrDefault();
						if (run.Owns(valueOrDefault, valueOrDefault2, c.ConnectionId))
						{
							QuestAdventureState questAdventure = c.QuestAdventure;
							if (questAdventure == null)
							{
								continue;
							}
							SeonBattle seon = questAdventure.Seon;
							if (seon != null && questAdventure.Loaded && !(seon.RunId != key.Run) && seon.Attempt == run.Attempt)
							{
								try
								{
									await Send(c, 1, 2133, pendingBuff2.Response, ct);
									pendingBuffs.Remove(key);
									buffReplies.Add(key);
								}
								catch (IOException ex)
								{
									log.Write(ProtocolLogLevel.Warn, "SEON", "Committed buff reply retained: " + ex.Message, c.ConnectionId);
								}
								catch (OperationCanceledException ex2) when (Cn110PendingActionRecoveryR80.IsDisconnectedRecipient(ex2, c, ct))
								{
									log.Write(ProtocolLogLevel.Warn, "SEON", "Committed buff reply retained: " + ex2.Message, c.ConnectionId);
								}
							}
							continue;
						}
					}
				}
			}
			pendingBuffs.Remove(key);
			buffReplies.Add(key);
		}
	}

	private async Task SpecialRequest(GameConnectionState c, SeonRun run, ReadOnlyMemory<byte> frame, byte[] plain, ushort opcode, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		string id = run.Id.ToString("N");
		string text = $"mechanic:{opcode}:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		SpecialDungeonCommitResult specialDungeonCommitResult = counters.FindReceipt(owner.Account, owner.Character, id, text, plain);
		if ((object)specialDungeonCommitResult != null)
		{
			if (opcode == 2133)
			{
				await RetryBuffs(run, ct);
			}
			else
			{
				await Send(c, 1, opcode, specialDungeonCommitResult.Response, ct);
			}
			return;
		}
		if (opcode == 2131 && catalog.WhiteCloud != null && plain.Length == 96)
		{
			WhiteCloudCn115.DeathReport report = WhiteCloudCn115.ReadDeaths(plain.AsSpan(0, 81));
			if ((object)report != null)
			{
				(uint, uint)[] deaths = report.Deaths;
				if (deaths != null && deaths.Length != 0)
				{
					if ((object)runs.Execute(owner, id, text, plain, Clock.GetUtcNow(), (SeonRun next) =>
					{
						if (!next.ReportNormalDeaths(owner.Character, run.Attempt, report.Deaths, Clock.GetUtcNow()))
						{
							throw new InvalidDataException("White Cloud death report is not owned by the current host/room");
						}
						return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						return;
					}
					await Send(c, 1, opcode, new byte[1] { 1 }, ct);
					goto IL_0568;
				}
			}
		}
		if (opcode != 2133 || catalog.Solidaris == null || plain.Length != 8)
		{
			return;
		}
		int type = plain[0];
		byte[] response = SolidarisCn115.BuffResult(type);
		if ((object)runs.Execute(owner, id, text, plain, Clock.GetUtcNow(), (SeonRun next) =>
		{
			if (!next.UseBuff(owner.Character, run.Attempt, type, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Solidaris buff is locked or cooling down");
			}
			return new SeonRunStore.Transition(response, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		run = OwnedRun(c, id);
		if (!buffReplies.Contains((id, text)))
		{
			pendingBuffs[(id, text)] = new PendingBuff(c, run.Attempt, run.Solidaris.Buffs.Single((SolidarisRoute.Buff b) => b.Type == type).AvailableAt.Value, response);
		}
		await RetryBuffs(run, ct);
		goto IL_0568;
		IL_0568:
		await PublishState(OwnedRun(c, id), ct);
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
						SeonRun run = OwnedRun(c, runId);
						if (!run.Closed)
						{
							string text = $"abandon:{run.Attempt}";
							if ((object)runs.Execute(Owner(c), runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (SeonRun next) =>
							{
								if (!next.Abandon(run.Leader))
								{
									throw new InvalidDataException("Seon is not waiting in camp");
								}
								return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
					log.Write(ProtocolLogLevel.Warn, "SEON", "C1736 rejected: " + ex.Message, c.ConnectionId);
				}
				return true;
			}
		}
		return true;
	}

	private async Task Retreat(GameConnectionState c, Cn115PartyDirectory.Snapshot party, SeonRun run, ushort opcode, CancellationToken ct)
	{
		if (c.Session.SelectedCharacterId != run.Leader || adventure == null)
		{
			return;
		}
		if (run.State == SeonRun.RunState.Fighting)
		{
			SeonBattle seonBattle = c.QuestAdventure?.Seon;
			if (seonBattle == null || seonBattle.RunId != party.RunId || seonBattle.Attempt != run.Attempt)
			{
				return;
			}
			string text = $"retreat:{run.Attempt}";
			if ((object)runs.Execute(Owner(c), seonBattle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (SeonRun next) =>
			{
				if (!next.Retreat(run.Leader, run.Attempt, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Seon retreat changed");
				}
				return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
		}
		else if (run.State != SeonRun.RunState.Suspended)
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

	private async Task PublishQuests(SeonRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		if (adventure == null)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot party = parties.FindRun(id);
		if ((object)party == null)
		{
			return;
		}
		pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id && !party.Members.Any((Cn115PartyDirectory.Member m) =>
		{
			GameConnectionState connection = m.Connection;
			return connection != null && connection.ConnectionId == k.Connection && run.Owns(m.Account, m.Character, connection.ConnectionId);
		}));
		Cn115PartyDirectory.Member[] members = party.Members;
		Cn115PartyDirectory.Member[] array = members;
		foreach (Cn115PartyDirectory.Member member in array)
		{
			GameConnectionState c = member.Connection;
			if (c != null && pendingQuests.Contains((id, c.ConnectionId)) && run.Owns(member.Account, member.Character, c.ConnectionId))
			{
				try
				{
					await adventure.PublishSeonQuests(c, ct);
					pendingQuests.Remove((id, c.ConnectionId));
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "SEON", "Quest projection retained: " + ex.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyQuestProjectionR68.IsDisconnectedRecipient(ex2, c, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "SEON", "Quest projection retained: " + ex2.Message, c.ConnectionId);
				}
			}
		}
	}
}
