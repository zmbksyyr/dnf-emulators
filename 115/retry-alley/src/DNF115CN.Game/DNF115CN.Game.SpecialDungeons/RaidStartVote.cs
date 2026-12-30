using System;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class RaidStartVote
{
	public sealed record Member(long Account, long Character, long Connection, byte Party);

	public enum VoteState
	{
		Pending,
		Approved,
		Rejected,
		Cancelled,
		Expired
	}

	private readonly Member[] roster;

	private readonly Dictionary<long, bool> ballots = new Dictionary<long, bool>();

	public Guid Id { get; } = Guid.NewGuid();

	public long Revision { get; }

	public long Leader { get; }

	public byte Mode { get; }

	public DateTimeOffset Deadline { get; }

	public VoteState State { get; private set; }

	public IReadOnlyList<Member> Members => roster.ToArray();

	public IReadOnlyDictionary<long, bool> Ballots => new Dictionary<long, bool>(ballots);

	public RaidStartVote(long revision, long leader, IReadOnlyList<Member> members, byte mode, DateTimeOffset now, TimeSpan lifetime)
	{
		int count = members.Count;
		if (((count < 1 || count > 20) ? true : false) || members.Any(delegate(Member m)
		{
			bool flag = m.Account < 0;
			if (!flag)
			{
				long character = m.Character;
				bool flag2 = ((character <= 0 || character >= 65535) ? true : false);
				flag = flag2;
			}
			return flag || m.Connection <= 0;
		}) || members.Select((Member m) => m.Account).Distinct().Count() != members.Count || members.Select((Member m) => m.Character).Distinct().Count() != members.Count || members.Select((Member m) => m.Connection).Distinct().Count() != members.Count || !members.Any((Member m) => m.Character == leader) || lifetime <= TimeSpan.Zero)
		{
			throw new ArgumentException("Invalid raid start ballot");
		}
		roster = members.ToArray();
		Revision = revision;
		Leader = leader;
		Mode = mode;
		Deadline = now + lifetime;
		ballots.Add(leader, value: true);
		State = ((roster.Length == 1) ? VoteState.Approved : VoteState.Pending);
	}

	public bool Matches(long revision, long leader, IReadOnlyList<Member> current)
	{
		if (revision == Revision && leader == Leader && current.Count == roster.Length)
		{
			return current.ToHashSet().SetEquals(roster);
		}
		return false;
	}

	public void Reconcile(long revision, long leader, IReadOnlyList<Member> current, DateTimeOffset now)
	{
		VoteState state = State;
		if ((uint)state <= 1u)
		{
			if (!Matches(revision, leader, current))
			{
				State = VoteState.Cancelled;
			}
			else if (State == VoteState.Pending && now >= Deadline)
			{
				State = VoteState.Expired;
			}
		}
	}

	public bool Cast(Member member, bool agree, DateTimeOffset now)
	{
		if (!roster.Contains(member))
		{
			return false;
		}
		if (State == VoteState.Pending && now >= Deadline)
		{
			State = VoteState.Expired;
		}
		if (ballots.TryGetValue(member.Character, out var value))
		{
			return value == agree;
		}
		if (State != VoteState.Pending)
		{
			return false;
		}
		ballots.Add(member.Character, agree);
		if (!agree)
		{
			State = VoteState.Rejected;
		}
		else if (ballots.Count == roster.Length)
		{
			State = VoteState.Approved;
		}
		return true;
	}

	public void Cancel()
	{
		VoteState state = State;
		if ((uint)state <= 1u)
		{
			State = VoteState.Cancelled;
		}
	}
}
