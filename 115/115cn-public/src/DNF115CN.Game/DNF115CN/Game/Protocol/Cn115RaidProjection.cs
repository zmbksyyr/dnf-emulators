using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidProjection(ICharacterStore characters, Cn115Inventory inventory, Cn115RaidWireOptions options)
{
	public byte[] InaeSpawnNativeTail => Convert.FromHexString(options.InaeSpawnNativeTailHex);

	public byte InaeObjectNativeFlag => options.InaeObjectNativeFlag;

	public uint FiendEnemyNativeValue => options.FiendEnemyNativeValue;

	public byte FiendWarningNativeValue => options.FiendWarningNativeValue;

	public TimeSpan ApplicationLifetime
	{
		get
		{
			int applicationSeconds = options.ApplicationSeconds;
			if (applicationSeconds < 1 || applicationSeconds > 300)
			{
				throw new InvalidDataException("Invalid application lifetime");
			}
			return TimeSpan.FromSeconds(options.ApplicationSeconds);
		}
	}

	public byte[] LegacyClock(byte key, DateTimeOffset? deadline, DateTimeOffset now)
	{
		byte key2 = key;
		int remaining;
		if (deadline.HasValue)
		{
			DateTimeOffset valueOrDefault = deadline.GetValueOrDefault();
			remaining = checked((int)Math.Clamp(Math.Ceiling((valueOrDefault - now).TotalSeconds), 0.0, 2147483647.0));
		}
		else
		{
			remaining = 0;
		}
		return LegacyRaidWorldCn115.EncodeClock(key2, remaining, options.LegacyPhaseClockNativeValue);
	}

	public byte[] AuctionFailure()
	{
		return LegionCommandCn115.Failure(options.AuctionRejectCode);
	}

	public byte[] AuctionPreview(RaidAuction auction, int first)
	{
		return RaidAuctionCn115.EncodePreview((from l in auction.Lots.Skip(first)
			select new RaidAuctionCn115.Item(l.Item.Item, l.Item.Quantity, options.AuctionItemType, options.AuctionItemFlag, options.AuctionItemIndex, l.Item.State.ToArray(), options.AuctionItemTail)).ToArray());
	}

	public byte[] MistAuctionPreview(RaidAuction auction)
	{
		return RaidAuctionCn115.EncodePreview(auction.Lots.Select((RaidAuction.Lot l) => new RaidAuctionCn115.Item(l.Item.Item, l.Item.Quantity, options.AuctionItemType, options.AuctionItemFlag, options.AuctionItemIndex, Array.Empty<byte>(), options.AuctionItemTail)).ToArray());
	}

	public byte[] AuctionMembers(ModernRaidRun run)
	{
		return AuctionMembers(run.Members.Select((ModernRaidRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToArray(), run.Auction);
	}

	public byte[] AuctionMembers(RaidRun run)
	{
		return AuctionMembers(run.Members.Select((RaidRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToArray(), run.Auction);
	}

	public byte[] AuctionMembers(SpecialDungeonOwner[] members, RaidAuction auction)
	{
		return RaidAuctionCn115.EncodeMembers(members.Select((SpecialDungeonOwner m) => new RaidAuctionCn115.Member(checked((ushort)m.Character), auction.Eligible.Contains(m.Character), options.AuctionMemberFlag, options.AuctionMemberIndex)).ToArray());
	}

	public byte[] AuctionStart(RaidAuction.Lot lot, int minimum)
	{
		return RaidAuctionCn115.EncodeStart(lot.Item.Item, options.AuctionStartValue, minimum);
	}

	public byte[] AuctionUpdate(ModernRaidRun run, int first, DateTimeOffset now)
	{
		return AuctionUpdate(run.Auction, run.Members.Select((ModernRaidRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToArray(), first, now);
	}

	public byte[] AuctionUpdate(RaidRun run, int first, DateTimeOffset now)
	{
		return AuctionUpdate(run.Auction, run.Members.Select((RaidRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToArray(), first, now);
	}

	public byte[] AuctionUpdate(RaidAuction auction, SpecialDungeonOwner[] members, int first, DateTimeOffset now)
	{
		RaidAuction.Lot lot = auction.Current;
		SpecialDungeonOwner specialDungeonOwner = members.SingleOrDefault((SpecialDungeonOwner m) => m.Character == lot.Bidder);
		byte[] name = (((object)specialDungeonOwner == null) ? Array.Empty<byte>() : (characters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character) ?? throw new InvalidDataException("Missing auction bidder")).NameBytes.ToArray());
		checked
		{
			return RaidAuctionCn115.EncodeUpdate((ushort)lot.Bidder, name, (byte)(auction.Index - first), options.AuctionUpdateA, options.AuctionUpdateB, lot.Bid, unchecked((byte)(lot.Closed ? ((lot.Bidder != 0L) ? 1 : 2) : 0)), (int)Math.Clamp(Math.Ceiling((auction.Due - now).TotalMilliseconds), 0.0, 2147483647.0));
		}
	}

	public Task RewardInventory(GameConnectionState c, CancellationToken ct)
	{
		return inventory.SendBagsAsync(c, characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing reward owner"), ct);
	}

	public byte[] CombatPartyIdentity(GameConnectionState recipient, Cn115RaidDirectory.Member member)
	{
		return inventory.BuildAppearance(recipient, characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Missing combat party member"));
	}

	internal byte[]? CombatPartyStats(GameConnectionState recipient, Cn115RaidDirectory.Member member)
	{
		if (!inventory.CanBuildStats) return null;
		var character = characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Missing combat party member");
		return inventory.BuildStats(recipient, character);
	}

	public byte[][] Cards(Cn115RaidAwards.Draw draw)
	{
		return new (string, byte)[2]
		{
			("party_card", 0),
			("squad_item", 3)
		}.Select(((string Kind, byte Category) category) => RaidRewardCn115.Encode(category.Category, options.CardNativeValue, draw.Members.Select((Cn115RaidAwards.MemberDraw m) =>
		{
			CharacterRecord characterRecord = characters.Find(m.Owner.Account, m.Owner.Character) ?? throw new InvalidDataException("Missing card owner");
			return new RaidRewardCn115.Member(checked((ushort)m.Owner.Character), options.CardMemberFlag, characterRecord.NameBytes.ToArray(), options.CardNativeIndex, (from i in m.Items
				where i.Kind == category.Kind
				select RaidRewardCn115.FromInstance(i.Item.Item, i.Item.Quantity, i.Item.State, (m.Cards.Single((RaidRules.Reward c) => c.Kind == category.Kind).Grade > 0) ? ((byte)1) : ((byte)0), options.CardUpgrade)).ToArray());
		}).ToArray())).ToArray();
	}

	public byte[] Result(bool success, sbyte phase, uint elapsed, bool inae = false)
	{
		return RaidResultCn115.Encode(success, phase, elapsed, options.ResultNativeWord, options.ResultNativeByte, inae ? options.InaeResultNativeFlag : options.ResultNativeFlag);
	}

	public byte[][] InaeCards(Cn115RaidAwards.Draw draw)
	{
		List<byte[]> list = new List<byte[]>();
		list.AddRange(draw.Members.Select((Cn115RaidAwards.MemberDraw m) => Cards(draw with
		{
			Members = new Cn115RaidAwards.MemberDraw[1] { m }
		})[0]));
		list.Add(Cards(draw)[1]);
		list.Add(RaidRewardCn115.Encode(13, options.CardNativeValue, Array.Empty<RaidRewardCn115.Member>()));
		return list.ToArray();
	}

	public byte[][] MistCards(Cn115RaidAwards.Draw draw, long own)
	{
		if (draw.Raid != 11 || !draw.Members.Any((Cn115RaidAwards.MemberDraw m) => m.Owner.Character == own))
		{
			throw new InvalidDataException("Unowned Mist card recipient");
		}
		return new byte[3][]
		{
			RaidRewardCn115.Encode(0, options.CardNativeValue, new _003C_003Ez__ReadOnlySingleElementList<RaidRewardCn115.Member>(Member(draw.Members.Single((Cn115RaidAwards.MemberDraw m) => m.Owner.Character == own), "party_card", 0))),
			RaidRewardCn115.Encode(3, options.CardNativeValue, (from m in draw.Members
				orderby m.Seat
				select Member(m, "squad_item", byte.MaxValue)).ToArray()),
			RaidRewardCn115.Encode(13, options.CardNativeValue, Array.Empty<RaidRewardCn115.Member>())
		};
		RaidRewardCn115.Member Member(Cn115RaidAwards.MemberDraw m, string kind, byte index)
		{
			CharacterRecord characterRecord = characters.Find(m.Owner.Account, m.Owner.Character) ?? throw new InvalidDataException("Missing Mist card owner");
			return new RaidRewardCn115.Member(checked((ushort)m.Owner.Character), options.CardMemberFlag, characterRecord.NameBytes.ToArray(), index, (from i in m.Items
				where i.Kind == kind
				select RaidRewardCn115.FromInstance(i.Item.Item, i.Item.Quantity, i.Item.State, (m.Cards.Single((RaidRules.Reward card) => card.Kind == kind).Grade > 0) ? ((byte)1) : ((byte)0), options.CardUpgrade)).ToArray());
		}
	}

	public byte[] MistResult(sbyte phase, uint elapsed)
	{
		return RaidResultCn115.Encode(success: true, phase, elapsed, options.MistResultNativeWord, options.MistResultNativeByte, options.MistResultNativeFlag);
	}

	public byte[][] Cards(Cn115LegacyRaidAwards.Draw draw, long? own = null)
	{
		return new (string, byte)[2]
		{
			("party_card", 0),
			("squad_item", 3)
		}.Select(((string Kind, byte Category) category) => RaidRewardCn115.Encode(category.Category, options.CardNativeValue, draw.Members.Where((Cn115LegacyRaidAwards.Member m) => !own.HasValue || m.Owner.Character == own).Select((Cn115LegacyRaidAwards.Member m) =>
		{
			CharacterRecord characterRecord = characters.Find(m.Owner.Account, m.Owner.Character) ?? throw new InvalidDataException("Missing legacy card owner");
			return new RaidRewardCn115.Member(checked((ushort)m.Owner.Character), options.CardMemberFlag, characterRecord.NameBytes.ToArray(), options.CardNativeIndex, (from i in m.Items
				where i.Kind == category.Kind
				select RaidRewardCn115.FromInstance(i.Item.Item, i.Item.Quantity, i.Item.State, (m.Cards.Single((RaidRules.Reward card) => card.Kind == category.Kind).Grade > 0) ? ((byte)1) : ((byte)0), options.CardUpgrade)).ToArray());
		}).ToArray())).ToArray();
	}

	public RaidApplicationCn115.Applicant Applicant(GameConnectionState c, SqliteInventoryStore storage)
	{
		CharacterRecord characterRecord = characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing owned applicant");
		InventoryItemRecord inventoryItemRecord = storage.List(characterRecord.AccountId, characterRecord.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, 1) && i.Item == 1);
		uint displayValue = (((object)inventoryItemRecord != null) ? BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6)) : 0u);
		return checked(new RaidApplicationCn115.Applicant((ushort)characterRecord.Id, c.Cn115ServerNo, c.Cn115ChannelNo, displayValue, inventory.Fame(characterRecord), characterRecord.Level, (sbyte)characterRecord.Job, AwakeningCn115.PackGrowth(characterRecord.Growth, characterRecord.Awakening), characterRecord.NameBytes.ToArray(), Convert.FromHexString(options.ApplicantProfileHex)));
	}

	internal CharacterRecord? FindCharacter(long account, long character) => characters.Find(account, character);

	internal byte[] BuildAppearance(GameConnectionState recipient, CharacterRecord character) => inventory.BuildAppearance(recipient, character);

	internal uint Fame(CharacterRecord character) => inventory.Fame(character);

	public RaidRosterCn115.Member Member(long account, long character, byte party, uint? currentArea = null, int? battleLocation = null)
	{
		if (Convert.FromHexString(options.RecordMetadataHex).Length != 26)
		{
			throw new InvalidDataException("Invalid CN raid record extension");
		}
		CharacterRecord characterRecord = characters.Find(account, character) ?? throw new InvalidDataException("Missing owned raid character");
		byte[] array = Convert.FromHexString(options.MemberTailHex);
		if (array.Length != 45)
		{
			throw new InvalidDataException("Invalid CN raid member extension");
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(27), inventory.Fame(characterRecord));
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(37), battleLocation ?? -1);
		return checked(new RaidRosterCn115.Member((ushort)characterRecord.Id, characterRecord.NameBytes.ToArray(), (sbyte)characterRecord.Job, AwakeningCn115.PackGrowth(characterRecord.Growth, characterRecord.Awakening), party, characterRecord.Level, Convert.FromHexString(options.MemberPrefixHex), Convert.FromHexString(options.MemberAffiliationHex), 0, Array.Empty<byte>(), options.MemberNative68, (ushort)(currentArea ?? characterRecord.AreaId), 0u, Array.Empty<RaidRosterCn115.Retry>(), array));
	}

	public RaidRosterCn115.Record Record(
		Cn115RaidDirectory.Snapshot raid,
		byte? state = null,
		sbyte? phase = null,
		int? battleLocation = null,
		Func<long, int?>? memberBattleLocations = null,
		IReadOnlyDictionary<long, int>? michaelaMemberLocations = null,
		IReadOnlyDictionary<long, ModernRaidRun.RetryTimer[]>? michaelaMemberRetries = null,
		IReadOnlyDictionary<long, DateTimeOffset>? michaelaMemberRecovery = null)
	{
		byte effectiveState = state ?? raid.NativeState;
		RaidRosterCn115.Member[] array = raid.Members.Select(checked((Cn115RaidDirectory.Member m) =>
		{
			int? explicitLoc = memberBattleLocations?.Invoke(m.Character) ?? battleLocation;
			RaidRosterCn115.Member member = Member(m.Account, m.Character, m.Party, (!(m.Connection?.QuestTownId).HasValue) ? ((uint?)null) : new uint?(m.Connection.QuestTownArea), explicitLoc);
			RaidRosterCn115.Member member2 = member with
			{
				Native68 = (raid.Limits.Prey ? m.PreySlot : options.MemberNative68)
			};
			DateTimeOffset? recoveryUntil = m.RecoveryUntil;
			if (!recoveryUntil.HasValue && michaelaMemberRecovery != null && michaelaMemberRecovery.TryGetValue(m.Character, out DateTimeOffset mchRec))
			{
				recoveryUntil = mchRec;
			}
			member2 = member2 with { RecoveryUntil = (recoveryUntil.HasValue ? ((uint)recoveryUntil.GetValueOrDefault().ToUnixTimeSeconds()) : 0u) };
			ModernRaidRun.RetryTimer[] effectiveRetries = m.Retries.Length > 0
				? m.Retries
				: (michaelaMemberRetries != null && michaelaMemberRetries.TryGetValue(m.Character, out ModernRaidRun.RetryTimer[]? mchRetries) ? mchRetries : Array.Empty<ModernRaidRun.RetryTimer>());
			member2 = member2 with { Retries = effectiveRetries.Select((ModernRaidRun.RetryTimer t) => new RaidRosterCn115.Retry((uint)t.Group, (uint)t.Until.ToUnixTimeSeconds(), options.MemberRetryNativeValue)).ToArray() };
			OzmaSanity.Actor sanity = m.Sanity;
			byte[] tail = (((object)sanity != null) ? OzmaRaidCn115.RosterSanityTail(member.NativeTail, sanity.Value, sanity.Maximum, sanity.Exhausted) : member.NativeTail.ToArray());
			if (raid.Options.Raid == 15)
			{
				if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(32, 4)) == 0u)
					BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(32, 4), 80000u);
				int memberLoc = explicitLoc ?? (michaelaMemberLocations != null && michaelaMemberLocations.TryGetValue(m.Character, out int loc)
					? loc
					: (effectiveState >= 2 ? 1 : -1));
				BinaryPrimitives.WriteInt32LittleEndian(tail.AsSpan(37, 4), memberLoc);
			}
			member2 = member2 with { NativeTail = tail };
			return member2;
		})).ToArray();
		byte[] array2 = Convert.FromHexString(options.RecordMetadataHex);
		array2[0] = raid.Options.NativeOptions[0];
		array2[1] = raid.Options.NativeOptions[1];
		array2[2] = raid.Options.NativeOptions[2];
		array2[7] = raid.Options.NativeOptions[3];
		if (raid.Options.Raid == 12)
		{
			array2[11] = PvfNabelCatalog.ModeValue(PvfNabelCatalog.ModeFromOptions(raid.Options.NativeOptions));
		}
		if (raid.Options.Raid == 7)
		{
			array2[11] = raid.Options.NativeOptions[4];
		}
		if (raid.Options.Raid == 11)
		{
			array2[11] = raid.Options.NativeOptions[4];
			array2[25] = raid.Options.NativeTail;
		}
		if (raid.Options.Raid is 14 or 15)
		{
			array2[11] = raid.Options.NativeOptions[4];
		}
		int filterOffset = raid.Options.Raid == 15 ? 21 : 12;
		BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(filterOffset), raid.Options.NativeFilter);
		return new RaidRosterCn115.Record(raid.Key, raid.Options.Title.ToArray(), raid.Options.Raid, effectiveState, phase ?? raid.NativePhase, options.RecordNative38, array2, array.Single((RaidRosterCn115.Member m) => m.Actor == raid.Leader), array);
	}

	public RaidRosterCn115.Listing Listing(Cn115RaidDirectory.Snapshot raid)
	{
		RaidRosterCn115.Record record = Record(raid);
		return new RaidRosterCn115.Listing(record, Convert.FromHexString(options.DirectoryFieldsHex), record.Members.Select((RaidRosterCn115.Member m) => new RaidRosterCn115.Summary(options.DirectoryMemberRole, options.DirectoryMemberValue)).ToArray());
	}
}
