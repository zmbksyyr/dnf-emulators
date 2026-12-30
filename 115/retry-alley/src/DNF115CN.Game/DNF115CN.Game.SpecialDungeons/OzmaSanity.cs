using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class OzmaSanity(PvfRaidCatalog pvf, bool solo)
{
	public sealed record Actor(int Value, int Maximum, bool Exhausted = false)
	{
		public int EngravingBonus { get; init; }
	}

	public sealed record Recovery(DateTimeOffset Next, int Seconds, int Amount, DateTimeOffset? Until);

	public sealed record Snapshot(Dictionary<long, Actor> Actors, Recovery? Camp, Recovery? Buff, long Revision)
	{
		public Dictionary<long, DateTimeOffset> PotionCooldowns { get; init; } = new Dictionary<long, DateTimeOffset>();
	}

	private readonly Dictionary<long, Actor> _actors = new Dictionary<long, Actor>();

	private readonly Dictionary<long, DateTimeOffset> _potionCooldowns = new Dictionary<long, DateTimeOffset>();

	private Recovery? _camp;

	private Recovery? _buff;

	public long Revision { get; private set; }

	public IReadOnlyDictionary<long, Actor> Actors => _actors;

	public Actor this[long owner] => _actors[owner];

	public void Add(long owner)
	{
		if (_actors.TryAdd(owner, new Actor(pvf.Sanity("start").Single(), pvf.Sanity("start max").Single())))
		{
			Revision++;
		}
	}

	public void Remove(long owner)
	{
		if (_actors.Remove(owner))
		{
			Revision++;
		}
		_potionCooldowns.Remove(owner);
	}

	public void ConfigureEngraving(long owner, byte rank)
	{
		int num = ((rank != 0) ? pvf.SanityEngravings.Single((int[] r) => r[0] == rank)[1] : 0);
		Actor actor = _actors[owner];
		if (num < 0 || pvf.Sanity("limit expand max").Single() + num > 255)
		{
			throw new InvalidDataException("Unsupported Ozma sanity engraving.");
		}
		Set(owner, actor with
		{
			Value = actor.Value - actor.EngravingBonus + num,
			Maximum = actor.Maximum - actor.EngravingBonus + num,
			EngravingBonus = num
		});
	}

	public bool UsePotion(long owner, int amount, int cooldownMilliseconds, DateTimeOffset now)
	{
		if (!_actors.TryGetValue(owner, out Actor value) || amount <= 0 || cooldownMilliseconds <= 0 || _potionCooldowns.GetValueOrDefault(owner) > now)
		{
			return false;
		}
		Set(owner, value with
		{
			Value = (int)Math.Min(value.Maximum, (long)value.Value + (long)amount)
		});
		_potionCooldowns[owner] = now.AddMilliseconds(cooldownMilliseconds);
		Revision++;
		return true;
	}

	private void Set(long owner, Actor value)
	{
		if (_actors[owner] != value)
		{
			_actors[owner] = value;
			Revision++;
		}
	}

	public bool Spend(long owner, int value)
	{
		if (!_actors.TryGetValue(owner, out Actor value2) || value < 0 || value > value2.Value)
		{
			return false;
		}
		Set(owner, value2 with
		{
			Value = value
		});
		return true;
	}

	public void Recover(long owner, string reason)
	{
		if (_actors.TryGetValue(owner, out Actor value))
		{
			Set(owner, value with
			{
				Value = Math.Min(value.Maximum, checked(value.Value + pvf.Sanity(reason).Single()))
			});
		}
	}

	public void Enter(long owner, bool throne)
	{
		Actor actor = _actors[owner];
		Set(owner, actor with
		{
			Exhausted = false
		});
	}

	public bool CanEnter(long owner, bool throne)
	{
		if (_actors.TryGetValue(owner, out Actor value))
		{
			if (throne)
			{
				return value.Value >= pvf.Sanity("throne of the chaos enter limit").Single();
			}
			return true;
		}
		return false;
	}

	public bool EnterInnerWorld(long owner)
	{
		if (!_actors.TryGetValue(owner, out Actor value) || value.Value != 0 || (value.Exhausted && !solo))
		{
			return false;
		}
		Set(owner, value with
		{
			Exhausted = true
		});
		return true;
	}

	public bool Apply(RaidPhase.Effect effect, DateTimeOffset now)
	{
		long key;
		Actor value;
		switch (effect.Kind)
		{
		case "init sanity":
		{
			KeyValuePair<long, Actor>[] array2 = _actors.ToArray();
			foreach (KeyValuePair<long, Actor> keyValuePair in array2)
			{
				keyValuePair.Deconstruct(out key, out value);
				long owner = key;
				Actor actor = value;
				Set(owner, actor with
				{
					Value = effect.Value + actor.EngravingBonus,
					Maximum = pvf.Sanity("start max").Single() + actor.EngravingBonus,
					Exhausted = false
				});
			}
			return true;
		}
		case "set sanity max":
		{
			KeyValuePair<long, Actor>[] array2 = _actors.ToArray();
			foreach (KeyValuePair<long, Actor> keyValuePair in array2)
			{
				keyValuePair.Deconstruct(out key, out value);
				long owner3 = key;
				Actor actor3 = value;
				Set(owner3, actor3 with
				{
					Maximum = Math.Min(pvf.Sanity("limit expand max").Single() + actor3.EngravingBonus, checked(actor3.Maximum + effect.Value))
				});
			}
			return true;
		}
		case "sanity gage full recovery":
		{
			KeyValuePair<long, Actor>[] array2 = _actors.ToArray();
			foreach (KeyValuePair<long, Actor> keyValuePair in array2)
			{
				keyValuePair.Deconstruct(out key, out value);
				long owner2 = key;
				Actor actor2 = value;
				Set(owner2, actor2 with
				{
					Value = actor2.Maximum
				});
			}
			return true;
		}
		case "sanity gage recovery always":
		{
			int[] array3 = pvf.Sanity(solo ? "sanity heal buff always guide" : "sanity heal buff always");
			_camp = new Recovery(now.AddSeconds(array3[0]), array3[0], array3[1], null);
			Revision++;
			return true;
		}
		case "sanity gage recovery":
		{
			int[] array = pvf.Sanity(solo ? "sanity heal buff guide" : "sanity heal buff");
			_buff = new Recovery(now.AddSeconds(array[0]), array[0], array[1], now.AddSeconds(array[2]));
			Revision++;
			return true;
		}
		default:
			return false;
		}
	}

	public void Advance(DateTimeOffset now, IReadOnlySet<long> inDungeon)
	{
		_camp = Tick(_camp, now, (long owner) => !inDungeon.Contains(owner));
		_buff = Tick(_buff, now, (long owner) => !inDungeon.Contains(owner));
	}

	private Recovery? Tick(Recovery? recovery, DateTimeOffset now, Func<long, bool> eligible)
	{
		if ((object)recovery == null || recovery.Next > now)
		{
			return recovery;
		}
		DateTimeOffset? until = recovery.Until;
		DateTimeOffset dateTimeOffset;
		if (until.HasValue)
		{
			DateTimeOffset valueOrDefault = until.GetValueOrDefault();
			if (valueOrDefault < now)
			{
				dateTimeOffset = valueOrDefault;
				goto IL_0039;
			}
		}
		dateTimeOffset = now;
		goto IL_0039;
		IL_0039:
		DateTimeOffset dateTimeOffset2 = dateTimeOffset;
		long num = ((dateTimeOffset2 < recovery.Next) ? 0 : ((long)((dateTimeOffset2 - recovery.Next).TotalSeconds / (double)recovery.Seconds) + 1));
		KeyValuePair<long, Actor>[] array = _actors.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<long, Actor> keyValuePair = array[i];
			var (num3, actor2) = keyValuePair;
			if (eligible(num3))
			{
				Set(num3, actor2 with
				{
					Value = (int)Math.Min(actor2.Maximum, actor2.Value + num * recovery.Amount)
				});
			}
		}
		Revision++;
		until = recovery.Until;
		if (until.HasValue)
		{
			DateTimeOffset valueOrDefault2 = until.GetValueOrDefault();
			if (valueOrDefault2 <= now)
			{
				return null;
			}
		}
		return recovery with
		{
			Next = recovery.Next.AddSeconds(num * recovery.Seconds)
		};
	}

	public Snapshot Capture()
	{
		return new Snapshot(new Dictionary<long, Actor>(_actors), _camp, _buff, Revision)
		{
			PotionCooldowns = new Dictionary<long, DateTimeOffset>(_potionCooldowns)
		};
	}

	public void Restore(Snapshot snapshot, IReadOnlySet<long> owners)
	{
		int limit = pvf.Sanity("limit expand max").Single();
		if (!owners.SetEquals(snapshot.Actors.Keys) || snapshot.PotionCooldowns.Keys.Any((long k) => !owners.Contains(k)) || snapshot.Actors.Values.Any((Actor a) => a.Value < 0 || a.Value > a.Maximum || a.Maximum <= 0 || a.Maximum > limit + a.EngravingBonus || (a.EngravingBonus != 0 && !pvf.SanityEngravings.Any((int[] r) => r[1] == a.EngravingBonus))) || new Recovery[2] { snapshot.Camp, snapshot.Buff }.OfType<Recovery>().Any((Recovery r) => r.Seconds <= 0 || r.Amount <= 0))
		{
			throw new InvalidDataException("Invalid Ozma sanity checkpoint.");
		}
		_actors.Clear();
		foreach (KeyValuePair<long, Actor> actor in snapshot.Actors)
		{
			_actors.Add(actor.Key, actor.Value);
		}
		_potionCooldowns.Clear();
		foreach (KeyValuePair<long, DateTimeOffset> potionCooldown in snapshot.PotionCooldowns)
		{
			_potionCooldowns.Add(potionCooldown.Key, potionCooldown.Value);
		}
		_camp = snapshot.Camp;
		_buff = snapshot.Buff;
		Revision = snapshot.Revision;
	}
}
