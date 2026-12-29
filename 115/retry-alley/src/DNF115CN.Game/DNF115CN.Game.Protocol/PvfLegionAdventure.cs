using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfLegionAdventure(PvfGameContent content, PvfAdventureEnvelope envelope, IReadOnlyDictionary<string, int>? clearDelaysMilliseconds = null)
{
	private readonly Dictionary<int, PvfLegionStageProfile> stages = new Dictionary<int, PvfLegionStageProfile>();

	private readonly Dictionary<int, int> deathAnimations = new Dictionary<int, int>();

	public PvfLegionStageProfile Stage(PvfLegionCatalog.Stage stage)
	{
		if (stages.TryGetValue(stage.Dungeon, out PvfLegionStageProfile value))
		{
			return value;
		}
		return stages[stage.Dungeon] = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildLegion(stage, envelope);
	}

	public int DeathMilliseconds(PvfLegionCatalog.Stage stage)
	{
		if (deathAnimations.TryGetValue(stage.Boss, out var value))
		{
			return value;
		}
		PvfLegionCatalog.Definition definition = content.GetPvfLegions().Definitions.Values.Single((PvfLegionCatalog.Definition d) => d.Stages.Contains(stage));
		bool flag;
		switch (definition.Name)
		{
		case "Dimension Cloister":
		case "DuskyIsland":
		case "ForestOfAwakeningNormal":
		case "ForestOfAwakeningHard":
		case "Venus Legion":
		case "Apocalypse":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			IReadOnlyDictionary<string, int>? readOnlyDictionary = clearDelaysMilliseconds;
			if (readOnlyDictionary == null || !readOnlyDictionary.TryGetValue(definition.Name, out var value2) || value2 < 0)
			{
				throw new InvalidDataException("Missing explicit legion clear presentation delay: " + definition.Name);
			}
			return deathAnimations[stage.Boss] = value2;
		}
		if (definition.Name != "Ispins")
		{
			throw new InvalidDataException("Unsupported legion death presentation");
		}
		string monster = content.Documents.Resolve("monster", content.Documents.Index("monster")[stage.Boss]);
		IEnumerable<string> enumerable = (from t in content.Source.Read(monster)
			where t.Text?.EndsWith(".act", StringComparison.OrdinalIgnoreCase) ?? false
			select Resolve(monster, t.Text)).Distinct<string>(StringComparer.OrdinalIgnoreCase);
		List<int> list = new List<int>();
		foreach (string item in enumerable)
		{
			PvfToken[] array = content.Source.Read(item).ToArray();
			if (array.Any((PvfToken t) => t.Kind == 3 && t.Label == "stage clear effect"))
			{
				string relative = PvfSpecialFields.Text(array, "base ani");
				PvfSection[] array2 = (from s in PvfTokens.Sections(content.Source.Read(Resolve(item, relative)).ToArray(), quotedLabels: false)
					where s.Name == "delay"
					select s).ToArray();
				if (array2.Length == 0 || array2.Any((PvfSection f) => f.Values.Count != 1 || !f.Values[0].IsInteger || f.Values[0].Bits < 0))
				{
					throw new InvalidDataException("Invalid legion clear animation frame");
				}
				list.Add(array2.Sum((PvfSection f) => f.Values[0].Bits));
			}
		}
		int[] array3 = list.Distinct().ToArray();
		if (array3.Length != 1 || array3[0] <= 0)
		{
			throw new InvalidDataException($"Unresolved legion death animation: {stage.Boss}");
		}
		return deathAnimations[stage.Boss] = array3[0];
		static string Resolve(string parent, string text)
		{
			return new Uri(new Uri("https://pvf.invalid/" + parent), text.Replace('\\', '/')).AbsolutePath.TrimStart('/').ToLowerInvariant();
		}
	}
}
