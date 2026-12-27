using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class SpiritHeavenRun
{
	public enum RunState
	{
		Ready,
		Fighting,
		Suspended,
		Succeeded,
		Complete,
		Abandoned
	}

	public sealed record ReturnTown(uint Town, uint Area, ushort X, ushort Y);

	public sealed record Checkpoint(Guid Id, SpecialDungeonOwner Owner, ReturnTown Town, byte Server, byte Channel, int DisconnectSeconds, long Connection, long Attempt, long ActorAttempt, int ActorStart, int ActorNext, RunState State, DateTimeOffset? StartedAt, DateTimeOffset? DisconnectedAt, bool Dead, int LifeGeneration, int Revives, ushort LifeX, ushort LifeY, bool Claimed, SpiritHeavenEncounter.Checkpoint Battle);

	public Guid Id { get; private set; } = Guid.NewGuid();

	public SpecialDungeonOwner Owner { get; }

	public ReturnTown Town { get; }

	public byte Server { get; }

	public byte Channel { get; }

	public int DisconnectSeconds { get; }

	public long Connection { get; private set; }

	public long Attempt { get; private set; }

	public long ActorAttempt { get; private set; }

	public int ActorStart { get; private set; }

	public int ActorNext { get; private set; }

	public RunState State { get; private set; }

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? DisconnectedAt { get; private set; }

	public bool Dead { get; private set; }

	public int LifeGeneration { get; private set; }

	public int Revives { get; private set; }

	public ushort LifeX { get; private set; }

	public ushort LifeY { get; private set; }

	public bool Claimed { get; private set; }

	public bool Closed
	{
		get
		{
			RunState state = State;
			if ((uint)(state - 4) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public SpiritHeavenEncounter Battle { get; private set; }

	public SemiraidEncounter Encounter => Battle.Battle;

	public SpiritHeavenRun(PvfSpiritHeavenCatalog rules, SpiritHeavenScene scene, SpecialDungeonOwner owner, long connection, ReturnTown town, byte server, byte channel, int disconnectSeconds)
	{
		Owner = owner;
		Connection = connection;
		Town = town;
		Server = server;
		Channel = channel;
		DisconnectSeconds = disconnectSeconds;
		Battle = new SpiritHeavenEncounter(rules, scene);
		bool flag = owner.Account < 0;
		if (!flag)
		{
			long character = owner.Character;
			flag = ((character <= 0 || character > 65535) ? true : false);
		}
		if (flag || connection <= 0 || town.Town == 0 || town.Area == 255 || disconnectSeconds <= 0)
		{
			throw Bad("entry");
		}
	}

	public bool Owns(SpecialDungeonOwner owner, long connection)
	{
		if (!Closed && Owner == owner && Connection == connection && connection > 0)
		{
			return !DisconnectedAt.HasValue;
		}
		return false;
	}

	private bool Fighting(long connection, long attempt)
	{
		if (State == RunState.Fighting && !Dead && Attempt == attempt)
		{
			return Owns(Owner, connection);
		}
		return false;
	}

	public bool Start(long connection, DateTimeOffset now)
	{
		if (State != RunState.Ready || !Owns(Owner, connection))
		{
			return false;
		}
		StartedAt = now;
		Attempt = 1L;
		State = RunState.Fighting;
		return true;
	}

	public bool ReserveActors(int first)
	{
		int num = Encounter.Scene.Profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || ActorAttempt == Attempt || first < ActorNext || first <= Owner.Character || first > 65535 - num + 1)
		{
			return false;
		}
		ActorAttempt = Attempt;
		ActorStart = first;
		ActorNext = first + num;
		return true;
	}

	public bool Load(long connection, long attempt, DateTimeOffset now)
	{
		if (Fighting(connection, attempt))
		{
			return Battle.Load(now);
		}
		return false;
	}

	public bool Kill(long connection, long attempt, int room, int slot, uint monster, DateTimeOffset now)
	{
		if (Fighting(connection, attempt))
		{
			return Battle.Kill(room, slot, monster, now);
		}
		return false;
	}

	public bool Move(long connection, long attempt, int x, int y, DateTimeOffset now)
	{
		if (Fighting(connection, attempt))
		{
			return Battle.Move(x, y, now);
		}
		return false;
	}

	public bool Pickup(long connection, long attempt, uint passive, DateTimeOffset now)
	{
		if (Fighting(connection, attempt))
		{
			return Battle.Pickup(passive, now);
		}
		return false;
	}

	public bool Finish(DateTimeOffset now)
	{
		RunState state = State;
		bool flag = (uint)(state - 1) <= 1u;
		if (!flag || !Battle.Complete(now))
		{
			return false;
		}
		State = RunState.Succeeded;
		return true;
	}

	public bool Claim()
	{
		if (State != RunState.Succeeded || Claimed)
		{
			return false;
		}
		Claimed = true;
		return true;
	}

	public bool Exit(long connection)
	{
		if (State != RunState.Succeeded || !Claimed || !Owns(Owner, connection))
		{
			return false;
		}
		State = RunState.Complete;
		return true;
	}

	public bool Abandon(long connection)
	{
		bool flag = !Owns(Owner, connection);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)state <= 2u;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		State = RunState.Abandoned;
		return true;
	}

	public bool Die(long connection, long attempt, int generation, ushort x, ushort y)
	{
		if (!Fighting(connection, attempt) || generation != LifeGeneration + 1)
		{
			return false;
		}
		Dead = true;
		LifeGeneration = generation;
		LifeX = x;
		LifeY = y;
		return true;
	}

	public bool Revive(long connection, long attempt, int generation)
	{
		if (State != RunState.Fighting || !Owns(Owner, connection) || Attempt != attempt || !Dead || generation != LifeGeneration || Encounter.Current.CanRebirth == false)
		{
			return false;
		}
		Dead = false;
		Revives++;
		return true;
	}

	public bool Disconnect(long connection, DateTimeOffset now)
	{
		if (!Owns(Owner, connection))
		{
			return false;
		}
		Connection = 0L;
		DisconnectedAt = now;
		if (State == RunState.Fighting)
		{
			State = RunState.Suspended;
		}
		return true;
	}

	public bool Reconnect(SpecialDungeonOwner owner, long connection, DateTimeOffset now)
	{
		if (Closed || owner != Owner || connection <= 0 || (Connection != 0L && Connection != connection))
		{
			return false;
		}
		if (State != RunState.Succeeded && Expire(now))
		{
			return false;
		}
		if (DisconnectedAt.HasValue && StartedAt.HasValue)
		{
			Attempt++;
		}
		Connection = connection;
		DisconnectedAt = null;
		if (State == RunState.Suspended)
		{
			State = RunState.Fighting;
		}
		return true;
	}

	public bool Expire(DateTimeOffset now)
	{
		if (Closed)
		{
			return false;
		}
		DateTimeOffset? disconnectedAt = DisconnectedAt;
		if (!disconnectedAt.HasValue || now < disconnectedAt.GetValueOrDefault().AddSeconds(DisconnectSeconds))
		{
			return false;
		}
		if (State == RunState.Succeeded && Claimed)
		{
			State = RunState.Complete;
			return true;
		}
		if (!Battle.LoadedAt.HasValue)
		{
			State = RunState.Abandoned;
			return true;
		}
		return false;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, Owner, Town, Server, Channel, DisconnectSeconds, Connection, Attempt, ActorAttempt, ActorStart, ActorNext, State, StartedAt, DisconnectedAt, Dead, LifeGeneration, Revives, LifeX, LifeY, Claimed, Battle.Capture());
	}

	public static SpiritHeavenRun Restore(PvfSpiritHeavenCatalog rules, Checkpoint saved, DateTimeOffset now, bool disconnect = true)
	{
		SpiritHeavenRun spiritHeavenRun = new SpiritHeavenRun(rules, saved.Battle.Plan, saved.Owner, Math.Max(1L, saved.Connection), saved.Town, saved.Server, saved.Channel, saved.DisconnectSeconds)
		{
			Battle = SpiritHeavenEncounter.Restore(rules, saved.Battle)
		};
		RunState state = saved.State;
		bool flag = (uint)(state - 3) <= 1u;
		bool flag2 = flag;
		int num = spiritHeavenRun.Encounter.Scene.Profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		flag = saved.Id == Guid.Empty || !Enum.IsDefined(saved.State) || saved.Connection < 0 || saved.Connection == 0 != saved.DisconnectedAt.HasValue || saved.Attempt < 0 || saved.StartedAt.HasValue != saved.Attempt > 0 || flag2 != spiritHeavenRun.Battle.Completed || (saved.State == RunState.Ready && saved.StartedAt.HasValue);
		if (!flag)
		{
			state = saved.State;
			bool flag3 = (uint)(state - 1) <= 1u;
			flag = flag3 && !saved.StartedAt.HasValue;
		}
		if (!flag)
		{
			DateTimeOffset? loadedAt = spiritHeavenRun.Battle.LoadedAt;
			if (!loadedAt.HasValue)
			{
				goto IL_01ea;
			}
			DateTimeOffset valueOrDefault = loadedAt.GetValueOrDefault();
			if (saved.StartedAt.HasValue)
			{
				DateTimeOffset value = valueOrDefault;
				loadedAt = saved.StartedAt;
				if (!(value < loadedAt))
				{
					goto IL_01ea;
				}
			}
		}
		goto IL_02c3;
		IL_01ea:
		if (saved.ActorAttempt >= 0 && saved.ActorAttempt <= saved.Attempt && (saved.ActorAttempt != 0L || (saved.ActorStart == 0 && saved.ActorNext == 0)) && (saved.ActorAttempt <= 0 || (saved.ActorStart > saved.Owner.Character && saved.ActorNext == saved.ActorStart + num && saved.ActorNext <= 65536)) && saved.LifeGeneration >= 0 && saved.Revives >= 0 && saved.Revives <= saved.LifeGeneration && (!saved.Dead || saved.Revives < saved.LifeGeneration) && (!saved.Claimed || flag2) && (saved.State != RunState.Complete || saved.Claimed) && (saved.State != RunState.Ready || saved.LifeGeneration == 0))
		{
			spiritHeavenRun.Id = saved.Id;
			spiritHeavenRun.Connection = saved.Connection;
			spiritHeavenRun.Attempt = saved.Attempt;
			spiritHeavenRun.ActorAttempt = saved.ActorAttempt;
			spiritHeavenRun.ActorStart = saved.ActorStart;
			spiritHeavenRun.ActorNext = saved.ActorNext;
			spiritHeavenRun.State = saved.State;
			spiritHeavenRun.StartedAt = saved.StartedAt;
			spiritHeavenRun.DisconnectedAt = saved.DisconnectedAt;
			spiritHeavenRun.Dead = saved.Dead;
			spiritHeavenRun.LifeGeneration = saved.LifeGeneration;
			spiritHeavenRun.Revives = saved.Revives;
			spiritHeavenRun.LifeX = saved.LifeX;
			spiritHeavenRun.LifeY = saved.LifeY;
			spiritHeavenRun.Claimed = saved.Claimed;
			if (disconnect && !spiritHeavenRun.Closed && spiritHeavenRun.Connection > 0)
			{
				spiritHeavenRun.Disconnect(spiritHeavenRun.Connection, now);
			}
			return spiritHeavenRun;
		}
		goto IL_02c3;
		IL_02c3:
		throw Bad("checkpoint");
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Spirit Heaven run " + reason);
	}
}
