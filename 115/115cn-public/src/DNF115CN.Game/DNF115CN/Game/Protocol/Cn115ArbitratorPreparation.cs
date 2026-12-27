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

public sealed class Cn115ArbitratorPreparation(Cn115PartyDirectory parties, ArbitratorRunStore runs, SqliteSpecialDungeonStore counters, PvfArbitratorCatalog catalog, Func<int, byte, PvfLegacyRaidScene> template, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115Inventory inventory, Cn115ArbitratorAdmission admission, Cn115Fatigue fatigue, Func<SpecialDungeonOwner, byte, uint, ArbitratorRun.Reward> prepareRewards, Cn115ArbitratorGauge gauge, int disconnectSeconds, IProtocolLog log) : IAsyncDisposable
{
	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private readonly Dictionary<long, GameConnectionState> connections = new Dictionary<long, GameConnectionState>();

	private readonly Dictionary<string, ArbitratorBattle> battles = new Dictionary<string, ArbitratorBattle>();

	private readonly HashSet<(string Run, long Connection)> admissionViews = new HashSet<(string, long)>();

	private Cn115QuestAdventure? adventure;

	private readonly Dictionary<(string Run, long Attempt, long Connection, long Character), DungeonCharacterLife> lifeViews = new Dictionary<(string, long, long, long), DungeonCharacterLife>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timerLoop;

	private bool recovered;

	private readonly Dictionary<(string Run, int Room, int Layer, int Slot), ArbitratorRun.GroundDrop[]> pendingLoot = new Dictionary<(string, int, int, int), ArbitratorRun.GroundDrop[]>();

	private readonly HashSet<(string Run, long Connection)> pendingQuests = new HashSet<(string, long)>();

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; set; }

	public Cn115ArbitratorGauge Gauge { get; } = gauge;

	internal bool ClaimsPartySelection(GameConnectionState c, ReadOnlyMemory<byte> frame)
	{
		if (frame.Length == 45)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && c.QuestAdventure == null)
			{
				Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
				if ((object)snapshot != null)
				{
					PartyCn115.CreateRequest options = snapshot.Options;
					if ((object)options != null && options.Mode == 0 && !snapshot.Closing && Cn115PartyDirectory.HumanMemberCount(snapshot) > 1)
					{
						ReadOnlySpan<byte> span = frame.Span;
						Cn115DungeonEntry? cn115DungeonEntry = Cn115DungeonEntry.Parse(Cn115PacketCipher.Transform(cn115KeyMaterial, 16, span.Slice(13, span.Length - 13), encrypt: false), allowLegacyHell: true);
						if (cn115DungeonEntry.HasValue)
						{
							Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
							if (valueOrDefault.Quest == 0)
							{
								return valueOrDefault.Dungeon == catalog.Dungeon;
							}
						}
						return false;
					}
				}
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
					await Gauge.ReconcileAsync(c, ct);
					await adventure.MenuTayberrsAsync(c, template(0, checked((byte)catalog.Difficulties[0])).Profile, ct);
					return true;
				}
				if (!(savedSpecialDungeon?.Content == "arbitrator") && c.QuestAdventure?.Arbitrator == null && (!cn115DungeonEntry.HasValue || cn115DungeonEntry.Value.Dungeon > int.MaxValue || cn115DungeonEntry.Value.Dungeon != catalog.Dungeon))
				{
					return false;
				}
				try
				{
					if (flag2 && cn115DungeonEntry.HasValue)
					{
						Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
						if (valueOrDefault.Quest == 0 && valueOrDefault.Dungeon == catalog.Dungeon && catalog.Difficulties.Contains(valueOrDefault.Difficulty))
						{
							if ((object)savedSpecialDungeon != null)
							{
								ArbitratorRun arbitratorRun = runs.Find(Owner(c), savedSpecialDungeon.RunId, Clock.GetUtcNow());
								if (arbitratorRun == null || arbitratorRun.State != ArbitratorRun.RunState.Ready)
								{
									goto IL_080b;
								}
							}
							if (!c.QuestDungeonMenu && ClaimsPartySelection(c, frame) && c.Session.SelectedCharacterId == parties.Find(c)?.Leader && admission.AtGate(c))
							{
								await adventure.MenuTayberrsAsync(c, template(0, valueOrDefault.Difficulty).Profile, ct);
							}
							await Enter(c, valueOrDefault.Difficulty, frame, ct);
							return true;
						}
					}
					goto IL_080b;
					IL_0804:
					return true;
					IL_080b:
					if (savedSpecialDungeon?.Content != "arbitrator")
					{
						return true;
					}
					string id = savedSpecialDungeon.RunId;
					await AdvanceAsync(id, ct);
					ArbitratorRun arbitratorRun2 = OwnedRun(c, id);
					SpecialDungeonOwner owner = Owner(c);
					QuestAdventureState state = c.QuestAdventure;
					if (state == null)
					{
						goto IL_0804;
					}
					ArbitratorBattle arbitrator = state.Arbitrator;
					if (arbitrator == null || arbitrator.RunId != id || arbitrator.Attempt != arbitratorRun2.Attempt)
					{
						goto IL_0804;
					}
					ArbitratorBattle.Participant p = arbitrator.Members.SingleOrDefault((ArbitratorBattle.Participant participant2) => participant2.Connection == c && participant2.State == state);
					if ((object)p == null || !p.EntrySent || !p.RoomSent)
					{
						return true;
					}
					flag = opcode == 42 && frame.Length == 13 && owner.Character == arbitratorRun2.Leader;
					if (flag)
					{
						flag = (uint)(arbitratorRun2.State - 1) <= 1u;
					}
					if (flag)
					{
						string key = "abandon";
						foreach (ArbitratorRun.Member member in arbitratorRun2.Members)
						{
							SaveReturn(arbitratorRun2, member.Character);
						}
						if ((object)runs.Execute(owner, id, key, "abandon"u8.ToArray(), Clock.GetUtcNow(), (ArbitratorRun next) =>
						{
							if (!next.Abandon(owner.Character))
							{
								throw new InvalidDataException("Arbitrator exit changed");
							}
							return new ArbitratorRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) != null)
						{
							await Send(c, 1, 42, new byte[1] { 1 }, ct);
							await AdvanceAsync(id, ct);
						}
						return true;
					}
					if (opcode == 42 && frame.Length == 13 && arbitratorRun2.State == ArbitratorRun.RunState.Succeeded && arbitratorRun2.Settled)
					{
						SaveReturn(arbitratorRun2, owner.Character);
						string text = $"exit:{owner.Character}";
						if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ArbitratorRun next) =>
						{
							if (!next.Exit(owner.Character))
							{
								throw new InvalidDataException("Arbitrator clear exit changed");
							}
							return new ArbitratorRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) == null)
						{
							return true;
						}
						await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
						await Send(c, 1, 42, new byte[1] { 1 }, ct);
						await AdvanceAsync(id, ct);
						return true;
					}
					byte[] array = ((frame.Length == 13) ? Array.Empty<byte>() : Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false));
					flag = opcode == 37 && array.Length == 16 && ((ReadOnlySpan<byte>)array.AsSpan()).IndexOfAnyExcept((byte)0) < 0;
					if (flag)
					{
						ArbitratorRun.RunState state2 = arbitratorRun2.State;
						flag = ((state2 == ArbitratorRun.RunState.Fighting || state2 == ArbitratorRun.RunState.Succeeded) ? true : false);
					}
					if (flag)
					{
						p.LoadingRequested = true;
						await AdvanceAsync(id, ct);
						return true;
					}
					if (!state.Loaded || state.Room != arbitratorRun2.Encounter.Room || state.Layer != arbitratorRun2.Encounter.Layer)
					{
						return true;
					}
					ushort num = opcode;
					if (((num == 46 || (uint)(num - 69) <= 3u || num == 1426) ? 1 : 0) != 0)
					{
						if (arbitratorRun2.State != ArbitratorRun.RunState.Succeeded || !arbitratorRun2.Settled || !p.ClearSent)
						{
							return true;
						}
						if (opcode == 46 && Cn110SettlementRequest.HasSupportedBodyLength(array.Length))
						{
							await adventure.CardsArbitratorAsync(p, DungeonRewardsCn115.NoCardCompletion(0u, 0u), ct);
							p.RewardSent = true;
							return true;
						}
						ushort num2 = opcode;
						bool flag3 = (((uint)(num2 - 69) <= 1u || num2 == 1426) ? true : false);
						if (flag3 && frame.Length == 13 && p.RewardSent)
						{
							await adventure.AcknowledgeArbitratorCardsAsync(c, (ushort)((opcode == 1426) ? 71 : opcode), ct);
							return true;
						}
						if (opcode == 72 && array.Length == 16 && array[0] == 1 && array[1] <= 2 && array[2] <= 1 && ((ReadOnlySpan<byte>)array.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
						{
							if (!Cn110AdvancedResultExitGuardR216.CanExit(c, owner.Account, owner.Character, c.ConnectionId, id, arbitratorRun2.Attempt, p.RewardSent))
							{
								return true;
							}
							ArbitratorBattle.Participant[] fanout = ((owner.Character == arbitratorRun2.Leader) ? arbitrator.Members.Where((ArbitratorBattle.Participant m) => m != p && m.Connection.QuestAdventure == m.State && !m.Connection.Disconnected.IsCancellationRequested && m.Connection.Session.AccountId == m.Account && m.Connection.Session.SelectedCharacterId == m.Character && Cn110AdvancedResultExitGuardR216.CanExit(m.Connection, m.Account, m.Character, m.Connection.ConnectionId, id, arbitratorRun2.Attempt, m.RewardSent)).ToArray() : Array.Empty<ArbitratorBattle.Participant>());
							string text2 = $"exit:{owner.Character}";
							SaveReturn(arbitratorRun2, owner.Character);
							ArbitratorBattle.Participant[] array2 = fanout;
							foreach (ArbitratorBattle.Participant participant in array2)
							{
								SaveReturn(arbitratorRun2, participant.Character);
							}
							if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (ArbitratorRun next) =>
							{
								if (!next.Exit(owner.Character))
								{
									throw new InvalidDataException("Arbitrator result exit changed");
								}
								ArbitratorBattle.Participant[] array4 = fanout;
								foreach (ArbitratorBattle.Participant participant2 in array4)
								{
									next.Exit(participant2.Character);
								}
								return new ArbitratorRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) == null)
							{
								return true;
							}
							p.ExitOption = array[1];
							await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
							ArbitratorBattle.Participant[] array3 = fanout;
							foreach (ArbitratorBattle.Participant tm in array3)
							{
								tm.ExitOption = array[1];
								try
								{
									await inventory.SendBagsAsync(tm.Connection, characters.Find(tm.Account, tm.Character), ct);
								}
								catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
								{
									log.Write(ProtocolLogLevel.Warn, "ARBITRATOR", "Party exit bag sync retained: " + ex.Message, tm.Connection.ConnectionId);
								}
							}
							await AdvanceAsync(id, ct);
							if (arbitratorRun2.Members.Count == 1 && p.ExitOption == 0 && c.QuestAdventure == null && counters.Find(owner.Account, owner.Character) == null && admission.AtGate(c))
							{
								await adventure.MenuTayberrsAsync(c, p.State.Profile, ct);
								await Enter(c, arbitratorRun2.Difficulty, frame, ct);
							}
						}
						return true;
					}
					flag = opcode == 43 && array.Length == 24;
					if (flag)
					{
						ArbitratorRun.RunState state3 = arbitratorRun2.State;
						flag = ((state3 == ArbitratorRun.RunState.Fighting || state3 == ArbitratorRun.RunState.Succeeded) ? true : false);
					}
					if (flag)
					{
						await PickLoot(c, arbitratorRun2, state, array, ct);
						return true;
					}
					if (arbitratorRun2.State != ArbitratorRun.RunState.Fighting || arbitratorRun2.Members.Single((ArbitratorRun.Member m) => m.Character == owner.Character).Dead || arbitrator.Members.Count != Enumerable.Count(arbitratorRun2.Members, (ArbitratorRun.Member m) => !m.Expired) || arbitrator.Members.Any((ArbitratorBattle.Participant m) => !m.State.Loaded || m.Connection.QuestAdventure != m.State))
					{
						return true;
					}
					if (opcode != 39)
					{
						goto IL_074f;
					}
					int num5 = array.Length;
					if (num5 < 88 || num5 > 512 || array.Length % 8 != 0)
					{
						goto IL_074f;
					}
					await MonsterDied(c, arbitratorRun2, state, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
					goto end_IL_04c6;
					IL_074f:
					if (opcode == 45 && array.Length == 128)
					{
						await Move(c, arbitratorRun2, state, frame, array, ct);
					}
					end_IL_04c6:;
				}
				catch (Exception ex2) when (((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "ARBITRATOR", $"C{opcode} rejected: {ex2.Message}", c.ConnectionId);
					if (opcode == 16 && c.QuestAdventure == null)
					{
						await Send(c, 1, 16, Cn115DungeonEntry.Failure(), ct);
					}
				}
				return true;
			}
		}
		return false;
	}

	private void SaveReturn(ArbitratorRun run, long character)
	{
		ArbitratorRun.Member member = run.Members.Single((ArbitratorRun.Member m) => m.Character == character);
		ArbitratorRun.ReturnTown returnTown = run.Entry.Returns.Single((ArbitratorRun.ReturnTown t) => t.Character == character);
		CharacterRecord characterRecord = characters.Find(member.Account, character) ?? throw new InvalidDataException("Missing Arbitrator return owner");
		if (!characters.SaveLocation(member.Account, character, new CharacterLocation(returnTown.Town, returnTown.Area, returnTown.X, returnTown.Y, characterRecord.TownState)))
		{
			throw new InvalidDataException("Arbitrator return location conflict");
		}
	}

	private async Task MonsterDied(GameConnectionState c, ArbitratorRun run, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return;
		}
		ArbitratorBattle battle = state.Arbitrator;
		int room = state.Room;
		int layer = state.Layer;
		byte[] record = records[slot];
		SpecialDungeonOwner owner = Owner(c);
		if (run.Encounter.ActorAlive(room, layer, slot))
		{
			ArbitratorRun.GroundDrop[] drops = RollLoot(run, battle, room, layer, slot, record);
			uint monster = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
			string key = $"kill:{room}:{layer}:{slot}";
			long[] present = (from participant in battle.Members
				where participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && participant.State.Room == room && participant.State.Layer == layer && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)
				select participant.Character).ToArray();
			if ((object)runs.Execute(owner, battle.RunId, key, Encoding.UTF8.GetBytes($"{key}:{monster}"), Clock.GetUtcNow(), (ArbitratorRun next) =>
			{
				if (!next.Kill(owner.Character, c.ConnectionId, battle.Attempt, room, layer, slot, monster, present, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Arbitrator monster ownership changed");
				}
				if (!battle.Profile.DisableDrop)
				{
					next.AddGroundDrops(room, layer, slot, drops);
				}
				List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
				if (next.State == ArbitratorRun.RunState.Succeeded)
				{
					if (!next.Settle())
					{
						throw new InvalidDataException("Arbitrator settlement changed");
					}
					foreach (ArbitratorRun.Member m in next.Members.Where((ArbitratorRun.Member member) => next.Eligible(member.Character)))
					{
						ArbitratorRun.Reward reward = next.PreparedRewards.Single((ArbitratorRun.Reward r) => r.Character == m.Character);
						list.Add(new SpecialDungeonEconomy(new SpecialDungeonOwner(m.Account, m.Character), checked((uint)storage.Gold(m.Account, m.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
						{
							ArbitratorProgress = new ArbitratorProgressChange(reward.Before with
							{
								Revision = reward.Before.Revision + 1
							}, reward.Gauge, reward.Safety, catalog.MaximumGauge, catalog.SafetyMaximum)
						});
					}
				}
				return new ArbitratorRunStore.Transition(new byte[1] { 1 }, list)
				{
					Quests = adventure.ArbitratorQuestPlan(battle, next, record, battle.RunId + ":" + key)
				};
			}) == null)
			{
				return;
			}
			run = OwnedRun(c, battle.RunId);
			pendingLoot.Remove((battle.RunId, room, layer, slot));
			foreach (ArbitratorBattle.Participant member in battle.Members)
			{
				pendingQuests.Add((battle.RunId, member.Connection.ConnectionId));
			}
		}
		Cn115QuestAdventure.RefreshArbitrator(battle, run);
		foreach (ArbitratorBattle.Participant p in battle.Members.Where((ArbitratorBattle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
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

	private async Task Move(GameConnectionState c, ArbitratorRun run, QuestAdventureState state, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		ArbitratorBattle battle = state.Arbitrator;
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
		if ((object)runs.Execute(owner, battle.RunId, key, body, Clock.GetUtcNow(), (ArbitratorRun next) =>
		{
			if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, x, y, layer))
			{
				throw new InvalidDataException("Arbitrator door unavailable");
			}
			return new ArbitratorRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
		foreach (ArbitratorBattle.Participant member in battle.Members)
		{
			member.State.Room = run.Encounter.Room;
			member.State.Layer = run.Encounter.Layer;
			member.State.EntryDirection = entryDirection;
			member.State.ArbitratorPlacement = MoveMapCn115.Placement(body);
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
			throw new InvalidOperationException("Arbitrator already attached");
		}
		adventure = engine;
		engine.Arbitrator = this;
		engine.Fatigue = fatigue;
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private ArbitratorRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		ArbitratorRun arbitratorRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (arbitratorRun == null || !arbitratorRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId))
		{
			throw new InvalidDataException("Arbitrator connection does not own run");
		}
		return arbitratorRun;
	}

	private Cn115PartyDirectory.Member[] Online(ArbitratorRun run)
	{
		return (from m in run.Members
			where connections.TryGetValue(m.Character, out GameConnectionState value) && Live(value, m) && run.Owns(m.Account, m.Character, value.ConnectionId)
			select new Cn115PartyDirectory.Member(m.Account, m.Character, m.Seat, connections[m.Character])).ToArray();
	}

	private static bool Live(GameConnectionState c, ArbitratorRun.Member m)
	{
		if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && c.Session.AccountId == m.Account)
		{
			return c.Session.SelectedCharacterId == m.Character;
		}
		return false;
	}

	private async Task Enter(GameConnectionState c, byte difficulty, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (adventure == null || !c.QuestDungeonMenu || c.QuestAdventure != null)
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
			throw new InvalidDataException("Arbitrator requires the ordinary party leader");
		}
		Cn115PartyDirectory.Member[] array = snapshot?.Members ?? new Cn115PartyDirectory.Member[1]
		{
			new Cn115PartyDirectory.Member(owner.Account, owner.Character, 0, c)
		};
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		ArbitratorRun arbitratorRun;
		if ((object)savedSpecialDungeon == null)
		{
			if ((object)snapshot != null && snapshot.RunId != null)
			{
				throw new InvalidDataException("Party belongs to another run");
			}
			ArbitratorRun.ReturnTown[] returns = array.Select((Cn115PartyDirectory.Member m) =>
			{
				CharacterRecord characterRecord = characters.Find(m.Account, m.Character) ?? throw new InvalidDataException("Missing admission member");
				GameConnectionState gameConnectionState = m.Connection ?? throw new InvalidDataException("Offline admission member");
				return new ArbitratorRun.ReturnTown(m.Character, gameConnectionState.QuestTownId ?? characterRecord.TownId, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownArea : characterRecord.AreaId, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownX : characterRecord.X, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownY : characterRecord.Y);
			}).ToArray();
			int num = Random.Shared.Next(catalog.Routes.Length);
			uint seed = (uint)Random.Shared.NextInt64();
			ArbitratorRun.Reward[] prepared = array.Select((Cn115PartyDirectory.Member m) => prepareRewards(new SpecialDungeonOwner(m.Account, m.Character), difficulty, seed)).ToArray();
			arbitratorRun = new ArbitratorRun(catalog, num, difficulty, template(num, difficulty), seed, owner.Character, array.Select((Cn115PartyDirectory.Member m) => new ArbitratorRun.Member(m.Account, m.Character, m.Connection?.ConnectionId ?? 0, m.Seat)).ToArray(), disconnectSeconds, prepared)
			{
				Entry = new ArbitratorRun.EntryContext(c.Cn115ServerNo, c.Cn115ChannelNo, ((object)snapshot == null) ? null : new LegionRun.RecruitmentState(snapshot.Server, snapshot.Channel, snapshot.Options), returns)
			};
			SpecialDungeonEconomy[] payment = admission.Quote(c, arbitratorRun, array, now);
			string key = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if ((object)runs.Create(owner, arbitratorRun, key, frame.ToArray(), new byte[1] { 1 }, now, payment) == null)
			{
				throw new InvalidDataException("Arbitrator creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "arbitrator")
			{
				throw new InvalidDataException("Another paid run owns this character");
			}
			arbitratorRun = OwnedRun(c, savedSpecialDungeon.RunId);
			if (arbitratorRun.Difficulty != difficulty || arbitratorRun.State != ArbitratorRun.RunState.Ready)
			{
				throw new InvalidDataException("Arbitrator selection changed");
			}
		}
		string text = arbitratorRun.Id.ToString("N");
		if (arbitratorRun.State == ArbitratorRun.RunState.Ready)
		{
			SpecialDungeonEconomy[] payment2 = admission.Quote(c, arbitratorRun, array, now);
			if ((object)runs.Execute(owner, text, "admission", "admission"u8.ToArray(), now, (ArbitratorRun next) =>
			{
				if (!next.Start(owner.Character, now))
				{
					throw new InvalidDataException("Arbitrator start changed");
				}
				return new ArbitratorRunStore.Transition(new byte[1] { 1 }, payment2);
			}) == null)
			{
				throw new InvalidDataException("Arbitrator admission conflict");
			}
		}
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
		StartTimer();
		await AdvanceAsync(text, ct);
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 Arbitrator", ct);
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing Arbitrator scene");
		ArbitratorRun run = OwnedScene(c, questAdventureState);
		SpecialDungeonOwner owner = Owner(c);
		return runs.PrepareBattleUse(owner, questAdventureState.Arbitrator.RunId, Clock.GetUtcNow(), (ArbitratorRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Attempt == run.Attempt && !next.Members.Single((ArbitratorRun.Member m) => m.Character == owner.Character).Dead);
	}

	private ArbitratorRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		ArbitratorBattle arbitratorBattle = state.Arbitrator ?? throw new InvalidDataException("Missing Arbitrator scene");
		ArbitratorRun arbitratorRun = OwnedRun(c, arbitratorBattle.RunId);
		if (arbitratorRun.State != ArbitratorRun.RunState.Fighting || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || arbitratorRun.Attempt != arbitratorBattle.Attempt || state.Room != arbitratorRun.Encounter.Room || state.Layer != arbitratorRun.Encounter.Layer || !arbitratorBattle.Members.Any((ArbitratorBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("Arbitrator life belongs to another scene");
		}
		return arbitratorRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		ArbitratorRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Arbitrator death is not owned");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.Arbitrator.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (ArbitratorRun next) =>
		{
			if (!next.Die(owner.Character, c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("Arbitrator death generation changed");
			}
			return new ArbitratorRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Arbitrator death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		ArbitratorRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("Arbitrator revive is not owned");
		}
		return runs.PrepareBattleUse(owner, state.Arbitrator.RunId, Clock.GetUtcNow(), (ArbitratorRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, c.ConnectionId, run.Attempt, death.Generation));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		ArbitratorRun run = OwnedScene(c, state);
		foreach (ArbitratorBattle.Participant item in state.Arbitrator.Members.Where((ArbitratorBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await PublishLife(run, item, force: false, ct);
		}
	}

	private async Task PublishLife(ArbitratorRun run, ArbitratorBattle.Participant recipient, bool force, CancellationToken ct)
	{
		if (!recipient.State.Loaded || !run.Owns(recipient.Account, recipient.Character, recipient.Connection.ConnectionId))
		{
			return;
		}
		foreach (ArbitratorRun.Member item in run.Members.Where((ArbitratorRun.Member m) => !m.Expired && m.LifeGeneration > 0))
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
					log.Write(ProtocolLogLevel.Warn, "ARBITRATOR", "Committed life retained: " + ex.Message, recipient.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyLifeProjectionR70.IsDisconnectedRecipient(ex2, recipient.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "ARBITRATOR", "Committed life retained: " + ex2.Message, recipient.Connection.ConnectionId);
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
			throw new InvalidOperationException("Arbitrator composition incomplete");
		}
		ArbitratorRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (ArbitratorRun run in array)
		{
			ArbitratorRun.EntryContext? entryContext = run.Entry ?? throw new InvalidDataException("Missing Arbitrator entry context");
			ArbitratorRun.Member member = run.Members[0];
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
		ActiveSpecialDungeon saved = counters.FindActive(account, actor, activeRuns);
		if (saved?.Content != "arbitrator")
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(account, actor);
		ArbitratorRun run = runs.Find(specialDungeonOwner, saved.RunId, now);
		if (run.Closed)
		{
			return;
		}
		ArbitratorRun.EntryContext entry = run.Entry;
		if ((object)entry == null || entry.Server != c.Cn115ServerNo || entry.Channel != c.Cn115ChannelNo)
		{
			return;
		}
		ArbitratorRun.Member member = run.Members.Single((ArbitratorRun.Member m) => m.Character == actor);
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
			if ((object)runs.Execute(specialDungeonOwner, saved.RunId, text, Encoding.UTF8.GetBytes(text), now, (ArbitratorRun next) =>
			{
				if (!next.Reconnect(account, actor, c.ConnectionId, now))
				{
					throw new InvalidDataException("Arbitrator reconnect expired");
				}
				return new ArbitratorRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
		if (!active.TryGetValue(id, out SpecialDungeonOwner owner) || adventure == null)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		ArbitratorRun run = runs.Find(owner, id, now);
		if (run == null)
		{
			active.Remove(id);
			return;
		}
		if (!run.Closed)
		{
			ArbitratorRun preview = ArbitratorRun.Restore(catalog, template(run.Maze, run.Difficulty), run.Capture(), now, disconnect: false);
			foreach (ArbitratorRun.Member item in preview.Members.Where((ArbitratorRun.Member m) => !m.Expired && !m.DisconnectedAt.HasValue && !preview.Exited.Contains(m.Character)))
			{
				if (!connections.TryGetValue(item.Character, out GameConnectionState value) || value.ConnectionId != item.Connection || !Live(value, item))
				{
					preview.Disconnect(item.Character, item.Connection, now);
				}
			}
			preview.Advance(now);
			if (preview.State == ArbitratorRun.RunState.Suspended)
			{
				preview.Resume(preview.Leader);
			}
			if (!((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(run.Capture()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(preview.Capture())))
			{
				string text = $"advance:{counters.Find(owner.Account, owner.Character, id).Revision}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (ArbitratorRun next) =>
				{
					foreach (ArbitratorRun.Member item2 in next.Members.Where((ArbitratorRun.Member m) => !m.Expired && !m.DisconnectedAt.HasValue && !next.Exited.Contains(m.Character)))
					{
						if (!connections.TryGetValue(item2.Character, out GameConnectionState value3) || value3.ConnectionId != item2.Connection || !Live(value3, item2))
						{
							next.Disconnect(item2.Character, item2.Connection, now);
						}
					}
					next.Advance(now);
					if (next.State == ArbitratorRun.RunState.Suspended)
					{
						next.Resume(next.Leader);
					}
					return new ArbitratorRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return;
				}
				run = runs.Find(owner, id, now);
			}
		}
		battles.TryGetValue(id, out ArbitratorBattle battle);
		if (battle != null)
		{
			foreach (ArbitratorBattle.Participant p in battle.Members.Where((ArbitratorBattle.Participant participant) => run.Exited.Contains(participant.Character)))
			{
				try
				{
					await adventure.ReturnArbitratorAsync(p, run.Entry.Returns.Single((ArbitratorRun.ReturnTown t) => t.Character == p.Character), ct);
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
		if (run.State == ArbitratorRun.RunState.Suspended && battle != null)
		{
			foreach (ArbitratorBattle.Participant member2 in battle.Members)
			{
				member2.State.Loaded = false;
			}
		}
		ArbitratorRun.RunState state = run.State;
		if (((state == ArbitratorRun.RunState.Fighting || state == ArbitratorRun.RunState.Succeeded) ? 1 : 0) != 0)
		{
			Cn115PartyDirectory.Member[] online = Online(run);
			if (online.Length != 0)
			{
				if (run.ActorAttempt != run.Attempt)
				{
					int first = Math.Max(run.ActorNext, Math.Max(checked((int)run.Members.Max((ArbitratorRun.Member m) => m.Character) + 1), online.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster)));
					string text2 = $"actors:{run.Attempt}";
					if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, (ArbitratorRun next) =>
					{
						if (!next.ReserveActors(first))
						{
							throw new InvalidDataException("Arbitrator actor reservation failed");
						}
						return new ArbitratorRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						return;
					}
					run = runs.Find(owner, id, now);
				}
				if (battle == null || battle.Attempt != run.Attempt)
				{
					Dictionary<string, ArbitratorBattle> dictionary = battles;
					string key = id;
					ArbitratorBattle value2;
					battle = (value2 = adventure.PrepareArbitrator(online, run, this));
					dictionary[key] = value2;
				}
				battle.Roster.RemoveAll((ArbitratorBattle.Participant participant) => !run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId) && (!run.Exited.Contains(participant.Character) || participant.Connection.QuestAdventure != participant.State || participant.Connection.Disconnected.IsCancellationRequested));
				Cn115PartyDirectory.Member[] array = online;
				foreach (Cn115PartyDirectory.Member member in array)
				{
					Cn115QuestAdventure.RebindArbitrator(battle, member, run);
				}
				Cn115QuestAdventure.RefreshArbitrator(battle, run);
				foreach (ArbitratorBattle.Participant p2 in battle.Members.Where((ArbitratorBattle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
				{
					try
					{
						if (!admissionViews.Contains((id, p2.Connection.ConnectionId)))
						{
							await inventory.SendBagsAsync(p2.Connection, characters.Find(p2.Account, p2.Character), ct);
							await Gauge.ReconcileAsync(p2.Connection, ct);
							admissionViews.Add((id, p2.Connection.ConnectionId));
						}
						if (!p2.EntrySent)
						{
							await adventure.EnterArbitratorAsync(p2, run.PreparedRewards.Single((ArbitratorRun.Reward r) => r.Character == p2.Character), ct);
						}
						else if (!p2.RoomSent)
						{
							await adventure.SendArbitratorRoomAsync(p2, full: true, ct);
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
				if (battle.Members.Count == online.Length && online.Length == Enumerable.Count(run.Members, (ArbitratorRun.Member m) => !m.Expired && !run.Exited.Contains(m.Character)) && battle.Members.All((ArbitratorBattle.Participant participant) => participant.EntrySent && participant.RoomSent && participant.LoadingRequested))
				{
					foreach (ArbitratorBattle.Participant p3 in battle.Members.Where((ArbitratorBattle.Participant participant) => !participant.State.Loaded))
					{
						try
						{
							await adventure.LoadArbitratorAsync(p3, ct);
							await ReplayRoom(run, p3, ct);
						}
						catch (IOException e3)
						{
							p3.State.Loaded = false;
							Warn(e3, p3.Connection);
						}
						catch (OperationCanceledException ex3) when (Cn110PartyLoadRecoveryR76.IsDisconnectedRecipient(ex3, p3.Connection, ct))
						{
							p3.State.Loaded = false;
							Warn(ex3, p3.Connection);
						}
					}
				}
			}
		}
		if (run.State == ArbitratorRun.RunState.Succeeded && run.Settled)
		{
			run = runs.Find(owner, id, now);
			if (battle != null)
			{
				foreach (ArbitratorBattle.Participant p3 in battle.Members.Where((ArbitratorBattle.Participant participant) => participant.State.Loaded && !participant.ClearSent && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
				{
					try
					{
						await adventure.ClearArbitratorAsync(p3, ct);
						p3.ClearSent = true;
					}
					catch (IOException e4)
					{
						Warn(e4, p3.Connection);
					}
					catch (OperationCanceledException ex4) when (Cn110PartyProjectionIsolationR62.IsRecipientDisconnect(ex4, p3.Connection, ct))
					{
						Warn(ex4, p3.Connection);
					}
				}
			}
		}
		if (battle != null)
		{
			await PublishQuests(run, ct);
			foreach (ArbitratorBattle.Participant p3 in battle.Members.Where((ArbitratorBattle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				try
				{
					await Gauge.ReconcileAsync(p3.Connection, ct);
				}
				catch (OperationCanceledException ex5) when (Cn110PartyGaugeReconcileR83.IsDisconnectedRecipient(ex5, p3.Connection, ct))
				{
					Warn(ex5, p3.Connection);
				}
			}
			foreach (ArbitratorBattle.Participant item3 in battle.Members.Where((ArbitratorBattle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				await PublishLife(run, item3, force: false, ct);
			}
			foreach (ArbitratorBattle.Participant p4 in battle.Members.Where((ArbitratorBattle.Participant participant) => run.Closed || run.Exited.Contains(participant.Character)))
			{
				try
				{
					await adventure.ReturnArbitratorAsync(p4, run.Entry.Returns.Single((ArbitratorRun.ReturnTown t) => t.Character == p4.Character), ct);
				}
				catch (IOException e5)
				{
					Warn(e5, p4.Connection);
				}
				catch (OperationCanceledException ex6) when (Cn110PartyProjectionIsolationR62.IsRecipientDisconnect(ex6, p4.Connection, ct))
				{
					Warn(ex6, p4.Connection);
				}
			}
		}
		if (!run.Closed || (battle != null && !battle.Members.All((ArbitratorBattle.Participant participant) => participant.Connection.QuestAdventure != participant.State || participant.Connection.Disconnected.IsCancellationRequested)))
		{
			return;
		}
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
		if (run.Members.Count <= 1 || battle == null || run.State != ArbitratorRun.RunState.Complete)
		{
			return;
		}
		foreach (ArbitratorBattle.Participant item4 in battle.Members.Where((ArbitratorBattle.Participant m) =>
		{
			byte? exitOption = m.ExitOption;
			if (exitOption.HasValue)
			{
				byte valueOrDefault = exitOption.GetValueOrDefault();
				if ((uint)valueOrDefault <= 1u)
				{
					return true;
				}
			}
			return false;
		}))
		{
			GameConnectionState connection = item4.Connection;
			Cn115PartyDirectory.Snapshot snapshot = parties.Find(connection);
			if (!connection.Disconnected.IsCancellationRequested && connection.Session.AccountId == item4.Account && connection.Session.SelectedCharacterId == item4.Character && connection.QuestAdventure == null && !connection.QuestDungeonMenu && !(connection.PreviousQuestSettlement != item4.State.Profile) && !(snapshot == null) && snapshot.RunId == null && !snapshot.Members.Any((Cn115PartyDirectory.Member m) => !run.Members.Any((ArbitratorRun.Member r) => r.Character == m.Character)) && admission.AtGate(connection))
			{
				try
				{
					await adventure.MenuTayberrsAsync(connection, item4.State.Profile, ct);
				}
				catch (IOException e6)
				{
					Warn(e6, connection);
				}
				catch (OperationCanceledException ex7) when (Cn110PartyExitRecoveryR78.IsDisconnectedRecipient(ex7, connection, ct))
				{
					Warn(ex7, connection);
				}
			}
		}
	}

	private void Warn(Exception e, GameConnectionState c)
	{
		log.Write(ProtocolLogLevel.Warn, "ARBITRATOR", "Committed projection retained: " + e.Message, c.ConnectionId);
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
					string[] array = active.Keys.ToArray();
					string[] array2 = array;
					foreach (string id in array2)
					{
						try
						{
							await AdvanceAsync(id, stopping.Token);
						}
						catch (Exception ex) when (!(ex is OperationCanceledException))
						{
							log.Write(ProtocolLogLevel.Warn, "ARBITRATOR", "Timer retained " + id + ": " + ex.Message, 0L);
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

	private ArbitratorRun.GroundDrop[] RollLoot(ArbitratorRun run, ArbitratorBattle battle, int room, int layer, int slot, byte[] record)
	{
		if (BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)) != catalog.ClearActor)
		{
			return Array.Empty<ArbitratorRun.GroundDrop>();
		}
		(string, int, int, int) key = (battle.RunId, room, layer, slot);
		if (pendingLoot.TryGetValue(key, out ArbitratorRun.GroundDrop[] value))
		{
			return value;
		}
		uint num = Math.Max(1u, Math.Max(checked(run.GroundDrops.Select((ArbitratorRun.GroundDrop d) => d.Key).DefaultIfEmpty(0u).Max() + 1), battle.Members.Max((ArbitratorBattle.Participant m) => m.Connection.NextOrdinaryDrop)));
		List<ArbitratorRun.GroundDrop> list = new List<ArbitratorRun.GroundDrop>();
		foreach (ArbitratorBattle.Participant p in battle.Members.Where((ArbitratorBattle.Participant participant) => participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			foreach (MailAttachment item in run.PreparedRewards.Single((ArbitratorRun.Reward r) => r.Character == p.Character).Items.Select((Cn115ContentRewards.Draw d) => d.Item))
			{
				if (num == uint.MaxValue)
				{
					throw new InvalidDataException("Arbitrator ground object keys exhausted");
				}
				list.Add(new ArbitratorRun.GroundDrop(p.Character, num++, room, layer, slot, item.State.ToArray())
				{
					Instance = Cn110GroundInstance.Copy(item)
				});
			}
		}
		foreach (ArbitratorBattle.Participant member in battle.Members)
		{
			member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, num);
		}
		return pendingLoot[key] = list.ToArray();
	}

	private Task SendLootDeath(ArbitratorRun run, ArbitratorBattle.Participant p, ushort actor, CancellationToken ct)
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

	private async Task ReplayRoom(ArbitratorRun run, ArbitratorBattle.Participant p, CancellationToken ct)
	{
		foreach (ushort item in p.State.Dead)
		{
			await SendLootDeath(run, p, item, ct);
		}
		await PublishLife(run, p, force: true, ct);
		pendingQuests.Add((run.Id.ToString("N"), p.Connection.ConnectionId));
	}

	private async Task PickLoot(GameConnectionState c, ArbitratorRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		uint? key = DungeonDropCn115.PickupKey(body);
		ArbitratorRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((ArbitratorRun.GroundDrop d) => d.Key == key && d.Character == owner.Character && d.Room == state.Room && d.Layer == state.Layer);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing Arbitrator loot owner");
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(2));
		uint gold = ((num == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(6)) : 0u);
		Cn115Inventory.GroundPickup groundPickup = ((!groundDrop.PickedSlot.HasValue && num != 0) ? inventory.PlanGroundPickup(player, groundDrop.Core, Cn110GroundInstance.Resolve(groundDrop.Core, groundDrop.Instance, run.PreparedRewards.Single((ArbitratorRun.Reward r) => r.Character == owner.Character).Items.Select((Cn115ContentRewards.Draw d) => d.Item))) : null);
		if (num != 0 && !groundDrop.PickedSlot.HasValue && (object)groundPickup == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		short slot = groundDrop.PickedSlot ?? groundPickup?.Slot ?? 0;
		byte[] response = adventure.TotalWarPickupBody(groundDrop.Key, checked((ushort)owner.Character), gold, slot);
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, state.Arbitrator.RunId, c.ConnectionId, state.Arbitrator.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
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

	private async Task PublishQuests(ArbitratorRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		if (adventure == null || !battles.TryGetValue(id, out ArbitratorBattle battle))
		{
			return;
		}
		pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id && !battle.Members.Any((ArbitratorBattle.Participant m) =>
		{
			GameConnectionState connection = m.Connection;
			return connection != null && connection.ConnectionId == k.Connection && run.Owns(m.Account, m.Character, connection.ConnectionId);
		}));
		foreach (ArbitratorBattle.Participant member in battle.Members)
		{
			GameConnectionState c = member.Connection;
			if (c != null && pendingQuests.Contains((id, c.ConnectionId)) && run.Owns(member.Account, member.Character, c.ConnectionId))
			{
				try
				{
					await adventure.PublishArbitratorQuests(c, ct);
					pendingQuests.Remove((id, c.ConnectionId));
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "ARBITRATOR", "Quest projection retained: " + ex.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110PartyQuestProjectionR68.IsDisconnectedRecipient(ex2, c, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "ARBITRATOR", "Quest projection retained: " + ex2.Message, c.ConnectionId);
				}
			}
		}
	}
}
