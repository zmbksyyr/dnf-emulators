using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Channel;

namespace DNF115CN.Game.Channels;

public static class Cn115SpecialChannelEvents
{
	private static readonly HashSet<string> Migrated = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"[fiendwar]", "[prey_raid]", "[siroco_raid]", "[siroco_guide]", "[ozma_raid]", "[ozma_guide]", "[bakal_raid]", "[pre_bakal]", "[ispins_legion]", "[myres_legion]",
		"[duskyisland_legion]", "[pre_asrahan]", "[nabel_raid]", "[nabel_match]"
	};

	private static readonly Dictionary<string, string[]> LateLegions = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
	{
		["[foa_legion]"] = new string[2] { "ForestOfAwakeningNormal", "ForestOfAwakeningHard" },
		["[venus_legion]"] = new string[1] { "Venus Legion" },
		["[apocalypse]"] = new string[1] { "Apocalypse" }
	};

	public static ushort[] Build(ChannelCatalog directory, PvfSpecialChannelCatalog rules, PvfLegionCatalog? legions = null)
	{
		ChannelScriptCatalog channelScriptCatalog = new ChannelScriptCatalog(ChannelScriptText.Decode(directory.ScriptPlaintext));
		HashSet<ushort> hashSet = new HashSet<ushort>();
        if (rules.Entries.TryGetValue(92, out var mistCurtain) && mistCurtain.OpenEvent is > 0 and <= 10999)
            hashSet.Add(checked((ushort)mistCurtain.OpenEvent.Value));
		foreach (ChannelServer server in directory.Servers)
		{
			foreach (ChannelEndpoint item in server.Channels.Where((ChannelEndpoint c) => c.MaxUsers > 0 && c.Port > 0))
			{
				ChannelScriptCatalog.Entry entry = channelScriptCatalog.Find(server.ServerId, item.ChannelNo);
				if ((object)entry == null)
				{
					continue;
				}
				if (Cn110RaidChannelEvents.UsesCsEvent(entry.Type, entry.Dungeon))
                {
                    hashSet.Add(rules.RaidOpenEvent(entry.Type));
                }
                else if (LateLegions.TryGetValue(entry.Dungeon, out string[] value))
				{
					if (legions == null)
					{
						throw new InvalidDataException("Missing PVF legion rules for " + entry.Dungeon);
					}
					string[] array = value;
					foreach (string name in array)
					{
						hashSet.Add(legions.ChannelOpenEvent(name));
					}
				}
				else if (entry.Type == 111 && entry.Dungeon.Equals("[inae_dusk_war_raid]", StringComparison.OrdinalIgnoreCase))
				{
					hashSet.Add(812);
				}
				else if (entry.Type == 95 && entry.Dungeon.Equals("[borderline]", StringComparison.OrdinalIgnoreCase))
				{
					if (rules.Entries.TryGetValue(95, out PvfSpecialChannelCatalog.Entry? blEntry)
						&& blEntry.OpenEvent is > 0 and <= 10999)
					{
						hashSet.Add(checked((ushort)blEntry.OpenEvent.Value));
					}
				}
				else
				{
					if (!Migrated.Contains(entry.Dungeon))
					{
						continue;
					}
					if (rules.Entries.TryGetValue(entry.Type, out PvfSpecialChannelCatalog.Entry value2))
					{
						int? openEvent = value2.OpenEvent;
						if (openEvent.HasValue)
						{
							int num = openEvent.GetValueOrDefault();
							if (num > 0 && num <= 10999)
							{
								hashSet.Add(checked((ushort)value2.OpenEvent.Value));
								continue;
							}
						}
					}
					throw new InvalidDataException($"Missing PVF open event for migrated channel {entry.Dungeon} (type {entry.Type})");
				}
			}
		}
		return hashSet.Order().ToArray();
	}
}
