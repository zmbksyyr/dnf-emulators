using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EquipmentPurify(
	SqliteInventoryStore store,
	PvfContentStore equipment,
	PvfContentStore stackables,
	PvfAmplificationCatalog amplification,
	Cn115BootstrapOptions? options = null,
	Func<int, int>? draw = null,
	TimeProvider? clock = null)
{
	public const string PurifyMaterialKind = "[purify material]";

	public const string PurifyOnlyMaterialKind = "[purify only material]";

	public const string PurifyOnlyCeraMaterialKind = "[purify only cera material]";

	public const string GoldPurifyMaterialKind = "[gold purify material]";

	public const string EquipmentPurifyAction = "[equipment purify]";

	public enum PurifyMode : byte
	{
		Purify = 0,
		ClearCurseOnly = 1,
		GoldClear = 2
	}

	public sealed record Outcome(
		InventoryUseResult Use,
		ItemAddress TargetAddress,
		ItemAddress ScrollAddress,
		uint TargetItem,
		uint ScrollItem,
		PurifyMode Mode,
		byte PreviousAmplifyType,
		byte AmplifyOption,
		ushort AmplifyValue,
		uint ScrollRemainingCount);

	private readonly TimeProvider time = clock ?? TimeProvider.System;

	public PvfBoostUpTrainingItemRestrictions? TrainingRestrictions { get; set; }

	public Cn115Inventory? Inventory { get; set; }

	public Outcome Purify(CharacterRecord character, string key, byte[] identity)
	{
		EquipmentPurifyCn115.Request request = EquipmentPurifyCn115.Parse(identity);
		ItemAddress scrollAddress = new ItemAddress(0, request.ScrollSlot);
		ItemAddress targetAddress = new ItemAddress(0, request.TargetSlot);

		InventoryUseResult? replayed = store.FindUse(character.AccountId, character.Id, key, identity);
		if (replayed != null)
		{
			bool ok = replayed.Response.Length >= 12 && replayed.Response[0] == 1;
			uint replayedRemaining = ok ? BinaryPrimitives.ReadUInt32LittleEndian(replayed.Response.AsSpan(3)) : 0u;
			byte replayedOption = ok ? replayed.Response[9] : (byte)0;
			ushort replayedValue = ok ? BinaryPrimitives.ReadUInt16LittleEndian(replayed.Response.AsSpan(10)) : (ushort)0;
			return new Outcome(
				replayed,
				targetAddress,
				scrollAddress,
				request.TargetItem,
				request.ScrollItem,
				PurifyMode.Purify,
				0,
				replayedOption,
				replayedValue,
				replayedRemaining);
		}

		bool permanentItems = options?.LocalPermanentItems ?? false;
		DateTimeOffset now = time.GetUtcNow();
		IReadOnlyList<InventoryItemRecord> items = store.List(character.AccountId, character.Id);
		InventoryItemRecord scroll = RequireItem(items, scrollAddress);
		InventoryItemRecord target = RequireItem(items, targetAddress);
		if (scroll.Item != request.ScrollItem || target.Item != request.TargetItem || scroll.Instance == target.Instance)
		{
			throw new InvalidDataException("Purify item identity mismatch");
		}
		if (scroll.Sockets.Length != 0 || scroll.Auxiliary.Length != 0)
		{
			throw new InvalidDataException("Invalid purify scroll metadata");
		}
		if (target.State[13] != 0
			|| target.State[109] != 0
			|| Cn110InventorySortLocks.Locked(target.State)
			|| Cn115ItemExpiration.IsExpired(target.State, null, now, permanentItems))
		{
			throw new InvalidDataException("Purify target equipment is sealed, locked or expired");
		}

		PvfContentRecord scrollScript = RequireConsumable(scroll, now, permanentItems);
		PvfConsumableRules.Rule scrollRule = PvfConsumableRules.Read(scrollScript, permanentItems);
		string? jobToken = Inventory?.JobToken(character);
		if (character.Level < scrollRule.MinimumLevel
			|| (scrollRule.Jobs.Length != 0 && !scrollRule.Jobs.Contains("[all]") && jobToken != null && !scrollRule.Jobs.Contains(jobToken)))
		{
			throw new InvalidDataException("Character does not meet purify scroll requirements");
		}
		if (!AllowsTownAction(scrollScript))
		{
			throw new InvalidDataException("Purify scroll cannot be used in town");
		}

		(PurifyMode Mode, uint Count) resolved = ResolveScroll(scroll.Item, scrollScript);
		if (resolved.Mode == PurifyMode.Purify)
		{
			TrainingRestrictions?.RequireUpgradeAllowed(character, target, true);
		}

		PvfContentRecord targetScript = equipment.FindEquipment(target.Item)
			?? throw new InvalidDataException("Purify target is not equipment");
		if (resolved.Mode == PurifyMode.Purify && ForbidsAmplification(targetScript))
		{
			throw new InvalidDataException("Target equipment forbids amplification");
		}

		EquipmentEnhancementCn115.State currentState = EquipmentEnhancementCn115.Read(target.State);
		bool isUnpurified = EquipmentPurifyCn115.IsUnpurified(currentState.AmplifyType);
		bool isAmplified = EquipmentPurifyCn115.IsAmplified(currentState.AmplifyType);
		switch (resolved.Mode)
		{
		case PurifyMode.Purify:
		case PurifyMode.ClearCurseOnly:
			if (!isUnpurified)
			{
				throw new InvalidDataException("Target equipment is not contaminated with interdimensional energy");
			}
			break;
		case PurifyMode.GoldClear:
			if (!isUnpurified && !isAmplified)
			{
				throw new InvalidDataException("Gold purify scroll requires contaminated or amplified equipment");
			}
			break;
		default:
			throw new InvalidDataException("Unsupported purify mode");
		}

		IReadOnlyList<(byte Option, string Name)> selectable = amplification.SelectableOptions;
		if (selectable.Count == 0)
		{
			throw new InvalidDataException("Amplification catalog has no selectable options");
		}

		byte amplifyOption;
		ushort amplifyValue;
		if (resolved.Mode == PurifyMode.Purify)
		{
			Func<int, int> roll = draw ?? RandomNumberGenerator.GetInt32;
			int pick = roll(selectable.Count);
			if ((uint)pick >= (uint)selectable.Count)
			{
				throw new InvalidDataException("Invalid purify option roll");
			}
			amplifyOption = selectable[pick].Option;
			string rarity = amplification.RequireAmplifiable(targetScript, amplifyOption);
			amplifyValue = amplification.InitialValue(amplifyOption, rarity);
		}
		else
		{
			amplification.RequireAmplifiable(targetScript, selectable[0].Option);
			amplifyOption = 0;
			amplifyValue = 0;
		}

		uint currentCount = BinaryPrimitives.ReadUInt32LittleEndian(scroll.State.AsSpan(6));
		if (currentCount < resolved.Count)
		{
			throw new InvalidDataException("Insufficient purify scrolls");
		}
		uint remaining = currentCount - resolved.Count;

		byte[] nextState = EquipmentPurifyCn115.ApplyPurifiedState(target.State, amplifyOption, amplifyValue, reinforcement: 0);
		byte[] response = EquipmentPurifyCn115.Success(request.ScrollSlot, remaining, request.TargetSlot, amplifyOption, amplifyValue);

		InventoryUseCooldown? cooldown = null;
		if (scrollRule.CooldownMilliseconds > 0)
		{
			long nowMs = now.ToUnixTimeMilliseconds();
			string cooldownKey = scrollRule.CooldownGroup.HasValue
				? $"group:{scrollRule.CooldownGroup.Value}"
				: $"item:{scroll.Item}";
			cooldown = new InventoryUseCooldown(cooldownKey, nowMs, checked(nowMs + scrollRule.CooldownMilliseconds));
		}

		InventoryUseResult committed = store.EnhanceOnce(
			character.AccountId,
			character.Id,
			key,
			identity,
			target,
			nextState,
			[new EquipmentMaterialConsumption(scroll, resolved.Count)],
			checked((uint)store.Gold(character.AccountId, character.Id)),
			0u,
			Array.Empty<EquipmentSharedConsumption>(),
			response,
			cooldown: cooldown)
			?? throw new InvalidDataException("Equipment or purify scroll changed before commit");

		return new Outcome(
			committed,
			targetAddress,
			scrollAddress,
			target.Item,
			scroll.Item,
			resolved.Mode,
			currentState.AmplifyType,
			amplifyOption,
			amplifyValue,
			remaining);
	}

	private (PurifyMode Mode, uint Count) ResolveScroll(uint scrollItem, PvfContentRecord scrollScript)
	{
		PvfAmplificationCatalog.Book? purifyBook = amplification.Find(scrollItem, PurifyMaterialKind);
		if (purifyBook != null)
		{
			return (PurifyMode.Purify, purifyBook.Count);
		}
		PvfAmplificationCatalog.Book? clearBook = amplification.Find(scrollItem, PurifyOnlyMaterialKind)
			?? amplification.Find(scrollItem, PurifyOnlyCeraMaterialKind);
		if (clearBook != null)
		{
			return (PurifyMode.ClearCurseOnly, clearBook.Count);
		}
		PvfAmplificationCatalog.Book? goldBook = amplification.Find(scrollItem, GoldPurifyMaterialKind);
		if (goldBook != null)
		{
			return (PurifyMode.GoldClear, goldBook.Count);
		}
		if (!HasEquipmentPurifyAction(scrollScript))
		{
			throw new InvalidDataException($"Item {scrollItem} is not registered as a purify scroll");
		}
		string? name = FirstString(scrollScript.Sections, "[name]");
		if (!string.IsNullOrEmpty(name))
		{
			if (name.Contains("黄金清除", StringComparison.Ordinal))
			{
				return (PurifyMode.GoldClear, 1u);
			}
			if (name.Contains("清除", StringComparison.Ordinal))
			{
				return (PurifyMode.ClearCurseOnly, 1u);
			}
		}
		return (PurifyMode.Purify, 1u);
	}

	private static bool HasEquipmentPurifyAction(PvfContentRecord script)
	{
		return EnumerateStrings(script.Sections, "[action type]")
			.Any((string s) => string.Equals(s, EquipmentPurifyAction, StringComparison.Ordinal));
	}

	private static bool AllowsTownAction(PvfContentRecord script)
	{
		string[] places = EnumerateStrings(script.Sections, "[action usable place]").ToArray();
		if (places.Length == 0)
		{
			return true;
		}
		return places.Any((string p) => p is "[village]" or "[seria room]");
	}

	private static bool ForbidsAmplification(PvfContentRecord script)
	{
		if (script.Sections.TryGetProperty("[impossible amplification]", out _))
		{
			return true;
		}
		return EnumerateStrings(script.Sections, "[impossible contents]")
			.Any((string v) => v is "amplify upgrade" or "amplify" or "amplification" or "invest option" or "purify");
	}

	private static string? FirstString(JsonElement sections, string tag)
	{
		return EnumerateStrings(sections, tag).FirstOrDefault();
	}

	private static IEnumerable<string> EnumerateStrings(JsonElement sections, string tag)
	{
		if (sections.ValueKind != JsonValueKind.Object || !sections.TryGetProperty(tag, out JsonElement groups) || groups.ValueKind != JsonValueKind.Array)
		{
			yield break;
		}
		foreach (JsonElement group in groups.EnumerateArray())
		{
			if (group.ValueKind != JsonValueKind.Array)
			{
				continue;
			}
			foreach (JsonElement item in group.EnumerateArray())
			{
				if (item.ValueKind == JsonValueKind.String)
				{
					string? text = item.GetString();
					if (text != null)
					{
						yield return text;
					}
				}
			}
		}
	}

	private static InventoryItemRecord RequireItem(IReadOnlyList<InventoryItemRecord> items, ItemAddress address)
	{
		InventoryItemRecord item = items.SingleOrDefault((InventoryItemRecord i) => i.Address == address)
			?? throw new InvalidDataException($"Missing owned purify item at ({address.Space},{address.Slot})");
		if (item.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item)
		{
			throw new InvalidDataException("Invalid purify item state");
		}
		return item;
	}

	private PvfContentRecord RequireConsumable(InventoryItemRecord item, DateTimeOffset now, bool permanentItems)
	{
		PvfContentRecord script = stackables.FindStackable(item.Item)
			?? throw new InvalidDataException("Purify scroll is not a consumable");
		PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(script);
		if (BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)) == 0
			|| Cn115ItemExpiration.IsExpired(item.State, rule.ExpirationLocal, now, permanentItems))
		{
			throw new InvalidDataException("Purify scroll is empty or expired");
		}
		return script;
	}
}
