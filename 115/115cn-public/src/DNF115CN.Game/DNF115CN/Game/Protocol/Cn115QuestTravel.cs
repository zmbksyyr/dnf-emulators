using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115QuestTravel(SqliteInventoryStore items, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115Progression progression, PvfQuestTravel destination, Cn115BootstrapOptions options, IProtocolLog log, TimeProvider? time = null)
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	private readonly TimeProvider clock = time ?? TimeProvider.System;

	public async Task<bool> HandleAsync(GameConnectionState c, CharacterRecord character, EtcItemCn115.Request request, byte[] identity, ushort sequence, CancellationToken ct)
	{
		InventoryItemRecord source = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.SourceSpace, request.SourceSlot));
		if ((object)source == null || !PvfQuestTravel.Supports(delivery.Stackable(source.Item)))
		{
			return false;
		}
		CharacterRecord moved = null;
		bool changed = false;
		byte[] response;
		try
		{
			if (c.QuestAdventure != null || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent) || c.QuestTownId != character.TownId || c.QuestTownArea != character.AreaId || !character.TutorialCompleted || request.SourceSpace != 0 || request.SourceSlot < 0 || request.TargetSpace != 0 || request.TargetSlot != 0 || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6)) == 0)
			{
				throw new InvalidDataException("Quest travel requires owned town item");
			}
			PvfConsumableRules.Rule rule = PvfConsumableRules.Read(delivery.Stackable(source.Item), inventory.ItemsNeverExpire);
			IReadOnlyList<uint> completed = characters.CompletedQuests(character.AccountId, character.Id);
			if (character.Level < Math.Max(rule.MinimumLevel, destination.Minimum) || destination.Required.Any((ushort q) => !completed.Contains(q)) || destination.Excluded.Any((ushort q) => completed.Contains(q)) || Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, clock.GetUtcNow(), inventory.ItemsNeverExpire))
			{
				throw new InvalidDataException("Quest travel requirements not met");
			}
			IReadOnlyList<QuestRecord> readOnlyList = characters.ActiveQuests(character.AccountId, character.Id);
			PvfQuestChain chain = progression.Chain;
			ushort[] array = (from q in readOnlyList
				where q.Remaining != 0 && chain.Objective(q.Id) is PvfQuestObjectives.UseItem useItem && useItem.Item == source.Item && chain.CanAccept(character, q.Id, completed)
				select q.Id).ToArray();
			long num = clock.GetUtcNow().ToUnixTimeMilliseconds();
			response = EtcItemCn115.Result(request, 0, 0u);
			string key = Cn110GeneralDurableWireReplayR400.QuestTravel(character.AccountId, character.Id, sequence, identity);
			InventoryTravelUpdate travel = new InventoryTravelUpdate(character, new CharacterLocation(destination.Town, destination.Area, destination.X, destination.Y, character.TownState), readOnlyList, completed, array);
			InventoryUseResult inventoryUseResult = items.UseOnce(character.AccountId, character.Id, key, identity, source, source.State, Array.Empty<InventoryGrant>(), response, null, new InventoryUseCooldown($"item:{source.Item}", num, checked(num + rule.CooldownMilliseconds)), null, 0L, null, null, travel, null, null, null, null, null, null, null, null, null, null, null, null, null, 0) ?? throw new InvalidDataException("Quest travel cooldown or saved-state conflict");
			response = inventoryUseResult.Response;
			moved = characters.Find(character.AccountId, character.Id);
			changed = array.Length != 0;
			c.QuestTownId = moved.TownId;
			c.QuestTownArea = moved.AreaId;
			c.QuestTownX = moved.X;
			c.QuestTownY = moved.Y;
			log.Write(ProtocolLogLevel.Info, "QUEST-TRAVEL", $"Item={source.Item} town={moved.TownId}/{moved.AreaId} quests=[{string.Join(',', array)}] replay={inventoryUseResult.Replayed}", c.ConnectionId);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is OverflowException || ex is ArgumentException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "QUEST-TRAVEL", "Item retained; " + ex.Message, c.ConnectionId);
			response = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
		}
		await c.Sink.SendAsync(GamePacketCn115.Seal(1, 507, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 507, response, encrypt: true)), "CN115 quest travel item result", ct);
		if (changed)
		{
			await progression.SendProgressAsync(c, moved, ct);
		}
		await inventory.SendBagsAsync(c, moved ?? character, ct);
		if ((object)moved != null)
		{
			await Cn115TownQuestRefresh.SendAsync(c, moved.Id, moved.TownState, options, ct);
		}
		return true;
	}
}
