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

public sealed class Cn115AsrahanLibraryPreparation(Cn115PartyDirectory parties, AsrahanLibraryRunStore runs, SqliteSpecialDungeonStore counters, PvfAsrahanLibraryCatalog catalog, Func<int, byte, PvfLegacyRaidScene> template, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115Inventory inventory, Cn115AsrahanLibraryAdmission admission, Cn115Fatigue fatigue, Func<SpecialDungeonOwner, byte, uint, AsrahanLibraryRun.Reward> prepareRewards, Cn115AsrahanLibraryGauge gauge, int disconnectSeconds, IProtocolLog log) : IAsyncDisposable
{
	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private readonly Dictionary<long, GameConnectionState> connections = new Dictionary<long, GameConnectionState>();

	private readonly Dictionary<string, AsrahanLibraryBattle> battles = new Dictionary<string, AsrahanLibraryBattle>();

	private readonly HashSet<(string Run, long Connection)> admissionViews = new HashSet<(string, long)>();

	private Cn115QuestAdventure? adventure;

	private readonly Dictionary<(string Run, long Attempt, long Connection, long Character), DungeonCharacterLife> lifeViews = new Dictionary<(string, long, long, long), DungeonCharacterLife>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timerLoop;

	private bool recovered;

	private readonly Dictionary<(string Run, int Room, int Layer, int Slot), AsrahanLibraryRun.GroundDrop[]> pendingLoot = new Dictionary<(string, int, int, int), AsrahanLibraryRun.GroundDrop[]>();

	private readonly HashSet<(string Run, long Connection)> pendingQuests = new HashSet<(string, long)>();

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; init; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; init; }

	public Cn115AsrahanLibraryGauge Gauge { get; } = gauge;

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
				if (opcode == 15 && frame.Length == 21 && (object)savedSpecialDungeon == null && c.QuestAdventure == null && admission.AtGate(c) && adventure != null && Cn115DungeonEntry.IsMenuRequest(Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false), c.PreviousQuestSettlement?.Id))
				{
					await Gauge.ReconcileAsync(c, ct);
					await adventure.MenuTayberrsAsync(c, template(0, checked((byte)catalog.Difficulty)).Profile, ct);
					return true;
				}
				if (!(savedSpecialDungeon?.Content == "asrahan-library") && c.QuestAdventure?.AsrahanLibrary == null && (!cn115DungeonEntry.HasValue || cn115DungeonEntry.Value.Dungeon > int.MaxValue || cn115DungeonEntry.Value.Dungeon != catalog.Dungeon))
				{
					return false;
				}
				try
				{
					if (flag2 && cn115DungeonEntry.HasValue)
					{
						Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
						if (valueOrDefault.Quest == 0 && valueOrDefault.Dungeon == catalog.Dungeon && valueOrDefault.Difficulty == catalog.Difficulty)
						{
							if ((object)savedSpecialDungeon != null)
							{
								AsrahanLibraryRun? asrahanLibraryRun = runs.Find(Owner(c), savedSpecialDungeon.RunId, Clock.GetUtcNow());
								if (asrahanLibraryRun == null || asrahanLibraryRun.State != AsrahanLibraryRun.RunState.Ready)
								{
									goto IL_05a0;
								}
							}
							await Enter(c, valueOrDefault.Difficulty, frame, ct);
							return true;
						}
					}
					goto IL_05a0;
					IL_11dc:
					byte[] array;
					AsrahanLibraryRun asrahanLibraryRun2;
					QuestAdventureState state;
					if (opcode == 45 && array.Length == 128)
					{
						await Move(c, asrahanLibraryRun2, state, frame, array, ct);
					}
					goto end_IL_0480;
					IL_06ce:
					return true;
					IL_05a0:
					if (savedSpecialDungeon?.Content != "asrahan-library")
					{
						return true;
					}
					string id = savedSpecialDungeon.RunId;
					await AdvanceAsync(id, ct);
					asrahanLibraryRun2 = OwnedRun(c, id);
					SpecialDungeonOwner owner = Owner(c);
					state = c.QuestAdventure;
					if (state == null)
					{
						goto IL_06ce;
					}
					AsrahanLibraryBattle asrahanLibrary = state.AsrahanLibrary;
					if (asrahanLibrary == null || asrahanLibrary.RunId != id || asrahanLibrary.Attempt != asrahanLibraryRun2.Attempt)
					{
						goto IL_06ce;
					}
					AsrahanLibraryBattle.Participant p = asrahanLibrary.Members.SingleOrDefault((AsrahanLibraryBattle.Participant participant) => participant.Connection == c && participant.State == state);
					if ((object)p == null || !p.EntrySent || !p.RoomSent)
					{
						return true;
					}
					flag = opcode == 42 && frame.Length == 13 && owner.Character == asrahanLibraryRun2.Leader;
					if (flag)
					{
						AsrahanLibraryRun.RunState state2 = asrahanLibraryRun2.State;
						bool flag3 = (uint)(state2 - 1) <= 1u;
						flag = flag3;
					}
					if (flag)
					{
						string key = "abandon";
						foreach (AsrahanLibraryRun.Member member in asrahanLibraryRun2.Members)
						{
							SaveReturn(asrahanLibraryRun2, member.Character);
						}
						if ((object)runs.Execute(owner, id, key, "abandon"u8.ToArray(), Clock.GetUtcNow(), delegate(AsrahanLibraryRun next)
						{
							if (!next.Abandon(owner.Character))
							{
								throw new InvalidDataException("AsrahanLibrary exit changed");
							}
							return new AsrahanLibraryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) != null)
						{
							await Send(c, 1, 42, new byte[1] { 1 }, ct);
							await AdvanceAsync(id, ct);
						}
						return true;
					}
					if (opcode == 42 && frame.Length == 13 && asrahanLibraryRun2.State == AsrahanLibraryRun.RunState.Succeeded && asrahanLibraryRun2.Settled)
					{
						SaveReturn(asrahanLibraryRun2, owner.Character);
						string text = $"exit:{owner.Character}";
						if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(AsrahanLibraryRun next)
						{
							if (!next.Exit(owner.Character))
							{
								throw new InvalidDataException("AsrahanLibrary clear exit changed");
							}
							return new AsrahanLibraryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
						AsrahanLibraryRun.RunState state2 = asrahanLibraryRun2.State;
						bool flag3 = ((state2 == AsrahanLibraryRun.RunState.Fighting || state2 == AsrahanLibraryRun.RunState.Succeeded) ? true : false);
						flag = flag3;
					}
					if (flag)
					{
						p.LoadingRequested = true;
						await AdvanceAsync(id, ct);
						return true;
					}
					if (!state.Loaded || state.Room != asrahanLibraryRun2.Encounter.Room || state.Layer != asrahanLibraryRun2.Encounter.Layer)
					{
						return true;
					}
					ushort num = opcode;
					if ((num == 46 || (uint)(num - 69) <= 3u) ? true : false)
					{
						if (asrahanLibraryRun2.State != AsrahanLibraryRun.RunState.Succeeded || !asrahanLibraryRun2.Settled || !p.ClearSent)
						{
							return true;
						}
						if (opcode == 46 && array.Length == 64)
						{
							await adventure.CardsAsrahanLibraryAsync(p, DungeonRewardsCn115.NoCardCompletion(0u, 0u), ct);
							p.RewardSent = true;
							return true;
						}
						if (opcode == 72 && array.Length == 16 && array[0] == 1 && array[1] <= 2 && array[2] == 1 && ((ReadOnlySpan<byte>)array.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
						{
							string text2 = $"exit:{owner.Character}";
							SaveReturn(asrahanLibraryRun2, owner.Character);
							if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), delegate(AsrahanLibraryRun next)
							{
								if (!next.Exit(owner.Character))
								{
									throw new InvalidDataException("AsrahanLibrary result exit changed");
								}
								return new AsrahanLibraryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) == null)
							{
								return true;
							}
							p.ExitOption = array[1];
							await inventory.SendBagsAsync(c, characters.Find(owner.Account, owner.Character), ct);
							await AdvanceAsync(id, ct);
						}
						return true;
					}
					flag = opcode == 43 && array.Length == 24;
					if (flag)
					{
						AsrahanLibraryRun.RunState state2 = asrahanLibraryRun2.State;
						bool flag3 = ((state2 == AsrahanLibraryRun.RunState.Fighting || state2 == AsrahanLibraryRun.RunState.Succeeded) ? true : false);
						flag = flag3;
					}
					if (flag)
					{
						await PickLoot(c, asrahanLibraryRun2, state, array, ct);
						return true;
					}
					if (asrahanLibraryRun2.State != AsrahanLibraryRun.RunState.Fighting || asrahanLibraryRun2.Members.Single((AsrahanLibraryRun.Member m) => m.Character == owner.Character).Dead || asrahanLibrary.Members.Count != asrahanLibraryRun2.Members.Count((AsrahanLibraryRun.Member m) => !m.Expired) || asrahanLibrary.Members.Any((AsrahanLibraryBattle.Participant m) => !m.State.Loaded || m.Connection.QuestAdventure != m.State))
					{
						return true;
					}
					if (opcode != 39)
					{
						goto IL_11dc;
					}
					int num2 = array.Length;
					if (num2 < 88 || num2 > 512 || array.Length % 8 != 0)
					{
						goto IL_11dc;
					}
					await MonsterDied(c, asrahanLibraryRun2, state, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
					end_IL_0480:;
				}
				catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "ASRAHAN_LIBRARY", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
				}
				return true;
			}
		}
		return false;
	}

	private void SaveReturn(AsrahanLibraryRun run, long character)
	{
		AsrahanLibraryRun.Member member = run.Members.Single((AsrahanLibraryRun.Member m) => m.Character == character);
		AsrahanLibraryRun.ReturnTown returnTown = run.Entry.Returns.Single((AsrahanLibraryRun.ReturnTown t) => t.Character == character);
		CharacterRecord characterRecord = characters.Find(member.Account, character) ?? throw new InvalidDataException("Missing AsrahanLibrary return owner");
		if (!characters.SaveLocation(member.Account, character, new CharacterLocation(returnTown.Town, returnTown.Area, returnTown.X, returnTown.Y, characterRecord.TownState)))
		{
			throw new InvalidDataException("AsrahanLibrary return location conflict");
		}
	}

	private async Task MonsterDied(GameConnectionState c, AsrahanLibraryRun run, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			return;
		}
		AsrahanLibraryBattle battle = state.AsrahanLibrary;
		int room = state.Room;
		int layer = state.Layer;
		byte[] record = records[slot];
		SpecialDungeonOwner owner = Owner(c);
		if (run.Encounter.ActorAlive(room, layer, slot))
		{
			AsrahanLibraryRun.GroundDrop[] drops = RollLoot(run, battle, room, layer, slot, record);
			uint monster = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
			string key = $"kill:{room}:{layer}:{slot}";
			long[] present = (from participant in battle.Members
				where participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && participant.State.Room == room && participant.State.Layer == layer && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)
				select participant.Character).ToArray();
			if ((object)runs.Execute(owner, battle.RunId, key, Encoding.UTF8.GetBytes($"{key}:{monster}"), Clock.GetUtcNow(), delegate(AsrahanLibraryRun next)
			{
				if (!next.Kill(owner.Character, c.ConnectionId, battle.Attempt, room, layer, slot, monster, present, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("AsrahanLibrary monster ownership changed");
				}
				if (!battle.Profile.DisableDrop)
				{
					next.AddGroundDrops(room, layer, slot, drops);
				}
				List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
				if (next.State == AsrahanLibraryRun.RunState.Succeeded)
				{
					if (!next.Settle())
					{
						throw new InvalidDataException("AsrahanLibrary settlement changed");
					}
					foreach (AsrahanLibraryRun.Member m in next.Members.Where((AsrahanLibraryRun.Member member) => next.Eligible(member.Character)))
					{
						AsrahanLibraryRun.Reward reward = next.PreparedRewards.Single((AsrahanLibraryRun.Reward r) => r.Character == m.Character);
						list.Add(new SpecialDungeonEconomy(new SpecialDungeonOwner(m.Account, m.Character), checked((uint)storage.Gold(m.Account, m.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
						{
							AsrahanLibraryProgress = new AsrahanLibraryProgressChange(reward.Before with
							{
								Revision = reward.Before.Revision + 1
							}, reward.Records, reward.Primeval, catalog.MaximumStoredRecords, catalog.MaximumStoredPrimeval)
						});
					}
				}
				return new AsrahanLibraryRunStore.Transition(new byte[1] { 1 }, list)
				{
					Quests = adventure.AsrahanLibraryQuestPlan(battle, next, record, battle.RunId + ":" + key)
				};
			}) == null)
			{
				return;
			}
			run = OwnedRun(c, battle.RunId);
			pendingLoot.Remove((battle.RunId, room, layer, slot));
			foreach (AsrahanLibraryBattle.Participant member in battle.Members)
			{
				pendingQuests.Add((battle.RunId, member.Connection.ConnectionId));
			}
		}
		Cn115QuestAdventure.RefreshAsrahanLibrary(battle, run);
		foreach (AsrahanLibraryBattle.Participant p in battle.Members.Where((AsrahanLibraryBattle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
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

	private async Task Move(GameConnectionState c, AsrahanLibraryRun run, QuestAdventureState state, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		AsrahanLibraryBattle battle = state.AsrahanLibrary;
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
		if ((object)runs.Execute(owner, battle.RunId, key, body, Clock.GetUtcNow(), delegate(AsrahanLibraryRun next)
		{
			if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, x, y, layer))
			{
				throw new InvalidDataException("AsrahanLibrary door unavailable");
			}
			return new AsrahanLibraryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
		foreach (AsrahanLibraryBattle.Participant member in battle.Members)
		{
			member.State.Room = run.Encounter.Room;
			member.State.Layer = run.Encounter.Layer;
			member.State.EntryDirection = entryDirection;
			member.State.AsrahanLibraryPlacement = MoveMapCn115.Placement(body);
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
			throw new InvalidOperationException("AsrahanLibrary already attached");
		}
		adventure = engine;
		engine.AsrahanLibrary = this;
		engine.Fatigue = fatigue;
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private AsrahanLibraryRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		AsrahanLibraryRun asrahanLibraryRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (asrahanLibraryRun == null || !asrahanLibraryRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId))
		{
			throw new InvalidDataException("AsrahanLibrary connection does not own run");
		}
		return asrahanLibraryRun;
	}

	private Cn115PartyDirectory.Member[] Online(AsrahanLibraryRun run)
	{
		return (from m in run.Members
			where connections.TryGetValue(m.Character, out GameConnectionState value) && Live(value, m) && run.Owns(m.Account, m.Character, value.ConnectionId)
			select new Cn115PartyDirectory.Member(m.Account, m.Character, m.Seat, connections[m.Character])).ToArray();
	}

	private static bool Live(GameConnectionState c, AsrahanLibraryRun.Member m)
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
		if ((object)snapshot != null && (snapshot.Options.Mode != 0 || snapshot.Leader != owner.Character || snapshot.Closing))
		{
			throw new InvalidDataException("AsrahanLibrary requires the ordinary party leader");
		}
		Cn115PartyDirectory.Member[] array = snapshot?.Members ?? new Cn115PartyDirectory.Member[1]
		{
			new Cn115PartyDirectory.Member(owner.Account, owner.Character, 0, c)
		};
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		AsrahanLibraryRun asrahanLibraryRun;
		if ((object)savedSpecialDungeon == null)
		{
			if (snapshot?.RunId != null)
			{
				throw new InvalidDataException("Party belongs to another run");
			}
			AsrahanLibraryRun.ReturnTown[] returns = array.Select(delegate(Cn115PartyDirectory.Member m)
			{
				CharacterRecord characterRecord = characters.Find(m.Account, m.Character) ?? throw new InvalidDataException("Missing admission member");
				GameConnectionState gameConnectionState = m.Connection ?? throw new InvalidDataException("Offline admission member");
				return new AsrahanLibraryRun.ReturnTown(m.Character, gameConnectionState.QuestTownId ?? characterRecord.TownId, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownArea : characterRecord.AreaId, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownX : characterRecord.X, gameConnectionState.QuestTownId.HasValue ? gameConnectionState.QuestTownY : characterRecord.Y);
			}).ToArray();
			int num = 0;
			uint seed = (uint)Random.Shared.NextInt64();
			AsrahanLibraryRun.Reward[] prepared = array.Select((Cn115PartyDirectory.Member m) => prepareRewards(new SpecialDungeonOwner(m.Account, m.Character), difficulty, seed)).ToArray();
			asrahanLibraryRun = new AsrahanLibraryRun(catalog, num, difficulty, template(num, difficulty), seed, owner.Character, array.Select((Cn115PartyDirectory.Member m) => new AsrahanLibraryRun.Member(m.Account, m.Character, m.Connection?.ConnectionId ?? 0, m.Seat)).ToArray(), disconnectSeconds, prepared)
			{
				Entry = new AsrahanLibraryRun.EntryContext(c.Cn115ServerNo, c.Cn115ChannelNo, ((object)snapshot == null) ? null : new LegionRun.RecruitmentState(snapshot.Server, snapshot.Channel, snapshot.Options), returns)
			};
			admission.Quote(c, asrahanLibraryRun, array, now);
			string key = $"create:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if ((object)runs.Create(owner, asrahanLibraryRun, key, frame.ToArray(), new byte[1] { 1 }, now) == null)
			{
				throw new InvalidDataException("AsrahanLibrary creation conflict");
			}
		}
		else
		{
			if (savedSpecialDungeon.Content != "asrahan-library")
			{
				throw new InvalidDataException("Another paid run owns this character");
			}
			asrahanLibraryRun = OwnedRun(c, savedSpecialDungeon.RunId);
			if (asrahanLibraryRun.Difficulty != difficulty || asrahanLibraryRun.State != AsrahanLibraryRun.RunState.Ready)
			{
				throw new InvalidDataException("AsrahanLibrary selection changed");
			}
		}
		string text = asrahanLibraryRun.Id.ToString("N");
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
		SpecialDungeonEconomy[] payment = admission.Quote(c, asrahanLibraryRun, array, now);
		if ((object)runs.Execute(owner, text, "admission", "admission"u8.ToArray(), now, delegate(AsrahanLibraryRun next)
		{
			if (!next.Start(owner.Character, now))
			{
				throw new InvalidDataException("AsrahanLibrary start changed");
			}
			return new AsrahanLibraryRunStore.Transition(new byte[1] { 1 }, payment);
		}) == null)
		{
			throw new InvalidDataException("AsrahanLibrary admission conflict");
		}
		StartTimer();
		await AdvanceAsync(text, ct);
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		bool flag = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? true : false);
		int num2 = (flag ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), "CN115 AsrahanLibrary", ct);
	}

	public SpecialDungeonCheckpoint PreparePotion(GameConnectionState c)
	{
		QuestAdventureState questAdventureState = c.QuestAdventure ?? throw new InvalidDataException("Missing AsrahanLibrary scene");
		AsrahanLibraryRun run = OwnedScene(c, questAdventureState);
		SpecialDungeonOwner owner = Owner(c);
		return runs.PrepareBattleUse(owner, questAdventureState.AsrahanLibrary.RunId, Clock.GetUtcNow(), (AsrahanLibraryRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Attempt == run.Attempt && !next.Members.Single((AsrahanLibraryRun.Member m) => m.Character == owner.Character).Dead);
	}

	private AsrahanLibraryRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		AsrahanLibraryBattle asrahanLibraryBattle = state.AsrahanLibrary ?? throw new InvalidDataException("Missing AsrahanLibrary scene");
		AsrahanLibraryRun asrahanLibraryRun = OwnedRun(c, asrahanLibraryBattle.RunId);
		if (asrahanLibraryRun.State != AsrahanLibraryRun.RunState.Fighting || !state.Loaded || state.Clear || state.Settled || c.QuestAdventure != state || asrahanLibraryRun.Attempt != asrahanLibraryBattle.Attempt || state.Room != asrahanLibraryRun.Encounter.Room || state.Layer != asrahanLibraryRun.Encounter.Layer || !asrahanLibraryBattle.Members.Any((AsrahanLibraryBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("AsrahanLibrary life belongs to another scene");
		}
		return asrahanLibraryRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		AsrahanLibraryRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("AsrahanLibrary death is not owned");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.AsrahanLibrary.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), delegate(AsrahanLibraryRun next)
		{
			if (!next.Die(owner.Character, c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y))
			{
				throw new InvalidDataException("AsrahanLibrary death generation changed");
			}
			return new AsrahanLibraryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("AsrahanLibrary death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		AsrahanLibraryRun run = OwnedScene(c, state);
		SpecialDungeonOwner owner = Owner(c);
		if (death.Character != owner.Character || !death.Dead)
		{
			throw new InvalidDataException("AsrahanLibrary revive is not owned");
		}
		return runs.PrepareBattleUse(owner, state.AsrahanLibrary.RunId, Clock.GetUtcNow(), (AsrahanLibraryRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, c.ConnectionId, run.Attempt, death.Generation));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		AsrahanLibraryRun run = OwnedScene(c, state);
		foreach (AsrahanLibraryBattle.Participant item in state.AsrahanLibrary.Members.Where((AsrahanLibraryBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await PublishLife(run, item, force: false, ct);
		}
	}

	private async Task PublishLife(AsrahanLibraryRun run, AsrahanLibraryBattle.Participant recipient, bool force, CancellationToken ct)
	{
		if (!recipient.State.Loaded || !run.Owns(recipient.Account, recipient.Character, recipient.Connection.ConnectionId))
		{
			return;
		}
		foreach (AsrahanLibraryRun.Member item in run.Members.Where((AsrahanLibraryRun.Member m) => !m.Expired && m.LifeGeneration > 0))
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
					log.Write(ProtocolLogLevel.Warn, "ASRAHAN_LIBRARY", "Committed life retained: " + ex.Message, recipient.Connection.ConnectionId);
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
			throw new InvalidOperationException("AsrahanLibrary composition incomplete");
		}
		AsrahanLibraryRun[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (AsrahanLibraryRun run in array)
		{
			AsrahanLibraryRun.EntryContext? obj = run.Entry ?? throw new InvalidDataException("Missing AsrahanLibrary entry context");
			AsrahanLibraryRun.Member member = run.Members[0];
			string text = run.Id.ToString("N");
			active[text] = new SpecialDungeonOwner(member.Account, member.Character);
			LegionRun.RecruitmentState party = obj.Party;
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
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || c.QuestAdventure != null)
		{
			return;
		}
		SavedSpecialDungeon saved = counters.Find(account, actor);
		if (saved?.Content != "asrahan-library")
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(account, actor);
		AsrahanLibraryRun run = runs.Find(specialDungeonOwner, saved.RunId, now);
		if (run.Closed)
		{
			return;
		}
		AsrahanLibraryRun.EntryContext entry = run.Entry;
		if ((object)entry == null || entry.Server != c.Cn115ServerNo || entry.Channel != c.Cn115ChannelNo)
		{
			return;
		}
		AsrahanLibraryRun.Member member = run.Members.Single((AsrahanLibraryRun.Member m) => m.Character == actor);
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
			if ((object)runs.Execute(specialDungeonOwner, saved.RunId, text, Encoding.UTF8.GetBytes(text), now, delegate(AsrahanLibraryRun next)
			{
				if (!next.Reconnect(account, actor, c.ConnectionId, now))
				{
					throw new InvalidDataException("AsrahanLibrary reconnect expired");
				}
				return new AsrahanLibraryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
		AsrahanLibraryRun run = runs.Find(owner, id, now);
		if (run == null)
		{
			active.Remove(id);
			return;
		}
		if (!run.Closed)
		{
			AsrahanLibraryRun preview = AsrahanLibraryRun.Restore(catalog, template(run.Maze, run.Difficulty), run.Capture(), now, disconnect: false);
			foreach (AsrahanLibraryRun.Member item in preview.Members.Where((AsrahanLibraryRun.Member m) => !m.Expired && !m.DisconnectedAt.HasValue && !preview.Exited.Contains(m.Character)))
			{
				if (!connections.TryGetValue(item.Character, out GameConnectionState value) || value.ConnectionId != item.Connection || !Live(value, item))
				{
					preview.Disconnect(item.Character, item.Connection, now);
				}
			}
			preview.Advance(now);
			if (preview.State == AsrahanLibraryRun.RunState.Suspended)
			{
				preview.Resume(preview.Leader);
			}
			if (!((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(run.Capture()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(preview.Capture())))
			{
				string text = $"advance:{counters.Find(owner.Account, owner.Character, id).Revision}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, delegate(AsrahanLibraryRun next)
				{
					foreach (AsrahanLibraryRun.Member item2 in next.Members.Where((AsrahanLibraryRun.Member m) => !m.Expired && !m.DisconnectedAt.HasValue && !next.Exited.Contains(m.Character)))
					{
						if (!connections.TryGetValue(item2.Character, out GameConnectionState value3) || value3.ConnectionId != item2.Connection || !Live(value3, item2))
						{
							next.Disconnect(item2.Character, item2.Connection, now);
						}
					}
					next.Advance(now);
					if (next.State == AsrahanLibraryRun.RunState.Suspended)
					{
						next.Resume(next.Leader);
					}
					return new AsrahanLibraryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return;
				}
				run = runs.Find(owner, id, now);
			}
		}
		battles.TryGetValue(id, out AsrahanLibraryBattle battle);
		if (battle != null)
		{
			foreach (AsrahanLibraryBattle.Participant p in battle.Members.Where((AsrahanLibraryBattle.Participant participant) => run.Exited.Contains(participant.Character)))
			{
				try
				{
					await adventure.ReturnAsrahanLibraryAsync(p, run.Entry.Returns.Single((AsrahanLibraryRun.ReturnTown t) => t.Character == p.Character), ct);
				}
				catch (IOException e)
				{
					Warn(e, p.Connection);
				}
			}
		}
		if (run.State == AsrahanLibraryRun.RunState.Suspended && battle != null)
		{
			foreach (AsrahanLibraryBattle.Participant member2 in battle.Members)
			{
				member2.State.Loaded = false;
			}
		}
		AsrahanLibraryRun.RunState state = run.State;
		if ((state == AsrahanLibraryRun.RunState.Fighting || state == AsrahanLibraryRun.RunState.Succeeded) ? true : false)
		{
			Cn115PartyDirectory.Member[] online = Online(run);
			if (online.Length != 0)
			{
				if (run.ActorAttempt != run.Attempt)
				{
					int first = Math.Max(run.ActorNext, Math.Max(checked((int)run.Members.Max((AsrahanLibraryRun.Member m) => m.Character) + 1), online.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster)));
					string text2 = $"actors:{run.Attempt}";
					if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, delegate(AsrahanLibraryRun next)
					{
						if (!next.ReserveActors(first))
						{
							throw new InvalidDataException("AsrahanLibrary actor reservation failed");
						}
						return new AsrahanLibraryRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						return;
					}
					run = runs.Find(owner, id, now);
				}
				if (battle == null || battle.Attempt != run.Attempt)
				{
					Dictionary<string, AsrahanLibraryBattle> dictionary = battles;
					string key = id;
					AsrahanLibraryBattle value2;
					battle = (value2 = adventure.PrepareAsrahanLibrary(online, run, this));
					dictionary[key] = value2;
				}
				battle.Roster.RemoveAll((AsrahanLibraryBattle.Participant participant) => !run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId) && (!run.Exited.Contains(participant.Character) || participant.Connection.QuestAdventure != participant.State || participant.Connection.Disconnected.IsCancellationRequested));
				Cn115PartyDirectory.Member[] array = online;
				foreach (Cn115PartyDirectory.Member member in array)
				{
					Cn115QuestAdventure.RebindAsrahanLibrary(battle, member, run);
				}
				Cn115QuestAdventure.RefreshAsrahanLibrary(battle, run);
				foreach (AsrahanLibraryBattle.Participant p2 in battle.Members.Where((AsrahanLibraryBattle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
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
							await adventure.EnterAsrahanLibraryAsync(p2, run.PreparedRewards.Single((AsrahanLibraryRun.Reward r) => r.Character == p2.Character), ct);
						}
						else if (!p2.RoomSent)
						{
							await adventure.SendAsrahanLibraryRoomAsync(p2, full: true, ct);
						}
					}
					catch (IOException e2)
					{
						Warn(e2, p2.Connection);
					}
				}
				if (battle.Members.Count == online.Length && online.Length == run.Members.Count((AsrahanLibraryRun.Member m) => !m.Expired && !run.Exited.Contains(m.Character)) && battle.Members.All((AsrahanLibraryBattle.Participant participant) => participant.EntrySent && participant.RoomSent && participant.LoadingRequested))
				{
					foreach (AsrahanLibraryBattle.Participant p3 in battle.Members.Where((AsrahanLibraryBattle.Participant participant) => !participant.State.Loaded))
					{
						try
						{
							await adventure.LoadAsrahanLibraryAsync(p3, ct);
							await ReplayRoom(run, p3, ct);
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
		if (run.State == AsrahanLibraryRun.RunState.Succeeded && run.Settled)
		{
			run = runs.Find(owner, id, now);
			if (battle != null)
			{
				foreach (AsrahanLibraryBattle.Participant p3 in battle.Members.Where((AsrahanLibraryBattle.Participant participant) => participant.State.Loaded && !participant.ClearSent && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
				{
					try
					{
						await adventure.ClearAsrahanLibraryAsync(p3, ct);
						p3.ClearSent = true;
					}
					catch (IOException e4)
					{
						Warn(e4, p3.Connection);
					}
				}
			}
		}
		if (battle != null)
		{
			await PublishQuests(run, ct);
			foreach (AsrahanLibraryBattle.Participant item3 in battle.Members.Where((AsrahanLibraryBattle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				await Gauge.ReconcileAsync(item3.Connection, ct);
			}
			foreach (AsrahanLibraryBattle.Participant item4 in battle.Members.Where((AsrahanLibraryBattle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				await PublishLife(run, item4, force: false, ct);
			}
			foreach (AsrahanLibraryBattle.Participant p4 in battle.Members.Where((AsrahanLibraryBattle.Participant participant) => run.Closed || run.Exited.Contains(participant.Character)))
			{
				try
				{
					await adventure.ReturnAsrahanLibraryAsync(p4, run.Entry.Returns.Single((AsrahanLibraryRun.ReturnTown t) => t.Character == p4.Character), ct);
				}
				catch (IOException e5)
				{
					Warn(e5, p4.Connection);
				}
			}
		}
		if (run.Closed && (battle == null || battle.Members.All((AsrahanLibraryBattle.Participant participant) => participant.Connection.QuestAdventure != participant.State || participant.Connection.Disconnected.IsCancellationRequested)))
		{
			parties.ReleaseRun(id, disband: false);
			active.Remove(id);
			battles.Remove(id);
			admissionViews.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
			(string, int, int, int)[] array2 = pendingLoot.Keys.Where<(string, int, int, int)>(((string Run, int Room, int Layer, int Slot) k) => k.Run == id).ToArray();
			foreach ((string, int, int, int) key2 in array2)
			{
				pendingLoot.Remove(key2);
			}
			(string, long, long, long)[] array3 = lifeViews.Keys.Where<(string, long, long, long)>(((string Run, long Attempt, long Connection, long Character) k) => k.Run == id).ToArray();
			foreach ((string, long, long, long) key3 in array3)
			{
				lifeViews.Remove(key3);
			}
			pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		}
	}

	private void Warn(Exception e, GameConnectionState c)
	{
		log.Write(ProtocolLogLevel.Warn, "ASRAHAN_LIBRARY", "Committed projection retained: " + e.Message, c.ConnectionId);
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
					foreach (string id in array)
					{
						try
						{
							await AdvanceAsync(id, stopping.Token);
						}
						catch (Exception ex) when (!(ex is OperationCanceledException))
						{
							log.Write(ProtocolLogLevel.Warn, "ASRAHAN_LIBRARY", "Timer retained " + id + ": " + ex.Message, 0L);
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

	private AsrahanLibraryRun.GroundDrop[] RollLoot(AsrahanLibraryRun run, AsrahanLibraryBattle battle, int room, int layer, int slot, byte[] record)
	{
		if (BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)) != catalog.ClearActor)
		{
			return Array.Empty<AsrahanLibraryRun.GroundDrop>();
		}
		(string, int, int, int) key = (battle.RunId, room, layer, slot);
		if (pendingLoot.TryGetValue(key, out AsrahanLibraryRun.GroundDrop[] value))
		{
			return value;
		}
		uint num = Math.Max(1u, Math.Max(checked(run.GroundDrops.Select((AsrahanLibraryRun.GroundDrop d) => d.Key).DefaultIfEmpty(0u).Max() + 1), battle.Members.Max((AsrahanLibraryBattle.Participant m) => m.Connection.NextOrdinaryDrop)));
		List<AsrahanLibraryRun.GroundDrop> list = new List<AsrahanLibraryRun.GroundDrop>();
		foreach (AsrahanLibraryBattle.Participant p in battle.Members.Where((AsrahanLibraryBattle.Participant participant) => participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			foreach (byte[] item in run.PreparedRewards.Single((AsrahanLibraryRun.Reward r) => r.Character == p.Character).Items.Select((Cn115ContentRewards.Draw d) => d.Item.State.ToArray()))
			{
				if (num == uint.MaxValue)
				{
					throw new InvalidDataException("AsrahanLibrary ground object keys exhausted");
				}
				list.Add(new AsrahanLibraryRun.GroundDrop(p.Character, num++, room, layer, slot, item));
			}
		}
		foreach (AsrahanLibraryBattle.Participant member in battle.Members)
		{
			member.Connection.NextOrdinaryDrop = Math.Max(member.Connection.NextOrdinaryDrop, num);
		}
		return pendingLoot[key] = list.ToArray();
	}

	private Task SendLootDeath(AsrahanLibraryRun run, AsrahanLibraryBattle.Participant p, ushort actor, CancellationToken ct)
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

	private async Task ReplayRoom(AsrahanLibraryRun run, AsrahanLibraryBattle.Participant p, CancellationToken ct)
	{
		foreach (ushort item in p.State.Dead)
		{
			await SendLootDeath(run, p, item, ct);
		}
		await PublishLife(run, p, force: true, ct);
		pendingQuests.Add((run.Id.ToString("N"), p.Connection.ConnectionId));
	}

	private async Task PickLoot(GameConnectionState c, AsrahanLibraryRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		uint? key = DungeonDropCn115.PickupKey(body);
		AsrahanLibraryRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((AsrahanLibraryRun.GroundDrop d) => d.Key == key && d.Character == owner.Character && d.Room == state.Room && d.Layer == state.Layer);
		if ((object)groundDrop == null)
		{
			await Send(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord player = characters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing AsrahanLibrary loot owner");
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
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, state.AsrahanLibrary.RunId, c.ConnectionId, state.AsrahanLibrary.Attempt, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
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

	private async Task PublishQuests(AsrahanLibraryRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		if (adventure == null || !battles.TryGetValue(id, out AsrahanLibraryBattle battle))
		{
			return;
		}
		pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id && !battle.Members.Any(delegate(AsrahanLibraryBattle.Participant m)
		{
			GameConnectionState connection = m.Connection;
			return connection != null && connection.ConnectionId == k.Connection && run.Owns(m.Account, m.Character, connection.ConnectionId);
		}));
		foreach (AsrahanLibraryBattle.Participant member in battle.Members)
		{
			GameConnectionState c = member.Connection;
			if (c != null && pendingQuests.Contains((id, c.ConnectionId)) && run.Owns(member.Account, member.Character, c.ConnectionId))
			{
				try
				{
					await adventure.PublishAsrahanLibraryQuests(c, ct);
					pendingQuests.Remove((id, c.ConnectionId));
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "ASRAHAN_LIBRARY", "Quest projection retained: " + ex.Message, c.ConnectionId);
				}
			}
		}
	}
}
