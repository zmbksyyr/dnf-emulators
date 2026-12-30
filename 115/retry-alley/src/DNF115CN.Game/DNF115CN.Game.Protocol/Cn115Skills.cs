using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Skills(SqliteSkillStore store, PvfSkillCatalog catalog, ICharacterStore characters, Cn115BootstrapOptions options, Cn115Premiums? premiums = null)
{
	private readonly byte[] awakeningLevels = AwakeningLevels(options);

	public PvfSkillCatalog Catalog => catalog;

	public void SaveCombos(CharacterRecord character, ComboSkillsCn115.Page request)
	{
		Change(character, delegate(CharacterRecord current, SkillPageRecord[] pages)
		{
			if (request.Index > 1)
			{
				throw new InvalidDataException("Invalid combo page");
			}
			PvfSkillCatalog.Profession profession = catalog.For(current.Job);
			HashSet<ushort> hashSet = (from s in profession.Skills
				where s.ComboSet != null
				select s.Id).ToHashSet();
			if (hashSet.Count == 0 || request.Cells.Length > hashSet.Count)
			{
				throw new InvalidDataException("Profession has no matching combo cells");
			}
			SkillPageRecord skillPageRecord = pages[request.Index];
			HashSet<ushort> known = skillPageRecord.Skills.Select((LearnedSkillRecord s) => s.Id).ToHashSet();
			HashSet<ushort> used = new HashSet<ushort>();
			Dictionary<ushort, ushort[]> dictionary = new Dictionary<ushort, ushort[]>();
			ComboSkillsCn115.Cell[] cells = request.Cells;
			foreach (ComboSkillsCn115.Cell cell in cells)
			{
				if (!hashSet.Contains(cell.Skill) || !known.Contains(cell.Skill) || !dictionary.TryAdd(cell.Skill, cell.Chain.ToArray()) || cell.Chain.Length > 255 || cell.Chain.Any((ushort id) => !known.Contains(id) || !profession.ById.TryGetValue(id, out PvfSkillCatalog.Skill value) || value.Passive || value.ComboSet != null || !used.Add(id)))
				{
					throw new InvalidDataException("Combo arrangement contains unavailable or duplicate skills");
				}
			}
			pages[request.Index] = skillPageRecord with
			{
				Combos = dictionary
			};
			return pages;
		});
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
		return page.Combos.Where<KeyValuePair<ushort, ushort[]>>((KeyValuePair<ushort, ushort[]> c) => known.Contains(c.Key)).ToDictionary((KeyValuePair<ushort, ushort[]> c) => c.Key, (KeyValuePair<ushort, ushort[]> c) => c.Value.Where(known.Contains).ToArray());
	}

    public Task RestoreCombosAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
        => RestoreCombosAsync(connection, character, ct, null);

    public async Task RestoreCombosAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, Func<bool>? isCurrent)
    {
        bool Current() => isCurrent?.Invoke() != false;
        if (!Current()) return;
		if (!catalog.For(character.Job).Skills.Any((PvfSkillCatalog.Skill s) => s.ComboSet != null))
		{
			return;
		}
		ComboSkillsCn115.Page[] array = (from row in Read(character).Select((SkillPageRecord p, int i) => (p: p, i: i))
			where row.p.Combos != null
			select new ComboSkillsCn115.Page((byte)row.i, row.p.Combos.Select<KeyValuePair<ushort, ushort[]>, ComboSkillsCn115.Cell>((KeyValuePair<ushort, ushort[]> c) => new ComboSkillsCn115.Cell(c.Key, c.Value)).ToArray())).ToArray();
		if (array.Length != 0)
		{
			byte[] array2 = SkillLearningCn115.Pad(ComboSkillsCn115.Restore(array), 8);
            if (!Current()) return;
            byte[] frame = GamePacketCn115.Seal(0, 433, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 433, array2, encrypt: true));
            if (!Current()) return;
			await connection.Sink.SendAsync(frame, "CN115 saved combo pages", ct);
            if (!Current()) return;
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
			bool quick = !skill.Passive && (skill.Command.Length != 0 || skill.ComboSet != null);
			list.Add(new LearnedSkillRecord(Allocate(list, quick), item.Key, item.Value));
		}
		LearnedSkillRecord[] array = list.OrderBy((LearnedSkillRecord s) => s.Slot).ToArray();
		return new SkillPageRecord(array, CustomizationUnlocked(character) ? EmptyOptions(7) : new byte[21], CustomizationUnlocked(character) ? EmptyOptions(8) : new byte[40], Points(character, new byte[40]), null, null, DefaultCombos(profession, array));
	}

	private static Dictionary<ushort, ushort[]>? DefaultCombos(PvfSkillCatalog.Profession profession, IReadOnlyList<LearnedSkillRecord> rows)
	{
		HashSet<ushort> known = rows.Select((LearnedSkillRecord s) => s.Id).ToHashSet();
		Dictionary<ushort, ushort[]> dictionary = (from s in profession.Skills
			where s.ComboSet != null && known.Contains(s.Id)
			orderby s.Id
			select s).ToDictionary((PvfSkillCatalog.Skill s) => s.Id, (PvfSkillCatalog.Skill s) => s.ComboSet!.Where(known.Contains).ToArray());
		return (dictionary.Count == 0) ? null : dictionary;
	}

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
		return Enumerable.Range(0, 2).Select(delegate(int page)
		{
			List<LearnedSkillRecord> rows = new List<LearnedSkillRecord>();
			foreach (SkillSlotRecord row in saved.Where((SkillSlotRecord s) => s.Page == page))
			{
				LearnedSkillRecord learnedSkillRecord = initial.Skills.SingleOrDefault((LearnedSkillRecord s) => s.Id == row.SkillId);
				if ((object)learnedSkillRecord == null)
				{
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
					Slot = Allocate(rows, !catalog.For(character.Job).ById[item.Id].Passive && (catalog.For(character.Job).ById[item.Id].Command.Length != 0 || catalog.For(character.Job).ById[item.Id].ComboSet != null))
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
		=> Awaken(account, character, target, false);

	internal CharacterRecord Awaken(long account, long character, byte target, bool requireGraduation)
	{
		if ((target < 1 || target > 3) ? true : false)
		{
			throw new InvalidDataException("Invalid awakening target");
		}
		return store.ChangeCharacter(account, character, Initialize, delegate(CharacterRecord current, SkillPageRecord[] pages)
		{
			if (requireGraduation && (!current.TutorialCompleted || current.IsOdyssey || current.Growth == 0))
				throw new InvalidDataException("Awakening requires a graduated profession");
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
		}).Character;
	}

	private SkillPageRecord[] Reconcile(CharacterRecord character, SkillPageRecord[] pages)
	{
		// Both pages and their SP checks use the same active premium level for this reconciliation.
		// A later request must read the account again, including after a benefit expires.
		int levelBonus = Bonus(character);
		var gm = store.GmBonus(character.AccountId, character.Id);
		Dictionary<ushort, byte> free = catalog.FreeSkills(character, character.Awakening, levelBonus);
		PvfSkillCatalog.Profession profession = catalog.For(character.Job);
		IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> rules = profession.ById;
		return pages.Select(delegate(SkillPageRecord page)
		{
			List<LearnedSkillRecord> rows = page.Skills.ToList();
			foreach (KeyValuePair<ushort, byte> grant in free)
			{
				int num = rows.FindIndex((LearnedSkillRecord s) => s.Id == grant.Key);
				if (num >= 0)
				{
					rows[num] = rows[num]with
					{
						Level = Math.Max(rows[num].Level, grant.Value)
					};
				}
				else
				{
					rows.Add(new LearnedSkillRecord(Allocate(rows, quick: false), grant.Key, grant.Value));
				}
			}
			for (int num2 = rows.Count - 1; num2 >= 0; num2--)
			{
				LearnedSkillRecord learnedSkillRecord = rows[num2];
				int num3 = Math.Max(free.GetValueOrDefault(learnedSkillRecord.Id), rules[learnedSkillRecord.Id].Limit(character.Growth, character.Awakening, character.Level, levelBonus));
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
				RemainingSp(character, skillPageRecord, free, gm.Sp);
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
			if (CustomizationUnlocked(character))
			{
				NormalizeEmptyOptions(array2, 7);
				NormalizeEmptyOptions(array3, 8);
			}
			else
			{
				Array.Clear(array2);
				Array.Clear(array3);
			}
			return skillPageRecord with
			{
				Enhancement = array2,
				Evolution = array3,
				Points = RemainingCustomizationPoints(CustomizationBudget(character, options.SkillCustomizationPoints, gm.Customization), array3),
				Combos = EffectiveCombos(skillPageRecord, profession)
			};
		}).ToArray();
	}

	/// <summary>
	/// The arrangement the client is told about: a stored arrangement that carries at least one
	/// chained skill, otherwise the PVF default (<c>[combo set]</c> of the cell skills, filtered
	/// to skills the character actually has). Jobs without combo cells keep <c>null</c>.
	/// </summary>
	private static Dictionary<ushort, ushort[]>? EffectiveCombos(SkillPageRecord page, PvfSkillCatalog.Profession profession)
	{
		Dictionary<ushort, ushort[]>? stored = ReconcileCombos(page);
		if (stored != null && stored.Values.Any((ushort[] chain) => chain.Length != 0))
		{
			return stored;
		}
		return DefaultCombos(profession, page.Skills);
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
		return Change(character, (CharacterRecord _, SkillPageRecord[] p) => p);
	}

	public SkillPageRecord[] Preview(CharacterRecord character, SkillPageRecord[] prepared)
	{
		return Reconcile(character, prepared);
	}

	public ushort RemainingSp(CharacterRecord character, SkillPageRecord page)
		=> RemainingSp(character, page, catalog.FreeSkills(character, character.Awakening, Bonus(character)), store.GmBonus(character.AccountId, character.Id).Sp);

	private ushort RemainingSp(CharacterRecord character, SkillPageRecord page, Dictionary<ushort, byte> dictionary, int bonusSp)
	{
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
		int num2 = catalog.TotalSp(character.Level) + bonusSp - num;
		if (num2 < 0)
		{
			throw new InvalidDataException("Insufficient SP");
		}
		return checked((ushort)num2);
	}

	public (SkillPageRecord Page, SkillLearningCn115.Learned[] Changes, bool CustomizationKept) Learn(CharacterRecord character, SkillLearningCn115.Learn request, bool completeCustomization = true)
	{
		List<SkillLearningCn115.Learned> changed = new List<SkillLearningCn115.Learned>();
		bool kept = false;
		return (Page: Change(character, delegate(CharacterRecord current, SkillPageRecord[] pages)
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
			kept = !completeCustomization && request.EvolutionRows == 5 && ActiveEvolutions(skillPageRecord.Evolution) > 5;
			byte[] array = (kept ? null : request.Evolution);
			ValidateOptions(current, request.Enhancement, 7, list);
			ValidateOptions(current, array, 8, list);
			skillPageRecord = skillPageRecord with
			{
				Skills = list.OrderBy((LearnedSkillRecord s) => s.Slot).ToArray(),
				Enhancement = (request.Enhancement?.ToArray() ?? skillPageRecord.Enhancement.ToArray()),
				Evolution = (array?.ToArray() ?? skillPageRecord.Evolution.ToArray())
			};
			ClearMissingOptions(skillPageRecord.Enhancement, 7, skillPageRecord.Skills);
			ClearMissingOptions(skillPageRecord.Evolution, 8, skillPageRecord.Skills);
			if (ActiveEvolutions(skillPageRecord.Evolution) > CustomizationBudget(current))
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
		})[request.Page], Changes: changed.ToArray(), CustomizationKept: kept);
	}

	public void Reset(CharacterRecord character, byte page)
	{
		Change(character, delegate(CharacterRecord current, SkillPageRecord[] pages)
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
				Preset = pages[page].Preset,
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
		Change(characterRecord, delegate(CharacterRecord _, SkillPageRecord[] pages)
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
					Skills = (from s in skillPageRecord.Skills
						select (s.Slot != move.Source) ? ((s.Slot != move.Destination) ? s : s with
						{
							Slot = move.Source
						}) : s with
						{
							Slot = move.Destination
						} into s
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
		IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> rules = catalog.For(owned.Job).ById;
		return InitialSkillInfoCn115.BuildState(owned.Level, (from page in Read(owned)
			select new InitialSkillInfoCn115.Page(RemainingSp(owned, page), 0u, page.Skills.Select((LearnedSkillRecord s) => new InitialSkillInfoCn115.Skill(s.Slot, s.Id, s.Level, page.Commands?.GetValueOrDefault(s.Id) ?? rules[s.Id].Command)).ToArray(), page.Points, page.Enhancement, page.Evolution)).ToArray());
	}

	public byte[] Notification(CharacterRecord character, byte[] keys)
	{
		return GamePacketCn115.Seal(0, 19, Cn115PacketCipher.Transform(keys, 19, SkillLearningCn115.Pad(Build(character.AccountId, character.Id), 8), encrypt: true));
	}

	public TownSlayerStatsCn115.SkillPage[] Stats(CharacterRecord character)
	{
		return Read(character).Select(delegate(SkillPageRecord page)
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

	public void SaveCommands(CharacterRecord character, Dictionary<ushort, byte[]> commands)
	{
		Change(character, delegate(CharacterRecord current, SkillPageRecord[] pages)
		{
			IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> rules = catalog.For(current.Job).ById;
			if (commands.Keys.Any((ushort id) => !rules.ContainsKey(id)))
			{
				throw new InvalidDataException("Command skill is absent from this profession");
			}
			return pages.Select((SkillPageRecord p) => p with
			{
				Commands = commands.ToDictionary<KeyValuePair<ushort, byte[]>, ushort, byte[]>((KeyValuePair<ushort, byte[]> c) => c.Key, (KeyValuePair<ushort, byte[]> c) => c.Value.ToArray())
			}).ToArray();
		});
	}

	public void SavePreset(CharacterRecord character, byte[] preset)
	{
		Change(character, delegate(CharacterRecord current, SkillPageRecord[] pages)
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
				Preset = preset.ToArray()
			}).ToArray();
		});
	}

    public Task RestorePresetAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
        => RestorePresetAsync(connection, character, ct, null);

    public async Task RestorePresetAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, Func<bool>? isCurrent)
    {
        bool Current() => isCurrent?.Invoke() != false;
        if (!Current()) return;
		SkillPageRecord[] array = Read(character);
        if (!Current()) return;
		if (!array.All((SkillPageRecord p) => p.Preset == null))
		{
			byte[] preset = array.First((SkillPageRecord p) => p.Preset != null).Preset;
			byte[] body = SkillPreferencesCn115.Presets(array[0].Preset ?? preset, array[1].Preset ?? preset);
            if (!Current()) return;
            byte[] frame = GamePacketCn115.Seal(0, 2758, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 2758, SkillLearningCn115.Pad(body, 16), encrypt: true));
            if (!Current()) return;
			await connection.Sink.SendAsync(frame, "CN115 saved skill chain contexts", ct);
            if (!Current()) return;
		}
	}

    public Task SendAsync(GameConnectionState connection, CharacterRecord character, string description, CancellationToken ct)
        => SendAsync(connection, character, description, ct, null);

    public async Task SendAsync(GameConnectionState connection, CharacterRecord character, string description, CancellationToken ct, Func<bool>? isCurrent)
    {
        bool Current() => isCurrent?.Invoke() != false;
        if (!Current()) return;
        byte[] frame = Notification(character, connection.Cn115KeyMaterial);
        if (!Current()) return;
        await connection.Sink.SendAsync(frame, description, ct);
        if (!Current()) return;
        await RestorePresetAsync(connection, character, ct, isCurrent);
        if (!Current()) return;
        await RestoreCombosAsync(connection, character, ct, isCurrent);
        if (!Current()) return;
    }

	public static bool CustomizationUnlocked(CharacterRecord character)
	{
		return character.Awakening == 3;
	}

	public static int CustomizationBudget(CharacterRecord character, int basePoints, int bonus)
	{
		if (!CustomizationUnlocked(character))
		{
			return 0;
		}
		return Math.Max(0, checked(basePoints + bonus));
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
		if (!num && CustomizationUnlocked(character))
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
				if (!skill.Passive && skill.ComboSet == null)
				{
					PvfSkillCatalog.VariationRule variation = skill.Variation;
					if ((object)variation == null || ((width == 7) ? variation.Intensions : variation.Options).Contains((int)num2))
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
		throw new InvalidDataException("Skill customization requires third awakening and complete slots");
	}

	private uint Points(CharacterRecord character, byte[] evolution)
	{
		return RemainingCustomizationPoints(CustomizationBudget(character), evolution);
	}

	private int CustomizationBudget(CharacterRecord character)
	{
		return CustomizationBudget(character, options.SkillCustomizationPoints, store.GmBonus(character.AccountId, character.Id).Customization);
	}

	private static int ActiveEvolutions(byte[] evolution)
	{
		return Enumerable.Range(0, evolution.Length / 8).Count(delegate(int i)
		{
			bool flag = BinaryPrimitives.ReadUInt16LittleEndian(evolution.AsSpan(i * 8)) != 0;
			if (flag)
			{
				uint num = BinaryPrimitives.ReadUInt32LittleEndian(evolution.AsSpan(i * 8 + 2));
				bool flag2 = num - 1 <= 1;
				flag = flag2;
			}
			return flag;
		});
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
