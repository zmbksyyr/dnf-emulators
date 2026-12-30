using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Fatigue
{
	private readonly SqliteFatigueStore store;

	private readonly ushort limit;

	private readonly ushort diamondBonus;

	private readonly byte growthReduction;

	private readonly ushort ordinaryRoomCost;

	private readonly ushort ordinaryMinimumEntry;

	private readonly TimeSpan offset;

	private readonly TimeSpan reset;

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public Cn115GmDropRules? GmDrops { get; init; }

	public Cn115Premiums? Premiums { get; init; }

	public Cn115BlackDiamond? BlackDiamond { get; init; }

	public Cn115Fatigue(SqliteFatigueStore store, Cn115FatigueOptions policy)
	{
		bool flag = policy.DailyLimit == 0 || policy.DailyLimit + policy.BlackDiamondBonus > 65535;
		if (!flag)
		{
			int utcOffsetMinutes = policy.UtcOffsetMinutes;
			flag = ((utcOffsetMinutes < -840 || utcOffsetMinutes > 840) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			int utcOffsetMinutes = policy.ResetHour;
			flag2 = ((utcOffsetMinutes < 0 || utcOffsetMinutes > 23) ? true : false);
		}
		if (flag2 || policy.GrowthFatigueReduction > 1 || policy.OrdinaryRoomCost == 0 || policy.OrdinaryMinimumEntry == 0 || policy.OrdinaryMinimumEntry > policy.OrdinaryRoomCost || string.IsNullOrWhiteSpace(policy.Source))
		{
			throw new InvalidDataException("Invalid explicit local fatigue policy");
		}
		this.store = store;
		limit = policy.DailyLimit;
		diamondBonus = policy.BlackDiamondBonus;
		growthReduction = policy.GrowthFatigueReduction;
		ordinaryRoomCost = policy.OrdinaryRoomCost;
		ordinaryMinimumEntry = policy.OrdinaryMinimumEntry;
		offset = TimeSpan.FromMinutes(policy.UtcOffsetMinutes);
		reset = TimeSpan.FromHours(policy.ResetHour);
	}

	/// <summary>
	/// Charges one ordinary/story room.  The receipt key is the run plus room
	/// and layer, so retries, reconnects and duplicate room packets are
	/// idempotent.  Ordinary rooms deliberately do not receive the growth
	/// contract discount; this follows the local V10 policy in server.json.
	/// </summary>
	public OrdinaryRoomFatigueCharge ChargeOrdinaryRoom(long account, long character, string runId, int room, int layer, int? authoredCost, bool entry, DateTimeOffset now, int? authoredMinimumEntry = null, Func<ushort, ActivityStateGrant?>? progressGrantFactory = null, Func<ushort, IReadOnlyList<ActivityStateGrant>?>? progressGrantsFactory = null, AdventureCheckpoint? adventureCheckpoint = null, EndkeeperAdmission? endkeeper = null, WeeklyChallengeEntry? challenge = null, TuningEntry tuning = null)
	{
		if (!entry && (endkeeper != null || challenge != null || tuning != null)) return OrdinaryRoomFatigueCharge.Rejected;
        int requestedCost = Math.Max(1, authoredCost.GetValueOrDefault((int)ordinaryRoomCost));
		if (requestedCost > ushort.MaxValue)
		{
			throw new ArgumentOutOfRangeException(nameof(authoredCost), "Ordinary room fatigue cost exceeds the wire/storage range");
		}
		if (authoredMinimumEntry.HasValue && (!entry || authoredMinimumEntry.Value <= 0 || authoredMinimumEntry.Value > requestedCost))
		{
			throw new ArgumentOutOfRangeException(nameof(authoredMinimumEntry), "Authored minimum entry fatigue must satisfy 0 < minimum <= resolved entry cost");
		}
		ushort cost = checked((ushort)requestedCost);
		ushort minimum = entry ? checked((ushort)authoredMinimumEntry.GetValueOrDefault(ordinaryMinimumEntry)) : (ushort)0;
		ushort bonus = Bonus(account, now);
		bool waived = GmDrops?.Access.InfiniteFatigue ?? false;
		return store.ChargeOrdinaryRoom(account, character, runId, room, layer, Day(now), checked((ushort)(limit + bonus)), bonus, cost, minimum, waived, progressGrantFactory, now.ToUnixTimeSeconds(), progressGrantsFactory, adventureCheckpoint, endkeeper, challenge, tuning);
	}

	public string Day(DateTimeOffset now)
	{
		return (now.ToOffset(offset) - reset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	public DateTimeOffset NextReset(DateTimeOffset now)
	{
		return new DateTimeOffset((now.ToOffset(offset) - reset).Date.AddDays(1.0) + reset, offset);
	}

	private ushort Bonus(long account, DateTimeOffset now)
	{
		Cn115BlackDiamond? blackDiamond = BlackDiamond;
		if (blackDiamond == null || !blackDiamond.Active(account, now))
		{
			return 0;
		}
		return diamondBonus;
	}

	private ushort Discount(long account, ushort cost)
	{
		if (growthReduction != 0)
		{
			Cn115Premiums? premiums = Premiums;
			if (premiums != null && premiums.ExperienceBonusPercent(account) > 0)
			{
				return Math.Min(cost, growthReduction);
			}
		}
		return 0;
	}

	public CharacterFatigueConsumption? Quote(long account, long character, ushort cost, DateTimeOffset now)
	{
		bool flag = GmDrops?.Access.InfiniteFatigue ?? false;
		ushort num = Bonus(account, now);
		CharacterFatigueConsumption characterFatigueConsumption = new CharacterFatigueConsumption(store.Find(account, character), Day(now), checked((ushort)(limit + num)), cost)
		{
			BonusLimit = num,
			Waived = flag,
			Discount = (ushort)((!flag) ? Discount(account, cost) : 0)
		};
		if ((object)SqliteFatigueStore.Project(characterFatigueConsumption) != null)
		{
			return characterFatigueConsumption;
		}
		return null;
	}

	public CharacterFatigueConsumption? QuoteMinimum(long account, long character, ushort cost, ushort minimum, DateTimeOffset now)
	{
		if (minimum == 0 || cost < minimum)
		{
			throw new ArgumentException("Invalid minimum fatigue rule");
		}
		Cn115GmDropRules? gmDrops = GmDrops;
		if (gmDrops != null && gmDrops.Access.InfiniteFatigue)
		{
			return Quote(account, character, cost, now);
		}
		string text = Day(now);
		CharacterFatigueState characterFatigueState = store.Find(account, character);
		if ((object)characterFatigueState != null && string.CompareOrdinal(characterFatigueState.Day, text) > 0)
		{
			return null;
		}
		ushort num = Bonus(account, now);
		ushort num2 = checked((ushort)(limit + num));
		int available = new CharacterFatigueConsumption(characterFatigueState, text, num2, cost)
		{
			BonusLimit = num
		}.Available;
		if (available < minimum)
		{
			return null;
		}
		int num3 = Math.Min(cost, available);
		int num4 = Math.Min(cost - Discount(account, cost), available);
		CharacterFatigueConsumption characterFatigueConsumption = checked(new CharacterFatigueConsumption(characterFatigueState, text, num2, (ushort)num3)
		{
			BonusLimit = num,
			Discount = (ushort)(num3 - num4)
		});
		if ((object)SqliteFatigueStore.Project(characterFatigueConsumption) != null)
		{
			return characterFatigueConsumption;
		}
		return null;
	}

	public CharacterFatigueState Balance(long account, long character, DateTimeOffset now)
	{
		string text = Day(now);
		CharacterFatigueState characterFatigueState = store.Find(account, character);
		ushort num = Bonus(account, now);
		checked
		{
			ushort num2 = (ushort)(limit + num);
			Cn115GmDropRules? gmDrops = GmDrops;
			if (gmDrops != null && gmDrops.Access.InfiniteFatigue)
			{
				return new CharacterFatigueState(text, 0, num2);
			}
			if ((object)characterFatigueState != null && string.CompareOrdinal(characterFatigueState.Day, text) > 0)
			{
				return characterFatigueState;
			}
			if (characterFatigueState?.Day != text)
			{
				return new CharacterFatigueState(text, 0, num2);
			}
			ushort num3 = Math.Min(characterFatigueState.BonusUsed, num);
			return new CharacterFatigueState(text, (ushort)(Math.Min(characterFatigueState.BasicUsed, limit) + num3), num2)
			{
				BonusUsed = num3
			};
		}
	}

	public byte[] Project(GameConnectionState connection, byte[] envelope, bool onlyExisting = true)
	{
		connection.LastFatigueEnvelope = envelope.ToArray();
		long? accountId = connection.Session.AccountId;
		if (accountId.HasValue)
		{
			long valueOrDefault = accountId.GetValueOrDefault();
			accountId = connection.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long valueOrDefault2 = accountId.GetValueOrDefault();
				if (onlyExisting)
				{
					Cn115GmDropRules? gmDrops = GmDrops;
					if (gmDrops == null || !gmDrops.Access.InfiniteFatigue)
					{
						Cn115BlackDiamond? blackDiamond = BlackDiamond;
						if ((blackDiamond == null || !blackDiamond.Active(valueOrDefault)) && (object)store.Find(valueOrDefault, valueOrDefault2) == null)
						{
							goto IL_0096;
						}
					}
				}
				var when = Clock.GetUtcNow();
				var localDay = connection.MainMissions?.IsolatedFixtureUtc?.Invoke(valueOrDefault, valueOrDefault2);
				// Only an already clocked fatigue row belongs to the fixture. Ordinary room charges stay on their real day.
				if (localDay.HasValue && store.Find(valueOrDefault, valueOrDefault2)?.Day == Day(localDay.Value))
					when = localDay.Value;
				CharacterFatigueState characterFatigueState = Balance(valueOrDefault, valueOrDefault2, when);
				return FatigueCn115.Project(envelope, characterFatigueState.Used, characterFatigueState.Limit);
			}
		}
		goto IL_0096;
		IL_0096:
		return envelope;
	}

	public byte[] Roster(long account, long character, byte[] tail, DateTimeOffset now)
	{
		CharacterFatigueState characterFatigueState = Balance(account, character, now);
		checked
		{
			ushort remaining = (ushort)Math.Max(0, limit - characterFatigueState.BasicUsed);
			ushort bonusRemaining = (ushort)Math.Max(0, characterFatigueState.Limit - limit - characterFatigueState.BonusUsed);
			return FatigueCn115.Roster(tail, remaining, bonusRemaining);
		}
	}

	public CharacterFatigueRecovery Recovery(CharacterRecord character, uint item, ushort amount, int dailyUses, DateTimeOffset now)
	{
		CharacterFatigueState characterFatigueState = store.Find(character.AccountId, character.Id);
		Cn115GmDropRules? gmDrops = GmDrops;
		if ((gmDrops != null && gmDrops.Access.InfiniteFatigue) || (object)characterFatigueState == null || characterFatigueState.Day != Day(now) || characterFatigueState.BasicUsed + ((Bonus(character.AccountId, now) > 0) ? characterFatigueState.BonusUsed : 0) < amount)
		{
			throw new InvalidDataException("No current-day spent fatigue to restore");
		}
		return new CharacterFatigueRecovery(characterFatigueState, item, amount, dailyUses, NextReset(now).ToUnixTimeSeconds(), character.Level, character.Job, character.Growth)
		{
			BonusAmount = checked((ushort)Math.Max(0, amount - characterFatigueState.BasicUsed))
		};
	}
}
