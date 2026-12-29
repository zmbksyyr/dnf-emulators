using System;
using System.Linq;
using DNF115CN.Game.Channels;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115OculusChannel(ChannelScriptCatalog script, PvfSpecialChannelCatalog channels, PvfOculusCatalog oculus, SqliteCharacterStore characters)
{
	public bool Matches(GameConnectionState c)
	{
		ChannelScriptCatalog.Entry entry = script.Find(c.Cn115ServerNo, c.Cn115ChannelNo);
		if ((object)entry != null && entry.Dungeon == "[oculus]" && channels.Towns.TryGetValue(entry.Type, out var value))
		{
			return value == oculus.Modes[0].Recruiting.Town;
		}
		return false;
	}

	public CharacterRecord? Project(GameConnectionState c, CharacterRecord character)
	{
		if (!Matches(c))
		{
			return character;
		}
		ChannelScriptCatalog.Entry entry = script.Find(c.Cn115ServerNo, c.Cn115ChannelNo);
		if (c.Session.AccountId == character.AccountId && character.TutorialCompleted && channels.Entries.TryGetValue(entry.Type, out PvfSpecialChannelCatalog.Entry value) && character.Level >= Math.Max(value.MinimumLevel ?? 1, oculus.Modes[0].Level))
		{
			int? minimumGrowth = value.MinimumGrowth;
			if (minimumGrowth.HasValue)
			{
				int valueOrDefault = minimumGrowth.GetValueOrDefault();
				if (character.Growth < valueOrDefault)
				{
					goto IL_0107;
				}
			}
			minimumGrowth = value.UnlockQuest;
			if (minimumGrowth.HasValue)
			{
				int valueOrDefault2 = minimumGrowth.GetValueOrDefault();
				if (!Enumerable.Contains(characters.CompletedQuests(character.AccountId, character.Id), checked((ushort)valueOrDefault2)))
				{
					goto IL_0107;
				}
			}
			PvfSeonDungeon.Area recruiting = oculus.Modes[0].Recruiting;
			return character with
			{
				TownId = (uint)recruiting.Town,
				AreaId = (uint)recruiting.Index,
				X = checked((ushort)recruiting.X),
				Y = checked((ushort)recruiting.Y),
				TownState = 0
			};
		}
		goto IL_0107;
		IL_0107:
		return null;
	}

	public bool Contains(uint town)
	{
		return oculus.Modes.Values.Any((PvfOculusCatalog.Mode m) => m.Recruiting.Town == town);
	}

	public bool AllowsTown(GameConnectionState c, uint town)
	{
		if (Contains(town))
		{
			return Matches(c);
		}
		return true;
	}
}
