using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class RaidAuction
{
	public enum Stage
	{
		Preview = 4,
		Ready = 8,
		Bidding = 9,
		Settled = 10,
		Complete = 11
	}

	public sealed record Lot(MailAttachment Item, int Bid = 0, long Bidder = 0L, int Bids = 0, bool Closed = false);

	public sealed record Checkpoint(string Rules, Stage State, int Index, long Revision, DateTimeOffset Due, long[] Eligible, Lot[] Lots);

	private Checkpoint saved;

	// The standalone auction itself lives only for this lobby. A successful C1902
	// stays bound to its lot even after the next item opens.
	internal readonly Dictionary<string, (SpecialDungeonOwner Owner, int Index, byte[] Identity)> StandaloneBids = new();

	internal bool CommitStandalone(Func<RaidAuction, bool> transition, Func<bool> commit)
	{
		var next = new RaidAuction(Capture());
		if (!transition(next) || !commit()) return false;
		saved = next.saved;
		return true;
	}

	public Stage State => saved.State;

	public int Index => saved.Index;

	public long Revision => saved.Revision;

	public DateTimeOffset Due => saved.Due;

	public IReadOnlyList<long> Eligible => saved.Eligible.ToArray();

	public IReadOnlyList<Lot> Lots => saved.Lots.Select(Copy).ToArray();

	public Lot? Current
	{
		get
		{
			if (saved.Index >= saved.Lots.Length)
			{
				return null;
			}
			return Copy(saved.Lots[saved.Index]);
		}
	}

	public Checkpoint Capture()
	{
		return saved with
		{
			Eligible = saved.Eligible.ToArray(),
			Lots = saved.Lots.Select(Copy).ToArray()
		};
	}

	private static Lot Copy(Lot lot)
	{
		return lot with
		{
			Item = lot.Item with
			{
				State = lot.Item.State.ToArray(),
				Sockets = lot.Item.Sockets.ToArray(),
				Auxiliary = lot.Item.Auxiliary.ToArray(),
				Fusion = lot.Item.Fusion?.ToArray()
			}
		};
	}

	public RaidAuction(string fingerprint, IEnumerable<long> eligible, IEnumerable<MailAttachment> items, DateTimeOffset now, PvfRaidAuctionRules.Timing clocks)
		: this(new Checkpoint(fingerprint, Stage.Preview, 0, 0L, now.AddSeconds(clocks.Wait), eligible.Order().ToArray(), items.Select((MailAttachment i) => new Lot(i, 0, 0L)).ToArray()))
	{
	}

	public RaidAuction(Checkpoint state)
	{
		bool flag = state.Rules.Length != 64 || state.Rules.Any((char c) => !Uri.IsHexDigit(c)) || !Enum.IsDefined(state.State) || state.Revision < 0 || state.Eligible.Length > 64 || state.Eligible.Any((long c) => c <= 0) || !state.Eligible.SequenceEqual(state.Eligible.Distinct().Order()) || state.Lots.Length > 255 || state.Index < 0 || state.Index > state.Lots.Length;
		if (!flag)
		{
			Stage state2 = state.State;
			flag = (uint)(state2 - 9) <= 1u && state.Index == state.Lots.Length;
		}
		if (flag || (state.State == Stage.Complete && state.Index != state.Lots.Length) || state.Lots.Select((Lot l, int i) => new { l, i }).Any(p =>
		{
			bool flag2 = p.l.Bid < 0 || p.l.Bid > 2000000000 || p.l.Bids < 0;
			if (!flag2)
			{
				bool flag3 = p.i > state.Index;
				if (!flag3)
				{
					Stage state3 = state.State;
					bool flag4 = ((state3 == Stage.Preview || state3 == Stage.Ready) ? true : false);
					flag3 = flag4;
				}
				flag2 = flag3 && p.l.Bid != 0;
			}
			return flag2 || p.l.Bid == 0 != (p.l.Bidder == 0) || p.l.Bids == 0 != (p.l.Bid == 0) || (p.l.Bidder != 0L && !state.Eligible.Contains(p.l.Bidder)) || p.l.Closed != (p.i < state.Index || (p.i == state.Index && state.State == Stage.Settled));
		}))
		{
			throw new InvalidDataException("Invalid raid auction checkpoint");
		}
		Cn115ContentRewards.Validate(state.Lots.Select((Lot l) => new Cn115ContentRewards.Draw("bidding_item", l.Item)).ToArray());
		if (state.Lots.Length != 0 && state.Eligible.Length == 0)
		{
			throw new InvalidDataException("Auction has no eligible roster");
		}
		saved = state;
		saved = Capture();
	}

	public bool Advance(DateTimeOffset now, PvfRaidAuctionRules.Timing clocks)
	{
		if (now < saved.Due)
		{
			return false;
		}
		if (State == Stage.Preview)
		{
			saved = saved with
			{
				State = ((saved.Lots.Length == 0) ? Stage.Complete : Stage.Ready),
				Due = now.AddSeconds(clocks.Start),
				Revision = checked(saved.Revision + 1)
			};
		}
		else
		{
			Stage state = State;
			if ((state != Stage.Ready && state != Stage.Settled) || 1 == 0)
			{
				return false;
			}
			int num = saved.Index + ((State == Stage.Settled) ? 1 : 0);
			saved = saved with
			{
				State = ((num == saved.Lots.Length) ? Stage.Complete : Stage.Bidding),
				Index = num,
				Due = now.AddSeconds(clocks.Bid),
				Revision = checked(saved.Revision + 1)
			};
		}
		return true;
	}

	public bool Bid(long character, int amount, DateTimeOffset now, PvfRaidAuctionRules prices, PvfRaidAuctionRules.Timing clocks)
	{
		if (State != Stage.Bidding || now >= saved.Due || !saved.Eligible.Contains(character) || amount > 2000000000 || amount < prices.NextPrice(saved.Lots[saved.Index].Bid))
		{
			return false;
		}
		Lot lot = saved.Lots[saved.Index];
		int num = checked(lot.Bids + 1);
		double num2 = ((clocks.DecreaseAfter > 0) ? ((double)Math.Max(0L, (long)num - (long)clocks.DecreaseAfter) * clocks.Decrease) : 0.0);
		DateTimeOffset dateTimeOffset = now.AddSeconds(Math.Max(clocks.Lowest, (double)clocks.Bid - num2));
		if (dateTimeOffset < saved.Due)
		{
			dateTimeOffset = saved.Due;
		}
		saved.Lots[saved.Index] = lot with
		{
			Bid = amount,
			Bidder = character,
			Bids = num
		};
		saved = saved with
		{
			Due = dateTimeOffset,
			Revision = checked(saved.Revision + 1)
		};
		return true;
	}

	public bool Settle(DateTimeOffset now, PvfRaidAuctionRules.Timing clocks)
	{
		if (State != Stage.Bidding || now < saved.Due)
		{
			return false;
		}
		saved.Lots[saved.Index] = saved.Lots[saved.Index] with
		{
			Closed = true
		};
		saved = saved with
		{
			State = Stage.Settled,
			Due = now.AddSeconds(clocks.Break),
			Revision = checked(saved.Revision + 1)
		};
		return true;
	}
}
