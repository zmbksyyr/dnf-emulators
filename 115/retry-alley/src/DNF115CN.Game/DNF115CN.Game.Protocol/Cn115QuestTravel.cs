using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115QuestTravel(SqliteInventoryStore items, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115Progression progression, PvfQuestTravel destination, Cn115BootstrapOptions options, IProtocolLog log, TimeProvider? time = null)
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	private readonly TimeProvider clock = time ?? TimeProvider.System;

	public Task<bool> HandleAsync(GameConnectionState c, CharacterRecord character, EtcItemCn115.Request request, byte[] identity, ushort sequence, CancellationToken ct)
        => HandleAsync(c, character, request, identity, sequence, ct, static () => true);

    public async Task<bool> HandleAsync(GameConnectionState c, CharacterRecord character, EtcItemCn115.Request request, byte[] identity, ushort sequence, CancellationToken ct, Func<bool> canUse)
    {
        ArgumentNullException.ThrowIfNull(canUse);
        byte[] keys = c.Cn115KeyMaterial;
        if (keys is not { Length: 334 } || !canUse()) return true;
        var selection = Cn115TitleSync.CaptureSelection(c);
        string? token = c.Session.Token;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, c.Disconnected);
        bool Current() => !lifetime.IsCancellationRequested && canUse()
            && c.Session.State == SessionState.CharacterSelected
            && ReferenceEquals(c.Cn115KeyMaterial, keys) && ReferenceEquals(c.Session.Token, token)
            && Cn115TitleSync.IsCurrentSelection(c, character.AccountId, character.Id, selection);
        void EnsureCurrent()
        {
            lifetime.Token.ThrowIfCancellationRequested();
            if (!Current()) throw new OperationCanceledException("Quest travel selection changed before commit");
        }
        if (!Current()) return true;
		InventoryItemRecord source = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.SourceSpace, request.SourceSlot));
		if ((object)source == null || !PvfQuestTravel.Supports(delivery.Stackable(source.Item)))
		{
			return false;
		}
		CharacterRecord moved = null;
		bool changed = false;
        bool committed = false;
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
			string key = $"quest-travel:{instance}:{c.ConnectionId}:{sequence}";
			InventoryTravelUpdate travel = new InventoryTravelUpdate(character, new CharacterLocation(destination.Town, destination.Area, destination.X, destination.Y, character.TownState), readOnlyList, completed, array);
			InventoryUseResult inventoryUseResult = items.UseOnce(character.AccountId, character.Id, key, identity, source, source.State, Array.Empty<InventoryGrant>(), response, null, new InventoryUseCooldown($"item:{source.Item}", num, checked(num + rule.CooldownMilliseconds)) { CurrentUnixMilliseconds = () => clock.GetUtcNow().ToUnixTimeMilliseconds() }, null, 0L, null, null, travel, null, null, null, null, null, null, null, null, null, null, null, null, null, 0, ensureCurrentSelection: EnsureCurrent) ?? throw new InvalidDataException("Quest travel cooldown or saved-state conflict");
			committed = true;
			response = inventoryUseResult.Response;
			if (!Current()) return true;
			moved = characters.Find(character.AccountId, character.Id);
			changed = array.Length != 0;
			c.QuestTownId = moved.TownId;
			c.QuestTownArea = moved.AreaId;
			c.QuestTownX = moved.X;
			c.QuestTownY = moved.Y;
			log.Write(ProtocolLogLevel.Info, "QUEST-TRAVEL", $"Item={source.Item} town={moved.TownId}/{moved.AreaId} quests=[{string.Join(',', array)}] replay={inventoryUseResult.Replayed}", c.ConnectionId);
		}
		catch (OperationCanceledException) when (!ct.IsCancellationRequested && !Current())
        {
            return true;
        }
        catch (Exception ex) when (committed && ex is not OperationCanceledException)
        {
            // The parent etc-item handler converts data/argument errors into failure ACKs.
            // After UseOnce returned, preserve success and let Dispatcher isolate projection faults.
            throw new InvalidOperationException("Quest travel committed; projection failed; restore from receipt", ex);
        }
		catch (Exception ex) when (!committed && ((ex is InvalidDataException || ex is OverflowException || ex is ArgumentException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "QUEST-TRAVEL", "Item retained; " + ex.Message, c.ConnectionId);
			response = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
		}
        try
        {
		if (!Current()) return true;
        byte[] reply = GamePacketCn115.Seal(1, 507, Cn115PacketCipher.Transform(keys, 507, response, encrypt: true));
        if (c.Sink is IGuardedPacketSink guarded)
        {
            if (!await guarded.SendGuardedAsync(reply, "CN115 quest travel item result", Current, lifetime.Token)) return true;
        }
        else await c.Sink.SendAsync(reply, "CN115 quest travel item result", lifetime.Token);
        if (!Current()) return true;
		if (changed)
		{
			await progression.SendProgressAsync(c, moved, lifetime.Token, Current);
		}
		if (!Current()) return true;
        await inventory.SendBagsAsync(c, moved ?? character, lifetime.Token, Current);
        if (!Current()) return true;
		if ((object)moved != null)
		{
			await Cn115TownQuestRefresh.SendAsync(c, moved.Id, moved.TownState, options, lifetime.Token, Current);
		}
		return true;
        }
        catch (Exception ex) when (committed && ex is not OperationCanceledException)
        {
            throw new InvalidOperationException("Quest travel committed; projection failed; restore from receipt", ex);
        }
	}
}
