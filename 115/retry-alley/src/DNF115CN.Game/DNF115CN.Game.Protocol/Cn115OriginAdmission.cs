using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115OriginAdmission(PvfOriginCatalog rules, PvfDungeonTownGates gates, Cn115PartyDirectory parties, SqliteCharacterStore characters, Cn115Inventory inventory, OriginRunStore runs)
{
	public bool AtGate(GameConnectionState c)
	{
		long? accountId = c.Session.AccountId;
		if (accountId.HasValue)
		{
			long valueOrDefault = accountId.GetValueOrDefault();
			accountId = c.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long valueOrDefault2 = accountId.GetValueOrDefault();
				CharacterRecord p = characters.Find(valueOrDefault, valueOrDefault2);
				if ((object)p != null)
				{
					return gates.Gates.Any((PvfDungeonTownGates.Gate g) => rules.Worlds.Contains(g.World) && g.Town == (c.QuestTownId ?? p.TownId) && g.Area == (c.QuestTownId.HasValue ? c.QuestTownArea : p.AreaId));
				}
			}
		}
		return false;
	}

	public void Validate(GameConnectionState c, OriginRun run, DateTimeOffset now)
	{
		if (c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					if (!c.Disconnected.IsCancellationRequested)
					{
						byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
						if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (object)parties.Find(c) == null && run.Owns(new SpecialDungeonOwner(valueOrDefault, valueOrDefault2), c.ConnectionId) && run.State == OriginRun.RunState.Ready && c.Cn115ServerNo == run.Server && c.Cn115ChannelNo == run.Channel && c.QuestAdventure == null && c.QuestDungeonMenu && (!c.SceneEntrySent || c.TutorialReturnSent))
						{
							CharacterRecord player = characters.Find(valueOrDefault, valueOrDefault2);
							if ((object)player != null && player.TutorialCompleted && player.Level >= rules.Level)
							{
								if (inventory.Fame(player) < rules.Fame)
								{
									throw new InvalidDataException("Tower of Origin fame requirement failed");
								}
								IReadOnlyList<uint> complete = characters.CompletedQuests(valueOrDefault, valueOrDefault2);
								if (!rules.Worlds.Any((int world) => gates.Allows(world, c.QuestTownId ?? player.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId, player.Level, complete)))
								{
									throw new InvalidDataException("Tower of Origin town gate rejected");
								}
								var (num, num2) = runs.Entries(run.Owner, now);
								// 塔类额度旁路：上界被抬到 Unlimited 时此判定永不为真，但计数仍在 Admit 里原样累加。
								Cn115TowerEntryAllowance allowance = Cn115TowerEntryAllowance.For(rules.Dungeon);
								if (num >= allowance.Daily(rules.DailyLimit) || num2 >= allowance.Weekly(rules.WeeklyLimit))
								{
									throw new InvalidDataException("Tower of Origin entry count exhausted");
								}
								return;
							}
						}
					}
				}
			}
		}
		throw new InvalidDataException("Tower of Origin solo entry/session rejected");
	}
}
