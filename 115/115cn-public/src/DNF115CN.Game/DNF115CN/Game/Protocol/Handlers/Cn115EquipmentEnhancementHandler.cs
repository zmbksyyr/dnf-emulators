using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115EquipmentEnhancementHandler(ICharacterStore characters, Cn115EquipmentEnhancements service, Cn115Inventory inventory, IProtocolLog log, ushort opCode, Cn115TitleRandomEnchants? titles = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opCode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null)
		{
			return;
		}
		var stamp = connection.Session.ReadIdentity();
        bool committed = false;
        byte[] identity = null;
		try
		{
			if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Equipment enhancement requires town");
			}
			identity = Cn115PacketCipher.Transform(cn115KeyMaterial, opCode, frame.Span.Slice(13), encrypt: false);
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            string key = Cn110EconomicWireReplayR130.Resolve(character.AccountId,character.Id,$"enhance:{opCode}",value,identity);
			InventoryUseResult inventoryUseResult = ((opCode == 272) ? titles?.TryEnchant(character, key, identity, new byte[5]) ?? service.Enchant(character, key, identity, new byte[5]) : service.Invest(character, key, identity, Convert.FromHexString("0000000000")));
			committed = true;
            byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opCode, inventoryUseResult.Response, encrypt: true);
			if (!connection.Session.Owns(stamp)) return;
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opCode, array), "CN115 enhancement result", ct);
			ItemAddress first, second;
            if (opCode == 272)
            {
                var request = EquipmentEnhancementCn115.ParseEnchant(identity);
                first = new ItemAddress(request.TargetSpace, request.TargetSlot);
                second = new ItemAddress(request.SourceSpace, request.SourceSlot);
            }
            else
            {
                var request = EquipmentEnhancementCn115.ParseInvest(identity);
                first = new ItemAddress(0, request.SourceSlot);
                second = new ItemAddress(checked((byte)request.TargetSpace), request.TargetSlot);
            }
            if (opCode != 272 || first.Space != 7)
                await inventory.SendEquipmentEditSlotsAsync(connection, character, stamp, first, second, ct);
            else
                await inventory.SendBagsAsync(connection, character, ct);
            if (connection.Session.Owns(stamp))
                await inventory.RefreshAsync(connection, character, ct);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is InvalidOperationException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			if (!committed && connection.Session.Owns(stamp))
            {
                ushort reason = 7;
                if (opCode == 205)
                {
                    try
                    {
                        if (identity != null && inventory.TrainingRestrictions is { } restrictions)
                        {
                            var req = EquipmentEnhancementCn115.ParseInvest(identity);
                            var target = inventory.Items(character).SingleOrDefault(i =>
                                i.Address.Space == req.TargetSpace && i.Address.Slot == req.TargetSlot && i.Item == req.TargetItem);
                            if (target != null && restrictions.BlocksAmplification(character, target)) reason = 8;
                        }
                    }
                    catch (InvalidDataException) { /* Invalid request keeps native default reason 7. */ }
                    byte[] refused = { 0, (byte)reason, 0 };
                    await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opCode,
                        Cn115PacketCipher.Transform(cn115KeyMaterial, opCode, refused, true)), "CN115 enhancement refused", ct);
                }
                else if (opCode == 272)
                {
                    byte[] refused = { 0, (byte)reason, 0, 0, 0, 0, 0, 0 };
                    await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opCode,
                        Cn115PacketCipher.Transform(cn115KeyMaterial, opCode, refused, true)), "CN115 enchant refused", ct);
                }
            }
            log.Write(ProtocolLogLevel.Warn, "ENHANCE", $"Rejected op{opCode}: {ex.Message}; body={((identity == null) ? "<undecrypted>" : Convert.ToHexString(identity))}", connection.ConnectionId);
		}
	}
}
