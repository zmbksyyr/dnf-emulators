using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115PartyDirectory
{
	public sealed record Member(long Account, long Character, byte Seat, GameConnectionState? Connection);

	public sealed record SavedMember(long Account, long Character, byte Seat);

	public sealed record Snapshot(ushort Id, byte Server, byte Channel, long Leader, PartyCn115.CreateRequest Options, Member[] Members, string? RunId)
	{
		public SavedMember? RunOwner { get; init; }

		public bool Closing { get; init; }
	}

	private sealed class Party(ushort id, byte server, byte channel, long leader, PartyCn115.CreateRequest options)
	{
		public ushort Id = id;

		public byte Server = server;

		public byte Channel = channel;

		public long Leader = leader;

		public PartyCn115.CreateRequest Options = Copy(options);

		public List<Member> Members = new List<Member>();

		public HashSet<(long Account, long Character)> Invitations = new HashSet<(long, long)>();

		public string? RunId;

		public SavedMember? RunOwner;

		public bool Closing;

		public Snapshot Capture()
		{
			return new Snapshot(Id, Server, Channel, Leader, Copy(Options), Members.OrderBy((Member m) => m.Seat).ToArray(), RunId)
			{
				RunOwner = RunOwner,
				Closing = Closing
			};
		}
	}

	private readonly Lock gate = new Lock();

	private readonly Dictionary<ushort, Party> parties = new Dictionary<ushort, Party>();

	private readonly Dictionary<(long Connection, long Character, ushort Sequence), (byte[] Identity, ushort Party)> receipts = new Dictionary<(long, long, ushort), (byte[], ushort)>();

	private ushort nextId = 1;

	public bool Contains(long account, long character)
	{
		using (gate.EnterScope())
		{
			return parties.Values.Any((Party p) => p.Members.Any((Member m) => m.Account == account || m.Character == character));
		}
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

	public Snapshot RestoreDormantRun(string runId, SavedMember owner, byte server, byte channel, long leader, PartyCn115.CreateRequest options, IReadOnlyList<SavedMember> activeRoster)
	{
		using (gate.EnterScope())
		{
			bool flag = string.IsNullOrWhiteSpace(runId) || owner.Account < 0 || owner.Character <= 0 || activeRoster.Count > 4;
			if (!flag)
			{
				byte capacity = options.Capacity;
				bool flag2 = ((capacity < 1 || capacity > 4) ? true : false);
				flag = flag2;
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
				bool flag2 = ((count < 1 || count > 4) ? true : false);
				flag = flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				byte capacity = options.Capacity;
				bool flag2 = ((capacity < 1 || capacity > 4) ? true : false);
				flag3 = flag2;
			}
			if (flag3 || options.SlotFilters.Length != 8 || roster.Any((SavedMember m) => m.Account < 0 || m.Character <= 0 || m.Seat >= options.Capacity) || roster.Select((SavedMember m) => m.Account).Distinct().Count() != roster.Count || roster.Select((SavedMember m) => m.Character).Distinct().Count() != roster.Count || roster.Select((SavedMember m) => m.Seat).Distinct().Count() != roster.Count || !roster.Any((SavedMember m) => m.Character == leader) || !roster.Any((SavedMember m) => m.Account == account && m.Character == character))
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
				Connection = connection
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

    internal bool WithTravelParty(GameConnectionState leader, Func<Snapshot,bool> commit)
    {
        using (gate.EnterScope())
        {
            var party=parties.Values.SingleOrDefault(p=>p.Members.Any(m=>m.Character==p.Leader && Owns(m,leader)));
            return party!=null && commit(party.Capture());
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
			return parties.Values.SingleOrDefault((Party p) => p.Members.Any((Member m) => m.Account == account && m.Character == character && m.Connection == connection))?.Capture();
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
			bool flag = ((capacity < 1 || capacity > 8) ? true : false);
			if (flag || options.SlotFilters.Length != 8 || identity.Length == 0)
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
			}
			receipts.Add(key, (identity.ToArray(), party2.Id));
			return party2.Capture();
		}
	}

	public void Invite(GameConnectionState leader, long account, long character)
	{
		using (gate.EnterScope())
		{
			Party party = Required(leader);
			RequireLeader(party, leader);
			if (party.Closing || party.RunId != null || account < 0 || character <= 0 || party.Members.Count >= party.Options.Capacity)
			{
				throw new InvalidDataException("Party cannot invite another member");
			}
			party.Invitations.Add((account, character));
		}
	}

	public Snapshot Accept(GameConnectionState connection, ushort partyId)
	{
		using (gate.EnterScope())
		{
			RequireIdentity(connection, out var account, out var character);
			if (!parties.TryGetValue(partyId, out Party p) || p.Closing || p.RunId != null || p.Server != connection.Cn115ServerNo || p.Channel != connection.Cn115ChannelNo || !p.Invitations.Contains((account, character)) || p.Members.Count >= p.Options.Capacity || parties.Values.Any((Party q) => q.Members.Any((Member m) => m.Account == account || m.Character == character)))
			{
				throw new InvalidDataException("Missing invitation or incompatible party");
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
			if (party.Members.Count == 0)
			{
				parties.Remove(party.Id);
				return null;
			}
			if (party.Leader == member.Character)
			{
				party.Leader = party.Members.MinBy((Member m) => m.Seat).Character;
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
				if (p.RunId != null || p.Closing || p.Members.RemoveAll((Member m) => !Owns(m, m.Connection)) == 0)
				{
					continue;
				}
				if (p.Members.Count == 0)
				{
					parties.Remove(p.Id);
					continue;
				}
				if (p.Members.All((Member m) => m.Character != p.Leader))
				{
					p.Leader = p.Members.MinBy((Member m) => m.Seat).Character;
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
			return list.ToArray();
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
		return parties.Values.SingleOrDefault((Party p) => p.Members.Any((Member m) => Owns(m, connection))) ?? throw new InvalidDataException("No owned party");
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
		if (c != null && m.Connection == c && Identity(c, out var account, out var character) && m.Account == account)
		{
			return m.Character == character;
		}
		return false;
	}

	private static bool Identity(GameConnectionState c, out long account, out long character)
	{
		account = c.Session.AccountId ?? (-1);
		character = c.Session.SelectedCharacterId.GetValueOrDefault();
		if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && account >= 0)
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

	private static PartyCn115.CreateRequest Copy(PartyCn115.CreateRequest r)
	{
		return r with
		{
			Title = r.Title.ToArray(),
			SlotFilters = r.SlotFilters.ToArray()
		};
	}
}
