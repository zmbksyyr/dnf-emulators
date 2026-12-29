using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfShieldWarehouseCatalog
{
	public sealed record Unlock(uint Item, int GrowType, int MinimumLevel, uint ClearQuest)
	{
		public bool Allows(CharacterRecord character, IReadOnlyCollection<uint> finished)
		{
			if (character.Job == 12 && (GrowType == 0 || character.Growth == GrowType))
			{
				if (MinimumLevel <= 0)
				{
					return finished.Contains(ClearQuest);
				}
				return character.Level >= MinimumLevel;
			}
			return false;
		}
	}

	public const string Path = "etc/character/knight/shieldwindownewdata.etc";

	public const byte KnightJob = 12;

	public IReadOnlyDictionary<uint, Unlock> Items { get; }

	public PvfShieldWarehouseCatalog(IReadOnlyList<PvfToken> script, Func<uint, bool> isEquipment)
	{
		Items = PvfSpecialFields.Blocks(script, "shield").Select(delegate(IReadOnlyList<PvfToken> block)
		{
			int num = PvfSpecialFields.Integer(block, "item index");
			int num2 = PvfSpecialFields.Integer(block, "grow type");
			string text = PvfSpecialFields.Text(block, "get condition");
			int num3 = ((text == "level") ? PvfSpecialFields.Integer(block, "get shield level") : 0);
			int num4 = ((text == "quest") ? PvfSpecialFields.Integer(block, "clear quest index") : 0);
			bool flag = num <= 0;
			if (!flag)
			{
				bool flag2 = ((num2 < 0 || num2 > 4) ? true : false);
				flag = flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				bool flag2 = ((text == "level" || text == "quest") ? true : false);
				flag3 = !flag2;
			}
			if (flag3 || num3 > 255 || (num3 <= 0 && num4 <= 0) || !isEquipment((uint)num))
			{
				throw new InvalidDataException($"Invalid Knight shield rule {num}");
			}
			return new Unlock((uint)num, num2, num3, (uint)num4);
		}).ToFrozenDictionary((Unlock rule) => rule.Item);
		if (Items.Count == 0)
		{
			throw new InvalidDataException("The Knight shield catalogue is empty");
		}
	}
}
