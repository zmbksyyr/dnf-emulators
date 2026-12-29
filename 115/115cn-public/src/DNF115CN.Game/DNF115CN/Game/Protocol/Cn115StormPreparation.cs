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

public sealed class Cn115StormPreparation(Cn115PartyDirectory parties, StormRunStore runs, SqliteSpecialDungeonStore counters, PvfStormCatalog catalog, Func<int, int, PvfLegacyRaidScene> template, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115Inventory inventory, Cn115StormAdmission admission, Cn115Fatigue fatigue, Func<DateTimeOffset, string> period, int disconnectSeconds, IProtocolLog log) : IAsyncDisposable
{
	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private readonly Dictionary<long, GameConnectionState> connections = new Dictionary<long, GameConnectionState>();

	private readonly Dictionary<string, StormBattle> battles = new Dictionary<string, StormBattle>();

	private readonly HashSet<(string Run, long Connection)> admissionViews = new HashSet<(string, long)>();

	private Cn115QuestAdventure? adventure;

	private readonly Dictionary<(string Run, long Attempt, long Connection, long Character), DungeonCharacterLife> lifeViews = new Dictionary<(string, long, long, long), DungeonCharacterLife>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timerLoop;

	private bool recovered;

	private readonly Dictionary<(long Connection, long Character), byte[]> entranceViews = new Dictionary<(long, long), byte[]>();

	private readonly Dictionary<(string Run, int Room, int Layer, int Slot), StormRun.GroundDrop[]> pendingLoot = new Dictionary<(string, int, int, int), StormRun.GroundDrop[]>();

	private readonly Dictionary<uint, Cn115SpecialGroundRewards> groundRewards = new Dictionary<uint, Cn115SpecialGroundRewards>();

	private readonly HashSet<(string Run, long Connection)> pendingQuests = new HashSet<(string, long)>();

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; set; }

	public Cn115ContentRewards? Rewards { get; set; }

	public Cn115StormAwards? Awards { get; private set; }

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; set; }

	public Random GroundRandom { get; set; } = Random.Shared;

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			StormBattle battle = c.QuestAdventure?.Storm;
			if (battle != null && GmRoomTarget.PartyReady(c, battle.Members.Select((StormBattle.Participant p) => (Connection: p.Connection, State: p.State, Account: p.Account, Character: p.Character))))
			{
				SpecialDungeonOwner owner = Owner(c);
				StormRun stormRun = OwnedRun(c, battle.RunId);
				if (stormRun.Leader != owner.Character || stormRun.Attempt != battle.Attempt)
				{
					return false;
				}
				if ((object)runs.Execute(owner, battle.RunId, target.Receipt, target.Identity, Clock.GetUtcNow(), (StormRun next) =>
				{
					if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, target.X, target.Y, layer: false, allowUncleared: true))
					{
						throw new InvalidDataException("GM Storm door is unavailable");
					}
					return new StormRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return false;
				}
				stormRun = OwnedRun(c, battle.RunId);
				foreach (StormBattle.Participant member in battle.Members)
				{
					member.State.Room = stormRun.Encounter.Room;
					member.State.Layer = stormRun.Encounter.Layer;
					member.State.EntryDirection = target.Direction;
					member.State.StormPlacement = target.Placement.ToArray();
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
				Cn115DungeonEntry? cn115DungeonEntry = (flag2 ? Cn115DungeonEntry.Parse(Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false), allowLegacyHell: true) : ((Cn115DungeonEntry?)null));
				SavedSpecialDungeon savedSpecialDungeon = counters.Find(Owner(c).Account, Owner(c).Character);
				if (opcode == 15 && frame.Length == 21 && (object)savedSpecialDungeon == null && c.QuestAdventure == null && admission.AtGate(c) && adventure != null && Cn115DungeonEntry.IsMenuRequest(Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false), c.PreviousQuestSettlement?.Id))
				{
					await Entrance(c, ct);
					await adventure.MenuTayberrsAsync(c, template(catalog.WeeklyRoot, 0).Profile, ct);
					return true;
				}
				if (!(savedSpecialDungeon?.Content == "storm") && c.QuestAdventure?.Storm == null && (!cn115DungeonEntry.HasValue || cn115DungeonEntry.Value.Dungeon > int.MaxValue || !catalog.Variants.ContainsKey((int)cn115DungeonEntry.Value.Dungeon)))
				{
					return false;
				}
				try
				{
					if (flag2 && cn115DungeonEntry.HasValue)
					{
						Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
						if (valueOrDefault.Quest == 0 && catalog.Variants.TryGetValue(checked((int)valueOrDefault.Dungeon), out PvfStormCatalog.Variant value) && valueOrDefault.Difficulty == value.Difficulty)
						{
							if ((object)savedSpecialDungeon != null)
							{
								StormRun stormRun = runs.Find(Owner(c), savedSpecialDungeon.RunId, Clock.GetUtcNow());
								if (stormRun == null || stormRun.State != StormRun.RunState.Ready)
								{
									goto IL_0936;
								}
							}
							await Enter(c, value.Dungeon, frame, ct);
							return true;
						}
					}
					goto IL_0936;
					IL_05f2:
					byte[] array;
					StormRun run;
					QuestAdventureState state;
					if (opcode == 45 && array.Length == 128)
					{
						await Move(c, run, state, frame, array, ct);
					}
					goto end_IL_04cf;
					IL_092f:
					return true;
					IL_0936:
					if (savedSpecialDungeon?.Content != "storm")
					{
						return true;
					}
					string id = savedSpecialDungeon.RunId;
					await AdvanceAsync(id, ct);
					run = OwnedRun(c, id);
					SpecialDungeonOwner owner = Owner(c);
					state = c.QuestAdventure;
					if (state == null)
					{
						goto IL_0928;
					}
					StormBattle battle = state.Storm;
					if (battle == null || battle.RunId != id || battle.Attempt != run.Attempt)
					{
						goto IL_0928;
					}
					StormBattle.Participant p = battle.Members.SingleOrDefault((StormBattle.Participant participant2) => participant2.Connection == c && participant2.State == state);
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
						foreach (StormRun.Member member in run.Members)
						{
							SaveReturn(run, member.Character);
						}
						if ((object)runs.Execute(owner, id, key, "abandon"u8.ToArray(), Clock.GetUtcNow(), (StormRun next) =>
						{
							if (!next.Abandon(owner.Character))
							{
								throw new InvalidDataException("Storm exit changed");
							}
							return new StormRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) != null)
						{
							await Send(c, 1, 42, new byte[1] { 1 }, ct);
							await AdvanceAsync(id, ct);
						}
						return true;
					}
					if (opcode == 42 && frame.Length == 13 && run.State == StormRun.RunState.Succeeded && run.CardsFrozen)
					{
						if (!Awards.Claim(owner, id, Clock.GetUtcNow()))
						{
							return true;
						}
						SaveReturn(run, owner.Character);
						string text = $"exit:{owner.Character}";
						if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (StormRun next) =>
						{
							if (!next.Exit(owner.Character))
							{
								throw new InvalidDataException("Storm clear exit changed");
							}
							return new StormRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) == null)
						{
							return true;
						}
						await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
						await Send(c, 1, 42, new byte[1] { 1 }, ct);
						await AdvanceAsync(id, ct);
						return true;
					}
					array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
					flag = opcode == 37 && array.Length == 16 && ((ReadOnlySpan<byte>)array.AsSpan()).IndexOfAnyExcept((byte)0) < 0;
					if (flag)
					{
						StormRun.RunState state2 = run.State;
						flag = ((state2 == StormRun.RunState.Fighting || state2 == StormRun.RunState.Succeeded) ? true : false);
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
						if (run.State != StormRun.RunState.Succeeded || !run.CardsFrozen || !p.ClearSent)
						{
							return true;
						}
						if (opcode == 46 && Cn110SettlementRequest.HasSupportedBodyLength(array.Length))
						{
							await adventure.CardsStormAsync(p, Awards.View(run, owner.Character, Convert.FromHexString(battle.Profile.RewardsHex)), ct);
							p.RewardSent = true;
							return true;
						}
						if (!p.RewardSent && run.Variant.ResultBoard)
						{
							return true;
						}
						flag = !run.Variant.RewardCard;
						if (flag)
						{
							num = opcode;
							flag = (((uint)(num - 69) <= 2u || num == 1426) ? true : false);
						}
						if (flag)
						{
							return true;
						}
						if (opcode == 69 && array.Length == 0)
						{
							await adventure.AcknowledgeSeonCardAsync(c, 69, ct);
						}
						else if (opcode == 70 && array.Length == 0)
						{
							await Send(c, 1, 70, Awards.Layout(run), ct);
							await adventure.SendSettlementCardsClosed261Async(c, battle.Profile.Id, ct);
						}
						else
						{
							if (opcode == 71)
							{
								byte? b = DungeonCardSelectionCn115.FreeRequest(array);
								if (b.HasValue && b.GetValueOrDefault() == p.Seat)
								{
									goto IL_06a7;
								}
							}
							if (opcode == 1426 && array.Length == 0)
							{
								goto IL_06a7;
							}
							if (opcode == 72 && array.Length == 16 && array[0] == 1 && array[1] <= 2 && array[2] <= 1 && ((ReadOnlySpan<byte>)array.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
							{
								if (!Awards.Claim(owner, id, Clock.GetUtcNow()))
								{
									return true;
								}
								StormBattle.Participant[] fanout = ((owner.Character == run.Leader) ? battle.Members.Where((StormBattle.Participant m) => m != p && m.Connection.QuestAdventure == m.State && (m.RewardSent || !run.Variant.ResultBoard) && !m.Connection.Disconnected.IsCancellationRequested && m.Connection.Session.AccountId == m.Account && m.Connection.Session.SelectedCharacterId == m.Character && Awards.Claim(new SpecialDungeonOwner(m.Account, m.Character), id, Clock.GetUtcNow())).ToArray() : Array.Empty<StormBattle.Participant>());
								string text2 = $"exit:{owner.Character}";
								SaveReturn(run, owner.Character);
								StormBattle.Participant[] array2 = fanout;
								foreach (StormBattle.Participant participant in array2)
								{
									SaveReturn(run, participant.Character);
								}
								if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (StormRun next) =>
								{
									if (!next.Exit(owner.Character))
									{
										throw new InvalidDataException("Storm result exit changed");
									}
									StormBattle.Participant[] array4 = fanout;
									foreach (StormBattle.Participant participant2 in array4)
									{
										next.Exit(participant2.Character);
									}
									return new StormRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
								}) == null)
								{
									return true;
								}
								p.ExitOption = array[1];
								await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
								StormBattle.Participant[] array3 = fanout;
								foreach (StormBattle.Participant item in array3)
								{
									item.ExitOption = array[1];
									try
									{
										await inventory.SendBagsAsync(item.Connection, characters.Find(item.Account, item.Character), ct);
									}
									catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
									{
										Warn(ex, item.Connection);
									}
								}
								await AdvanceAsync(id, ct);
							}
						}
						goto IL_092f;
					}
					flag = opcode == 43 && array.Length == 24;
					if (flag)
					{
						StormRun.RunState state3 = run.State;
						flag = ((state3 == StormRun.RunState.Fighting || state3 == StormRun.RunState.Succeeded) ? true : false);
					}
					if (flag)
					{
						await PickLoot(c, run, state, array, ct);
						return true;
					}
					if (run.State != StormRun.RunState.Fighting || run.Members.Single((StormRun.Member m) => m.Character == owner.Character).Dead || battle.Members.Count != Enumerable.Count(run.Members, (StormRun.Member m) => !m.Expired) || battle.Members.Any((StormBattle.Participant m) => !m.State.Loaded || m.Connection.QuestAdventure != m.State))
					{
						return true;
					}
					if (opcode != 39)
					{
						goto IL_05f2;
					}
					int num4 = array.Length;
					if (num4 < 88 || num4 > 512 || array.Length % 8 != 0)
					{
						goto IL_05f2;
					}
					await MonsterDied(c, run, state, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
					goto end_IL_04cf;
					IL_0928:
					return true;
					IL_06a7:
					if (!Awards.Claim(owner, id, Clock.GetUtcNow()))
					{
						return true;
					}
					run = OwnedRun(c, id);
					await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
					foreach (StormBattle.Participant item in battle.Members.Where((StormBattle.Participant m) => m.State.Settled && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
					{
						try
						{
							await Send(item.Connection, 1, 71, Awards.Selection(run), ct);
						}
						catch (IOException e)
						{
							Warn(e, item.Connection);
						}
						catch (OperationCanceledException ex2) when (Cn110StormCardSelectionR84.IsDisconnectedRecipient(ex2, item.Connection, ct))
						{
							Warn(ex2, item.Connection);
						}
					}
					goto IL_092f;
					end_IL_04cf:;
				}
				catch (Exception ex3) when (((ex3 is InvalidDataException || ex3 is ArgumentException || ex3 is OverflowException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "STORM", $"C{opcode} rejected: {ex3.Message}", c.ConnectionId);
				}
				return true;
			}
		}
		return false;
	}

	private void SaveReturn(StormRun run, long character)
	{
		StormRun.Member member = run.Members.Single((StormRun.Member m) => m.Character == character);
		StormRun.ReturnTown returnTown = run.Entry.Returns.Single((StormRun.ReturnTown t) => t.Character == character);
		CharacterRecord characterRecord = characters.Find(member.Account, character) ?? throw new InvalidDataException("Missing Storm return owner");
		if (!characters.SaveLocation(member.Account, character, new CharacterLocation(returnTown.Town, returnTown.Area, returnTown.X, returnTown.Y, characterRecord.TownState)))
		{
			throw new InvalidDataException("Storm return location conflict");
		}
	}

	private async Task MonsterDied(GameConnectionState c, StormRun run, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return;
		}
		StormBattle battle = state.Storm;
		int room = state.Room;
		int layer = state.Layer;
		byte[] record = records[slot];
		SpecialDungeonOwner owner = Owner(c);
		if (run.Encounter.ActorAlive(room, layer, slot))
		{
			StormRun.GroundDrop[] drops = RollLoot(run, battle, room, layer, slot, record);
			uint monster = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
			string key = $"kill:{room}:{layer}:{slot}";
			long[] present = (from participant in battle.Members
				where participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && participant.State.Room == room && participant.State.Layer == layer && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)
				select participant.Character).ToArray();
			if ((object)runs.Execute(owner, battle.RunId, key, Encoding.UTF8.GetBytes($"{key}:{monster}"), Clock.GetUtcNow(), (StormRun next) =>
			{
				if (!next.Kill(owner.Character, c.ConnectionId, battle.Attempt, room, layer, slot, monster, present, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Storm monster ownership changed");
				}
				if (!battle.Profile.DisableDrop)
				{
					next.AddGroundDrops(room, layer, slot, drops);
				}
				SpecialDungeonEconomy[] economy = adventure.StormKillExperience(battle, next, record).Select((KeyValuePair<SpecialDungeonOwner, SpecialDungeonExperience> keyValuePair) =>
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
				return new StormRunStore.Transition(new byte[1] { 1 }, economy)
				{
					Quests = adventure.StormQuestPlan(battle, next, record, battle.RunId + ":" + key)
				};
			}) == null)
			{
				return;
			}
			run = OwnedRun(c, battle.RunId);
			pendingLoot.Remove((battle.RunId, room, layer, slot));
			foreach (StormBattle.Participant member in battle.Members)
			{
				pendingQuests.Add((battle.RunId, member.Connection.ConnectionId));
			}
		}
		Cn115QuestAdventure.RefreshStorm(battle, run);
		foreach (StormBattle.Participant p in battle.Members.Where((StormBattle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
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

	private async Task Move(GameConnectionState c, StormRun run, QuestAdventureState state, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		StormBattle battle = state.Storm;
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
		if ((object)runs.Execute(owner, battle.RunId, key, body, Clock.GetUtcNow(), (StormRun next) =>
		{
			if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, x, y, layer))
			{
				throw new InvalidDataException("Storm door unavailable");
			}
			return new StormRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
		foreach (StormBattle.Participant member in battle.Members)
		{
			member.State.Room = run.Encounter.Room;
			member.State.Layer = run.Encounter.Layer;
			member.State.EntryDirection = entryDirection;
			member.State.StormPlacement = MoveMapCn115.Placement(body);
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
			throw new InvalidOperationException("Storm already attached");
		}
		adventure = engine;
		engine.Storm = this;
		engine.Fatigue = fatigue;
		Awards = new Cn115StormAwards(catalog, runs, characters, storage, Rewards ?? throw new InvalidOperationException("Storm rewards missing"));
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private StormRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		StormRun stormRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (stormRun == null || !stormRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Storm connection does not own run");
		}
		return stormRun;
	}

	private Cn115PartyDirectory.Member[] Online(StormRun run)
	{
		return (from m in run.Members
			where connections.TryGetValue(m.Character, out GameConnectionState value) && Live(value, m) && run.Owns(m.Account, m.Character, value.ConnectionId)
			select new Cn115PartyDirectory.Member(m.Account, m.Character, m.Seat, connections[m.Character])).ToArray();
	}

	private static bool Live(GameConnectionState c, StormRun.Member m)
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
			throw new InvalidDataException("Storm requires the ordinary party leader");
		}
		Cn115PartyDirectory.Member[] array = snapshot?.Members ?? new Cn115PartyDirectory.Member[1]
		{
			new Cn115PartyDirectory.Member(owner.Account, owner.Character, 0, c)
		};
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		StormRun stormRun;
		if ((object)savedSpecialDungeon == null)
		{
			if ((object)snapshot != null && snapshot.RunId != null)
			{
				throw new InvalidDataException("Party belongs to another run");
			}
			StormRun.ReturnTown[] returns = array.Select((Cn115PartyDirectory.Member m) =>
			{
				CharacterRecord characterRecord = characters.Find(m.Account, m.Character) ?? throw new InvalidDataException("Missing admission member");
				GameConnectionState gameConnectionState = m.Connection ?? throw new InvalidDataException("Offline admission member");
				return new StormRun.ReturnTown(m.Character, gameConnectionState.QuestTownId ?? characterRecord.TownId, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownArea : characterRecord.AreaId, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownX : characterRecord.X, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownY : characterRecord.Y);
			}).ToArray();
			int num = Random.Shared.Next(catalog.Variants[dungeon].Mazes);
			stormRun = new StormRun(catalog, dungeon, num, template(dungeon, num), (uint)Random.Shared.NextInt64(), owner.Character, array.Select((Cn115PartyDirectory.Member m) => new StormRun.Member(m.Account, m.Character, m.Connection?.ConnectionId ?? 0, m.Seat)).ToArray(), disconnectSeconds, period(now))
			{
				Entry = new StormRun.EntryContext(c.Cn115ServerNo, c.Cn115ChannelNo, ((object)snapshot == null) ? null : new LegionRun.RecruitmentState(snapshot.Server, snapshot.Channel, snapshot.Options), returns)
			};
			admission.Quote(c, stormRun, array, now);
			string key = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if ((object)runs.Create(owner, stormRun, key, frame.ToArray(), new byte[1] { 1 }, now) == null)
			{
				throw new InvalidDataException("Storm creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "storm")
			{
				throw new InvalidDataException("Another paid run owns this character");
			}
			stormRun = OwnedRun(c, savedSpecialDungeon.RunId);
			if (stormRun.Variant.Dungeon != dungeon || stormRun.State != StormRun.RunState.Ready)
			{
				throw new InvalidDataException("Storm selection changed");
			}
		}
		string text = stormRun.Id.ToString("N");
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
		SpecialDungeonEconomy[] payment = admission.Quote(c, stormRun, array, now);
		if ((object)runs.Execute(owner, text, "admission", "admission"u8.ToArray(), now, (StormRun next) =>
		{
			if (!next.Start(owner.Character, now))
			{
				throw new InvalidDataException("Storm start changed");
			}
			return new StormRunStore.Transition(new byte[1] { 1 }, payment);
		}) == null)
		{
			throw new InvalidDataException("Storm admission conflict");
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
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Storm", ct);
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing Storm scene");
		StormRun run = OwnedScene(c, questAdventureState);
		SpecialDungeonOwner owner = Owner(c);
		return runs.PrepareBattleUse(owner, questAdventureState.Storm.RunId, Clock.GetUtcNow(), (StormRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Attempt == run.Attempt && !next.Members.Single((StormRun.Member m) => m.Character == owner.Character).Dead);
	}

	private StormRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		StormBattle stormBattle = state.Storm ?? throw new InvalidDataException("Missing Storm scene");
		StormRun stormRun = OwnedRun(c, stormBattle.RunId);
		if (stormRun.State != StormRun.RunState.Fighting || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || stormRun.Attempt != stormBattle.Attempt || state.Room != stormRun.Encounter.Room || state.Layer != stormRun.Encounter.Layer || !stormBattle.Members.Any((StormBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("Storm life belongs to another scene");
		}
		return stormRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		StormRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Storm death is not owned");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.Storm.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (StormRun next) =>
		{
			if (!next.Die(owner.Character, c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("Storm death generation changed");
			}
			return new StormRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Storm death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		StormRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Storm revive is not owned");
		}
		return runs.PrepareBattleUse(owner, state.Storm.RunId, Clock.GetUtcNow(), (StormRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, c.ConnectionId, run.Attempt, death.Generation));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		StormRun run = OwnedScene(c, state);
		foreach (StormBattle.Participant item in state.Storm.Members.Where((StormBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await PublishLife(run, item, force: false, ct);
		}
	}

	private async Task PublishLife(StormRun run, StormBattle.Participant recipient, bool force, CancellationToken ct)
	{
		if (!recipient.State.Loaded || !run.Owns(recipient.Account, recipient.Character, recipient.Connection.ConnectionId))
		{
			return;
		}
		foreach (StormRun.Member item in run.Members.Where((StormRun.Member m) => !m.Expired && m.LifeGeneration > 0))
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
					log.Write(ProtocolLogLevel.Warn, "STORM", "Committed life retained: " + ex.Message, recipient.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyLifeProjectionR70.IsDisconnectedRecipient(ex2, recipient.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "STORM", "Committed life retained: " + ex2.Message, recipient.Connection.ConnectionId);
				}
			}
		}
	}

	private async Task Entrance(GameConnectionState c, CancellationToken ct)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		byte[] fingerprint = admission.Roster(specialDungeonOwner.Account, c.Cn115ServerNo, Clock.GetUtcNow());
		(long ConnectionId, long Character) key = (ConnectionId: c.ConnectionId, Character: specialDungeonOwner.Character);
		if (!entranceViews.TryGetValue(key, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)fingerprint))
		{
			await Send(c, 0, 2259, fingerprint, ct);
			entranceViews[key] = fingerprint;
		}
	}

	public async Task RefreshEntranceAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length == 21 && c.Session.AccountId.HasValue && c.Session.SelectedCharacterId.HasValue)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && c.QuestAdventure == null && admission.AtGate(c) && Cn115DungeonEntry.IsMenuRequest(Cn115PacketCipher.Transform(cn115KeyMaterial, 15, frame.Span.Slice(13), encrypt: false), c.PreviousQuestSettlement?.Id))
			{
				await Entrance(c, ct);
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
			throw new InvalidOperationException("Storm composition incomplete");
		}
		StormRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (StormRun run in array)
		{
			StormRun.EntryContext? entryContext = run.Entry ?? throw new InvalidDataException("Missing Storm entry context");
			StormRun.Member member = run.Members[0];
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
		if (saved?.Content != "storm")
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(account, actor);
		StormRun run = runs.Find(specialDungeonOwner, saved.RunId, now);
		if (run.Closed)
		{
			return;
		}
		StormRun.EntryContext entry = run.Entry;
		if ((object)entry == null || entry.Server != c.Cn115ServerNo || entry.Channel != c.Cn115ChannelNo)
		{
			return;
		}
		StormRun.Member member = run.Members.Single((StormRun.Member m) => m.Character == actor);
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
			if ((object)runs.Execute(specialDungeonOwner, saved.RunId, text, Encoding.UTF8.GetBytes(text), now, (StormRun next) =>
			{
				if (!next.Reconnect(account, actor, c.ConnectionId, now))
				{
					throw new InvalidDataException("Storm reconnect expired");
				}
				return new StormRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
		StormRun run = runs.Find(owner, id, now);
		if (run == null)
		{
			active.Remove(id);
			return;
		}
		if (!run.Closed)
		{
			StormRun preview = StormRun.Restore(catalog, template(run.Variant.Dungeon, run.Maze), run.Capture(), now, disconnect: false);
			foreach (StormRun.Member item in preview.Members.Where((StormRun.Member m) => !m.Expired && !m.DisconnectedAt.HasValue && !preview.Exited.Contains(m.Character)))
			{
				if (!connections.TryGetValue(item.Character, out GameConnectionState value) || value.ConnectionId != item.Connection || !Live(value, item))
				{
					preview.Disconnect(item.Character, item.Connection, now);
				}
			}
			preview.Advance(now);
			if (preview.State == StormRun.RunState.Suspended)
			{
				preview.Resume(preview.Leader);
			}
			if (!((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(run.Capture()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(preview.Capture())))
			{
				string text = $"advance:{counters.Find(owner.Account, owner.Character, id).Revision}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (StormRun next) =>
				{
					foreach (StormRun.Member item2 in next.Members.Where((StormRun.Member m) => !m.Expired && !m.DisconnectedAt.HasValue && !next.Exited.Contains(m.Character)))
					{
						if (!connections.TryGetValue(item2.Character, out GameConnectionState value3) || value3.ConnectionId != item2.Connection || !Live(value3, item2))
						{
							next.Disconnect(item2.Character, item2.Connection, now);
						}
					}
					next.Advance(now);
					if (next.State == StormRun.RunState.Suspended)
					{
						next.Resume(next.Leader);
					}
					return new StormRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return;
				}
				run = runs.Find(owner, id, now);
			}
		}
		battles.TryGetValue(id, out StormBattle battle);
		if (battle != null)
		{
			foreach (StormBattle.Participant p in battle.Members.Where((StormBattle.Participant participant) => run.Exited.Contains(participant.Character)))
			{
				try
				{
					await adventure.ReturnStormAsync(p, run.Entry.Returns.Single((StormRun.ReturnTown t) => t.Character == p.Character), ct);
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
		if (run.State == StormRun.RunState.Suspended && battle != null)
		{
			foreach (StormBattle.Participant member2 in battle.Members)
			{
				member2.State.Loaded = false;
			}
		}
		StormRun.RunState state = run.State;
		if (((state == StormRun.RunState.Fighting || state == StormRun.RunState.Succeeded) ? 1 : 0) != 0)
		{
			Cn115PartyDirectory.Member[] online = Online(run);
			if (online.Length != 0)
			{
				if (run.ActorAttempt != run.Attempt)
				{
					int first = Math.Max(run.ActorNext, Math.Max(checked((int)run.Members.Max((StormRun.Member m) => m.Character) + 1), online.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster)));
					string text2 = $"actors:{run.Attempt}";
					if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, (StormRun next) =>
					{
						if (!next.ReserveActors(first))
						{
							throw new InvalidDataException("Storm actor reservation failed");
						}
						return new StormRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						return;
					}
					run = runs.Find(owner, id, now);
				}
				if (battle == null || battle.Attempt != run.Attempt)
				{
					Dictionary<string, StormBattle> dictionary = battles;
					string key = id;
					StormBattle value2;
					battle = (value2 = adventure.PrepareStorm(online, run, this));
					dictionary[key] = value2;
				}
				battle.Roster.RemoveAll((StormBattle.Participant participant) => !run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId) && (!run.Exited.Contains(participant.Character) || participant.Connection.QuestAdventure != participant.State || participant.Connection.Disconnected.IsCancellationRequested));
				Cn115PartyDirectory.Member[] array = online;
				foreach (Cn115PartyDirectory.Member member in array)
				{
					Cn115QuestAdventure.RebindStorm(battle, member, run);
				}
				Cn115QuestAdventure.RefreshStorm(battle, run);
				foreach (StormBattle.Participant p2 in battle.Members.Where((StormBattle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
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
							await adventure.EnterStormAsync(p2, ct);
						}
						else if (!p2.RoomSent)
						{
							await adventure.SendStormRoomAsync(p2, full: true, ct);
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
				if (battle.Members.Count == online.Length && online.Length == Enumerable.Count(run.Members, (StormRun.Member m) => !m.Expired && !run.Exited.Contains(m.Character)) && battle.Members.All((StormBattle.Participant participant) => participant.EntrySent && participant.RoomSent && participant.LoadingRequested))
				{
					foreach (StormBattle.Participant p2 in battle.Members.Where((StormBattle.Participant participant) => !participant.State.Loaded))
					{
						try
						{
							await adventure.LoadStormAsync(p2, ct);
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
		}
		if (run.State == StormRun.RunState.Succeeded && Awards.Freeze(owner, id, now))
		{
			run = runs.Find(owner, id, now);
			if (battle != null)
			{
				foreach (StormBattle.Participant p2 in battle.Members.Where((StormBattle.Participant participant) => participant.State.Loaded && !participant.ClearSent && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
				{
					try
					{
						await adventure.ClearStormAsync(p2, ct);
						p2.ClearSent = true;
					}
					catch (IOException e4)
					{
						Warn(e4, p2.Connection);
					}
					catch (OperationCanceledException ex4) when (Cn110PartyProjectionIsolationR62.IsRecipientDisconnect(ex4, p2.Connection, ct))
					{
						Warn(ex4, p2.Connection);
					}
				}
			}
		}
		if (battle != null)
		{
			await PublishQuests(run, ct);
			foreach (StormBattle.Participant item3 in battle.Members.Where((StormBattle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				await PublishLife(run, item3, force: false, ct);
			}
			foreach (StormBattle.Participant p3 in battle.Members.Where((StormBattle.Participant participant) => run.Closed || run.Exited.Contains(participant.Character)))
			{
				try
				{
					await adventure.ReturnStormAsync(p3, run.Entry.Returns.Single((StormRun.ReturnTown t) => t.Character == p3.Character), ct);
				}
				catch (IOException e5)
				{
					Warn(e5, p3.Connection);
				}
				catch (OperationCanceledException ex5) when (Cn110PartyProjectionIsolationR62.IsRecipientDisconnect(ex5, p3.Connection, ct))
				{
					Warn(ex5, p3.Connection);
				}
			}
		}
		if (run.Closed && (battle == null || battle.Members.All((StormBattle.Participant participant) => participant.Connection.QuestAdventure != participant.State || participant.Connection.Disconnected.IsCancellationRequested)))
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
		log.Write(ProtocolLogLevel.Warn, "STORM", "Committed projection retained: " + e.Message, c.ConnectionId);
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
							log.Write(ProtocolLogLevel.Warn, "STORM", "Timer retained " + id + ": " + ex.Message, 0L);
						}
					}
				}
				catch (Exception ex) when (!(ex is OperationCanceledException && stopping.IsCancellationRequested))
				{
					log.Write(ProtocolLogLevel.Error, "STORM", "Timer tick failed: " + ex.Message, 0L);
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
			log.Write(ProtocolLogLevel.Error, "STORM", "Timer loop terminated unexpectedly: " + ex.Message, 0L);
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
		if (!catalog.Variants.TryGetValue(checked((int)drops.Dungeon), out PvfStormCatalog.Variant value) || drops.Channel != (value.Weekly ? "dgn_normal" : "dgn_hell"))
		{
			throw new InvalidDataException("Different Storm drop channel");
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
			throw new InvalidDataException("Missing Storm ground rewards");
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

	private StormRun.GroundDrop[] RollLoot(StormRun run, StormBattle battle, int room, int layer, int slot, byte[] record)
	{
		if (battle.Profile.DisableDrop || battle.Members[0].State.CurrentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6))))
		{
			return Array.Empty<StormRun.GroundDrop>();
		}
		(string, int, int, int) key = (battle.RunId, room, layer, slot);
		if (pendingLoot.TryGetValue(key, out StormRun.GroundDrop[] value))
		{
			return value;
		}
		uint num = Math.Max(1u, Math.Max(checked(run.GroundDrops.Select((StormRun.GroundDrop d) => d.Key).DefaultIfEmpty(0u).Max() + 1), battle.Members.Max((StormBattle.Participant m) => m.Connection.NextOrdinaryDrop)));
		List<StormRun.GroundDrop> list = new List<StormRun.GroundDrop>();
		foreach (StormBattle.Participant item in battle.Members.Where((StormBattle.Participant p) => p.State.Loaded && p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			byte[][] array = RollGroundCores(battle.Profile, record);
			foreach (byte[] core in array)
			{
				if (num == uint.MaxValue)
				{
					throw new InvalidDataException("Storm ground object keys exhausted");
				}
				list.Add(new StormRun.GroundDrop(item.Character, num++, room, layer, slot, core));
			}
		}
		foreach (StormBattle.Participant member in battle.Members)
		{
			member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, num);
		}
		return pendingLoot[key] = list.ToArray();
	}

	private Task SendLootDeath(StormRun run, StormBattle.Participant p, ushort actor, CancellationToken ct)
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

	private async Task ReplayRoom(StormRun run, StormBattle.Participant p, CancellationToken ct)
	{
		foreach (ushort item in p.State.Dead)
		{
			await SendLootDeath(run, p, item, ct);
		}
		await PublishLife(run, p, force: true, ct);
		pendingQuests.Add((run.Id.ToString("N"), p.Connection.ConnectionId));
	}

	private async Task PickLoot(GameConnectionState c, StormRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		uint? key = DungeonDropCn115.PickupKey(body);
		StormRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((StormRun.GroundDrop d) => d.Key == key && d.Character == owner.Character && d.Room == state.Room && d.Layer == state.Layer);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing Storm loot owner");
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
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, state.Storm.RunId, c.ConnectionId, state.Storm.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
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

	private async Task PublishQuests(StormRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		if (adventure == null || !battles.TryGetValue(id, out StormBattle battle))
		{
			return;
		}
		pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id && !battle.Members.Any((StormBattle.Participant m) =>
		{
			GameConnectionState connection = m.Connection;
			return connection != null && connection.ConnectionId == k.Connection && run.Owns(m.Account, m.Character, connection.ConnectionId);
		}));
		foreach (StormBattle.Participant member in battle.Members)
		{
			GameConnectionState c = member.Connection;
			if (c != null && pendingQuests.Contains((id, c.ConnectionId)) && run.Owns(member.Account, member.Character, c.ConnectionId))
			{
				try
				{
					await adventure.PublishStormQuests(c, ct);
					pendingQuests.Remove((id, c.ConnectionId));
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "STORM", "Quest projection retained: " + ex.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyQuestProjectionR68.IsDisconnectedRecipient(ex2, c, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "STORM", "Quest projection retained: " + ex2.Message, c.ConnectionId);
				}
			}
		}
	}
}
