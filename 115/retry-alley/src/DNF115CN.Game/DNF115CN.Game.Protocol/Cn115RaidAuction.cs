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
			flag = !flag2 && !modernRaidRun.IsInae;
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
						list.AddRange(from d in rewards.Resolve(new global::_003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(new Cn115ContentRewards.Request(checked((uint)reward.Recipe), 1u, "bidding_item")), random)
							select d.Item);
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
		return (object)runs.Execute(actor, id, "auction-draw", "auction-draw"u8.ToArray(), now, delegate(ModernRaidRun next)
		{
			if (!next.OpenAuction(auction))
			{
				throw new InvalidDataException("Auction draw changed");
			}
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null;
	}

	// [SERVER_POLICY] Run only the single-owner Mist auction after cards and movie.
	// The existing price rules, receipts, wallet and mail transactions remain authoritative.
	internal static bool CanRunSoloMistAuction(ModernRaidRun run)
	{
		return run.RaidId == 11 && run.State == ModernRaidRun.RunState.Result && run.Members.Count == 1 &&
			run.Participants.Count == 1 && run.Participants.Contains(run.Leader) && run.MovieFinished.Contains(run.Leader) &&
			run.FrozenReward.Length != 0 && run.RewardDraw.Length != 0 && run.Auction != null;
	}

	public bool Bid(SpecialDungeonOwner actor, long connection, string id, string requestKey, byte[] identity, bool quick, int amount, DateTimeOffset now)
	{
		ModernRaidRun modernRaidRun = runs.Find(actor, id, now) ?? throw new InvalidDataException("Missing auction run");
		if (modernRaidRun.RaidId == 11 && !CanRunSoloMistAuction(modernRaidRun))
		{
			return false;
		}
		if (!modernRaidRun.Owns(actor.Account, actor.Character, connection))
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
		if (modernRaidRun.RaidId == 11 && !CanRunSoloMistAuction(modernRaidRun))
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
			return (object)runs.Execute(actor, id, $"auction-clock:{raidAuction.Revision}", BitConverter.GetBytes(raidAuction.Revision), now, delegate(ModernRaidRun next)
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
			flag2 = !flag3 && !run.IsInae;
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
}
