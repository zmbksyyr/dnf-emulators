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

public sealed class Cn115AsrahanPrePreparation(Cn115PartyDirectory parties, AsrahanPreRunStore runs, SqliteSpecialDungeonStore counters, PvfAsrahanPreCatalog rules, Func<AsrahanPrePlan, PvfLegacyRaidScene> template, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115Inventory inventory, Cn115AsrahanPreChannel channel, Cn115ContentRewards rewards, Func<DateTimeOffset, string> period, Func<int, string, AsrahanPrePlan> makePlan, AsrahanPreRun.GrowthPolicy? growth, int voteSeconds, IProtocolLog log) : IAsyncDisposable
{
	private sealed class Departure(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member member)
	{
		public Cn115PartyDirectory.Snapshot Party = party;

		public Cn115PartyDirectory.Member Member = member;

		public int Step;
	}

	private readonly Cn115AsrahanPreAwards awards = new Cn115AsrahanPreAwards(rules, rewards);

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private readonly Dictionary<long, GameConnectionState> connections = new Dictionary<long, GameConnectionState>();

	private readonly Dictionary<string, AsrahanPreBattle> battles = new Dictionary<string, AsrahanPreBattle>();

	private Cn115QuestAdventure? adventure;

	private readonly Dictionary<(long Connection, long Character), Departure> departures = new Dictionary<(long, long), Departure>();

	private readonly Dictionary<(string Run, int Retreats, long Connection, long Character), DungeonCharacterLife> lifeViews = new Dictionary<(string, int, long, long), DungeonCharacterLife>();

	private readonly HashSet<(string Run, int Retreats, long Connection)> potionViews = new HashSet<(string, int, long)>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timerLoop;

	private bool recovered;

	private readonly Dictionary<(string Run, int Room, int Layer, int Slot), AsrahanPreRun.GroundDrop[]> pendingLoot = new Dictionary<(string, int, int, int), AsrahanPreRun.GroundDrop[]>();

	private readonly Dictionary<uint, Cn115SpecialGroundRewards> groundRewards = new Dictionary<uint, Cn115SpecialGroundRewards>();

	private readonly HashSet<(string Run, long Connection)> pendingQuests = new HashSet<(string, long)>();

	private readonly Dictionary<(long Connection, long Character), byte[]> entranceViews = new Dictionary<(long, long), byte[]>();

	private readonly Dictionary<(string Run, long Connection), byte[]> informationViews = new Dictionary<(string, long), byte[]>();

	private readonly Dictionary<(string Run, long Connection), (Guid Vote, byte[] Body)> voteViews = new Dictionary<(string, long), (Guid, byte[])>();

	private readonly Dictionary<(string Run, long Connection), bool> beastViews = new Dictionary<(string, long), bool>();

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; init; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; init; }

	public Cn115AsrahanPreChannel Channel => channel;

	public Cn115AsrahanRecovery? RecoveryItems { get; set; }

	public PvfDungeonPotionCatalog? PotionRules { get; init; }

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; init; }

	public Random GroundRandom { get; init; } = Random.Shared;

	public async Task<bool> HandleBattleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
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
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag && c.Session.AccountId.HasValue && c.Session.SelectedCharacterId.HasValue)
		{
			byte[] keys = c.Cn115KeyMaterial;
			if (keys != null && keys.Length == 334 && frame.Length >= 13)
			{
				SavedSpecialDungeon savedSpecialDungeon = counters.Find(Owner(c).Account, Owner(c).Character);
				bool flag2 = opcode == 16 && frame.Length == 45 && Cn115DungeonEntry.Parse(Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false))?.Dungeon == rules.Dungeon;
				if (!Owns(c) && savedSpecialDungeon?.Content != "asrahan-pre" && !flag2)
				{
					return false;
				}
				if (savedSpecialDungeon?.Content != "asrahan-pre")
				{
					return true;
				}
				try
				{
					string id = savedSpecialDungeon.RunId;
					await AdvanceAsync(id, ct);
					AsrahanPreRun asrahanPreRun = OwnedRun(c, id);
					SpecialDungeonOwner owner = Owner(c);
					DateTimeOffset now = Clock.GetUtcNow();
					QuestAdventureState state = c.QuestAdventure;
					if (state == null)
					{
						goto IL_03ca;
					}
					AsrahanPreBattle battle = state.AsrahanPre;
					if (battle == null || battle.RunId != id || battle.Attempt != asrahanPreRun.Attempt)
					{
						goto IL_03ca;
					}
					AsrahanPreBattle.Participant participant = battle.Members.SingleOrDefault((AsrahanPreBattle.Participant m) => m.Connection == c && m.State == state);
					if ((object)participant == null || !participant.EntrySent || !participant.RoomSent)
					{
						return true;
					}
					if (opcode == 42 && frame.Length == 13)
					{
						string key = RequestKey(c, frame, "leave-dungeon");
						if (asrahanPreRun.State == AsrahanPreRun.RunState.Succeeded)
						{
							if (!participant.RewardSent || (object)runs.Claim(owner, id, rewards, now) == null)
							{
								return true;
							}
							if (!Commit(owner, id, key, now, delegate(AsrahanPreRun next)
							{
								if (!next.Exit(owner.Character))
								{
									throw new InvalidDataException("Asrahan Pre result exit changed");
								}
							}))
							{
								return true;
							}
						}
						else if (!Commit(owner, id, key, now, delegate(AsrahanPreRun next)
						{
							if (!next.Retreat(owner.Character, c.ConnectionId, now))
							{
								throw new InvalidDataException("Asrahan Pre retreat requires loaded captain");
							}
						}))
						{
							return true;
						}
						await Send(c, 1, 42, new byte[1] { 1 }, ct);
						await AdvanceAsync(id, ct);
						return true;
					}
					byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
					flag = opcode == 37 && array.Length == 16 && ((ReadOnlySpan<byte>)array.AsSpan()).IndexOfAnyExcept((byte)0) < 0;
					if (flag)
					{
						AsrahanPreRun.RunState state2 = asrahanPreRun.State;
						bool flag3 = ((state2 == AsrahanPreRun.RunState.Fighting || state2 == AsrahanPreRun.RunState.Succeeded) ? true : false);
						flag = flag3;
					}
					if (flag)
					{
						participant.LoadingRequested = true;
						await AdvanceAsync(id, ct);
						return true;
					}
					if (!state.Loaded || state.Room != asrahanPreRun.Encounter.Room || state.Layer != asrahanPreRun.Encounter.Layer)
					{
						return true;
					}
					flag = opcode == 43 && array.Length == 24;
					if (flag)
					{
						AsrahanPreRun.RunState state2 = asrahanPreRun.State;
						bool flag3 = ((state2 == AsrahanPreRun.RunState.Fighting || state2 == AsrahanPreRun.RunState.Succeeded) ? true : false);
						flag = flag3;
					}
					if (flag)
					{
						await PickLoot(c, asrahanPreRun, state, array, ct);
						return true;
					}
					if (asrahanPreRun.State != AsrahanPreRun.RunState.Fighting || asrahanPreRun.Members.Single((AsrahanPreRun.Member m) => m.Character == owner.Character).Dead || battle.Members.Count != asrahanPreRun.Members.Count((AsrahanPreRun.Member m) => !m.Expired) || battle.Members.Any((AsrahanPreBattle.Participant m) => !m.State.Loaded || m.Connection.QuestAdventure != m.State))
					{
						return true;
					}
					if (opcode != 39)
					{
						goto IL_0985;
					}
					int num = array.Length;
					if (num < 88 || num > 512 || array.Length % 8 != 0)
					{
						goto IL_0985;
					}
					await MonsterDied(c, asrahanPreRun, state, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
					goto end_IL_0284;
					IL_03ca:
					return true;
					IL_0985:
					if (opcode == 45 && array.Length == 128)
					{
						byte[] prefix = state.CurrentRoom.Map.Prefix;
						int x = array[0];
						int y = array[1];
						string key2 = RequestKey(c, frame, "move");
						if (owner.Character != asrahanPreRun.Leader || (object)counters.FindReceipt(owner.Account, owner.Character, id, key2, array) != null)
						{
							return true;
						}
						if ((object)runs.Execute(owner, id, key2, array, now, delegate(AsrahanPreRun next)
						{
							if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, x, y, now))
							{
								throw new InvalidDataException("Asrahan Pre door unavailable");
							}
							return new AsrahanPreRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) == null)
						{
							return true;
						}
						num = x - prefix[0];
						int num2 = y - prefix[1];
						byte? b;
						switch (num)
						{
						case -1:
							if (num2 != 0)
							{
								goto default;
							}
							b = 0;
							break;
						case 1:
							if (num2 != 0)
							{
								goto default;
							}
							b = (byte)1;
							break;
						case 0:
							if (num2 != -1)
							{
								if (num2 != 1)
								{
									goto default;
								}
								b = (byte)3;
								break;
							}
							b = (byte)2;
							break;
						default:
							b = null;
							break;
						}
						byte? entryDirection = b;
						foreach (AsrahanPreBattle.Participant member in battle.Members)
						{
							member.State.EntryDirection = entryDirection;
							member.State.AsrahanPrePlacement = MoveMapCn115.Placement(array);
							member.State.Loaded = false;
						}
						await AdvanceAsync(id, ct);
					}
					end_IL_0284:;
				}
				catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "ASRAHAN-PRE", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
				}
				return true;
			}
		}
		return false;
	}

	private async Task MonsterDied(GameConnectionState c, AsrahanPreRun run, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return;
		}
		AsrahanPreBattle battle = state.AsrahanPre;
		int room = state.Room;
		byte[] record = records[slot];
		SpecialDungeonOwner owner = Owner(c);
		if (run.Encounter.ActorAlive(room, -1, slot))
		{
			AsrahanPreRun.GroundDrop[] drops = RollLoot(run, battle, room, -1, slot, record);
			uint monster = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
			string key = $"kill:{room}:-1:{slot}";
			DateTimeOffset now = Clock.GetUtcNow();
			if ((object)runs.Execute(owner, battle.RunId, key, Encoding.UTF8.GetBytes($"{key}:{monster}"), now, delegate(AsrahanPreRun next)
			{
				if (!next.Kill(owner.Character, c.ConnectionId, battle.Attempt, room, slot, monster, now))
				{
					throw new InvalidDataException("Asrahan Pre monster ownership changed");
				}
				if (!battle.Profile.DisableDrop)
				{
					next.AddGroundDrops(room, -1, slot, drops);
				}
				SpecialDungeonEconomy[] economy = Array.Empty<SpecialDungeonEconomy>();
				if (next.State == AsrahanPreRun.RunState.Succeeded)
				{
					next.FreezeRewards(awards.Draw(next));
					economy = next.Members.Where((AsrahanPreRun.Member m) => next.Eligible.Contains(m.Character)).Select(delegate(AsrahanPreRun.Member m)
					{
						SpecialDungeonOwner owner2 = new SpecialDungeonOwner(m.Account, m.Character);
						return new SpecialDungeonEconomy(owner2, checked((uint)storage.Gold(m.Account, m.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(runs.Credit(owner2, next.EntryWeek)));
					}).ToArray();
				}
				return new AsrahanPreRunStore.Transition(new byte[1] { 1 }, economy)
				{
					Quests = adventure.AsrahanPreQuestPlan(battle, next, record, battle.RunId + ":" + key)
				};
			}) == null)
			{
				return;
			}
			run = OwnedRun(c, battle.RunId);
			pendingLoot.Remove((battle.RunId, room, -1, slot));
			foreach (AsrahanPreBattle.Participant member in battle.Members)
			{
				pendingQuests.Add((battle.RunId, member.Connection.ConnectionId));
			}
		}
		Cn115QuestAdventure.RefreshAsrahanPre(battle, run);
		foreach (AsrahanPreBattle.Participant p in battle.Members.Where((AsrahanPreBattle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			try
			{
				await SendLootDeath(run, p, actor, ct);
			}
			catch (IOException e)
			{
				Warn(e, p.Connection);
			}
		}
		await AdvanceAsync(battle.RunId, ct);
	}

	public void Attach(Cn115QuestAdventure engine)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Asrahan Pre already attached");
		}
		adventure = engine;
		engine.AsrahanPre = this;
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private static bool Matches(Cn115PartyDirectory.Snapshot p)
	{
		return p.Options.Mode == 21;
	}

	public bool Owns(GameConnectionState c)
	{
		long? selectedCharacterId = c.Session.SelectedCharacterId;
		if (selectedCharacterId.HasValue)
		{
			long valueOrDefault = selectedCharacterId.GetValueOrDefault();
			if (departures.ContainsKey((c.ConnectionId, valueOrDefault)))
			{
				goto IL_0067;
			}
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot == null || !Matches(snapshot))
		{
			return c.QuestAdventure?.AsrahanPre != null;
		}
		goto IL_0067;
		IL_0067:
		return true;
	}

	private AsrahanPreRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		AsrahanPreRun asrahanPreRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (asrahanPreRun == null || !asrahanPreRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Asrahan Pre connection does not own run");
		}
		return asrahanPreRun;
	}

	private static bool Live(GameConnectionState c, AsrahanPreRun.Member m)
	{
		if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && c.Session.AccountId == m.Account)
		{
			return c.Session.SelectedCharacterId == m.Character;
		}
		return false;
	}

	private Cn115PartyDirectory.Member[] Online(AsrahanPreRun run)
	{
		return (from m in run.Members
			where connections.TryGetValue(m.Character, out GameConnectionState value) && Live(value, m) && run.Owns(m.Account, m.Character, value.ConnectionId)
			select new Cn115PartyDirectory.Member(m.Account, m.Character, m.Seat, connections[m.Character])).ToArray();
	}

	public void ValidateRecruitment(GameConnectionState c, PartyCn115.CreateRequest request)
	{
		if (request.Mode != 21 || (channel.CanEnter(c) && request.Capacity <= rules.Members && rules.Modes.Any((PvfAsrahanPreCatalog.Mode m) => m.Id == request.ModeValue) && c.QuestTownId == rules.Recruiting.Town && (c.QuestTownArea == rules.Recruiting.Index || c.QuestTownArea == rules.Waiting.Index)))
		{
			return;
		}
		throw new InvalidDataException("Asrahan Pre recruitment mode/channel/town unavailable");
	}

	public byte[] PartyCounters(Cn115PartyDirectory.Snapshot p)
	{
		return AsrahanPreCn115.PartyCounters((from m in p.Members
			orderby m.Seat
			select checked((byte)runs.RemainingEntries(new SpecialDungeonOwner(m.Account, m.Character), period(Clock.GetUtcNow())))).ToArray());
	}

	private SpecialDungeonEconomy[] Admission(Cn115PartyDirectory.Snapshot party, AsrahanPreRun run, DateTimeOffset now)
	{
		if (run.EntryWeek != period(now) || !Matches(party) || party.Closing || party.Leader != run.Leader || !party.Members.Select((Cn115PartyDirectory.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat)).ToHashSet().SetEquals(run.Members.Select((AsrahanPreRun.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat))))
		{
			throw new InvalidDataException("Asrahan Pre admission roster/week changed");
		}
		PvfAsrahanPreCatalog.Mode mode = rules.Modes.Single((PvfAsrahanPreCatalog.Mode m) => m.Id == run.Plan.Mode);
		return party.Members.Select(delegate(Cn115PartyDirectory.Member m)
		{
			CharacterRecord characterRecord = characters.Find(m.Account, m.Character);
			GameConnectionState connection = m.Connection;
			if (connection == null || (object)characterRecord == null || !channel.Eligible(connection, characterRecord) || inventory.Fame(characterRecord) < mode.Fame || !run.Owns(m.Account, m.Character, connection.ConnectionId) || connection.QuestAdventure != null || connection.QuestTownId != rules.Waiting.Town || connection.QuestTownArea != rules.Waiting.Index)
			{
				throw new InvalidDataException("Asrahan Pre member eligibility/waiting area changed");
			}
			SpecialDungeonOwner owner = new SpecialDungeonOwner(m.Account, m.Character);
			return new SpecialDungeonEconomy(owner, checked((uint)storage.Gold(m.Account, m.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), runs.Admission(owner, run.EntryWeek));
		}).ToArray();
	}

	private string RequestKey(GameConnectionState c, ReadOnlyMemory<byte> frame, string verb)
	{
		return $"{verb}:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
	}

	private async Task StartAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 13 || adventure == null)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party == null || !Matches(party) || party.Leader != Owner(c).Character)
		{
			return;
		}
		SpecialDungeonOwner owner = Owner(c);
		DateTimeOffset now = Clock.GetUtcNow();
		string id = party.RunId;
		AsrahanPreRun asrahanPreRun;
		if (id == null)
		{
			AsrahanPrePlan asrahanPrePlan = makePlan(party.Options.ModeValue, period(now));
			asrahanPreRun = new AsrahanPreRun(rules, asrahanPrePlan, template(asrahanPrePlan), owner.Character, party.Members.Select((Cn115PartyDirectory.Member m) => new AsrahanPreRun.Member(m.Account, m.Character, m.Connection?.ConnectionId ?? 0, m.Seat)).ToArray(), period(now), (uint)Random.Shared.NextInt64(), growth)
			{
				Entry = new AsrahanPreRun.EntryContext(party.Server, party.Channel, party.Options, party.Members.Select((Cn115PartyDirectory.Member m) => checked(new AsrahanPreRun.ReturnTown(m.Character, (uint)rules.Recruiting.Town, (uint)rules.Recruiting.Index, (ushort)rules.Recruiting.X, (ushort)rules.Recruiting.Y))).ToArray())
			};
			Admission(party, asrahanPreRun, now);
			if (voteSeconds <= 0)
			{
				throw new InvalidDataException("Missing local Asrahan vote wait policy");
			}
			string key = RequestKey(c, frame, "create");
			if ((object)runs.Create(owner, asrahanPreRun, key, frame.ToArray(), new byte[1] { 1 }, now) == null)
			{
				throw new InvalidDataException("Asrahan Pre create conflict");
			}
			id = asrahanPreRun.Id.ToString("N");
			party = parties.BindRun(c, id);
		}
		else
		{
			await AdvanceAsync(id, ct);
			asrahanPreRun = OwnedRun(c, id);
		}
		AsrahanPreRun.RunState state = asrahanPreRun.State;
		if ((state != AsrahanPreRun.RunState.Ready && state != AsrahanPreRun.RunState.Retreated) || 1 == 0)
		{
			return;
		}
		if (asrahanPreRun.State == AsrahanPreRun.RunState.Ready)
		{
			Admission(party, asrahanPreRun, now);
		}
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			GameConnectionState connection = member.Connection;
			if (connection != null)
			{
				connections[member.Character] = connection;
			}
		}
		active[id] = owner;
		AsrahanPreRun.VoteState vote = asrahanPreRun.Vote;
		bool flag;
		if ((object)vote != null)
		{
			AsrahanPreRun.VoteResult result = vote.Result;
			if ((uint)result <= 1u)
			{
				flag = true;
				goto IL_0439;
			}
		}
		flag = false;
		goto IL_0439;
		IL_0439:
		if (flag)
		{
			await Send(c, 1, 2145, new byte[1] { 1 }, ct);
			await AdvanceAsync(id, ct);
			return;
		}
		string key2 = RequestKey(c, frame, "vote-start");
		if ((object)runs.Execute(owner, id, key2, frame.ToArray(), now, delegate(AsrahanPreRun next)
		{
			if (!next.OpenVote(owner.Character, c.ConnectionId, 0, now, voteSeconds))
			{
				throw new InvalidDataException("Asrahan Pre start vote unavailable");
			}
			return new AsrahanPreRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null)
		{
			await Send(c, 1, 2145, new byte[1] { 1 }, ct);
			StartTimer();
			await AdvanceAsync(id, ct);
		}
	}

	public async Task<bool> HandleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!Owns(c))
		{
			return false;
		}
		if (c.Session.State == SessionState.CharacterSelected && c.Session.AccountId.HasValue && c.Session.SelectedCharacterId.HasValue)
		{
			byte[] keys = c.Cn115KeyMaterial;
			if (keys != null && keys.Length == 334 && frame.Length >= 13)
			{
				try
				{
					switch (opcode)
					{
					case 2145:
						await StartAsync(c, frame, ct);
						return true;
					case 13:
						return await LeaveAsync(c, frame, ct);
					default:
					{
						SavedSpecialDungeon savedSpecialDungeon = counters.Find(Owner(c).Account, Owner(c).Character);
						if (savedSpecialDungeon?.Content != "asrahan-pre")
						{
							return true;
						}
						string id = savedSpecialDungeon.RunId;
						await AdvanceAsync(id, ct);
						AsrahanPreRun run = OwnedRun(c, id);
						SpecialDungeonOwner owner = Owner(c);
						DateTimeOffset now = Clock.GetUtcNow();
						byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
						string key = RequestKey(c, frame, "command:" + opcode);
						if (opcode == 2146)
						{
							int beast = AsrahanPreCn115.ParseBeast(array);
							if ((object)runs.Execute(owner, id, key, array, now, delegate(AsrahanPreRun next)
							{
								if (!next.Select(owner.Character, c.ConnectionId, beast, now))
								{
									throw new InvalidDataException("Asrahan beast selection changed");
								}
								return new AsrahanPreRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) == null)
							{
								return true;
							}
							await Send(c, 1, opcode, new byte[1] { 1 }, ct);
						}
						else if (opcode == 1992)
						{
							(bool Agree, int Kind) choice = DungeonVoteCn115.ParseChoice(array);
							if ((object)runs.Execute(owner, id, key, array, now, delegate(AsrahanPreRun next)
							{
								if (!next.ChooseVote(owner.Account, owner.Character, c.ConnectionId, choice.Kind, choice.Agree, now))
								{
									throw new InvalidDataException("Asrahan vote identity changed");
								}
								return new AsrahanPreRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) == null)
							{
								return true;
							}
						}
						else if (opcode == 1736 && frame.Length == 13)
						{
							if ((object)runs.Execute(owner, id, key, frame.ToArray(), now, delegate(AsrahanPreRun next)
							{
								if (!next.OpenVote(owner.Character, c.ConnectionId, 1, now, voteSeconds))
								{
									throw new InvalidDataException("Asrahan abandon vote unavailable");
								}
								return new AsrahanPreRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) == null)
							{
								return true;
							}
							await Send(c, 1, 1736, new byte[1] { 1 }, ct);
						}
						else if (opcode == 2147)
						{
							int action = AsrahanPreCn115.ParseWeather(array);
							SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(owner, id, key, array, now, delegate(AsrahanPreRun next)
							{
								if (!next.UseWeather(owner.Character, c.ConnectionId, run.Attempt, action, now, out var weather))
								{
									throw new InvalidDataException("Asrahan weather ownership changed");
								}
								return new AsrahanPreRunStore.Transition(AsrahanPreCn115.WeatherResponse(success: true, 0, action, weather, 1), Array.Empty<SpecialDungeonEconomy>());
							});
							if ((object)specialDungeonCommitResult != null)
							{
								await Send(c, 1, opcode, specialDungeonCommitResult.Response, ct);
							}
						}
						await AdvanceAsync(id, ct);
						break;
					}
					}
				}
				catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "ASRAHAN-PRE", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
				}
				return true;
			}
		}
		return true;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		bool flag = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? true : false);
		int num2 = (flag ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Asrahan Pre", ct);
	}

	private void Warn(Exception e, GameConnectionState c)
	{
		log.Write(ProtocolLogLevel.Warn, "ASRAHAN-PRE", "Committed projection retained: " + e.Message, c.ConnectionId);
	}

	private async Task<bool> LeaveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 13 || adventure == null)
		{
			return true;
		}
		SpecialDungeonOwner owner = Owner(c);
		(long ConnectionId, long Character) endpoint = (ConnectionId: c.ConnectionId, Character: owner.Character);
		if (departures.ContainsKey(endpoint))
		{
			await RetryDepartures(ct);
			return true;
		}
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party == null || !Matches(party) || c.QuestAdventure != null)
		{
			return true;
		}
		string runId = party.RunId;
		if (runId != null)
		{
			AsrahanPreRun.RunState state = OwnedRun(c, runId).State;
			if ((uint)state > 1u)
			{
				return true;
			}
			if (!Commit(owner, runId, RequestKey(c, frame, "cancel-recruitment"), Clock.GetUtcNow(), delegate(AsrahanPreRun next)
			{
				if (!next.CancelRecruitment(owner.Character, c.ConnectionId))
				{
					throw new InvalidDataException("Asrahan recruitment cancellation changed");
				}
			}))
			{
				return true;
			}
			await AdvanceAsync(runId, ct);
		}
		parties.Leave(c);
		departures[endpoint] = new Departure(party, party.Members.Single((Cn115PartyDirectory.Member m) => m.Character == owner.Character));
		StartTimer();
		await RetryDepartures(ct);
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
				departures.Remove(entry.Key);
				continue;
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
				if (PublishParty != null)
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
			catch (IOException e)
			{
				Warn(e, c);
			}
		}
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c, uint item)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing AsrahanPre scene");
		AsrahanPreRun run = OwnedScene(c, questAdventureState);
		SpecialDungeonOwner owner = Owner(c);
		PvfDungeonPotionCatalog limits = PotionRules ?? throw new InvalidDataException("Asrahan potion rules unavailable");
		return runs.PrepareBattleUse(owner, questAdventureState.AsrahanPre.RunId, Clock.GetUtcNow(), (AsrahanPreRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Attempt == run.Attempt && !next.Members.Single((AsrahanPreRun.Member m) => m.Character == owner.Character).Dead && (!limits.Items.Contains(item) || next.UsePotion(owner.Character, c.ConnectionId, run.Attempt, limits.Limit(rules.Dungeon), Clock.GetUtcNow())));
	}

	private AsrahanPreRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		AsrahanPreBattle asrahanPreBattle = state.AsrahanPre ?? throw new InvalidDataException("Missing AsrahanPre scene");
		AsrahanPreRun asrahanPreRun = OwnedRun(c, asrahanPreBattle.RunId);
		if (asrahanPreRun.State != AsrahanPreRun.RunState.Fighting || asrahanPreRun.Deadline <= Clock.GetUtcNow() || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || asrahanPreRun.Attempt != asrahanPreBattle.Attempt || state.Room != asrahanPreRun.Encounter.Room || state.Layer != asrahanPreRun.Encounter.Layer || !asrahanPreBattle.Members.Any((AsrahanPreBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("AsrahanPre life belongs to another scene");
		}
		return asrahanPreRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		AsrahanPreRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("AsrahanPre death is not owned");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.AsrahanPre.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), delegate(AsrahanPreRun next)
		{
			if (!next.Die(owner.Character, c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("AsrahanPre death generation changed");
			}
			return new AsrahanPreRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("AsrahanPre death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		AsrahanPreRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("AsrahanPre revive is not owned");
		}
		return runs.PrepareBattleUse(owner, state.AsrahanPre.RunId, Clock.GetUtcNow(), (AsrahanPreRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, c.ConnectionId, run.Attempt, death.Generation, Clock.GetUtcNow()));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		AsrahanPreRun run = OwnedScene(c, state);
		foreach (AsrahanPreBattle.Participant item in state.AsrahanPre.Members.Where((AsrahanPreBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await PublishLife(run, item, force: false, ct);
		}
	}

	private async Task PublishLife(AsrahanPreRun run, AsrahanPreBattle.Participant recipient, bool force, CancellationToken ct)
	{
		if (!recipient.State.Loaded || !run.Owns(recipient.Account, recipient.Character, recipient.Connection.ConnectionId))
		{
			return;
		}
		(string, int Retreats, long ConnectionId) potionKey = (run.Id.ToString("N"), Retreats: run.Retreats, ConnectionId: recipient.Connection.ConnectionId);
		PvfDungeonPotionCatalog potionRules = PotionRules;
		if (potionRules != null && !potionViews.Contains(potionKey) && run.State == AsrahanPreRun.RunState.Fighting)
		{
			int num = potionRules.Limit(rules.Dungeon) - run.Members.Single((AsrahanPreRun.Member m) => m.Character == recipient.Character).PotionsUsed;
			if (num < 0)
			{
				throw new InvalidDataException("Asrahan potion checkpoint exceeds current limit");
			}
			try
			{
				await Send(recipient.Connection, 0, 1584, BitConverter.GetBytes(num), ct);
				potionViews.Add(potionKey);
			}
			catch (IOException e)
			{
				Warn(e, recipient.Connection);
			}
		}
		foreach (AsrahanPreRun.Member item in run.Members.Where((AsrahanPreRun.Member m) => !m.Expired && m.LifeGeneration > 0))
		{
			DungeonCharacterLife life = new DungeonCharacterLife(item.Character, item.LifeGeneration, item.Dead, item.X, item.Y);
			(string, int Retreats, long ConnectionId, long Character) key = (run.Id.ToString("N"), Retreats: run.Retreats, ConnectionId: recipient.Connection.ConnectionId, Character: item.Character);
			if ((force && life.Dead) || !(lifeViews.GetValueOrDefault(key) == life))
			{
				try
				{
					byte[] body = checked(item.AutomaticRevive ? CharacterLifeCn115.ReviveRates((ushort)life.Character, rules.ReviveRates[0], rules.ReviveRates[1]) : CharacterLifeCn115.State((ushort)life.Character, !life.Dead, life.X, life.Y));
					await Send(recipient.Connection, 0, 32, body, ct);
					lifeViews[key] = life;
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "ASRAHAN-PRE", "Committed life retained: " + ex.Message, recipient.Connection.ConnectionId);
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
		if (adventure == null || OperationGate == null)
		{
			throw new InvalidOperationException("Asrahan Pre composition incomplete");
		}
		AsrahanPreRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (AsrahanPreRun run in array)
		{
			AsrahanPreRun.EntryContext entryContext = run.Entry ?? throw new InvalidDataException("Missing Asrahan Pre entry context");
			AsrahanPreRun.Member member = run.Members[0];
			string text = run.Id.ToString("N");
			active[text] = new SpecialDungeonOwner(member.Account, member.Character);
			parties.RestoreDormantRun(text, new Cn115PartyDirectory.SavedMember(member.Account, member.Character, member.Seat), entryContext.Server, entryContext.Channel, run.Leader, entryContext.Party, (from m in run.Members
				where !m.Expired && !run.Exited.Contains(m.Character)
				select new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray());
		}
		recovered = true;
		StartTimer();
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		string[] array = active.Keys.ToArray();
		foreach (string id in array)
		{
			await AdvanceAsync(id, ct);
		}
		if (c.Disconnected.IsCancellationRequested || c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long actor = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		if (c.QuestAdventure == null)
		{
			await Recruitment(c, ct);
		}
		SavedSpecialDungeon saved = counters.Find(account, actor);
		if (saved?.Content != "asrahan-pre")
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(account, actor);
		AsrahanPreRun run = runs.Find(specialDungeonOwner, saved.RunId, now);
		if (run.Closed)
		{
			return;
		}
		AsrahanPreRun.EntryContext entry = run.Entry;
		if ((object)entry == null || entry.Server != c.Cn115ServerNo || entry.Channel != c.Cn115ChannelNo)
		{
			return;
		}
		AsrahanPreRun.Member member = run.Members.Single((AsrahanPreRun.Member m) => m.Character == actor);
		if (member.Expired || run.Exited.Contains(actor))
		{
			return;
		}
		if (!run.Owns(account, actor, c.ConnectionId))
		{
			if (c.QuestAdventure != null || !member.DisconnectedAt.HasValue)
			{
				return;
			}
			string text = $"reconnect:{process}:{actor}:{c.ConnectionId}:{member.DisconnectedAt.Value.UtcTicks}";
			if ((object)runs.Execute(specialDungeonOwner, saved.RunId, text, Encoding.UTF8.GetBytes(text), now, delegate(AsrahanPreRun next)
			{
				if (!next.Reconnect(account, actor, c.ConnectionId, now))
				{
					throw new InvalidDataException("Asrahan Pre reconnect expired");
				}
				return new AsrahanPreRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
		}
		bool num = !connections.TryGetValue(actor, out GameConnectionState value) || value != c;
		connections[actor] = c;
		active.TryAdd(saved.RunId, specialDungeonOwner);
		if (num || parties.Find(c)?.RunId != saved.RunId)
		{
			Cn115PartyDirectory.Snapshot arg = parties.RestoreRun(c, saved.RunId, entry.Server, entry.Channel, run.Leader, entry.Party, (from m in run.Members
				where !m.Expired && !run.Exited.Contains(m.Character)
				select new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray());
			if (PublishParty != null)
			{
				await PublishParty(arg, ct);
			}
		}
		await Recruitment(c, ct);
		await AdvanceAsync(saved.RunId, ct);
		StartTimer();
	}

	private bool Commit(SpecialDungeonOwner owner, string id, string key, DateTimeOffset now, Action<AsrahanPreRun> change)
	{
		return (object)runs.Execute(owner, id, key, Encoding.UTF8.GetBytes(key), now, delegate(AsrahanPreRun next)
		{
			change(next);
			return new AsrahanPreRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null;
	}

	private void AdvanceState(AsrahanPreRun run, DateTimeOffset now)
	{
		foreach (AsrahanPreRun.Member item in run.Members.Where((AsrahanPreRun.Member m) => !m.Expired && !m.DisconnectedAt.HasValue && !run.Exited.Contains(m.Character)))
		{
			if (!connections.TryGetValue(item.Character, out GameConnectionState value) || value.ConnectionId != item.Connection || !Live(value, item))
			{
				run.Disconnect(item.Character, item.Connection, now);
			}
		}
		run.Advance(now);
		if (run.State == AsrahanPreRun.RunState.Suspended)
		{
			run.Resume(run.Leader, now);
		}
	}

	public async Task AdvanceAsync(string id, CancellationToken ct)
	{
		if (!active.TryGetValue(id, out SpecialDungeonOwner owner) || adventure == null)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		AsrahanPreRun run = runs.Find(owner, id, now);
		if (run == null)
		{
			active.Remove(id);
			return;
		}
		if (!run.Closed)
		{
			AsrahanPreRun asrahanPreRun = AsrahanPreRun.Restore(rules, template(run.Plan), run.Capture(), now, disconnect: false);
			AdvanceState(asrahanPreRun, now);
			if (!((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(run.Capture()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(asrahanPreRun.Capture())))
			{
				string key = $"advance:{counters.Find(owner.Account, owner.Character, id).Revision}";
				if (!Commit(owner, id, key, now, delegate(AsrahanPreRun next)
				{
					AdvanceState(next, now);
				}))
				{
					return;
				}
				run = runs.Find(owner, id, now);
			}
		}
		await Project(run, ct);
		AsrahanPreRun.VoteState vote = run.Vote;
		if ((object)vote != null && vote.Result == AsrahanPreRun.VoteResult.Accepted && (run.State != AsrahanPreRun.RunState.Retreated || vote.Kind == 1 || run.ReturnAt <= now))
		{
			if (!Commit(owner, id, "vote-apply:" + vote.Id, now, delegate(AsrahanPreRun next)
			{
				if (!next.ApplyVote(now))
				{
					throw new InvalidDataException("Asrahan Pre vote application changed");
				}
			}))
			{
				return;
			}
			run = runs.Find(owner, id, now);
			await Project(run, ct);
		}
		if (run.State == AsrahanPreRun.RunState.Countdown && run.ReadyAt <= now)
		{
			try
			{
				Cn115PartyDirectory.Snapshot party = parties.FindRun(id) ?? throw new InvalidDataException("Missing Asrahan Pre admission party");
				SpecialDungeonEconomy[] payment = Admission(party, run, now);
				if ((object)runs.Execute(owner, id, "admission", "admission"u8.ToArray(), now, delegate(AsrahanPreRun next)
				{
					if (!next.Admit(next.Leader, now))
					{
						throw new InvalidDataException("Asrahan Pre admission changed");
					}
					return new AsrahanPreRunStore.Transition(new byte[1] { 1 }, payment);
				}) == null)
				{
					return;
				}
			}
			catch (InvalidDataException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "ASRAHAN-PRE", "Admission cancelled: " + ex.Message, 0L);
				if (!Commit(owner, id, "admission-cancel", now, delegate(AsrahanPreRun next)
				{
					if (!next.Abandon(next.Leader))
					{
						throw new InvalidDataException("Cannot cancel Asrahan Pre admission");
					}
				}))
				{
					return;
				}
			}
			run = runs.Find(owner, id, now);
			await Project(run, ct);
			Cn115PartyDirectory.Snapshot snapshot = parties.FindRun(id);
			if ((object)snapshot != null && PublishParty != null)
			{
				await PublishParty(snapshot, ct);
			}
		}
		battles.TryGetValue(id, out AsrahanPreBattle battle);
		AsrahanPreRun.RunState state = run.State;
		bool flag = ((state == AsrahanPreRun.RunState.Retreated || (uint)(state - 7) <= 1u) ? true : false);
		if (flag && battle != null)
		{
			foreach (AsrahanPreBattle.Participant p in battle.Members)
			{
				try
				{
					await Return(p, run, run.State == AsrahanPreRun.RunState.Retreated, ct);
				}
				catch (IOException e)
				{
					Warn(e, p.Connection);
				}
			}
		}
		if (run.State == AsrahanPreRun.RunState.Suspended && battle != null)
		{
			foreach (AsrahanPreBattle.Participant member2 in battle.Members)
			{
				member2.State.Loaded = false;
			}
		}
		state = run.State;
		if ((state == AsrahanPreRun.RunState.Fighting || state == AsrahanPreRun.RunState.Succeeded) ? true : false)
		{
			Cn115PartyDirectory.Member[] online = Online(run);
			if (online.Length != 0)
			{
				if (run.ActorAttempt != run.Attempt)
				{
					int first = Math.Max(run.ActorNext, Math.Max(checked((int)run.Members.Max((AsrahanPreRun.Member m) => m.Character) + 1), online.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster)));
					if (!Commit(owner, id, $"actors:{run.Attempt}", now, delegate(AsrahanPreRun next)
					{
						if (!next.ReserveActors(first))
						{
							throw new InvalidDataException("Asrahan Pre actor reservation failed");
						}
					}))
					{
						return;
					}
					run = runs.Find(owner, id, now);
				}
				if (battle == null || battle.Attempt != run.Attempt)
				{
					AsrahanPreBattle asrahanPreBattle = battle;
					Dictionary<string, AsrahanPreBattle> dictionary = battles;
					string key2 = id;
					AsrahanPreBattle value;
					battle = (value = adventure.PrepareAsrahanPre(online, run, this));
					dictionary[key2] = value;
					foreach (AsrahanPreBattle.Participant p2 in battle.Members)
					{
						AsrahanPreBattle.Participant participant = asrahanPreBattle?.Members.SingleOrDefault((AsrahanPreBattle.Participant v) => v.Connection == p2.Connection);
						if ((object)participant != null && participant.EntrySent && participant.State.AsrahanPre != null && participant.State.Room != p2.State.Room)
						{
							p2.EntrySent = true;
							p2.State.EntryDirection = participant.State.EntryDirection;
							p2.State.AsrahanPrePlacement = participant.State.AsrahanPrePlacement;
						}
					}
				}
				battle.Roster.RemoveAll((AsrahanPreBattle.Participant participant2) => !run.Owns(participant2.Account, participant2.Character, participant2.Connection.ConnectionId) && (!run.Exited.Contains(participant2.Character) || participant2.Connection.QuestAdventure != participant2.State || participant2.Connection.Disconnected.IsCancellationRequested));
				Cn115PartyDirectory.Member[] array = online;
				foreach (Cn115PartyDirectory.Member member in array)
				{
					Cn115QuestAdventure.RebindAsrahanPre(battle, member, run);
				}
				Cn115QuestAdventure.RefreshAsrahanPre(battle, run);
				if (!run.Published && run.State == AsrahanPreRun.RunState.Fighting)
				{
					if (!Commit(owner, id, "publish", now, delegate(AsrahanPreRun next)
					{
						if (!next.Publish(next.Attempt))
						{
							throw new InvalidDataException("Asrahan Pre publication changed");
						}
					}))
					{
						return;
					}
					run = runs.Find(owner, id, now);
				}
				foreach (AsrahanPreBattle.Participant p in battle.Members.Where((AsrahanPreBattle.Participant participant2) => run.Owns(participant2.Account, participant2.Character, participant2.Connection.ConnectionId)))
				{
					try
					{
						if (!p.EntrySent)
						{
							await adventure.EnterAsrahanPreAsync(p, ct);
						}
						else if (!p.RoomSent)
						{
							await adventure.SendAsrahanPreRoomAsync(p, full: true, ct);
						}
					}
					catch (IOException e2)
					{
						Warn(e2, p.Connection);
					}
				}
				if (battle.Members.Count == online.Length && (run.State == AsrahanPreRun.RunState.Succeeded || online.Length == run.Members.Count((AsrahanPreRun.Member m) => !m.Expired)) && battle.Members.All((AsrahanPreBattle.Participant participant2) => participant2.EntrySent && participant2.RoomSent && participant2.LoadingRequested))
				{
					foreach (AsrahanPreBattle.Participant p3 in battle.Members.Where((AsrahanPreBattle.Participant participant2) => !participant2.State.Loaded))
					{
						try
						{
							if (run.State != AsrahanPreRun.RunState.Fighting || Commit(new SpecialDungeonOwner(p3.Account, p3.Character), id, $"load:{run.Attempt}:{p3.Character}:{p3.Connection.ConnectionId}", now, delegate(AsrahanPreRun next)
							{
								if (!next.Load(p3.Character, p3.Connection.ConnectionId, run.Attempt, now))
								{
									throw new InvalidDataException("Asrahan Pre loading changed");
								}
							}))
							{
								await adventure.LoadAsrahanPreAsync(p3, ct);
								await ReplayRoom(run, p3, ct);
							}
						}
						catch (IOException e3)
						{
							p3.State.Loaded = false;
							Warn(e3, p3.Connection);
						}
					}
				}
			}
		}
		if (battle != null)
		{
			await PublishQuests(run, ct);
			foreach (AsrahanPreBattle.Participant p in battle.Members.Where((AsrahanPreBattle.Participant participant2) => participant2.State.Loaded && run.Owns(participant2.Account, participant2.Character, participant2.Connection.ConnectionId)))
			{
				await PublishLife(run, p, force: false, ct);
				if (run.State != AsrahanPreRun.RunState.Succeeded || !run.RewardsFrozen)
				{
					continue;
				}
				try
				{
					if (!p.ClearSent)
					{
						await adventure.ClearAsrahanPreAsync(p, ct);
						p.ClearSent = true;
					}
					if (!p.RewardSent && (object)runs.Claim(new SpecialDungeonOwner(p.Account, p.Character), id, rewards, now) != null)
					{
						await inventory.SendBagsAsync(p.Connection, characters.Find(p.Account, p.Character), ct);
						await Send(p.Connection, 0, 2433, awards.View(run), ct);
						p.RewardSent = true;
					}
				}
				catch (IOException e4)
				{
					Warn(e4, p.Connection);
				}
			}
			foreach (AsrahanPreBattle.Participant p in battle.Members.Where((AsrahanPreBattle.Participant participant2) => run.Closed || run.Exited.Contains(participant2.Character)))
			{
				try
				{
					await Return(p, run, waiting: false, ct);
				}
				catch (IOException e5)
				{
					Warn(e5, p.Connection);
				}
			}
		}
		Cn115PartyDirectory.Snapshot snapshot2 = parties.FindRun(id);
		if ((object)snapshot2 != null)
		{
			HashSet<long> remaining = (from m in run.Members
				where !m.Expired && !run.Exited.Contains(m.Character)
				select m.Character).ToHashSet();
			if (snapshot2.Leader != run.Leader || !snapshot2.Members.Select((Cn115PartyDirectory.Member m) => m.Character).ToHashSet().SetEquals(remaining))
			{
				Cn115PartyDirectory.Snapshot snapshot3 = parties.PruneRun(id, run.Leader, remaining);
				foreach (Cn115PartyDirectory.Member item in snapshot2.Members.Where(delegate(Cn115PartyDirectory.Member m)
				{
					if (!remaining.Contains(m.Character))
					{
						GameConnectionState connection = m.Connection;
						if (connection != null)
						{
							return Live(connection, new AsrahanPreRun.Member(m.Account, m.Character, connection.ConnectionId, m.Seat));
						}
					}
					return false;
				}))
				{
					departures.TryAdd((item.Connection.ConnectionId, item.Character), new Departure(snapshot2, item)
					{
						Step = 1
					});
				}
				if (snapshot3.Members.Length != 0 && PublishParty != null)
				{
					try
					{
						await PublishParty(snapshot3, ct);
					}
					catch (IOException ex2)
					{
						log.Write(ProtocolLogLevel.Warn, "ASRAHAN-PRE", ex2.Message, 0L);
					}
				}
			}
		}
		await RetryDepartures(ct);
		if (run.Closed && (battle == null || battle.Members.All((AsrahanPreBattle.Participant participant2) => participant2.Connection.QuestAdventure != participant2.State || participant2.Connection.Disconnected.IsCancellationRequested)))
		{
			parties.ReleaseRun(id, disband: false);
			active.Remove(id);
			battles.Remove(id);
			(string, int, int, int)[] array2 = pendingLoot.Keys.Where<(string, int, int, int)>(((string Run, int Room, int Layer, int Slot) k) => k.Run == id).ToArray();
			foreach ((string, int, int, int) key3 in array2)
			{
				pendingLoot.Remove(key3);
			}
			(string, int, long, long)[] array3 = lifeViews.Keys.Where<(string, int, long, long)>(((string Run, int Retreats, long Connection, long Character) k) => k.Run == id).ToArray();
			foreach ((string, int, long, long) key4 in array3)
			{
				lifeViews.Remove(key4);
			}
			(string, long)[] array4 = informationViews.Keys.Where<(string, long)>(((string Run, long Connection) k) => k.Run == id).ToArray();
			foreach ((string, long) key5 in array4)
			{
				informationViews.Remove(key5);
			}
			array4 = beastViews.Keys.Where<(string, long)>(((string Run, long Connection) k) => k.Run == id).ToArray();
			foreach ((string, long) key6 in array4)
			{
				beastViews.Remove(key6);
			}
			array4 = voteViews.Keys.Where<(string, long)>(((string Run, long Connection) k) => k.Run == id).ToArray();
			foreach ((string, long) key7 in array4)
			{
				voteViews.Remove(key7);
			}
			pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
			potionViews.RemoveWhere(((string Run, int Retreats, long Connection) k) => k.Run == id);
		}
	}

	private Task Return(AsrahanPreBattle.Participant p, AsrahanPreRun run, bool waiting, CancellationToken ct)
	{
		return adventure.ReturnAsrahanPreAsync(p, waiting ? checked(new AsrahanPreRun.ReturnTown(p.Character, (uint)rules.Waiting.Town, (uint)rules.Waiting.Index, (ushort)rules.Waiting.X, (ushort)rules.Waiting.Y)) : run.Entry.Returns.Single((AsrahanPreRun.ReturnTown t) => t.Character == p.Character), ct);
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
					string[] array = active.Keys.ToArray();
					foreach (string id in array)
					{
						try
						{
							await AdvanceAsync(id, stopping.Token);
						}
						catch (Exception ex) when (!(ex is OperationCanceledException))
						{
							log.Write(ProtocolLogLevel.Warn, "ASRAHAN-PRE", "Timer retained " + id + ": " + ex.Message, 0L);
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
		if (drops.Dungeon != rules.Dungeon || drops.Channel != "dgn_normal")
		{
			throw new InvalidDataException("Different Asrahan Pre drop channel");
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

	private AsrahanPreRun.GroundDrop[] RollLoot(AsrahanPreRun run, AsrahanPreBattle battle, int room, int layer, int slot, byte[] record)
	{
		if (battle.Profile.DisableDrop || battle.Members[0].State.CurrentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<AsrahanPreRun.GroundDrop>();
		}
		(string, int, int, int) key = (battle.RunId, room, layer, slot);
		if (pendingLoot.TryGetValue(key, out AsrahanPreRun.GroundDrop[] value))
		{
			return value;
		}
		uint num = Math.Max(1u, Math.Max(checked(run.GroundDrops.Select((AsrahanPreRun.GroundDrop d) => d.Key).DefaultIfEmpty(0u).Max() + 1), battle.Members.Max((AsrahanPreBattle.Participant m) => m.Connection.NextOrdinaryDrop)));
		List<AsrahanPreRun.GroundDrop> list = new List<AsrahanPreRun.GroundDrop>();
		foreach (AsrahanPreBattle.Participant item in battle.Members.Where((AsrahanPreBattle.Participant p) => p.State.Loaded && p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			byte[][] array = RollGroundCores(battle.Profile, record);
			foreach (byte[] core in array)
			{
				if (num == uint.MaxValue)
				{
					throw new InvalidDataException("AsrahanPre ground object keys exhausted");
				}
				list.Add(new AsrahanPreRun.GroundDrop(item.Character, num++, room, layer, slot, core));
			}
		}
		foreach (AsrahanPreBattle.Participant member in battle.Members)
		{
			member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, num);
		}
		return pendingLoot[key] = list.ToArray();
	}

	private Task SendLootDeath(AsrahanPreRun run, AsrahanPreBattle.Participant p, ushort actor, CancellationToken ct)
	{
		byte[][] records = p.State.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return Task.CompletedTask;
		}
		DungeonDropCn115.Drop[] drops = (from d in run.GroundDrops
			where d.Character == p.Character && d.Room == p.State.Room && d.Layer == p.State.Layer && d.MonsterSlot == slot && !d.PickedSlot.HasValue
			select checked(new DungeonDropCn115.Drop(d.Key, d.Core, 0u, (ushort)p.Character, (ushort)p.Character))).ToArray();
		return adventure.SendTotalWarLootDeath(p.Connection, actor, drops, records[slot][13] == 3, ct);
	}

	private async Task ReplayRoom(AsrahanPreRun run, AsrahanPreBattle.Participant p, CancellationToken ct)
	{
		foreach (ushort item in p.State.Dead)
		{
			await SendLootDeath(run, p, item, ct);
		}
		await PublishLife(run, p, force: true, ct);
		pendingQuests.Add((run.Id.ToString("N"), p.Connection.ConnectionId));
	}

	private async Task PickLoot(GameConnectionState c, AsrahanPreRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		uint? key = DungeonDropCn115.PickupKey(body);
		AsrahanPreRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((AsrahanPreRun.GroundDrop d) => d.Key == key && d.Character == owner.Character && d.Room == state.Room && d.Layer == state.Layer);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing AsrahanPre loot owner");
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
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, state.AsrahanPre.RunId, c.ConnectionId, state.AsrahanPre.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
		if ((object)specialDungeonCommitResult == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		await adventure.SendTotalWarPickup(c, specialDungeonCommitResult.Response, ct);
		await inventory.SendBagsAsync(c, player, ct);
		pendingQuests.Add((run.Id.ToString("N"), c.ConnectionId));
		await PublishQuests(run, ct);
	}

	private async Task PublishQuests(AsrahanPreRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		if (adventure == null || !battles.TryGetValue(id, out AsrahanPreBattle battle))
		{
			return;
		}
		pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id && !battle.Members.Any(delegate(AsrahanPreBattle.Participant m)
		{
			GameConnectionState connection = m.Connection;
			return connection != null && connection.ConnectionId == k.Connection && run.Owns(m.Account, m.Character, connection.ConnectionId);
		}));
		foreach (AsrahanPreBattle.Participant member in battle.Members)
		{
			GameConnectionState c = member.Connection;
			if (c != null && pendingQuests.Contains((id, c.ConnectionId)) && run.Owns(member.Account, member.Character, c.ConnectionId))
			{
				try
				{
					await adventure.PublishAsrahanPreQuests(c, ct);
					pendingQuests.Remove((id, c.ConnectionId));
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "ASRAHAN-PRE", "Quest projection retained: " + ex.Message, c.ConnectionId);
				}
			}
		}
	}

	private async Task Entrance(GameConnectionState c, CancellationToken ct)
	{
		if (channel.Matches(c))
		{
			SpecialDungeonOwner specialDungeonOwner = Owner(c);
			string week = period(Clock.GetUtcNow());
			byte[] array = AsrahanPreCn115.EntryCounts(rules.Dungeon, checked((byte)runs.RemainingEntries(specialDungeonOwner, week)));
			byte[] reward = AsrahanPreCn115.RewardCounts(runs.DisplayedRewards(specialDungeonOwner, week));
			byte[] array2 = array;
			byte[] array3 = reward;
			int num = 0;
			byte[] array4 = new byte[array2.Length + array3.Length];
			ReadOnlySpan<byte> readOnlySpan = new ReadOnlySpan<byte>(array2);
			readOnlySpan.CopyTo(new Span<byte>(array4).Slice(num, readOnlySpan.Length));
			num += readOnlySpan.Length;
			ReadOnlySpan<byte> readOnlySpan2 = new ReadOnlySpan<byte>(array3);
			readOnlySpan2.CopyTo(new Span<byte>(array4).Slice(num, readOnlySpan2.Length));
			_ = num + readOnlySpan2.Length;
			byte[] current = array4;
			(long ConnectionId, long Character) key = (ConnectionId: c.ConnectionId, Character: specialDungeonOwner.Character);
			if (!entranceViews.TryGetValue(key, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)current))
			{
				await Send(c, 0, 537, array, ct);
				await Send(c, 0, 1434, reward, ct);
				entranceViews[key] = current;
			}
		}
	}

	private async Task Recruitment(GameConnectionState c, CancellationToken ct)
	{
		if (adventure == null || !channel.CanEnter(c) || c.QuestAdventure != null)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot != null && Matches(snapshot) && c.QuestTownId == rules.Recruiting.Town && c.QuestTownArea == rules.Recruiting.Index)
		{
			await adventure.ReturnLegionCampAsync(snapshot.Members.Single((Cn115PartyDirectory.Member m) => m.Connection == c), new PvfLegionCatalog.Area(rules.Waiting.Town, rules.Waiting.Index, rules.Waiting.X, rules.Waiting.Y), ct);
		}
		await Entrance(c, ct);
	}

	private byte[] Information(AsrahanPreRun run, long actor, DateTimeOffset now)
	{
		AsrahanPreRun.RunState runState = run.SuspendedState ?? run.State;
		int num;
		switch (runState)
		{
		case AsrahanPreRun.RunState.Ready:
			num = 0;
			break;
		case AsrahanPreRun.RunState.Countdown:
		case AsrahanPreRun.RunState.Selecting:
			num = 1;
			break;
		case AsrahanPreRun.RunState.Fighting:
			num = 2;
			break;
		case AsrahanPreRun.RunState.Retreated:
			num = 6;
			break;
		case AsrahanPreRun.RunState.Succeeded:
		case AsrahanPreRun.RunState.Complete:
			num = 5;
			break;
		default:
			num = 3;
			break;
		}
		int state = num;
		DateTimeOffset? dateTimeOffset = runState switch
		{
			AsrahanPreRun.RunState.Countdown => run.ReadyAt, 
			AsrahanPreRun.RunState.Fighting => run.Deadline, 
			AsrahanPreRun.RunState.Retreated => run.ReturnAt, 
			_ => null, 
		};
		checked
		{
			int countdown;
			if (dateTimeOffset.HasValue)
			{
				DateTimeOffset valueOrDefault = dateTimeOffset.GetValueOrDefault();
				countdown = Math.Max(0, (int)Math.Ceiling((valueOrDefault - now).TotalSeconds));
			}
			else
			{
				countdown = 0;
			}
			return AsrahanPreCn115.Info(new AsrahanPreCn115.Information(state, 0, countdown, (byte)run.UsedCoins, (byte)run.CoinLimit, run.Retreats, (int)(run.Deadline?.ToUnixTimeSeconds() ?? 0), run.SelectedBeast, run.BeastProgress, run.FinalUnlocked, run.Plan.BossOrder, run.Plan.BossOrder.Select((int b) => (!run.Defeated.Contains(b)) ? b : 0).ToArray(), run.Plan.MemoryKeys, (from m in Enumerable.Range(1, 4)
				select run.Memories.Contains(m) ? m : 0).ToArray(), run.Weather(actor), 0));
		}
	}

	private async Task Project(AsrahanPreRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		DateTimeOffset now = Clock.GetUtcNow();
		Cn115PartyDirectory.Member[] array = Online(run);
		foreach (Cn115PartyDirectory.Member member in array)
		{
			GameConnectionState c = member.Connection;
			(string id, long ConnectionId) key = (id: id, ConnectionId: c.ConnectionId);
			try
			{
				byte[] body = Information(run, member.Character, now);
				if (!informationViews.TryGetValue(key, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
				{
					await Send(c, 0, 2432, body, ct);
					informationViews[key] = body;
					if (run.State == AsrahanPreRun.RunState.Selecting)
					{
						beastViews.Remove(key);
					}
				}
				bool open = run.State == AsrahanPreRun.RunState.Selecting;
				if (!beastViews.TryGetValue(key, out var value2) || value2 != open)
				{
					await Send(c, 0, 2434, AsrahanPreCn115.Beasts(open, run.Plan.OfferedBeasts), ct);
					beastViews[key] = open;
				}
				AsrahanPreRun.VoteState vote = run.Vote;
				if ((object)vote != null)
				{
					(Guid Vote, byte[] Body) previous = voteViews.GetValueOrDefault(key);
					if (previous.Vote != vote.Id)
					{
						await Send(c, 0, 2174, DungeonVoteCn115.Open(vote.Kind, ((vote.Kind == 0) ? rules.StartVoteText : rules.GiveUpVoteText)[run.Plan.Mode]), ct);
					}
					int status = vote.Result switch
					{
						AsrahanPreRun.VoteResult.Pending => 0, 
						AsrahanPreRun.VoteResult.Accepted => 1, 
						AsrahanPreRun.VoteResult.Cancelled => 3, 
						_ => 2, 
					};
					int[] array2 = new int[8];
					AsrahanPreRun.VoteMember[] members = vote.Members;
					foreach (AsrahanPreRun.VoteMember voteMember in members)
					{
						array2[voteMember.Seat] = voteMember.Choice;
					}
					byte[] update = DungeonVoteCn115.Update(status, array2);
					if (previous.Vote != vote.Id || !((ReadOnlySpan<byte>)previous.Body.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)update))
					{
						await Send(c, 0, 2175, update, ct);
						voteViews[key] = (vote.Id, update);
					}
				}
				await Entrance(c, ct);
			}
			catch (IOException e)
			{
				Warn(e, c);
			}
		}
	}
}
