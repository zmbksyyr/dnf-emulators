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

public sealed class Cn115CastlePreparation(Cn115PartyDirectory parties, CastleRunStore runs, SqliteSpecialDungeonStore counters, PvfCastleCatalog rules, Func<byte, Random, PvfCastleProfile> scene, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115Inventory inventory, PvfContentStore stackables, Cn115Fatigue fatigue, IProtocolLog log) : IAsyncDisposable
{
	private sealed class Departure(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member member)
	{
		public Cn115PartyDirectory.Snapshot Party = party;

		public Cn115PartyDirectory.Member Member = member;

		public int Step;
	}

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, CastleBattle> battles = new Dictionary<string, CastleBattle>();

	private Cn115QuestAdventure? adventure;

	private readonly Dictionary<(long Connection, long Character), Departure> departures = new Dictionary<(long, long), Departure>();

	private readonly HashSet<string> dirtyRosters = new HashSet<string>();

	private readonly Dictionary<(string Run, long Connection), byte[]> explorationViews = new Dictionary<(string, long), byte[]>();

	private readonly Dictionary<(string Run, long Connection), Queue<(ushort Opcode, byte[] Body)>> attributeNotices = new Dictionary<(string, long), Queue<(ushort, byte[])>>();

	private readonly HashSet<(string Run, string Request)> queuedAttributes = new HashSet<(string, string)>();

	private readonly Dictionary<(string Run, long Attempt, long Connection, long Character), DungeonCharacterLife> lifeViews = new Dictionary<(string, long, long, long), DungeonCharacterLife>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timerLoop;

	private bool recovered;

	private readonly Dictionary<(string Run, long Connection), byte[]> projected = new Dictionary<(string, long), byte[]>();

	private readonly HashSet<(string Run, long Connection)> resultViews = new HashSet<(string, long)>();

	private readonly HashSet<(string Run, long Character)> returned = new HashSet<(string, long)>();

	private readonly HashSet<(string Run, long Connection)> admissionViews = new HashSet<(string, long)>();

	private readonly Dictionary<(string Run, PvfCastleCatalog.Cell Cell, int Slot), CastleRun.GroundDrop[]> pendingLoot = new Dictionary<(string, PvfCastleCatalog.Cell, int), CastleRun.GroundDrop[]>();

	private Cn115SpecialGroundRewards? groundRewards;

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public bool NeverExpire { get; set; }

	public ushort StartFailureCode { get; set; } = 1;

	public Cn115CastleAwards? Awards { get; private set; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; set; }

	public Cn115CastleRewardOptions RewardOptions { get; set; } = new Cn115CastleRewardOptions();

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; set; }

	public Random GroundRandom { get; set; } = Random.Shared;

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
					case 2009:
					case 2010:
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
						CastleRun run = OwnedRun(c, id);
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
							if (run.State == CastleRun.RunState.Suspended)
							{
								Admission(party, now, initial: false);
								string text3 = $"resume:{run.Attempt}";
								runs.Execute(owner, id, text3, Encoding.UTF8.GetBytes(text3), now, (CastleRun next) =>
								{
									if (!next.Resume(owner.Character, now))
									{
										throw new InvalidDataException("Castle retry is unavailable");
									}
									return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
								});
								await AdvanceAsync(party, ct);
							}
							return true;
						case 1646:
							if (frame.Length == 21 && Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false)[0] == 1 && run.State == CastleRun.RunState.Succeeded)
							{
								QuestAdventureState questAdventure = c.QuestAdventure;
								if (questAdventure != null)
								{
									CastleBattle castle2 = questAdventure.Castle;
									if (castle2 != null && questAdventure.Loaded && !(castle2.RunId != id) && castle2.Attempt == run.Attempt)
									{
										string text2 = $"movie:{run.Attempt}:{owner.Character}";
										runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, (CastleRun next) =>
										{
											if (!next.MovieFinished(owner.Character))
											{
												throw new InvalidDataException("Castle movie owner changed");
											}
											return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
							bool flag2 = opcode == 42 && frame.Length == 13 && run.State == CastleRun.RunState.Result;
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
								if (run.State != CastleRun.RunState.Result || !resultViews.Contains((id, c.ConnectionId)))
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
									if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (CastleRun next) =>
									{
										if (!next.Acknowledge(owner.Character))
										{
											throw new InvalidDataException("Castle result owner changed");
										}
										Cn115PartyDirectory.Member[] array5 = fanout;
										foreach (Cn115PartyDirectory.Member member3 in array5)
										{
											if (next.State == CastleRun.RunState.Result && !next.HasAcknowledged(member3.Character))
											{
												next.Acknowledge(member3.Character);
											}
										}
										return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
									}) == null)
									{
										return true;
									}
									try
									{
										if (!flag2)
										{
											goto IL_0a94;
										}
										CastleBattle castleBattle = c.QuestAdventure?.Castle;
										if (castleBattle == null)
										{
											goto IL_0a94;
										}
										CastleBattle.Participant participant = castleBattle.Members.SingleOrDefault((CastleBattle.Participant m) => m.Connection == c && m.State == c.QuestAdventure);
										if (participant != null)
										{
											await adventure.ReturnCastleAsync(participant, acknowledge: true, ct);
										}
										goto end_IL_09b7;
										IL_0a94:
										if (!flag2)
										{
											await adventure.AcknowledgeLegionResult(c, array2[0], array2[1], ct);
										}
										end_IL_09b7:;
									}
									catch (IOException ex)
									{
										log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed return ACK retained: " + ex.Message, c.ConnectionId);
									}
									catch (OperationCanceledException ex2) when (Cn110CommittedReturnAckR82.IsDisconnectedRecipient(ex2, c, ct))
									{
										log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed return ACK retained: " + ex2.Message, c.ConnectionId);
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
											log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed return ACK retained: " + ex3.Message, tc.ConnectionId);
										}
										catch (OperationCanceledException ex4) when (Cn110CommittedReturnAckR82.IsDisconnectedRecipient(ex4, tc, ct))
										{
											log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed return ACK retained: " + ex4.Message, tc.ConnectionId);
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
										await adventure.AcknowledgeCastleCardAsync(c, 71, ct);
									}
									else if ((flag && frame.Length == 13) || (opcode == 71 && frame.Length == 21 && ((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false).AsSpan()).IndexOfAnyExcept((byte)0) < 0))
									{
										await adventure.AcknowledgeCastleCardAsync(c, opcode, ct);
									}
									return true;
								}
							}
							flag = opcode == 37;
							if (flag)
							{
								flag = (uint)(run.State - 3) <= 1u;
							}
							bool flag3 = flag || run.State == CastleRun.RunState.Fighting;
							if (!flag3)
							{
								bool flag4 = opcode == 43 && !run.HasAcknowledged(owner.Character);
								if (flag4)
								{
									CastleRun.RunState state = run.State;
									bool flag5 = (uint)(state - 3) <= 1u;
									flag4 = flag5;
								}
								flag3 = flag4;
							}
							if (flag3 && (run.State != CastleRun.RunState.Fighting || !(run.Deadline <= now)))
							{
								QuestAdventureState state2 = c.QuestAdventure;
								if (state2 != null)
								{
									CastleBattle castle = state2.Castle;
									if (castle != null && !(castle.RunId != id) && castle.Attempt == run.Attempt && adventure != null && frame.Length >= 13)
									{
										CastleBattle.Participant member2 = castle.Members.SingleOrDefault((CastleBattle.Participant p) => p.Connection == c && p.State == state2);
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
											Cn115QuestAdventure.RefreshCastle(castle, run);
											await adventure.LoadCastleAsync(member2, ct);
											await PublishExploration(run, member2, force: true, ct);
											foreach (ushort item in state2.Dead)
											{
												await SendLootDeath(run, member2, item, ct);
											}
											await PublishLife(run, member2, force: true, ct);
											await AdvanceAsync(party, ct);
											return true;
										}
										if (!state2.Loaded || (run.Members.Single((CastleRun.Member m) => m.Character == owner.Character).Dead && run.State != CastleRun.RunState.Result) || CastleBattle.Cell(state2.CurrentRoom) != run.Position)
										{
											return true;
										}
										num = opcode;
										if ((uint)(num - 2009) <= 1u)
										{
											await AttributeRequest(c, run, frame, array4, opcode, ct);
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
						log.Write(ProtocolLogLevel.Warn, "CASTLE", $"C{opcode} rejected: {ex5.Message}", c.ConnectionId);
					}
					return true;
				}
			}
		}
		return false;
	}

	private async Task MonsterDied(GameConnectionState c, CastleRun run, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return;
		}
		CastleBattle battle = state.Castle;
		PvfCastleCatalog.Cell cell = CastleBattle.Cell(state.CurrentRoom);
		byte[] array = records[slot];
		if (run.ActorAlive(cell, slot))
		{
			CastleRun.GroundDrop[] drops = RollLoot(run, battle, cell, slot, array);
			SpecialDungeonOwner owner = Owner(c);
			string text = $"kill:{cell.X}:{cell.Y}:{slot}";
			uint monster = BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(8));
			if ((object)runs.Execute(owner, battle.RunId, text, Encoding.UTF8.GetBytes($"{text}:{monster}"), Clock.GetUtcNow(), (CastleRun next) =>
			{
				if (!next.Kill(owner.Character, run.Attempt, cell, slot, monster, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Castle actor ownership changed");
				}
				if (!battle.Profile.DisableDrop)
				{
					next.AddGroundDrops(cell, slot, drops);
				}
				return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			run = OwnedRun(c, battle.RunId);
			pendingLoot.Remove((battle.RunId, cell, slot));
		}
		Cn115QuestAdventure.RefreshCastle(battle, run);
		foreach (CastleBattle.Participant p in battle.Members.Where((CastleBattle.Participant participant) => participant.State.Loaded && participant.State.Room == state.Room && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			try
			{
				await SendLootDeath(run, p, actor, ct);
				await PublishExploration(run, p, force: false, ct);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed death retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyDeathFanoutR66.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed death retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
		await PublishState(run, ct);
	}

	private async Task Move(GameConnectionState c, CastleRun run, QuestAdventureState state, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		CastleBattle battle = state.Castle;
		SpecialDungeonOwner owner = Owner(c);
		string key = $"move:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		if ((object)counters.FindReceipt(owner.Account, owner.Character, battle.RunId, key, body) != null || owner.Character != run.Leader || battle.Members.Any((CastleBattle.Participant p) => !p.State.Loaded || p.State.Room != state.Room || p.Connection.QuestAdventure != p.State))
		{
			return;
		}
		PvfCastleCatalog.Cell target = new PvfCastleCatalog.Cell(body[0], body[1]);
		int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => CastleBattle.Cell(r) == target);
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
		bool flag = target.Y == 4 || run.Position.Y == 4;
		short sourceX = -1;
		short sourceY = -1;
		if (flag)
		{
			int num6 = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(2));
			int num7 = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(6));
			if (num6 >= 0 && num6 <= 32767 && num7 >= 0 && num7 <= 32767)
			{
				sourceX = (short)num6;
				sourceY = (short)num7;
			}
			CastleExploration.Visit visit = run.Exploration.Visit;
			PvfCastleCatalog.Destination obj = ((target.Y == 4) ? rules.Destinations.Single((PvfCastleCatalog.Destination d) => d.Cell == target) : null);
			short value = obj?.X ?? visit.ReturnX;
			short value2 = obj?.Y ?? visit.ReturnY;
			BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(6), value);
			BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(8), value2);
		}
		if ((object)runs.Execute(owner, battle.RunId, key, body, Clock.GetUtcNow(), (CastleRun next) =>
		{
			if (!next.Move(owner.Character, battle.Attempt, target, Clock.GetUtcNow(), sourceX, sourceY))
			{
				throw new InvalidDataException("Castle door/portal is unavailable");
			}
			return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null)
		{
			await adventure.MoveCastleAsync(battle, num, (flag || num5 < 0) ? ((byte?)null) : new byte?((byte)num5), array, ct);
		}
	}

	public bool Matches(Cn115PartyDirectory.Snapshot party)
	{
		return rules.Dungeon == party.Options.Info;
	}

	public void AttachRewards(Cn115ContentRewards rewards)
	{
		Awards = new Cn115CastleAwards(rules, runs, storage, rewards);
	}

	public void Attach(Cn115QuestAdventure engine, Cn115ContentRewards? rewards = null)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Castle engine already attached");
		}
		adventure = engine;
		if (rewards != null)
		{
			AttachRewards(rewards);
		}
		engine.Castle = this;
		engine.Fatigue = fatigue;
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private CastleRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		CastleRun castleRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (castleRun == null || !castleRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Missing owned castle run");
		}
		return castleRun;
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
		if (flag2 || !rules.Difficulties.Contains(party.Options.NativeByte5))
		{
			throw new InvalidDataException("Unregistered castle selection/difficulty");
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
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && connection.QuestAdventure == null && !connection.QuestDungeonMenu && (!connection.SceneEntrySent || connection.TutorialReturnSent) && connection.QuestTownId == rules.Waiting.Town && connection.QuestTownArea == rules.Waiting.Index && characterRecord.TutorialCompleted && characterRecord.Level >= rules.MinimumLevel && characters.CompletedQuests(member.Account, member.Character).Contains((ushort)rules.RequiredQuest) && (!initial || inventory.Fame(characterRecord) >= rules.Admission.MinimumFame(rules.Dungeon, party.Options.NativeByte5)))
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
								foreach (PvfHigherDungeonAdmission.Ticket item in from t in rules.Admission.Tickets("DESTROYED CASTLE OF DEAD", party.Options.NativeByte5)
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
								throw new InvalidDataException("Castle requires a current ticket and the full PVF fatigue cost");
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
				throw new InvalidDataException("Castle member is not eligible in the waiting area");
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
				throw new InvalidDataException("Castle start is unavailable");
			}
			DateTimeOffset now = Clock.GetUtcNow();
			SpecialDungeonOwner owner = Owner(c);
			string runId = party.RunId;
			if (runId != null)
			{
				CastleRun castleRun = OwnedRun(c, runId);
				if (castleRun.State == CastleRun.RunState.Suspended)
				{
					Admission(party, now, initial: false);
					string text = $"resume:{castleRun.Attempt}";
					if ((object)runs.Execute(owner, runId, text, Encoding.UTF8.GetBytes(text), now, (CastleRun next) =>
					{
						if (!next.Resume(owner.Character, now))
						{
							throw new InvalidDataException("Castle retry is unavailable");
						}
						return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						throw new InvalidDataException("Castle retry changed");
					}
				}
				else if ((uint)castleRun.State > 1u)
				{
					throw new InvalidDataException("Castle already ended");
				}
			}
			else
			{
				Admission(party, now, initial: true);
				CastleRun castleRun2 = new CastleRun(rules, scene(party.Options.NativeByte5, Random.Shared), owner.Character, party.Members.Select((Cn115PartyDirectory.Member m) => new CastleRun.Member(m.Account, m.Character, m.Connection.ConnectionId, m.Seat)).ToArray(), now, Random.Shared)
				{
					Recruitment = new CastleRun.RecruitmentState(party.Server, party.Channel, party.Options)
				};
				string text2 = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)runs.Create(owner, castleRun2, text2, Encoding.UTF8.GetBytes(text2), new byte[1] { 1 }) == null)
				{
					throw new InvalidDataException("Castle recruitment conflicted");
				}
				party = parties.BindRun(c, castleRun2.Id.ToString("N"));
			}
			await Send(c, 1, 2008, new byte[1] { 1 }, ct);
			await AdvanceAsync(party, ct);
			StartTimer();
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "CASTLE", "C2008 rejected: " + ex.Message, c.ConnectionId);
			await Send(c, 1, 2008, DestroyedCastleCn115.StartFailure(StartFailureCode, 0, new _003C_003Ez__ReadOnlyArray<int>(new int[4])), ct);
		}
	}

	private static async Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 1 : 0) != 0) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		await c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 castle {category}/{opcode}", ct);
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
			CastleRun castleRun = OwnedRun(c, runId);
			if (castleRun.State == CastleRun.RunState.Result && !resultViews.Contains((runId, c.ConnectionId)) && !castleRun.HasAcknowledged(character))
			{
				return;
			}
			bool flag;
			switch (castleRun.State)
			{
			case CastleRun.RunState.Countdown:
			case CastleRun.RunState.Suspended:
			case CastleRun.RunState.Result:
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
			if ((object)runs.Execute(new SpecialDungeonOwner(valueOrDefault, character), runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (CastleRun next) =>
			{
				if (!next.LeaveCamp(character, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Castle departure changed");
				}
				return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
				log.Write(ProtocolLogLevel.Warn, "CASTLE", "Departure retained: " + ex.Message, c.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110PartyDepartureRecoveryR77.IsDisconnectedRecipient(ex2, c, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "CASTLE", "Departure retained: " + ex2.Message, c.ConnectionId);
			}
		}
	}

	private async Task PublishExploration(CastleRun run, CastleBattle.Participant member, bool force, CancellationToken ct)
	{
		GameConnectionState c = member.Connection;
		if (!member.State.Loaded || !run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			return;
		}
		(string RunId, long ConnectionId) key = (RunId: member.State.Castle.RunId, ConnectionId: c.ConnectionId);
		if (attributeNotices.TryGetValue(key, out Queue<(ushort Opcode, byte[] Body)> notices))
		{
			(ushort, byte[]) result;
			while (notices.TryPeek(out result))
			{
				await Send(c, 0, result.Item1, result.Item2, ct);
				notices.Dequeue();
			}
		}
		byte[] grid = Cn115CastleState.Grid(run);
		byte[] effects = Cn115CastleState.Effects(run, rules);
		byte[][] array = run.Exploration.Held.Select((CastleExploration.Held h) => DestroyedCastleCn115.PickedUp(run.Members.Single((CastleRun.Member m) => m.Character == h.Character).Seat, h.Attribute, 0)).ToArray();
		byte[] signature = grid.Concat(effects).Concat(array.SelectMany((byte[] b) => b)).ToArray();
		if (force || !explorationViews.TryGetValue(key, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)signature))
		{
			byte[][] array2 = array;
			byte[][] array3 = array2;
			foreach (byte[] body in array3)
			{
				await Send(c, 0, 2186, body, ct);
			}
			await Send(c, 0, 2185, grid, ct);
			await Send(c, 0, 2185, effects, ct);
			explorationViews[key] = signature;
		}
	}

	private async Task AttributeRequest(GameConnectionState c, CastleRun run, ReadOnlyMemory<byte> frame, byte[] body, ushort opcode, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		byte seat = run.Members.Single((CastleRun.Member m) => m.Character == owner.Character).Seat;
		bool use = opcode == 2010;
		int attribute;
		if (use)
		{
			if (body.Length != 8)
			{
				return;
			}
			attribute = body[0];
		}
		else
		{
			if (body.Length != 16)
			{
				return;
			}
			DestroyedCastleCn115.Pickup pickup = DestroyedCastleCn115.ReadPickup(body.AsSpan(0, 9));
			if ((object)pickup == null || pickup.Seat != seat)
			{
				return;
			}
			attribute = pickup.Attribute;
		}
		string text = run.Id.ToString("N");
		string text2 = $"attribute:{process}:{c.ConnectionId}:{opcode}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		try
		{
			SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(owner, text, text2, body, Clock.GetUtcNow(), (CastleRun next) =>
			{
				byte[] response;
				if (use)
				{
					if (!next.UseAttribute(owner.Character, run.Attempt, attribute, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Castle item is not held by this living owner");
					}
					response = DestroyedCastleCn115.Used(seat, attribute);
				}
				else
				{
					if (!next.PickAttribute(owner.Character, run.Attempt, attribute, Clock.GetUtcNow(), out var previous))
					{
						throw new InvalidDataException("Castle ground attribute changed");
					}
					response = DestroyedCastleCn115.PickedUp(seat, attribute, previous);
				}
				return new CastleRunStore.Transition(response, Array.Empty<SpecialDungeonEconomy>());
			});
			if ((object)specialDungeonCommitResult == null)
			{
				return;
			}
			CastleBattle castle = c.QuestAdventure.Castle;
			run = OwnedRun(c, text);
			if (queuedAttributes.Add((text, text2)))
			{
				foreach (CastleBattle.Participant item in castle.Members.Where((CastleBattle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
				{
					(string, long) key = (text, item.Connection.ConnectionId);
					if (!attributeNotices.TryGetValue(key, out Queue<(ushort, byte[])> value))
					{
						Queue<(ushort, byte[])> queue = (attributeNotices[key] = new Queue<(ushort, byte[])>());
						value = queue;
					}
					value.Enqueue(((ushort)(use ? 2187u : 2186u), specialDungeonCommitResult.Response));
				}
			}
			foreach (CastleBattle.Participant p in castle.Members.Where((CastleBattle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				try
				{
					await PublishExploration(run, p, force: false, ct);
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed attribute retained: " + ex.Message, p.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartySceneProjectionR79.IsDisconnectedRecipient(ex2, p.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed attribute retained: " + ex2.Message, p.Connection.ConnectionId);
				}
			}
		}
		catch (InvalidDataException)
		{
			byte[] array = new byte[use ? 7 : 3];
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), StartFailureCode);
			if (use)
			{
				BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(3), seat);
			}
			await Send(c, 1, opcode, array, ct);
		}
	}

	private CastleRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		CastleBattle castleBattle = state.Castle ?? throw new InvalidDataException("Missing castle scene");
		CastleRun castleRun = OwnedRun(c, castleBattle.RunId);
		if (castleRun.State != CastleRun.RunState.Fighting || castleRun.Deadline <= Clock.GetUtcNow() || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || castleRun.Attempt != castleBattle.Attempt || CastleBattle.Cell(state.CurrentRoom) != castleRun.Position || !castleBattle.Members.Any((CastleBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("Castle life belongs to another scene");
		}
		return castleRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		CastleRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Castle death is not owned");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.Castle.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (CastleRun next) =>
		{
			if (!next.Die(owner.Character, run.Attempt, death.Generation, Clock.GetUtcNow(), death.X, death.Y))
			{
				throw new InvalidDataException("Castle death generation changed");
			}
			return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Castle death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		CastleRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Castle revive is not owned");
		}
		return runs.PrepareBattleUse(owner, state.Castle.RunId, Clock.GetUtcNow(), (CastleRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, run.Attempt, death.Generation, Clock.GetUtcNow()));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		CastleRun run = OwnedScene(c, state);
		foreach (CastleBattle.Participant item in state.Castle.Members.Where((CastleBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await PublishLife(run, item, force: false, ct);
		}
	}

	private async Task PublishLife(CastleRun run, CastleBattle.Participant recipient, bool force, CancellationToken ct)
	{
		if (!recipient.State.Loaded || !run.Owns(recipient.Account, recipient.Character, recipient.Connection.ConnectionId))
		{
			return;
		}
		foreach (CastleRun.Member item in run.Members.Where((CastleRun.Member m) => !m.Expired && m.LifeGeneration > 0))
		{
			DungeonCharacterLife life = new DungeonCharacterLife(item.Character, item.LifeGeneration, item.Dead && run.State != CastleRun.RunState.Result, item.X, item.Y);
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
					log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed life retained: " + ex.Message, recipient.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyLifeProjectionR70.IsDisconnectedRecipient(ex2, recipient.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed life retained: " + ex2.Message, recipient.Connection.ConnectionId);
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
			throw new InvalidOperationException("Castle recovery requires its runtime composition");
		}
		CastleRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (CastleRun castleRun in array)
		{
			CastleRun.RecruitmentState recruitmentState = castleRun.Recruitment ?? throw new InvalidDataException("Missing castle recruitment");
			CastleRun.Member member = castleRun.Members.First();
			parties.RestoreDormantRun(castleRun.Id.ToString("N"), new Cn115PartyDirectory.SavedMember(member.Account, member.Character, member.Seat), recruitmentState.Server, recruitmentState.Channel, castleRun.Leader, recruitmentState.Options, (from m in castleRun.Members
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
		CastleRun run = runs.Find(owner, id, now);
		if (run == null)
		{
			return;
		}
		if (!run.Closed)
		{
			CastleRun castleRun = CastleRun.Restore(rules, run.Capture(), now, disconnect: false);
			bool flag = castleRun.Tick(now);
			bool starting = castleRun.State == CastleRun.RunState.Countdown && castleRun.Start(castleRun.Leader, now);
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
						log.Write(ProtocolLogLevel.Warn, "CASTLE", "Unpaid admission cancelled: " + ex.Message, 0L);
					}
				}
				long revision = counters.Find(owner.Account, owner.Character, id).Revision;
				string text = $"advance:{revision}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (CastleRun next) =>
				{
					next.Tick(now);
					if (rejected)
					{
						if (!next.Abandon(next.Leader))
						{
							throw new InvalidDataException("Castle cancellation changed");
						}
					}
					else if (starting && !next.Start(next.Leader, now))
					{
						throw new InvalidDataException("Castle transition changed");
					}
					return new CastleRunStore.Transition(new byte[1] { 1 }, payment);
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
						log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed admission snapshot retained: " + ex2.Message, m.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex3) when (Cn110PartyDepartureRecoveryR77.IsDisconnectedRecipient(ex3, m.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed admission snapshot retained: " + ex3.Message, m.Connection.ConnectionId);
					}
				}
			}
		}
		if (battles.TryGetValue(id, out CastleBattle battle))
		{
			battle.Roster.RemoveAll((CastleBattle.Participant participant) => !run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId));
		}
		CastleRun.RunState state = run.State;
		if (((state == CastleRun.RunState.Fighting || (uint)(state - 3) <= 1u) ? 1 : 0) != 0)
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
					battle = adventure.PrepareCastle(party with
					{
						Members = array
					}, run.Profile.Profile, run);
					battles[id] = battle;
					returned.RemoveWhere(((string Run, long Character) k) => k.Run == id);
				}
				Cn115PartyDirectory.Member[] array2 = array;
				foreach (Cn115PartyDirectory.Member member in array2)
				{
					Cn115QuestAdventure.RebindCastle(battle, member, run);
				}
				Cn115QuestAdventure.RefreshCastle(battle, run);
				foreach (CastleBattle.Participant p in battle.Members.Where((CastleBattle.Participant participant) => !run.HasAcknowledged(participant.Character)))
				{
					try
					{
						if (!p.EntrySent)
						{
							await adventure.EnterCastleAsync(p, ct);
						}
						else if (!p.RoomSent)
						{
							await adventure.SendCastleRoomAsync(p, full: true, ct);
						}
						if (p.State.Loaded)
						{
							await PublishExploration(run, p, force: false, ct);
							await PublishLife(run, p, force: false, ct);
						}
					}
					catch (IOException ex4)
					{
						log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed entry retained: " + ex4.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex5) when (Cn110PartyEntryProjectionR71.IsDisconnectedRecipient(ex5, p.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed entry retained: " + ex5.Message, p.Connection.ConnectionId);
					}
				}
			}
		}
		if (run.State == CastleRun.RunState.Succeeded && run.ResultReady(now) && Awards.Complete(owner, id, now, Random.Shared))
		{
			run = runs.Find(owner, id, now);
		}
		bool stateDelivered = await PublishState(run, ct);
		if (run.State == CastleRun.RunState.Result)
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
				CastleBattle castle = state2.Castle;
				if (castle == null || !state2.Loaded || castle.RunId != id || castle.Attempt != run.Attempt)
				{
					continue;
				}
				try
				{
					foreach (CastleRun.Member item in run.Members.Where((CastleRun.Member member2) => !member2.Expired && member2.Dead))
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
					QuestAdventureProfile profile = run.Profile.Profile;
					await adventure.PresentCastleCardsAsync(c, profile, Awards.View(run, Convert.FromHexString(profile.RewardsHex)), ct);
					state2.Settled = true;
					await adventure.NotifyCn110ContentCompletionAsync(c, m.Account, m.Character, state2, "castle", ct);
					resultViews.Add(key);
				}
				catch (IOException ex6)
				{
					log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed cards retained: " + ex6.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex7) when (Cn110PartySettlementRetentionR73.IsDisconnectedRecipient(ex7, c, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed cards retained: " + ex7.Message, c.ConnectionId);
				}
			}
		}
		if (run.State == CastleRun.RunState.Result && battle != null)
		{
			foreach (CastleBattle.Participant p in battle.Members.Where((CastleBattle.Participant participant) => run.HasAcknowledged(participant.Character) && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				if (!returned.Contains((id, p.Character)))
				{
					try
					{
						await adventure.ReturnCastleAsync(p, acknowledge: false, ct);
						returned.Add((id, p.Character));
					}
					catch (IOException ex8)
					{
						log.Write(ProtocolLogLevel.Warn, "CASTLE", "Acknowledged return retained: " + ex8.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex9) when (Cn110PartySettlementRetentionR73.IsDisconnectedRecipient(ex9, p.Connection, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "CASTLE", "Acknowledged return retained: " + ex9.Message, p.Connection.ConnectionId);
					}
				}
			}
		}
		state = run.State;
		if (state != CastleRun.RunState.Suspended && (uint)(state - 5) > 1u)
		{
			return;
		}
		bool pending = !stateDelivered;
		if (battle != null)
		{
			foreach (CastleBattle.Participant p in battle.Members.Where((CastleBattle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				if (!returned.Contains((id, p.Character)))
				{
					try
					{
						await adventure.ReturnCastleAsync(p, acknowledge: false, ct);
						returned.Add((id, p.Character));
					}
					catch (IOException ex10)
					{
						pending = true;
						log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed return retained: " + ex10.Message, p.Connection.ConnectionId);
					}
					catch (OperationCanceledException ex11) when (Cn110PartySettlementRetentionR73.IsDisconnectedRecipient(ex11, p.Connection, ct))
					{
						pending = true;
						log.Write(ProtocolLogLevel.Warn, "CASTLE", "Committed return retained: " + ex11.Message, p.Connection.ConnectionId);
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
		explorationViews.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToList().ForEach(((string Run, long Connection) k) =>
		{
			explorationViews.Remove(k);
		});
		lifeViews.Keys.Where(((string Run, long Attempt, long Connection, long Character) k) => k.Run == id).ToList().ForEach(((string Run, long Attempt, long Connection, long Character) k) =>
		{
			lifeViews.Remove(k);
		});
		attributeNotices.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToList().ForEach(((string Run, long Connection) k) =>
		{
			attributeNotices.Remove(k);
		});
		queuedAttributes.RemoveWhere(((string Run, string Request) k) => k.Run == id);
		resultViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		returned.RemoveWhere(((string Run, long Character) k) => k.Run == id);
		admissionViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		pendingLoot.Keys.Where(((string Run, PvfCastleCatalog.Cell Cell, int Slot) k) => k.Run == id).ToList().ForEach(((string Run, PvfCastleCatalog.Cell Cell, int Slot) k) =>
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

	private async Task<bool> PublishState(CastleRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		Cn115PartyDirectory.Snapshot snapshot = parties.FindRun(id);
		if ((object)snapshot == null)
		{
			return true;
		}
		bool delivered = true;
		byte[] body = Cn115CastleState.Build(run, rules, Clock.GetUtcNow());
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
				CastleBattle castle = questAdventure.Castle;
				if (castle == null || !questAdventure.Loaded || castle.RunId != id || castle.Attempt != run.Attempt)
				{
					continue;
				}
			}
			(string id, long ConnectionId) key = (id: id, ConnectionId: c.ConnectionId);
			if (!projected.TryGetValue(key, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				try
				{
					await Send(c, 0, 2184, body, ct);
					projected[key] = body;
				}
				catch (IOException ex)
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "CASTLE", "State retained: " + ex.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartySettlementProjectionR74.IsDisconnectedRecipient(ex2, c, ct))
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "CASTLE", "State retained: " + ex2.Message, c.ConnectionId);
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
			CastleRun castleRun = runs.Find(actor, item.RunId, now);
			if (castleRun == null || castleRun.Closed)
			{
				await AdvanceAsync(item, ct);
				continue;
			}
			foreach (CastleRun.Member m in castleRun.Members.Where((CastleRun.Member member2) => !member2.Expired && !member2.DisconnectedAt.HasValue))
			{
				GameConnectionState gameConnectionState = item.Members.SingleOrDefault((Cn115PartyDirectory.Member p) => p.Character == m.Character)?.Connection;
				if (gameConnectionState == null || gameConnectionState.ConnectionId != m.Connection || gameConnectionState.Disconnected.IsCancellationRequested || gameConnectionState.Session.State != SessionState.CharacterSelected || gameConnectionState.Session.AccountId != m.Account || gameConnectionState.Session.SelectedCharacterId != m.Character)
				{
					string text = $"disconnect:{process}:{m.Character}:{m.Connection}";
					if ((object)runs.Execute(actor, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (CastleRun next) =>
					{
						if (!next.Disconnect(m.Account, m.Character, m.Connection, now))
						{
							throw new InvalidDataException("Castle disconnect changed");
						}
						return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						throw new InvalidDataException("Castle disconnect was not saved");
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
		if (activeSpecialDungeon?.Content != "special:DestroyedCastle")
		{
			return;
		}
		CastleRun castleRun2 = runs.Find(actor2, activeSpecialDungeon.RunId, now);
		if (castleRun2.Closed)
		{
			return;
		}
		CastleRun.RecruitmentState recruitment = castleRun2.Recruitment;
		if ((object)recruitment == null || recruitment.Server != connection.Cn115ServerNo || recruitment.Channel != connection.Cn115ChannelNo || connection.QuestTownId != rules.Recruiting.Town)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(connection);
		if (castleRun2.Owns(account, character, connection.ConnectionId) && snapshot?.RunId == activeSpecialDungeon.RunId)
		{
			await AdvanceAsync(snapshot, ct);
			return;
		}
		if ((object)snapshot != null && snapshot.RunId != activeSpecialDungeon.RunId)
		{
			throw new InvalidDataException("Castle recovery conflicts with recruitment");
		}
		CastleRun.Member member = castleRun2.Members.Single((CastleRun.Member member2) => member2.Account == account && member2.Character == character);
		if (!member.Expired && member.DisconnectedAt.HasValue)
		{
			Cn115PartyDirectory.Snapshot restored = parties.RestoreRun(connection, activeSpecialDungeon.RunId, recruitment.Server, recruitment.Channel, castleRun2.Leader, recruitment.Options, (from member2 in castleRun2.Members
				where !member2.Expired
				select new Cn115PartyDirectory.SavedMember(member2.Account, member2.Character, member2.Seat)).ToArray());
			string text2 = $"reconnect:{process}:{character}:{connection.ConnectionId}:{member.DisconnectedAt.Value.UtcTicks}";
			if ((object)runs.Execute(actor2, activeSpecialDungeon.RunId, text2, Encoding.UTF8.GetBytes(text2), now, (CastleRun next) =>
			{
				if (!next.Reconnect(account, character, connection.ConnectionId, now))
				{
					throw new InvalidDataException("Castle reconnect expired");
				}
				return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Castle reconnect was not saved");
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
							log.Write(ProtocolLogLevel.Warn, "CASTLE", "Timer " + party.RunId + ": " + ex.Message, 0L);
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
		explorationViews.Clear();
		attributeNotices.Clear();
		queuedAttributes.Clear();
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
			throw new InvalidDataException("Different castle drop dungeon");
		}
		RewardOptions.Validate();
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
			throw new InvalidDataException("Castle dedicated ground rewards are not attached");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
		byte rank = (byte)((RewardOptions.ChestUsesNamedDrops && num == rules.RewardMonster) ? 2 : record[13]);
		byte[][] array = adventure.RollTotalWarGround(profile, record, goldOnly: true);
		byte[][] array2 = groundRewards.Roll(num, rank, profile.Difficulty, GroundRandom, recipient);
		int num2 = 0;
		byte[][] array3 = new byte[array.Length + array2.Length][];
		ReadOnlySpan<byte[]> readOnlySpan = new ReadOnlySpan<byte[]>(array);
		readOnlySpan.CopyTo(new Span<byte[]>(array3).Slice(num2, readOnlySpan.Length));
		num2 += readOnlySpan.Length;
		ReadOnlySpan<byte[]> readOnlySpan2 = new ReadOnlySpan<byte[]>(array2);
		readOnlySpan2.CopyTo(new Span<byte[]>(array3).Slice(num2, readOnlySpan2.Length));
		num2 += readOnlySpan2.Length;
		return array3;
	}

	private CastleRun.GroundDrop[] RollLoot(CastleRun run, CastleBattle battle, PvfCastleCatalog.Cell cell, int slot, byte[] record)
	{
		if (battle.Profile.DisableDrop)
		{
			return Array.Empty<CastleRun.GroundDrop>();
		}
		(string, PvfCastleCatalog.Cell, int) key = (battle.RunId, cell, slot);
		if (pendingLoot.TryGetValue(key, out CastleRun.GroundDrop[] value))
		{
			return value;
		}
		List<CastleRun.GroundDrop> list = new List<CastleRun.GroundDrop>();
		uint num = Math.Max(1u, Math.Max(checked(run.GroundDrops.Select((CastleRun.GroundDrop d) => d.Key).DefaultIfEmpty(0u).Max() + 1), battle.Members.Max((CastleBattle.Participant m) => m.Connection.NextOrdinaryDrop)));
		foreach (CastleBattle.Participant item in battle.Members.Where((CastleBattle.Participant p) => p.State.Loaded && p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			CharacterRecord recipient = characters.Find(item.Account, item.Character) ?? throw new InvalidDataException("Missing advanced dungeon drop recipient");
			byte[][] array = RollGroundCores(battle.Profile, record, recipient);
			foreach (byte[] core in array)
			{
				if (num == uint.MaxValue)
				{
					throw new InvalidDataException("Castle ground object keys exhausted");
				}
				list.Add(new CastleRun.GroundDrop(item.Character, num++, cell, slot, core));
			}
		}
		foreach (CastleBattle.Participant member in battle.Members)
		{
			member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, num);
		}
		return pendingLoot[key] = list.ToArray();
	}

	private Task SendLootDeath(CastleRun run, CastleBattle.Participant p, ushort actor, CancellationToken ct)
	{
		byte[][] records = p.State.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return Task.CompletedTask;
		}
		PvfCastleCatalog.Cell cell = CastleBattle.Cell(p.State.CurrentRoom);
		DungeonDropCn115.Drop[] drops = (from d in run.GroundDrops
			where d.Character == p.Character && d.Cell == cell && d.MonsterSlot == slot && !d.PickedSlot.HasValue
			select checked(new DungeonDropCn115.Drop(d.Key, d.Core, 0u, (ushort)p.Character, (ushort)p.Character))).ToArray();
		QuestAdventureState state = p.State;
		return (state.AdvancedResult ?? (state.AdvancedResult = new Cn110AdvancedResult())).ShowDeath(adventure, p.Connection, actor, drops, records[slot][13] == 3, ct);
	}

	private async Task PickLoot(GameConnectionState c, CastleRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		uint? key = DungeonDropCn115.PickupKey(body);
		CastleRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((CastleRun.GroundDrop d) => d.Key == key && d.Character == owner.Character && d.Cell == run.Position);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing castle loot owner");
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
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, state.Castle.RunId, c.ConnectionId, state.Castle.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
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
						CastleRun run = OwnedRun(c, runId);
						if (!run.Closed)
						{
							string text = $"abandon:{run.Attempt}";
							if ((object)runs.Execute(Owner(c), runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (CastleRun next) =>
							{
								if (!next.Abandon(run.Leader))
								{
									throw new InvalidDataException("Castle is not waiting in camp");
								}
								return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
					log.Write(ProtocolLogLevel.Warn, "CASTLE", "C1736 rejected: " + ex.Message, c.ConnectionId);
				}
				return true;
			}
		}
		return true;
	}

	private async Task Retreat(GameConnectionState c, Cn115PartyDirectory.Snapshot party, CastleRun run, ushort opcode, CancellationToken ct)
	{
		if (c.Session.SelectedCharacterId != run.Leader || adventure == null)
		{
			return;
		}
		if (run.State == CastleRun.RunState.Fighting)
		{
			CastleBattle castleBattle = c.QuestAdventure?.Castle;
			if (castleBattle == null || castleBattle.RunId != party.RunId || castleBattle.Attempt != run.Attempt)
			{
				return;
			}
			string text = $"retreat:{run.Attempt}";
			if ((object)runs.Execute(Owner(c), castleBattle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (CastleRun next) =>
			{
				if (!next.Retreat(run.Leader, run.Attempt, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Castle retreat changed");
				}
				return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
		}
		else if (run.State != CastleRun.RunState.Suspended)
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

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			CastleBattle battle = c.QuestAdventure?.Castle;
			if (battle != null && GmRoomTarget.PartyReady(c, battle.Members.Select((CastleBattle.Participant p) => (Connection: p.Connection, State: p.State, Account: p.Account, Character: p.Character))))
			{
				SpecialDungeonOwner owner = Owner(c);
				CastleRun castleRun = OwnedRun(c, battle.RunId);
				if (castleRun.Leader != owner.Character || castleRun.Attempt != battle.Attempt)
				{
					return false;
				}
				if ((object)runs.Execute(owner, battle.RunId, target.Receipt, target.Identity, Clock.GetUtcNow(), (CastleRun next) =>
				{
					if (!next.Move(owner.Character, battle.Attempt, new PvfCastleCatalog.Cell(target.X, target.Y), Clock.GetUtcNow(), -1, -1, allowUncleared: true))
					{
						throw new InvalidDataException("GM Castle authored door is unavailable");
					}
					return new CastleRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return false;
				}
				await adventure.MoveCastleAsync(battle, target.Room, target.Direction, target.Placement, ct);
				return true;
			}
		}
		return false;
	}
}
