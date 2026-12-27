#nullable enable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115WeiyangFundingHandler(
	ICharacterStore characters,
	SqliteInventoryStore store,
	IProtocolLog log) : IGameMessageHandler
{
	private readonly ConcurrentDictionary<long, int> pledgedGold = new();

	public byte Category => 1;

	public ushort OpCode => WeiyangCraftCn115.CompassFundingOp;

	public int PledgedAmount(long characterId) =>
		pledgedGold.GetOrAdd(characterId, id => store.GetWeiyangFunding(id));

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 13)
		{
			return;
		}
		if (connection.Cn115KeyMaterial is not { Length: 334 } keys ||
			connection.Session.AccountId is not long account ||
			connection.Session.SelectedCharacterId is not long characterId)
		{
			return;
		}
		CharacterRecord? character = characters.Find(account, characterId);
		if (character == null)
		{
			return;
		}
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
		{
			return;
		}

		WeiyangCraftCn115.FundingResult result;
		try
		{
			if ((connection.SceneEntrySent && !connection.TutorialReturnSent) || connection.QuestDungeonMenu || connection.QuestAdventure != null)
			{
				result = new WeiyangCraftCn115.FundingResult(Accepted: false, Error: 0x72);
			}
			else
			{
				byte[] plain = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
				WeiyangCraftCn115.CompassFunding req = WeiyangCraftCn115.ParseCompassFunding(plain);
				if (req.UnverifiedValue < 0 || (long)req.UnverifiedValue > store.Gold(account, characterId))
				{
					result = new WeiyangCraftCn115.FundingResult(Accepted: false, Error: 0x5f);
				}
				else
				{
					store.SetWeiyangFunding(characterId, req.UnverifiedValue);
					pledgedGold[characterId] = req.UnverifiedValue;
					result = new WeiyangCraftCn115.FundingResult(Accepted: true, Error: 0);
				}
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "WEIYANG-FUND", $"C1892 rejected: {ex.Message}", connection.ConnectionId);
			result = new WeiyangCraftCn115.FundingResult(Accepted: false, Error: 1);
		}

		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		byte[] body = WeiyangCraftCn115.BuildFundingResult(result);
		byte[] padded = new byte[16];
		body.CopyTo(padded, 0);
		await connection.Sink.SendAsync(
			GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, padded, encrypt: true)),
			"CN115 Weiyang compass funding result",
			ct).ConfigureAwait(false);
	}
}
