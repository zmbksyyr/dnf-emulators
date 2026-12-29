using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// N19 (opcode 19) initial skill pages. Two independent pages are sent per character.
/// Per-job pages come from <c>townSkillPagesByJob</c> (catalogued PVF-derived slices);
/// jobs without an entry keep the historical single-set <c>townSkillSlots</c> shape, so
/// existing professions stay byte-identical. When a live PVF skill catalog is attached the
/// whole class defers to <see cref="Cn115Skills"/> (per-character PVF grants).
/// </summary>
public sealed class Cn115SkillSlots
{
	private sealed record JobSlots(InitialSkillInfoCn115.Skill[][] Pages)
	{
		public HashSet<ushort> Passive { get; init; } = new HashSet<ushort>();

		public InitialSkillInfoCn115.Skill[] Skills { get; } = Pages.SelectMany((InitialSkillInfoCn115.Skill[] p) => p).GroupBy((InitialSkillInfoCn115.Skill s) => s.Id).Select((IGrouping<ushort, InitialSkillInfoCn115.Skill> g) => g.First()).ToArray();

		public SkillSlotRecord[] Initial { get; } = (from page in Enumerable.Range(0, Pages.Length) from s in Pages[page] select new SkillSlotRecord((byte)page, s.Slot, s.Id)).ToArray();

		public ushort[] Ids(byte page)
		{
			return (from s in Pages[page] select s.Id).Order().ToArray();
		}
	}

	private readonly SqliteSkillSlotStore store;

	private readonly Dictionary<byte, JobSlots> byJob;

	private readonly JobSlots fallback;

	private readonly byte maximum;

	public Cn115Skills? Learning { get; set; }

	public Cn115SkillSlots(SqliteSkillSlotStore store, Cn115BootstrapOptions options)
	{
		this.store = store;
		fallback = new JobSlots(new InitialSkillInfoCn115.Skill[2][]
		{
			ParsePage(options.TownSkillSlots, options.TownSkillsHex, options.TownSkillCommandsHex, "townSkillSlots"),
			ParsePage(options.TownSkillSlots, options.TownSkillsHex, options.TownSkillCommandsHex, "townSkillSlots")
		})
		{
			Passive = options.TownSkillPassiveIds.ToHashSet()
		};
		byJob = new Dictionary<byte, JobSlots>();
		foreach (KeyValuePair<byte, TownSkillPagesOptions> item in options.TownSkillPagesByJob)
		{
			string description = "townSkillPagesByJob[" + item.Key + "]";
			if (item.Value.Pages.Count != 2)
			{
				throw new ArgumentException(description + " must declare exactly two skill pages");
			}
			byJob[item.Key] = new JobSlots(item.Value.Pages.Select((TownSkillPageOptions p) => ParsePage(p.Slots, p.SkillsHex, p.CommandsHex, description)).ToArray())
			{
				Passive = ((item.Value.PassiveIds == null) ? options.TownSkillPassiveIds : item.Value.PassiveIds).ToHashSet()
			};
		}
		maximum = options.SkillSlotMaximum;
		if (maximum < 22)
		{
			throw new ArgumentException("Skill slot limit excludes configured or captured slots");
		}
		foreach (KeyValuePair<byte, JobSlots> item2 in byJob)
		{
			if (item2.Value.Initial.Any((SkillSlotRecord s) => s.Slot > maximum))
			{
				throw new ArgumentException($"Skill slot limit excludes job {item2.Key} slots");
			}
		}
		if (fallback.Initial.Any((SkillSlotRecord s) => s.Slot > maximum))
		{
			throw new ArgumentException("Skill slot limit excludes configured or captured slots");
		}
	}

	public bool HasJob(byte job)
	{
		return byJob.ContainsKey(job);
	}

	private static InitialSkillInfoCn115.Skill[] ParsePage(IReadOnlyList<byte> slots, string skillsHex, string[] commandsHex, string description)
	{
		byte[] packed = Convert.FromHexString(skillsHex);
		if (packed.Length % 3 != 0 || slots.Count != packed.Length / 3 || commandsHex.Length != slots.Count)
		{
			throw new ArgumentException(description + " skill slot configuration does not match the skill list");
		}
		if (slots.Count == 0)
		{
			throw new ArgumentException(description + " declares an empty skill page");
		}
		return Enumerable.Range(0, slots.Count).Select((int i) => new InitialSkillInfoCn115.Skill(slots[i], BinaryPrimitives.ReadUInt16LittleEndian(packed.AsSpan(i * 3)), packed[i * 3 + 2], Convert.FromHexString(commandsHex[i]))).ToArray();
	}

	private JobSlots For(byte job)
	{
		return byJob.GetValueOrDefault(job) ?? fallback;
	}

	private bool Matches(SkillSlotRecord[] rows, JobSlots set)
	{
		return rows.Length == set.Initial.Length && Enumerable.Range(0, 2).All((int page) => (from r in rows
			where r.Page == page
			select r.SkillId).Order().SequenceEqual(set.Ids((byte)page)));
	}

	private SkillSlotRecord[] Position(long account, long character, JobSlots set)
	{
		SkillSlotRecord[] rows = store.Read(account, character, set.Initial);
		if (Matches(rows, set))
		{
			return rows;
		}
		return store.Change(account, character, set.Initial, (SkillSlotRecord[] _) => set.Initial);
	}

	public byte[] Build(long account, long character, uint header, byte job)
	{
		if (Learning != null)
		{
			return Learning.Build(account, character);
		}
		JobSlots set = For(job);
		SkillSlotRecord[] rows = Position(account, character, set);
		InitialSkillInfoCn115.Skill[] skills = set.Skills;
		InitialSkillInfoCn115.Skill[][] pages = (from page in Enumerable.Range(0, 2)
			select (from r in rows
				where r.Page == page
				orderby r.Slot
				select skills.Single((InitialSkillInfoCn115.Skill s) => s.Id == r.SkillId)with
				{
					Slot = r.Slot
				}).ToArray()).ToArray();
		return InitialSkillInfoCn115.BuildPages(header, pages);
	}

	public void Move(long account, long character, byte job, SkillSlotCn115.Move move)
	{
		if (Learning != null)
		{
			Learning.Move(account, character, new global::_003C_003Ez__ReadOnlySingleElementList<SkillSlotCn115.Move>(move));
			return;
		}
		if (move.Page > 1 || move.Source > maximum || move.Destination > maximum)
		{
			throw new InvalidDataException("Skill slot is outside the configured range");
		}
		JobSlots set = For(job);
		store.Change(account, character, set.Initial, delegate(SkillSlotRecord[] rows)
		{
			SkillSlotRecord skillSlotRecord = rows.SingleOrDefault((SkillSlotRecord r) => r.Page == move.Page && r.Slot == move.Source);
			SkillSlotRecord skillSlotRecord2 = rows.SingleOrDefault((SkillSlotRecord r) => r.Page == move.Page && r.Slot == move.Destination);
			if ((object)skillSlotRecord == null && (object)skillSlotRecord2 == null)
			{
				throw new InvalidDataException("Both skill slots are empty");
			}
			if (((object)skillSlotRecord != null && Quick(move.Destination) && set.Passive.Contains(skillSlotRecord.SkillId)) || ((object)skillSlotRecord2 != null && Quick(move.Source) && set.Passive.Contains(skillSlotRecord2.SkillId)))
			{
				throw new InvalidDataException("Passive skill cannot enter the quick bar");
			}
			return rows.Select((SkillSlotRecord r) => (r.Page == move.Page) ? ((r.Slot != move.Source) ? ((r.Slot != move.Destination) ? r : r with
			{
				Slot = move.Source
			}) : r with
			{
				Slot = move.Destination
			}) : r).ToArray();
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
}
