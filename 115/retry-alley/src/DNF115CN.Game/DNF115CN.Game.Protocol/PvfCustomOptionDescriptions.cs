using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public static class PvfCustomOptionDescriptions
{
	public static string Label(ushort id)
	{
		PvfGameContent? content = PvfGameContent.Current;
		return content == null
			? id.ToString()
			: PvfNewRandomOptionCatalog.Descriptions(content).GetValueOrDefault(id, id.ToString());
	}
}
