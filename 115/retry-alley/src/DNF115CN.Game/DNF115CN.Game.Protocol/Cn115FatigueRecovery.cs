using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115FatigueRecovery(Cn115Fatigue fatigue, SqliteInventoryStore items, PvfContentStore stackables, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log)
{
	private readonly string process = Guid.NewGuid().ToString("N");

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public InventoryUseResult Use(GameConnectionState c, CharacterRecord character, string key, byte[] identity, Action? ensureCurrentSelection = null)
	{
		ensureCurrentSelection?.Invoke();
		EtcItemCn115.Request r = EtcItemCn115.Parse(identity);
		if (c.Session.State != SessionState.CharacterSelected || c.Session.AccountId != character.AccountId || c.Session.SelectedCharacterId != character.Id || r.Action != 54 || r.SourceSpace != 0 || r.TargetSpace != 0 || r.TargetSlot != 0)
		{
			throw new InvalidDataException("Invalid fatigue item owner or request");
		}
		InventoryUseResult inventoryUseResult = items.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		InventoryItemRecord inventoryItemRecord = items.List(character.AccountId, character.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.SourceSlot)) ?? throw new InvalidDataException("Missing fatigue item");
		PvfContentRecord script = stackables.FindStackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing fatigue item PVF");
		PvfFatigueRecovery pvfFatigueRecovery = PvfFatigueRecovery.Read(script, inventory.ItemsNeverExpire);
		DateTimeOffset utcNow = Clock.GetUtcNow();
		// Only the already validated local QA lease supplies the role's daily accounting date.
		// Cooldown and actual item expiration continue to use the normal clock.
		DateTimeOffset? isolatedAt = inventoryItemRecord.Item is 490720106u or 490720239u
			? c.MainMissions?.IsolatedFixtureUtc?.Invoke(character.AccountId, character.Id)
			: null;
		DateTimeOffset recoveryAt = isolatedAt ?? utcNow;
		string text = inventory.JobToken(character);
		short sourceSlot = r.SourceSlot;
		if (((sourceSlot < 3 || sourceSlot > 8) && !Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), r.SourceSlot, options)) || inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || character.Level < pvfFatigueRecovery.Use.MinimumLevel || character.Level > pvfFatigueRecovery.MaximumLevel || (pvfFatigueRecovery.Use.Jobs.Length != 0 && !pvfFatigueRecovery.Use.Jobs.Contains("[all]") && !pvfFatigueRecovery.Use.Jobs.Contains(text)) || (pvfFatigueRecovery.Jobs.Length != 0 && !pvfFatigueRecovery.Jobs.Contains((text, character.Growth))) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, pvfFatigueRecovery.Use.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Fatigue item level, job, instance or expiration restriction");
		}
		bool flag = new string[4] { "[usable period]", "[daily delete item]", "[weekly delete item]", "[fatiguetime monthly delete]" }.Any((string tag) => script.Sections.TryGetProperty(tag, out var _)) && !inventory.ItemsNeverExpire;
		if (flag)
		{
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(56));
			bool flag2 = ((num == 0 || num == uint.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Timed fatigue item has no instance deadline");
		}
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (!c.QuestDungeonMenu && (questAdventure != null || ((!c.SceneEntrySent || c.TutorialReturnSent) && pvfFatigueRecovery.Town)))
		{
			if (questAdventure == null)
			{
				goto IL_03b8;
			}
			if (pvfFatigueRecovery.Dungeon && questAdventure.Loaded && !questAdventure.Settled && !questAdventure.DeferredLayerMove)
			{
				DungeonCharacterLife life = questAdventure.Life;
				if (((object)life == null || !life.Dead) && (!pvfFatigueRecovery.AssaultRestricted || questAdventure.Assault == null))
				{
					goto IL_03b8;
				}
			}
		}
		throw new InvalidDataException("Fatigue item scene restriction");
		IL_03b8:
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
		if (num2 == 0)
		{
			throw new InvalidDataException("Empty fatigue item");
		}
		CharacterFatigueRecovery fatigueRecovery = fatigue.Recovery(character, inventoryItemRecord.Item, pvfFatigueRecovery.Amount, pvfFatigueRecovery.DailyUses, recoveryAt);
		if (isolatedAt.HasValue)
		{
			// The inventory transaction evaluates its deadline on the real clock. Translate the
			// remaining isolated interval, bounded by the real reset and a short commit window.
			long remainingSeconds = checked(fatigueRecovery.ValidUntil - recoveryAt.ToUnixTimeSeconds());
			if (remainingSeconds <= 0) throw new InvalidDataException("Expired fatigue period");
			long physicalLimit = checked(utcNow.ToUnixTimeSeconds() + Math.Min(remainingSeconds, 5L));
			fatigueRecovery = fatigueRecovery with
			{
				ValidUntil = Math.Min(physicalLimit, fatigue.NextReset(utcNow).ToUnixTimeSeconds())
			};
		}
		// The two local PVF descriptions have different inclusive boundaries. Check the transaction's expected balance.
		int remaining = fatigueRecovery.Expected.Limit - fatigueRecovery.Expected.Used;
		if ((inventoryItemRecord.Item == 490720106u && remaining > 126) ||
		    (inventoryItemRecord.Item == 490720239u && remaining >= 106))
		{
			throw new InvalidDataException("Fatigue above this item's permitted remaining balance");
		}
		byte[] array = ((pvfFatigueRecovery.Reusable || num2 > 1) ? inventoryItemRecord.State.ToArray() : null);
		if (!pvfFatigueRecovery.Reusable && array != null)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num2 - 1);
		}
		object obj;
		if (pvfFatigueRecovery.Use.CooldownMilliseconds != 0)
		{
			int? cooldownGroup = pvfFatigueRecovery.Use.CooldownGroup;
			object key2;
			if (cooldownGroup.HasValue)
			{
				int valueOrDefault = cooldownGroup.GetValueOrDefault();
				key2 = $"group:{valueOrDefault}";
			}
			else
			{
				key2 = $"item:{inventoryItemRecord.Item}";
			}
			obj = new InventoryUseCooldown((string)key2, utcNow.ToUnixTimeMilliseconds(), checked(utcNow.ToUnixTimeMilliseconds() + pvfFatigueRecovery.Use.CooldownMilliseconds));
		}
		else
		{
			obj = null;
		}
		InventoryUseCooldown cooldown = (InventoryUseCooldown)obj;
		ensureCurrentSelection?.Invoke();
		if (isolatedAt.HasValue && c.MainMissions?.IsolatedFixtureUtc?.Invoke(character.AccountId, character.Id) != isolatedAt)
			throw new InvalidDataException("Fatigue QA period changed before transaction");
		return items.UseOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, array, Array.Empty<InventoryGrant>(), EtcItemCn115.Result(r, 0, (!pvfFatigueRecovery.Reusable) ? 1u : 0u), null, cooldown, null, 0L, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, fatigueRecovery, 0, successfulUse: inventory.TitleUse?.Marker(Cn115TitleUseRuntime.ExtraFatigueAdapter, 1, inventoryItemRecord.Item, script), ensureCurrentSelection: ensureCurrentSelection) ?? throw new InvalidDataException("Fatigue quota, balance, cooldown or inventory changed; no consumption");
	}

	public Task UseAsync(GameConnectionState c, CharacterRecord character, EtcItemCn115.Request request, byte[] identity, ushort sequence, CancellationToken ct)
		=> UseAsync(c, character, request, identity, sequence, ct, static () => true);

	public async Task UseAsync(GameConnectionState c, CharacterRecord character, EtcItemCn115.Request request, byte[] identity, ushort sequence, CancellationToken ct, Func<bool> canUse)
	{
		ArgumentNullException.ThrowIfNull(canUse);
		byte[] keys = c.Cn115KeyMaterial;
		if (keys is not { Length: 334 } || !canUse()) return;
		long account = character.AccountId;
		long characterId = character.Id;
		var selection = Cn115TitleSync.CaptureSelection(c);
		string? token = c.Session.Token;
		using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, c.Disconnected);
		bool Current() => !lifetime.IsCancellationRequested && canUse()
			&& c.Session.State == SessionState.CharacterSelected
			&& ReferenceEquals(c.Cn115KeyMaterial, keys) && ReferenceEquals(c.Session.Token, token)
			&& Cn115TitleSync.IsCurrentSelection(c, account, characterId, selection);
		void EnsureCurrent()
		{
			lifetime.Token.ThrowIfCancellationRequested();
			if (!Current()) throw new OperationCanceledException("Fatigue item selection changed before commit");
		}
		if (!Current()) return;
		InventoryUseResult inventoryUseResult;
		string operationKey = $"fatigue:{process}:{c.ConnectionId}:{sequence}";
		bool titleUseReplayed = false;
		try
		{
			titleUseReplayed = items.FindUse(account, characterId, operationKey, identity) is not null;
			inventoryUseResult = Use(c, character, operationKey, identity, EnsureCurrent);
		}
		catch (OperationCanceledException) when (!ct.IsCancellationRequested && !Current())
		{
			return;
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "FATIGUE", "Potion retained: " + ex.Message, c.ConnectionId);
			await Send(1, 507, EtcItemCn115.Result(request, options.AvatarChangeFailureCode));
			return;
		}
		if (!Current()) return;
		await Send(1, 507, inventoryUseResult.Response);
		if (!Current()) return;
		await Send(0, 36, fatigue.Project(c, c.LastFatigueEnvelope ?? Convert.FromHexString(options.TutorialReturnHex), onlyExisting: false));
		if (!Current()) return;
		await inventory.SendBagsAsync(c, character, lifetime.Token, Current);
		if (Current() && inventory.TitleUse is { } titleUse)
			await titleUse.PublishCommittedAsync(c, account, characterId, operationKey, identity, lifetime.Token, selection, Current, titleUseReplayed);
		Task Send(byte category, ushort op, byte[] body)
		{
			if (!Current()) return Task.CompletedTask;
			byte[] frame = GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(keys, op, SkillLearningCn115.Pad(body, (op == 507) ? 16 : 8), encrypt: true));
			return c.Sink is IGuardedPacketSink guarded
				? guarded.SendGuardedAsync(frame, "CN115 fatigue recovery", Current, lifetime.Token)
				: c.Sink.SendAsync(frame, "CN115 fatigue recovery", lifetime.Token);
		}
	}
}
