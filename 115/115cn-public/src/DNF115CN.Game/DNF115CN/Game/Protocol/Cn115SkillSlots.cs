using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115SkillSlots
{
	private readonly SqliteSkillSlotStore store;

	private readonly InitialSkillInfoCn115.Skill[] skills;

	private readonly SkillSlotRecord[] initial;

	private readonly HashSet<ushort> passive;

	private readonly byte maximum;

	public Cn115Skills? Learning { get; set; }

	public Cn115SkillSlots(SqliteSkillSlotStore store, Cn115BootstrapOptions options)
	{
		Cn115SkillSlots cn115SkillSlots = this;
		this.store = store;
		byte[] packed = Convert.FromHexString(options.TownSkillsHex);
		if (packed.Length % 3 != 0 || options.TownSkillSlots.Count != packed.Length / 3 || options.TownSkillCommandsHex.Length != packed.Length / 3)
		{
			throw new ArgumentException("Skill slot configuration does not match the skill list");
		}
		skills = (from i in Enumerable.Range(0, packed.Length / 3)
			select new InitialSkillInfoCn115.Skill(options.TownSkillSlots[i], BinaryPrimitives.ReadUInt16LittleEndian(packed.AsSpan(i * 3)), packed[i * 3 + 2], Convert.FromHexString(options.TownSkillCommandsHex[i]))).ToArray();
		InitialSkillInfoCn115.Build(options.TownSkillInfoHeader, skills);
		initial = Enumerable.Range(0, 2).SelectMany((int page) => cn115SkillSlots.skills.Select((InitialSkillInfoCn115.Skill s) => new SkillSlotRecord((byte)page, s.Slot, s.Id))).ToArray();
		passive = options.TownSkillPassiveIds.ToHashSet();
		maximum = options.SkillSlotMaximum;
		if (maximum < 22 || initial.Any((SkillSlotRecord s) => s.Slot > cn115SkillSlots.maximum))
		{
			throw new ArgumentException("Skill slot limit excludes configured or captured slots");
		}
	}

	public byte[] Build(long account, long character, uint header)
	{
		if (Learning != null)
		{
			return Learning.Build(account, character);
		}
		SkillSlotRecord[] rows = store.Read(account, character, initial);
		ValidateCatalog(rows);
		InitialSkillInfoCn115.Skill[][] pages = (from page in Enumerable.Range(0, 2)
			select (from r in rows
				where r.Page == page
				orderby r.Slot
				select skills.Single((InitialSkillInfoCn115.Skill s) => s.Id == r.SkillId) with
				{
					Slot = r.Slot
				}).ToArray()).ToArray();
		return InitialSkillInfoCn115.BuildPages(header, pages);
	}

	public void Move(long account, long character, SkillSlotCn115.Move move)
	{
		if (Learning != null)
		{
			Learning.Move(account, character, new _003C_003Ez__ReadOnlySingleElementList<SkillSlotCn115.Move>(move));
			return;
		}
		if (move.Page > 1 || move.Source > maximum || move.Destination > maximum)
		{
			throw new InvalidDataException("Skill slot is outside the configured range");
		}
		store.Change(account, character, initial, (SkillSlotRecord[] rows) =>
		{
			ValidateCatalog(rows);
			SkillSlotRecord skillSlotRecord = rows.SingleOrDefault((SkillSlotRecord r) => r.Page == move.Page && r.Slot == move.Source);
			SkillSlotRecord skillSlotRecord2 = rows.SingleOrDefault((SkillSlotRecord r) => r.Page == move.Page && r.Slot == move.Destination);
			if ((object)skillSlotRecord == null && (object)skillSlotRecord2 == null)
			{
				throw new InvalidDataException("Both skill slots are empty");
			}
			if (((object)skillSlotRecord != null && Quick(move.Destination) && passive.Contains(skillSlotRecord.SkillId)) || ((object)skillSlotRecord2 != null && Quick(move.Source) && passive.Contains(skillSlotRecord2.SkillId)))
			{
				throw new InvalidDataException("Passive skill cannot enter the quick bar");
			}
			return rows.Select((SkillSlotRecord r) =>
			{
				SkillSlotRecord result = ((r.Page == move.Page) ? ((r.Slot != move.Source) ? ((r.Slot != move.Destination) ? r : r with
				{
					Slot = move.Source
				}) : r with
				{
					Slot = move.Destination
				}) : r);
				return result;
			}).ToArray();
		});
	}

	private static bool Quick(byte slot)
	{
		if (slot >= 14)
		{
			return slot >= 198;
		}
		return true;
	}

	private void ValidateCatalog(SkillSlotRecord[] rows)
	{
		if (rows.Length != initial.Length || Enumerable.Range(0, 2).Any((int page) => !(from r in rows
			where r.Page == page
			select r.SkillId).Order().SequenceEqual(skills.Select((InitialSkillInfoCn115.Skill s) => s.Id).Order())))
		{
			throw new InvalidDataException("Saved skill catalog differs from the configured supported skills");
		}
	}
}
