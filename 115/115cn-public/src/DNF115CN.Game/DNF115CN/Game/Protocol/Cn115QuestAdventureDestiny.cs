using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
	internal const uint DestinyDungeonId = 400001963u;

	private async Task<bool> HandleDestinyDungeonPacketAsync(GameConnectionState c, CharacterRecord character,
		byte[] keys, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		// ServerComposition already supplies the same account event service for weekly clears.
		if (WeeklyActivity is not { } events || !events.CanUseDestiny(c, character)) return true;
		try
		{
			switch (op)
			{
				case 1944 when frame.Length == 13:
					await EnterDestinyDungeonAsync(c, character, events, keys, frame, ct);
					break;
				case 1945 when frame.Length == 21:
					events.DestinyDungeonClearNode(c, character, Cn115PacketCipher.Transform(keys, op, frame.Span[13..], false));
					break;
				case 1895:
					if (events.DestinyDungeonResult(c, character) is { } result)
						await Send(c, 0, 2047, result, ct);
					break;
				case 1896 when frame.Length == 21:
					if (events.DestinyDungeonEquipChange(c, character, Cn115PacketCipher.Transform(keys, op, frame.Span[13..], false)))
						await events.SendDestinyStatusAsync(c, character, ct);
					break;
				case 1897: // Client card selection; no account reward.
					break;
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or FormatException)
		{
			_log.Write(ProtocolLogLevel.Warn, "DESTINY", $"Invalid C{op}: {ex.GetType().Name}", c.ConnectionId);
		}
		return true;
	}

	private async Task EnterDestinyDungeonAsync(GameConnectionState c, CharacterRecord character,
		Cn115ActivityEvents events, byte[] keys, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.QuestAdventure != null || (c.QuestTownId ?? character.TownId) != 135u) return;
		var profile = OrdinaryProfiles.FirstOrDefault(p => p.Id == DestinyDungeonId && p.Quest == 0);
		if (profile == null)
		{
			_log.Write(ProtocolLogLevel.Warn, "DESTINY", "No destiny dungeon profile available", c.ConnectionId);
			return;
		}
		byte[] plain = Convert.FromHexString(profile.RequestHex);
		if (plain.Length != 32 || BinaryPrimitives.ReadUInt32LittleEndian(plain) != DestinyDungeonId) return;
		byte[] request = new byte[45];
		frame.Span[..13].CopyTo(request);
		BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(1), 16);
		BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(3), (uint)request.Length);
		Cn115PacketCipher.Transform(keys, 16, plain, true).CopyTo(request, 13);

		var owner = c.Session.ReadIdentity();
		c.QuestDungeonMenu = true;
		c.PendingQuestContinuation = null;
		c.QuestContinuationRetryRequested = false;
		await EnterDungeonGateAsync(c, character, ct);
		if (!c.Session.Owns(owner)) return;
		await Send(c, 0, 27, Convert.FromHexString(profile.SelectionHex), ct);
		if (!c.Session.Owns(owner)) return;
		await SendDungeonUserStateAsync(c, character.Id, ct);
		if (!c.Session.Owns(owner)) return;
		// Keep the normal admission checks. A rejection must not create a reward tracker.
		if (await HandleAsync(c, 16, request, ct) && c.Session.Owns(owner))
			events.BeginDestinyRun(c, character);
	}
}
