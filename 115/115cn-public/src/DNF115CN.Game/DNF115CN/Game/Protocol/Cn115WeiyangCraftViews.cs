using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115WeiyangCraftViews
{
	private sealed class View
	{
		public InventoryCraftState? State;

		public Dictionary<(long Character, ushort Op, ushort Sequence), Cn115WeiyangCraftIntent> Requests { get; } = new Dictionary<(long, ushort, ushort), Cn115WeiyangCraftIntent>();
	}

	private static readonly ConditionalWeakTable<GameConnectionState, View> views = new ConditionalWeakTable<GameConnectionState, View>();

	public static void Remember(GameConnectionState connection, InventoryCraftState state)
	{
		views.GetOrCreateValue(connection).State = state;
	}

	internal static InventoryCraftState? Delivered(GameConnectionState connection, CharacterRecord character)
	{
		var state = views.GetOrCreateValue(connection).State;
		return state != null && state.Account == character.AccountId && state.Character == character.Id ? state : null;
	}

	public static InventoryCraftState State(GameConnectionState connection, CharacterRecord character, SqliteInventoryStore store) =>
		Delivered(connection, character) ?? throw new InvalidDataException("Craft requires a successfully delivered owned inventory view");

	public static Cn115WeiyangCraftIntent Intent(GameConnectionState connection, CharacterRecord character, ushort op, ushort sequence, ReadOnlySpan<byte> body, Cn115WeiyangCraftRequests service, SqliteInventoryStore store)
	{
		View orCreateValue = views.GetOrCreateValue(connection);
		(long, ushort, ushort) key = (character.Id, op, sequence);
		byte[] array = Cn115WeiyangCraftRequests.Identity(op, body, ignorePrefix: true);
		if (orCreateValue.Requests.TryGetValue(key, out Cn115WeiyangCraftIntent value))
		{
			if (!((ReadOnlySpan<byte>)value.Identity.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
			{
				throw new InvalidDataException("Craft sequence already describes another request");
			}
			return value;
		}
		Cn115WeiyangCraftIntent cn115WeiyangCraftIntent = service.PrepareIntent(character, op, array, State(connection, character, store));
		if (orCreateValue.Requests.Count >= 64)
		{
			orCreateValue.Requests.Clear();
		}
		orCreateValue.Requests.Add(key, cn115WeiyangCraftIntent);
		return cn115WeiyangCraftIntent;
	}

	public static void ClearIntent(GameConnectionState connection, long characterId, ushort op, ushort sequence)
	{
		if (views.TryGetValue(connection, out View? value))
		{
			value.Requests.Remove((characterId, op, sequence));
		}
	}

	internal static string Key(ushort op, byte[] identity, InventoryCraftState state)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(state.Account);
		binaryWriter.Write(state.Character);
		binaryWriter.Write(op);
		binaryWriter.Write(identity.Length);
		binaryWriter.Write(identity);
		binaryWriter.Write(state.Gold);
		AccountVaultGoldBalance accountVault = state.AccountVault;
		if ((object)accountVault != null)
		{
			binaryWriter.Write("account-vault");
			binaryWriter.Write(accountVault.Capacity);
			binaryWriter.Write(accountVault.Gold);
		}
		foreach (InventoryItemRecord item in from i in state.Items
			orderby i.Address.Space, i.Address.Slot
			select i)
		{
			binaryWriter.Write(item.Instance);
			binaryWriter.Write(item.Item);
			binaryWriter.Write(item.Address.Space);
			binaryWriter.Write(item.Address.Slot);
			binaryWriter.Write(state.Revisions.GetValueOrDefault(item.Instance));
			byte[][] array = new byte[4][]
			{
				item.State,
				item.Sockets,
				item.Auxiliary,
				item.Fusion ?? Array.Empty<byte>()
			};
			foreach (byte[] array2 in array)
			{
				binaryWriter.Write(array2.Length);
				binaryWriter.Write(array2);
			}
		}
		return $"weiyang-state:{op}:{Convert.ToHexString(SHA256.HashData(memoryStream.ToArray())).ToLowerInvariant()}";
	}
}
