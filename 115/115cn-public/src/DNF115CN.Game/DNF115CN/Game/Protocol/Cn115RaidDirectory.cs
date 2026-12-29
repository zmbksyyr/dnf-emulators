using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidDirectory
{
	public sealed record Limits(int Members, int Parties, int PartyMembers = 4)
	{
		public bool Prey { get; set; }
	}

	public sealed record Member(long Account, long Character, byte Seat, byte Party, GameConnectionState? Connection)
	{
        internal LogicalSession.IdentityStamp? Stamp { get; init; } = Connection?.Session.ReadIdentity();

        internal bool Current => Connection != null && !Connection.StreamBroken && !Connection.Disconnected.IsCancellationRequested
            && Stamp is { } stamp && stamp.Account == Account && stamp.Character == Character && Connection.Session.Owns(stamp);

		public byte PreySlot { get; set; }

		public DateTimeOffset? RecoveryUntil { get; set; }

		public ModernRaidRun.RetryTimer[] Retries { get; set; } = Array.Empty<ModernRaidRun.RetryTimer>();

		public OzmaSanity.Actor? Sanity { get; set; }
	}

	public sealed record Snapshot(uint Key, byte Server, byte Channel, long Leader, Limits Limits, RaidCommandCn115.CreateRequest Options, Member[] Members, string? RunId, long Revision)
	{
		public byte NativeState { get; set; }

		public sbyte NativePhase { get; set; } = -1;

		public Guid LobbyR171 { get; init; }
	}

	public sealed record Departure(Snapshot Before, Snapshot? After);

	private sealed class Group(uint key, byte server, byte channel, long leader, Limits limits, RaidCommandCn115.CreateRequest options)
	{
		public uint Key = key;

		public byte Server = server;

		public byte Channel = channel;

		public long Leader = leader;

		public long Revision;

		public Guid LobbyR171 = Guid.NewGuid();

		public Limits Limits = limits;

		public RaidCommandCn115.CreateRequest Options = Copy(options);

		public List<Member> Members = new List<Member>();

		public Dictionary<(long Account, long Character), DateTimeOffset> Invitations = new Dictionary<(long, long), DateTimeOffset>();

		public string? RunId;

		public byte NativeState;

		public sbyte NativePhase = -1;

		public Snapshot Capture()
		{
			return new Snapshot(Key, Server, Channel, Leader, Limits, Copy(Options), (from m in Members
				orderby m.Seat
				select m with
				{
					Retries = m.Retries.ToArray()
				}).ToArray(), RunId, Revision)
			{
				NativeState = NativeState,
				NativePhase = NativePhase,
				LobbyR171 = LobbyR171
			};
		}
	}

	private readonly Lock gate = new Lock();

	private readonly Dictionary<uint, Group> groups = new Dictionary<uint, Group>();

	private readonly Dictionary<(long Connection, long Character, ushort Sequence), (byte[] Request, uint Key)> receipts = new Dictionary<(long, long, ushort), (byte[], uint)>();

	
    

    public Func<byte, byte, byte, byte, bool> RecruitmentScope { get; init; } = (s, c, s2, c2) => s == s2 && c == c2;
    internal bool SameEntry(byte server, byte channel, byte otherServer, byte otherChannel) =>
        channel == otherChannel && RecruitmentScope(server, channel, otherServer, otherChannel);

    public Func<byte, byte, ushort>? ReserveRaidId { get; init; }
    private ushort nextId = 1;

	private static bool BlocksAccountOrCharacter(Group g, long account, long character)
	{
		// 1.1.0 Ch.8 #9: 离线待结算的团本（!Current 且处于结算期 NativeState==3）不阻塞同账号其他角色建队。
		return g.Members.Any((Member m) =>
			m.Character == character
			|| (m.Account == account && (m.Current || g.RunId == null || g.NativeState != 3)));
	}

	public bool Contains(long account, long character)
	{
		using (gate.EnterScope())
		{
			return groups.Values.Any((Group g) => BlocksAccountOrCharacter(g, account, character));
		}
	}

	/// <summary>
	/// 清理断开或失效连接残留的旧攻坚队成员身份（仅移除 !m.Current 且不属于当前连接的记录，并触发持久化同步）。
	/// </summary>
	public bool PurgeStaleMembership(GameConnectionState c, long account, long character)
	{
		List<(uint Key, Snapshot? After)> mutations = new List<(uint, Snapshot?)>();
		using (gate.EnterScope())
		{
			PurgeStaleMembershipLocked(c, account, character, mutations);
		}
		foreach (var (k, after) in mutations)
		{
			DurableMutationR171?.Invoke(k, after);
		}
		return mutations.Count > 0;
	}

	private bool PurgeStaleMembershipLocked(GameConnectionState c, long account, long character, List<(uint Key, Snapshot? After)>? mutations)
	{
		bool removed = false;
		foreach (uint key in groups.Keys.ToArray())
		{
			if (!groups.TryGetValue(key, out Group? group) || group.RunId != null)
			{
				continue;
			}
			if (!group.Members.Any((Member m) => m.Account == account || m.Character == character))
			{
				continue;
			}
			bool unpaidOtherChannel = !SameEntry(group.Server, group.Channel, c.Cn115ServerNo, c.Cn115ChannelNo);
			int count = group.Members.RemoveAll((Member m) =>
				(m.Account == account || m.Character == character) &&
				((!m.Current && m.Connection != c) || unpaidOtherChannel));
			if (count <= 0)
			{
				continue;
			}
			removed = true;
			group.Revision++;
			Snapshot? after = AfterDeparture(group);
			mutations?.Add((key, after));
			if (mutations == null)
			{
				DurableMutationR171?.Invoke(key, after);
			}
		}
		return removed;
	}

	internal bool ReleaseStaleRunMember(string runId, long account, long character)
	{
		Snapshot? after = null;
		uint mutatedKey = 0;
		bool removed = false;
		using (gate.EnterScope())
		{
			Group? group = groups.Values.SingleOrDefault((Group g) => g.RunId == runId);
			if (group == null)
			{
				return false;
			}
			int count = group.Members.RemoveAll((Member m) =>
				m.Account == account && m.Character == character && !m.Current);
			if (count <= 0)
			{
				return false;
			}
			removed = true;
			mutatedKey = group.Key;
			group.Revision++;
			after = AfterDeparture(group);
		}
		if (removed)
		{
			DurableMutationR171?.Invoke(mutatedKey, after);
		}
		return removed;
	}

	public Snapshot? Find(GameConnectionState c)
	{
		using (gate.EnterScope())
		{
			return groups.Values.SingleOrDefault((Group g) => g.Members.Any((Member m) => Owns(m, c)))?.Capture();
		}
	}

	public Snapshot? Find(uint key)
	{
		using (gate.EnterScope())
		{
			return groups.GetValueOrDefault(key)?.Capture();
		}
	}

	public Snapshot? FindRun(string runId)
	{
		using (gate.EnterScope())
		{
			return groups.Values.SingleOrDefault((Group g) => g.RunId == runId)?.Capture();
		}
	}

	public Snapshot? FindOwned(long account, long character)
	{
		using (gate.EnterScope())
		{
			return groups.Values.SingleOrDefault((Group g) => g.Members.Any((Member m) => m.Account == account && m.Character == character))?.Capture();
		}
	}

	public Snapshot? FindByMember(byte server, long character)
	{
		using (gate.EnterScope())
		{
			return groups.Values.FirstOrDefault((Group g) => g.Server == server && g.Members.Any((Member m) => m.Character == character))?.Capture();
		}
	}

	public Snapshot? FindByMember(byte server, byte channel, long character)
	{
		using (gate.EnterScope())
		{
			return groups.Values.FirstOrDefault((Group g) => SameEntry(g.Server, g.Channel, server, channel) && g.Members.Any((Member m) => m.Character == character))?.Capture();
		}
	}

	public Snapshot? FindPreviousChannelMembership(GameConnectionState c)
	{
		using (gate.EnterScope())
		{
			Identity(c, out var account, out var character);
			Group obj = groups.Values.SingleOrDefault((Group g) => g.Members.Any((Member m) => m.Account == account && m.Character == character));
			if (obj == null || SameEntry(obj.Server, obj.Channel, c.Cn115ServerNo, c.Cn115ChannelNo))
			{
				return null;
			}
			Member member = obj.Members.Single((Member m) => m.Account == account && m.Character == character);
			return (Owns(member, member.Connection) && member.Connection != c) ? null : obj.Capture();
		}
	}

	public Snapshot RestoreRun(ModernRaidRun run, Limits limits)
	{
		using (gate.EnterScope())
		{
			ModernRaidRun.RecruitmentState recruitmentState = run.Recruitment ?? throw new InvalidDataException("Raid run has no durable recruitment");
			string text = run.Id.ToString("N");
			if (groups.TryGetValue(recruitmentState.Key, out Group value))
			{
				if (value.RunId != text)
				{
					throw new InvalidDataException("Recovered raid key belongs to another group");
				}
				return value.Capture();
			}
			if (run.Closed || run.Members.Any((ModernRaidRun.Member m) => !run.ReleasedFromRecruitment(m) && Contains(m.Account, m.Character)))
			{
				throw new InvalidDataException("Recovered raid members already belong to another group");
			}
			Group obj = new Group(recruitmentState.Key, recruitmentState.Server, recruitmentState.Channel, run.Leader, limits, recruitmentState.Options)
			{
				RunId = text
			};
			obj.Members.AddRange(from m in run.Members
				where !run.ReleasedFromRecruitment(m)
				select new Member(m.Account, m.Character, m.Seat, m.Party, null));
			groups.Add(obj.Key, obj);
			return SynchronizeRun(run);
		}
	}

	public Snapshot AttachRun(GameConnectionState c, string runId)
	{
		using (gate.EnterScope())
		{
			Identity(c, out var account, out var character);
			Group obj = groups.Values.SingleOrDefault((Group g) => g.RunId == runId) ?? throw new InvalidDataException("Unknown raid run");
			int num = obj.Members.FindIndex((Member m) => m.Account == account && m.Character == character);
			if (num >= 0 && SameEntry(obj.Server, obj.Channel, c.Cn115ServerNo, c.Cn115ChannelNo))
			{
				GameConnectionState connection = obj.Members[num].Connection;
				if (connection == null || connection == c || !Owns(obj.Members[num], connection))
				{
					obj.Members[num] = obj.Members[num] with
					{
						Connection = c,
                        Stamp = c.Session.ReadIdentity()
					};
					obj.Revision++;
					return obj.Capture();
				}
			}
			throw new InvalidDataException("Raid reconnect does not own the frozen member or channel");
		}
	}

	public Snapshot SynchronizeRun(ModernRaidRun run)
	{
		using (gate.EnterScope())
		{
			Group group = groups.Values.SingleOrDefault((Group g) => g.RunId == run.Id.ToString("N")) ?? throw new InvalidDataException("Unknown raid run");
			if (run.Members.Any(m => !run.ReleasedFromRecruitment(m)) &&
				group.Members.RemoveAll(m => run.ReleasedFromRecruitment(run.Members.Single(r => r.Character == m.Character))) > 0)
			{
				group.Revision++;
			}
			long projectedLeader = group.Members.Any(m => m.Character == run.Leader)
				? run.Leader : group.Members.MinBy(m => m.Seat)!.Character;
			if (group.Leader != projectedLeader)
			{
				group.Leader = projectedLeader;
				group.Revision++;
			}
			bool hasValue = run.Capture().PhaseStartedAt.HasValue;
			bool flag = run.RaidId == 8 || run.RaidId == 11 || run.RaidId == 14 || run.IsNabel || run.IsInae;
			if (flag)
			{
				ModernRaidRun.RunState state = run.State;
				bool flag2 = ((state == ModernRaidRun.RunState.PhaseResult || (uint)(state - 5) <= 2u) ? true : false);
				flag = flag2;
			}
			byte b = (byte)(flag ? 3 : ((!hasValue) ? 1 : 2));
			sbyte b2 = (sbyte)(hasValue ? checked((sbyte)run.PhaseIndex) : (-1));
			if (group.NativeState != b || group.NativePhase != b2)
			{
				group.NativeState = b;
				group.NativePhase = b2;
				group.Revision++;
			}
			Dictionary<byte, ModernRaidRun.PartyState> dictionary = run.Parties.ToDictionary((ModernRaidRun.PartyState p) => p.Party);
			int i;
			for (i = 0; i < group.Members.Count; i++)
			{
				ModernRaidRun.Member member = run.Members.SingleOrDefault((ModernRaidRun.Member m) => m.Character == group.Members[i].Character);
				if ((object)member != null && member.Party != group.Members[i].Party)
				{
					group.Members[i] = group.Members[i] with
					{
						Party = member.Party
					};
					group.Revision++;
				}
				Member member2 = group.Members[i];
				ModernRaidRun.PartyState valueOrDefault = dictionary.GetValueOrDefault(member2.Party);
				ModernRaidRun.RetryTimer[] array = valueOrDefault?.Retries ?? Array.Empty<ModernRaidRun.RetryTimer>();
				DateTimeOffset? recoveryUntil = member2.RecoveryUntil;
				DateTimeOffset? dateTimeOffset = valueOrDefault?.RecoveryUntil;
				if (recoveryUntil.HasValue != dateTimeOffset.HasValue || (recoveryUntil.HasValue && !(recoveryUntil.GetValueOrDefault() == dateTimeOffset.GetValueOrDefault())) || !member2.Retries.SequenceEqual(array))
				{
					group.Members[i] = member2 with
					{
						RecoveryUntil = valueOrDefault?.RecoveryUntil,
						Retries = array.ToArray()
					};
					group.Revision++;
				}
			}
			return group.Capture();
		}
	}

	public void ReleaseRun(string runId)
	{
		using (gate.EnterScope())
		{
			uint[] array = (from g in groups
				where g.Value.RunId == runId
				select g.Key).ToArray();
			foreach (uint key in array)
			{
				groups.Remove(key);
			}
		}
	}

	public Snapshot? ReturnToRecruitment(ModernRaidRun run)
	{
		if (!run.Closed)
		{
			throw new InvalidDataException("An open paid raid cannot return to recruitment");
		}
		using (gate.EnterScope())
		{
			Group obj = groups.Values.Single((Group g) => g.RunId == run.Id.ToString("N"));
			obj.Members.RemoveAll(m => !RecruitingSeat(obj, m) || run.Members.Any(r => r.Character == m.Character && (r.Expired || r.ExitAfterAuction)));
            if (obj.Members.Count > 0 && obj.Members.All(m => m.Character != obj.Leader))
                obj.Leader = obj.Members.OrderBy(m => m.Seat).First().Character;
			if (obj.Members.Count == 0)
			{
				groups.Remove(obj.Key);
				DurableMutationR171?.Invoke(obj.Key, null);
				return null;
			}
			obj.RunId = null;
			// Binding the run permanently closed the old lobby. Keep the team key, not the lobby ID.
			obj.LobbyR171 = Guid.NewGuid();
			obj.NativeState = 0;
			obj.NativePhase = -1;
			obj.Revision++;
			for (int num = 0; num < obj.Members.Count; num++)
			{
				obj.Members[num] = obj.Members[num] with
				{
					RecoveryUntil = null,
					Retries = Array.Empty<ModernRaidRun.RetryTimer>()
				};
			}
			obj.Leader = (obj.Members.Any((Member m) => m.Character == run.Leader) ? run.Leader : obj.Members.OrderBy((Member m) => m.Seat).First().Character);
			Snapshot durableR171 = obj.Capture();
			DurableMutationR171?.Invoke(obj.Key, durableR171);
			return durableR171;
		}
	}

	public Snapshot[] List(byte server, byte channel, byte raid)
	{
		using (gate.EnterScope())
		{
			return (from g in groups.Values
				where g.Server == server && g.Channel == channel && g.Options.Raid == raid
				select g.Capture()).ToArray();
		}
	}

	internal bool CurrentRecruitment(Snapshot expected)
	{
		using (gate.EnterScope())
		{
			return groups.TryGetValue(expected.Key, out var group) && group.RunId == null &&
				group.Revision == expected.Revision && group.Leader == expected.Leader &&
				group.Members.All(m => RecruitingSeat(group, m));
		}
	}

	private bool RecruitingSeat(Group group, Member member) =>
		member.Current && SameEntry(group.Server, group.Channel, member.Connection!.Cn115ServerNo, member.Connection.Cn115ChannelNo);

	public Snapshot[] Recruitments(byte server, byte channel)
	{
		using (gate.EnterScope())
		{
			return (from g in groups.Values
				where SameEntry(server, channel, g.Server, g.Channel) && g.RunId == null && g.Members.All(m => RecruitingSeat(g, m))
				orderby g.Key
				select g.Capture()).ToArray();
		}
	}

	public Snapshot? Inspect(GameConnectionState c, uint key)
	{
		using (gate.EnterScope())
		{
			Group value;
			return (groups.TryGetValue(key, out value) && SameEntry(c.Cn115ServerNo, c.Cn115ChannelNo, value.Server, value.Channel) && (value.RunId == null ? value.Members.All(m => RecruitingSeat(value, m)) : value.Members.Any(m => Owns(m, c)) && value.Members.All(m => m.Current))) ? value.Capture() : null;
		}
	}

	public void ValidateCreate(GameConnectionState c, RaidCommandCn115.CreateRequest options, Limits limits, ushort sequence, byte[] request)
	{
		using (gate.EnterScope())
		{
			Identity(c, out var _, out var character);
			int members = limits.Members;
			bool flag = ((members < 1 || members > 64) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				int parties = limits.Parties;
				bool flag3 = ((parties < 1 || parties > 64) ? true : false);
				flag2 = flag3;
			}
			bool flag4 = flag2;
			if (!flag4)
			{
				int parties = limits.PartyMembers;
				bool flag3 = ((parties < 1 || parties > 64) ? true : false);
				flag4 = flag3;
			}
			bool flag5 = flag4 || options.NativeOptions.Length != 6;
			if (!flag5)
			{
				int parties = options.Title.Length;
				bool flag3 = ((parties < 1 || parties > 255) ? true : false);
				flag5 = flag3;
			}
			if (flag5 || ((ReadOnlySpan<byte>)options.Title).Contains((byte)0) || request.Length == 0)
			{
				throw new InvalidDataException("Invalid authored raid capacity or creation");
			}
			(long, long, ushort) key = (c.ConnectionId, character, sequence);
			if (receipts.TryGetValue(key, out (byte[], uint) value) && (!((ReadOnlySpan<byte>)value.Item1.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)request) || !groups.TryGetValue(value.Item2, out Group value2) || !value2.Members.Any((Member m) => Owns(m, c))))
			{
				throw new InvalidDataException("Raid creation replay differs or no longer belongs to this connection");
			}
		}
	}

	public Snapshot Create(GameConnectionState c, RaidCommandCn115.CreateRequest options, Limits limits, ushort sequence, byte[] request)
	{
		using (gate.EnterScope())
		{
			ValidateCreate(c, options, limits, sequence, request);
			Identity(c, out var account, out var character);
			(long, long, ushort) key = (c.ConnectionId, character, sequence);
			if (receipts.TryGetValue(key, out (byte[], uint) value))
			{
				return groups[value.Item2].Capture();
			}
			if (groups.Values.Any((Group g) => g.Members.Any((Member m) => m.Account == account || m.Character == character)))
			{
				PurgeStaleMembershipLocked(c, account, character, null);
			}
			if (groups.Values.Any((Group g) => BlocksAccountOrCharacter(g, account, character)))
			{
				throw new InvalidDataException("Character or account is already recruited");
			}
			Group obj = new Group(Allocate(c.Cn115ServerNo, c.Cn115ChannelNo), c.Cn115ServerNo, c.Cn115ChannelNo, character, limits, options);
			obj.Members.Add(new Member(account, character, 0, 0, c));
			groups.Add(obj.Key, obj);
			receipts.Add(key, (request.ToArray(), obj.Key));
			Snapshot durableR171 = obj.Capture();
			DurableMutationR171?.Invoke(obj.Key, durableR171);
			return durableR171;
		}
	}

	public void Invite(GameConnectionState leader, long account, long character, DateTimeOffset expires)
	{
		using (gate.EnterScope())
		{
			Group obj = Required(leader);
			RequireLeader(obj, leader);
			RequireRecruiting(obj);
			bool flag = account < 0;
			if (!flag)
			{
				bool flag2 = ((character <= 0 || character >= 65535) ? true : false);
				flag = flag2;
			}
			if (flag || !obj.Members.All(m => RecruitingSeat(obj, m)) || obj.Members.Count >= obj.Limits.Members || Contains(account, character))
			{
				throw new InvalidDataException("Raid invite cannot reserve this member");
			}
			obj.Invitations[(account, character)] = expires;
		}
	}

	public Snapshot Accept(GameConnectionState c, uint key, DateTimeOffset now)
	{
		using (gate.EnterScope())
		{
			Identity(c, out var account, out var character);
			if (!groups.TryGetValue(key, out Group group) || !SameEntry(group.Server, group.Channel, c.Cn115ServerNo, c.Cn115ChannelNo) || !group.Invitations.TryGetValue((account, character), out var value) || now >= value || !group.Members.All(m => RecruitingSeat(group, m)) || group.Members.Count >= group.Limits.Members || Contains(account, character))
			{
				throw new InvalidDataException("Missing current raid invitation, identity or capacity");
			}
			RequireRecruiting(group);
			byte seat = checked((byte)Enumerable.Range(0, group.Limits.Members).First((int i) => group.Members.All((Member m) => m.Seat != i)));
			group.Members.Add(new Member(account, character, seat, 0, c));
			group.Invitations.Remove((account, character));
			group.Revision++;
			Snapshot durableR171 = group.Capture();
			DurableMutationR171?.Invoke(group.Key, durableR171);
			return durableR171;
		}
	}

	public Snapshot AssignParty(GameConnectionState actor, uint target, uint party)
	{
		using (gate.EnterScope())
		{
			Group group = Required(actor);
			RequireRecruiting(group);
			int num = group.Members.FindIndex((Member m) => m.Character == target);
			bool flag = num < 0 || party > group.Limits.Parties || !group.Members.All(m => RecruitingSeat(group, m));
			if (!flag)
			{
				bool flag2 = actor.Session.SelectedCharacterId != group.Leader;
				if (flag2)
				{
					bool flag3 = !Owns(group.Members[num], actor);
					if (!flag3)
					{
						byte party2 = group.Members[num].Party;
						bool flag4 = (uint)party2 <= 1u;
						flag3 = !flag4;
					}
					flag2 = flag3 || party != 1;
				}
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Raid formation is not owned by this leader or joining member");
			}
			Member member = group.Members[num];
			if (party != 0 && Enumerable.Count(group.Members, (Member m) => m.Party == party && m.Character != member.Character) >= group.Limits.PartyMembers)
			{
				throw new InvalidDataException("Raid party is full");
			}
			byte b = (byte)((group.Limits.Prey && party != 0) ? ((member.Party == party && member.PreySlot != 0) ? member.PreySlot : checked(from s in Enumerable.Range((int)party * 10 + 1, @group.Limits.PartyMembers)
				select (byte)s).First((byte s) => group.Members.All((Member m) => m.Character == target || m.PreySlot != s))) : 0);
			if (member.Party != party || member.PreySlot != b)
			{
				group.Members[num] = member with
				{
					Party = checked((byte)party),
					PreySlot = b
				};
				group.Revision++;
			}
			Snapshot durableR171 = group.Capture();
			DurableMutationR171?.Invoke(group.Key, durableR171);
			return durableR171;
		}
	}

	public Snapshot AssignPrey(GameConnectionState actor, uint target, uint slot)
	{
		using (gate.EnterScope())
		{
			Group obj = Required(actor);
			RequireRecruiting(obj);
			bool flag = !obj.Limits.Prey;
			if (!flag)
			{
				bool flag2 = slot != 0;
				if (flag2)
				{
					bool flag3 = slot / 10 < 1 || slot / 10 > obj.Limits.Parties;
					if (!flag3)
					{
						uint num = slot % 10;
						bool flag4 = ((num < 1 || num > 4) ? true : false);
						flag3 = flag4;
					}
					flag2 = flag3;
				}
				flag = flag2;
			}
			if (flag || (slot != 0 && obj.Members.Any((Member m) => m.Character != target && m.PreySlot == slot)))
			{
				throw new InvalidDataException("Prey formation slot is unavailable");
			}
			AssignParty(actor, target, slot / 10);
			int index = obj.Members.FindIndex((Member m) => m.Character == target);
			if (obj.Members[index].PreySlot != slot)
			{
				obj.Members[index] = obj.Members[index] with
				{
					PreySlot = checked((byte)slot)
				};
				obj.Revision++;
			}
			Snapshot durableR171 = obj.Capture();
			DurableMutationR171?.Invoke(obj.Key, durableR171);
			return durableR171;
		}
	}

	public Departure Leave(GameConnectionState c)
	{
		using (gate.EnterScope())
		{
			Group obj = Required(c);
			RequireRecruiting(obj);
			Snapshot before = obj.Capture();
			obj.Members.RemoveAll((Member m) => Owns(m, c));
			obj.Invitations.Clear();
			obj.Revision++;
			Snapshot? afterR171 = AfterDeparture(obj);
			DurableMutationR171?.Invoke(before.Key, afterR171);
			return new Departure(before, afterR171);
		}
	}

	public Snapshot BindRun(GameConnectionState c, string runId)
	{
		using (gate.EnterScope())
		{
			Group obj = Required(c);
			RequireLeader(obj, c);
			if (string.IsNullOrWhiteSpace(runId) || (obj.RunId != null && obj.RunId != runId) || obj.Members.Any(m => !RecruitingSeat(obj, m)))
			{
				throw new InvalidDataException("Raid run cannot own stale members");
			}
			if (obj.RunId == null)
			{
				obj.RunId = runId;
				obj.NativeState = 1;
				obj.NativePhase = -1;
				obj.Revision++;
				obj.Invitations.Clear();
			}
			Snapshot durableR171 = obj.Capture();
			DurableMutationR171?.Invoke(obj.Key, durableR171);
			return durableR171;
		}
	}

	public Departure[] RemoveStaleRecruitments(DateTimeOffset now)
	{
		using (gate.EnterScope())
		{
			List<Departure> list = new List<Departure>();
			Group[] array = groups.Values.ToArray();
			foreach (Group obj in array)
			{
				(long, long)[] array2 = (from p in obj.Invitations
					where now >= p.Value
					select p.Key).ToArray();
				foreach ((long, long) key in array2)
				{
					obj.Invitations.Remove(key);
				}
				if (obj.RunId == null)
				{
					Snapshot before = obj.Capture();
					if (PruneRecruitmentR171(obj, now))
					{
						obj.Revision++;
						obj.Invitations.Clear();
						list.Add(new Departure(before, AfterDeparture(obj)));
					}
				}
			}
			(long, long, ushort)[] array3 = (from p in receipts
				where !groups.ContainsKey(p.Value.Key)
				select p.Key).ToArray();
			foreach ((long, long, ushort) key2 in array3)
			{
				receipts.Remove(key2);
			}
			foreach (Departure departure in list)
			{
				DurableMutationR171?.Invoke(departure.Before.Key, departure.After);
			}
			return list.ToArray();
		}
	}

	private Snapshot? AfterDeparture(Group group)
	{
		if (group.Members.Count == 0)
		{
			groups.Remove(group.Key);
			return null;
		}
		if (group.Members.All((Member m) => m.Character != group.Leader))
		{
			group.Leader = group.Members.MinBy((Member m) => m.Seat).Character;
		}
		return group.Capture();
	}

	private uint Allocate(byte server, byte channel)
	{
		for (int i = 0; i < 65534; i++)
		{
			ushort local = ReserveRaidId?.Invoke(server, channel) ?? nextId;
			nextId = (ushort)((nextId == 65534) ? 1 : ((ushort)(nextId + 1)));
			uint num = RaidRosterCn115.MakeKey(local, server, channel);
			if (!groups.ContainsKey(num))
			{
				return num;
			}
		}
		throw new InvalidDataException("Raid keys exhausted");
	}

	private Group Required(GameConnectionState c)
	{
		return groups.Values.SingleOrDefault((Group g) => g.Members.Any((Member m) => Owns(m, c))) ?? throw new InvalidDataException("No raid owned by this connection");
	}

	private static void RequireRecruiting(Group group)
	{
		if (group.RunId != null)
		{
			throw new InvalidDataException("Paid raid state requires a durable mutation");
		}
	}

	private static void RequireLeader(Group group, GameConnectionState c)
	{
		if (!group.Members.Any((Member m) => m.Character == group.Leader && Owns(m, c)))
		{
			throw new InvalidDataException("Raid leader required");
		}
	}

	private static bool Owns(Member m, GameConnectionState? c)
	{
		return m.Connection == c && m.Current;
	}

	private static void Identity(GameConnectionState c, out long account, out long character)
	{
		account = c.Session.AccountId ?? (-1);
		character = c.Session.SelectedCharacterId.GetValueOrDefault();
		bool flag = c.StreamBroken || c.Disconnected.IsCancellationRequested || c.Session.State != SessionState.CharacterSelected || account < 0;
		if (!flag)
		{
			long num = character;
			bool flag2 = ((num <= 0 || num >= 65535) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Authenticated current raid member required");
		}
	}

	private static RaidCommandCn115.CreateRequest Copy(RaidCommandCn115.CreateRequest request)
	{
		return request with
		{
			Title = request.Title.ToArray(),
			NativeOptions = request.NativeOptions.ToArray()
		};
	}

	public Snapshot? ReturnToRecruitment(RaidRun run)
	{
		if (run.State != RaidRun.Status.Closed)
		{
			throw new InvalidDataException("An open paid raid cannot return to recruitment");
		}
		using (gate.EnterScope())
		{
			Group obj = groups.Values.Single((Group g) => g.RunId == run.Id.ToString("N"));
			obj.Members.RemoveAll((Member m) => !RecruitingSeat(obj, m) || run.Find(m.Character).Expired || run.Released.Contains(m.Character));
			if (obj.Members.Count == 0)
			{
				groups.Remove(obj.Key);
				DurableMutationR171?.Invoke(obj.Key, null);
				return null;
			}
			obj.RunId = null;
			// Legacy runs also close their recruitment record on bind.
			obj.LobbyR171 = Guid.NewGuid();
			obj.NativeState = 0;
			obj.NativePhase = -1;
			obj.Revision++;
			for (int num = 0; num < obj.Members.Count; num++)
			{
				obj.Members[num] = obj.Members[num] with
				{
					RecoveryUntil = null,
					Retries = Array.Empty<ModernRaidRun.RetryTimer>(),
					Sanity = null
				};
			}
			obj.Leader = (obj.Members.Any((Member m) => m.Character == run.Leader) ? run.Leader : obj.Members.OrderBy((Member m) => m.Seat).First().Character);
			Snapshot durableR171 = obj.Capture();
			DurableMutationR171?.Invoke(obj.Key, durableR171);
			return durableR171;
		}
	}

	public void SetLegacyPreparing(uint key, long revision, bool preparing)
	{
		using (gate.EnterScope())
		{
			if (groups.TryGetValue(key, out Group value) && value.RunId == null && (!preparing || value.Revision == revision))
			{
				value.NativeState = (preparing ? ((byte)1) : ((byte)0));
				value.NativePhase = -1;
				DurableMutationR171?.Invoke(value.Key, value.Capture());
			}
		}
	}

	public Snapshot RestoreRun(RaidRun run)
	{
		using (gate.EnterScope())
		{
			RaidRun.RecruitmentState saved = run.Recruitment ?? throw new InvalidDataException("Legacy run has no recruitment");
			string text = run.Id.ToString("N");
			if (groups.TryGetValue(saved.Key, out Group value))
			{
				if (value.RunId != text)
				{
					throw new InvalidDataException("Recovered legacy key belongs to another run");
				}
				return SynchronizeRun(run);
			}
			if (run.State == RaidRun.Status.Closed || run.Members.Any((RaidRun.Member m) => !run.Released.Contains(m.Character) && Contains(m.Account, m.Character)))
			{
				throw new InvalidDataException("Recovered legacy owners already belong to another group");
			}
			Limits limits = new Limits(run.IsSolo ? 1 : run.Pvf.Integer("raid member max"), run.IsSolo ? 1 : run.Rules.MaximumParties, run.IsSolo ? 1 : 4)
			{
				Prey = run.Pvf.IsPrey
			};
			Group obj = new Group(saved.Key, saved.Server, saved.Channel, run.Leader, limits, saved.Options)
			{
				RunId = text
			};
			obj.Members.AddRange(from m in run.Members
				where !run.Released.Contains(m.Character)
				select new Member(m.Account, m.Character, saved.Seats[m.Character], m.Party, null)
				{
					PreySlot = m.PreySlot
				});
			groups.Add(obj.Key, obj);
			return SynchronizeRun(run);
		}
	}

	public Snapshot SynchronizeRun(RaidRun run)
	{
		using (gate.EnterScope())
		{
			Group obj = groups.Values.SingleOrDefault((Group g) => g.RunId == run.Id.ToString("N")) ?? throw new InvalidDataException("Unknown legacy raid run");
			if (obj.Members.RemoveAll((Member m) => run.Released.Contains(m.Character)) > 0)
			{
				obj.Revision++;
			}
			byte b;
			switch (run.State)
			{
			case RaidRun.Status.Recruiting:
				b = 0;
				break;
			case RaidRun.Status.Preparing:
				b = 1;
				break;
			case RaidRun.Status.Fighting:
				b = 2;
				break;
			case RaidRun.Status.PhaseResult:
			case RaidRun.Status.Failed:
				b = 3;
				break;
			case RaidRun.Status.Intermission:
				b = 5;
				break;
			case RaidRun.Status.Succeeded:
				b = 6;
				break;
			default:
				b = 0;
				break;
			}
			byte b2 = b;
			sbyte b3 = checked((sbyte)run.PhaseIndex);
			if (obj.Leader != run.Leader || obj.NativeState != b2 || obj.NativePhase != b3)
			{
				obj.Leader = run.Leader;
				obj.NativeState = b2;
				obj.NativePhase = b3;
				obj.Revision++;
			}
			for (int num = 0; num < obj.Members.Count; num++)
			{
				Member member = obj.Members[num];
				RaidRun.Member member2 = run.Find(member.Character) ?? throw new InvalidDataException("Legacy roster lost an owner");
				DateTimeOffset? dateTimeOffset = ((member2.RetryAfter == default(DateTimeOffset)) ? ((DateTimeOffset?)null) : new DateTimeOffset?(member2.RetryAfter));
				ModernRaidRun.RetryTimer[] array = (from p in member2.GroupRetryAfter
					orderby p.Key
					select new ModernRaidRun.RetryTimer(p.Key, p.Value)).ToArray();
				OzmaSanity.Actor actor = run.Sanity?.Actors.GetValueOrDefault(member2.Character);
				if (member.Party == member2.Party && member.PreySlot == member2.PreySlot)
				{
					DateTimeOffset? recoveryUntil = member.RecoveryUntil;
					DateTimeOffset? dateTimeOffset2 = dateTimeOffset;
					if (recoveryUntil.HasValue == dateTimeOffset2.HasValue && (!recoveryUntil.HasValue || recoveryUntil.GetValueOrDefault() == dateTimeOffset2.GetValueOrDefault()) && member.Retries.SequenceEqual(array) && member.Sanity == actor)
					{
						continue;
					}
				}
				obj.Members[num] = member with
				{
					Party = member2.Party,
					PreySlot = member2.PreySlot,
					RecoveryUntil = dateTimeOffset,
					Retries = array,
					Sanity = actor
				};
				obj.Revision++;
			}
			return obj.Capture();
		}
	}
}
