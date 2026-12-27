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

public sealed partial class Cn115BlackPurgatoryPreparation(Cn115PartyDirectory parties, BlackPurgatoryRunStore runs, SqliteSpecialDungeonStore counters, PvfBlackPurgatoryCatalog catalog, Func<int, int, PvfLegacyRaidScene> template, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115Inventory inventory, Cn115Fatigue fatigue, Func<DateTimeOffset, BlackPurgatoryRunStore.Period> period, IProtocolLog log) : IAsyncDisposable
{
	private sealed record PendingAction(GameConnectionState Connection, long Character, long Attempt, int Room, int Rescues, ushort Opcode, int Used, byte[] Response);

	private sealed class Departure(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member member, BlackPurgatoryBattle.Participant? battle)
	{
		public Cn115PartyDirectory.Snapshot Party = party;

		public Cn115PartyDirectory.Member Member = member;

		public BlackPurgatoryBattle.Participant? Battle = battle;

		public int Step;
	}

	private readonly Dictionary<(string Run, string Receipt), PendingAction> pendingActions = new Dictionary<(string, string), PendingAction>();

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, BlackPurgatoryBattle> battles = new Dictionary<string, BlackPurgatoryBattle>();

	private Cn115QuestAdventure? adventure;

	private readonly Dictionary<(long Connection, long Character), Departure> departures = new Dictionary<(long, long), Departure>();

	private readonly Dictionary<(string Run, long Attempt, long Connection, long Character), DungeonCharacterLife> lifeViews = new Dictionary<(string, long, long, long), DungeonCharacterLife>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timerLoop;

	private bool recovered;

	private readonly Dictionary<(string Run, long Connection), byte[]> projected = new Dictionary<(string, long), byte[]>();

	private readonly HashSet<(string Run, long Connection)> resultViews = new HashSet<(string, long)>();

	private readonly HashSet<(string Run, long Connection)> admissionViews = new HashSet<(string, long)>();

	private readonly HashSet<(string Run, long Connection, long Character)> returned = new HashSet<(string, long, long)>();

	private readonly Dictionary<(long Connection, long Character), byte[]> entranceViews = new Dictionary<(long, long), byte[]>();

	private readonly Dictionary<(string Run, int Room, int Slot), BlackPurgatoryRun.GroundDrop[]> pendingLoot = new Dictionary<(string, int, int), BlackPurgatoryRun.GroundDrop[]>();

	private readonly Dictionary<uint, Cn115SpecialGroundRewards> groundRewards = new Dictionary<uint, Cn115SpecialGroundRewards>();

	private readonly HashSet<(string Run, long Connection)> pendingQuests = new HashSet<(string, long)>();

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; set; }

	public Func<SpecialDungeonOwner, int, bool>? RewardCondition { get; set; }

	public ushort StartFailureCode { get; set; }

	public uint NativeStateValue { get; set; }

	public Cn115BlackPurgatoryChannel? Channel { get; set; }

	public Cn115BlackPurgatoryAwards? Awards { get; private set; }

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; set; }

	public Random GroundRandom { get; set; } = Random.Shared;

	public async Task<bool> HandleActionAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if ((uint)(opcode - 1853) > 1u || !Owns(c))
		{
			return false;
		}
		if (frame.Length == 13)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure != null)
				{
					BlackPurgatoryBattle battle = questAdventure.BlackPurgatory;
					if (battle != null && questAdventure.Loaded)
					{
						try
						{
							BlackPurgatoryRun run = OwnedScene(c, questAdventure);
							SpecialDungeonOwner owner = Owner(c);
							DateTimeOffset now = Clock.GetUtcNow();
							string text = $"action:{opcode}:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
							byte[] bytes = Encoding.UTF8.GetBytes(text);
							if ((object)counters.FindReceipt(owner.Account, owner.Character, battle.RunId, text, bytes) != null)
							{
								await RetryActions(run, ct);
								return true;
							}
							SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(owner, battle.RunId, text, bytes, now, (BlackPurgatoryRun next) =>
							{
								if (!((opcode == 1853) ? next.UseApc(owner.Character, c.ConnectionId, battle.Attempt, now) : next.ResetSkills(owner.Character, c.ConnectionId, battle.Attempt, now)))
								{
									throw new InvalidDataException("BlackPurgatory action allowance/cooldown changed");
								}
								BlackPurgatoryRun.Member member2 = next.Members.Single((BlackPurgatoryRun.Member m) => m.Character == owner.Character);
								return new BlackPurgatoryRunStore.Transition((opcode == 1853) ? BlackPurgatoryCn115.ApcUsed(checked((uint)next.Encounter.Apc.Rescue), member2.ApcUsed) : BlackPurgatoryCn115.SkillsReset(member2.ResetUsed), Array.Empty<SpecialDungeonEconomy>());
							});
							if ((object)specialDungeonCommitResult == null)
							{
								return true;
							}
							run = OwnedRun(c, battle.RunId);
							BlackPurgatoryRun.Member member = run.Members.Single((BlackPurgatoryRun.Member m) => m.Character == owner.Character);
							pendingActions[(battle.RunId, text)] = new PendingAction(c, owner.Character, run.Attempt, run.Encounter.Room, run.Encounter.RescuedMaps.Count, opcode, (opcode == 1853) ? member.ApcUsed : member.ResetUsed, specialDungeonCommitResult.Response);
							await RetryActions(run, ct);
							await PublishState(run, ct);
						}
						catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
						{
							log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
						}
						return true;
					}
				}
			}
		}
		return true;
	}

	private async Task RetryActions(BlackPurgatoryRun run, CancellationToken ct)
	{
		KeyValuePair<(string Run, string Receipt), PendingAction>[] array = pendingActions.Where((KeyValuePair<(string Run, string Receipt), PendingAction> p) => p.Key.Run == run.Id.ToString("N")).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			(string Run, string Receipt) key;
			PendingAction pending;
			(key, pending) = array[num];
			GameConnectionState c = pending.Connection;
			BlackPurgatoryRun.Member member = run.Members.Single((BlackPurgatoryRun.Member m) => m.Character == pending.Character);
			if (run.State != BlackPurgatoryRun.RunState.Fighting || run.Deadline <= Clock.GetUtcNow() || run.Attempt != pending.Attempt || run.Encounter.Room != pending.Room || member.Dead || c.Session.AccountId != member.Account || c.Session.SelectedCharacterId != member.Character || !run.Owns(member.Account, member.Character, c.ConnectionId) || ((pending.Opcode != 1853) ? (member.ResetUsed != pending.Used) : (run.Encounter.RescuedMaps.Count != pending.Rescues || member.ApcUsed != pending.Used)))
			{
				pendingActions.Remove(key);
				continue;
			}
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure == null)
			{
				continue;
			}
			BlackPurgatoryBattle blackPurgatory = questAdventure.BlackPurgatory;
			if (blackPurgatory != null && questAdventure.Loaded && !(blackPurgatory.RunId != key.Run) && blackPurgatory.Attempt == run.Attempt)
			{
				try
				{
					await Send(c, 1, pending.Opcode, pending.Response, ct);
					pendingActions.Remove(key);
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed action retained: " + ex.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PendingActionRecoveryR80.IsDisconnectedRecipient(ex2, c, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed action retained: " + ex2.Message, c.ConnectionId);
				}
			}
		}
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
						BlackPurgatoryRun run = OwnedRun(c, id);
						SpecialDungeonOwner owner = Owner(c);
						DateTimeOffset now = Clock.GetUtcNow();
						ushort num = opcode;
						if ((uint)(num - 15) <= 1u)
						{
							if (owner.Character != run.Leader || frame.Length != ((opcode == 15) ? 21 : 45))
							{
								return true;
							}
							byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
							if (opcode == 15)
							{
								uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(array);
								if (num2 != 0 && num2 != run.Mode.Dungeon)
								{
									return true;
								}
								goto IL_15b3;
							}
							Cn115DungeonEntry? cn115DungeonEntry = Cn115DungeonEntry.Parse(array);
							if (cn115DungeonEntry.HasValue)
							{
								Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
								if (valueOrDefault.Quest == 0 && valueOrDefault.Dungeon == run.Mode.Dungeon && valueOrDefault.Difficulty == run.Mode.Difficulty)
								{
									goto IL_15b3;
								}
							}
							return true;
						}
						if (opcode == 1646)
						{
							flag = frame.Length != 21 || Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false)[0] != 1;
							if (!flag)
							{
								flag = (uint)(run.State - 4) > 1u;
							}
							if (!flag)
							{
								QuestAdventureState questAdventure = c.QuestAdventure;
								if (questAdventure != null)
								{
									BlackPurgatoryBattle blackPurgatory = questAdventure.BlackPurgatory;
									if (blackPurgatory != null && questAdventure.Loaded && !(blackPurgatory.RunId != id) && blackPurgatory.Members.Any((BlackPurgatoryBattle.Participant p) => p.Connection == c && p.State == questAdventure && p.Delivery.ClearSentAt.HasValue) && blackPurgatory.Attempt == run.Attempt)
									{
										string text = $"movie:{run.Attempt}:{owner.Character}";
										runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (BlackPurgatoryRun next) =>
										{
											if (!next.FinishMovie(owner.Character, c.ConnectionId))
											{
												throw new InvalidDataException("BlackPurgatory movie owner changed");
											}
											return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
										});
										await AdvanceAsync(party, ct);
										return true;
									}
								}
							}
							return true;
						}
						num = opcode;
						bool flag2 = opcode == 42 && frame.Length == 13 && run.State == BlackPurgatoryRun.RunState.Result;
						if (flag2 || num == 46 || (uint)(num - 69) <= 3u || num == 1426)
						{
							flag = opcode == 72 && frame.Length == 29;
							if (flag)
							{
								flag = (uint)(run.State - 2) <= 1u;
							}
							if (flag)
							{
								byte[] array2 = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
								if (array2[0] == 1 && array2[1] == 2 && array2[2] <= 1)
								{
									await Retreat(c, party, run, opcode, ct);
								}
								return true;
							}
							if (run.State != BlackPurgatoryRun.RunState.Result || !resultViews.Contains((id, c.ConnectionId)))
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
								byte[] array3 = (flag2 ? Array.Empty<byte>() : Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false));
								if (!flag2 && (array3[0] != 1 || array3[1] != 2 || array3[2] > 1))
								{
									return true;
								}
								Cn115PartyDirectory.Member[] fanout = ((!flag2 && party.Leader == owner.Character) ? party.Members.Where((Cn115PartyDirectory.Member m) => m.Character != owner.Character && m.Connection != null && !m.Connection.Disconnected.IsCancellationRequested && m.Connection.Session.AccountId == m.Account && m.Connection.Session.SelectedCharacterId == m.Character && resultViews.Contains((id, m.Connection.ConnectionId)) && !run.Acknowledgements.Contains(m.Character)).ToArray() : Array.Empty<Cn115PartyDirectory.Member>());
								string text2 = $"ack:{owner.Character}";
								if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, (BlackPurgatoryRun next) =>
								{
									if (!next.Acknowledge(owner.Character, c.ConnectionId, now))
									{
										throw new InvalidDataException("BlackPurgatory result owner changed");
									}
									Cn115PartyDirectory.Member[] array5 = fanout;
									foreach (Cn115PartyDirectory.Member member2 in array5)
									{
										if (next.State == BlackPurgatoryRun.RunState.Result && !next.Acknowledgements.Contains(member2.Character))
										{
											next.Acknowledge(member2.Character, member2.Connection.ConnectionId, now);
										}
									}
									return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
								}) == null)
								{
									return true;
								}
								if (flag2)
								{
									BlackPurgatoryBattle blackPurgatoryBattle = c.QuestAdventure?.BlackPurgatory;
									if (blackPurgatoryBattle != null && adventure != null)
									{
										BlackPurgatoryBattle.Participant participant = blackPurgatoryBattle.Members.SingleOrDefault((BlackPurgatoryBattle.Participant m) => m.Connection == c && m.State == c.QuestAdventure);
										if ((object)participant != null)
										{
											try
											{
												participant.Delivery.ReturnAckSent = true;
												await adventure.ReturnBlackPurgatoryAsync(participant, acknowledge: true, ct);
												if (c.QuestAdventure == null)
												{
													returned.Add((id, c.ConnectionId, owner.Character));
												}
											}
											catch (IOException ex)
											{
												log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed return ACK retained: " + ex.Message, c.ConnectionId);
											}
											catch (OperationCanceledException ex2) when (Cn110CommittedReturnAckR82.IsDisconnectedRecipient(ex2, c, ct))
											{
												log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed return ACK retained: " + ex2.Message, c.ConnectionId);
											}
										}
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
							flag = (uint)(run.State - 4) <= 1u;
						}
						flag = !flag && run.State != BlackPurgatoryRun.RunState.Fighting;
						if (flag)
						{
							bool flag3 = opcode == 43;
							if (flag3)
							{
								flag3 = (uint)(run.State - 4) <= 1u;
							}
							flag = !flag3;
						}
						if (flag || run.Acknowledgements.Contains(owner.Character) || (run.State == BlackPurgatoryRun.RunState.Fighting && run.Deadline <= now))
						{
							goto IL_15ac;
						}
						QuestAdventureState state2 = c.QuestAdventure;
						if (state2 == null)
						{
							goto IL_15ac;
						}
						BlackPurgatoryBattle blackPurgatory2 = state2.BlackPurgatory;
						if (blackPurgatory2 == null || blackPurgatory2.RunId != id || blackPurgatory2.Attempt != run.Attempt || adventure == null || frame.Length < 13)
						{
							goto IL_15ac;
						}
						BlackPurgatoryBattle.Participant member = blackPurgatory2.Members.SingleOrDefault((BlackPurgatoryBattle.Participant p) => p.Connection == c && p.State == state2);
						if ((object)member == null || !member.EntrySent || !member.RoomSent)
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
							Cn115QuestAdventure.RefreshBlackPurgatory(blackPurgatory2, run);
							await adventure.LoadBlackPurgatoryAsync(member, ct);
							pendingQuests.Add((id, c.ConnectionId));
							foreach (ushort item in state2.Dead)
							{
								await SendLootDeath(run, member, item, ct);
							}
							await PublishLife(run, member, force: true, ct);
							await AdvanceAsync(party, ct);
							return true;
						}
						if (!state2.Loaded || (run.Members.Single((BlackPurgatoryRun.Member m) => m.Character == owner.Character).Dead && run.State != BlackPurgatoryRun.RunState.Result) || state2.Room != run.Encounter.Room)
						{
							return true;
						}
						if (opcode != 39)
						{
							goto IL_144f;
						}
						int num3 = array4.Length;
						if (num3 < 88 || num3 > 512 || array4.Length % 8 != 0)
						{
							goto IL_144f;
						}
						await MonsterDied(c, run, state2, BinaryPrimitives.ReadUInt16LittleEndian(array4), ct);
						goto end_IL_019a;
						IL_15b3:
						if (run.State == BlackPurgatoryRun.RunState.Suspended)
						{
							Admission(party, run, now, initial: false);
							string text3 = $"resume:{run.Attempt}";
							if ((object)runs.Execute(owner, id, text3, Encoding.UTF8.GetBytes(text3), now, (BlackPurgatoryRun next) =>
							{
								if (!next.Resume(owner.Character, now))
								{
									throw new InvalidDataException("BlackPurgatory retry unavailable");
								}
								return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) != null)
							{
								await AdvanceAsync(party, ct);
							}
						}
						return true;
						IL_15ac:
						return true;
						IL_144f:
						if (opcode == 43 && array4.Length == 24)
						{
							await PickLoot(c, run, state2, array4, ct);
						}
						else if (opcode == 45 && array4.Length == 128)
						{
							await Move(c, run, state2, frame, array4, ct);
						}
						end_IL_019a:;
					}
					catch (Exception ex3) when (((ex3 is InvalidDataException || ex3 is ArgumentException || ex3 is OverflowException) ? 1 : 0) != 0)
					{
						log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", $"C{opcode} rejected: {ex3.Message}", c.ConnectionId);
					}
					return true;
				}
			}
		}
		return false;
	}

	private async Task MonsterDied(GameConnectionState c, BlackPurgatoryRun run, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return;
		}
		BlackPurgatoryBattle battle = state.BlackPurgatory;
		int room = state.Room;
		byte[] record = records[slot];
		if (run.Encounter.ActorAlive(room, -1, slot))
		{
			BlackPurgatoryRun.GroundDrop[] drops = RollLoot(run, battle, room, slot, record);
			SpecialDungeonOwner owner = Owner(c);
			string text = $"kill:{room}:{slot}";
			uint monster = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
			if ((object)runs.Execute(owner, battle.RunId, text, Encoding.UTF8.GetBytes($"{text}:{monster}"), Clock.GetUtcNow(), (BlackPurgatoryRun next) =>
			{
				if (!next.Kill(owner.Character, c.ConnectionId, run.Attempt, room, -1, slot, monster, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("BlackPurgatory actor ownership changed");
				}
				if (!battle.Profile.DisableDrop && !catalog.ClearTriggers.Contains((int)monster))
				{
					next.AddGroundDrops(room, -1, slot, drops);
				}
				return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())
				{
					Quests = adventure.BlackPurgatoryQuestPlan(battle, next, record, $"{battle.RunId}:black-purgatory:{room}:{slot}")
				};
			}) == null)
			{
				return;
			}
			run = OwnedRun(c, battle.RunId);
			pendingLoot.Remove((battle.RunId, room, slot));
			foreach (BlackPurgatoryBattle.Participant member in battle.Members)
			{
				pendingQuests.Add((battle.RunId, member.Connection.ConnectionId));
			}
		}
		Cn115QuestAdventure.RefreshBlackPurgatory(battle, run);
		foreach (BlackPurgatoryBattle.Participant p in battle.Members.Where((BlackPurgatoryBattle.Participant participant) => participant.State.Loaded && participant.State.Room == state.Room && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			try
			{
				await SendLootDeath(run, p, actor, ct);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed death retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyDeathFanoutR66.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed death retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
		await PublishState(run, ct);
		await PublishQuests(run, ct);
	}

	private async Task Move(GameConnectionState c, BlackPurgatoryRun run, QuestAdventureState state, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		BlackPurgatoryBattle battle = state.BlackPurgatory;
		SpecialDungeonOwner owner = Owner(c);
		string key = $"move:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		if ((object)counters.FindReceipt(owner.Account, owner.Character, battle.RunId, key, body) != null || owner.Character != run.Leader || battle.Members.Any((BlackPurgatoryBattle.Participant p) => !p.State.Loaded || p.State.Room != state.Room || p.Connection.QuestAdventure != p.State))
		{
			return;
		}
		PvfSeonDungeon.Cell target = new PvfSeonDungeon.Cell(body[0], body[1]);
		int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => BlackPurgatoryBattle.Cell(r) == target);
		if (num < 0)
		{
			return;
		}
		int num2 = target.X - run.Encounter.Cell.X;
		int num3 = target.Y - run.Encounter.Cell.Y;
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
		if ((object)runs.Execute(owner, battle.RunId, key, body, Clock.GetUtcNow(), (BlackPurgatoryRun next) =>
		{
			if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, target.X, target.Y, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("BlackPurgatory floor/door unavailable");
			}
			return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null)
		{
			await adventure.MoveBlackPurgatoryAsync(battle, num, (num5 < 0) ? ((byte?)null) : new byte?((byte)num5), MoveMapCn115.Placement(body), ct);
		}
	}

	private async Task Retreat(GameConnectionState c, Cn115PartyDirectory.Snapshot party, BlackPurgatoryRun run, ushort opcode, CancellationToken ct)
	{
		if (c.Session.SelectedCharacterId != run.Leader || adventure == null)
		{
			return;
		}
		if (run.State == BlackPurgatoryRun.RunState.Fighting)
		{
			BlackPurgatoryBattle blackPurgatoryBattle = c.QuestAdventure?.BlackPurgatory;
			if (blackPurgatoryBattle == null || blackPurgatoryBattle.RunId != party.RunId || blackPurgatoryBattle.Attempt != run.Attempt)
			{
				return;
			}
			string text = $"retreat:{run.Attempt}";
			if ((object)runs.Execute(Owner(c), blackPurgatoryBattle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (BlackPurgatoryRun next) =>
			{
				if (!next.Suspend(run.Leader, c.ConnectionId, run.Attempt, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("BlackPurgatory retreat changed");
				}
				return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
		}
		else if (run.State != BlackPurgatoryRun.RunState.Suspended)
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

	public bool Matches(Cn115PartyDirectory.Snapshot party)
	{
		if (party.Options.Mode == 7)
		{
			return catalog.Modes.ContainsKey(party.Options.ModeValue);
		}
		return false;
	}

	internal PvfSeonDungeon.Area WaitingArea(uint dungeon)
	{
		return new PvfSeonDungeon.Area(catalog.Waiting.Town, catalog.Waiting.Index, catalog.Waiting.X, catalog.Waiting.Y);
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState state = c.QuestAdventure;
		if (state != null)
		{
			BlackPurgatoryBattle battle = state.BlackPurgatory;
			if (battle != null && state.Loaded)
			{
				return runs.PrepareBattleUse(Owner(c), battle.RunId, Clock.GetUtcNow(), (BlackPurgatoryRun run) =>
				{
					if (run.Owns(Owner(c).Account, Owner(c).Character, c.ConnectionId) && run.Attempt == battle.Attempt)
					{
						DateTimeOffset? deadline = run.Deadline;
						DateTimeOffset utcNow = Clock.GetUtcNow();
						if (deadline.HasValue && deadline.GetValueOrDefault() > utcNow && run.Encounter.Room == state.Room)
						{
							return !run.Members.Single((BlackPurgatoryRun.Member m) => m.Character == Owner(c).Character).Dead;
						}
					}
					return false;
				});
			}
		}
		throw new InvalidDataException("BlackPurgatory potion requires a loaded room");
	}

	public void ValidateRecruitment(GameConnectionState c, PartyCn115.CreateRequest request)
	{
		if (request.Mode != 7)
		{
			return;
		}
		if ((Channel == null || Channel.CanEnter(c)) && catalog.Modes.TryGetValue(request.ModeValue, out PvfBlackPurgatoryCatalog.Mode value) && request.Capacity <= 4 && c.QuestTownId == catalog.Recruiting.Town && (c.QuestTownArea == catalog.Recruiting.Index || c.QuestTownArea == catalog.Waiting.Index))
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
					if ((object)characterRecord != null && characterRecord.TutorialCompleted && characterRecord.Level >= value.Level)
					{
						return;
					}
				}
			}
		}
		throw new InvalidDataException("BlackPurgatory recruitment mode/town/quest is unavailable");
	}

	public bool Owns(GameConnectionState c)
	{
		long? selectedCharacterId = c.Session.SelectedCharacterId;
		if (selectedCharacterId.HasValue)
		{
			long valueOrDefault = selectedCharacterId.GetValueOrDefault();
			if (departures.ContainsKey((c.ConnectionId, valueOrDefault)))
			{
				return true;
			}
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot != null)
		{
			return Matches(snapshot);
		}
		return false;
	}

	public void AttachRewards(Cn115ContentRewards rewards)
	{
		Awards = new Cn115BlackPurgatoryAwards(catalog, runs, storage, rewards);
	}

	public void Attach(Cn115QuestAdventure engine, Cn115ContentRewards? rewards = null)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("BlackPurgatory already attached");
		}
		adventure = engine;
		engine.BlackPurgatory = this;
		engine.Fatigue = fatigue;
		if (rewards != null)
		{
			AttachRewards(rewards);
		}
		if (Awards != null)
		{
			Awards.OrdinaryClearGold = engine.BlackPurgatoryClearGold;
		}
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private BlackPurgatoryRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		BlackPurgatoryRun blackPurgatoryRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (blackPurgatoryRun == null || !blackPurgatoryRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId))
		{
			throw new InvalidDataException("BlackPurgatory owner changed");
		}
		return blackPurgatoryRun;
	}

	private SpecialDungeonEconomy[] Admission(Cn115PartyDirectory.Snapshot party, BlackPurgatoryRun run, DateTimeOffset now, bool initial)
	{
		PvfBlackPurgatoryCatalog.Mode mode = run.Mode;
		if (!Matches(party) || party.Options.ModeValue != mode.Id || party.Members.Length < ((!initial) ? 1 : mode.MinimumMembers) || party.Members.Length > 4 || !party.Members.Select((Cn115PartyDirectory.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat)).ToHashSet().SetEquals(from m in run.Members
			where !m.Expired
			select (Account: m.Account, Character: m.Character, Seat: m.Seat)))
		{
			throw new InvalidDataException("Invalid BlackPurgatory roster/mode");
		}
		List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
		Cn115PartyDirectory.Member[] members = party.Members;
		int num = 0;
		while (num < members.Length)
		{
			Cn115PartyDirectory.Member member = members[num];
			GameConnectionState connection = member.Connection;
			CharacterRecord characterRecord = characters.Find(member.Account, member.Character);
			if (connection != null && (object)characterRecord != null && characterRecord.TutorialCompleted && characterRecord.Level >= mode.Level && !connection.Disconnected.IsCancellationRequested && (Channel == null || Channel.CanEnter(connection)) && connection.Session.State == SessionState.CharacterSelected && connection.Session.AccountId == member.Account && connection.Session.SelectedCharacterId == member.Character)
			{
				byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && run.Owns(member.Account, member.Character, connection.ConnectionId) && connection.QuestAdventure == null && !connection.QuestDungeonMenu && (!connection.SceneEntrySent || connection.TutorialReturnSent) && connection.QuestTownId == catalog.Waiting.Town && connection.QuestTownArea == catalog.Waiting.Index)
				{
					checked
					{
						if (initial)
						{
							CharacterFatigueConsumption characterFatigueConsumption = fatigue.Quote(member.Account, member.Character, (ushort)mode.Fatigue, now);
							if ((object)characterFatigueConsumption == null)
							{
								throw new InvalidDataException("BlackPurgatory fatigue exhausted");
							}
							SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(member.Account, member.Character);
							SpecialDungeonCharacterBinding specialDungeonCharacterBinding = runs.Bindings?.Quote(mode.Dungeon, now);
							runs.Bindings?.Check(specialDungeonOwner, specialDungeonCharacterBinding);
							list.Add(new SpecialDungeonEconomy(specialDungeonOwner, (uint)storage.Gold(specialDungeonOwner.Account, specialDungeonOwner.Character), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), runs.Allowances(run, specialDungeonOwner, period(now), admission: true))
							{
								Fatigue = characterFatigueConsumption,
								CharacterBinding = specialDungeonCharacterBinding
							});
						}
					}
					num++;
					continue;
				}
			}
			throw new InvalidDataException("BlackPurgatory member is not eligible in its waiting area");
		}
		return list.ToArray();
	}

	public async Task HandleStartAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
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
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party == null || !Matches(party))
		{
			return;
		}
		try
		{
			if (party.Leader != c.Session.SelectedCharacterId || party.Closing || adventure == null || Awards == null || RewardCondition == null)
			{
				throw new InvalidDataException("BlackPurgatory start is unavailable");
			}
			SpecialDungeonOwner owner = Owner(c);
			DateTimeOffset now = Clock.GetUtcNow();
			string text = party.RunId;
			BlackPurgatoryRun blackPurgatoryRun;
			if (text == null)
			{
				int num = Random.Shared.Next(catalog.Modes[party.Options.ModeValue].Mazes.Length);
				blackPurgatoryRun = new BlackPurgatoryRun(catalog, party.Options.ModeValue, template(party.Options.ModeValue, num), owner.Character, party.Members.Select((Cn115PartyDirectory.Member m) => new BlackPurgatoryRun.Member(m.Account, m.Character, m.Connection?.ConnectionId ?? 0, m.Seat)).ToArray(), new BlackPurgatoryLayout(catalog, party.Options.ModeValue, num, Random.Shared))
				{
					Recruitment = new LegionRun.RecruitmentState(party.Server, party.Channel, party.Options)
				};
				Admission(party, blackPurgatoryRun, now, initial: true);
				string text2 = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)runs.Create(owner, blackPurgatoryRun, text2, Encoding.UTF8.GetBytes(text2), new byte[1] { 1 }, now) == null)
				{
					throw new InvalidDataException("BlackPurgatory recruitment conflict");
				}
				text = blackPurgatoryRun.Id.ToString("N");
				party = parties.BindRun(c, text);
			}
			else
			{
				blackPurgatoryRun = OwnedRun(c, text);
			}
			BlackPurgatoryRun.RunState state = blackPurgatoryRun.State;
			if (((state == BlackPurgatoryRun.RunState.Ready || state == BlackPurgatoryRun.RunState.Suspended) ? 1 : 0) != 0)
			{
				SpecialDungeonEconomy[] admissionPayment = Admission(party, blackPurgatoryRun, now, blackPurgatoryRun.State == BlackPurgatoryRun.RunState.Ready);
				string text3 = $"start:{blackPurgatoryRun.Attempt}";
				if ((object)runs.Execute(owner, text, text3, Encoding.UTF8.GetBytes(text3), now, (BlackPurgatoryRun next) =>
				{
					if (!((next.State == BlackPurgatoryRun.RunState.Ready) ? next.Start(owner.Character, now) : next.Resume(owner.Character, now)))
					{
						throw new InvalidDataException("BlackPurgatory countdown/retry changed");
					}
					return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, admissionPayment);
				}) == null)
				{
					throw new InvalidDataException("BlackPurgatory start conflict");
				}
			}
			else
			{
				state = blackPurgatoryRun.State;
				if ((uint)(state - 1) > 1u)
				{
					throw new InvalidDataException("BlackPurgatory already ended");
				}
			}
			await Send(c, 1, 1852, new byte[1] { 1 }, ct);
			await AdvanceAsync(party, ct);
			StartTimer();
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "C1852 rejected: " + ex.Message, c.ConnectionId);
			await Send(c, 1, 1852, LegionCommandCn115.Failure(StartFailureCode), ct);
		}
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 BlackPurgatory {category}/{opcode}", ct);
	}

	public async Task<bool> HandleLeaveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!Owns(c))
		{
			return false;
		}
		long valueOrDefault;
		long actor;
		(long, long) key;
		Cn115PartyDirectory.Snapshot party;
		BlackPurgatoryBattle.Participant participant;
		string runId;
		BlackPurgatoryRun blackPurgatoryRun;
		int num;
		if (frame.Length == 13)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					actor = accountId.GetValueOrDefault();
					byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && adventure != null)
					{
						key = (c.ConnectionId, actor);
						if (departures.ContainsKey(key))
						{
							await RetryDepartures(ct);
							return true;
						}
						party = parties.Find(c);
						if ((object)party == null || !Matches(party))
						{
							return true;
						}
						participant = null;
						runId = party.RunId;
						if (runId != null)
						{
							blackPurgatoryRun = OwnedRun(c, runId);
							participant = battles.GetValueOrDefault(runId)?.Members.SingleOrDefault((BlackPurgatoryBattle.Participant p) => p.Connection == c);
							if ((object)participant != null)
							{
								QuestAdventureState state = participant.State;
								if (state != null && !state.Loaded)
								{
									num = ((c.QuestAdventure == participant.State) ? 1 : 0);
									goto IL_02c2;
								}
							}
							num = 0;
							goto IL_02c2;
						}
						if (c.QuestAdventure != null || c.QuestTownId != catalog.Recruiting.Town)
						{
							return true;
						}
						parties.Leave(c);
						goto IL_037b;
					}
				}
			}
		}
		return true;
		IL_037b:
		departures[key] = new Departure(party, party.Members.Single((Cn115PartyDirectory.Member m) => m.Character == actor), participant);
		StartTimer();
		await RetryDepartures(ct);
		if (party.RunId != null)
		{
			await AdvanceAsync(party, ct);
		}
		return true;
		IL_02c2:
		bool pendingLoad = (byte)num != 0;
		if ((c.QuestAdventure != null && !pendingLoad) || (blackPurgatoryRun.State == BlackPurgatoryRun.RunState.Result && !blackPurgatoryRun.Acknowledgements.Contains(actor)))
		{
			return true;
		}
		string text = $"leave:{actor}";
		if ((object)runs.Execute(new SpecialDungeonOwner(valueOrDefault, actor), runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (BlackPurgatoryRun next) =>
		{
			if (!next.LeaveCamp(actor, c.ConnectionId, Clock.GetUtcNow(), pendingLoad))
			{
				throw new InvalidDataException("BlackPurgatory departure changed");
			}
			return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return true;
		}
		goto IL_037b;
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
				d.Step = 4;
			}
			try
			{
				if (d.Step == 0)
				{
					BlackPurgatoryBattle.Participant battle = d.Battle;
					if ((object)battle != null)
					{
						await adventure.ReturnBlackPurgatoryAsync(battle, acknowledge: false, ct);
					}
					d.Step++;
				}
				if (d.Step == 1)
				{
					await Send(c, 1, 13, new byte[1] { 1 }, ct);
					d.Step++;
				}
				if (d.Step == 2)
				{
					await Send(c, 0, 9, PartyCn115.EncodeDisband(d.Party.Id, d.Party.Server, d.Party.Channel), ct);
					d.Step++;
				}
				if (d.Step == 3)
				{
					PvfBlackPurgatoryCatalog.Area recruiting = catalog.Recruiting;
					await adventure.ReturnLegionCampAsync(m, new PvfLegionCatalog.Area(recruiting.Town, recruiting.Index, recruiting.X, recruiting.Y), ct);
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
				log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Departure retained: " + ex.Message, c.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyDepartureRecoveryR77.IsDisconnectedRecipient(ex2, c, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Departure retained: " + ex2.Message, c.ConnectionId);
			}
		}
	}

	public async Task<bool> HandleAbandonAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot == null || !Matches(snapshot))
		{
			return false;
		}
		_ = ref catalog.Modes[snapshot.Options.ModeValue];
		if (frame.Length == 13 && c.Session.State == SessionState.CharacterSelected)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && snapshot.Leader == c.Session.SelectedCharacterId && c.QuestAdventure == null && c.QuestTownId == catalog.Waiting.Town && c.QuestTownArea == catalog.Waiting.Index)
			{
				string runId = snapshot.RunId;
				if (runId != null)
				{
					BlackPurgatoryRun run = OwnedRun(c, runId);
					if (!run.Closed)
					{
						string text = $"abandon:{run.Attempt}";
						if ((object)runs.Execute(Owner(c), runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (BlackPurgatoryRun next) =>
						{
							if (!next.Abandon(run.Leader))
							{
								throw new InvalidDataException("BlackPurgatory cannot abandon after success");
							}
							return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) == null)
						{
							return true;
						}
					}
					await AdvanceAsync(snapshot, ct);
				}
				await Send(c, 1, 1736, new byte[1] { 1 }, ct);
				return true;
			}
		}
		return true;
	}

	private BlackPurgatoryRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		BlackPurgatoryBattle blackPurgatoryBattle = state.BlackPurgatory ?? throw new InvalidDataException("Missing black-purgatory scene");
		BlackPurgatoryRun blackPurgatoryRun = OwnedRun(c, blackPurgatoryBattle.RunId);
		if (blackPurgatoryRun.State != BlackPurgatoryRun.RunState.Fighting || blackPurgatoryRun.Deadline <= Clock.GetUtcNow() || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || blackPurgatoryRun.Attempt != blackPurgatoryBattle.Attempt || state.Room != blackPurgatoryRun.Encounter.Room || !blackPurgatoryBattle.Members.Any((BlackPurgatoryBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("BlackPurgatory life belongs to another scene");
		}
		return blackPurgatoryRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		BlackPurgatoryRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("BlackPurgatory death is not owned");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.BlackPurgatory.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (BlackPurgatoryRun next) =>
		{
			if (!next.Die(owner.Character, c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("BlackPurgatory death generation changed");
			}
			return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("BlackPurgatory death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		BlackPurgatoryRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("BlackPurgatory revive is not owned");
		}
		return runs.PrepareBattleUse(owner, state.BlackPurgatory.RunId, Clock.GetUtcNow(), (BlackPurgatoryRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, c.ConnectionId, run.Attempt, death.Generation, Clock.GetUtcNow()));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		BlackPurgatoryRun run = OwnedScene(c, state);
		foreach (BlackPurgatoryBattle.Participant item in state.BlackPurgatory.Members.Where((BlackPurgatoryBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await PublishLife(run, item, force: false, ct);
		}
	}

	private async Task PublishLife(BlackPurgatoryRun run, BlackPurgatoryBattle.Participant recipient, bool force, CancellationToken ct)
	{
		if (!recipient.State.Loaded || !run.Owns(recipient.Account, recipient.Character, recipient.Connection.ConnectionId))
		{
			return;
		}
		foreach (BlackPurgatoryRun.Member item in run.Members.Where((BlackPurgatoryRun.Member m) => !m.Expired && m.LifeGeneration > 0))
		{
			DungeonCharacterLife life = new DungeonCharacterLife(item.Character, item.LifeGeneration, item.Dead && run.State != BlackPurgatoryRun.RunState.Result, item.X, item.Y);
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
					log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed life retained: " + ex.Message, recipient.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyLifeProjectionR70.IsDisconnectedRecipient(ex2, recipient.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed life retained: " + ex2.Message, recipient.Connection.ConnectionId);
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
		if (adventure == null || Awards == null || OperationGate == null || RewardCondition == null)
		{
			throw new InvalidOperationException("BlackPurgatory composition incomplete");
		}
		BlackPurgatoryRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (BlackPurgatoryRun blackPurgatoryRun in array)
		{
			LegionRun.RecruitmentState recruitmentState = blackPurgatoryRun.Recruitment ?? throw new InvalidDataException("Missing BlackPurgatory recruitment");
			BlackPurgatoryRun.Member member = blackPurgatoryRun.Members.First();
			parties.RestoreDormantRun(blackPurgatoryRun.Id.ToString("N"), new Cn115PartyDirectory.SavedMember(member.Account, member.Character, member.Seat), recruitmentState.Server, recruitmentState.Channel, blackPurgatoryRun.Leader, recruitmentState.Options, (from m in blackPurgatoryRun.Members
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
		if ((object)runOwner == null || adventure == null || Awards == null || RewardCondition == null)
		{
			return;
		}
		SpecialDungeonOwner owner = new SpecialDungeonOwner(runOwner.Account, runOwner.Character);
		DateTimeOffset now = Clock.GetUtcNow();
		BlackPurgatoryRun run = runs.Find(owner, id, now);
		if (run == null)
		{
			return;
		}
		if (!run.Closed)
		{
			BlackPurgatoryRun blackPurgatoryRun = BlackPurgatoryRun.Restore(catalog, template(run.Mode.Id, run.Encounter.Layout.Maze), run.Capture(), now, disconnect: false);
			blackPurgatoryRun.Advance(now);
			bool flag = run.State == BlackPurgatoryRun.RunState.Countdown && blackPurgatoryRun.State == BlackPurgatoryRun.RunState.Fighting;
			if (!((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(run.Capture()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(blackPurgatoryRun.Capture())))
			{
				SpecialDungeonEconomy[] payment = Array.Empty<SpecialDungeonEconomy>();
				bool rejected = false;
				if (flag && !run.HasCommittedAdmission)
				{
					try
					{
						payment = Admission(party, run, now, initial: true);
					}
					catch (InvalidDataException ex)
					{
						rejected = true;
						log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Unpaid countdown cancelled: " + ex.Message, 0L);
					}
				}
				string text = $"advance:{counters.Find(owner.Account, owner.Character, id).Revision}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (BlackPurgatoryRun next) =>
				{
					if (rejected)
					{
						if (!next.Abandon(next.Leader))
						{
							throw new InvalidDataException("BlackPurgatory cancellation changed");
						}
					}
					else
					{
						next.Advance(now);
					}
					return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, payment);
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
		if (PublishParty != null && party.Members.Length != 0 && (snapshot.Leader != party.Leader || snapshot.Members.Length != party.Members.Length))
		{
			await PublishParty(party, ct);
		}
		if (battles.TryGetValue(id, out BlackPurgatoryBattle battle))
		{
			battle.Roster.RemoveAll((BlackPurgatoryBattle.Participant participant) => !run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId));
		}
		BlackPurgatoryRun.RunState state = run.State;
		if (((state == BlackPurgatoryRun.RunState.Fighting || (uint)(state - 4) <= 1u) ? 1 : 0) != 0)
		{
			Cn115PartyDirectory.Member[] array = party.Members.Where((Cn115PartyDirectory.Member m) =>
			{
				GameConnectionState connection2 = m.Connection;
				return connection2 != null && run.Owns(m.Account, m.Character, connection2.ConnectionId) && !run.Acknowledgements.Contains(m.Character);
			}).ToArray();
			if (array.Length != 0)
			{
				if (battle == null || battle.Attempt != run.Attempt)
				{
					battle = adventure.PrepareBlackPurgatory(party with
					{
						Members = array
					}, run.Encounter.Scene.Profile, run, this);
					battles[id] = battle;
					if (run.State == BlackPurgatoryRun.RunState.Fighting)
					{
						returned.RemoveWhere(((string Run, long Connection, long Character) k) => k.Run == id);
					}
				}
				Cn115PartyDirectory.Member[] array2 = array;
				foreach (Cn115PartyDirectory.Member member in array2)
				{
					Cn115QuestAdventure.RebindBlackPurgatory(battle, member, run);
				}
				Cn115QuestAdventure.RefreshBlackPurgatory(battle, run);
				foreach (BlackPurgatoryBattle.Participant p in battle.Members.Where((BlackPurgatoryBattle.Participant participant) => !run.Acknowledgements.Contains(participant.Character)))
				{
					try
					{
						if (!admissionViews.Contains((id, p.Connection.ConnectionId)))
						{
							await inventory.SendBagsAsync(p.Connection, characters.Find(p.Account, p.Character), ct);
							admissionViews.Add((id, p.Connection.ConnectionId));
						}
						if (!p.EntrySent)
						{
							await adventure.EnterBlackPurgatoryAsync(p, run, ct);
						}
						else if (!p.RoomSent)
						{
							await adventure.SendBlackPurgatoryRoomAsync(p, full: true, ct);
						}
						if (p.State.Loaded)
						{
							await PublishLife(run, p, force: false, ct);
						}
					}
					catch (IOException ex2)
					{
						log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed entry retained: " + ex2.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex3) when (Cn110PartyEntryProjectionR71.IsDisconnectedRecipient(ex3, p.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed entry retained: " + ex3.Message, p.Connection.ConnectionId);
					}
				}
			}
		}
		if (run.State == BlackPurgatoryRun.RunState.Succeeded && Awards.Complete(owner, id, period(run.StartedAt.Value), now, Random.Shared, RewardCondition))
		{
			run = runs.Find(owner, id, now);
			Cn115PartyDirectory.Member[] members = party.Members;
			for (int num2 = 0; num2 < members.Length; num2++)
			{
				GameConnectionState connection = members[num2].Connection;
				if (connection != null)
				{
					pendingQuests.Add((id, connection.ConnectionId));
				}
			}
		}
		if (run.State == BlackPurgatoryRun.RunState.Result && battle != null)
		{
			foreach (BlackPurgatoryBattle.Participant p2 in battle.Members.Where((BlackPurgatoryBattle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId) && !run.Acknowledgements.Contains(participant.Character)))
			{
				(string id, long ConnectionId) key = (id: id, ConnectionId: p2.Connection.ConnectionId);
				if (!p2.State.Loaded || resultViews.Contains(key))
				{
					continue;
				}
				try
				{
					if (await adventure.PresentPartyMovieResult(p2.Connection, p2.State, p2.Account, p2.Character, p2.Delivery, Clock, catalog.MovieSeconds, run.FinishedMovie(p2.Character), () => inventory.SendBagsAsync(p2.Connection, characters.Find(p2.Account, p2.Character), ct), () => Awards.View(run, Convert.FromHexString(battle.Profile.RewardsHex)), ct))
					{
						p2.State.Settled = true;
						await adventure.NotifyCn110ContentCompletionAsync(p2.Connection, p2.Account, p2.Character, p2.State, "black-purgatory", ct);
						resultViews.Add(key);
					}
				}
				catch (IOException ex4)
				{
					log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed cards retained: " + ex4.Message, p2.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex5) when (Cn110PartySettlementProjectionR74.IsDisconnectedRecipient(ex5, p2.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed cards retained: " + ex5.Message, p2.Connection.ConnectionId);
				}
			}
		}
		await RetryActions(run, ct);
		bool delivered = await PublishState(run, ct);
		await PublishQuests(run, ct);
		if (battle != null)
		{
			foreach (BlackPurgatoryBattle.Participant p in battle.Members.Where((BlackPurgatoryBattle.Participant participant) =>
			{
				bool flag2 = run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId);
				if (flag2)
				{
					BlackPurgatoryRun.RunState state3 = run.State;
					flag2 = state3 == BlackPurgatoryRun.RunState.Suspended || (uint)(state3 - 6) <= 1u || run.Acknowledgements.Contains(participant.Character);
				}
				return flag2;
			}))
			{
				if (p.Connection.QuestAdventure != p.State || returned.Contains((id, p.Connection.ConnectionId, p.Character)))
				{
					continue;
				}
				try
				{
					if (run.Acknowledgements.Contains(p.Character) && !p.Delivery.ReturnAckSent && p.Connection.QuestAdventure == p.State && p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character && !p.Connection.Disconnected.IsCancellationRequested)
					{
						await adventure.AcknowledgeLegionResult(p.Connection, 1, 2, ct);
						p.Delivery.ReturnAckSent = true;
					}
					await adventure.ReturnBlackPurgatoryAsync(p, acknowledge: false, ct);
					returned.Add((id, p.Connection.ConnectionId, p.Character));
				}
				catch (IOException ex6)
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed return retained: " + ex6.Message, p.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex7) when (Cn110PartyReturnRetentionR72.IsDisconnectedRecipient(ex7, p.Connection, ct))
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Committed return retained: " + ex7.Message, p.Connection.ConnectionId);
				}
			}
		}
		BlackPurgatoryRun.RunState state2 = run.State;
		if ((uint)(state2 - 5) <= 1u)
		{
			Cn115PartyDirectory.Member[] members2 = party.Members;
			foreach (Cn115PartyDirectory.Member member2 in members2)
			{
				GameConnectionState c = member2.Connection;
				if (c == null || c.QuestAdventure != null || !run.Acknowledgements.Contains(member2.Character) || !run.Owns(member2.Account, member2.Character, c.ConnectionId))
				{
					continue;
				}
				(string id, long ConnectionId, long Character) key2 = (id: id, ConnectionId: c.ConnectionId, Character: member2.Character);
				if (returned.Contains(key2))
				{
					continue;
				}
				try
				{
					if (await adventure.RestoreMovieWaitingRoom(member2, catalog.Recruiting.Town, WaitingArea((uint)run.Mode.Dungeon), ct))
					{
						returned.Add(key2);
					}
				}
				catch (IOException ex8)
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "BlackPurgatory", "Waiting room recovery retained: " + ex8.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex9) when (Cn110PartyReturnRetentionR72.IsDisconnectedRecipient(ex9, c, ct))
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "BlackPurgatory", "Waiting room recovery retained: " + ex9.Message, c.ConnectionId);
				}
			}
		}
		if (!(run.Closed & delivered))
		{
			return;
		}
		parties.ReleaseRun(id, disband: false);
		countdownSent.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		battles.Remove(id);
		(string, long)[] array3 = projected.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key3 in array3)
		{
			projected.Remove(key3);
		}
		resultViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		admissionViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		returned.RemoveWhere(((string Run, long Connection, long Character) k) => k.Run == id);
		pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		(string, int, int)[] array4 = pendingLoot.Keys.Where(((string Run, int Room, int Slot) k) => k.Run == id).ToArray();
		foreach ((string, int, int) key4 in array4)
		{
			pendingLoot.Remove(key4);
		}
		(string, long, long, long)[] array5 = lifeViews.Keys.Where(((string Run, long Attempt, long Connection, long Character) k) => k.Run == id).ToArray();
		foreach ((string, long, long, long) key5 in array5)
		{
			lifeViews.Remove(key5);
		}
		if (PublishParty == null)
		{
			return;
		}
		GameConnectionState gameConnectionState = party.Members.FirstOrDefault((Cn115PartyDirectory.Member m) => m.Connection != null)?.Connection;
		if (gameConnectionState != null)
		{
			Cn115PartyDirectory.Snapshot snapshot2 = parties.Find(gameConnectionState);
			if ((object)snapshot2 != null)
			{
				await PublishParty(snapshot2, ct);
			}
		}
	}

	internal async Task Fields(GameConnectionState c, BlackPurgatoryRun run, CancellationToken ct)
	{
		await SendBlackPurgatoryState(c, run, ct);
		await Send(c, 0, 1995, Cn115BlackPurgatoryState.Invasions(run), ct);
		await Send(c, 0, 1996, Cn115BlackPurgatoryState.Placements(run), ct);
		await Send(c, 0, 1997, Cn115BlackPurgatoryState.Apcs(run), ct);
	}

	private async Task<bool> PublishState(BlackPurgatoryRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		Cn115PartyDirectory.Snapshot snapshot = parties.FindRun(id);
		if ((object)snapshot == null)
		{
			return true;
		}
		bool delivered = true;
		Cn115PartyDirectory.Member[] members = snapshot.Members;
		Cn115PartyDirectory.Member[] array = members;
		foreach (Cn115PartyDirectory.Member member in array)
		{
			GameConnectionState c = member.Connection;
			if (c == null || !run.Owns(member.Account, member.Character, c.ConnectionId) || run.Acknowledgements.Contains(member.Character))
			{
				continue;
			}
			if ((uint)(run.State - 4) <= 1u)
			{
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure == null || questAdventure.BlackPurgatory == null || !questAdventure.Loaded)
				{
					continue;
				}
			}
			BlackPurgatoryBattle blackPurgatoryBattle = c.QuestAdventure?.BlackPurgatory;
			if (blackPurgatoryBattle != null && (blackPurgatoryBattle.RunId != id || blackPurgatoryBattle.Attempt != run.Attempt))
			{
				continue;
			}
			byte[][] array2 = Cn115BlackPurgatoryState.Entrance(catalog, counters, new SpecialDungeonOwner(member.Account, member.Character), period(Clock.GetUtcNow()), runs.Access);
			List<byte> list = new List<byte>();
			list.AddRange(array2.SelectMany((byte[] b) => b));
			list.AddRange(Cn115BlackPurgatoryState.State(run, Clock.GetUtcNow(), NativeStateValue, resultViews.Contains((id, c.ConnectionId))));
			list.AddRange(Cn115BlackPurgatoryState.Placements(run));
			list.AddRange(Cn115BlackPurgatoryState.Invasions(run));
			list.AddRange(Cn115BlackPurgatoryState.Apcs(run));
			byte[] body = list.ToArray();
			try
			{
				if ((run.State == BlackPurgatoryRun.RunState.Countdown && !countdownSent.Contains((id, c.ConnectionId))) || !projected.TryGetValue((id, c.ConnectionId), out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
				{
					byte[][] array3 = array2;
					byte[][] array4 = array3;
					foreach (byte[] body2 in array4)
					{
						await Send(c, 0, 537, body2, ct);
					}
					await Fields(c, run, ct);
					projected[(id, c.ConnectionId)] = body;
				}
			}
			catch (IOException ex)
			{
				delivered = false;
				log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "State retained: " + ex.Message, c.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartySettlementProjectionR74.IsDisconnectedRecipient(ex2, c, ct))
			{
				delivered = false;
				log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "State retained: " + ex2.Message, c.ConnectionId);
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
		DateTimeOffset now = Clock.GetUtcNow();
		foreach (Cn115PartyDirectory.Snapshot item in parties.PaidRuns().Where(Matches))
		{
			Cn115PartyDirectory.SavedMember runOwner = item.RunOwner;
			if ((object)runOwner == null)
			{
				continue;
			}
			SpecialDungeonOwner actor = new SpecialDungeonOwner(runOwner.Account, runOwner.Character);
			BlackPurgatoryRun blackPurgatoryRun = runs.Find(actor, item.RunId, now);
			if (blackPurgatoryRun == null || blackPurgatoryRun.Closed)
			{
				await AdvanceAsync(item, ct);
				continue;
			}
			foreach (BlackPurgatoryRun.Member m in blackPurgatoryRun.Members.Where((BlackPurgatoryRun.Member member2) => !member2.Expired && !member2.DisconnectedAt.HasValue))
			{
				GameConnectionState gameConnectionState = item.Members.SingleOrDefault((Cn115PartyDirectory.Member p) => p.Character == m.Character)?.Connection;
				if (gameConnectionState == null || gameConnectionState.ConnectionId != m.Connection || gameConnectionState.Disconnected.IsCancellationRequested || gameConnectionState.Session.State != SessionState.CharacterSelected || gameConnectionState.Session.AccountId != m.Account || gameConnectionState.Session.SelectedCharacterId != m.Character)
				{
					string text = $"disconnect:{process}:{m.Character}:{m.Connection}";
					if ((object)runs.Execute(actor, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (BlackPurgatoryRun next) =>
					{
						if (!next.Disconnect(m.Character, m.Connection, now))
						{
							throw new InvalidDataException("BlackPurgatory disconnect changed");
						}
						return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						throw new InvalidDataException("BlackPurgatory disconnect conflict");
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
		await RecruitmentAsync(connection, ct);
		ActiveSpecialDungeon activeSpecialDungeon = counters.FindActive(account, character, activeRuns);
		if (activeSpecialDungeon?.Content != "black-purgatory")
		{
			return;
		}
		SpecialDungeonOwner actor2 = new SpecialDungeonOwner(account, character);
		BlackPurgatoryRun blackPurgatoryRun2 = runs.Find(actor2, activeSpecialDungeon.RunId, now);
		if (blackPurgatoryRun2.Closed)
		{
			return;
		}
		LegionRun.RecruitmentState recruitment = blackPurgatoryRun2.Recruitment;
		if ((object)recruitment == null || recruitment.Server != connection.Cn115ServerNo || recruitment.Channel != connection.Cn115ChannelNo || connection.QuestTownId != catalog.Recruiting.Town)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(connection);
		if (blackPurgatoryRun2.Owns(account, character, connection.ConnectionId) && snapshot?.RunId == activeSpecialDungeon.RunId)
		{
			await AdvanceAsync(snapshot, ct);
			return;
		}
		if ((object)snapshot != null && snapshot.RunId != activeSpecialDungeon.RunId)
		{
			throw new InvalidDataException("BlackPurgatory recovery conflicts with recruitment");
		}
		BlackPurgatoryRun.Member member = blackPurgatoryRun2.Members.Single((BlackPurgatoryRun.Member member2) => member2.Account == account && member2.Character == character);
		if (!member.Expired && member.DisconnectedAt.HasValue)
		{
			Cn115PartyDirectory.Snapshot restored = parties.RestoreRun(connection, activeSpecialDungeon.RunId, recruitment.Server, recruitment.Channel, blackPurgatoryRun2.Leader, recruitment.Options, (from member2 in blackPurgatoryRun2.Members
				where !member2.Expired
				select new Cn115PartyDirectory.SavedMember(member2.Account, member2.Character, member2.Seat)).ToArray());
			string text2 = $"reconnect:{process}:{character}:{connection.ConnectionId}:{member.DisconnectedAt.Value.UtcTicks}";
			if ((object)runs.Execute(actor2, activeSpecialDungeon.RunId, text2, Encoding.UTF8.GetBytes(text2), now, (BlackPurgatoryRun next) =>
			{
				if (!next.Reconnect(account, character, connection.ConnectionId, now))
				{
					throw new InvalidDataException("BlackPurgatory reconnect expired");
				}
				return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("BlackPurgatory reconnect conflict");
			}
			if (PublishParty != null)
			{
				await PublishParty(restored, ct);
			}
			await RecruitmentAsync(connection, ct);
			await AdvanceAsync(restored, ct);
			StartTimer();
		}
	}

	private async Task RecruitmentAsync(GameConnectionState c, CancellationToken ct)
	{
		if (adventure == null || !catalog.Modes.Values.Any((PvfBlackPurgatoryCatalog.Mode m) => c.QuestTownId == catalog.Recruiting.Town))
		{
			return;
		}
		SpecialDungeonOwner owner = Owner(c);
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot != null && Matches(snapshot))
		{
			_ = ref catalog.Modes[snapshot.Options.ModeValue];
			if (c.QuestTownArea == catalog.Recruiting.Index)
			{
				await adventure.ReturnLegionCampAsync(snapshot.Members.Single((Cn115PartyDirectory.Member m) => m.Connection == c), new PvfLegionCatalog.Area(catalog.Waiting.Town, catalog.Waiting.Index, catalog.Waiting.X, catalog.Waiting.Y), ct);
			}
		}
		byte[][] array = Cn115BlackPurgatoryState.Entrance(catalog, counters, owner, period(Clock.GetUtcNow()), runs.Access);
		byte[] fingerprint = array.SelectMany((byte[] b) => b).ToArray();
		(long ConnectionId, long Character) key = (ConnectionId: c.ConnectionId, Character: owner.Character);
		if (!entranceViews.TryGetValue(key, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)fingerprint))
		{
			byte[][] array2 = array;
			byte[][] array3 = array2;
			foreach (byte[] body in array3)
			{
				await Send(c, 0, 537, body, ct);
			}
			entranceViews[key] = fingerprint;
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
							log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Timer retained " + party.RunId + ": " + ex.Message, 0L);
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
		stopping.Dispose();
	}

	public void AttachGroundRewards(PvfSpecialGroundDrops drops, Cn115ContentRewards rewards, Func<uint, bool> isRecipe, Func<uint, PvfContentRewardRecipe> recipe)
	{
		if (!catalog.Modes.Values.Any((PvfBlackPurgatoryCatalog.Mode m) => m.Dungeon == drops.Dungeon))
		{
			throw new InvalidDataException("Different BlackPurgatory drop dungeon");
		}
		groundRewards[drops.Dungeon] = new Cn115SpecialGroundRewards(drops, rewards, isRecipe, recipe);
	}

	private byte[][] RollGroundCores(QuestAdventureProfile profile, byte[] record)
	{
		if (RollGround != null)
		{
			return RollGround(profile, record);
		}
		if (!groundRewards.TryGetValue(profile.Id, out Cn115SpecialGroundRewards value))
		{
			return adventure.RollTotalWarGround(profile, record);
		}
		byte[][] array = adventure.RollTotalWarGround(profile, record, goldOnly: true);
		byte[][] array2 = value.Roll(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)), record[13], profile.Difficulty, GroundRandom);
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

	private BlackPurgatoryRun.GroundDrop[] RollLoot(BlackPurgatoryRun run, BlackPurgatoryBattle battle, int room, int slot, byte[] record)
	{
		(string, int, int) key;
		List<BlackPurgatoryRun.GroundDrop> list;
		uint num;
		checked
		{
			if (battle.Profile.DisableDrop || catalog.ClearTriggers.Contains((int)BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8))))
			{
				return Array.Empty<BlackPurgatoryRun.GroundDrop>();
			}
			key = (battle.RunId, room, slot);
			if (pendingLoot.TryGetValue(key, out BlackPurgatoryRun.GroundDrop[] value))
			{
				return value;
			}
			list = new List<BlackPurgatoryRun.GroundDrop>();
			num = Math.Max(1u, Math.Max(run.GroundDrops.Select((BlackPurgatoryRun.GroundDrop d) => d.Key).DefaultIfEmpty(0u).Max() + 1, battle.Members.Max((BlackPurgatoryBattle.Participant m) => m.Connection.NextOrdinaryDrop)));
		}
		foreach (BlackPurgatoryBattle.Participant item in battle.Members.Where((BlackPurgatoryBattle.Participant p) => p.State.Loaded && p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			byte[][] array = RollGroundCores(battle.Profile, record);
			foreach (byte[] core in array)
			{
				if (num == uint.MaxValue)
				{
					throw new InvalidDataException("BlackPurgatory ground object keys exhausted");
				}
				list.Add(new BlackPurgatoryRun.GroundDrop(item.Character, num++, room, -1, slot, core));
			}
		}
		foreach (BlackPurgatoryBattle.Participant member in battle.Members)
		{
			member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, num);
		}
		return pendingLoot[key] = list.ToArray();
	}

	private Task SendLootDeath(BlackPurgatoryRun run, BlackPurgatoryBattle.Participant p, ushort actor, CancellationToken ct)
	{
		byte[][] records = p.State.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return Task.CompletedTask;
		}
		int room = p.State.Room;
		DungeonDropCn115.Drop[] drops = (from d in run.GroundDrops
			where d.Character == p.Character && d.Room == room && d.MonsterSlot == slot && !d.PickedSlot.HasValue
			select checked(new DungeonDropCn115.Drop(d.Key, d.Core, 0u, (ushort)p.Character, (ushort)p.Character))).ToArray();
		return adventure.SendTotalWarLootDeath(p.Connection, actor, drops, records[slot][13] == 3, ct);
	}

	private async Task PickLoot(GameConnectionState c, BlackPurgatoryRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		uint? key = DungeonDropCn115.PickupKey(body);
		BlackPurgatoryRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((BlackPurgatoryRun.GroundDrop d) => d.Key == key && d.Character == owner.Character && d.Room == run.Encounter.Room);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing black-purgatory loot owner");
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
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, state.BlackPurgatory.RunId, c.ConnectionId, state.BlackPurgatory.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
		if ((object)specialDungeonCommitResult == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		await adventure.SendTotalWarPickup(c, specialDungeonCommitResult.Response, ct);
		await inventory.AfterGroundPickupAsync(c, player, groundPickup, ct);
		await inventory.SendBagsAsync(c, player, ct);
		pendingQuests.Add((run.Id.ToString("N"), c.ConnectionId));
		await PublishQuests(run, ct);
	}

	private async Task PublishQuests(BlackPurgatoryRun run, CancellationToken ct)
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
					await adventure.PublishBlackPurgatoryQuests(c, ct);
					pendingQuests.Remove((id, c.ConnectionId));
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Quest projection retained: " + ex.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyQuestProjectionR68.IsDisconnectedRecipient(ex2, c, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "BLACK-PURGATORY", "Quest projection retained: " + ex2.Message, c.ConnectionId);
				}
			}
		}
	}

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			BlackPurgatoryBattle battle = c.QuestAdventure?.BlackPurgatory;
			if (battle != null && GmRoomTarget.PartyReady(c, battle.Members.Select((BlackPurgatoryBattle.Participant p) => (Connection: p.Connection, State: p.State, Account: p.Account, Character: p.Character))))
			{
				SpecialDungeonOwner owner = Owner(c);
				BlackPurgatoryRun blackPurgatoryRun = OwnedRun(c, battle.RunId);
				if (blackPurgatoryRun.Leader != owner.Character || blackPurgatoryRun.Attempt != battle.Attempt)
				{
					return false;
				}
				if ((object)runs.Execute(owner, battle.RunId, target.Receipt, target.Identity, Clock.GetUtcNow(), (BlackPurgatoryRun next) =>
				{
					if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, target.X, target.Y, Clock.GetUtcNow(), nextLayer: false, allowUncleared: true))
					{
						throw new InvalidDataException("GM Black Purgatory phase/door is unavailable");
					}
					return new BlackPurgatoryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return false;
				}
				await adventure.MoveBlackPurgatoryAsync(battle, target.Room, target.Direction, target.Placement, ct);
				return true;
			}
		}
		return false;
	}
}
