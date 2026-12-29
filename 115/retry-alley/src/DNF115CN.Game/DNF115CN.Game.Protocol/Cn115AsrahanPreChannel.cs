using System.Linq;
using DNF115CN.Game.Channels;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AsrahanPreChannel(ChannelScriptCatalog script, PvfSpecialChannelCatalog channels, PvfAsrahanPreCatalog rules, SqliteCharacterStore characters, Cn115Inventory inventory)
{
	public bool Matches(GameConnectionState c)
	{
		ChannelScriptCatalog.Entry entry = script.Find(c.Cn115ServerNo, c.Cn115ChannelNo);
		if ((object)entry != null && entry.Dungeon == "[pre_asrahan]" && entry.Type == rules.Channel && channels.Towns.TryGetValue(entry.Type, out var value))
		{
			return value == rules.Recruiting.Town;
		}
		return false;
	}

	public bool Eligible(GameConnectionState c, CharacterRecord player)
	{
		if (Matches(c) && player.AccountId == c.Session.AccountId && player.TutorialCompleted && player.Level >= rules.Level && inventory.Fame(player) >= rules.ChannelFame)
		{
			int? channelQuest = rules.ChannelQuest;
			if (channelQuest.HasValue)
			{
				int valueOrDefault = channelQuest.GetValueOrDefault();
				return characters.CompletedQuests(player.AccountId, player.Id).Contains(checked((ushort)valueOrDefault));
			}
			return true;
		}
		return false;
	}

	public bool CanEnter(GameConnectionState c)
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
				if ((object)characterRecord != null)
				{
					return Eligible(c, characterRecord);
				}
			}
		}
		return false;
	}

	public CharacterRecord? Project(GameConnectionState c, CharacterRecord player)
	{
		if (!Matches(c))
		{
			return player;
		}
		if (!Eligible(c, player))
		{
			return null;
		}
		PvfAsrahanPreCatalog.Area recruiting = rules.Recruiting;
		return checked(player with
		{
			TownId = (uint)recruiting.Town,
			AreaId = (uint)recruiting.Index,
			X = (ushort)recruiting.X,
			Y = (ushort)recruiting.Y,
			TownState = 0
		});
	}

	public bool Contains(uint town)
	{
		return town == rules.Recruiting.Town;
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
