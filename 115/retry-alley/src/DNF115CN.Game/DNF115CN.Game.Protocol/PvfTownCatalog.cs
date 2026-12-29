using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfTownCatalog
{
	private sealed record Document(Town[] Towns);

	private sealed record Town(uint Id, string Script, Area[] Areas, bool DisableSavePoint = false);

	private sealed record Area(uint Id, byte MinimumLevel, ushort[] RequiredQuests, ushort[] ExcludedQuests, byte OdysseyMinimumLevel = 0);

	private readonly Dictionary<(uint Town, uint Area), Area> _areas;

	private readonly HashSet<uint> _unsavedTowns;

	public PvfTownCatalog(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfTownCatalog(JsonElement source)
	{
		Document document = source.Deserialize<Document>(new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? throw new InvalidDataException("Invalid town catalog");
		_areas = document.Towns.SelectMany((Town town) => town.Areas.Select((Area area) => ((town.Id, area.Id), area: area))).ToDictionary();
		_unsavedTowns = (from t in document.Towns
			where t.DisableSavePoint
			select t.Id).ToHashSet();
		if (_areas.Count == 0)
		{
			throw new InvalidDataException("Empty town catalog");
		}
	}

	public bool DisablesSavePoint(uint town)
	{
		return _unsavedTowns.Contains(town);
	}

	public bool CanEnter(uint town, uint area, CharacterRecord character, IReadOnlySet<ushort> completed)
	{
		if (!_areas.TryGetValue((town, area), out Area value))
		{
			return false;
		}
		byte b = ((character.IsOdyssey && value.OdysseyMinimumLevel > 0) ? Math.Min(value.MinimumLevel, value.OdysseyMinimumLevel) : value.MinimumLevel);
		if (character.Level < b)
		{
			return false;
		}
		if (value.RequiredQuests.All(completed.Contains))
		{
			return !value.ExcludedQuests.Any(completed.Contains);
		}
		return false;
	}
}
