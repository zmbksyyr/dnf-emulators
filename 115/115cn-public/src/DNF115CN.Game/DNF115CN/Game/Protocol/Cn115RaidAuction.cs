using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RaidAuction(PvfModernRaidCatalog catalog, PvfRaidRewardsCatalog rewardsCatalog, PvfRaidAuctionRules prices, ModernRaidRunStore runs, SqliteInventoryStore inventory, Cn115RaidAwards cards, Cn115ContentRewards rewards)
{
	private readonly Cn115RaidAuctionEconomy economy = new Cn115RaidAuctionEconomy(inventory, prices);

	// Owned by the raid operation gate. Removing a lobby must not discard an
	// already paid lot. Keep just its auction and roster, never a connection.
	private readonly Dictionary<RaidAuction, (string Run, SpecialDungeonOwner[] Owners)> detached = new();

	internal bool HasDetachedBids => detached.Count != 0;

	internal void DetachMichaelaBid(string run, RaidAuction? auction, SpecialDungeonOwner[] owners)
	{
		if (auction is { State: RaidAuction.Stage.Bidding, Current.Bidder: > 0 })
			detached.TryAdd(auction, (run, owners.ToArray()));
	}

	internal void SettleDetachedBids(DateTimeOffset now, Action retry = null)
	{
		foreach (var (auction, lot) in detached.ToArray())
		{
			if (now < auction.Due) continue;
			try
			{
				if (auction.State != RaidAuction.Stage.Bidding ||
					economy.SettleStandalone(lot.Run, now, auction, lot.Owners, MichaelaHardTiming()))
					detached.Remove(auction);
			}
			catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidDataException or ArgumentException or OverflowException)
			{
				retry?.Invoke();
			}
		}
	}

	public int Minimum => prices.Minimum;

	private string Fingerprint => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prices.Fingerprint + rewardsCatalog.Fingerprint))).ToLowerInvariant();

	private string RulesFor(ModernRaidRun run, IEnumerable<MailAttachment> items)
	{
		if (run.RaidId != 11)
		{
			return Fingerprint;
		}
		RaidRules.Reward[] source = (from r in rewardsCatalog.ModernPhase(11, run.Difficulty, run.PhaseIndex)
			where r.Kind == "bidding_item"
			select r).ToArray();
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Base = Fingerprint,
			RulesHash = run.RulesHash,
			Difficulty = run.Difficulty,
			Recipes = source.Select((RaidRules.Reward r) => new
			{
				Row = r,
				Rules = rewards.MistAuctionRecipeFingerprint(checked((uint)r.Recipe))
			}),
			Items = items.Select((MailAttachment i) => new
			{
				Item = i.Item,
				Quantity = i.Quantity,
				Rules = rewards.MistAuctionItemFingerprint(i.Item)
			})
		}))).ToLowerInvariant();
	}

	public bool Open(SpecialDungeonOwner actor, string id, DateTimeOffset now, Random random)
	{
		ModernRaidRun modernRaidRun = runs.Find(actor, id, now) ?? throw new InvalidDataException("Missing auction run");
		if (modernRaidRun.Auction != null)
		{
			Validate(modernRaidRun);
			return true;
		}
		bool flag = modernRaidRun.State != ModernRaidRun.RunState.Result;
		if (!flag)
		{
			int raidId = modernRaidRun.RaidId;
			bool flag2 = ((raidId == 8 || raidId == 11) ? true : false);
			flag = !flag2 && !modernRaidRun.IsInae && !(modernRaidRun.IsNabel && modernRaidRun.HasAuction);
		}
		PvfRaidAuctionRules.Timing auctionTiming;
		long[] array;
		List<MailAttachment> list;
		if (!flag)
		{
			auctionTiming = catalog[modernRaidRun.RaidId].AuctionTiming;
			if ((object)auctionTiming != null)
			{
				array = (from m in cards.Read(modernRaidRun).Members
					where m.Cards.Length != 0
					select m.Owner.Character).ToArray();
				list = new List<MailAttachment>();
				if (array.Length != 0)
				{
					int? auctionProbability = catalog[modernRaidRun.RaidId].AuctionProbability;
					if (auctionProbability.HasValue)
					{
						int valueOrDefault = auctionProbability.GetValueOrDefault();
						if (random.NextInt64(10000L) >= valueOrDefault)
						{
							goto IL_0340;
						}
					}
					string text = (modernRaidRun.IsInae ? "normal" : modernRaidRun.Difficulty);
					PvfRaidAuctionRules.Weight[] source = catalog[modernRaidRun.RaidId].AuctionCounts[text];
					long ticket = random.NextInt64(((IEnumerable<PvfRaidAuctionRules.Weight>)source).Sum((Func<PvfRaidAuctionRules.Weight, long>)((PvfRaidAuctionRules.Weight c) => c.Rate)));
					int count = source.First((PvfRaidAuctionRules.Weight c) => (ticket -= c.Rate) < 0).Count;
					RaidRules.Reward[] array2 = (from r in rewardsCatalog.ModernPhase(modernRaidRun.RaidId, text, modernRaidRun.PhaseIndex)
						where r.Kind == "bidding_item"
						select r).ToArray();
					if (count > 0 && (array2.Length == 0 || array2.Any((RaidRules.Reward r) => r.Weight < 0) || ((IEnumerable<RaidRules.Reward>)array2).Sum((Func<RaidRules.Reward, long>)((RaidRules.Reward r) => r.Weight)) <= 0))
					{
						throw new InvalidDataException("Missing raid auction reward pool");
					}
					for (int num = 0; num < count; num++)
					{
						ticket = random.NextInt64(((IEnumerable<RaidRules.Reward>)array2).Sum((Func<RaidRules.Reward, long>)((RaidRules.Reward r) => r.Weight)));
						RaidRules.Reward reward = array2.First((RaidRules.Reward r) => (ticket -= r.Weight) < 0);
						list.AddRange(from d in rewards.Resolve(new _003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(new Cn115ContentRewards.Request(checked((uint)reward.Recipe), 1u, "bidding_item")), random)
							select d.Item);
					}
                    var weekly = catalog[modernRaidRun.RaidId].WeeklyAuction?.Value;
                    if (weekly != null && list.Count < prices.MaximumItems && weekly.LotCount(text, random) != 0)
                    {
                        uint item = weekly.Candidate(runs.AdmissionPeriod(actor, id));
                        if (Cn110WeeklyAuction.TryResolve(item, rewards, random) is { } extra)
                            list.Add(extra);
                    }
				}
				goto IL_0340;
			}
		}
		return false;
		IL_0340:
		if (list.Count > prices.MaximumItems || list.Any((MailAttachment i) => i.Item == 1))
		{
			throw new InvalidDataException("Unsupported auction lot expansion");
		}
		RaidAuction auction = new RaidAuction(RulesFor(modernRaidRun, list), array, list, now, auctionTiming);
		return (object)runs.Execute(actor, id, "auction-draw", "auction-draw"u8.ToArray(), now, (ModernRaidRun next) =>
		{
			if (!next.OpenAuction(auction))
			{
				throw new InvalidDataException("Auction draw changed");
			}
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null;
	}

	public bool Bid(SpecialDungeonOwner actor, long connection, string id, string requestKey, byte[] identity, bool quick, int amount, DateTimeOffset now)
	{
		ModernRaidRun modernRaidRun = runs.Find(actor, id, now) ?? throw new InvalidDataException("Missing auction run");
		if (modernRaidRun.RaidId == 11)
		{
			return false;
		}
		if (!modernRaidRun.Owns(actor.Account, actor.Character, connection) || modernRaidRun.Members.Any(m => m.Character == actor.Character && m.ExitAfterAuction))
		{
			return false;
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.Receipt(actor, id, requestKey, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			byte[] response = specialDungeonCommitResult.Response;
			if (response != null && response.Length == 1)
			{
				return response[0] == 1;
			}
			return false;
		}
		RaidAuction auction = Validate(modernRaidRun);
		return economy.Bid(actor, id, requestKey, identity, quick, amount, now, auction, Owners(modernRaidRun), catalog[modernRaidRun.RaidId].AuctionTiming, (Func<RaidAuction, bool> operation) => runs.PrepareAuction(actor, id, now, (ModernRaidRun next) => operation(next.Auction)));
	}

	public bool Advance(SpecialDungeonOwner actor, string id, DateTimeOffset now)
	{
		ModernRaidRun modernRaidRun = runs.Find(actor, id, now) ?? throw new InvalidDataException("Missing auction run");
		if (modernRaidRun.RaidId == 11)
		{
			return false;
		}
		RaidAuction raidAuction = Validate(modernRaidRun);
		if (raidAuction.State == RaidAuction.Stage.Complete || now < raidAuction.Due)
		{
			return false;
		}
		PvfRaidAuctionRules.Timing timing = catalog[modernRaidRun.RaidId].AuctionTiming;
		if (raidAuction.State != RaidAuction.Stage.Bidding)
		{
			return (object)runs.Execute(actor, id, $"auction-clock:{raidAuction.Revision}", BitConverter.GetBytes(raidAuction.Revision), now, (ModernRaidRun next) =>
			{
				if (!next.Auction.Advance(now, timing))
				{
					throw new InvalidDataException("Auction clock changed");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null;
		}
		return economy.Settle(actor, id, now, raidAuction, Owners(modernRaidRun), timing, (Func<RaidAuction, bool> operation) => runs.PrepareAuction(actor, id, now, (ModernRaidRun next) => operation(next.Auction)));
	}

	private RaidAuction Validate(ModernRaidRun run)
	{
		ModernRaidRun.RunState state = run.State;
		bool flag = (uint)(state - 7) <= 1u;
		bool flag2 = !flag;
		if (!flag2)
		{
			int raidId = run.RaidId;
			bool flag3 = ((raidId == 8 || raidId == 11) ? true : false);
			flag2 = !flag3 && !run.IsInae && !(run.IsNabel && run.HasAuction);
		}
		if (!flag2)
		{
			RaidAuction auction = run.Auction;
			if (auction != null && !(auction.Capture().Rules != RulesFor(run, auction.Lots.Select((RaidAuction.Lot l) => l.Item))) && (object)catalog[run.RaidId].AuctionTiming != null)
			{
				return auction;
			}
		}
		throw new InvalidDataException("Auction rules or ownership differ");
	}

	private static SpecialDungeonOwner[] Owners(ModernRaidRun run)
	{
		return run.Members.Select((ModernRaidRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToArray();
	}

	private PvfRaidAuctionRules.Timing MichaelaHardTiming()
	{
		if (catalog.Entries.TryGetValue(15, out var mDef) && mDef.AuctionTiming != null)
		{
			return mDef.AuctionTiming;
		}
		if (catalog.Entries.TryGetValue(8, out var bDef) && bDef.AuctionTiming != null)
		{
			return bDef.AuctionTiming;
		}
		return new PvfRaidAuctionRules.Timing(5, 3, 15, 5, 3, 0.2, 5);
	}

	public RaidAuction? OpenMichaelaHard(long[] bidderCharacters, DateTimeOffset now, Random random, int probabilityBps = 3500)
	{
		if (bidderCharacters.Length == 0)
		{
			return null;
		}
		if (probabilityBps <= 0 || random.Next(10000) >= probabilityBps)
		{
			return null;
		}
		RaidRules.Reward[] pool;
		try
		{
			pool = rewardsCatalog.ModernPhase(15, "hard", 0).Where((RaidRules.Reward r) => r.Kind == "bidding_item").ToArray();
			if (pool.Length == 0)
			{
				pool = rewardsCatalog.ModernPhase(15, "normal", 0).Where((RaidRules.Reward r) => r.Kind == "bidding_item").ToArray();
			}
		}
		catch (Exception ex) when (ex is KeyNotFoundException or InvalidDataException)
		{
			return null;
		}
		if (pool.Length == 0)
		{
			return null;
		}
		long totalWeight = pool.Sum((RaidRules.Reward r) => (long)Math.Max(0, r.Weight));
		if (totalWeight <= 0)
		{
			return null;
		}
		int count = Math.Clamp(random.Next(1, 5), 1, prices.MaximumItems);
		List<MailAttachment> list = new List<MailAttachment>();
		for (int i = 0; i < count; i++)
		{
			long ticket = random.NextInt64(totalWeight);
			RaidRules.Reward chosen = pool.First((RaidRules.Reward r) => (ticket -= Math.Max(0, r.Weight)) < 0);
			list.AddRange(rewards.Resolve(
				new _003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(
					new Cn115ContentRewards.Request(checked((uint)chosen.Recipe), 1u, "bidding_item")),
				random).Select((Cn115ContentRewards.Draw d) => d.Item));
		}
		list = list.Where((MailAttachment item) => item.Item != 1).Take(prices.MaximumItems).ToList();
		if (list.Count == 0)
		{
			return null;
		}
		return new RaidAuction(Fingerprint, bidderCharacters, list, now, MichaelaHardTiming());
	}

	public bool BidMichaelaHard(SpecialDungeonOwner actor, string runId, SqliteSpecialDungeonStore store, string requestKey, byte[] identity, bool quick, int amount, DateTimeOffset now, RaidAuction auction, SpecialDungeonOwner[] owners)
	{
		if (string.IsNullOrEmpty(requestKey) || identity.Length != 5 ||
			identity[0] != (quick ? 0 : 1) || System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(identity.AsSpan(1)) != amount)
			return false;
		lock (auction)
		{
			if (auction.StandaloneBids.TryGetValue(requestKey, out var receipt))
				return actor == receipt.Owner && auction.Index == receipt.Index && identity.AsSpan().SequenceEqual(receipt.Identity);
			if (!economy.BidStandalone(actor, runId, quick, amount, now, auction, owners, MichaelaHardTiming()))
				return false;
			auction.StandaloneBids.Add(requestKey, (actor, auction.Index, identity.ToArray()));
			return true;
		}
	}

	public bool AdvanceMichaelaHard(SpecialDungeonOwner actor, string runId, SqliteSpecialDungeonStore store, DateTimeOffset now, RaidAuction auction, SpecialDungeonOwner[] owners)
	{
		lock (auction)
		{
			if (auction.State == RaidAuction.Stage.Complete || now < auction.Due) return false;
			PvfRaidAuctionRules.Timing timing = MichaelaHardTiming();
			return auction.State != RaidAuction.Stage.Bidding
				? auction.Advance(now, timing)
				: economy.SettleStandalone(runId, now, auction, owners, timing);
		}
	}
}
