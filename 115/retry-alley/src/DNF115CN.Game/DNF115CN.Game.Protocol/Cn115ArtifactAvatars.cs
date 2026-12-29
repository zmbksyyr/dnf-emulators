using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ArtifactAvatars(Cn115Inventory inventory)
{
	private sealed record Active(GameConnectionState Owner, byte Form, sbyte Type, long[] Instances);

	private readonly ConcurrentDictionary<long, Active> active = new ConcurrentDictionary<long, Active>();

	private static readonly string[] Parts = new string[8] { "[hat avatar]", "[hair avatar]", "[face avatar]", "[coat avatar]", "[pants avatar]", "[shoes avatar]", "[breast avatar]", "[waist avatar]" };

	public (sbyte Type, long[] Instances)? Outfit(CharacterRecord character)
	{
		var job = inventory.JobToken(character);
		if (job == null) return null;
		var equipped = inventory.Items(character)
			.Where(i => i.Address.Space == 3 && i.Address.Slot >= 0 && i.Address.Slot < Parts.Length)
			.OrderBy(i => i.Address.Slot).ToArray();
		if (equipped.Length != Parts.Length) return null;

		DateTimeOffset now = DateTimeOffset.UtcNow;
		sbyte type = -1;
		var instances = new long[Parts.Length];
		for (int slot = 0; slot < Parts.Length; slot++)
		{
			var item = equipped[slot];
			var rule = inventory.Rule(item.Item);
			var record = inventory.Equipment(item.Item);
			if (item.Address.Slot != slot || rule == null || record == null
				|| !PvfEquipmentRules.MeetsBaseRequirements(rule, character.Level, job, Parts[slot])
				|| Cn115ItemExpiration.IsExpired(item.State, null, now, inventory.ItemsNeverExpire)
				|| !Cn115UniqueAvatars.TryGetFormType(record, out sbyte partType)
				|| (slot > 0 && type != partType)) return null;
			type = partType;
			instances[slot] = item.Instance;
		}
		return (type, instances);
	}

	public static bool InTown(GameConnectionState c)
	{
		if (c.Session.State == SessionState.CharacterSelected && !c.Disconnected.IsCancellationRequested && c.QuestAdventure == null && !c.QuestDungeonMenu && (!c.SceneEntrySent || c.TutorialReturnSent))
		{
			return c.QuestTownId.HasValue;
		}
		return false;
	}

	public void Reset(long character)
	{
		active.TryRemove(character, out Active _);
	}

	public bool Set(GameConnectionState c, CharacterRecord character, byte form)
	{
		bool flag = ((form < 1 || form > 3) ? true : false);
		if (!flag && InTown(c) && c.Session.AccountId == character.AccountId && c.Session.SelectedCharacterId == character.Id)
		{
			(sbyte, long[])? tuple = Outfit(character);
			if (tuple.HasValue)
			{
				(sbyte, long[]) valueOrDefault = tuple.GetValueOrDefault();
				active[character.Id] = new Active(c, form, valueOrDefault.Item1, valueOrDefault.Item2);
				c.ResetArtifactAvatar = delegate
				{
					if (active.TryGetValue(character.Id, out Active value) && value.Owner == c)
					{
						active.TryRemove(new KeyValuePair<long, Active>(character.Id, value));
					}
				};
				return true;
			}
		}
		return false;
	}

	public byte[] Project(CharacterRecord character, byte[] state)
	{
		(sbyte, long[])? tuple = Outfit(character);
		if (tuple.HasValue)
		{
			(sbyte, long[]) valueOrDefault = tuple.GetValueOrDefault();
			byte form = 1;
			if (active.TryGetValue(character.Id, out Active value))
			{
				if (InTown(value.Owner) && value.Owner.Session.SelectedCharacterId == character.Id && value.Owner.Session.AccountId == character.AccountId && value.Type == valueOrDefault.Item1 && value.Instances.SequenceEqual(valueOrDefault.Item2))
				{
					form = value.Form;
				}
				else
				{
					Reset(character.Id);
				}
			}
			return ArtifactAvatarCn115.Entity(state, form, valueOrDefault.Item1);
		}
		Reset(character.Id);
		return ArtifactAvatarCn115.Entity(state, 0, -1);
	}
}
