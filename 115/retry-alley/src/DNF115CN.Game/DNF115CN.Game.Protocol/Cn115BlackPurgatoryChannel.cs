using System;
using System.Linq;
using DNF115CN.Game.Channels;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115BlackPurgatoryChannel(ChannelScriptCatalog script, PvfSpecialChannelCatalog channels, PvfBlackPurgatoryCatalog catalog, SqliteCharacterStore characters)
{
	public bool Matches(GameConnectionState c)
	{
		ChannelScriptCatalog.Entry entry = script.Find(c.Cn115ServerNo, c.Cn115ChannelNo);
		if ((object)entry != null)
		{
			return entry.Dungeon == "[black_purgatory]";
		}
		return false;
	}

	public bool CanEnter(GameConnectionState c)
	{
		if (Matches(c))
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
					if ((object)characterRecord != null && characterRecord.TutorialCompleted)
					{
						return Eligible(c, characterRecord);
					}
				}
			}
		}
		return false;
	}

	private bool Eligible(GameConnectionState c, CharacterRecord player)
	{
		if (!Matches(c) || c.Session.AccountId != player.AccountId || !player.TutorialCompleted)
		{
			return false;
		}
		ChannelScriptCatalog.Entry entry = script.Find(c.Cn115ServerNo, c.Cn115ChannelNo);
		if (channels.Entries.TryGetValue(entry.Type, out PvfSpecialChannelCatalog.Entry value) && player.Level >= Math.Max(value.MinimumLevel ?? 1, catalog.Modes[0].Level))
		{
			int? minimumGrowth = value.MinimumGrowth;
			if (minimumGrowth.HasValue)
			{
				int valueOrDefault = minimumGrowth.GetValueOrDefault();
				if (player.Growth < valueOrDefault)
				{
					goto IL_0102;
				}
			}
			minimumGrowth = value.UnlockQuest;
			if (minimumGrowth.HasValue)
			{
				int valueOrDefault2 = minimumGrowth.GetValueOrDefault();
				return Enumerable.Contains(characters.CompletedQuests(player.AccountId, player.Id), checked((ushort)valueOrDefault2));
			}
			return true;
		}
		goto IL_0102;
		IL_0102:
		return false;
	}

	public CharacterRecord? Project(GameConnectionState c, CharacterRecord character)
	{
		if (!Matches(c))
		{
			return character;
		}
		if (!Eligible(c, character))
		{
			return null;
		}
		PvfBlackPurgatoryCatalog.Area recruiting = catalog.Recruiting;
		return character with
		{
			TownId = (uint)recruiting.Town,
			AreaId = (uint)recruiting.Index,
			X = checked((ushort)recruiting.X),
			Y = checked((ushort)recruiting.Y),
			TownState = 0
		};
	}

	public bool Contains(uint town)
	{
		return town == catalog.Recruiting.Town;
	}

	public bool AllowsTown(GameConnectionState c, uint town)
	{
		if (Contains(town))
		{
			return CanEnter(c);
		}
		return true;
	}
}
