using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class InflorescenceRun
{
	public enum RunState
	{
		Ready,
		Exploring,
		Finished,
		Complete,
		Cancelled
	}

	public enum Outcome
	{
		None,
		Cleared,
		GaveUp,
		Expired,
		Left,
		Disconnected
	}

	public enum Role
	{
		Clear,
		Boss,
		Final
	}

	public sealed record ReturnTown(uint Town, uint Area, ushort X, ushort Y);

	public sealed record Actor(int Sequence, int Monster, Role Role, bool Dead);

	public sealed record Grant(int Move, int Node, int Box, PvfInflorescenceCatalog.Award[] Items);

	public sealed record Checkpoint(Guid Id, SpecialDungeonOwner Owner, ReturnTown Town, byte Server, byte Channel, uint Seed, int DisconnectSeconds, long Connection, long Generation, bool Loaded, int LastSequence, RunState State, DateTimeOffset? StartedAt, DateTimeOffset? DisconnectedAt, int Node, int Level, bool NodeCleared, int Moves, int[] Next, int[] Path, Actor[] Actors, Grant[] Grants, Outcome Finished, DateTimeOffset? FinishedAt, bool ExitRequested, bool Dead, int LifeGeneration, int Revives, ushort LifeX, ushort LifeY);

	private readonly PvfInflorescenceCatalog rules;

	private int[] next = Array.Empty<int>();

	private int[] path = new int[8];

	private Actor[] actors = Array.Empty<Actor>();

	private readonly List<Grant> grants = new List<Grant>();

	public Guid Id { get; private set; } = Guid.NewGuid();

	public SpecialDungeonOwner Owner { get; }

	public ReturnTown Town { get; }

	public byte Server { get; }

	public byte Channel { get; }

	public uint Seed { get; }

	public int DisconnectSeconds { get; }

	public long Connection { get; private set; }

	public long Generation { get; private set; }

	public bool Loaded { get; private set; }

	public int LastSequence { get; private set; }

	public RunState State { get; private set; }

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? DisconnectedAt { get; private set; }

	public int Node { get; private set; }

	public int Level { get; private set; }

	public bool NodeCleared { get; private set; }

	public int Moves { get; private set; }

	public IReadOnlyList<int> Next => next;

	public IReadOnlyList<int> Path => path;

	public IReadOnlyList<Actor> Actors => actors;

	public IReadOnlyList<Grant> Grants => grants;

	public Outcome Finished { get; private set; }

	public DateTimeOffset? FinishedAt { get; private set; }

	public bool ExitRequested { get; private set; }

	public bool Dead { get; private set; }

	public int LifeGeneration { get; private set; }

	public int Revives { get; private set; }

	public ushort LifeX { get; private set; }

	public ushort LifeY { get; private set; }

	public bool Closed
	{
		get
		{
			RunState state = State;
			if ((uint)(state - 3) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public PvfInflorescenceCatalog.Node Current => rules.Nodes[Node];

	public PvfInflorescenceCatalog.Award[] Rewards => (from a in grants.SelectMany((Grant g) => g.Items)
		group a by a.Item into g
		select new PvfInflorescenceCatalog.Award(g.Key, g.Sum((PvfInflorescenceCatalog.Award a) => a.Count))).ToArray();

	public InfiniteInflorescenceCn115.Status Status
	{
		get
		{
			if (!NodeCleared || Node == rules.StartNode)
			{
				return InfiniteInflorescenceCn115.Status.Fighting;
			}
			return InfiniteInflorescenceCn115.Status.Cleared;
		}
	}

	public InflorescenceRun(PvfInflorescenceCatalog rules, SpecialDungeonOwner owner, long connection, ReturnTown town, byte server, byte channel, uint seed, int disconnectSeconds)
	{
		this.rules = rules;
		Owner = owner;
		Connection = connection;
		Town = town;
		Server = server;
		Channel = channel;
		Seed = seed;
		DisconnectSeconds = disconnectSeconds;
		Node = rules.StartNode;
		bool flag = owner.Account < 0;
		if (!flag)
		{
			long character = owner.Character;
			flag = ((character <= 0 || character > 65535) ? true : false);
		}
		if (flag || connection <= 0 || town.Town == 0 || disconnectSeconds <= 0)
		{
			throw Bad("entry");
		}
	}

	public static Random Random(uint seed, string scope)
	{
		return new Random(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"inflorescence:{seed}:{scope}"))));
	}

	public bool Owns(SpecialDungeonOwner owner, long connection)
	{
		if (!Closed && owner == Owner && connection > 0)
		{
			return Connection == connection;
		}
		return false;
	}

	private bool Active(long connection, long generation)
	{
		if (Owns(Owner, connection) && Generation == generation)
		{
			return Loaded;
		}
		return false;
	}

	public uint Elapsed(DateTimeOffset now)
	{
		DateTimeOffset? startedAt = StartedAt;
		if (startedAt.HasValue)
		{
			DateTimeOffset valueOrDefault = startedAt.GetValueOrDefault();
			return (uint)Math.Clamp((long)((FinishedAt ?? now) - valueOrDefault).TotalMilliseconds, 0L, rules.TimeLimitMilliseconds);
		}
		return 0u;
	}

	public bool TimedOut(DateTimeOffset now)
	{
		if (State == RunState.Exploring)
		{
			DateTimeOffset? startedAt = StartedAt;
			if (startedAt.HasValue)
			{
				return now >= startedAt.GetValueOrDefault().AddMilliseconds(rules.TimeLimitMilliseconds);
			}
		}
		return false;
	}

	public bool DisconnectExpired(DateTimeOffset now)
	{
		if (!Closed)
		{
			DateTimeOffset? disconnectedAt = DisconnectedAt;
			if (disconnectedAt.HasValue)
			{
				return now >= disconnectedAt.GetValueOrDefault().AddSeconds(DisconnectSeconds);
			}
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
		Generation++;
		State = RunState.Exploring;
		Node = rules.StartNode;
		Level = 0;
		NodeCleared = true;
		path = new int[8];
		path[0] = Node;
		next = Links(rules.Start);
		return true;
	}

	public bool CancelReady()
	{
		if (State != RunState.Ready)
		{
			return false;
		}
		State = RunState.Cancelled;
		return true;
	}

	public bool Load(long connection, long generation)
	{
		if (!Owns(Owner, connection) || generation != Generation || State == RunState.Ready || Loaded)
		{
			return false;
		}
		Loaded = true;
		return true;
	}

	private int[] Links(PvfInflorescenceCatalog.Node from)
	{
		Random random = Random(Seed, $"links:{Moves}:{from.Index}");
		List<int> result = new List<int>();
		for (int i = 0; i < from.Links.Length; i++)
		{
			if (i > 0 && random.Next(10000) >= rules.LinkRate(from.Level))
			{
				continue;
			}
			int num = from.Links[i];
			if (num == rules.RandomNode)
			{
				PvfInflorescenceCatalog.Node[] array = (from n in rules.Nodes.Values.Where(delegate(PvfInflorescenceCatalog.Node n)
					{
						bool flag = n.Level == @from.Level + 1;
						if (flag)
						{
							PvfInflorescenceCatalog.NodeType type = n.Type;
							bool flag2 = ((type == PvfInflorescenceCatalog.NodeType.Start || type == PvfInflorescenceCatalog.NodeType.Hidden) ? true : false);
							flag = !flag2;
						}
						return flag && !result.Contains(n.Index);
					})
					orderby n.Index
					select n).ToArray();
				PvfInflorescenceCatalog.Node[] array2 = array.Where((PvfInflorescenceCatalog.Node n) => !from.Links.Contains(n.Index)).ToArray();
				if (array2.Length == 0)
				{
					array2 = array;
				}
				if (array2.Length == 0)
				{
					continue;
				}
				num = array2[random.Next(array2.Length)].Index;
			}
			if (!result.Contains(num))
			{
				result.Add(num);
			}
		}
		if (from.Level >= rules.HiddenMinimumLevel && from.Level <= rules.HiddenMaximumLevel)
		{
			foreach (var (item, num4) in from h in rules.HiddenRates
				where rules.Nodes[h.Key].Area == @from.Area
				orderby h.Key
				select h)
			{
				if (result.Count < 7 && random.Next(10000) < num4)
				{
					result.Add(item);
				}
			}
		}
		return result.ToArray();
	}

	public bool Move(long connection, long generation, int node, int firstSequence)
	{
		if (!Active(connection, generation) || State != RunState.Exploring || Dead || !NodeCleared || !next.Contains(node) || firstSequence <= LastSequence || firstSequence <= Owner.Character || firstSequence >= 65535)
		{
			return false;
		}
		PvfInflorescenceCatalog.Node node2 = rules.Nodes[node];
		if (node2.Type == PvfInflorescenceCatalog.NodeType.Hidden)
		{
			next = next.Where((int n) => rules.Nodes[n].Type != PvfInflorescenceCatalog.NodeType.Hidden).ToArray();
		}
		else
		{
			Level = node2.Level;
			path[Level] = node;
			next = ((node2.Type == PvfInflorescenceCatalog.NodeType.Boss) ? Array.Empty<int>() : Links(node2));
		}
		Node = node;
		NodeCleared = false;
		Moves++;
		actors = ((node2.Type != PvfInflorescenceCatalog.NodeType.Boss) ? new Actor[1]
		{
			new Actor(firstSequence, rules.ClearDummy, Role.Clear, Dead: false)
		} : new Actor[2]
		{
			new Actor(firstSequence, rules.Bosses[node2.Area].Monster, Role.Boss, Dead: false),
			new Actor(firstSequence + 1, rules.FinalDummy, Role.Final, Dead: false)
		});
		LastSequence = actors[^1].Sequence;
		return true;
	}

	public Role? Kill(long connection, long generation, int sequence, DateTimeOffset now)
	{
		if (!Active(connection, generation) || State != RunState.Exploring || Dead)
		{
			return null;
		}
		int num = Array.FindIndex(actors, (Actor a) => a.Sequence == sequence && !a.Dead);
		if (num < 0)
		{
			return null;
		}
		Actor actor = actors[num];
		actors[num] = actor with
		{
			Dead = true
		};
		if (actor.Role == Role.Boss || NodeCleared)
		{
			return actor.Role;
		}
		NodeCleared = true;
		PvfInflorescenceCatalog.Node current = Current;
		int clear = rules.BoxesOf(current).Clear;
		grants.Add(new Grant(Moves, current.Index, clear, rules.Open(clear, Random(Seed, $"box:{Moves}:{current.Index}"))));
		if (actor.Role == Role.Final)
		{
			Finish(Outcome.Cleared, now);
		}
		return actor.Role;
	}

	private void Finish(Outcome outcome, DateTimeOffset at)
	{
		State = RunState.Finished;
		Finished = outcome;
		FinishedAt = at;
	}

	public bool GiveUp(long connection, long generation, DateTimeOffset now)
	{
		if (!Active(connection, generation) || State != RunState.Exploring)
		{
			return false;
		}
		Finish(Outcome.GaveUp, now);
		return true;
	}

	public bool Expire(DateTimeOffset now)
	{
		if (!TimedOut(now))
		{
			return false;
		}
		Finish(Outcome.Expired, StartedAt.Value.AddMilliseconds(rules.TimeLimitMilliseconds));
		return true;
	}

	public bool Leave(long connection, DateTimeOffset now)
	{
		bool flag = !Owns(Owner, connection);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 1) <= 1u;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		if (State == RunState.Exploring)
		{
			Finish(Outcome.Left, now);
		}
		ExitRequested = true;
		return true;
	}

	public bool Abort(DateTimeOffset now)
	{
		if (State != RunState.Exploring || Connection != 0L)
		{
			return false;
		}
		Finish(Outcome.Disconnected, DisconnectedAt ?? now);
		ExitRequested = true;
		return true;
	}

	public bool Close()
	{
		if (State != RunState.Finished || (!ExitRequested && Connection != 0L))
		{
			return false;
		}
		State = RunState.Complete;
		return true;
	}

	public bool Disconnect(long connection, DateTimeOffset now)
	{
		if (!Owns(Owner, connection))
		{
			return false;
		}
		Connection = 0L;
		Loaded = false;
		DisconnectedAt = now;
		Generation++;
		if (State == RunState.Finished)
		{
			ExitRequested = true;
		}
		return true;
	}

	public bool Die(long connection, long generation, int lifeGeneration, ushort x, ushort y)
	{
		bool flag = !Active(connection, generation);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 1) <= 1u;
			flag = !flag2;
		}
		if (flag || Dead || lifeGeneration != LifeGeneration + 1)
		{
			return false;
		}
		Dead = true;
		LifeGeneration = lifeGeneration;
		LifeX = x;
		LifeY = y;
		return true;
	}

	public bool Revive(long connection, long generation, int lifeGeneration)
	{
		bool flag = !Active(connection, generation);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 1) <= 1u;
			flag = !flag2;
		}
		if (flag || !Dead || lifeGeneration != LifeGeneration)
		{
			return false;
		}
		Dead = false;
		Revives++;
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, Owner, Town, Server, Channel, Seed, DisconnectSeconds, Connection, Generation, Loaded, LastSequence, State, StartedAt, DisconnectedAt, Node, Level, NodeCleared, Moves, next.ToArray(), path.ToArray(), actors.ToArray(), grants.ToArray(), Finished, FinishedAt, ExitRequested, Dead, LifeGeneration, Revives, LifeX, LifeY);
	}

	public static InflorescenceRun Restore(PvfInflorescenceCatalog rules, Checkpoint saved, DateTimeOffset now, bool cold)
	{
		InflorescenceRun inflorescenceRun = new InflorescenceRun(rules, saved.Owner, Math.Max(1L, saved.Connection), saved.Town, saved.Server, saved.Channel, saved.Seed, saved.DisconnectSeconds);
		RunState state = saved.State;
		bool flag = ((state == RunState.Ready || state == RunState.Cancelled) ? true : false);
		bool flag2 = !flag || saved.StartedAt.HasValue;
		flag = saved.Id == Guid.Empty || !Enum.IsDefined(saved.State) || !Enum.IsDefined(saved.Finished) || saved.Connection < 0 || saved.Generation < 0 || saved.Connection == 0 != saved.DisconnectedAt.HasValue || (saved.Loaded && saved.Connection == 0L) || flag2 != saved.StartedAt.HasValue || (flag2 && saved.Generation == 0L) || (saved.State == RunState.Ready && saved.Moves != 0);
		if (!flag)
		{
			bool flag3 = saved.Finished == Outcome.None;
			state = saved.State;
			bool flag4 = (((uint)state <= 1u || state == RunState.Cancelled) ? true : false);
			flag = flag3 != flag4;
		}
		PvfInflorescenceCatalog.Node value = default(PvfInflorescenceCatalog.Node);
		bool flag5 = flag || !saved.FinishedAt.HasValue != (saved.Finished == Outcome.None) || (saved.ExitRequested && saved.Finished == Outcome.None) || !rules.Nodes.TryGetValue(saved.Node, out value);
		if (!flag5)
		{
			int level = saved.Level;
			bool flag4 = ((level < 0 || level > 7) ? true : false);
			flag5 = flag4;
		}
		bool flag6 = flag5 || saved.Path.Length != 8 || saved.Next.Length > 7 || saved.Next.Any((int n) => !rules.Nodes.TryGetValue(n, out PvfInflorescenceCatalog.Node value2) || value2.Type == PvfInflorescenceCatalog.NodeType.Start) || saved.Path.Any((int n) => n != 0 && !rules.Nodes.ContainsKey(n)) || (flag2 && saved.Path[0] != rules.StartNode) || (value.Type != PvfInflorescenceCatalog.NodeType.Hidden && value.Level != saved.Level) || saved.Moves < 0;
		if (!flag6)
		{
			int level = saved.LastSequence;
			bool flag4 = ((level < 0 || level > 65535) ? true : false);
			flag6 = flag4;
		}
		bool flag7 = flag6 || saved.Actors.Length > 2 || saved.Actors.Any((Actor a) => a.Sequence <= saved.Owner.Character || a.Sequence > saved.LastSequence) || saved.Actors.Select((Actor a) => a.Sequence).Distinct().Count() != saved.Actors.Length || saved.Node == rules.StartNode != (saved.Actors.Length == 0) || ((saved.Node == rules.StartNode && !saved.NodeCleared) & flag2);
		if (!flag7)
		{
			bool flag4 = saved.Actors.Any((Actor a) => a.Role == Role.Clear);
			if (flag4)
			{
				PvfInflorescenceCatalog.NodeType type = value.Type;
				bool flag3 = ((type == PvfInflorescenceCatalog.NodeType.Start || type == PvfInflorescenceCatalog.NodeType.Boss) ? true : false);
				flag4 = flag3;
			}
			flag7 = flag4;
		}
		if (flag7 || (value.Type == PvfInflorescenceCatalog.NodeType.Boss && (saved.Actors.Length != 2 || saved.Actors[0].Role != Role.Boss || saved.Actors[1].Role != Role.Final)) || saved.Finished == Outcome.Cleared != (value.Type == PvfInflorescenceCatalog.NodeType.Boss && saved.NodeCleared) || saved.LifeGeneration < 0 || saved.Revives < 0 || saved.Revives > saved.LifeGeneration || (saved.Dead && saved.LifeGeneration == 0) || saved.Grants.Length > saved.Moves || saved.Grants.Select((Grant g) => g.Move).Distinct().Count() != saved.Grants.Length || saved.Grants.Any((Grant g) => !rules.Nodes.TryGetValue(g.Node, out PvfInflorescenceCatalog.Node value2) || g.Box != rules.BoxesOf(value2).Clear || !Same(g.Items, rules.Open(g.Box, Random(saved.Seed, $"box:{g.Move}:{g.Node}")))))
		{
			throw Bad("checkpoint");
		}
		inflorescenceRun.Id = saved.Id;
		inflorescenceRun.Connection = saved.Connection;
		inflorescenceRun.Generation = saved.Generation;
		inflorescenceRun.Loaded = saved.Loaded;
		inflorescenceRun.LastSequence = saved.LastSequence;
		inflorescenceRun.State = saved.State;
		inflorescenceRun.StartedAt = saved.StartedAt;
		inflorescenceRun.DisconnectedAt = saved.DisconnectedAt;
		inflorescenceRun.Node = saved.Node;
		inflorescenceRun.Level = saved.Level;
		inflorescenceRun.NodeCleared = saved.NodeCleared;
		inflorescenceRun.Moves = saved.Moves;
		inflorescenceRun.next = saved.Next.ToArray();
		inflorescenceRun.path = saved.Path.ToArray();
		inflorescenceRun.actors = saved.Actors.ToArray();
		inflorescenceRun.grants.AddRange(saved.Grants);
		inflorescenceRun.Finished = saved.Finished;
		inflorescenceRun.FinishedAt = saved.FinishedAt;
		inflorescenceRun.ExitRequested = saved.ExitRequested;
		inflorescenceRun.Dead = saved.Dead;
		inflorescenceRun.LifeGeneration = saved.LifeGeneration;
		inflorescenceRun.Revives = saved.Revives;
		inflorescenceRun.LifeX = saved.LifeX;
		inflorescenceRun.LifeY = saved.LifeY;
		if (cold && !inflorescenceRun.Closed && inflorescenceRun.Connection > 0)
		{
			inflorescenceRun.Disconnect(inflorescenceRun.Connection, now);
		}
		return inflorescenceRun;
	}

	private static bool Same(PvfInflorescenceCatalog.Award[] a, PvfInflorescenceCatalog.Award[] b)
	{
		if (a.Length == b.Length)
		{
			return a.Zip(b).All(((PvfInflorescenceCatalog.Award First, PvfInflorescenceCatalog.Award Second) p) => p.First == p.Second);
		}
		return false;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Infinite Inflorescence run " + reason);
	}
}
