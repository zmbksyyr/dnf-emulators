using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfKnightShieldCatalog
{
	public const string Path = "etc/character/knight/shieldwindownewdata.etc";

	public IReadOnlyDictionary<uint, PvfShieldWarehouseCatalog.Unlock> Items { get; }

	public PvfKnightShieldCatalog(PvfShieldWarehouseCatalog catalog)
	{
		Items = catalog.Items;
	}

	public PvfKnightShieldCatalog(PvfGameContent content)
		: this(content.GetShieldWarehouse())
	{
		foreach (PvfShieldWarehouseCatalog.Unlock value in Items.Values)
		{
			PvfContentRecord pvfContentRecord = content.Items.FindEquipment(value.Item);
			if ((object)pvfContentRecord != null)
			{
				PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(pvfContentRecord);
				if ((object)rule != null && rule.Type == "[support weapon]" && rule.Jobs.Contains("[knight]") && (value.ClearQuest == 0 || content.Documents.Index("quest").ContainsKey(checked((int)value.ClearQuest))))
				{
					continue;
				}
			}
			throw new InvalidDataException($"Invalid current shield equipment/quest {value.Item}");
		}
	}

	public bool Allows(uint item, CharacterRecord character, IReadOnlySet<uint> finished)
	{
		if (Items.TryGetValue(item, out PvfShieldWarehouseCatalog.Unlock value))
		{
			return value.Allows(character, finished.ToArray());
		}
		return false;
	}
}
