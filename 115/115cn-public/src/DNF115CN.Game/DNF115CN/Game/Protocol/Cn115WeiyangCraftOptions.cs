using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115WeiyangCraftOptions
{
	public bool Enabled { get; set; }

	public string Policy { get; set; } = "approximate-v1";

	public int[] CompassFloorWeights { get; set; } = new int[3] { 70, 25, 5 };

	public uint CompassGoldCost { get; set; }

	public int MagicPerAdditionalMonster { get; set; } = 10;

	public string CompassTailHex { get; set; } = "0019000000000000";

	public static Cn115WeiyangCraftOptions Load(string path)
	{
		if (!File.Exists(path))
		{
			return new Cn115WeiyangCraftOptions();
		}
		return JsonSerializer.Deserialize<Cn115WeiyangCraftOptions>(File.ReadAllText(path), new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true,
			UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
		}) ?? throw new InvalidDataException("Missing Weiyang craft options");
	}
}
