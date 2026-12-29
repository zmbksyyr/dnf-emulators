using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115LegacyRaidAuction(PvfRaidAuctionRules prices, LegacyRaidRunStore runs, SqliteInventoryStore inventory, Cn115LegacyRaidAwards cards, Cn115ContentRewards rewards)
{
	private readonly Cn115RaidAuctionEconomy economy = new Cn115RaidAuctionEconomy(inventory, prices);

	public int Minimum => prices.Minimum;

	private string Fingerprint(RaidRun run)
	{
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prices.Fingerprint + run.Pvf.RulesFingerprint + run.Pvf.CommonRewards.Fingerprint))).ToLowerInvariant();
	}

	public bool Open(SpecialDungeonOwner actor, string id, DateTimeOffset now, Random random)
	{
		RaidRun run = runs.Find(actor, id, now) ?? throw new InvalidDataException("Missing legacy auction run");
		if (run.Auction != null)
		{
			Validate(run);
			return true;
		}
		if (run.State != RaidRun.Status.Succeeded || !run.Pvf.HasAuction(run.Rules.Mode, run.Chaos))
		{
			return false;
		}
		long[] array = (from m in cards.Read(run, run.PhaseIndex).Members
			where m.Eligible
			select m.Owner.Character).ToArray();
		List<MailAttachment> list = new List<MailAttachment>();
		if (array.Length != 0)
		{
			PvfRaidAuctionRules.Weight[] source = run.Pvf.AuctionCounts(run.Rules.Mode, run.Chaos);
			long ticket = random.NextInt64(((IEnumerable<PvfRaidAuctionRules.Weight>)source).Sum((Func<PvfRaidAuctionRules.Weight, long>)((PvfRaidAuctionRules.Weight c) => c.Rate)));
			int count = source.First((PvfRaidAuctionRules.Weight c) => (ticket -= c.Rate) < 0).Count;
			RaidRules.Reward[] array2 = run.Rules.Phases[^1].Rewards.Where((RaidRules.Reward r) => r.Kind == "bidding_item" && (!run.Pvf.IsOzma || r.Index == run.Chaos)).ToArray();
			if (count > 0 && (array2.Length == 0 || array2.Any((RaidRules.Reward r) => r.Weight < 0) || ((IEnumerable<RaidRules.Reward>)array2).Sum((Func<RaidRules.Reward, long>)((RaidRules.Reward r) => r.Weight)) <= 0))
			{
				throw new InvalidDataException("Missing legacy raid auction reward pool");
			}
			for (int num = 0; num < count; num++)
			{
				ticket = random.NextInt64(((IEnumerable<RaidRules.Reward>)array2).Sum((Func<RaidRules.Reward, long>)((RaidRules.Reward r) => r.Weight)));
				RaidRules.Reward reward = array2.First((RaidRules.Reward r) => (ticket -= r.Weight) < 0);
				list.AddRange(from d in rewards.Resolve(new global::_003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(new Cn115ContentRewards.Request(checked((uint)reward.Recipe), 1u, "bidding_item")), random)
					select d.Item);
			}
		}
		if (list.Count > prices.MaximumItems || list.Any((MailAttachment i) => i.Item == 1))
		{
			throw new InvalidDataException("Unsupported legacy auction lot expansion");
		}
		RaidAuction auction = new RaidAuction(Fingerprint(run), array, list, now, run.Pvf.AuctionTiming);
		return (object)runs.Execute(actor, id, "auction-draw", "auction-draw"u8.ToArray(), now, delegate(RaidRun next)
		{
			if (!next.OpenAuction(auction))
			{
				throw new InvalidDataException("Legacy auction draw changed");
			}
			return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null;
	}

	public bool Bid(SpecialDungeonOwner actor, long connection, string id, string key, byte[] identity, bool quick, int amount, DateTimeOffset now)
	{
		RaidRun raidRun = runs.Find(actor, id, now) ?? throw new InvalidDataException("Missing legacy auction owner");
		if (!raidRun.Released.Contains(actor.Character))
		{
			RaidRun.Member member = raidRun.Find(actor.Character);
			if ((object)member != null && !member.Expired && !member.DisconnectedAt.HasValue && member.Account == actor.Account && member.Connection == connection)
			{
				SpecialDungeonCommitResult specialDungeonCommitResult = runs.Receipt(actor, id, key, identity);
				if ((object)specialDungeonCommitResult != null)
				{
					byte[] response = specialDungeonCommitResult.Response;
					if (response != null && response.Length == 1)
					{
						return response[0] == 1;
					}
					return false;
				}
				RaidAuction auction = Validate(raidRun);
				return economy.Bid(actor, id, key, identity, quick, amount, now, auction, Owners(raidRun), raidRun.Pvf.AuctionTiming, (Func<RaidAuction, bool> operation) => runs.PrepareAuction(actor, id, now, (RaidRun next) => operation(next.Auction)));
			}
		}
		return false;
	}

	public bool Advance(SpecialDungeonOwner actor, string id, DateTimeOffset now)
	{
		RaidRun raidRun = runs.Find(actor, id, now) ?? throw new InvalidDataException("Missing legacy auction run");
		RaidAuction raidAuction = Validate(raidRun);
		if (raidAuction.State == RaidAuction.Stage.Complete || now < raidAuction.Due)
		{
			return false;
		}
		PvfRaidAuctionRules.Timing timing = raidRun.Pvf.AuctionTiming;
		if (raidAuction.State != RaidAuction.Stage.Bidding)
		{
			return (object)runs.Execute(actor, id, $"auction-clock:{raidAuction.Revision}", BitConverter.GetBytes(raidAuction.Revision), now, delegate(RaidRun next)
			{
				if (!next.Auction.Advance(now, timing))
				{
					throw new InvalidDataException("Legacy auction clock changed");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null;
		}
		return economy.Settle(actor, id, now, raidAuction, Owners(raidRun), timing, (Func<RaidAuction, bool> operation) => runs.PrepareAuction(actor, id, now, (RaidRun next) => operation(next.Auction)));
	}

	private RaidAuction Validate(RaidRun run)
	{
		RaidRun.Status state = run.State;
		bool flag = (uint)(state - 6) <= 1u;
		if (flag && run.Pvf.HasAuction(run.Rules.Mode, run.Chaos))
		{
			RaidAuction auction = run.Auction;
			if (auction != null && !(auction.Capture().Rules != Fingerprint(run)))
			{
				return auction;
			}
		}
		throw new InvalidDataException("Legacy auction rules or ownership differ");
	}

	private static SpecialDungeonOwner[] Owners(RaidRun run)
	{
		return run.Members.Select((RaidRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToArray();
	}
}
