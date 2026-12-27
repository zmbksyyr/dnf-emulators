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

public sealed partial class Cn115OculusPreparation(Cn115PartyDirectory parties, OculusRunStore runs, SqliteSpecialDungeonStore counters, PvfOculusCatalog catalog, Func<int, PvfOculusTemplate> template, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115Inventory inventory, Cn115Fatigue fatigue, Func<DateTimeOffset, OculusRunStore.Period> period, IProtocolLog log) : IAsyncDisposable
{
	private sealed class Departure(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member member, OculusBattle.Participant? battle)
	{
		public Cn115PartyDirectory.Snapshot Party = party;

		public Cn115PartyDirectory.Member Member = member;

		public OculusBattle.Participant? Battle = battle;

		public int Step;
	}

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, OculusBattle> battles = new Dictionary<string, OculusBattle>();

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

	private readonly Dictionary<(string Run, int Room, int Slot), OculusRun.GroundDrop[]> pendingLoot = new Dictionary<(string, int, int), OculusRun.GroundDrop[]>();

	private readonly Dictionary<uint, Cn115SpecialGroundRewards> groundRewards = new Dictionary<uint, Cn115SpecialGroundRewards>();

	private readonly HashSet<(string Run, long Connection)> pendingQuests = new HashSet<(string, long)>();

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; set; }

	public Func<SpecialDungeonOwner, int, bool>? RewardCondition { get; set; }

	public ushort StartFailureCode { get; set; }

	public byte[] NativeAdditionalCounters { get; set; } = new byte[8];

	public Func<SpecialDungeonOwner, byte>? GuideImage { get; set; }

	public Cn115OculusChannel? Channel { get; set; }

	public Cn115OculusAwards? Awards { get; private set; }

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; set; }

	public Random GroundRandom { get; set; } = Random.Shared;

	public Func<uint, PvfContentRecord?>? TimeItemSource { get; set; }

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			OculusBattle battle = c.QuestAdventure?.Oculus;
			if (battle != null && GmRoomTarget.PartyReady(c, battle.Members.Select((OculusBattle.Participant p) => (Connection: p.Connection, State: p.State, Account: p.Account, Character: p.Character))))
			{
				SpecialDungeonOwner owner = Owner(c);
				OculusRun oculusRun = OwnedRun(c, battle.RunId);
				if (oculusRun.Leader != owner.Character || oculusRun.Attempt != battle.Attempt)
				{
					return false;
				}
				if ((object)runs.Execute(owner, battle.RunId, target.Receipt, target.Identity, Clock.GetUtcNow(), (OculusRun next) =>
				{
					if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, target.X, target.Y, Clock.GetUtcNow(), allowUncleared: true))
					{
						throw new InvalidDataException("GM Oculus floor/door is unavailable");
					}
					return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return false;
				}
				await adventure.MoveOculusAsync(battle, target.Room, target.Direction, target.Placement, ct);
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
						OculusRun run = OwnedRun(c, id);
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
								goto IL_167f;
							}
							Cn115DungeonEntry? cn115DungeonEntry = Cn115DungeonEntry.Parse(array);
							if (cn115DungeonEntry.HasValue)
							{
								Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
								if (valueOrDefault.Quest == 0 && valueOrDefault.Dungeon == run.Mode.Dungeon && valueOrDefault.Difficulty == run.Mode.Difficulty)
								{
									goto IL_167f;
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
									OculusBattle oculus = questAdventure.Oculus;
									if (oculus != null && questAdventure.Loaded && !(oculus.RunId != id) && oculus.Members.Any((OculusBattle.Participant p) => p.Connection == c && p.State == questAdventure && p.Delivery.ClearSentAt.HasValue) && oculus.Attempt == run.Attempt)
									{
										string text = $"movie:{run.Attempt}:{owner.Character}";
										runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (OculusRun next) =>
										{
											if (!next.FinishMovie(owner.Character, c.ConnectionId))
											{
												throw new InvalidDataException("Oculus movie owner changed");
											}
											return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
										});
										await AdvanceAsync(party, ct);
										return true;
									}
								}
							}
							return true;
						}
						num = opcode;
						bool flag2 = opcode == 42 && frame.Length == 13 && run.State == OculusRun.RunState.Result;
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
							if (run.State != OculusRun.RunState.Result || !resultViews.Contains((id, c.ConnectionId)))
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
								if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, (OculusRun next) =>
								{
									if (!next.Acknowledge(owner.Character, c.ConnectionId, now))
									{
										throw new InvalidDataException("Oculus result owner changed");
									}
									Cn115PartyDirectory.Member[] array5 = fanout;
									foreach (Cn115PartyDirectory.Member member2 in array5)
									{
										if (next.State == OculusRun.RunState.Result && !next.Acknowledgements.Contains(member2.Character))
										{
											next.Acknowledge(member2.Character, member2.Connection.ConnectionId, now);
										}
									}
									return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
								}) == null)
								{
									return true;
								}
								if (flag2)
								{
									OculusBattle oculusBattle = c.QuestAdventure?.Oculus;
									if (oculusBattle != null && adventure != null)
									{
										OculusBattle.Participant participant = oculusBattle.Members.SingleOrDefault((OculusBattle.Participant m) => m.Connection == c && m.State == c.QuestAdventure);
										if ((object)participant != null)
										{
											try
											{
												participant.Delivery.ReturnAckSent = true;
												await adventure.ReturnOculusAsync(participant, acknowledge: true, ct);
												if (c.QuestAdventure == null)
												{
													returned.Add((id, c.ConnectionId, owner.Character));
												}
											}
											catch (IOException ex)
											{
												log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed return ACK retained: " + ex.Message, c.ConnectionId);
											}
											catch (OperationCanceledException ex2) when (Cn110CommittedReturnAckR82.IsDisconnectedRecipient(ex2, c, ct))
											{
												log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed return ACK retained: " + ex2.Message, c.ConnectionId);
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
						if (opcode == 42 && frame.Length == 13 && run.State == OculusRun.RunState.Suspended)
						{
							await Retreat(c, party, run, opcode, ct);
							return true;
						}
						flag = opcode == 37;
						if (flag)
						{
							flag = (uint)(run.State - 4) <= 1u;
						}
						flag = !flag && run.State != OculusRun.RunState.Fighting;
						if (flag)
						{
							bool flag3 = opcode == 43;
							if (flag3)
							{
								flag3 = (uint)(run.State - 4) <= 1u;
							}
							flag = !flag3;
						}
						if (flag || run.Acknowledgements.Contains(owner.Character) || (run.State == OculusRun.RunState.Fighting && run.Deadline <= now))
						{
							goto IL_1678;
						}
						QuestAdventureState state2 = c.QuestAdventure;
						if (state2 == null)
						{
							goto IL_1678;
						}
						OculusBattle oculus2 = state2.Oculus;
						if (oculus2 == null || oculus2.RunId != id || oculus2.Attempt != run.Attempt || adventure == null || frame.Length < 13)
						{
							goto IL_1678;
						}
						OculusBattle.Participant member = oculus2.Members.SingleOrDefault((OculusBattle.Participant p) => p.Connection == c && p.State == state2);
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
							Cn115QuestAdventure.RefreshOculus(oculus2, run);
							await adventure.LoadOculusAsync(member, ct);
							pendingQuests.Add((id, c.ConnectionId));
							foreach (ushort item in state2.Dead)
							{
								await SendLootDeath(run, member, item, ct);
							}
							await PublishLife(run, member, force: true, ct);
							await AdvanceAsync(party, ct);
							return true;
						}
						if (!state2.Loaded || (run.Members.Single((OculusRun.Member m) => m.Character == owner.Character).Dead && run.State != OculusRun.RunState.Result) || state2.Room != run.Encounter.Room)
						{
							return true;
						}
						if (opcode != 39)
						{
							goto IL_151b;
						}
						int num3 = array4.Length;
						if (num3 < 88 || num3 > 512 || array4.Length % 8 != 0)
						{
							goto IL_151b;
						}
						await MonsterDied(c, run, state2, BinaryPrimitives.ReadUInt16LittleEndian(array4), ct);
						goto end_IL_019e;
						IL_151b:
						if (opcode == 43 && array4.Length == 24)
						{
							await PickLoot(c, run, state2, array4, ct);
						}
						else if (opcode == 45 && array4.Length == 128)
						{
							await Move(c, run, state2, frame, array4, ct);
						}
						goto end_IL_019e;
						IL_167f:
						if (run.State == OculusRun.RunState.Suspended)
						{
							Admission(party, run, now, initial: false);
							string text3 = $"resume:{run.Attempt}";
							if ((object)runs.Execute(owner, id, text3, Encoding.UTF8.GetBytes(text3), now, (OculusRun next) =>
							{
								if (!next.Resume(owner.Character, now))
								{
									throw new InvalidDataException("Oculus retry unavailable");
								}
								return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) != null)
							{
								await AdvanceAsync(party, ct);
							}
						}
						return true;
						IL_1678:
						return true;
						end_IL_019e:;
					}
					catch (Exception ex3) when (((ex3 is InvalidDataException || ex3 is ArgumentException || ex3 is OverflowException) ? 1 : 0) != 0)
					{
						log.Write(ProtocolLogLevel.Warn, "OCULUS", $"C{opcode} rejected: {ex3.Message}", c.ConnectionId);
					}
					return true;
				}
			}
		}
		return false;
	}

	private async Task MonsterDied(GameConnectionState c, OculusRun run, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return;
		}
		OculusBattle battle = state.Oculus;
		int room = state.Room;
		byte[] record = records[slot];
		if (run.Encounter.ActorAlive(room, slot))
		{
			OculusRun.GroundDrop[] drops = RollLoot(run, battle, room, slot, record);
			SpecialDungeonOwner owner = Owner(c);
			string text = $"kill:{room}:{slot}";
			uint monster = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
			if ((object)runs.Execute(owner, battle.RunId, text, Encoding.UTF8.GetBytes($"{text}:{monster}"), Clock.GetUtcNow(), (OculusRun next) =>
			{
				if (!next.Kill(owner.Character, c.ConnectionId, run.Attempt, room, slot, monster, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Oculus actor ownership changed");
				}
				if (!battle.Profile.DisableDrop)
				{
					next.AddGroundDrops(room, slot, drops);
				}
				SpecialDungeonEconomy[] economy = adventure.OculusKillExperience(battle, next, record).Select((KeyValuePair<SpecialDungeonOwner, SpecialDungeonExperience> e) =>
				{
					KeyValuePair<SpecialDungeonOwner, SpecialDungeonExperience> keyValuePair = e;
					SpecialDungeonOwner key = keyValuePair.Key;
					SqliteInventoryStore sqliteInventoryStore = storage;
					keyValuePair = e;
					long account = keyValuePair.Key.Account;
					keyValuePair = e;
					SpecialDungeonEconomy specialDungeonEconomy = new SpecialDungeonEconomy(key, checked((uint)sqliteInventoryStore.Gold(account, keyValuePair.Key.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>());
					keyValuePair = e;
					specialDungeonEconomy.Experience = keyValuePair.Value;
					return specialDungeonEconomy;
				}).ToArray();
				return new OculusRunStore.Transition(new byte[1] { 1 }, economy)
				{
					Quests = adventure.OculusQuestPlan(battle, next, record, $"{battle.RunId}:oculus:{room}:{slot}")
				};
			}) == null)
			{
				return;
			}
			run = OwnedRun(c, battle.RunId);
			pendingLoot.Remove((battle.RunId, room, slot));
			foreach (OculusBattle.Participant member in battle.Members)
			{
				pendingQuests.Add((battle.RunId, member.Connection.ConnectionId));
			}
		}
		Cn115QuestAdventure.RefreshOculus(battle, run);
		foreach (OculusBattle.Participant p in battle.Members.Where((OculusBattle.Participant participant) => participant.State.Loaded && participant.State.Room == state.Room && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			try
			{
				await SendLootDeath(run, p, actor, ct);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed death retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyDeathFanoutR66.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed death retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
		await PublishState(run, ct);
		await PublishQuests(run, ct);
	}

	private async Task Move(GameConnectionState c, OculusRun run, QuestAdventureState state, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		OculusBattle battle = state.Oculus;
		SpecialDungeonOwner owner = Owner(c);
		string key = $"move:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		if ((object)counters.FindReceipt(owner.Account, owner.Character, battle.RunId, key, body) != null || owner.Character != run.Leader || battle.Members.Any((OculusBattle.Participant p) => !p.State.Loaded || p.State.Room != state.Room || p.Connection.QuestAdventure != p.State))
		{
			return;
		}
		PvfSeonDungeon.Cell target = new PvfSeonDungeon.Cell(body[0], body[1]);
		int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => OculusBattle.Cell(r) == target);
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
		if ((object)runs.Execute(owner, battle.RunId, key, body, Clock.GetUtcNow(), (OculusRun next) =>
		{
			if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, target.X, target.Y, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Oculus floor/door unavailable");
			}
			return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null)
		{
			await adventure.MoveOculusAsync(battle, num, (num5 < 0) ? ((byte?)null) : new byte?((byte)num5), MoveMapCn115.Placement(body), ct);
		}
	}

	private async Task Retreat(GameConnectionState c, Cn115PartyDirectory.Snapshot party, OculusRun run, ushort opcode, CancellationToken ct)
	{
		if (c.Session.SelectedCharacterId != run.Leader || adventure == null)
		{
			return;
		}
		if (run.State == OculusRun.RunState.Fighting)
		{
			OculusBattle oculusBattle = c.QuestAdventure?.Oculus;
			if (oculusBattle == null || oculusBattle.RunId != party.RunId || oculusBattle.Attempt != run.Attempt)
			{
				return;
			}
			string text = $"retreat:{run.Attempt}";
			if ((object)runs.Execute(Owner(c), oculusBattle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (OculusRun next) =>
			{
				if (!next.Suspend(run.Leader, c.ConnectionId, run.Attempt, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Oculus retreat changed");
				}
				return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
		}
		else if (run.State != OculusRun.RunState.Suspended)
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
		if (party.Options.Mode == 5)
		{
			return catalog.Modes.ContainsKey(party.Options.ModeValue);
		}
		return false;
	}

	internal PvfSeonDungeon.Area WaitingArea(uint dungeon)
	{
		return catalog.Modes.Values.Single((PvfOculusCatalog.Mode m) => m.Dungeon == dungeon).Waiting;
	}

	public bool AllowsShop(GameConnectionState c, uint npc)
	{
		OculusBattle oculusBattle = c.QuestAdventure?.Oculus;
		if (oculusBattle == null)
		{
			return !catalog.Modes.Values.Any((PvfOculusCatalog.Mode m) => m.ShopNpc == npc);
		}
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (questAdventure != null && questAdventure.Loaded)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long actor = accountId.GetValueOrDefault();
					OculusRun run = runs.Find(new SpecialDungeonOwner(valueOrDefault, actor), oculusBattle.RunId, Clock.GetUtcNow());
					if (run != null && run.State == OculusRun.RunState.Fighting && run.Owns(valueOrDefault, actor, c.ConnectionId) && run.Attempt == oculusBattle.Attempt)
					{
						DateTimeOffset? deadline = run.Deadline;
						DateTimeOffset utcNow = Clock.GetUtcNow();
						if (deadline.HasValue && deadline.GetValueOrDefault() > utcNow && !run.Members.Single((OculusRun.Member m) => m.Character == actor).Dead && questAdventure.Room == run.Encounter.Room && run.Encounter.Cleared && run.Mode.ShopNpc == npc && run.Board.ShopOpen)
						{
							return run.Board.Encounters.Any((OculusBoard.Encounter e) => e.Cell == run.Encounter.Cell && e.Monster == run.Mode.ShopMonster);
						}
					}
					return false;
				}
			}
		}
		return false;
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState state = c.QuestAdventure;
		if (state != null)
		{
			OculusBattle battle = state.Oculus;
			if (battle != null && state.Loaded)
			{
				return runs.PrepareBattleUse(Owner(c), battle.RunId, Clock.GetUtcNow(), (OculusRun run) =>
				{
					if (run.Owns(Owner(c).Account, Owner(c).Character, c.ConnectionId) && run.Attempt == battle.Attempt)
					{
						DateTimeOffset? deadline = run.Deadline;
						DateTimeOffset utcNow = Clock.GetUtcNow();
						if (deadline.HasValue && deadline.GetValueOrDefault() > utcNow && run.Encounter.Room == state.Room)
						{
							return !run.Members.Single((OculusRun.Member m) => m.Character == Owner(c).Character).Dead;
						}
					}
					return false;
				});
			}
		}
		throw new InvalidDataException("Oculus potion requires a loaded room");
	}

	public void ValidateRecruitment(GameConnectionState c, PartyCn115.CreateRequest request)
	{
		if (request.Mode != 5)
		{
			return;
		}
		if ((Channel == null || Channel.Matches(c)) && catalog.Modes.TryGetValue(request.ModeValue, out PvfOculusCatalog.Mode value) && request.Capacity <= ((value.Id == 2) ? 1 : 4) && c.QuestTownId == value.Recruiting.Town && (c.QuestTownArea == value.Recruiting.Index || c.QuestTownArea == value.Waiting.Index))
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
					if ((object)characterRecord != null && characterRecord.TutorialCompleted && characterRecord.Level >= value.Level && (value.RequiredQuest <= 0 || characters.CompletedQuests(valueOrDefault, valueOrDefault2).Contains(checked((ushort)value.RequiredQuest))))
					{
						return;
					}
				}
			}
		}
		throw new InvalidDataException("Oculus recruitment mode/town/quest is unavailable");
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
		Awards = new Cn115OculusAwards(catalog, runs, storage, rewards);
	}

	public void Attach(Cn115QuestAdventure engine, Cn115ContentRewards? rewards = null)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Oculus already attached");
		}
		adventure = engine;
		engine.Oculus = this;
		engine.Fatigue = fatigue;
		if (rewards != null)
		{
			AttachRewards(rewards);
		}
		if (Awards != null)
		{
			Awards.OrdinaryClearGold = engine.OculusClearGold;
			Awards.ClearExperience = engine.OculusClearExperience;
		}
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private OculusRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		OculusRun oculusRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (oculusRun == null || !oculusRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Oculus owner changed");
		}
		return oculusRun;
	}

	private SpecialDungeonEconomy[] Admission(Cn115PartyDirectory.Snapshot party, OculusRun run, DateTimeOffset now, bool initial)
	{
		PvfOculusCatalog.Mode mode = run.Mode;
		if (!Matches(party) || party.Options.ModeValue != mode.Id || party.Members.Length < ((!initial) ? 1 : mode.MinimumMembers) || party.Members.Length > ((mode.Id == 2) ? 1 : 4) || !party.Members.Select((Cn115PartyDirectory.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat)).ToHashSet().SetEquals(from m in run.Members
			where !m.Expired
			select (Account: m.Account, Character: m.Character, Seat: m.Seat)))
		{
			throw new InvalidDataException("Invalid Oculus roster/mode");
		}
		List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
		Cn115PartyDirectory.Member[] members = party.Members;
		int num = 0;
		checked
		{
			while (num < members.Length)
			{
				Cn115PartyDirectory.Member member = members[num];
				GameConnectionState connection = member.Connection;
				CharacterRecord characterRecord = characters.Find(member.Account, member.Character);
				if (connection != null && (object)characterRecord != null && characterRecord.TutorialCompleted && characterRecord.Level >= mode.Level && !connection.Disconnected.IsCancellationRequested && (Channel == null || Channel.Matches(connection)) && connection.Session.State == SessionState.CharacterSelected && connection.Session.AccountId == member.Account && connection.Session.SelectedCharacterId == member.Character)
				{
					byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && run.Owns(member.Account, member.Character, connection.ConnectionId) && connection.QuestAdventure == null && !connection.QuestDungeonMenu && (!connection.SceneEntrySent || connection.TutorialReturnSent) && connection.QuestTownId == mode.Waiting.Town && connection.QuestTownArea == mode.Waiting.Index && (mode.RequiredQuest <= 0 || characters.CompletedQuests(member.Account, member.Character).Contains((ushort)mode.RequiredQuest)))
					{
						if (initial)
						{
							CharacterFatigueConsumption characterFatigueConsumption = fatigue.Quote(member.Account, member.Character, (ushort)mode.Fatigue, now);
							if ((object)characterFatigueConsumption == null)
							{
								throw new InvalidDataException("Oculus fatigue exhausted");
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
						num = unchecked(num + 1);
						continue;
					}
				}
				throw new InvalidDataException("Oculus member is not eligible in its waiting area");
			}
			return list.ToArray();
		}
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
				throw new InvalidDataException("Oculus start is unavailable");
			}
			SpecialDungeonOwner owner = Owner(c);
			DateTimeOffset now = Clock.GetUtcNow();
			string text = party.RunId;
			OculusRun oculusRun;
			if (text == null)
			{
				oculusRun = new OculusRun(catalog, party.Options.ModeValue, template(party.Options.ModeValue), owner.Character, party.Members.Select((Cn115PartyDirectory.Member m) => new OculusRun.Member(m.Account, m.Character, m.Connection?.ConnectionId ?? 0, m.Seat)).ToArray(), Random.Shared)
				{
					Recruitment = new LegionRun.RecruitmentState(party.Server, party.Channel, party.Options)
				};
				Admission(party, oculusRun, now, initial: true);
				string text2 = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)runs.Create(owner, oculusRun, text2, Encoding.UTF8.GetBytes(text2), new byte[1] { 1 }, now) == null)
				{
					throw new InvalidDataException("Oculus recruitment conflict");
				}
				text = oculusRun.Id.ToString("N");
				party = parties.BindRun(c, text);
			}
			else
			{
				oculusRun = OwnedRun(c, text);
			}
			OculusRun.RunState state = oculusRun.State;
			if (((state == OculusRun.RunState.Ready || state == OculusRun.RunState.Suspended) ? 1 : 0) != 0)
			{
				SpecialDungeonEconomy[] admissionPayment = Admission(party, oculusRun, now, oculusRun.State == OculusRun.RunState.Ready);
				string text3 = $"start:{oculusRun.Attempt}";
				if ((object)runs.Execute(owner, text, text3, Encoding.UTF8.GetBytes(text3), now, (OculusRun next) =>
				{
					if (!((next.State == OculusRun.RunState.Ready) ? next.Start(owner.Character, now) : next.Resume(owner.Character, now)))
					{
						throw new InvalidDataException("Oculus countdown/retry changed");
					}
					return new OculusRunStore.Transition(new byte[1] { 1 }, admissionPayment);
				}) == null)
				{
					throw new InvalidDataException("Oculus start conflict");
				}
			}
			else
			{
				state = oculusRun.State;
				if ((uint)(state - 1) > 1u)
				{
					throw new InvalidDataException("Oculus already ended");
				}
			}
			await Send(c, 1, 1737, new byte[1] { 1 }, ct);
			await AdvanceAsync(party, ct);
			StartTimer();
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "OCULUS", "C1737 rejected: " + ex.Message, c.ConnectionId);
			await Send(c, 1, 1737, LegionCommandCn115.Failure(StartFailureCode), ct);
		}
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 Oculus {category}/{opcode}", ct);
	}

	public Task<bool> HandleLeaveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 13)
		{
			return Task.FromResult(Owns(c));
		}
		return LeaveCampAsync(c, ct);
	}

	private async Task<bool> LeaveCampAsync(GameConnectionState c, CancellationToken ct)
	{
		if (!Owns(c))
		{
			return false;
		}
		long? accountId = c.Session.AccountId;
		long valueOrDefault;
		long actor;
		(long, long) key;
		Cn115PartyDirectory.Snapshot party;
		OculusBattle.Participant participant;
		string runId;
		OculusRun oculusRun;
		int num;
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
						oculusRun = OwnedRun(c, runId);
						participant = battles.GetValueOrDefault(runId)?.Members.SingleOrDefault((OculusBattle.Participant p) => p.Connection == c);
						if ((object)participant != null)
						{
							QuestAdventureState state = participant.State;
							if (state != null && !state.Loaded)
							{
								num = ((c.QuestAdventure == participant.State) ? 1 : 0);
								goto IL_027f;
							}
						}
						num = 0;
						goto IL_027f;
					}
					if (c.QuestAdventure != null || !InCamp(c, catalog.Modes[party.Options.ModeValue]))
					{
						return true;
					}
					parties.Leave(c);
					goto IL_0338;
				}
			}
		}
		return true;
		IL_027f:
		bool pendingLoad = (byte)num != 0;
		if ((c.QuestAdventure != null && !pendingLoad) || (oculusRun.State == OculusRun.RunState.Result && !oculusRun.Acknowledgements.Contains(actor)))
		{
			return true;
		}
		string text = $"leave:{actor}";
		if ((object)runs.Execute(new SpecialDungeonOwner(valueOrDefault, actor), runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (OculusRun next) =>
		{
			if (!next.LeaveCamp(actor, c.ConnectionId, Clock.GetUtcNow(), pendingLoad))
			{
				throw new InvalidDataException("Oculus departure changed");
			}
			return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return true;
		}
		goto IL_0338;
		IL_0338:
		departures[key] = new Departure(party, party.Members.Single((Cn115PartyDirectory.Member m) => m.Character == actor), participant);
		StartTimer();
		await RetryDepartures(ct);
		if (party.RunId != null)
		{
			await AdvanceAsync(party, ct);
		}
		return true;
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
					OculusBattle.Participant battle = d.Battle;
					if ((object)battle != null)
					{
						await adventure.ReturnOculusAsync(battle, acknowledge: false, ct);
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
					PvfSeonDungeon.Area recruiting = catalog.Modes[d.Party.Options.ModeValue].Recruiting;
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
				log.Write(ProtocolLogLevel.Warn, "OCULUS", "Departure retained: " + ex.Message, c.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyDepartureRecoveryR77.IsDisconnectedRecipient(ex2, c, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "OCULUS", "Departure retained: " + ex2.Message, c.ConnectionId);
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
		PvfOculusCatalog.Mode mode = catalog.Modes[snapshot.Options.ModeValue];
		if (frame.Length == 13 && c.Session.State == SessionState.CharacterSelected)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && snapshot.Leader == c.Session.SelectedCharacterId && c.QuestAdventure == null && c.QuestTownId == mode.Waiting.Town && c.QuestTownArea == mode.Waiting.Index)
			{
				string runId = snapshot.RunId;
				if (runId != null)
				{
					OculusRun run = OwnedRun(c, runId);
					if (!run.Closed)
					{
						string text = $"abandon:{run.Attempt}";
						if ((object)runs.Execute(Owner(c), runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (OculusRun next) =>
						{
							if (!next.Abandon(run.Leader))
							{
								throw new InvalidDataException("Oculus cannot abandon after success");
							}
							return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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

	private OculusRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		OculusBattle oculusBattle = state.Oculus ?? throw new InvalidDataException("Missing oculus scene");
		OculusRun oculusRun = OwnedRun(c, oculusBattle.RunId);
		if (oculusRun.State != OculusRun.RunState.Fighting || oculusRun.Deadline <= Clock.GetUtcNow() || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || oculusRun.Attempt != oculusBattle.Attempt || state.Room != oculusRun.Encounter.Room || !oculusBattle.Members.Any((OculusBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("Oculus life belongs to another scene");
		}
		return oculusRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		OculusRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Oculus death is not owned");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.Oculus.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (OculusRun next) =>
		{
			if (!next.Die(owner.Character, c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Oculus death generation changed");
			}
			return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Oculus death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		OculusRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Oculus revive is not owned");
		}
		return runs.PrepareBattleUse(owner, state.Oculus.RunId, Clock.GetUtcNow(), (OculusRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, c.ConnectionId, run.Attempt, death.Generation, Clock.GetUtcNow()));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		OculusRun run = OwnedScene(c, state);
		foreach (OculusBattle.Participant item in state.Oculus.Members.Where((OculusBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await PublishLife(run, item, force: false, ct);
		}
	}

	private async Task PublishLife(OculusRun run, OculusBattle.Participant recipient, bool force, CancellationToken ct)
	{
		if (!recipient.State.Loaded || !run.Owns(recipient.Account, recipient.Character, recipient.Connection.ConnectionId))
		{
			return;
		}
		foreach (OculusRun.Member item in run.Members.Where((OculusRun.Member m) => !m.Expired && m.LifeGeneration > 0))
		{
			DungeonCharacterLife life = new DungeonCharacterLife(item.Character, item.LifeGeneration, item.Dead && run.State != OculusRun.RunState.Result, item.X, item.Y);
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
					log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed life retained: " + ex.Message, recipient.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyLifeProjectionR70.IsDisconnectedRecipient(ex2, recipient.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed life retained: " + ex2.Message, recipient.Connection.ConnectionId);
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
			throw new InvalidOperationException("Oculus composition incomplete");
		}
		OculusRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (OculusRun oculusRun in array)
		{
			LegionRun.RecruitmentState recruitmentState = oculusRun.Recruitment ?? throw new InvalidDataException("Missing Oculus recruitment");
			OculusRun.Member member = oculusRun.Members.First();
			parties.RestoreDormantRun(oculusRun.Id.ToString("N"), new Cn115PartyDirectory.SavedMember(member.Account, member.Character, member.Seat), recruitmentState.Server, recruitmentState.Channel, oculusRun.Leader, recruitmentState.Options, (from m in oculusRun.Members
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
		OculusRun run = runs.Find(owner, id, now);
		if (run == null)
		{
			return;
		}
		if (!run.Closed)
		{
			OculusRun oculusRun = OculusRun.Restore(catalog, template(run.Mode.Id), run.Capture(), now, disconnect: false);
			oculusRun.Advance(now);
			bool flag = run.State == OculusRun.RunState.Countdown && oculusRun.State == OculusRun.RunState.Fighting;
			if (!((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(run.Capture()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(oculusRun.Capture())))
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
						log.Write(ProtocolLogLevel.Warn, "OCULUS", "Unpaid countdown cancelled: " + ex.Message, 0L);
					}
				}
				string text = $"advance:{counters.Find(owner.Account, owner.Character, id).Revision}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (OculusRun next) =>
				{
					if (rejected)
					{
						if (!next.Abandon(next.Leader))
						{
							throw new InvalidDataException("Oculus cancellation changed");
						}
					}
					else
					{
						next.Advance(now);
					}
					return new OculusRunStore.Transition(new byte[1] { 1 }, payment);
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
		if (battles.TryGetValue(id, out OculusBattle battle))
		{
			battle.Roster.RemoveAll((OculusBattle.Participant participant) => !run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId));
		}
		OculusRun.RunState state = run.State;
		if (((state == OculusRun.RunState.Fighting || (uint)(state - 4) <= 1u) ? 1 : 0) != 0)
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
					battle = adventure.PrepareOculus(party with
					{
						Members = array
					}, run.Encounter.Scene.Profile, run, this);
					battles[id] = battle;
					if (run.State == OculusRun.RunState.Fighting)
					{
						returned.RemoveWhere(((string Run, long Connection, long Character) k) => k.Run == id);
					}
				}
				Cn115PartyDirectory.Member[] array2 = array;
				foreach (Cn115PartyDirectory.Member member in array2)
				{
					Cn115QuestAdventure.RebindOculus(battle, member, run);
				}
				Cn115QuestAdventure.RefreshOculus(battle, run);
				foreach (OculusBattle.Participant p in battle.Members.Where((OculusBattle.Participant participant) => !run.Acknowledgements.Contains(participant.Character)))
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
							await adventure.EnterOculusAsync(p, run, ct);
						}
						else if (!p.RoomSent)
						{
							await adventure.SendOculusRoomAsync(p, full: true, ct);
						}
						if (p.State.Loaded)
						{
							await PublishLife(run, p, force: false, ct);
						}
					}
					catch (IOException ex2)
					{
						log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed entry retained: " + ex2.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex3) when (Cn110PartyEntryProjectionR71.IsDisconnectedRecipient(ex3, p.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed entry retained: " + ex3.Message, p.Connection.ConnectionId);
					}
				}
			}
		}
		if (run.State == OculusRun.RunState.Succeeded && Awards.Complete(owner, id, period(run.StartedAt.Value), now, Random.Shared, RewardCondition))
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
		if (run.State == OculusRun.RunState.Result && battle != null)
		{
			foreach (OculusBattle.Participant p2 in battle.Members.Where((OculusBattle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId) && !run.Acknowledgements.Contains(participant.Character)))
			{
				(string id, long ConnectionId) key = (id: id, ConnectionId: p2.Connection.ConnectionId);
				if (!p2.State.Loaded || resultViews.Contains(key))
				{
					continue;
				}
				try
				{
					OculusRun.ExperienceTotal experienceTotal = run.Experience(p2.Character);
					if (await adventure.PresentPartyMovieResult(p2.Connection, p2.State, p2.Account, p2.Character, p2.Delivery, Clock, catalog.MovieSeconds, run.FinishedMovie(p2.Character), () => inventory.SendBagsAsync(p2.Connection, characters.Find(p2.Account, p2.Character), ct), () => Awards.View(run, Convert.FromHexString(battle.Profile.RewardsHex), experienceTotal.Kills, experienceTotal.Boss), ct))
					{
						p2.State.Settled = true;
						await adventure.NotifyCn110ContentCompletionAsync(p2.Connection, p2.Account, p2.Character, p2.State, "oculus", ct);
						resultViews.Add(key);
					}
				}
				catch (IOException ex4)
				{
					log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed cards retained: " + ex4.Message, p2.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex5) when (Cn110PartySettlementProjectionR74.IsDisconnectedRecipient(ex5, p2.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed cards retained: " + ex5.Message, p2.Connection.ConnectionId);
				}
			}
		}
		bool delivered = await PublishState(run, ct);
		await PublishQuests(run, ct);
		if (battle != null)
		{
			foreach (OculusBattle.Participant p in battle.Members.Where((OculusBattle.Participant participant) =>
			{
				bool flag2 = run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId);
				if (flag2)
				{
					OculusRun.RunState state3 = run.State;
					flag2 = state3 == OculusRun.RunState.Suspended || (uint)(state3 - 6) <= 1u || run.Acknowledgements.Contains(participant.Character);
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
					await adventure.ReturnOculusAsync(p, acknowledge: false, ct);
					returned.Add((id, p.Connection.ConnectionId, p.Character));
				}
				catch (IOException ex6)
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed return retained: " + ex6.Message, p.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex7) when (Cn110PartyReturnRetentionR72.IsDisconnectedRecipient(ex7, p.Connection, ct))
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "OCULUS", "Committed return retained: " + ex7.Message, p.Connection.ConnectionId);
				}
			}
		}
		OculusRun.RunState state2 = run.State;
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
					if (await adventure.RestoreMovieWaitingRoom(member2, run.Mode.Recruiting.Town, WaitingArea((uint)run.Mode.Dungeon), ct))
					{
						returned.Add(key2);
					}
				}
				catch (IOException ex8)
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "Oculus", "Waiting room recovery retained: " + ex8.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex9) when (Cn110PartyReturnRetentionR72.IsDisconnectedRecipient(ex9, c, ct))
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "Oculus", "Waiting room recovery retained: " + ex9.Message, c.ConnectionId);
				}
			}
		}
		if (!(run.Closed & delivered))
		{
			return;
		}
		parties.ReleaseRun(id, disband: false);
		battles.Remove(id);
		(string, long)[] array3 = stateViews.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key3 in array3)
		{
			stateViews.Remove(key3);
		}
		(string, long)[] array4 = projected.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key4 in array4)
		{
			projected.Remove(key4);
			stateViews.Remove(key4);
		}
		resultViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		admissionViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		returned.RemoveWhere(((string Run, long Connection, long Character) k) => k.Run == id);
		pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		(string, int, int)[] array5 = pendingLoot.Keys.Where(((string Run, int Room, int Slot) k) => k.Run == id).ToArray();
		foreach ((string, int, int) key5 in array5)
		{
			pendingLoot.Remove(key5);
		}
		(string, long, long, long)[] array6 = lifeViews.Keys.Where(((string Run, long Attempt, long Connection, long Character) k) => k.Run == id).ToArray();
		foreach ((string, long, long, long) key6 in array6)
		{
			lifeViews.Remove(key6);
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

	internal async Task Fields(GameConnectionState c, OculusRun run, CancellationToken ct, bool enteringRoom = false)
	{
		if (enteringRoom)
		{
			await SendEntranceImage(c, ct);
		}
		await Send(c, 0, 1762, Cn115OculusState.Grid(run), ct);
		await SendOculusState(c, run, ct);
	}

	private async Task<bool> PublishState(OculusRun run, CancellationToken ct)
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
				if (questAdventure == null || questAdventure.Oculus == null || !questAdventure.Loaded)
				{
					continue;
				}
			}
			OculusBattle oculusBattle = c.QuestAdventure?.Oculus;
			if (oculusBattle != null && (oculusBattle.RunId != id || oculusBattle.Attempt != run.Attempt))
			{
				continue;
			}
			byte[] counts = Cn115OculusState.Counts(catalog, counters, new SpecialDungeonOwner(member.Account, member.Character), period(Clock.GetUtcNow()), NativeAdditionalCounters, GuideImage?.Invoke(new SpecialDungeonOwner(member.Account, member.Character)) ?? 0, runs.Access);
			byte[] array2 = counts;
			byte[] array3 = Cn115OculusState.Grid(run);
			byte[] array4 = Cn115OculusState.State(run, Clock.GetUtcNow(), resultViews.Contains((id, c.ConnectionId)));
			int num = 0;
			byte[] array5 = new byte[array2.Length + array3.Length + array4.Length];
			ReadOnlySpan<byte> readOnlySpan = new ReadOnlySpan<byte>(array2);
			readOnlySpan.CopyTo(new Span<byte>(array5).Slice(num, readOnlySpan.Length));
			num += readOnlySpan.Length;
			ReadOnlySpan<byte> readOnlySpan2 = new ReadOnlySpan<byte>(array3);
			readOnlySpan2.CopyTo(new Span<byte>(array5).Slice(num, readOnlySpan2.Length));
			num += readOnlySpan2.Length;
			ReadOnlySpan<byte> readOnlySpan3 = new ReadOnlySpan<byte>(array4);
			readOnlySpan3.CopyTo(new Span<byte>(array5).Slice(num, readOnlySpan3.Length));
			_ = readOnlySpan3.Length;
			byte[] body = array5;
			try
			{
				await SendTimeItemCountsAsync(c, ct);
				if (!projected.TryGetValue((id, c.ConnectionId), out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
				{
					await Send(c, 0, 1761, counts, ct);
					await Fields(c, run, ct);
					projected[(id, c.ConnectionId)] = body;
				}
			}
			catch (IOException ex)
			{
				delivered = false;
				log.Write(ProtocolLogLevel.Warn, "OCULUS", "State retained: " + ex.Message, c.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartySettlementProjectionR74.IsDisconnectedRecipient(ex2, c, ct))
			{
				delivered = false;
				log.Write(ProtocolLogLevel.Warn, "OCULUS", "State retained: " + ex2.Message, c.ConnectionId);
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
			OculusRun oculusRun = runs.Find(actor, item.RunId, now);
			if (oculusRun == null || oculusRun.Closed)
			{
				await AdvanceAsync(item, ct);
				continue;
			}
			foreach (OculusRun.Member m in oculusRun.Members.Where((OculusRun.Member member2) => !member2.Expired && !member2.DisconnectedAt.HasValue))
			{
				GameConnectionState gameConnectionState = item.Members.SingleOrDefault((Cn115PartyDirectory.Member p) => p.Character == m.Character)?.Connection;
				if (gameConnectionState == null || gameConnectionState.ConnectionId != m.Connection || gameConnectionState.Disconnected.IsCancellationRequested || gameConnectionState.Session.State != SessionState.CharacterSelected || gameConnectionState.Session.AccountId != m.Account || gameConnectionState.Session.SelectedCharacterId != m.Character)
				{
					string text = $"disconnect:{process}:{m.Character}:{m.Connection}";
					if ((object)runs.Execute(actor, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (OculusRun next) =>
					{
						if (!next.Disconnect(m.Character, m.Connection, now))
						{
							throw new InvalidDataException("Oculus disconnect changed");
						}
						return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						throw new InvalidDataException("Oculus disconnect conflict");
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
		await SendTimeItemCountsAsync(connection, ct);
		await RecruitmentAsync(connection, ct);
		ActiveSpecialDungeon activeSpecialDungeon = counters.FindActive(account, character, activeRuns);
		if (activeSpecialDungeon?.Content != "oculus")
		{
			return;
		}
		SpecialDungeonOwner actor2 = new SpecialDungeonOwner(account, character);
		OculusRun oculusRun2 = runs.Find(actor2, activeSpecialDungeon.RunId, now);
		if (oculusRun2.Closed)
		{
			return;
		}
		LegionRun.RecruitmentState recruitment = oculusRun2.Recruitment;
		if ((object)recruitment == null || recruitment.Server != connection.Cn115ServerNo || recruitment.Channel != connection.Cn115ChannelNo || connection.QuestTownId != oculusRun2.Mode.Recruiting.Town)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(connection);
		if (oculusRun2.Owns(account, character, connection.ConnectionId) && snapshot?.RunId == activeSpecialDungeon.RunId)
		{
			await AdvanceAsync(snapshot, ct);
			return;
		}
		if ((object)snapshot != null && snapshot.RunId != activeSpecialDungeon.RunId)
		{
			throw new InvalidDataException("Oculus recovery conflicts with recruitment");
		}
		OculusRun.Member member = oculusRun2.Members.Single((OculusRun.Member member2) => member2.Account == account && member2.Character == character);
		if (!member.Expired && member.DisconnectedAt.HasValue)
		{
			Cn115PartyDirectory.Snapshot restored = parties.RestoreRun(connection, activeSpecialDungeon.RunId, recruitment.Server, recruitment.Channel, oculusRun2.Leader, recruitment.Options, (from member2 in oculusRun2.Members
				where !member2.Expired
				select new Cn115PartyDirectory.SavedMember(member2.Account, member2.Character, member2.Seat)).ToArray());
			string text2 = $"reconnect:{process}:{character}:{connection.ConnectionId}:{member.DisconnectedAt.Value.UtcTicks}";
			if ((object)runs.Execute(actor2, activeSpecialDungeon.RunId, text2, Encoding.UTF8.GetBytes(text2), now, (OculusRun next) =>
			{
				if (!next.Reconnect(account, character, connection.ConnectionId, now))
				{
					throw new InvalidDataException("Oculus reconnect expired");
				}
				return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Oculus reconnect conflict");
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
		if (adventure == null || !catalog.Modes.Values.Any((PvfOculusCatalog.Mode m) => c.QuestTownId == m.Recruiting.Town))
		{
			return;
		}
		SpecialDungeonOwner owner = Owner(c);
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot != null && Matches(snapshot))
		{
			PvfOculusCatalog.Mode mode = catalog.Modes[snapshot.Options.ModeValue];
			if (c.QuestTownArea == mode.Recruiting.Index)
			{
				await adventure.ReturnLegionCampAsync(snapshot.Members.Single((Cn115PartyDirectory.Member m) => m.Connection == c), new PvfLegionCatalog.Area(mode.Waiting.Town, mode.Waiting.Index, mode.Waiting.X, mode.Waiting.Y), ct);
			}
		}
		byte[] counts = Cn115OculusState.Counts(catalog, counters, owner, period(Clock.GetUtcNow()), NativeAdditionalCounters, GuideImage?.Invoke(owner) ?? 0, runs.Access);
		(long ConnectionId, long Character) key = (ConnectionId: c.ConnectionId, Character: owner.Character);
		if (!entranceViews.TryGetValue(key, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)counts))
		{
			await Send(c, 0, 1761, counts, ct);
			entranceViews[key] = counts;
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
						catch (Exception ex) when (!(ex is OperationCanceledException && stopping.IsCancellationRequested))
						{
							log.Write(ProtocolLogLevel.Warn, "OCULUS", "Timer retained " + party.RunId + ": " + ex.Message, 0L);
						}
					}
				}
				catch (Exception ex) when (!(ex is OperationCanceledException && stopping.IsCancellationRequested))
				{
					log.Write(ProtocolLogLevel.Error, "OCULUS", "Timer tick failed: " + ex.Message, 0L);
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
			log.Write(ProtocolLogLevel.Error, "OCULUS", "Timer loop terminated unexpectedly: " + ex.Message, 0L);
		}
		finally
		{
			timerLoop = null;
		}
	}

	public async ValueTask DisposeAsync()
	{
		await stopping.CancelAsync();
		Task? loop = timerLoop;
		if (loop != null)
		{
			await loop;
		}
		stopping.Dispose();
	}

	public void AttachGroundRewards(PvfSpecialGroundDrops drops, Cn115ContentRewards rewards, Func<uint, bool> isRecipe, Func<uint, PvfContentRewardRecipe> recipe)
	{
		if (!catalog.Modes.Values.Any((PvfOculusCatalog.Mode m) => m.Dungeon == drops.Dungeon))
		{
			throw new InvalidDataException("Different Oculus drop dungeon");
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

	private OculusRun.GroundDrop[] RollLoot(OculusRun run, OculusBattle battle, int room, int slot, byte[] record)
	{
		if (battle.Profile.DisableDrop)
		{
			return Array.Empty<OculusRun.GroundDrop>();
		}
		(string, int, int) key = (battle.RunId, room, slot);
		if (pendingLoot.TryGetValue(key, out OculusRun.GroundDrop[] value))
		{
			return value;
		}
		List<OculusRun.GroundDrop> list = new List<OculusRun.GroundDrop>();
		uint num = Math.Max(1u, Math.Max(checked(run.GroundDrops.Select((OculusRun.GroundDrop d) => d.Key).DefaultIfEmpty(0u).Max() + 1), battle.Members.Max((OculusBattle.Participant m) => m.Connection.NextOrdinaryDrop)));
		foreach (OculusBattle.Participant item in battle.Members.Where((OculusBattle.Participant p) => p.State.Loaded && p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			byte[][] array = RollGroundCores(battle.Profile, record);
			foreach (byte[] core in array)
			{
				if (num == uint.MaxValue)
				{
					throw new InvalidDataException("Oculus ground object keys exhausted");
				}
				list.Add(new OculusRun.GroundDrop(item.Character, num++, room, slot, core));
			}
		}
		foreach (OculusBattle.Participant member in battle.Members)
		{
			member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, num);
		}
		return pendingLoot[key] = list.ToArray();
	}

	private Task SendLootDeath(OculusRun run, OculusBattle.Participant p, ushort actor, CancellationToken ct)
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

	private async Task PickLoot(GameConnectionState c, OculusRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		uint? key = DungeonDropCn115.PickupKey(body);
		OculusRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((OculusRun.GroundDrop d) => d.Key == key && d.Character == owner.Character && d.Room == run.Encounter.Room);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing oculus loot owner");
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
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, state.Oculus.RunId, c.ConnectionId, state.Oculus.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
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

	private async Task PublishQuests(OculusRun run, CancellationToken ct)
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
					await adventure.PublishOculusQuests(c, ct);
					pendingQuests.Remove((id, c.ConnectionId));
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "OCULUS", "Quest projection retained: " + ex.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyQuestProjectionR68.IsDisconnectedRecipient(ex2, c, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "OCULUS", "Quest projection retained: " + ex2.Message, c.ConnectionId);
				}
			}
		}
	}

	public async Task SendTimeItemCountsAsync(GameConnectionState c, CancellationToken ct)
	{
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
		long num = Clock.GetUtcNow().ToUnixTimeMilliseconds();
		List<ItemUseCountsCn115.Count> list = new List<ItemUseCountsCn115.Count>();
		if (fatigue.GmDrops?.Access.IgnoreItemPeriodLimits != true)
		{
			foreach (var (text2, num3) in storage.ItemUseCooldowns(valueOrDefault, character).OrderBy((KeyValuePair<string, long> r) => r.Key, StringComparer.Ordinal))
			{
				if (text2.StartsWith("daily-item:", StringComparison.Ordinal))
				{
					if (!uint.TryParse(text2.AsSpan(11), out var result))
					{
						throw new InvalidDataException("Invalid saved daily item identity");
					}
					list.Add(new ItemUseCountsCn115.Count(result, (num3 > num) ? ((byte)1) : ((byte)0)));
				}
			}
		}
		byte[] body = ItemUseCountsCn115.Snapshot(list, Array.Empty<ItemUseCountsCn115.Count>(), Array.Empty<ItemUseCountsCn115.Count>());
		(long, byte[])? itemUseCountsView = c.ItemUseCountsView;
		if (itemUseCountsView.HasValue)
		{
			(long, byte[]) valueOrDefault2 = itemUseCountsView.GetValueOrDefault();
			if (valueOrDefault2.Item1 == character && ((ReadOnlySpan<byte>)valueOrDefault2.Item2.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				return;
			}
		}
		await Send(c, 0, 528, body, ct);
		c.ItemUseCountsView = (character, body);
	}

	public async Task UseTimeItemAsync(GameConnectionState c, CharacterRecord character, EtcItemCn115.Request request, byte[] identity, ushort sequence, ushort failureCode, CancellationToken ct)
	{
		string key = $"oculus-time:{process}:{c.ConnectionId}:{sequence}";
		bool committed = false;
		byte[] body;
		try
		{
			if (request.Action != 192 || request.SourceSpace != 0 || request.SourceSlot < 0 || request.TargetSpace != 0 || request.TargetSlot != 0)
			{
				throw new InvalidDataException("Invalid Oculus time item target");
			}
			InventoryUseResult inventoryUseResult = storage.FindUse(character.AccountId, character.Id, key, identity);
			if ((object)inventoryUseResult != null)
			{
				body = inventoryUseResult.Response;
				goto IL_0566;
			}
			QuestAdventureState state = c.QuestAdventure;
			if (state != null)
			{
				OculusBattle battle = state.Oculus;
				if (battle != null && state.Loaded && battle.Preparation == this)
				{
					InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.SourceSpace, request.SourceSlot)) ?? throw new InvalidDataException("Missing Oculus time item");
					PvfOculusTimeItem.Rule rule = PvfOculusTimeItem.Read(TimeItemSource?.Invoke(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing time item script"), inventory.ItemsNeverExpire);
					DateTimeOffset now = Clock.GetUtcNow();
					PvfConsumableRules.Rule use = rule.Use;
					if (inventoryItemRecord.Item == use.Item && character.Level >= use.MinimumLevel && !Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, use.ExpirationLocal, now, inventory.ItemsNeverExpire))
					{
						if (use.Jobs.Length != 0 && !use.Jobs.Contains("[all]"))
						{
							string text = inventory.JobToken(character);
							if (text == null || !use.Jobs.Contains(text))
							{
								goto IL_056f;
							}
						}
						if (use.Dungeons.Contains(checked((int)state.Profile.Id)))
						{
							uint num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
							byte[] array = num switch
							{
								0u => throw new InvalidDataException("Empty time item"), 
								1u => null, 
								_ => inventoryItemRecord.State.ToArray(), 
							};
							if (array != null)
							{
								BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num - 1);
							}
							SpecialDungeonCheckpoint specialDungeon = runs.PrepareBattleUse(Owner(c), battle.RunId, now, (OculusRun run) => run.Owns(character.AccountId, character.Id, c.ConnectionId) && use.Dungeons.Contains(run.Mode.Dungeon) && run.UseTimeItem(character.Id, c.ConnectionId, battle.Attempt, state.Room, rule.Percentage, now));
							inventory.BuildBags(c, character);
							InventoryUseCooldown? cooldown = fatigue.GmDrops?.Access.IgnoreItemPeriodLimits == true
								? null
								: new InventoryUseCooldown($"daily-item:{inventoryItemRecord.Item}", now.ToUnixTimeMilliseconds(), fatigue.NextReset(now).ToUnixTimeMilliseconds());
							body = storage.UseOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, array, Array.Empty<InventoryGrant>(), EtcItemCn115.Result(request, 0), null, cooldown, null, 0L, null, null, null, null, null, specialDungeon, null, null, null, null, null, null, null, null, null, null, 0, null, null, null, 0)?.Response ?? throw new InvalidDataException("Time item daily limit or saved-state conflict");
							goto IL_0566;
						}
					}
					goto IL_056f;
				}
			}
			throw new InvalidDataException("Oculus time item requires a loaded owned battle");
			IL_056f:
			throw new InvalidDataException("Time item is unavailable in this mode");
			IL_0566:
			committed = true;
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "OCULUS", "Time item retained: " + ex.Message, c.ConnectionId);
			body = EtcItemCn115.Result(request, failureCode);
		}
		await Send(c, 1, 507, body, ct);
		await inventory.SendBagsAsync(c, character, ct);
		await SendTimeItemCountsAsync(c, ct);
		if (committed)
		{
			Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
			if ((object)snapshot != null)
			{
				await AdvanceAsync(snapshot, ct);
			}
		}
	}
}
