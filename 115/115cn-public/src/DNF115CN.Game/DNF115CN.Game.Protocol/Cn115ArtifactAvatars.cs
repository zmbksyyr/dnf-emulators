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
		string text = inventory.JobToken(character);
		if (text == null)
		{
			return null;
		}
		InventoryItemRecord[] array = (from i in inventory.Items(character).Where((InventoryItemRecord i) =>
			{
				if (i.Address.Space == 3)
				{
					short slot = i.Address.Slot;
					if (slot >= 0)
					{
						return slot < 8;
					}
					return false;
				}
				return false;
			})
			orderby i.Address.Slot
			select i).ToArray();
		if (array.Length != 8)
		{
			return null;
		}
		int? num = null;
		int value2 = default;
		for (int num2 = 0; num2 < 8; num2++)
		{
			InventoryItemRecord inventoryItemRecord = array[num2];
			PvfEquipmentRules.Rule rule = inventory.Rule(inventoryItemRecord.Item);
			PvfContentRecord pvfContentRecord = inventory.Equipment(inventoryItemRecord.Item);
			bool flag = inventoryItemRecord.Address.Slot != num2 || (object)rule == null || (object)pvfContentRecord == null || !PvfEquipmentRules.MeetsBaseRequirements(rule, character.Level, text, Parts[num2]) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, null, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire) || !pvfContentRecord.Sections.TryGetProperty("[unique avatar type]", out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1 || !value[0][0].TryGetInt32(out value2);
			if (!flag)
			{
				bool flag2 = ((value2 < 0 || value2 > 127) ? true : false);
				flag = flag2;
			}
			if (flag || (num.HasValue && num != value2))
			{
				return null;
			}
			num = value2;
		}
		return ((sbyte)num.Value, array.Select((InventoryItemRecord i) => i.Instance).ToArray());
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
				c.ResetArtifactAvatar = () =>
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
