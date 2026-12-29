using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn115RaidAuctionEconomy(SqliteInventoryStore inventory, PvfRaidAuctionRules prices)
{
	public bool Bid(SpecialDungeonOwner actor, string id, string requestKey, byte[] identity, bool quick, int amount, DateTimeOffset now, RaidAuction auction, SpecialDungeonOwner[] owners, PvfRaidAuctionRules.Timing timing, Func<Func<RaidAuction, bool>, SpecialDungeonCheckpoint> prepare)
	{
		if (auction.State != RaidAuction.Stage.Bidding || now >= auction.Due || !auction.Eligible.Contains(actor.Character))
		{
			return false;
		}
		RaidAuction.Lot lot = auction.Current;
		long num = prices.NextPrice(lot.Bid);
		if (quick)
		{
			if (num > amount || num > int.MaxValue)
			{
				return false;
			}
			amount = (int)num;
		}
		if (amount < num || amount > 2000000000)
		{
			return false;
		}
		List<SpecialDungeonEconomy> list;
		checked
		{
			uint num2 = (uint)(amount - ((lot.Bidder == actor.Character) ? lot.Bid : 0));
			uint num3 = (uint)inventory.Gold(actor.Account, actor.Character);
			if (num3 < num2)
			{
				return false;
			}
			list = new List<SpecialDungeonEconomy>
			{
				new SpecialDungeonEconomy(actor, num3, num2, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
			};
		}
		if (lot.Bidder != 0L && lot.Bidder != actor.Character)
		{
			list.Add(MailPlan(owners.Single((SpecialDungeonOwner o) => o.Character == lot.Bidder), id, $"refund:{auction.Index}:{auction.Revision}", new _003C_003Ez__ReadOnlySingleElementList<MailAttachment>(MailAttachment.Gold((uint)lot.Bid)), now));
		}
		SpecialDungeonCheckpoint state = prepare((RaidAuction next) => next.Bid(actor.Character, amount, now, prices, timing));
		return (object)inventory.CommitSpecialDungeon(actor, state, owners, requestKey, identity, new byte[1] { 1 }, list) != null;
	}

	public bool Settle(SpecialDungeonOwner actor, string id, DateTimeOffset now, RaidAuction auction, SpecialDungeonOwner[] owners, PvfRaidAuctionRules.Timing timing, Func<Func<RaidAuction, bool>, SpecialDungeonCheckpoint> prepare)
	{
		if (auction.State != RaidAuction.Stage.Bidding || now < auction.Due)
		{
			return false;
		}
		RaidAuction.Lot current = auction.Current;
		List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
		if (current.Bidder != 0L)
		{
			int recipients = auction.Eligible.Count(characterId => characterId != current.Bidder);
            int share = recipients == 0 ? 0 : current.Bid / recipients;
            int remainder = recipients == 0 ? 0 : current.Bid % recipients;
			for (int i = 0; i < auction.Eligible.Count; i++)
			{
				long character = auction.Eligible[i];
				SpecialDungeonOwner owner = owners.Single((SpecialDungeonOwner o) => o.Character == character);
				List<MailAttachment> list2 = new List<MailAttachment>();
				if (character == current.Bidder)
				{
					list2.Add(current.Item);
				}
				uint num3 = character == current.Bidder ? 0u : checked((uint)(share + (remainder > 0 ? 1 : 0)));
                if (character != current.Bidder && remainder > 0) remainder--;
				if (num3 != 0)
				{
					list2.Add(MailAttachment.Gold(num3));
				}
				if (list2.Count != 0)
				{
					list.Add(MailPlan(owner, id, $"settle:{auction.Index}", list2, now));
				}
			}
		}
		SpecialDungeonCheckpoint state = prepare((RaidAuction next) => next.Settle(now, timing));
		string text = $"auction-settle:{auction.Index}";
		return (object)inventory.CommitSpecialDungeon(actor, state, owners, text, Encoding.UTF8.GetBytes(text), new byte[1] { 1 }, list) != null;
	}

	private static bool CompleteRoster(RaidAuction auction, SpecialDungeonOwner[] owners) =>
		owners.All(o => o.Account > 0) && owners.Select(o => o.Character).Order().SequenceEqual(auction.Eligible);

	public bool BidStandalone(SpecialDungeonOwner actor, string id, bool quick, int amount, DateTimeOffset now, RaidAuction auction, SpecialDungeonOwner[] owners, PvfRaidAuctionRules.Timing timing)
	{
		if (auction.State != RaidAuction.Stage.Bidding || now >= auction.Due || !owners.Contains(actor) || !CompleteRoster(auction, owners))
		{
			return false;
		}
		RaidAuction.Lot lot = auction.Current;
		long num = prices.NextPrice(lot.Bid);
		if (quick)
		{
			if (num > amount || num > int.MaxValue)
			{
				return false;
			}
			amount = (int)num;
		}
		if (amount < num || amount > 2000000000)
		{
			return false;
		}
		List<SpecialDungeonEconomy> list;
		checked
		{
			uint num2 = (uint)(amount - ((lot.Bidder == actor.Character) ? lot.Bid : 0));
			uint num3 = (uint)Math.Clamp(inventory.Gold(actor.Account, actor.Character), 0L, (long)uint.MaxValue);
			if (num3 < num2)
			{
				return false;
			}
			list = new List<SpecialDungeonEconomy>
			{
				new SpecialDungeonEconomy(actor, num3, num2, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
			};
		}
		if (lot.Bidder != 0L && lot.Bidder != actor.Character)
		{
			var prevOwner = owners.Single(o => o.Character == lot.Bidder);
			list.Add(MailPlan(prevOwner, id, $"refund:{auction.Index}:{auction.Revision}", [MailAttachment.Gold((uint)lot.Bid)], now));
		}
		return auction.CommitStandalone(next => next.Bid(actor.Character, amount, now, prices, timing),
			() => inventory.ApplyStandaloneAuctionEconomy(list));
	}

	public bool SettleStandalone(string id, DateTimeOffset now, RaidAuction auction, SpecialDungeonOwner[] owners, PvfRaidAuctionRules.Timing timing)
	{
		if (auction.State != RaidAuction.Stage.Bidding || now < auction.Due || !CompleteRoster(auction, owners))
		{
			return false;
		}
		RaidAuction.Lot current = auction.Current;
		List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
		if (current.Bidder != 0L)
		{
			int recipients = auction.Eligible.Count((long characterId) => characterId != current.Bidder);
			int share = ((recipients == 0) ? 0 : (current.Bid / recipients));
			int remainder = ((recipients == 0) ? 0 : (current.Bid % recipients));
			for (int i = 0; i < auction.Eligible.Count; i++)
			{
				long character = auction.Eligible[i];
				SpecialDungeonOwner owner = owners.Single(o => o.Character == character);
				List<MailAttachment> list2 = new List<MailAttachment>();
				if (character == current.Bidder)
				{
					list2.Add(current.Item);
				}
				uint num3 = ((character == current.Bidder) ? 0u : checked((uint)(share + ((remainder > 0) ? 1 : 0))));
				if (character != current.Bidder && remainder > 0)
				{
					remainder--;
				}
				if (num3 != 0)
				{
					list2.Add(MailAttachment.Gold(num3));
				}
				if (list2.Count != 0)
				{
					list.Add(MailPlan(owner, id, $"settle:{auction.Index}", list2, now));
				}
			}
		}
		return auction.CommitStandalone(next => next.Settle(now, timing),
			() => list.Count == 0 || inventory.ApplyStandaloneAuctionEconomy(list));
	}

	private SpecialDungeonEconomy MailPlan(SpecialDungeonOwner owner, string id, string operation, IReadOnlyList<MailAttachment> items, DateTimeOffset now)
	{
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"raid-auction:{id}:{operation}:{owner.Character}")).AsSpan(0, 16));
		long num = now.ToUnixTimeSeconds();
		return checked(new SpecialDungeonEconomy(owner, (uint)inventory.Gold(owner.Account, owner.Character), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
		{
			Mail = new SpecialDungeonMail(request, "攻坚战竞拍", num, num + 2592000, items)
		});
	}
}
