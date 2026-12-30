using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public enum Cn115TitleAppearanceStatus
{
	Applied,
	InvalidIdentity,
	UnavailableCatalog,
	InvalidTitle,
	MissingBookItem
}

public sealed record Cn115TitleAppearanceOutcome(Cn115TitleAppearanceStatus Status, uint ItemId, string? Reason = null)
{
	public bool Applied => Status == Cn115TitleAppearanceStatus.Applied;
	public ushort? Error => Status switch
	{
		Cn115TitleAppearanceStatus.InvalidTitle => TitleAppearanceCn115.UnsupportedSelectedTitle,
		Cn115TitleAppearanceStatus.InvalidIdentity or Cn115TitleAppearanceStatus.MissingBookItem => TitleAppearanceCn115.MissingItemOrSlot,
		_ => null
	};
}

/// <summary>
/// The historical animation table stores the independent selected itemId. Only current,
/// valid canonical space100 instances authorize it; historical ownership never does.
/// </summary>
public sealed class Cn115TitleAppearanceStore(
	SqliteConnectionFactory factory,
	ITitleCatalogCn115 titleCatalog,
	bool neverExpire = false,
	TimeProvider? time = null,
	Func<Func<uint, int, int, bool>?>? canonicalSlotProvider = null,
	bool retireInvalidOnRead = true)
{
	private readonly object schemaGate = new();
	private bool schemaReady;
	private DateTimeOffset Now => (time ?? TimeProvider.System).GetUtcNow();

	public void EnsureSchema()
	{
		lock (schemaGate)
		{
			if (schemaReady) return;
			using SqliteConnection connection = factory.Open();
			using SqliteCommand command = connection.CreateCommand();
			command.CommandText = "CREATE TABLE IF NOT EXISTS cn115_character_title_animation(character_id INTEGER PRIMARY KEY,item_id INTEGER NOT NULL CHECK(item_id>0))";
			command.ExecuteNonQuery();
			schemaReady = true;
		}
	}

	public Cn115TitleAppearanceOutcome Select(long account, long character, uint itemId)
		=> Select(account, character, itemId, null);

	public Cn115TitleAppearanceOutcome Select(long account, long character, uint itemId, Action? ensureCurrentSelection = null)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		// The original selection may expire while SQLite waits for its write lock.
		ensureCurrentSelection?.Invoke();
		if (!OwnsCharacter(connection, transaction, account, character))
		{
			return new(Cn115TitleAppearanceStatus.InvalidIdentity, itemId, "identity");
		}
		// Clearing must work even while PVF is unavailable. A missing row already means zero.
		if (itemId == 0)
		{
			DeleteSelection(connection, transaction, character);
			ensureCurrentSelection?.Invoke();
			transaction.Commit();
			return new(Cn115TitleAppearanceStatus.Applied, 0);
		}
		Func<uint, int, int, bool>? canonicalSlot = canonicalSlotProvider?.Invoke();
		Cn115TitleAppearanceStatus titleStatus = TitleStatus(itemId, canonicalSlot);
		if (titleStatus != Cn115TitleAppearanceStatus.Applied)
		{
			return new(titleStatus, itemId, "selected item is not an available PVF title");
		}
		if (!HasValidBookInstance(connection, transaction, character, itemId, Now, canonicalSlot))
		{
			return new(Cn115TitleAppearanceStatus.MissingBookItem, itemId, "no current valid canonical title-book instance");
		}
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "INSERT INTO cn115_character_title_animation(character_id,item_id) VALUES($c,$i) ON CONFLICT(character_id) DO UPDATE SET item_id=excluded.item_id";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", (long)itemId);
		command.ExecuteNonQuery();
		ensureCurrentSelection?.Invoke();
		transaction.Commit();
		return new(Cn115TitleAppearanceStatus.Applied, itemId);
	}

	/// <summary>Login and world refresh read one committed selection and retire expired/withdrawn choices.</summary>
	public uint ReadSelected(long account, long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: !retireInvalidOnRead);
		if (!OwnsCharacter(connection, transaction, account, character)) return 0;
		uint selected = ReconcileCore(connection, transaction, character, retireInvalidOnRead);
		transaction.Commit();
		return selected;
	}

	/// <summary>Called inside the canonical move transaction, after relocation and before commit.</summary>
	public void ReconcileSelection(SqliteConnection connection, SqliteTransaction transaction, long character)
	{
		// Assembly ensures this table exists before the move handler is registered.
		ReconcileCore(connection, transaction, character);
	}

	private uint ReconcileCore(SqliteConnection connection, SqliteTransaction transaction, long character, bool retireInvalid = true)
	{
		uint selected;
		using (SqliteCommand read = connection.CreateCommand())
		{
			read.Transaction = transaction;
			read.CommandText = "SELECT item_id FROM cn115_character_title_animation WHERE character_id=$c";
			read.Parameters.AddWithValue("$c", character);
			object? value = read.ExecuteScalar();
			selected = value is null or DBNull ? 0 : checked(Convert.ToUInt32(value, CultureInfo.InvariantCulture));
		}
		if (selected == 0) return 0;
		Func<uint, int, int, bool>? canonicalSlot = canonicalSlotProvider?.Invoke();
		Cn115TitleAppearanceStatus titleStatus = TitleStatus(selected, canonicalSlot);
		// A temporarily missing catalog is not evidence that a persisted choice is invalid.
		if (titleStatus == Cn115TitleAppearanceStatus.UnavailableCatalog) return 0;
		if (titleStatus != Cn115TitleAppearanceStatus.Applied || !HasValidBookInstance(connection, transaction, character, selected, Now, canonicalSlot))
		{
			if (retireInvalid) DeleteSelection(connection, transaction, character);
			return 0;
		}
		return selected;
	}

	private Cn115TitleAppearanceStatus TitleStatus(uint itemId, Func<uint, int, int, bool>? canonicalSlot)
	{
		if (canonicalSlot is null || !titleCatalog.Available) return Cn115TitleAppearanceStatus.UnavailableCatalog;
		return itemId <= int.MaxValue && titleCatalog.Find((int)itemId) is not null
			? Cn115TitleAppearanceStatus.Applied : Cn115TitleAppearanceStatus.InvalidTitle;
	}

	private bool HasValidBookInstance(SqliteConnection connection, SqliteTransaction transaction, long character, uint itemId, DateTimeOffset now, Func<uint, int, int, bool>? canonicalSlot)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT slot,state FROM character_item WHERE character_id=$c AND space=100 AND item_id=$i";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", (long)itemId);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			int slot = reader.GetInt32(0);
			byte[] state = (byte[])reader.GetValue(1);
			if (slot is >= 0 and <= Cn115TitleMoveCandidateStore.MaxSlot && state.Length == 212
				&& BinaryPrimitives.ReadUInt16LittleEndian(state) == slot
				&& BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2)) == itemId
				&& canonicalSlot is { } validSlot && validSlot(itemId, slot / Cn115TitleMoveCandidateStore.CategoryStride, slot % Cn115TitleMoveCandidateStore.CategoryStride)
				&& !Cn115ItemExpiration.IsExpired(state, null, now, neverExpire)) return true;
		}
		return false;
	}

	private static bool OwnsCharacter(SqliteConnection connection, SqliteTransaction transaction, long account, long character)
	{
		if (account <= 0 || character <= 0) return false;
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$c", character);
		return command.ExecuteScalar() is not null;
	}

	private static void DeleteSelection(SqliteConnection connection, SqliteTransaction transaction, long character)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "DELETE FROM cn115_character_title_animation WHERE character_id=$c";
		command.Parameters.AddWithValue("$c", character);
		command.ExecuteNonQuery();
	}
}

/// <summary>The same projection is used by inventory-backed and inventory-free login paths.</summary>
public static class Cn115TitleAppearanceProjection
{
	public static byte[] Project(Cn115TitleAppearanceStore? store, long account, long character, ReadOnlySpan<byte> tail)
	{
		return store is null ? tail.ToArray() : TitleAppearanceCn115.Project(tail, store.ReadSelected(account, character));
	}
}

public sealed class Cn115TitleAppearanceHandler(
	Cn115TitleAppearanceStore store,
	IProtocolLog log,
	Cn115TitleBookOptions options) : IGameMessageHandler
{
	public byte Category => TitleAppearanceCn115.Category;
	public ushort OpCode => TitleAppearanceCn115.OpCode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Disconnected.IsCancellationRequested || connection.Session.State < SessionState.CharacterSelected
			|| connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character) return;
		if (connection.Cn115KeyMaterial is not { Length: 334 })
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-560", "request not applied: missing CN115 session key", connection.ConnectionId);
			return;
		}
		// Equal token text does not authorize a replacement authenticated session.
		string? sessionToken = connection.Session.Token;
		Cn115TitleOperationSelection operation = Cn115TitleOperationSelection.Capture(connection, account, character);
		using CancellationTokenSource selection = CancellationTokenSource.CreateLinkedTokenSource(ct, connection.Disconnected, operation.Selection.Cancellation);
		ct = selection.Token;
		bool IsCurrentSelection() => ReferenceEquals(sessionToken, connection.Session.Token) && operation.IsCurrent();
		void EnsureCurrentSelection()
		{
			operation.EnsureCurrent(ct);
			if (!ReferenceEquals(sessionToken, connection.Session.Token))
				throw new OperationCanceledException("Title appearance authenticated session was replaced", ct);
		}
		EnsureCurrentSelection();
		uint itemId;
		try
		{
			itemId = TitleAppearanceCn115.Parse(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span));
		}
		catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-560", $"request not applied: {ex.Message}", connection.ConnectionId);
			return;
		}
		if (!options.Apply)
		{
			log.Write(ProtocolLogLevel.Info, "TITLE-560", $"character={character} item={itemId} observed-only(apply=0)", connection.ConnectionId);
			return;
		}
		EnsureCurrentSelection();
		Cn115TitleAppearanceOutcome outcome;
		try
		{
			outcome = store.Select(account, character, itemId, EnsureCurrentSelection);
		}
		catch (Exception ex) when (ex is SqliteException or InvalidDataException or ArgumentException or OverflowException)
		{
			// No native failure number has been proved for a persistence/catalog exception.
			log.Write(ProtocolLogLevel.Warn, "TITLE-560", $"character={character} item={itemId} storage failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			return;
		}
		byte[]? reply = outcome.Applied ? TitleAppearanceCn115.Success(outcome.ItemId)
			: outcome.Error is ushort error ? TitleAppearanceCn115.Failure(error) : null;
		log.Write(ProtocolLogLevel.Info, "TITLE-560", $"character={character} item={itemId} status={outcome.Status} committed={(outcome.Applied ? 1 : 0)} reason={outcome.Reason ?? "-"}", connection.ConnectionId);
		if (reply is null) return;
		// S560 changes the client's independent appearance reference. Do not replace
		// its worn item or issue a stats refresh as a substitute for this callback.
		using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct, connection.Disconnected);
		budget.CancelAfter(TimeSpan.FromSeconds(2));
		try
		{
			EnsureCurrentSelection();
			byte[] packet = GamePacketCn115.Seal(Category, OpCode,
				Cn115PacketCipher.Transform(connection.Cn115KeyMaterial!, OpCode, reply, encrypt: true));
			if (connection.Sink is IGuardedPacketSink guarded)
			{
				if (!await guarded.SendGuardedAsync(packet, "CN115 title independent appearance C560", IsCurrentSelection, budget.Token).ConfigureAwait(false))
					throw new OperationCanceledException("Title appearance invalidated before serialized send", ct);
			}
			else
			{
				await operation.SendAsync(packet, "CN115 title independent appearance C560", budget.Token).ConfigureAwait(false);
			}
			EnsureCurrentSelection();
		}
		catch (OperationCanceledException) when (!IsCurrentSelection())
		{
			log.Write(ProtocolLogLevel.Info, "TITLE-560", $"character={character} committed={(outcome.Applied ? 1 : 0)} reply=stopped reason=stale-selection", connection.ConnectionId);
		}
		catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-560", $"character={character} committed={(outcome.Applied ? 1 : 0)} reply failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
		}
	}
}
