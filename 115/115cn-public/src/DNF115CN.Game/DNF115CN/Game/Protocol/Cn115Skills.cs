using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Skills(SqliteSkillStore store, PvfSkillCatalog catalog, ICharacterStore characters, Cn115BootstrapOptions options, Cn115Premiums? premiums = null)
{
	private readonly byte[] awakeningLevels = AwakeningLevels(options);

    public PvfQuestChain? AwakeningQuests { get; init; }

	public PvfSkillCatalog Catalog => catalog;

    public Cn115GmDropRules? GmRules { get; init; }
    public bool EarlyCustomization => GmRules?.Snapshot.EarlySkillCustomization == true;
    private bool CanCustomize(CharacterRecord character) => CustomizationUnlocked(character, EarlyCustomization);

    private SkillPageRecord VisiblePage(CharacterRecord character, SkillPageRecord page)
    {
        if (!CanCustomize(character))
            return page with { Points = 0, Enhancement = new byte[21], Evolution = new byte[40] };
        int active = ActiveEvolutions(page.Evolution);
        if (page.Points != 0 || active <= (EarlyCustomization ? 8 : options.SkillCustomizationPoints)) return page;
        int budget = CustomizationBudget(character);
        if (active <= budget) return page;
        var visible = (byte[])page.Evolution.Clone();
        for (int i = 0; i < visible.Length; i += 8)
        {
            if (!IsActiveEvolution(visible.AsSpan(i)) || --budget >= 0) continue;
            Array.Clear(visible, i, 8);
            visible[i + 2] = 3;
            visible[i + 7] = 1;
        }
        return page with { Evolution = visible };
    }

	public sealed record ComboSaveResult(bool Sanitized, string? Summary);

	public void SaveCombos(CharacterRecord character, ComboSkillsCn115.Page request)
	{
		_ = SaveCombosWithReport(character, request);
	}

	public ComboSaveResult SaveCombosWithReport(CharacterRecord character, ComboSkillsCn115.Page request)
	{
		List<string>? skipped = null;
		byte job = character.Job;
		Change(character, (CharacterRecord current, SkillPageRecord[] pages) =>
		{
			job = current.Job;
			skipped = null;
			if (request.Index > 1)
			{
				throw new InvalidDataException($"Invalid combo page {request.Index}");
			}
			PvfSkillCatalog.Profession profession = catalog.For(current.Job);
			HashSet<ushort> hashSet = (from s in profession.Skills
				where s.ComboSet != null
				select s.Id).ToHashSet();
			if (hashSet.Count == 0 || request.Cells.Length > hashSet.Count)
			{
				throw new InvalidDataException($"Profession {current.Job} has no matching combo cells (slots={hashSet.Count}, requested={request.Cells.Length})");
			}
			SkillPageRecord skillPageRecord = pages[request.Index];
			HashSet<ushort> known = skillPageRecord.Skills.Select((LearnedSkillRecord s) => s.Id).ToHashSet();
			HashSet<ushort> used = new HashSet<ushort>();
			Dictionary<ushort, ushort[]> dictionary = new Dictionary<ushort, ushort[]>();
			ComboSkillsCn115.Cell[] cells = request.Cells;
			foreach (ComboSkillsCn115.Cell cell in cells)
			{
				if (!hashSet.Contains(cell.Skill) || !known.Contains(cell.Skill) || cell.Chain.Length > 255 || dictionary.ContainsKey(cell.Skill))
				{
					throw new InvalidDataException($"Combo slot {cell.Skill} is unavailable or duplicated on job={current.Job} page={request.Index}");
				}
				List<ushort> chain = new List<ushort>(cell.Chain.Length);
				foreach (ushort id in cell.Chain)
				{
					if (!profession.ById.TryGetValue(id, out PvfSkillCatalog.Skill? value))
					{
						throw new InvalidDataException($"Unknown combo skill {id} in slot {cell.Skill} on job={current.Job} page={request.Index}");
					}
					if (!known.Contains(id))
					{
						(skipped ??= new List<string>()).Add($"unlearned:{id}@{cell.Skill}");
						continue;
					}
					if (value.Passive)
					{
						(skipped ??= new List<string>()).Add($"passive:{id}@{cell.Skill}");
						continue;
					}
					if (value.ComboSet != null)
					{
						(skipped ??= new List<string>()).Add($"comboset:{id}@{cell.Skill}");
						continue;
					}
					if (!used.Add(id))
					{
						(skipped ??= new List<string>()).Add($"dup:{id}@{cell.Skill}");
						continue;
					}
					chain.Add(id);
				}
				dictionary[cell.Skill] = chain.ToArray();
			}
			pages[request.Index] = skillPageRecord with
			{
				Combos = dictionary
			};
			return pages;
		});
		return skipped == null
			? new ComboSaveResult(false, null)
			: new ComboSaveResult(true, $"job={job} page={request.Index} stripped=[{string.Join(", ", skipped)}]");
	}

	public void ClearCombos(CharacterRecord character, byte page)
	{
		SaveCombos(character, new ComboSkillsCn115.Page(page, Array.Empty<ComboSkillsCn115.Cell>()));
	}

	private static Dictionary<ushort, ushort[]>? ReconcileCombos(SkillPageRecord page)
	{
		if (page.Combos == null)
		{
			return null;
		}
		HashSet<ushort> known = page.Skills.Select((LearnedSkillRecord s) => s.Id).ToHashSet();
		return page.Combos.Where((KeyValuePair<ushort, ushort[]> c) => known.Contains(c.Key)).ToDictionary((KeyValuePair<ushort, ushort[]> c) => c.Key, (KeyValuePair<ushort, ushort[]> c) => c.Value.Where(known.Contains).ToArray());
	}

	public async Task RestoreCombosAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, SkillPageRecord[]? pages = null)
	{
		if (!catalog.For(character.Job).Skills.Any((PvfSkillCatalog.Skill s) => s.ComboSet != null))
		{
			return;
		}
		ComboSkillsCn115.Page[] array = (from row in (pages ?? Read(character)).Select((SkillPageRecord p, int i) => (p: p, i: i))
			where row.p.Combos != null
			select new ComboSkillsCn115.Page((byte)row.i, row.p.Combos.OrderBy((KeyValuePair<ushort, ushort[]> c) => c.Key).Select((KeyValuePair<ushort, ushort[]> c) => new ComboSkillsCn115.Cell(c.Key, c.Value)).ToArray())).ToArray();
		if (array.Length != 0)
		{
			byte[] array2 = SkillLearningCn115.Pad(ComboSkillsCn115.Restore(array), 8);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 433, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 433, array2, encrypt: true)), "CN115 saved combo pages", ct);
		}
	}

	private CharacterRecord Owned(long account, long character)
	{
		return characters.Find(account, character) ?? throw new InvalidDataException("Skill character is not owned");
	}

	private static byte[] AwakeningLevels(Cn115BootstrapOptions options)
	{
		byte[] array = options.SkillAwakeningLevels.ToArray();
		if (array.Length != 3 || array[0] == 0 || array[0] >= array[1] || array[1] >= array[2])
		{
			throw new ArgumentException("Expected three increasing awakening level thresholds");
		}
		return array;
	}

	private int Bonus(CharacterRecord c)
	{
		return premiums?.SkillLevelBonus(c.AccountId) ?? 0;
	}

	private SkillPageRecord Initial(CharacterRecord character)
	{
		PvfSkillCatalog.Profession profession = catalog.For(character.Job);
		Dictionary<ushort, byte> source = catalog.FreeSkills(character, character.Awakening, Bonus(character));
		List<LearnedSkillRecord> list = new List<LearnedSkillRecord>();
		foreach (KeyValuePair<ushort, byte> item in source.OrderBy((KeyValuePair<ushort, byte> g) => profession.ById[g.Key].ComboSet == null))
		{
			PvfSkillCatalog.Skill skill = profession.ById[item.Key];
			bool quick = DefaultQuickSlot(skill);
			list.Add(new LearnedSkillRecord(Allocate(list, quick), item.Key, item.Value));
		}
		return new SkillPageRecord(list.OrderBy((LearnedSkillRecord s) => s.Slot).ToArray(), CanCustomize(character) ? EmptyOptions(7) : new byte[21], CanCustomize(character) ? EmptyOptions(8) : new byte[40], Points(character, new byte[40]));
	}

	private static bool DefaultQuickSlot(PvfSkillCatalog.Skill skill) =>
        !skill.Passive && (skill.Command.Length != 0 || skill.ComboSet != null);

    private static byte Allocate(IReadOnlyList<LearnedSkillRecord> rows, bool quick)
	{
		HashSet<byte> hashSet = rows.Select((LearnedSkillRecord s) => s.Slot).ToHashSet();
		if (quick)
		{
			for (byte b = 0; b < 14; b++)
			{
				if (!hashSet.Contains(b))
				{
					return b;
				}
			}
		}
		for (int num = 14; num < 198; num++)
		{
			if (!hashSet.Contains((byte)num))
			{
				return (byte)num;
			}
		}
		throw new InvalidDataException("Skill reserve is full");
	}

	private SkillPageRecord[] Initialize(CharacterRecord character, SkillSlotRecord[] saved)
	{
		SkillPageRecord initial = Initial(character);
		return Enumerable.Range(0, 2).Select((int page) =>
		{
			List<LearnedSkillRecord> rows = new List<LearnedSkillRecord>();
			foreach (SkillSlotRecord row in saved.Where((SkillSlotRecord s) => s.Page == page))
			{
				LearnedSkillRecord learnedSkillRecord = initial.Skills.SingleOrDefault((LearnedSkillRecord s) => s.Id == row.SkillId);
				if ((object)learnedSkillRecord == null)
				{
					// A catalog removed with a MOD can leave rows in the older slot-only save.
                    if (!catalog.For(character.Job).ById.ContainsKey(row.SkillId)) continue;
                    throw new InvalidDataException("Legacy slot skill is absent from profession grants");
				}
				rows.Add(learnedSkillRecord with
				{
					Slot = row.Slot
				});
			}
			foreach (LearnedSkillRecord item in initial.Skills.Where((LearnedSkillRecord s) => rows.All((LearnedSkillRecord r) => r.Id != s.Id)))
			{
				rows.Add(item with
				{
					Slot = Allocate(rows, DefaultQuickSlot(catalog.For(character.Job).ById[item.Id]))
				});
			}
			return initial with
			{
				Skills = rows.OrderBy((LearnedSkillRecord s) => s.Slot).ToArray()
			};
		}).ToArray();
	}

	private SkillPageRecord[] Change(CharacterRecord character, Func<CharacterRecord, SkillPageRecord[], SkillPageRecord[]> change)
	{
		return store.ChangeCharacter(character.AccountId, character.Id, Initialize, (CharacterRecord current, SkillPageRecord[] pages) => (Awakening: current.Awakening, Pages: change(current, Reconcile(current, pages)))).Pages;
	}

	public CharacterRecord Awaken(long account, long character, byte target)
	{
		if ((target < 1 || target > 3) ? true : false)
		{
			throw new InvalidDataException("Invalid awakening target");
		}
		return store.ChangeCharacter(account, character, Initialize, (CharacterRecord current, SkillPageRecord[] pages) =>
		{
			if (!catalog.For(current.Job).SupportsAwakening(current.Growth, target))
			{
				throw new InvalidDataException("Awakening is absent from this PVF profession branch");
			}
			if (target <= current.Awakening)
			{
				return (Awakening: current.Awakening, Pages: Reconcile(current, pages));
			}
			if (target != current.Awakening + 1 || current.Level < awakeningLevels[target - 1])
			{
				throw new InvalidDataException("Awakening stage or level prerequisite is not met");
			}
			CharacterRecord character2 = current with
			{
				Awakening = target
			};
			return (Awakening: target, Pages: Reconcile(character2, pages));
		}, (owner, id) => AwakeningQuests?.IsFirstAwakeningQuest(owner, id) == true).Character;
	}

	public Handlers.Cn110SkillGuides? Guides { get; set; }

    private SkillPageRecord[] Reconcile(CharacterRecord character, SkillPageRecord[] pages)
	{
		Dictionary<ushort, byte> free = catalog.FreeSkills(character, character.Awakening, Bonus(character));
		IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> rules = catalog.For(character.Job).ById;
		return pages.Select((SkillPageRecord page) =>
		{
			List<LearnedSkillRecord> rows = page.Skills.Where(skill => rules.ContainsKey(skill.Id)).ToList();
			foreach (KeyValuePair<ushort, byte> grant in free)
			{
				int num = rows.FindIndex((LearnedSkillRecord s) => s.Id == grant.Key);
				if (num >= 0)
				{
					rows[num] = rows[num] with
					{
						Level = Math.Max(rows[num].Level, grant.Value)
					};
				}
				else
				{
					rows.Add(new LearnedSkillRecord(Allocate(rows, DefaultQuickSlot(rules[grant.Key])), grant.Key, grant.Value));
				}
			}
			for (int num2 = rows.Count - 1; num2 >= 0; num2--)
			{
				LearnedSkillRecord learnedSkillRecord = rows[num2];
				int num3 = Math.Max(free.GetValueOrDefault(learnedSkillRecord.Id), rules[learnedSkillRecord.Id].Limit(character.Growth, character.Awakening, character.Level, Bonus(character)));
				if (learnedSkillRecord.Level > num3)
				{
					if (num3 == 0)
					{
						rows.RemoveAt(num2);
					}
					else
					{
						rows[num2] = learnedSkillRecord with
						{
							Level = checked((byte)num3)
						};
					}
				}
			}
			bool flag;
			do
			{
				flag = false;
				LearnedSkillRecord[] array = rows.ToArray();
				foreach (LearnedSkillRecord learnedSkillRecord2 in array)
				{
					if (learnedSkillRecord2.Level > free.GetValueOrDefault(learnedSkillRecord2.Id))
					{
						int[] required = rules[learnedSkillRecord2.Id].Prerequisites;
						if (!Enumerable.Range(0, required.Length / 2).All((int i) => (rows.FirstOrDefault((LearnedSkillRecord s) => s.Id == required[i * 2])?.Level ?? 0) >= required[i * 2 + 1]))
						{
							rows.Remove(learnedSkillRecord2);
							byte valueOrDefault = free.GetValueOrDefault(learnedSkillRecord2.Id);
							if (valueOrDefault > 0)
							{
								rows.Add(learnedSkillRecord2 with
								{
									Level = valueOrDefault
								});
							}
							flag = true;
						}
					}
				}
			}
			while (flag);
			SkillPageRecord skillPageRecord = page with
			{
				Skills = rows.OrderBy((LearnedSkillRecord s) => s.Slot).ToArray()
			};
			try
			{
				RemainingSp(character, skillPageRecord);
			}
			catch (InvalidDataException)
			{
				skillPageRecord = skillPageRecord with
				{
					Skills = (from s in rows
						where free.ContainsKey(s.Id)
						select s with
						{
							Level = free[s.Id]
						} into s
						orderby s.Slot
						select s).ToArray()
				};
			}
			byte[] array2 = skillPageRecord.Enhancement.ToArray();
			byte[] array3 = skillPageRecord.Evolution.ToArray();
			ClearMissingOptions(array2, 7, skillPageRecord.Skills);
			ClearMissingOptions(array3, 8, skillPageRecord.Skills);
			if (CanCustomize(character))
			{
				NormalizeEmptyOptions(array2, 7);
				NormalizeEmptyOptions(array3, 8);
			}
            // Keep valid choices dormant if the GM disables early customization.
			return skillPageRecord with
			{
				Enhancement = array2,
				Evolution = array3,
				Points = Points(character, array3),
				Combos = ReconcileCombos(skillPageRecord)
			};
		}).ToArray();
	}

	private static void ClearMissingOptions(byte[] bytes, int width, LearnedSkillRecord[] skills)
	{
		for (int i = 0; i < bytes.Length; i += width)
		{
			ushort id = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i));
			if (id != 0 && !skills.Any((LearnedSkillRecord s) => s.Id == id))
			{
				Array.Clear(bytes, i, width);
				bytes[i + 2] = 3;
				if (width == 8)
				{
					bytes[i + 7] = 1;
				}
				else
				{
					bytes[i + 6] = 2;
				}
			}
		}
	}

	public SkillPageRecord[] Read(CharacterRecord character)
	{
		return Change(character, (CharacterRecord _, SkillPageRecord[] p) => p).Select(p => VisiblePage(character, p)).ToArray();
	}

	/// <summary>
	/// Pure read-only skill page view (never takes a SQLite write lock).
	/// Safe for high-frequency tactics building, BuffSwap inspection, and N1382 snapshots.
	/// </summary>
	public SkillPageRecord[] ReadReadOnly(CharacterRecord character)
	{
		var (fresh, saved, legacySlots) = store.ReadReadOnly(character.AccountId, character.Id);
		SkillPageRecord[] pages = saved ?? Initialize(fresh, legacySlots);
		return Preview(fresh, pages);
	}

	public byte SelectPreferredSkillPageIndex(CharacterRecord character, SkillPageRecord[] pages)
	{
		if (pages.Length < 2)
		{
			return 0;
		}
		int sp0 = SpentSp(character, pages[0]);
		int sp1 = SpentSp(character, pages[1]);
		if (sp0 <= 0 && sp1 > 0)
		{
			return 1;
		}
		return 0;
	}

	internal int SpentSp(CharacterRecord character, SkillPageRecord page)
	{
		Dictionary<ushort, byte> free = catalog.FreeSkills(character, character.Awakening, Bonus(character));
		IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId = catalog.For(character.Job).ById;
		int spent = 0;
		foreach (LearnedSkillRecord learned in page.Skills)
		{
			if (!byId.TryGetValue(learned.Id, out PvfSkillCatalog.Skill? sk))
			{
				continue;
			}
			for (int lv = free.GetValueOrDefault(learned.Id) + 1; lv <= learned.Level; lv++)
			{
				spent = checked(spent + sk.CostAt(lv));
			}
		}
		return spent;
	}

	public SkillPageRecord[] Preview(CharacterRecord character, SkillPageRecord[] prepared)
	{
		return Reconcile(character, prepared).Select(p => VisiblePage(character, p)).ToArray();
	}

	public ushort RemainingSp(CharacterRecord character, SkillPageRecord page)
	{
		Dictionary<ushort, byte> dictionary = catalog.FreeSkills(character, character.Awakening, Bonus(character));
		IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId = catalog.For(character.Job).ById;
		int num = 0;
		LearnedSkillRecord[] skills = page.Skills;
		foreach (LearnedSkillRecord learnedSkillRecord in skills)
		{
			for (int j = dictionary.GetValueOrDefault(learnedSkillRecord.Id) + 1; j <= learnedSkillRecord.Level; j++)
			{
				num = checked(num + byId[learnedSkillRecord.Id].CostAt(j));
			}
		}
		int num2 = catalog.TotalSp(character.Level) + store.GmBonus(character.AccountId, character.Id).Sp - num;
		if (num2 < 0)
		{
			throw new InvalidDataException("Insufficient SP");
		}
		return checked((ushort)num2);
	}

	public (SkillPageRecord Page, SkillLearningCn115.Learned[] Changes, bool CustomizationKept) Learn(CharacterRecord character, SkillLearningCn115.Learn request, bool completeCustomization = true,
        string? replayKeyR140 = null, byte[]? responseTrailerR140 = null)
	{
		List<SkillLearningCn115.Learned> changed = new List<SkillLearningCn115.Learned>();
		bool kept = false;
        using var replayScopeR140 = replayKeyR140 == null ? null : Cn110SkillAtomicReplayR140.Begin(character.AccountId, character.Id, replayKeyR140,
            (current, pages) =>
            {
                if (responseTrailerR140 == null) throw new InvalidOperationException("Missing skill replay trailer");
                var page = VisiblePage(current, pages[request.Page]);
                var wire = kept ? request with { Evolution = page.Evolution } : request;
                return SkillLearningCn115.Success(wire, RemainingSp(current, page), 0, changed.ToArray(), page.Points, responseTrailerR140);
            });
		return (Page: VisiblePage(character, Change(character, (CharacterRecord current, SkillPageRecord[] pages) =>
		{
			SkillPageRecord skillPageRecord = pages[request.Page];
			List<LearnedSkillRecord> list = skillPageRecord.Skills.ToList();
			IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId = catalog.For(current.Job).ById;
			Dictionary<ushort, byte> free = catalog.FreeSkills(current, current.Awakening, Bonus(current));
			SkillLearningCn115.Change[] changes = request.Changes;
			foreach (SkillLearningCn115.Change change in changes)
			{
				if (!byId.TryGetValue(change.Id, out var value))
				{
					throw new InvalidDataException("Unknown profession skill");
				}
				LearnedSkillRecord learnedSkillRecord = list.SingleOrDefault((LearnedSkillRecord s) => s.Id == change.Id);
				int num = checked((learnedSkillRecord?.Level ?? 0) + change.Delta);
				if (num < free.GetValueOrDefault(change.Id) || num < 0 || num > 255 || (change.Delta > 0 && num > value.Limit(current.Growth, current.Awakening, current.Level, Bonus(current))))
				{
					throw new InvalidDataException($"Skill {change.Id} exceeds profession/level limits");
				}
				byte slot = learnedSkillRecord?.Slot ?? Allocate(list, quick: false);
				if ((object)learnedSkillRecord != null)
				{
					list.Remove(learnedSkillRecord);
				}
				if (num != 0)
				{
					list.Add(new LearnedSkillRecord(slot, change.Id, (byte)num));
				}
				changed.Add(new SkillLearningCn115.Learned(slot, change.Id, (byte)num));
			}
			foreach (LearnedSkillRecord item in list.Where((LearnedSkillRecord s) => s.Level > free.GetValueOrDefault(s.Id)))
			{
				int[] prerequisites = byId[item.Id].Prerequisites;
				int i2;
				for (i2 = 0; i2 < prerequisites.Length; i2 += 2)
				{
					if (list.FirstOrDefault((LearnedSkillRecord s) => s.Id == prerequisites[i2])?.Level < prerequisites[i2 + 1] || list.All((LearnedSkillRecord s) => s.Id != prerequisites[i2]))
					{
						throw new InvalidDataException($"Skill {item.Id} prerequisite is not met");
					}
				}
			}
			var previousEvolution = skillPageRecord.Evolution;
            kept = !completeCustomization && request.EvolutionRows == 5 && ActiveEvolutions(skillPageRecord.Evolution) > 5;
			byte[] array = (kept ? null : request.Evolution);
			ValidateOptions(current, request.Enhancement, 7, list);
			ValidateOptions(current, array, 8, list);
			skillPageRecord = skillPageRecord with
			{
				Skills = list.OrderBy((LearnedSkillRecord s) => s.Slot).ToArray(),
				Enhancement = (request.Enhancement?.ToArray() ?? skillPageRecord.Enhancement.ToArray()),
				Evolution = (((array != null) ? array.ToArray() : null) ?? skillPageRecord.Evolution.ToArray())
			};
			ClearMissingOptions(skillPageRecord.Enhancement, 7, skillPageRecord.Skills);
			ClearMissingOptions(skillPageRecord.Evolution, 8, skillPageRecord.Skills);
			int selected = ActiveEvolutions(skillPageRecord.Evolution);
            if (array != null && selected > CustomizationBudget(current) &&
                selected >= ActiveEvolutions(previousEvolution) && !array.AsSpan().SequenceEqual(previousEvolution))
			{
				throw new InvalidDataException("Insufficient skill customization points");
			}
			skillPageRecord = skillPageRecord with
			{
				Points = Points(current, skillPageRecord.Evolution),
				Combos = ReconcileCombos(skillPageRecord)
			};
			RemainingSp(current, skillPageRecord);
			pages[request.Page] = skillPageRecord;
			return pages;
		})[request.Page]), Changes: changed.ToArray(), CustomizationKept: kept);
	}

	public void Reset(CharacterRecord character, byte page)
	{
		Change(character, (CharacterRecord current, SkillPageRecord[] pages) =>
		{
			SkillPageRecord skillPageRecord = Initial(current);
			byte[] enhancement = skillPageRecord.Enhancement;
			byte[] evolution = skillPageRecord.Evolution;
			for (int i = 0; i < 3; i++)
			{
				enhancement[i * 7 + 2] = 3;
				enhancement[i * 7 + 6] = 2;
			}
			for (int j = 0; j < 5; j++)
			{
				evolution[j * 8 + 2] = 3;
				evolution[j * 8 + 7] = 1;
			}
			pages[page] = skillPageRecord with
			{
				Enhancement = enhancement,
				Evolution = evolution,
				Commands = pages[page].Commands,
				SkillSwitches = pages[page].SkillSwitches?.ToArray(),
                EquipmentSkillSlots = pages[page].EquipmentSkillSlots?.ToArray(),
                EquipmentSkillCommands = pages[page].EquipmentSkillCommands?.ToArray(),
				Preset = pages[page].Preset,
                ComboPresets = pages[page].ComboPresets,
                NativeComboSlots = pages[page].NativeComboSlots,
                NativeComboSelection = pages[page].NativeComboSelection,
				Combos = ((pages[page].Combos == null) ? null : new Dictionary<ushort, ushort[]>()),
				Points = Points(current, evolution)
			};
			return pages;
		});
	}

	public void Move(long account, long character, IReadOnlyList<SkillSlotCn115.Move> moves)
	{
		CharacterRecord characterRecord = Owned(account, character);
		IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> rules = catalog.For(characterRecord.Job).ById;
		Change(characterRecord, (CharacterRecord _, SkillPageRecord[] pages) =>
		{
			foreach (SkillSlotCn115.Move move in moves)
			{
				if (move.Page > 1 || move.Source > options.SkillSlotMaximum || move.Destination > options.SkillSlotMaximum)
				{
					throw new InvalidDataException("Invalid skill slot range");
				}
				SkillPageRecord skillPageRecord = pages[move.Page];
				LearnedSkillRecord learnedSkillRecord = skillPageRecord.Skills.SingleOrDefault((LearnedSkillRecord s) => s.Slot == move.Source);
				LearnedSkillRecord learnedSkillRecord2 = skillPageRecord.Skills.SingleOrDefault((LearnedSkillRecord s) => s.Slot == move.Destination);
				if ((object)learnedSkillRecord == null && (object)learnedSkillRecord2 == null)
				{
					throw new InvalidDataException("Both skill slots are empty");
				}
				if (((object)learnedSkillRecord != null && rules[learnedSkillRecord.Id].Passive && Quick(move.Destination)) || ((object)learnedSkillRecord2 != null && rules[learnedSkillRecord2.Id].Passive && Quick(move.Source)))
				{
					throw new InvalidDataException("Passive skill cannot enter quick bar");
				}
				pages[move.Page] = skillPageRecord with
				{
					Skills = (from s in skillPageRecord.Skills.Select((LearnedSkillRecord s) =>
						{
							LearnedSkillRecord result = ((s.Slot != move.Source) ? ((s.Slot != move.Destination) ? s : s with
							{
								Slot = move.Source
							}) : s with
							{
								Slot = move.Destination
							});
							return result;
						})
						orderby s.Slot
						select s).ToArray()
				};
			}
			return pages;
		});
		static bool Quick(byte slot)
		{
			if (slot >= 14)
			{
				return slot >= 198;
			}
			return true;
		}
	}

	public byte[] Build(long account, long character)
	{
		CharacterRecord owned = Owned(account, character);
        return Build(owned, Read(owned));
    }

    internal byte[] Build(CharacterRecord owned, SkillPageRecord[] pages)
    {
        IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> rules = catalog.For(owned.Job).ById;
		return InitialSkillInfoCn115.BuildState(owned.Level, (from page in pages
			select new InitialSkillInfoCn115.Page(RemainingSp(owned, page), 0u, page.Skills.Select((LearnedSkillRecord s) => new InitialSkillInfoCn115.Skill(s.Slot, s.Id, s.Level, page.Commands?.GetValueOrDefault(s.Id) ?? rules[s.Id].Command)).ToArray(), page.Points, page.Enhancement, page.Evolution)).ToArray());
	}

	public byte[] Notification(CharacterRecord character, byte[] keys)
	{
		return GamePacketCn115.Seal(0, 19, Cn115PacketCipher.Transform(keys, 19, SkillLearningCn115.Pad(Build(character.AccountId, character.Id), 8), encrypt: true));
	}

	public TownSlayerStatsCn115.SkillPage[] Stats(CharacterRecord character, SkillPageRecord[]? pages = null)
	{
		return (pages ?? Read(character)).Select((SkillPageRecord page) =>
		{
			byte[] array = new byte[53];
			for (int i = 0; i < 3; i++)
			{
				page.Enhancement.AsSpan(i * 7, 6).CopyTo(array.AsSpan(i * 6));
			}
			for (int j = 0; j < 5; j++)
			{
				page.Evolution.AsSpan(j * 8, 7).CopyTo(array.AsSpan(18 + j * 7));
			}
			return new TownSlayerStatsCn115.SkillPage(page.Skills.Select((LearnedSkillRecord s) => new byte[3]
			{
				(byte)s.Id,
				(byte)(s.Id >> 8),
				s.Level
			}).ToArray(), array);
		}).ToArray();
	}

    internal void SaveEquipmentSkillPreference(CharacterRecord character, ushort opcode, byte[] body)
    {
        bool commands = opcode == 2257;
        if (opcode is not (2255 or 2257) || body.Length != (commands ? 96 : 88) || body[1] != (commands ? 10 : 40))
            throw new InvalidDataException("Invalid equipment skill preference header");
        byte[] state = body.AsSpan(2, 80).ToArray();
        ValidateEquipmentSkillData(state, commands);
        Change(character, (_, pages) => pages.Select(page => commands
            ? page with { EquipmentSkillCommands = state.ToArray() }
            : page with { EquipmentSkillSlots = state.ToArray() }).ToArray());
    }

    private static void ValidateEquipmentSkillData(byte[]? state, bool commands)
    {
        if (state == null) return;
        if (state.Length != 80) throw new InvalidDataException("Invalid equipment skill data length");
        if (commands)
            for (int i = 2; i < state.Length; i += 8)
                if (state[i] > 5) throw new InvalidDataException("Invalid equipment skill command length");
    }

    internal void ClearEquipmentSkillCommands(CharacterRecord character) =>
        Change(character, (_, pages) => pages.Select(page => page with { EquipmentSkillCommands = null }).ToArray());

    public Task RestoreEquipmentSkillAsync(GameConnectionState connection, CharacterRecord character,
        CancellationToken ct, SkillPageRecord[]? pages = null)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id ||
            connection.Cn115KeyMaterial is not { Length: 334 } keys) return Task.CompletedTask;
        pages ??= Read(character);
        var snapshot = new byte[160];
        var slots = pages.Select(p => p.EquipmentSkillSlots).FirstOrDefault(s => s != null);
        var commands = pages.Select(p => p.EquipmentSkillCommands).FirstOrDefault(s => s != null);
        ValidateEquipmentSkillData(slots, false);
        ValidateEquipmentSkillData(commands, true);
        slots?.CopyTo(snapshot, 0);
        commands?.CopyTo(snapshot, 80);
        if (!connection.Session.Owns(stamp)) return Task.CompletedTask;
        return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2609, Cn115PacketCipher.Transform(keys, 2609, snapshot, true)),
            "CN115 equipment skill bindings", ct);
    }

	public void SaveCommands(CharacterRecord character, Dictionary<ushort, byte[]> commands)
	{
		Change(character, (CharacterRecord current, SkillPageRecord[] pages) =>
		{
			IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> rules = catalog.For(current.Job).ById;
			if (commands.Keys.Any((ushort id) => !rules.ContainsKey(id)))
			{
				throw new InvalidDataException("Command skill is absent from this profession");
			}
			return pages.Select((SkillPageRecord p) => p with
			{
				Commands = commands.ToDictionary((KeyValuePair<ushort, byte[]> c) => c.Key, (KeyValuePair<ushort, byte[]> c) => c.Value.ToArray())
			}).ToArray();
		});
	}

	public void SavePreset(CharacterRecord character, byte[] preset)
		=> SavePreset(character, preset, false);

	internal void SavePreset(CharacterRecord character, byte[] preset, bool localCombo)
	{
		SkillPageRecord[] Update(CharacterRecord current, SkillPageRecord[] pages)
		{
			if (preset.Length != 14)
			{
				throw new InvalidDataException("Invalid skill preset length");
			}
			IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId = catalog.For(current.Job).ById;
			for (int i = 0; i < 4; i++)
			{
				short num = BinaryPrimitives.ReadInt16LittleEndian(preset.AsSpan(2 + i * 2));
				if (num >= 0 && !byId.ContainsKey((ushort)num))
				{
					throw new InvalidDataException("Preset skill is absent from this profession");
				}
			}
			return pages.Select((SkillPageRecord p) => p with
			{
				Preset = preset.ToArray(),
				NativeComboSelection = null
			}).ToArray();
		}
		if (!localCombo) Change(character, Update);
		else
		{
			// As with SaveExtraCombo, editing a preset must not prune dormant skills.
			store.ChangeCharacter(character.AccountId, character.Id, Initialize,
				(current, pages) => (current.Awakening, Update(current, pages)));
			_comboLog?.Write(ProtocolLogLevel.Info, "COMBO", $"C2347 saved slot=1 count={NativeCount(preset)}");
		}
	}

	public async Task RestorePresetAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, SkillPageRecord[]? pages = null)
	{
		SkillPageRecord[] array = pages ?? Read(character);
		if (LocalComboPeer(connection))
			array = SelectNativePresets(character, array);
		if (!array.All((SkillPageRecord p) => p.Preset == null))
		{
			byte[] preset = array.First((SkillPageRecord p) => p.Preset != null).Preset;
			byte[] body = SkillPreferencesCn115.Presets(array[0].Preset ?? preset, array[1].Preset ?? preset);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2758, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 2758, SkillLearningCn115.Pad(body, 16), encrypt: true)), "CN115 saved skill chain contexts", ct);
			if (LocalComboPeer(connection))
				_comboLog?.Write(ProtocolLogLevel.Info, "COMBO", $"N2758 sent slots={array[0].NativeComboSelection ?? 1},{array[1].NativeComboSelection ?? 1}");
		}
	}

	public async Task SendAsync(GameConnectionState connection, CharacterRecord character, string description, CancellationToken ct)
	{
		var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id) return;
        character = Owned(character.AccountId, character.Id);
        var pages = Read(character);
        var packet = GamePacketCn115.Seal(0, 19, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 19,
            SkillLearningCn115.Pad(Build(character, pages), 8), encrypt: true));
        if (!connection.Session.Owns(stamp)) return;
        await connection.Sink.SendAsync(packet, description, ct);
        if (!connection.Session.Owns(stamp)) return;
        await RestorePresetAsync(connection, character, ct, pages);
        if (!connection.Session.Owns(stamp)) return;
        await RestoreCombosAsync(connection, character, ct, pages);
        if (!connection.Session.Owns(stamp)) return;
        await RestoreSwitchesAsync(connection, character, ct, pages);
        if (!connection.Session.Owns(stamp)) return;
        if (Guides != null) await Guides.RestoreAsync(connection, character, ct, pages);
	}

	public static bool CustomizationUnlocked(CharacterRecord character, bool early = false)
	{
		return character.Awakening == 3 || (early && character.Level >= 1);
	}

	public static int CustomizationBudget(CharacterRecord character, int basePoints, int bonus, bool early = false)
	{
		if (!CustomizationUnlocked(character, early))
		{
			return 0;
		}
		return (int)Math.Clamp((long)(early ? 8 : basePoints) + bonus, 0L, int.MaxValue);
	}

	public static uint RemainingCustomizationPoints(int budget, byte[]? evolution)
	{
		return checked((uint)Math.Max(0, budget - ((evolution != null) ? ActiveEvolutions(evolution) : 0)));
	}

	private static byte[] EmptyOptions(int width)
	{
		byte[] array = new byte[(width == 7) ? 21 : 40];
		for (int i = 0; i < array.Length; i += width)
		{
			array[i + 2] = 3;
			if (width == 7)
			{
				array[i + 6] = 2;
			}
			else
			{
				array[i + 7] = 1;
			}
		}
		return array;
	}

	private void ValidateOptions(CharacterRecord character, byte[]? bytes, int width, IReadOnlyList<LearnedSkillRecord> skills)
	{
		if (bytes == null)
		{
			return;
		}
		bool num;
		if (width != 7)
		{
			if (bytes.Length < 40 || bytes.Length > 1632)
			{
				goto IL_003a;
			}
			num = bytes.Length % 8 != 0;
		}
		else
		{
			num = bytes.Length != 21;
		}
		if (!num && CanCustomize(character))
		{
			IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId = catalog.For(character.Job).ById;
			HashSet<ushort> hashSet = new HashSet<ushort>();
			for (int i = 0; i < bytes.Length; i += width)
			{
				ushort id = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i));
				uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i + 2));
				bool flag = num2 > 3 || bytes[i + 6] > 2 || (width == 8 && bytes[i + 7] > 1);
				if (!flag)
				{
					bool flag2 = id == 0;
					if (flag2)
					{
						bool flag3 = num2 - 1 <= 1;
						flag2 = flag3;
					}
					flag = flag2;
				}
				if (flag || (id != 0 && (!hashSet.Add(id) || skills.All((LearnedSkillRecord s) => s.Id != id))))
				{
					throw new InvalidDataException("Invalid skill customization");
				}
				flag = id == 0;
				if (!flag)
				{
					bool flag2 = ((num2 == 0 || num2 == 3) ? true : false);
					flag = flag2;
				}
				if (flag)
				{
					continue;
				}
				PvfSkillCatalog.Skill skill = byId[id];
				if (skill.ComboSet == null)
				{
					var variation = skill.Variation;
					bool allowed = variation == null ? !skill.Passive
						: (width == 7 ? variation.Intensions : variation.Options).Contains((int)num2);
					if (allowed)
					{
						continue;
					}
				}
				throw new InvalidDataException("Skill customization choice is absent from current profession rules");
			}
			return;
		}
		goto IL_003a;
		IL_003a:
		throw new InvalidDataException("Skill customization requires third awakening or the GM early unlock, and complete slots");
	}

	private uint Points(CharacterRecord character, byte[] evolution)
	{
		return RemainingCustomizationPoints(CustomizationBudget(character), evolution);
	}

	private int CustomizationBudget(CharacterRecord character)
	{
		return CustomizationBudget(character, options.SkillCustomizationPoints, store.GmBonus(character.AccountId, character.Id).Customization, EarlyCustomization);
	}

    private static bool IsActiveEvolution(ReadOnlySpan<byte> row) =>
        BinaryPrimitives.ReadUInt16LittleEndian(row) != 0 && BinaryPrimitives.ReadUInt32LittleEndian(row[2..]) is 1 or 2;

    internal static int ActiveEvolutions(byte[] evolution)
    {
        int active = 0;
        for (int i = 0; i < evolution.Length; i += 8)
            if (IsActiveEvolution(evolution.AsSpan(i))) active++;
        return active;
    }

	private static void NormalizeEmptyOptions(byte[] bytes, int width)
	{
		for (int i = 0; i < bytes.Length; i += width)
		{
			if (BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i)) == 0)
			{
				Array.Clear(bytes, i, width);
				bytes[i + 2] = 3;
				if (width == 7)
				{
					bytes[i + 6] = 2;
				}
				else
				{
					bytes[i + 7] = 1;
				}
			}
		}
	}
}
