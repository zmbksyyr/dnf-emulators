using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

#nullable enable annotations

namespace DNF115CN.Game.Protocol;

// 56.2.17.0 C135 and PVF name policy. Atomic local rename and old-name reservation.

public enum RenameStatus
{
	Renamed = 1,
	InvalidName = 2,
	NameTaken = 3,
	NameReserved = 4,
	Cooldown = 5,
	UnsupportedState = 6,
	ConcurrencyConflict = 7
}

public sealed record RenameOutcome(RenameStatus Status, CharacterRecord? Character = null, long? RetryAtUnix = null)
{
	public bool Ok => Status == RenameStatus.Renamed;
}





public sealed class Cn115CharacterRenameStore(SqliteConnectionFactory factory)
{
	private readonly object gate = new();
	private bool migrated;

	public void EnsureSchema()
	{
		lock (gate)
		{
			if (migrated)
			{
				return;
			}
			using SqliteConnection connection = factory.Open();
			using (SqliteCommand probe = connection.CreateCommand())
			{
				probe.CommandText = "SELECT COUNT(*) FROM pragma_table_info('character') WHERE name='renamed_at'";
				if (Convert.ToInt64(probe.ExecuteScalar() ?? 0L) == 0L)
				{
					using SqliteCommand alter = connection.CreateCommand();
					alter.CommandText = "ALTER TABLE character ADD COLUMN renamed_at INTEGER CHECK(renamed_at IS NULL OR renamed_at>=0)";
					alter.ExecuteNonQuery();
				}
			}
			using (SqliteCommand release = connection.CreateCommand())
			{
				release.CommandText = "CREATE TABLE IF NOT EXISTS released_character_name(\r\n    name TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,\r\n    reusable_at INTEGER NOT NULL CHECK(reusable_at>0))";
				release.ExecuteNonQuery();
			}
			migrated = true;
		}
	}

	public long? RenamedAt(long accountId, long characterId)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT renamed_at FROM character WHERE account_id=$account AND character_id=$character";
		command.Parameters.AddWithValue("$account", accountId);
		command.Parameters.AddWithValue("$character", characterId);
		object? value = command.ExecuteScalar();
		if (value is null || value is DBNull)
		{
			return null;
		}
		return Convert.ToInt64(value);
	}

	/// <summary>现役角色是否已占用该名（NOCASE）。</summary>
	public bool NameTaken(string name, long exceptCharacterId)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE name=$name COLLATE NOCASE AND character_id<>$except)";
		command.Parameters.AddWithValue("$name", name);
		command.Parameters.AddWithValue("$except", exceptCharacterId);
		return Convert.ToInt64(command.ExecuteScalar() ?? 0L) != 0L;
	}

	/// <summary>该名是否仍在别人的 180 天保留期内。</summary>
	public bool NameReserved(string name, long nowUnix)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM released_character_name WHERE name=$name AND reusable_at>$now)";
		command.Parameters.AddWithValue("$name", name);
		command.Parameters.AddWithValue("$now", nowUnix);
		return Convert.ToInt64(command.ExecuteScalar() ?? 0L) != 0L;
	}

	/// <summary>
	/// 一条事务内提交改名：先查后写、二次确认，避免并发两笔改名抢同一个名字。
	/// 返回 false 表示并发冲突（角色行或名字在事务内被别人改动）。
	/// </summary>
	// A nonzero C135 selector identifies a card in the player's normal bag.
	internal sealed record CardUse(InventoryItemRecord Item, byte[] Identity, Func<bool> Current);

	private static bool ChargeCard(SqliteConnection db, SqliteTransaction tx, long character, CardUse use)
	{
		var card = use.Item;
		if (!use.Current() || card.Item != 490720240 || card.Address.Space != 0 || card.Address.Slot <= 0
			|| card.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(card.State.AsSpan(2)) != card.Item)
			return false;
		uint count = BinaryPrimitives.ReadUInt32LittleEndian(card.State.AsSpan(6));
		if (count == 0) return false;
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		const string match = " WHERE character_id=$owner AND instance_id=$instance AND space=0 AND slot=$slot AND item_id=$item AND state=$state";
		cmd.CommandText = (count == 1 ? "DELETE FROM character_item" : "UPDATE character_item SET state=$new") + match;
		cmd.Parameters.AddWithValue("$owner", character);
		cmd.Parameters.AddWithValue("$instance", card.Instance);
		cmd.Parameters.AddWithValue("$slot", card.Address.Slot);
		cmd.Parameters.AddWithValue("$item", (long)card.Item);
		cmd.Parameters.AddWithValue("$state", card.State);
		if (count > 1)
		{
			byte[] next = (byte[])card.State.Clone();
			BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(6), count - 1);
			cmd.Parameters.AddWithValue("$new", next);
		}
		if (cmd.ExecuteNonQuery() != 1) return false;
		using var receipt = db.CreateCommand();
		receipt.Transaction = tx;
		receipt.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($id,$key,$hash,$reply)";
		receipt.Parameters.AddWithValue("$id", character);
		receipt.Parameters.AddWithValue("$key", $"rename-card:{card.Instance}:{Guid.NewGuid():N}");
		receipt.Parameters.AddWithValue("$hash", System.Security.Cryptography.SHA256.HashData(use.Identity));
		receipt.Parameters.AddWithValue("$reply", new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 });
		return receipt.ExecuteNonQuery() == 1;
	}

	public bool Commit(long accountId, long characterId, string oldName, string newName, byte[] nameBytes, long nowUnix, long releaseUntilUnix)
		=> CommitCore(accountId, characterId, oldName, newName, nameBytes, nowUnix, releaseUntilUnix, null);

	internal bool CommitCore(long accountId, long characterId, string oldName, string newName, byte[] nameBytes,
		long nowUnix, long releaseUntilUnix, CardUse? card)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using (SqliteCommand taken = connection.CreateCommand())
		{
			taken.Transaction = transaction;
			taken.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE name=$name COLLATE NOCASE AND character_id<>$character)";
			taken.Parameters.AddWithValue("$name", newName);
			taken.Parameters.AddWithValue("$character", characterId);
			if (Convert.ToInt64(taken.ExecuteScalar() ?? 0L) != 0L)
			{
				transaction.Rollback();
				return false;
			}
		}
		using (SqliteCommand reserved = connection.CreateCommand())
		{
			reserved.Transaction = transaction;
			reserved.CommandText = "SELECT EXISTS(SELECT 1 FROM released_character_name WHERE name=$name AND reusable_at>$now)";
			reserved.Parameters.AddWithValue("$name", newName);
			reserved.Parameters.AddWithValue("$now", nowUnix);
			if (Convert.ToInt64(reserved.ExecuteScalar() ?? 0L) != 0L)
			{
				transaction.Rollback();
				return false;
			}
		}
		int updated;
		using (SqliteCommand update = connection.CreateCommand())
		{
			update.Transaction = transaction;
			update.CommandText = "UPDATE character SET name=$name, name_bytes=$bytes, renamed_at=COALESCE($at, renamed_at)\r\nWHERE account_id=$account AND character_id=$character AND name=$previous";
			update.Parameters.AddWithValue("$name", newName);
			update.Parameters.AddWithValue("$bytes", nameBytes);
			update.Parameters.AddWithValue("$at", nowUnix);
			update.Parameters.AddWithValue("$account", accountId);
			update.Parameters.AddWithValue("$character", characterId);
			update.Parameters.AddWithValue("$previous", oldName);
			updated = update.ExecuteNonQuery();
		}
		if (updated != 1)
		{
			transaction.Rollback();
			return false;
		}
		using (SqliteCommand release = connection.CreateCommand())
		{
			release.Transaction = transaction;
			release.CommandText = "INSERT INTO released_character_name(name, reusable_at) VALUES($old,$until)\r\nON CONFLICT(name) DO UPDATE SET reusable_at=excluded.reusable_at";
			release.Parameters.AddWithValue("$old", oldName);
			release.Parameters.AddWithValue("$until", releaseUntilUnix);
			release.ExecuteNonQuery();
		}
		if (card != null && (!ChargeCard(connection, transaction, characterId, card) || !card.Current()))
		{
			transaction.Rollback();
			return false;
		}
		transaction.Commit();
		return true;
	}
}

/// <summary>Local rename policy backed by the pinned PVF name tables.</summary>
public sealed class Cn115CharacterRename(Cn115CharacterRenameStore store, IProtocolLog log)
{
	// [SERVER_POLICY] Keep the existing selector-0 local service; explicit card use is transactional.
	public const int CooldownSeconds = 0;

	/// <summary>Fallback old-name reservation, matched by the pinned PVF.</summary>
	public const int ReleaseSeconds = 15552000;
	// [SERVER_POLICY] Match the local character creation limit.
	public int MaximumNameBytes { get; init; } = 12;

	public Func<long> Clock { get; init; } = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	/// <summary>只读校验（客户端「检查名字」按钮），不改任何数据。</summary>
	public RenameOutcome Check(CharacterRecord character, byte[] nameBytes)
	{
		string name;
		try
		{
			name = Cn115NameCheckHandler.DecodeName(nameBytes);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
		{
			return new RenameOutcome(RenameStatus.InvalidName);
		}
		if (!PvfRenamePolicy.Live.Accept(name, nameBytes, MaximumNameBytes))
		{
			return new RenameOutcome(RenameStatus.InvalidName);
		}
		if (string.Equals(name, character.Name, StringComparison.OrdinalIgnoreCase))
		{
			// 改成同名没有意义，且会白烧一次 90 天冷却。
			return new RenameOutcome(RenameStatus.InvalidName);
		}
		long now = Clock();
		if (store.NameTaken(name, character.Id))
		{
			return new RenameOutcome(RenameStatus.NameTaken);
		}
		if (store.NameReserved(name, now))
		{
			return new RenameOutcome(RenameStatus.NameReserved);
		}
		if (store.RenamedAt(character.AccountId, character.Id) is long renamedAt && now - renamedAt < CooldownSeconds)
		{
			return new RenameOutcome(RenameStatus.Cooldown, null, renamedAt + CooldownSeconds);
		}
		return new RenameOutcome(RenameStatus.Renamed);
	}

	/// <summary>Validate and commit the character name and reservation in one transaction.</summary>
	public RenameOutcome Rename(CharacterRecord character, byte[] nameBytes)
		=> RenameUsingCard(character, nameBytes, null);

	internal RenameOutcome RenameUsingCard(CharacterRecord character, byte[] nameBytes, Cn115CharacterRenameStore.CardUse? card)
	{
		RenameOutcome checkedOutcome = Check(character, nameBytes);
		if (!checkedOutcome.Ok)
		{
			log.Write(ProtocolLogLevel.Warn, "CHARACTER-RENAME", $"Refused: {checkedOutcome.Status} character={character.Id}", 0L);
			return checkedOutcome;
		}
		string newName = Cn115NameCheckHandler.DecodeName(nameBytes);
		long now = Clock();
		bool committed = store.CommitCore(character.AccountId, character.Id, character.Name, newName, nameBytes, now, now + PvfRenamePolicy.Live.ReleaseSeconds, card);
		if (!committed)
		{
			return new RenameOutcome(RenameStatus.ConcurrencyConflict);
		}
		CharacterRecord renamed = character with { Name = newName, NameBytes = nameBytes };
		log.Write(ProtocolLogLevel.Info, "CHARACTER-RENAME", $"character={character.Id} renamed=1 policy={(card == null ? "local-free" : "card")}", 0L);
		return new RenameOutcome(RenameStatus.Renamed, renamed, now + CooldownSeconds);
	}
}

// 56.2.17.0 0x140DFDB7F sends C135. 0x144F659C0 reads only the common result.
public sealed class Cn115CharacterRenameHandler(Cn115CharacterRename service, ICharacterStore characters, IProtocolLog log)
{
    public Cn115Inventory? Inventory { get; init; }

    private Cn115CharacterRenameStore.CardUse? FindCard(CharacterRecord character, ushort selector, byte[] body, Func<bool> current)
    {
        if (Inventory is not { } inventory || !current() || selector == 0 || selector > short.MaxValue) return null;
        var card = inventory.Items(character).SingleOrDefault(i => i.Address == new ItemAddress(0, (short)selector));
        if (card is not { Item: 490720240 } || card.State.Length != 212 || card.Sockets.Length != 0
            || card.Auxiliary.Length != 0 || card.Fusion is { Length: > 0 }) return null;
        var def = inventory.Stackable(card.Item);
        if (def is null) return null;
        var rule = PvfConsumableRules.Read(def, inventory.ItemsNeverExpire);
        var action = PvfEnchantmentRules.Values(def.Sections, "[action type]");
        var places = PvfEnchantmentRules.Values(def.Sections, "[action usable place]");
        if (!places.Any(p => p.ValueKind == System.Text.Json.JsonValueKind.String && p.GetString() is "[village]" or "[seria room]")) return null;
        if (rule.Type != "[waste]" || rule.MinimumLevel > character.Level || action.Length != 1
            || action[0].ValueKind != System.Text.Json.JsonValueKind.String || action[0].GetString() != "[character name change]"
            || !inventory.CanUseBagStack(character, card, def, rule.ExpirationLocal)) return null;
        return new Cn115CharacterRenameStore.CardUse(card, body, current);
    }

    public const ushort RequestOpCode = 135;
    public const ushort RefusalOpCode = 135;
    public sealed record Request(byte Slot,byte[] OldName,byte[] NewName,ushort Selector);
    public static Request ParseRequest(ReadOnlySpan<byte> body,int maximumNameBytes)
    {
        if(body.Length<12) throw new InvalidDataException("Short rename request");
        byte slot=body[0]; int at=1;
        byte[] ReadName(ReadOnlySpan<byte> data,ref int offset)
        {
            if(offset+4>data.Length) throw new InvalidDataException("Missing name length");
            uint n=BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset)); offset+=4;
            if(n<1 || n>maximumNameBytes || n>data.Length-offset) throw new InvalidDataException("Invalid name length");
            byte[] result=data.Slice(offset,(int)n).ToArray(); offset+=(int)n;
            if(result.AsSpan().Contains((byte)0)) throw new InvalidDataException("Name terminator is forbidden");
            return result;
        }
        byte[] previous=ReadName(body,ref at), next=ReadName(body,ref at);
        if(at+3>body.Length || body[at++]!=5) throw new InvalidDataException("Invalid rename confirmation");
        ushort selector=BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(at)); at+=2;
        int pad=body.Length-at;
        if(pad>0 && (pad>15 || body.Length%16!=0 || body.Slice(at).IndexOfAnyExcept((byte)0)>=0))
            throw new InvalidDataException("Unexpected rename tail");
        return new Request(slot,previous,next,selector);
    }
    public static byte[] ParseName(ReadOnlySpan<byte> body,int maximumNameBytes) => ParseRequest(body,maximumNameBytes).NewName;
    public static byte[] BuildRefusal(RenameStatus status)
    {
        byte[] reply=new byte[8];
        ushort code=status switch { RenameStatus.InvalidName=>2, RenameStatus.NameTaken=>7,
            RenameStatus.NameReserved=>24, RenameStatus.Cooldown=>20, _=>1 };
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1),code); return reply;
    }
    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        byte[] reply=BuildRefusal(RenameStatus.UnsupportedState);
        CharacterRecord? refresh = null;
        Func<bool>? stillSelected = null;
        if(connection.Session.State==SessionState.CharacterSelected && connection.Session.AccountId is long account
            && connection.Session.SelectedCharacterId is long id)
        {
            try
            {
                var body=Cn115AvatarFamilyWire.OpenBody(connection,RequestOpCode,frame.Span);
                var request=ParseRequest(body,service.MaximumNameBytes);
                var character=characters.Find(account,id);
                if(character is not null && character.Slot==request.Slot && character.NameBytes.AsSpan().SequenceEqual(request.OldName))
                {
                    // [SERVER_POLICY] Selector 0 retains the established local free service. Never fall back from a failed card.
                    var selection = Cn115TitleSync.CaptureSelection(connection);
                    bool Current() => !ct.IsCancellationRequested && !connection.Disconnected.IsCancellationRequested
                        && Cn115TitleSync.IsCurrentSelection(connection, account, id, selection)
                        && connection.QuestAdventure == null && !connection.QuestDungeonMenu
                        && (!connection.SceneEntrySent || connection.TutorialReturnSent);
                    RenameOutcome outcome;
                    if (request.Selector == 0) outcome = service.Rename(character,request.NewName);
                    else if (FindCard(character, request.Selector, body, Current) is { } payment)
                    {
                        outcome = service.RenameUsingCard(character,request.NewName,payment);
                        if (outcome.Ok && outcome.Character is { } saved && Current())
                        {
                            refresh = saved;
                            stillSelected = Current;
                        }
                    }
                    else outcome = new RenameOutcome(RenameStatus.UnsupportedState);
                    reply=outcome.Ok ? new byte[8] : BuildRefusal(outcome.Status);
                    if(outcome.Ok) reply[0]=1;
                }
                log.Write(ProtocolLogLevel.Info,"CHARACTER-RENAME",$"character={id} applied={reply[0]} selector={request.Selector}",connection.ConnectionId);
            }
            catch(Exception e) when(e is InvalidDataException or ArgumentException or SqliteException)
            { reply=BuildRefusal(RenameStatus.InvalidName); }
        }
        await Cn115AvatarFamilyWire.SendAsync(connection,RequestOpCode,reply,"CN115 character rename result",ct).ConfigureAwait(false);
        if (refresh != null && stillSelected != null && stillSelected() && Inventory is { } inventory)
            await inventory.SendBagsAsync(connection, refresh, ct, stillSelected, includeAncillary: false).ConfigureAwait(false);
    }
}
