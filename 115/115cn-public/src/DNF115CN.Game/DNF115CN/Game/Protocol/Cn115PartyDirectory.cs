using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115PartyDirectory
{

	public sealed record Member(long Account, long Character, byte Seat, GameConnectionState? Connection)
	{
		internal TownBotLoadout? TownBot { get; init; }

		public LogicalSession.IdentityStamp? Identity { get; set; } = Connection?.Session.ReadIdentity();

		internal bool Current
		{
			get
			{
				if (Connection != null && !Connection.StreamBroken && !Connection.Disconnected.IsCancellationRequested)
				{
					LogicalSession.IdentityStamp? identity = Identity;
					if (identity.HasValue)
					{
						LogicalSession.IdentityStamp valueOrDefault = identity.GetValueOrDefault();
						if (valueOrDefault.Account == Account && valueOrDefault.Character == Character)
						{
							return Connection.Session.Owns(valueOrDefault);
						}
					}
				}
				return false;
			}
		}
	}

	public sealed record SavedMember(long Account, long Character, byte Seat);

	public sealed record Snapshot(ushort Id, byte Server, byte Channel, long Leader, PartyCn115.CreateRequest Options, Member[] Members, string? RunId)
	{
		internal long SettingsRevision { get; init; }

		public SavedMember? RunOwner { get; set; }

		public bool Closing { get; set; }
	}

	private sealed class Party(ushort id, byte server, byte channel, long leader, PartyCn115.CreateRequest options)
	{
		public ushort Id = id;

		public byte Server = server;

		public byte Channel = channel;

		public long Leader = leader;

		public PartyCn115.CreateRequest Options = Copy(options);

		public long SettingsRevision;

		public List<Member> Members = new List<Member>();

		public HashSet<(long Account, long Character)> Invitations = new HashSet<(long, long)>();

		public string? RunId;

		public SavedMember? RunOwner;

		public bool Closing;

		public Snapshot Capture()
		{
			return new Snapshot(Id, Server, Channel, Leader, Copy(Options), Members.OrderBy((Member m) => m.Seat).ToArray(), RunId)
			{
				SettingsRevision = SettingsRevision,
				RunOwner = RunOwner,
				Closing = Closing
			};
		}
	}

	private readonly Lock gate = new Lock();

	private readonly Dictionary<ushort, Party> parties = new Dictionary<ushort, Party>();

	private readonly Dictionary<(long Connection, long Character, ushort Sequence), (byte[] Identity, ushort Party)> receipts = new Dictionary<(long, long, ushort), (byte[], ushort)>();

	private ushort nextId = 1;

	private static bool HasActiveTuner(Party party)
	{
		return party.Members.Any((Member m) => m.Connection?.QuestAdventure?.TunerBattle != null);
	}

	public bool TryStartTuner(GameConnectionState leader, Snapshot? expected, IReadOnlyList<Member> roster, (uint Town, uint Area) entrance, Func<long, long, (uint Town, uint Area)?> storedLocation, Func<bool> start)
	{
		string failureReason;
		string notice;
		return TryStartTuner(leader, expected, roster, entrance, storedLocation, start, out failureReason, out notice);
	}

	internal bool TryStartTuner(GameConnectionState leader, Snapshot? expected, IReadOnlyList<Member> roster, (uint Town, uint Area) entrance, Func<long, long, (uint Town, uint Area)?> storedLocation, Func<bool> start, out string? failureReason, out string? notice)
	{
		failureReason = null;
		notice = null;
		using (gate.EnterScope())
		{
			Cn110PartyDungeonSettlement.CheckAdmission(leader, roster);
			foreach (Member item in roster)
			{
				GameConnectionState connection = item.Connection;
				if (connection.QuestAdventure != null)
				{
					failureReason = $"member character={item.Character} already has active QuestAdventure run={connection.QuestAdventure.RunId}";
					notice = "队伍中有成员仍在副本内，无法进入。";
					return false;
				}
				if (connection.PendingReturnTownCharacterId.HasValue)
				{
					failureReason = $"member character={item.Character} pending return town={connection.PendingReturnTownCharacterId}";
					notice = "队伍中有成员正在返回城镇，请稍后再试。";
					return false;
				}
				if (connection.SceneEntrySent && !connection.TutorialReturnSent)
				{
					failureReason = $"member character={item.Character} still in tutorial scene";
					notice = "队伍中有成员尚未退出新手场景，无法进入。";
					return false;
				}
				if (connection.Session.State == SessionState.CharacterSelected)
				{
					byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
					{
						uint? questTownId = connection.QuestTownId;
						(uint, uint)? tuple;
						if (questTownId.HasValue)
						{
							uint valueOrDefault = questTownId.GetValueOrDefault();
							tuple = (valueOrDefault, connection.QuestTownArea);
						}
						else
						{
							tuple = storedLocation(item.Account, item.Character);
						}
						(uint, uint)? tuple2 = tuple;
						(uint, uint)? tuple3 = tuple2;
						(uint, uint) tuple4 = entrance;
						bool hasValue = tuple3.HasValue;
						if (hasValue)
						{
							if (!hasValue)
							{
								continue;
							}
							(uint, uint) valueOrDefault2 = tuple3.GetValueOrDefault();
							if (valueOrDefault2.Item1 == tuple4.Item1 && valueOrDefault2.Item2 == tuple4.Item2)
							{
								continue;
							}
						}
						failureReason = $"member character={item.Character} location={tuple2} != entrance={entrance}";
						notice = "队伍成员不在同一区域或城门，无法进入。";
						return false;
					}
				}
				failureReason = $"member character={item.Character} session not ready state={connection.Session.State}";
				notice = "队伍中有成员连接状态未就绪，无法进入。";
				return false;
			}
			if (expected == null)
			{
				if (roster.Count != 1)
				{
					failureReason = $"solo entry expected roster=1 actual={roster.Count}";
					notice = "当前队伍状态异常，请重新确认后再试。";
					return false;
				}
				if (ContainsNonCompanionPartyLocked(roster[0].Account, roster[0].Character))
				{
					failureReason = $"solo entry character={roster[0].Character} is currently inside a party";
					notice = "当前仍在队伍中，无法按单人模式进入。";
					return false;
				}
				if (!start())
				{
					failureReason = "commit callback returned false (solo)";
					return false;
				}
				return true;
			}
			if (!parties.TryGetValue(expected.Id, out Party value))
			{
				failureReason = $"party id={expected.Id} no longer exists";
				notice = "队伍状态已变化，请重新尝试进入。";
				return false;
			}
			if (value.Closing)
			{
				failureReason = $"party id={expected.Id} is closing";
				notice = "队伍正在解散中，无法进入。";
				return false;
			}
			if (value.RunId != null)
			{
				failureReason = $"party id={expected.Id} already bound to run={value.RunId}";
				notice = "当前队伍仍绑定未结束的副本，无法进入。";
				return false;
			}
			if (value.Options.Mode != 0)
			{
				failureReason = $"party id={expected.Id} mode={value.Options.Mode} != 0";
				notice = "当前队伍模式不支持进入该深渊副本。";
				return false;
			}
			if (value.Server != leader.Cn115ServerNo || value.Channel != leader.Cn115ChannelNo)
			{
				failureReason = $"party id={expected.Id} channel mismatch party=({value.Server},{value.Channel}) leader=({leader.Cn115ServerNo},{leader.Cn115ChannelNo})";
				notice = "队伍频道状态不一致，无法进入。";
				return false;
			}
			if (value.Leader != leader.Session.SelectedCharacterId || value.Leader != expected.Leader)
			{
				failureReason = $"party id={expected.Id} leader mismatch party={value.Leader} expected={expected.Leader} caller={leader.Session.SelectedCharacterId}";
				notice = "只有当前队长可以开启副本。";
				return false;
			}
			if (!value.Capture().Members.SequenceEqual(roster))
			{
				failureReason = $"party id={expected.Id} roster changed before commit";
				notice = "队伍成员已发生变化，请重新尝试进入。";
				return false;
			}
			if (!start())
			{
				failureReason = $"commit callback returned false (party={expected.Id})";
				return false;
			}
			value.Invitations.Clear();
			return true;
		}
	}

	public bool Contains(long account, long character)
	{
		using (gate.EnterScope())
		{
			return parties.Values.Any((Party p) => p.Members.Any((Member m) => m.Account == account || m.Character == character));
		}
	}

	internal bool ContainsNonCompanionParty(long account, long character)
	{
		using (gate.EnterScope())
		{
			return ContainsNonCompanionPartyLocked(account, character);
		}
	}

	private bool ContainsNonCompanionPartyLocked(long account, long character)
	{
		return parties.Values.Any((Party p) => p.Members.Any((Member m) => m.Account == account || m.Character == character) && !IsCompanionOnlyParty(p.Capture()));
	}

	public Snapshot? FindRun(string runId)
	{
		using (gate.EnterScope())
		{
			return parties.Values.SingleOrDefault((Party p) => p.RunId == runId)?.Capture();
		}
	}

	public Snapshot[] PaidRuns()
	{
		using (gate.EnterScope())
		{
			return (from p in parties.Values
				where p.RunId != null
				select p.Capture()).ToArray();
		}
	}

	internal static bool SupportsRecruitment(byte mode)
	{
		if (mode is not (0 or 5 or 7 or 12 or 21 or 32) && mode != BorderlineCn115.PartyMode && !Conquest115Cn115.IsConquest115PartyMode(mode))
		{
			return LegionPartyCn115.Find(mode) != null;
		}
		return true;
	}

	public Snapshot[] Recruiting(byte server, byte channel)
	{
		using (gate.EnterScope())
		{
			return (from p in parties.Values
				where !p.Closing && p.RunId == null && p.Server == server && p.Channel == channel && p.Members.Count > 0 && SupportsRecruitment(p.Options.Mode)
				select p.Capture() into snap
				where !IsCompanionOnlyParty(snap)
				select snap).ToArray();
		}
	}

	public Snapshot RestoreDormantRun(string runId, SavedMember owner, byte server, byte channel, long leader, PartyCn115.CreateRequest options, IReadOnlyList<SavedMember> activeRoster)
	{
		using (gate.EnterScope())
		{
			bool flag = string.IsNullOrWhiteSpace(runId) || owner.Account < 0 || owner.Character <= 0 || activeRoster.Count > 4;
			if (!flag)
			{
				byte capacity = options.Capacity;
				flag = ((capacity < 1 || capacity > 4) ? true : false);
			}
			if (flag || options.SlotFilters.Length != 8 || activeRoster.Any((SavedMember m) => m.Account < 0 || m.Character <= 0 || m.Seat >= options.Capacity) || activeRoster.Select((SavedMember m) => m.Account).Distinct().Count() != activeRoster.Count || activeRoster.Select((SavedMember m) => m.Character).Distinct().Count() != activeRoster.Count || activeRoster.Select((SavedMember m) => m.Seat).Distinct().Count() != activeRoster.Count || (activeRoster.Count > 0 && activeRoster.All((SavedMember m) => m.Character != leader)))
			{
				throw new InvalidDataException("Invalid dormant legion roster");
			}
			if (parties.Values.Any((Party p) => p.RunId == runId || p.Members.Any((Member m) => activeRoster.Any((SavedMember r) => r.Account == m.Account || r.Character == m.Character))))
			{
				throw new InvalidDataException("Dormant legion conflicts with existing recruitment");
			}
			Party party = new Party(Allocate(), server, channel, leader, options)
			{
				RunId = runId,
				RunOwner = owner
			};
			party.Members.AddRange(activeRoster.Select((SavedMember m) => new Member(m.Account, m.Character, m.Seat, null)));
			parties.Add(party.Id, party);
			return party.Capture();
		}
	}

	public Snapshot RestoreRun(GameConnectionState connection, string runId, byte server, byte channel, long leader, PartyCn115.CreateRequest options, IReadOnlyList<SavedMember> roster)
	{
		using (gate.EnterScope())
		{
			RequireIdentity(connection, out var account, out var character);
			bool flag = string.IsNullOrWhiteSpace(runId) || server != connection.Cn115ServerNo || channel != connection.Cn115ChannelNo;
			if (!flag)
			{
				int count = roster.Count;
				flag = ((count < 1 || count > 4) ? true : false);
			}
			bool flag2 = flag;
			if (!flag2)
			{
				byte capacity = options.Capacity;
				flag2 = ((capacity < 1 || capacity > 4) ? true : false);
			}
			if (flag2 || options.SlotFilters.Length != 8 || roster.Any((SavedMember m) => m.Account < 0 || m.Character <= 0 || m.Seat >= options.Capacity) || roster.Select((SavedMember m) => m.Account).Distinct().Count() != roster.Count || roster.Select((SavedMember m) => m.Character).Distinct().Count() != roster.Count || roster.Select((SavedMember m) => m.Seat).Distinct().Count() != roster.Count || !roster.Any((SavedMember m) => m.Character == leader) || !roster.Any((SavedMember m) => m.Account == account && m.Character == character))
			{
				throw new InvalidDataException("Invalid owned legion recovery roster");
			}
			Party p = parties.Values.SingleOrDefault((Party party) => party.RunId == runId);
			if (parties.Values.Any((Party other) => other != p && other.Members.Any((Member m) => roster.Any((SavedMember r) => r.Account == m.Account || r.Character == m.Character))))
			{
				throw new InvalidDataException("Legion recovery conflicts with another party");
			}
			if (p == null)
			{
				p = new Party(Allocate(), server, channel, leader, options)
				{
					RunId = runId,
					RunOwner = roster[0]
				};
				p.Members.AddRange(roster.Select((SavedMember m) => new Member(m.Account, m.Character, m.Seat, null)));
				parties.Add(p.Id, p);
			}
			else if (p.Server != server || p.Channel != channel || p.Options.Mode != options.Mode || !p.Members.Select((Member m) => new SavedMember(m.Account, m.Character, m.Seat)).ToHashSet().SetEquals(roster))
			{
				throw new InvalidDataException("Legion recovery differs from the existing party");
			}
			int index = p.Members.FindIndex((Member m) => m.Account == account && m.Character == character);
			Member member = p.Members[index];
			GameConnectionState connection2 = member.Connection;
			if (connection2 != null && connection2 != connection && Owns(member, connection2))
			{
				throw new InvalidDataException("Legion member is still owned by another live connection");
			}
			p.Members[index] = member with
			{
				Connection = connection,
				Identity = connection.Session.ReadIdentity()
			};
			p.Leader = leader;
			return p.Capture();
		}
	}

	public Snapshot? ReleaseRun(string runId, bool disband)
	{
		using (gate.EnterScope())
		{
			Party p = parties.Values.SingleOrDefault((Party party) => party.RunId == runId);
			if (p == null)
			{
				return null;
			}
			Snapshot result = p.Capture();
			if (disband)
			{
				parties.Remove(p.Id);
			}
			else
			{
				p.RunId = null;
				p.RunOwner = null;
				p.Members.RemoveAll((Member m) => !Owns(m, m.Connection));
				if (p.Members.Count == 0)
				{
					parties.Remove(p.Id);
				}
				else if (p.Members.All((Member m) => m.Character != p.Leader))
				{
					p.Leader = p.Members.MinBy((Member m) => m.Seat).Character;
				}
			}
			return result;
		}
	}

	public Snapshot? Find(GameConnectionState connection)
	{
		using (gate.EnterScope())
		{
			if (!Identity(connection, out var account, out var character))
			{
				return null;
			}
			return parties.Values.SingleOrDefault((Party p) => OnRecruitmentRoute(p, connection) && p.Members.Any((Member m) => m.Account == account && m.Character == character && Owns(m, connection)))?.Capture();
		}
	}

	public Snapshot PruneRun(string runId, long leader, IReadOnlySet<long> activeCharacters)
	{
		using (gate.EnterScope())
		{
			Party p = parties.Values.Single((Party q) => q.RunId == runId);
			if (activeCharacters.Any((long id) => p.Members.All((Member m) => m.Character != id)) || (activeCharacters.Count > 0 && !activeCharacters.Contains(leader)))
			{
				throw new InvalidDataException("Committed legion roster does not match its recruitment");
			}
			p.Members.RemoveAll((Member m) => !activeCharacters.Contains(m.Character));
			p.Leader = leader;
			return p.Capture();
		}
	}

	public Snapshot CreateOrUpdate(GameConnectionState connection, PartyCn115.CreateRequest options, ushort sequence, byte[] identity)
	{
		using (gate.EnterScope())
		{
			RequireIdentity(connection, out var account, out var character);
			byte capacity = options.Capacity;
			if (capacity < 1 || capacity > 8 || false || options.SlotFilters.Length != 8 || identity.Length == 0)
			{
				throw new InvalidDataException("Invalid party capacity or request");
			}
			(long, long, ushort) key = (connection.ConnectionId, character, sequence);
			if (receipts.TryGetValue(key, out (byte[], ushort) value))
			{
				if (!((ReadOnlySpan<byte>)value.Item1.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)identity))
				{
					throw new InvalidDataException("Party request key reused with different contents");
				}
				if (!parties.TryGetValue(value.Item2, out Party value2) || value2.Closing || !value2.Members.Any((Member m) => Owns(m, connection)))
				{
					throw new InvalidDataException("Party request belongs to a departed roster");
				}
				return value2.Capture();
			}
			Party party = parties.Values.SingleOrDefault((Party p) => p.Members.Any((Member m) => m.Account == account || m.Character == character));
			Party party2;
			if (options.Action == 0)
			{
				if (party != null)
				{
					throw new InvalidDataException("Character or account already has a party");
				}
				party2 = new Party(Allocate(), connection.Cn115ServerNo, connection.Cn115ChannelNo, character, options);
				party2.Members.Add(new Member(account, character, 0, connection));
				parties.Add(party2.Id, party2);
			}
			else
			{
				if (options.Action != 1)
				{
					throw new InvalidDataException("Unmapped party-create action");
				}
				party2 = party ?? throw new InvalidDataException("Party update requires an existing roster");
				RequireLeader(party2, connection);
				if (party2.Closing || party2.RunId != null || party2.Members.Any((Member m) => m.Seat >= options.Capacity) || party2.Options.Mode != options.Mode)
				{
					throw new InvalidDataException("Cannot alter active or incompatible party settings");
				}
				party2.Options = Copy(options);
				party2.SettingsRevision++;
			}
			receipts.Add(key, (identity.ToArray(), party2.Id));
			return party2.Capture();
		}
	}

	internal Snapshot FormOrdinaryPair(GameConnectionState leader, GameConnectionState guest, PartyCn115.CreateRequest options)
	{
		using (gate.EnterScope())
		{
			RequireIdentity(leader, out var firstAccount, out var firstCharacter);
			RequireIdentity(guest, out var secondAccount, out var secondCharacter);
			if (firstAccount == secondAccount || firstCharacter == secondCharacter || leader.Cn115ServerNo != guest.Cn115ServerNo || leader.Cn115ChannelNo != guest.Cn115ChannelNo || options.Mode != 0 || options.Capacity != 4 || parties.Values.Any((Party p) => p.Members.Any((Member m) => m.Account == firstAccount || m.Account == secondAccount || m.Character == firstCharacter || m.Character == secondCharacter)))
			{
				throw new InvalidDataException("Direct invite participants are no longer free");
			}
			Party party = new Party(Allocate(), leader.Cn115ServerNo, leader.Cn115ChannelNo, firstCharacter, options);
			party.Members.Add(new Member(firstAccount, firstCharacter, 0, leader));
			party.Members.Add(new Member(secondAccount, secondCharacter, 1, guest));
			parties.Add(party.Id, party);
			return party.Capture();
		}
	}

	public void Invite(GameConnectionState leader, long account, long character)
	{
		using (gate.EnterScope())
		{
			Party party = Required(leader);
			RequireLeader(party, leader);
			int num = ((party.Options.Mode == 0 && Enumerable.Count(party.Members, (Member m) => m.Connection != null) == 1 && party.Members.Any((Member m) => IsCompanionR121(party, m))) ? 1 : party.Members.Count);
			if (HasActiveTuner(party) || party.Closing || party.RunId != null || account < 0 || character <= 0 || num >= party.Options.Capacity)
			{
				throw new InvalidDataException("Party cannot invite another member");
			}
			party.Invitations.Add((account, character));
		}
	}

	internal Snapshot ApproveApplication(GameConnectionState leader, GameConnectionState applicant, ushort partyId)
	{
		using (gate.EnterScope())
		{
			Party party = Required(leader);
			RequireLeader(party, leader);
			if (party.Id != partyId || !SupportsRecruitment(party.Options.Mode))
			{
				throw new InvalidDataException("Application recruitment changed");
			}
			RequireIdentity(applicant, out var account, out var character);
			Invite(leader, account, character);
			try
			{
				return Accept(applicant, partyId);
			}
			finally
			{
				RevokeInvite(partyId, account, character);
			}
		}
	}

	public Snapshot Accept(GameConnectionState connection, ushort partyId)
	{
		using (gate.EnterScope())
		{
			RequireIdentity(connection, out var account, out var character);
			if (!parties.TryGetValue(partyId, out Party p) || p.Closing || p.RunId != null || p.Server != connection.Cn115ServerNo || p.Channel != connection.Cn115ChannelNo || HasActiveTuner(p) || !p.Invitations.Contains((account, character)) || parties.Values.Any((Party q) => q.Members.Any((Member m) => m.Account == account || m.Character == character)))
			{
				throw new InvalidDataException("Missing invitation or incompatible party");
			}
			int num;
			int num2;
			if (p.Options.Mode == 0)
			{
				num = (p.Members.Any((Member m) => IsCompanionR121(p, m)) ? 1 : 0);
				if (num != 0)
				{
					num2 = Enumerable.Count(p.Members, (Member m) => !IsCompanionR121(p, m));
					goto IL_0140;
				}
			}
			else
			{
				num = 0;
			}
			num2 = p.Members.Count;
			goto IL_0140;
			IL_0140:
			if (num2 >= p.Options.Capacity)
			{
				throw new InvalidDataException("Missing invitation or incompatible party");
			}
			if (num != 0)
			{
				RemoveCompanionsR121(p);
				p.SettingsRevision++;
			}
			byte seat = checked((byte)Enumerable.Range(0, p.Options.Capacity).First((int i) => p.Members.All((Member m) => m.Seat != i)));
			p.Members.Add(new Member(account, character, seat, connection));
			p.Invitations.Remove((account, character));
			return p.Capture();
		}
	}

	public void RevokeInvite(ushort partyId, long account, long character)
	{
		using (gate.EnterScope())
		{
			if (parties.TryGetValue(partyId, out Party value))
			{
				value.Invitations.Remove((account, character));
			}
		}
	}

	public Snapshot BeginDisbandRecruitment(GameConnectionState leader)
	{
		using (gate.EnterScope())
		{
			Party party = Required(leader);
			RequireLeader(party, leader);
			if (party.RunId != null)
			{
				throw new InvalidDataException("Paid run requires durable closure");
			}
			party.Closing = true;
			party.Invitations.Clear();
			return party.Capture();
		}
	}

	public void FinishDisbandRecruitment(ushort id)
	{
		using (gate.EnterScope())
		{
			if (parties.TryGetValue(id, out Party value))
			{
				if (!value.Closing || value.RunId != null)
				{
					throw new InvalidDataException("Recruitment is not closing");
				}
				RemoveCompanionsR121(value);
				parties.Remove(id);
			}
		}
	}

	public Snapshot BindRun(GameConnectionState connection, string runId)
	{
		using (gate.EnterScope())
		{
			Party party = Required(connection);
			RequireLeader(party, connection);
			if (party.Closing || string.IsNullOrWhiteSpace(runId) || (party.RunId != null && party.RunId != runId) || party.Members.Any((Member m) => !Owns(m, m.Connection)))
			{
				throw new InvalidDataException("Party run cannot acquire stale or occupied members");
			}
			party.RunId = runId;
			Party party2 = party;
			if ((object)party2.RunOwner == null)
			{
				party2.RunOwner = new SavedMember(party.Members[0].Account, party.Members[0].Character, party.Members[0].Seat);
			}
			party.Invitations.Clear();
			return party.Capture();
		}
	}

	internal Snapshot? TryCommitRun(GameConnectionState leader, Snapshot expected, string runId, SavedMember owner, Func<bool> commit)
	{
		using (gate.EnterScope())
		{
			Party party = Required(leader);
			RequireLeader(party, leader);
			Snapshot snapshot = party.Capture();
			if (party.Closing || expected.Closing || string.IsNullOrWhiteSpace(runId) || (party.RunId != null && party.RunId != runId) || ((object)party.RunOwner != null && party.RunOwner != owner) || snapshot.Id != expected.Id || snapshot.Server != expected.Server || snapshot.Channel != expected.Channel || snapshot.Leader != expected.Leader || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(snapshot.Options).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(expected.Options)) || snapshot.Members.Length != expected.Members.Length || snapshot.Members.Where((Member m, int i) => m != expected.Members[i]).Any() || !snapshot.Members.Any((Member m) => m.Account == owner.Account && m.Character == owner.Character && m.Seat == owner.Seat) || party.Members.Any((Member m) => !Owns(m, m.Connection)))
			{
				throw new InvalidDataException("Party admission differs from its prepared roster");
			}
			if (!commit())
			{
				return null;
			}
			party.RunId = runId;
			party.RunOwner = owner;
			party.Invitations.Clear();
			return party.Capture();
		}
	}

	public Snapshot? Leave(GameConnectionState connection)
	{
		using (gate.EnterScope())
		{
			Party party = Required(connection);
			if (party.RunId != null)
			{
				throw new InvalidDataException("Paid run must resolve departure first");
			}
			Member member = party.Members.Single((Member m) => Owns(m, connection));
			party.Members.Remove(member);
			if (party.Leader == member.Character)
			{
				RemoveCompanionsR121(party);
			}
			if (party.Members.Count == 0)
			{
				parties.Remove(party.Id);
				return null;
			}
			if (party.Leader == member.Character)
			{
				party.Leader = party.Members.MinBy((Member m) => m.Seat).Character;
				party.Invitations.Clear();
			}
			return party.Capture();
		}
	}

	public Snapshot[] RemoveStaleRecruitments()
	{
		using (gate.EnterScope())
		{
			List<Snapshot> list = new List<Snapshot>();
			Party[] array = parties.Values.ToArray();
			foreach (Party p in array)
			{
				if (p.RunId != null || p.Closing || p.Members.RemoveAll((Member m) => (!Owns(m, m.Connection) && !IsCompanionR121(p, m)) || (m.Connection != null && SupportsRecruitment(p.Options.Mode) && (m.Connection.Cn115ServerNo != p.Server || m.Connection.Cn115ChannelNo != p.Channel))) == 0)
				{
					continue;
				}
				PruneCompanionsR121(p);
				if (p.Members.Count == 0)
				{
					parties.Remove(p.Id);
					continue;
				}
				if (p.Members.All((Member m) => m.Character != p.Leader))
				{
					p.Leader = p.Members.MinBy((Member m) => m.Seat).Character;
					p.Invitations.Clear();
				}
				list.Add(p.Capture());
			}
			HashSet<long> activeConnections = (from m in parties.Values.SelectMany((Party party) => party.Members)
				where m.Connection != null
				select m.Connection.ConnectionId).ToHashSet();
			(long, long, ushort)[] array2 = receipts.Keys.Where(((long Connection, long Character, ushort Sequence) k) => !activeConnections.Contains(k.Connection)).ToArray();
			foreach ((long, long, ushort) key in array2)
			{
				receipts.Remove(key);
			}
			PruneModerationReceiptsR123(activeConnections);
			return list.ToArray();
		}
	}

	internal bool IsCurrentRecruitment(Snapshot expected)
	{
		using (gate.EnterScope())
		{
			Party party;
			return parties.TryGetValue(expected.Id, out party) && !party.Closing && party.RunId == null && party.SettingsRevision == expected.SettingsRevision && party.Leader == expected.Leader && party.Options.Mode == expected.Options.Mode && party.Members.Count == expected.Members.Length && party.Members.All((Member member) => expected.Members.Contains(member) && ((Owns(member, member.Connection) && member.Connection.Cn115ServerNo == party.Server && member.Connection.Cn115ChannelNo == party.Channel) || IsCompanionR121(party, member)));
		}
	}

	internal bool TryCommitSubjugationEntry(GameConnectionState c, long account, long character, Snapshot? expected, Func<bool> commit)
	{
		using (gate.EnterScope())
		{
			if (!Identity(c, out var account2, out var character2) || account2 != account || character2 != character)
			{
				return false;
			}
			bool num;
			if (!(expected == null))
			{
				if (expected.Options.Mode != 0 || !expected.Members.Any((Member m) => Owns(m, c)) || !IsCurrentRecruitment(expected))
				{
					goto IL_009b;
				}
				num = Cn110SubjugationPartyGuard.Ready(expected, c);
			}
			else
			{
				num = !ContainsNonCompanionPartyLocked(account, character);
			}
			if (!num)
			{
				goto IL_009b;
			}
			int result = (commit() ? 1 : 0);
			goto IL_009c;
			IL_009b:
			result = 0;
			goto IL_009c;
			IL_009c:
			return (byte)result != 0;
		}
	}

	private ushort Allocate()
	{
		for (int i = 0; i < 65534; i++)
		{
			ushort num = nextId;
			nextId = (ushort)((nextId == 65534) ? 1 : ((ushort)(nextId + 1)));
			if (!parties.ContainsKey(num))
			{
				return num;
			}
		}
		throw new InvalidDataException("Party identifiers exhausted");
	}

	private Party Required(GameConnectionState connection)
	{
		return parties.Values.SingleOrDefault((Party p) => OnRecruitmentRoute(p, connection) && p.Members.Any((Member m) => Owns(m, connection))) ?? throw new InvalidDataException("No owned party");
	}

	private static bool OnRecruitmentRoute(Party party, GameConnectionState connection)
	{
		if (party.RunId == null && SupportsRecruitment(party.Options.Mode))
		{
			if (party.Server == connection.Cn115ServerNo)
			{
				return party.Channel == connection.Cn115ChannelNo;
			}
			return false;
		}
		return true;
	}

	private static void RequireLeader(Party p, GameConnectionState c)
	{
		if (!p.Members.Any((Member m) => m.Character == p.Leader && Owns(m, c)))
		{
			throw new InvalidDataException("Party leader required");
		}
	}

	private static bool Owns(Member m, GameConnectionState? c)
	{
		if (c != null && m.Connection == c)
		{
			LogicalSession.IdentityStamp? identity = m.Identity;
			if (identity.HasValue)
			{
				LogicalSession.IdentityStamp valueOrDefault = identity.GetValueOrDefault();
				if (c.Session.Owns(valueOrDefault) && Identity(c, out var account, out var character) && m.Account == account)
				{
					return m.Character == character;
				}
			}
		}
		return false;
	}

	private static bool Identity(GameConnectionState c, out long account, out long character)
	{
		account = c.Session.AccountId ?? (-1);
		character = c.Session.SelectedCharacterId.GetValueOrDefault();
		if (!c.StreamBroken && !c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && account >= 0)
		{
			return character > 0;
		}
		return false;
	}

	private static void RequireIdentity(GameConnectionState c, out long account, out long character)
	{
		if (!Identity(c, out account, out character))
		{
			throw new InvalidDataException("Authenticated selected character required");
		}
	}

	public static byte[] BuildCompanionConnectedNotice(Snapshot party)
	{
		byte[] notice = new byte[17];
		byte seatMask = 0;
		foreach (Member m in party.Members)
		{
			if (m.Seat < 8)
			{
				seatMask |= (byte)(1 << m.Seat);
			}
		}
		notice[0] = seatMask;
		return notice;
	}

	private static PartyCn115.CreateRequest Copy(PartyCn115.CreateRequest r)
	{
		return r with
		{
			Title = r.Title.ToArray(),
			SlotFilters = r.SlotFilters.ToArray()
		};
	}
}
