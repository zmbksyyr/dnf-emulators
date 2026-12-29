using System.IO;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

internal static class PvfCatalogInput
{
	public static JsonElement Read(string path)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllBytes(path));
		return jsonDocument.RootElement.Clone();
	}
}
