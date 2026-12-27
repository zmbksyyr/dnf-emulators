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

public sealed class Cn115AssaultPreparation(Cn115PartyDirectory parties, AssaultRunStore runs, SqliteSpecialDungeonStore counters, PvfAssaultCatalog catalog, Func<int, PvfLegacyRaidScene> template, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115Inventory inventory, Cn115AssaultAdmission admission, Cn115Fatigue fatigue, Func<DateTimeOffset, AssaultRunStore.Period> period, int disconnectSeconds, IProtocolLog log) : IAsyncDisposable
{
	private sealed record Selected(long Account, long Character, string Day, int Dungeon, byte[] Request);

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private readonly Dictionary<long, GameConnectionState> connections = new Dictionary<long, GameConnectionState>();

	private readonly Dictionary<string, AssaultBattle> battles = new Dictionary<string, AssaultBattle>();

	private readonly HashSet<(string Run, long Connection)> admissionViews = new HashSet<(string, long)>();

	private Cn115QuestAdventure? adventure;

	private readonly Dictionary<(string Run, long Attempt, long Connection, long Character), DungeonCharacterLife> lifeViews = new Dictionary<(string, long, long, long), DungeonCharacterLife>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timerLoop;

	private bool recovered;

	private readonly Dictionary<(long Connection, long Character), byte[]> entranceViews = new Dictionary<(long, long), byte[]>();

	private readonly Dictionary<(string Run, int Room, int Layer, int Slot), AssaultRun.GroundDrop[]> pendingLoot = new Dictionary<(string, int, int, int), AssaultRun.GroundDrop[]>();

	private readonly HashSet<(string Run, long Connection)> pendingQuests = new HashSet<(string, long)>();

	private readonly Dictionary<long, Selected> selections = new Dictionary<long, Selected>();

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; set; }

	public Cn115AssaultAwards? Awards { get; private set; }

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; set; }

	public async Task<bool> HandleBattleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.AccountId.HasValue && c.Session.SelectedCharacterId.HasValue)
		{
			byte[] keys = c.Cn115KeyMaterial;
			if (keys != null && keys.Length == 334 && frame.Length >= 13)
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
				bool flag2 = opcode == 16 && frame.Length == 45;
				Cn115DungeonEntry? cn115DungeonEntry = (flag2 ? Cn115DungeonEntry.Parse(Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false)) : ((Cn115DungeonEntry?)null));
				SavedSpecialDungeon savedSpecialDungeon = counters.Find(Owner(c).Account, Owner(c).Character);
				Selected selected = Selection(c);
				checked
				{
					if (opcode == 15 && frame.Length == 21 && (object)savedSpecialDungeon == null && c.QuestAdventure == null && (object)selected != null && admission.AtGate(c) && adventure != null && Cn115DungeonEntry.IsMenuRequest(Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false), (uint)selected.Dungeon))
					{
						await adventure.MenuTayberrsAsync(c, template(selected.Dungeon).Profile, ct);
						return true;
					}
					if (!(savedSpecialDungeon?.Content == "assault") && c.QuestAdventure?.Assault == null && (!cn115DungeonEntry.HasValue || (!catalog.Missions.ContainsKey((int)cn115DungeonEntry.Value.Dungeon) && !catalog.DisplayRoots.Contains((int)cn115DungeonEntry.Value.Dungeon))))
					{
						return false;
					}
				}
				try
				{
					if (flag2 && cn115DungeonEntry.HasValue)
					{
						Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
						if (valueOrDefault.Quest == 0 && catalog.Missions.TryGetValue(checked((int)valueOrDefault.Dungeon), out PvfAssaultCatalog.Mission value) && valueOrDefault.Difficulty == value.Difficulty && selected?.Dungeon == value.Dungeon)
						{
							if ((object)savedSpecialDungeon != null)
							{
								AssaultRun assaultRun = runs.Find(Owner(c), savedSpecialDungeon.RunId, Clock.GetUtcNow());
								if (assaultRun == null || assaultRun.State != AssaultRun.RunState.Ready)
								{
									goto IL_068b;
								}
							}
							await Enter(c, value.Dungeon, frame, ct);
							return true;
						}
					}
					goto IL_068b;
					IL_1286:
					SpecialDungeonOwner owner;
					string id;
					if (!Awards.Claim(owner, id, Clock.GetUtcNow()))
					{
						return true;
					}
					AssaultRun run = OwnedRun(c, id);
					await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
					AssaultBattle battle;
					foreach (AssaultBattle.Participant item in battle.Members.Where((AssaultBattle.Participant m) => m.State.Settled && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
					{
						try
						{
							await Send(item.Connection, 1, 71, Awards.Selection(run), ct);
						}
						catch (IOException e)
						{
							Warn(e, item.Connection);
						}
						catch (OperationCanceledException ex) when (Cn110CardSelectionFanoutR64.IsDisconnectedRecipient(ex, item.Connection, ct))
						{
							Warn(ex, item.Connection);
						}
					}
					goto IL_0684;
					IL_068b:
					if ((object)savedSpecialDungeon == null)
					{
						return true;
					}
					id = savedSpecialDungeon.RunId;
					await AdvanceAsync(id, ct);
					run = OwnedRun(c, id);
					owner = Owner(c);
					QuestAdventureState state = c.QuestAdventure;
					if (state == null)
					{
						goto IL_1d07;
					}
					battle = state.Assault;
					if (battle == null || battle.RunId != id || battle.Attempt != run.Attempt)
					{
						goto IL_1d07;
					}
					AssaultBattle.Participant p = battle.Members.SingleOrDefault((AssaultBattle.Participant participant2) => participant2.Connection == c && participant2.State == state);
					if ((object)p == null || !p.EntrySent || !p.RoomSent)
					{
						return true;
					}
					flag = opcode == 42 && frame.Length == 13 && owner.Character == run.Leader;
					if (flag)
					{
						flag = (uint)(run.State - 1) <= 1u;
					}
					if (flag)
					{
						string key = "abandon";
						foreach (AssaultRun.Member member in run.Members)
						{
							SaveReturn(run, member.Character);
						}
						if ((object)runs.Execute(owner, id, key, "abandon"u8.ToArray(), Clock.GetUtcNow(), (AssaultRun next) =>
						{
							if (!next.Abandon(owner.Character))
							{
								throw new InvalidDataException("Assault exit changed");
							}
							return new AssaultRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) != null)
						{
							await Send(c, 1, 42, new byte[1] { 1 }, ct);
							await AdvanceAsync(id, ct);
						}
						return true;
					}
					if (opcode == 42 && frame.Length == 13 && run.State == AssaultRun.RunState.Succeeded && run.CardsFrozen)
					{
						if (!Awards.Claim(owner, id, Clock.GetUtcNow()))
						{
							return true;
						}
						SaveReturn(run, owner.Character);
						string text = $"exit:{owner.Character}";
						if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (AssaultRun next) =>
						{
							if (!next.Exit(owner.Character))
							{
								throw new InvalidDataException("Assault clear exit changed");
							}
							return new AssaultRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) == null)
						{
							return true;
						}
						await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
						await Send(c, 1, 42, new byte[1] { 1 }, ct);
						await AdvanceAsync(id, ct);
						return true;
					}
					byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
					flag = opcode == 37 && array.Length == 16 && ((ReadOnlySpan<byte>)array.AsSpan()).IndexOfAnyExcept((byte)0) < 0;
					if (flag)
					{
						AssaultRun.RunState state2 = run.State;
						flag = ((state2 == AssaultRun.RunState.Fighting || state2 == AssaultRun.RunState.Succeeded) ? true : false);
					}
					if (flag)
					{
						p.LoadingRequested = true;
						await AdvanceAsync(id, ct);
						return true;
					}
					if (!state.Loaded || state.Room != run.Encounter.Room || state.Layer != run.Encounter.Layer)
					{
						return true;
					}
					ushort num = opcode;
					if (((num == 46 || (uint)(num - 69) <= 3u || num == 1426) ? 1 : 0) != 0)
					{
						if (run.State != AssaultRun.RunState.Succeeded || !run.CardsFrozen || !p.ClearSent)
						{
							return true;
						}
						if (opcode == 46 && Cn110SettlementRequest.HasSupportedBodyLength(array.Length))
						{
							await adventure.CardsAssaultAsync(p, Awards.View(run, owner.Character, Convert.FromHexString(battle.Profile.RewardsHex)), ct);
							p.RewardSent = true;
							return true;
						}
						if (!p.RewardSent)
						{
							return true;
						}
						if (opcode == 69 && array.Length == 0)
						{
							await adventure.AcknowledgeSeonCardAsync(c, 69, ct);
						}
						else if (opcode == 70 && array.Length == 0)
						{
							await Cn110PartyDungeonSettlement.OpenFreeCards(c, owner, () => Awards.Claim(owner, id, Clock.GetUtcNow()), Awards.Layout(run), () => Awards.Selection(OwnedRun(c, id)), () => inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct), (ushort code, byte[] payload) => Send(c, 1, code, payload, ct), () => adventure.SendSettlementCardsClosed261Async(c, battle.Profile.Id, ct));
						}
						else
						{
							if (opcode == 71)
							{
								byte? b = DungeonCardSelectionCn115.FreeRequest(array);
								if (b.HasValue)
								{
									byte valueOrDefault2 = b.GetValueOrDefault();
									if (valueOrDefault2 == p.Seat)
									{
										goto IL_1286;
									}
								}
							}
							if (opcode == 1426 && array.Length == 0)
							{
								goto IL_1286;
							}
							if (opcode == 72 && array.Length == 16 && array[0] == 1 && array[1] <= 2 && array[2] <= 1 && ((ReadOnlySpan<byte>)array.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
							{
								if (!Awards.Claim(owner, id, Clock.GetUtcNow()))
								{
									return true;
								}
								AssaultBattle.Participant[] fanout = ((owner.Character == run.Leader) ? battle.Members.Where((AssaultBattle.Participant m) => m != p && m.Connection.QuestAdventure == m.State && m.RewardSent && !m.Connection.Disconnected.IsCancellationRequested && m.Connection.Session.AccountId == m.Account && m.Connection.Session.SelectedCharacterId == m.Character && Awards.Claim(new SpecialDungeonOwner(m.Account, m.Character), id, Clock.GetUtcNow())).ToArray() : Array.Empty<AssaultBattle.Participant>());
								string text2 = $"exit:{owner.Character}";
								SaveReturn(run, owner.Character);
								AssaultBattle.Participant[] array2 = fanout;
								foreach (AssaultBattle.Participant participant in array2)
								{
									SaveReturn(run, participant.Character);
								}
								if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (AssaultRun next) =>
								{
									if (!next.Exit(owner.Character))
									{
										throw new InvalidDataException("Assault result exit changed");
									}
									AssaultBattle.Participant[] array4 = fanout;
									foreach (AssaultBattle.Participant participant2 in array4)
									{
										next.Exit(participant2.Character);
									}
									return new AssaultRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
								}) == null)
								{
									return true;
								}
								p.ExitOption = array[1];
								await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
								AssaultBattle.Participant[] array3 = fanout;
								foreach (AssaultBattle.Participant item in array3)
								{
									item.ExitOption = array[1];
									try
									{
										await inventory.SendBagsAsync(item.Connection, characters.Find(item.Account, item.Character), ct);
									}
									catch (Exception ex2) when (ex2 is IOException || (ex2 is OperationCanceledException && !ct.IsCancellationRequested))
									{
										Warn(ex2, item.Connection);
									}
								}
								await AdvanceAsync(id, ct);
							}
						}
						goto IL_0684;
					}
					flag = opcode == 43 && array.Length == 24;
					if (flag)
					{
						AssaultRun.RunState state3 = run.State;
						flag = ((state3 == AssaultRun.RunState.Fighting || state3 == AssaultRun.RunState.Succeeded) ? true : false);
					}
					if (flag)
					{
						await PickLoot(c, run, state, array, ct);
						return true;
					}
					if (run.State != AssaultRun.RunState.Fighting || run.Members.Single((AssaultRun.Member m) => m.Character == owner.Character).Dead || battle.Members.Count != Enumerable.Count(run.Members, (AssaultRun.Member m) => !m.Expired) || battle.Members.Any((AssaultBattle.Participant m) => !m.State.Loaded || m.Connection.QuestAdventure != m.State))
					{
						return true;
					}
					if (opcode != 39)
					{
						goto IL_05c0;
					}
					int num4 = array.Length;
					if (num4 < 88 || num4 > 512 || array.Length % 8 != 0)
					{
						goto IL_05c0;
					}
					await MonsterDied(c, run, state, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
					goto end_IL_042e;
					IL_1d07:
					return true;
					IL_05c0:
					if (opcode == 45 && array.Length == 128)
					{
						await Move(c, run, state, frame, array, ct);
					}
					goto end_IL_042e;
					IL_0684:
					return true;
					end_IL_042e:;
				}
				catch (Exception ex3) when (((ex3 is InvalidDataException || ex3 is ArgumentException || ex3 is OverflowException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "ASSAULT", $"C{opcode} rejected: {ex3.Message}", c.ConnectionId);
				}
				return true;
			}
		}
		return false;
	}

	private void SaveReturn(AssaultRun run, long character)
	{
		AssaultRun.Member member = run.Members.Single((AssaultRun.Member m) => m.Character == character);
		AssaultRun.ReturnTown returnTown = run.Entry.Returns.Single((AssaultRun.ReturnTown t) => t.Character == character);
		CharacterRecord characterRecord = characters.Find(member.Account, character) ?? throw new InvalidDataException("Missing Assault return owner");
		if (!characters.SaveLocation(member.Account, character, new CharacterLocation(returnTown.Town, returnTown.Area, returnTown.X, returnTown.Y, characterRecord.TownState)))
		{
			throw new InvalidDataException("Assault return location conflict");
		}
	}

	private async Task MonsterDied(GameConnectionState c, AssaultRun run, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return;
		}
		AssaultBattle battle = state.Assault;
		int room = state.Room;
		int layer = state.Layer;
		byte[] record = records[slot];
		SpecialDungeonOwner owner = Owner(c);
		if (run.Encounter.ActorAlive(room, layer, slot))
		{
			AssaultRun.GroundDrop[] drops = RollLoot(run, battle, room, layer, slot, record);
			uint monster = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
			string key = $"kill:{room}:{layer}:{slot}";
			long[] present = (from participant in battle.Members
				where participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && participant.State.Room == room && participant.State.Layer == layer && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)
				select participant.Character).ToArray();
			if ((object)runs.Execute(owner, battle.RunId, key, Encoding.UTF8.GetBytes($"{key}:{monster}"), Clock.GetUtcNow(), (AssaultRun next) =>
			{
				if (!next.Kill(owner.Character, c.ConnectionId, battle.Attempt, room, layer, slot, monster, present, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Assault monster ownership changed");
				}
				if (!battle.Profile.DisableDrop)
				{
					next.AddGroundDrops(room, layer, slot, drops);
				}
				SpecialDungeonEconomy[] economy = adventure.AssaultKillExperience(battle, next, record).Select((KeyValuePair<SpecialDungeonOwner, SpecialDungeonExperience> keyValuePair) =>
				{
					KeyValuePair<SpecialDungeonOwner, SpecialDungeonExperience> keyValuePair2 = keyValuePair;
					SpecialDungeonOwner key2 = keyValuePair2.Key;
					SqliteInventoryStore sqliteInventoryStore = storage;
					keyValuePair2 = keyValuePair;
					long account = keyValuePair2.Key.Account;
					keyValuePair2 = keyValuePair;
					SpecialDungeonEconomy specialDungeonEconomy = new SpecialDungeonEconomy(key2, checked((uint)sqliteInventoryStore.Gold(account, keyValuePair2.Key.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>());
					keyValuePair2 = keyValuePair;
					specialDungeonEconomy.Experience = keyValuePair2.Value;
					return specialDungeonEconomy;
				}).ToArray();
				return new AssaultRunStore.Transition(new byte[1] { 1 }, economy)
				{
					Quests = adventure.AssaultQuestPlan(battle, next, record, battle.RunId + ":" + key)
				};
			}) == null)
			{
				return;
			}
			run = OwnedRun(c, battle.RunId);
			pendingLoot.Remove((battle.RunId, room, layer, slot));
			foreach (AssaultBattle.Participant member in battle.Members)
			{
				pendingQuests.Add((battle.RunId, member.Connection.ConnectionId));
			}
		}
		Cn115QuestAdventure.RefreshAssault(battle, run);
		foreach (AssaultBattle.Participant p in battle.Members.Where((AssaultBattle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			try
			{
				await SendLootDeath(run, p, actor, ct);
			}
			catch (IOException e)
			{
				Warn(e, p.Connection);
			}
			catch (OperationCanceledException ex) when (Cn110PartyDeathFanoutR66.IsDisconnectedRecipient(ex, p.Connection, ct))
			{
				Warn(ex, p.Connection);
			}
		}
		await AdvanceAsync(battle.RunId, ct);
	}

	private async Task Move(GameConnectionState c, AssaultRun run, QuestAdventureState state, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		AssaultBattle battle = state.Assault;
		SpecialDungeonOwner owner = Owner(c);
		string key = $"move:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		if (owner.Character != run.Leader || (object)counters.FindReceipt(owner.Account, owner.Character, battle.RunId, key, body) != null)
		{
			return;
		}
		int x = body[0];
		int y = body[1];
		byte[] prefix = state.CurrentRoom.Map.Prefix;
		bool layer = prefix[0] == x && prefix[1] == y;
		if ((object)runs.Execute(owner, battle.RunId, key, body, Clock.GetUtcNow(), (AssaultRun next) =>
		{
			if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, x, y, layer))
			{
				throw new InvalidDataException("Assault door unavailable");
			}
			return new AssaultRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		run = OwnedRun(c, battle.RunId);
		int num = x - prefix[0];
		int num2 = y - prefix[1];
		byte? b;
		switch (num)
		{
		case -1:
			if (num2 == 0)
			{
				b = 0;
				break;
			}
			goto default;
		case 1:
			if (num2 == 0)
			{
				b = 1;
				break;
			}
			goto default;
		case 0:
			if (num2 != -1)
			{
				if (num2 == 1)
				{
					b = 3;
					break;
				}
				goto default;
			}
			b = 2;
			break;
		default:
			b = null;
			break;
		}
		byte? entryDirection = b;
		foreach (AssaultBattle.Participant member in battle.Members)
		{
			member.State.Room = run.Encounter.Room;
			member.State.Layer = run.Encounter.Layer;
			member.State.EntryDirection = entryDirection;
			member.State.AssaultPlacement = MoveMapCn115.Placement(body);
			member.State.Loaded = false;
			member.RoomSent = false;
			member.LoadingRequested = false;
		}
		await AdvanceAsync(battle.RunId, ct);
	}

	public void Attach(Cn115QuestAdventure engine)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Assault already attached");
		}
		adventure = engine;
		engine.Assault = this;
		engine.Fatigue = fatigue;
		Awards = new Cn115AssaultAwards(runs, characters, storage, period, engine.TayberrsClearGold);
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private AssaultRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		AssaultRun assaultRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (assaultRun == null || !assaultRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Assault connection does not own run");
		}
		return assaultRun;
	}

	private Cn115PartyDirectory.Member[] Online(AssaultRun run)
	{
		return (from m in run.Members
			where connections.TryGetValue(m.Character, out GameConnectionState value) && Live(value, m) && run.Owns(m.Account, m.Character, value.ConnectionId)
			select new Cn115PartyDirectory.Member(m.Account, m.Character, m.Seat, connections[m.Character])).ToArray();
	}

	private static bool Live(GameConnectionState c, AssaultRun.Member m)
	{
		if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && c.Session.AccountId == m.Account)
		{
			return c.Session.SelectedCharacterId == m.Character;
		}
		return false;
	}

	private async Task Enter(GameConnectionState c, int dungeon, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (adventure == null || Awards == null || !c.QuestDungeonMenu || c.QuestAdventure != null)
		{
			return;
		}
		SpecialDungeonOwner owner = Owner(c);
		DateTimeOffset now = Clock.GetUtcNow();
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if (Cn115PartyDirectory.IsCompanionOnlyParty(snapshot))
		{
			snapshot = null;
		}
		if ((object)snapshot != null && (snapshot.Options.Mode != 0 || snapshot.Leader != owner.Character || snapshot.Closing))
		{
			throw new InvalidDataException("Assault requires the ordinary party leader");
		}
		Cn115PartyDirectory.Member[] array = snapshot?.Members ?? new Cn115PartyDirectory.Member[1]
		{
			new Cn115PartyDirectory.Member(owner.Account, owner.Character, 0, c)
		};
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		AssaultRun assaultRun;
		if ((object)savedSpecialDungeon == null)
		{
			if ((object)snapshot != null && snapshot.RunId != null)
			{
				throw new InvalidDataException("Party belongs to another run");
			}
			AssaultRun.ReturnTown[] returns = array.Select((Cn115PartyDirectory.Member m) =>
			{
				CharacterRecord characterRecord = characters.Find(m.Account, m.Character) ?? throw new InvalidDataException("Missing admission member");
				GameConnectionState gameConnectionState = m.Connection ?? throw new InvalidDataException("Offline admission member");
				return new AssaultRun.ReturnTown(m.Character, gameConnectionState.QuestTownId ?? characterRecord.TownId, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownArea : characterRecord.AreaId, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownX : characterRecord.X, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownY : characterRecord.Y);
			}).ToArray();
			assaultRun = new AssaultRun(catalog, dungeon, template(dungeon), (uint)Random.Shared.NextInt64(), owner.Character, array.Select((Cn115PartyDirectory.Member m) => new AssaultRun.Member(m.Account, m.Character, m.Connection?.ConnectionId ?? 0, m.Seat)).ToArray(), disconnectSeconds)
			{
				Entry = new AssaultRun.EntryContext(c.Cn115ServerNo, c.Cn115ChannelNo, ((object)snapshot == null) ? null : new LegionRun.RecruitmentState(snapshot.Server, snapshot.Channel, snapshot.Options), returns)
			};
			admission.Quote(c, assaultRun, array, now);
			string key = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if ((object)runs.Create(owner, assaultRun, key, frame.ToArray(), new byte[1] { 1 }, now) == null)
			{
				throw new InvalidDataException("Assault creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "assault")
			{
				throw new InvalidDataException("Another paid run owns this character");
			}
			assaultRun = OwnedRun(c, savedSpecialDungeon.RunId);
			if (assaultRun.Mission.Dungeon != dungeon || assaultRun.State != AssaultRun.RunState.Ready)
			{
				throw new InvalidDataException("Assault selection changed");
			}
		}
		string text = assaultRun.Id.ToString("N");
		active[text] = owner;
		Cn115PartyDirectory.Member[] array2 = array;
		foreach (Cn115PartyDirectory.Member member in array2)
		{
			connections[member.Character] = member.Connection;
		}
		if ((object)snapshot != null && snapshot.RunId == null)
		{
			parties.BindRun(c, text);
		}
		SpecialDungeonEconomy[] payment = admission.Quote(c, assaultRun, array, now);
		if ((object)runs.Execute(owner, text, "admission", "admission"u8.ToArray(), now, (AssaultRun next) =>
		{
			if (!next.Start(owner.Character, now))
			{
				throw new InvalidDataException("Assault start changed");
			}
			return new AssaultRunStore.Transition(new byte[1] { 1 }, payment);
		}) == null)
		{
			throw new InvalidDataException("Assault admission conflict");
		}
		StartTimer();
		await AdvanceAsync(text, ct);
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Assault", ct);
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing Assault scene");
		AssaultRun run = OwnedScene(c, questAdventureState);
		SpecialDungeonOwner owner = Owner(c);
		return runs.PrepareBattleUse(owner, questAdventureState.Assault.RunId, Clock.GetUtcNow(), (AssaultRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Attempt == run.Attempt && !next.Members.Single((AssaultRun.Member m) => m.Character == owner.Character).Dead);
	}

	private AssaultRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		AssaultBattle assaultBattle = state.Assault ?? throw new InvalidDataException("Missing Assault scene");
		AssaultRun assaultRun = OwnedRun(c, assaultBattle.RunId);
		if (assaultRun.State != AssaultRun.RunState.Fighting || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || assaultRun.Attempt != assaultBattle.Attempt || state.Room != assaultRun.Encounter.Room || state.Layer != assaultRun.Encounter.Layer || !assaultBattle.Members.Any((AssaultBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("Assault life belongs to another scene");
		}
		return assaultRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		AssaultRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Assault death is not owned");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.Assault.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (AssaultRun next) =>
		{
			if (!next.Die(owner.Character, c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("Assault death generation changed");
			}
			return new AssaultRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Assault death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		AssaultRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Assault revive is not owned");
		}
		return runs.PrepareBattleUse(owner, state.Assault.RunId, Clock.GetUtcNow(), (AssaultRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, c.ConnectionId, run.Attempt, death.Generation));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		AssaultRun run = OwnedScene(c, state);
		foreach (AssaultBattle.Participant item in state.Assault.Members.Where((AssaultBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await PublishLife(run, item, force: false, ct);
		}
	}

	private async Task PublishLife(AssaultRun run, AssaultBattle.Participant recipient, bool force, CancellationToken ct)
	{
		if (!recipient.State.Loaded || !run.Owns(recipient.Account, recipient.Character, recipient.Connection.ConnectionId))
		{
			return;
		}
		foreach (AssaultRun.Member item in run.Members.Where((AssaultRun.Member m) => !m.Expired && m.LifeGeneration > 0))
		{
			DungeonCharacterLife life = new DungeonCharacterLife(item.Character, item.LifeGeneration, item.Dead, item.X, item.Y);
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
					log.Write(ProtocolLogLevel.Warn, "ASSAULT", "Committed life retained: " + ex.Message, recipient.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyLifeProjectionR70.IsDisconnectedRecipient(ex2, recipient.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "ASSAULT", "Committed life retained: " + ex2.Message, recipient.Connection.ConnectionId);
				}
			}
		}
	}

	private async Task Entrance(GameConnectionState c, CancellationToken ct)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		byte[] fingerprint = admission.Entrance(specialDungeonOwner, Clock.GetUtcNow());
		(long ConnectionId, long Character) key = (ConnectionId: c.ConnectionId, Character: specialDungeonOwner.Character);
		if (!entranceViews.TryGetValue(key, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)fingerprint))
		{
			await Send(c, 0, 1524, fingerprint, ct);
			entranceViews[key] = fingerprint;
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
			throw new InvalidOperationException("Assault composition incomplete");
		}
		AssaultRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (AssaultRun run in array)
		{
			AssaultRun.EntryContext? entryContext = run.Entry ?? throw new InvalidDataException("Missing Assault entry context");
			AssaultRun.Member member = run.Members[0];
			string text = run.Id.ToString("N");
			active[text] = new SpecialDungeonOwner(member.Account, member.Character);
			LegionRun.RecruitmentState party = entryContext.Party;
			if ((object)party != null)
			{
				parties.RestoreDormantRun(text, new Cn115PartyDirectory.SavedMember(member.Account, member.Character, member.Seat), party.Server, party.Channel, run.Leader, party.Options, (from m in run.Members
					where !m.Expired && !run.Exited.Contains(m.Character)
					select new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray());
			}
		}
		recovered = true;
		StartTimer();
	}

	public Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		return ReconcileAsync(c, ct, null);
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct, ActiveSpecialDungeonLookup? activeRuns)
	{
		string[] array = active.Keys.ToArray();
		string[] array2 = array;
		foreach (string id in array2)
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
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || c.QuestAdventure != null)
		{
			return;
		}
		if (admission.AtGate(c))
		{
			await Entrance(c, ct);
		}
		ActiveSpecialDungeon saved = counters.FindActive(account, actor, activeRuns);
		if (saved?.Content != "assault")
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(account, actor);
		AssaultRun run = runs.Find(specialDungeonOwner, saved.RunId, now);
		if (run.Closed)
		{
			return;
		}
		AssaultRun.EntryContext entry = run.Entry;
		if ((object)entry == null || entry.Server != c.Cn115ServerNo || entry.Channel != c.Cn115ChannelNo)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if (Cn115PartyDirectory.IsCompanionOnlyParty(snapshot))
		{
			snapshot = null;
		}
		if (snapshot != null && snapshot.RunId != saved.RunId)
		{
			return;
		}
		AssaultRun.Member member = run.Members.Single((AssaultRun.Member m) => m.Character == actor);
		if (member.Expired || run.Exited.Contains(actor))
		{
			return;
		}
		if (!run.Owns(account, actor, c.ConnectionId))
		{
			if (!member.DisconnectedAt.HasValue)
			{
				return;
			}
			string text = $"reconnect:{process}:{actor}:{c.ConnectionId}:{member.DisconnectedAt.Value.UtcTicks}";
			if ((object)runs.Execute(specialDungeonOwner, saved.RunId, text, Encoding.UTF8.GetBytes(text), now, (AssaultRun next) =>
			{
				if (!next.Reconnect(account, actor, c.ConnectionId, now))
				{
					throw new InvalidDataException("Assault reconnect expired");
				}
				return new AssaultRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
		}
		connections[actor] = c;
		active.TryAdd(saved.RunId, specialDungeonOwner);
		LegionRun.RecruitmentState party = entry.Party;
		if ((object)party != null)
		{
			Cn115PartyDirectory.Snapshot arg = parties.RestoreRun(c, saved.RunId, party.Server, party.Channel, run.Leader, party.Options, parties.FindRun(saved.RunId)?.Members.Select((Cn115PartyDirectory.Member m) => new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray() ?? (from m in run.Members
				where !m.Expired && !run.Exited.Contains(m.Character)
				select new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray());
			if (PublishParty != null)
			{
				await PublishParty(arg, ct);
			}
		}
		await AdvanceAsync(saved.RunId, ct);
		StartTimer();
	}

	public async Task AdvanceAsync(string id, CancellationToken ct)
	{
		if (!active.TryGetValue(id, out SpecialDungeonOwner owner) || adventure == null || Awards == null)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		AssaultRun run = runs.Find(owner, id, now);
		if (run == null)
		{
			active.Remove(id);
			return;
		}
		if (!run.Closed)
		{
			AssaultRun preview = AssaultRun.Restore(catalog, template(run.Mission.Dungeon), run.Capture(), now, disconnect: false);
			foreach (AssaultRun.Member item in preview.Members.Where((AssaultRun.Member m) => !m.Expired && !m.DisconnectedAt.HasValue && !preview.Exited.Contains(m.Character)))
			{
				if (!connections.TryGetValue(item.Character, out GameConnectionState value) || value.ConnectionId != item.Connection || !Live(value, item))
				{
					preview.Disconnect(item.Character, item.Connection, now);
				}
			}
			preview.Advance(now);
			if (preview.State == AssaultRun.RunState.Suspended)
			{
				preview.Resume(preview.Leader);
			}
			if (!((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(run.Capture()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(preview.Capture())))
			{
				string text = $"advance:{counters.Find(owner.Account, owner.Character, id).Revision}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (AssaultRun next) =>
				{
					foreach (AssaultRun.Member item2 in next.Members.Where((AssaultRun.Member m) => !m.Expired && !m.DisconnectedAt.HasValue && !next.Exited.Contains(m.Character)))
					{
						if (!connections.TryGetValue(item2.Character, out GameConnectionState value3) || value3.ConnectionId != item2.Connection || !Live(value3, item2))
						{
							next.Disconnect(item2.Character, item2.Connection, now);
						}
					}
					next.Advance(now);
					if (next.State == AssaultRun.RunState.Suspended)
					{
						next.Resume(next.Leader);
					}
					return new AssaultRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return;
				}
				run = runs.Find(owner, id, now);
			}
		}
		battles.TryGetValue(id, out AssaultBattle battle);
		if (battle != null)
		{
			foreach (AssaultBattle.Participant p in battle.Members.Where((AssaultBattle.Participant participant) => run.Exited.Contains(participant.Character)))
			{
				try
				{
					await adventure.ReturnAssaultAsync(p, run.Entry.Returns.Single((AssaultRun.ReturnTown t) => t.Character == p.Character), ct);
				}
				catch (IOException e)
				{
					Warn(e, p.Connection);
				}
				catch (OperationCanceledException ex) when (Cn110PartyExitRecoveryR78.IsDisconnectedRecipient(ex, p.Connection, ct))
				{
					Warn(ex, p.Connection);
				}
			}
		}
		if (run.State == AssaultRun.RunState.Suspended && battle != null)
		{
			foreach (AssaultBattle.Participant member2 in battle.Members)
			{
				member2.State.Loaded = false;
			}
		}
		AssaultRun.RunState state = run.State;
		if (((state == AssaultRun.RunState.Fighting || state == AssaultRun.RunState.Succeeded) ? 1 : 0) != 0)
		{
			Cn115PartyDirectory.Member[] online = Online(run);
			if (online.Length != 0)
			{
				if (run.ActorAttempt != run.Attempt)
				{
					int first = Math.Max(run.ActorNext, Math.Max(checked((int)run.Members.Max((AssaultRun.Member m) => m.Character) + 1), online.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster)));
					string text2 = $"actors:{run.Attempt}";
					if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, (AssaultRun next) =>
					{
						if (!next.ReserveActors(first))
						{
							throw new InvalidDataException("Assault actor reservation failed");
						}
						return new AssaultRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						return;
					}
					run = runs.Find(owner, id, now);
				}
				if (battle == null || battle.Attempt != run.Attempt)
				{
					Dictionary<string, AssaultBattle> dictionary = battles;
					string key = id;
					AssaultBattle value2;
					battle = (value2 = adventure.PrepareAssault(online, run, this));
					dictionary[key] = value2;
				}
				battle.Roster.RemoveAll((AssaultBattle.Participant participant) => !run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId) && (!run.Exited.Contains(participant.Character) || participant.Connection.QuestAdventure != participant.State || participant.Connection.Disconnected.IsCancellationRequested));
				Cn115PartyDirectory.Member[] array = online;
				foreach (Cn115PartyDirectory.Member member in array)
				{
					Cn115QuestAdventure.RebindAssault(battle, member, run);
				}
				Cn115QuestAdventure.RefreshAssault(battle, run);
				foreach (AssaultBattle.Participant p2 in battle.Members.Where((AssaultBattle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
				{
					try
					{
						if (!admissionViews.Contains((id, p2.Connection.ConnectionId)))
						{
							await inventory.SendBagsAsync(p2.Connection, characters.Find(p2.Account, p2.Character), ct);
							await Entrance(p2.Connection, ct);
							admissionViews.Add((id, p2.Connection.ConnectionId));
						}
						if (!p2.EntrySent)
						{
							await adventure.EnterAssaultAsync(p2, ct);
						}
						else if (!p2.RoomSent)
						{
							await adventure.SendAssaultRoomAsync(p2, full: true, ct);
						}
					}
					catch (IOException e2)
					{
						Warn(e2, p2.Connection);
					}
					catch (OperationCanceledException ex2) when (Cn110PartyEntryProjectionR71.IsDisconnectedRecipient(ex2, p2.Connection, ct))
					{
						Warn(ex2, p2.Connection);
					}
				}
				bool partyReady = battle.Members.Count == online.Length && online.Length == Enumerable.Count(run.Members, (AssaultRun.Member m) => !m.Expired && !run.Exited.Contains(m.Character)) && battle.Members.All((AssaultBattle.Participant participant) => participant.EntrySent && participant.RoomSent && participant.LoadingRequested);
				foreach (AssaultBattle.Participant p2 in battle.Members.Where((AssaultBattle.Participant participant) => !participant.State.Loaded && Cn110PartyDungeonSettlement.CanLoad(run.State == AssaultRun.RunState.Succeeded, partyReady, participant.EntrySent, participant.RoomSent, participant.LoadingRequested, Live(participant.Connection, run.Members.Single((AssaultRun.Member m) => m.Character == participant.Character)) && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId) && participant.Connection.QuestAdventure == participant.State)))
				{
					try
					{
						await adventure.LoadAssaultAsync(p2, ct);
						await ReplayRoom(run, p2, ct);
					}
					catch (IOException e3)
					{
						p2.State.Loaded = false;
						Warn(e3, p2.Connection);
					}
					catch (OperationCanceledException ex3) when (Cn110PartyLoadRecoveryR76.IsDisconnectedRecipient(ex3, p2.Connection, ct))
					{
						p2.State.Loaded = false;
						Warn(ex3, p2.Connection);
					}
				}
			}
		}
		if (run.State == AssaultRun.RunState.Succeeded && Awards.Freeze(owner, id, now))
		{
			run = runs.Find(owner, id, now);
			if (battle != null)
			{
				foreach (AssaultBattle.Participant p2 in battle.Members.Where((AssaultBattle.Participant participant) => participant.State.Loaded && !participant.ClearSent && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
				{
					try
					{
						await adventure.ClearAssaultAsync(p2, ct);
						p2.ClearSent = true;
					}
					catch (IOException e4)
					{
						Warn(e4, p2.Connection);
					}
					catch (OperationCanceledException ex4) when (Cn110PartyLoadRecoveryR76.IsDisconnectedRecipient(ex4, p2.Connection, ct))
					{
						Warn(ex4, p2.Connection);
					}
				}
			}
		}
		if (battle != null)
		{
			await PublishQuests(run, ct);
			foreach (AssaultBattle.Participant item3 in battle.Members.Where((AssaultBattle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				await PublishLife(run, item3, force: false, ct);
			}
			foreach (AssaultBattle.Participant p3 in battle.Members.Where((AssaultBattle.Participant participant) => run.Closed || run.Exited.Contains(participant.Character)))
			{
				try
				{
					await adventure.ReturnAssaultAsync(p3, run.Entry.Returns.Single((AssaultRun.ReturnTown t) => t.Character == p3.Character), ct);
				}
				catch (IOException e5)
				{
					Warn(e5, p3.Connection);
				}
				catch (OperationCanceledException ex5) when (Cn110PartyLoadRecoveryR76.IsDisconnectedRecipient(ex5, p3.Connection, ct))
				{
					Warn(ex5, p3.Connection);
				}
			}
		}
		if (run.Closed && (battle == null || battle.Members.All((AssaultBattle.Participant participant) => participant.Connection.QuestAdventure != participant.State || participant.Connection.Disconnected.IsCancellationRequested)))
		{
			parties.ReleaseRun(id, disband: false);
			active.Remove(id);
			battles.Remove(id);
			admissionViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
			(string, int, int, int)[] array2 = pendingLoot.Keys.Where(((string Run, int Room, int Layer, int Slot) k) => k.Run == id).ToArray();
			foreach ((string, int, int, int) key2 in array2)
			{
				pendingLoot.Remove(key2);
			}
			(string, long, long, long)[] array3 = lifeViews.Keys.Where(((string Run, long Attempt, long Connection, long Character) k) => k.Run == id).ToArray();
			foreach ((string, long, long, long) key3 in array3)
			{
				lifeViews.Remove(key3);
			}
			pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		}
	}

	private void Warn(Exception e, GameConnectionState c)
	{
		log.Write(ProtocolLogLevel.Warn, "ASSAULT", "Committed projection retained: " + e.Message, c.ConnectionId);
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
					string[] array = active.Keys.ToArray();
					string[] array2 = array;
					foreach (string id in array2)
					{
						try
						{
							await AdvanceAsync(id, stopping.Token);
						}
						catch (Exception ex) when (!(ex is OperationCanceledException && stopping.IsCancellationRequested))
						{
							log.Write(ProtocolLogLevel.Warn, "ASSAULT", "Timer retained " + id + ": " + ex.Message, 0L);
						}
					}
				}
				catch (Exception ex) when (!(ex is OperationCanceledException && stopping.IsCancellationRequested))
				{
					log.Write(ProtocolLogLevel.Error, "ASSAULT", "Timer tick failed: " + ex.Message, 0L);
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
			log.Write(ProtocolLogLevel.Error, "ASSAULT", "Timer loop terminated unexpectedly: " + ex.Message, 0L);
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

	private AssaultRun.GroundDrop[] RollLoot(AssaultRun run, AssaultBattle battle, int room, int layer, int slot, byte[] record)
	{
		if (battle.Profile.DisableDrop || battle.Members[0].State.CurrentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<AssaultRun.GroundDrop>();
		}
		(string, int, int, int) key = (battle.RunId, room, layer, slot);
		if (pendingLoot.TryGetValue(key, out AssaultRun.GroundDrop[] value))
		{
			return value;
		}
		uint num = Math.Max(1u, Math.Max(checked(run.GroundDrops.Select((AssaultRun.GroundDrop d) => d.Key).DefaultIfEmpty(0u).Max() + 1), battle.Members.Max((AssaultBattle.Participant m) => m.Connection.NextOrdinaryDrop)));
		List<AssaultRun.GroundDrop> list = new List<AssaultRun.GroundDrop>();
		foreach (AssaultBattle.Participant item in battle.Members.Where((AssaultBattle.Participant p) => p.State.Loaded && p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			byte[][] array = RollGround?.Invoke(battle.Profile, record) ?? adventure.RollTotalWarGround(battle.Profile, record);
			foreach (byte[] core in array)
			{
				if (num == uint.MaxValue)
				{
					throw new InvalidDataException("Assault ground object keys exhausted");
				}
				list.Add(new AssaultRun.GroundDrop(item.Character, num++, room, layer, slot, core));
			}
		}
		foreach (AssaultBattle.Participant member in battle.Members)
		{
			member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, num);
		}
		return pendingLoot[key] = list.ToArray();
	}

	private Task SendLootDeath(AssaultRun run, AssaultBattle.Participant p, ushort actor, CancellationToken ct)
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

	private async Task ReplayRoom(AssaultRun run, AssaultBattle.Participant p, CancellationToken ct)
	{
		foreach (ushort item in p.State.Dead)
		{
			await SendLootDeath(run, p, item, ct);
		}
		await PublishLife(run, p, force: true, ct);
		pendingQuests.Add((run.Id.ToString("N"), p.Connection.ConnectionId));
	}

	private async Task PickLoot(GameConnectionState c, AssaultRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		uint? key = DungeonDropCn115.PickupKey(body);
		AssaultRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((AssaultRun.GroundDrop d) => d.Key == key && d.Character == owner.Character && d.Room == state.Room && d.Layer == state.Layer);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing Assault loot owner");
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
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, state.Assault.RunId, c.ConnectionId, state.Assault.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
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

	private async Task PublishQuests(AssaultRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		if (adventure == null || !battles.TryGetValue(id, out AssaultBattle battle))
		{
			return;
		}
		pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id && !battle.Members.Any((AssaultBattle.Participant m) =>
		{
			GameConnectionState connection = m.Connection;
			return connection != null && connection.ConnectionId == k.Connection && run.Owns(m.Account, m.Character, connection.ConnectionId);
		}));
		foreach (AssaultBattle.Participant member in battle.Members)
		{
			GameConnectionState c = member.Connection;
			if (c != null && pendingQuests.Contains((id, c.ConnectionId)) && run.Owns(member.Account, member.Character, c.ConnectionId))
			{
				try
				{
					await adventure.PublishAssaultQuests(c, ct);
					pendingQuests.Remove((id, c.ConnectionId));
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "ASSAULT", "Quest projection retained: " + ex.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyQuestProjectionR68.IsDisconnectedRecipient(ex2, c, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "ASSAULT", "Quest projection retained: " + ex2.Message, c.ConnectionId);
				}
			}
		}
	}

	private Selected? Selection(GameConnectionState c)
	{
		if (!selections.TryGetValue(c.ConnectionId, out Selected value) || value.Account != c.Session.AccountId || value.Character != c.Session.SelectedCharacterId || !(value.Day == period(Clock.GetUtcNow()).Day))
		{
			return null;
		}
		return value;
	}

	public async Task HandleSelectionAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected || !c.Session.AccountId.HasValue || !c.Session.SelectedCharacterId.HasValue)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length != 21)
		{
			return;
		}
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		DateTimeOffset utcNow = Clock.GetUtcNow();
		try
		{
			int? num = AssaultCn115.ParseSelection(Cn115PacketCipher.Transform(cn115KeyMaterial, 1539, frame.Span.Slice(13), encrypt: false));
			CharacterRecord player = characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
			Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
			if (Cn115PartyDirectory.IsCompanionOnlyParty(snapshot))
			{
				snapshot = null;
			}
			if (!num.HasValue || (object)player == null || !player.TutorialCompleted || !admission.AtGate(c) || c.QuestAdventure != null || (object)counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character) != null || ((object)snapshot != null && (snapshot.Leader != specialDungeonOwner.Character || snapshot.Options.Mode != 0 || snapshot.Closing || snapshot.RunId != null)) || !characters.CompletedQuests(specialDungeonOwner.Account, specialDungeonOwner.Character).Contains(6119u))
			{
				throw new InvalidDataException("Assault selection owner/gate/unlock");
			}
			AssaultRunStore.Period period2 = period(utcNow);
			PvfAssaultCatalog.Mission[] array = (from m in catalog.Available(period2.Weekday, num.Value, runs.Usage(specialDungeonOwner, period2.Day, hidden: false), runs.Usage(specialDungeonOwner, period2.Day, hidden: true), runs.Access.IgnoreDailyEntryLimits)
				where player.Level >= m.MinimumLevel
				select m).ToArray();
			if (array.Length == 0)
			{
				throw new InvalidDataException("Assault daily root unavailable");
			}
			Selected previous = Selection(c);
			int dungeon = (((object)previous != null && ((ReadOnlySpan<byte>)previous.Request.AsSpan()).SequenceEqual(frame.Span) && array.Any((PvfAssaultCatalog.Mission m) => m.Dungeon == previous.Dungeon)) ? previous.Dungeon : array[Random.Shared.Next(array.Length)].Dungeon);
			if (selections.Count >= 1024 && !selections.ContainsKey(c.ConnectionId))
			{
				selections.Remove(selections.Keys.First());
			}
			selections[c.ConnectionId] = new Selected(specialDungeonOwner.Account, specialDungeonOwner.Character, period2.Day, dungeon, frame.ToArray());
			await Entrance(c, ct);
			await Send(c, 1, 1539, AssaultCn115.Selection(dungeon, catalog.Missions[dungeon].Kind), ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "ASSAULT", ex.Message, c.ConnectionId);
			await Send(c, 1, 1539, AssaultCn115.Failure(), ct);
		}
	}

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			AssaultBattle battle = c.QuestAdventure?.Assault;
			if (battle != null && GmRoomTarget.PartyReady(c, battle.Members.Select((AssaultBattle.Participant p) => (Connection: p.Connection, State: p.State, Account: p.Account, Character: p.Character))))
			{
				SpecialDungeonOwner owner = Owner(c);
				AssaultRun assaultRun = OwnedRun(c, battle.RunId);
				if (assaultRun.Leader != owner.Character || assaultRun.Attempt != battle.Attempt)
				{
					return false;
				}
				if ((object)runs.Execute(owner, battle.RunId, target.Receipt, target.Identity, Clock.GetUtcNow(), (AssaultRun next) =>
				{
					if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, target.X, target.Y, layer: false, allowUncleared: true))
					{
						throw new InvalidDataException("GM Assault door is unavailable");
					}
					return new AssaultRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return false;
				}
				assaultRun = OwnedRun(c, battle.RunId);
				foreach (AssaultBattle.Participant member in battle.Members)
				{
					member.State.Room = assaultRun.Encounter.Room;
					member.State.Layer = assaultRun.Encounter.Layer;
					member.State.EntryDirection = target.Direction;
					member.State.AssaultPlacement = target.Placement.ToArray();
					member.State.Loaded = false;
					member.RoomSent = false;
					member.LoadingRequested = false;
				}
				await AdvanceAsync(battle.RunId, ct);
				return true;
			}
		}
		return false;
	}
}
