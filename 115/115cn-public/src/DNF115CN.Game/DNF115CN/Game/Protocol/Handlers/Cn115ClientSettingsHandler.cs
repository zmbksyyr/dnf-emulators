using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ClientSettingsHandler(SqliteClientSettingsStore settings, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly byte[] _trailer = Convert.FromHexString(options.ClientSettingsTrailerHex);

	public Cn115Hotkeys? Hotkeys { get; set; }
    public Cn110ClientPreferences? Preferences { get; set; }

	public Cn115DungeonGuides? DungeonGuides { get; set; }

	public byte Category => 1;

	public ushort OpCode => 2377;

	public async Task RestoreAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
	{
		if (connection.Session.AccountId == account && connection.Session.SelectedCharacterId == character)
		{
			byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				await RestoreAccountAsync(connection, account, ct);
				await RestoreCharacterAsync(connection, account, character, ct);
			}
		}
	}

	public async Task RestoreCharacterAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
	{
		var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != account || stamp.Character != character || !connection.Session.Owns(stamp))
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
		{
			if (DungeonGuides != null)
			{
				await DungeonGuides.RestoreAsync(connection, ct);
			}
			if (connection.Session.Owns(stamp) && Preferences != null) await Preferences.RestoreCharacterAsync(connection, account, character, ct);
            if (connection.Session.Owns(stamp)) connection.ClientSettingsReadyCharacter = character;
		}
	}

	public async Task RestoreAccountAsync(GameConnectionState connection, long account, CancellationToken ct)
	{
		bool flag = connection.Session.AccountId != account || account <= 0;
		if (!flag)
		{
			SessionState state = connection.Session.State;
			bool flag2 = (uint)(state - 2) <= 2u;
			flag = !flag2;
		}
		if (flag)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		ClientSettingRecord[] rows = settings.Read(account);
		WarpFavoriteRecord[] favorites = settings.ReadWarpFavorites(account);
		byte[] array = checked(ClientSettingsCn115.RestoreAccount(rows.Select((ClientSettingRecord e) => new ClientSettingsCn115.Entry((ushort)e.Key, (ushort)e.Value)).ToArray(), favorites.Select((WarpFavoriteRecord f) => new ClientSettingsCn115.WarpFavorite((byte)f.Slot, f.Value)).ToArray()));
		using MemoryStream output = new MemoryStream();
		using (ZLibStream zLibStream = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
		{
			zLibStream.Write(array);
		}
		byte[] array2 = output.ToArray();
		byte[] array3 = new byte[(array2.Length + 7) & -8];
		array2.CopyTo(array3, 0);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2820, Cn115PacketCipher.Transform(cn115KeyMaterial, 2820, array3, encrypt: true), compressed: true), "CN115 account settings restore", ct);
		log.Write(ProtocolLogLevel.Info, "SETTINGS", $"Restored account settings options={rows.Length} favorites={favorites.Length}", connection.ConnectionId);
        if (Preferences != null) await Preferences.RestoreAccountAsync(connection, account, ct);
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (_trailer.Length != 5)
		{
			throw new InvalidOperationException("Invalid settings trailer");
		}
		SessionState state = connection.Session.State;
		bool flag = (uint)(state - 3) <= 1u;
		if (!flag || frame.Length < 21 || frame.Length > 3485 || (frame.Length - 13) % 8 != 0)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		ClientSettingsCn115.Request request;
		try
		{
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			if (array[2] == 7 && Preferences != null)
            {
                await Preferences.ChatShortcuts.SaveAsync(connection, frame, array, ct);
                return;
            }
            var sequence = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            if (Preferences?.QuickOptions != null && await Preferences.QuickOptions.TrySaveAsync(connection, array, ct, sequence)) return;
            if (Preferences?.TrySaveScoped(connection, array, sequence) == true) return;
            if (array[1] == 0 && CharacterOptionsCn115.Supports(array[2]))
			{
				DungeonGuides?.CharacterOptions?.Save(connection, array);
				return;
			}
			if (array[1] == 0 && array[2] == 5)
			{
				if (DungeonGuides != null)
				{
					await DungeonGuides.SaveAsync(connection, array, _trailer, ct);
				}
				return;
			}
			byte b = array[2];
			if ((uint)(b - 3) <= 1u)
			{
				if (Hotkeys != null)
				{
					await Hotkeys.SaveAsync(connection, frame, array, _trailer, ct);
				}
				return;
			}
			if (array[1] == 1 && array[2] == 11)
			{
				ClientSettingsCn115.WarpFavorite[] source = ClientSettingsCn115.ParseWarpFavorites(array);
				SqliteClientSettingsStore sqliteClientSettingsStore = settings;
				List<WarpFavoriteRecord> list = new List<WarpFavoriteRecord>();
				list.AddRange(source.Select((ClientSettingsCn115.WarpFavorite f) => new WarpFavoriteRecord(f.Slot, f.Value)));
				bool flag2 = sqliteClientSettingsStore.SaveWarpFavorites(valueOrDefault, new _003C_003Ez__ReadOnlyList<WarpFavoriteRecord>(list));
				log.Write(flag2 ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn, "SETTINGS", "Dungeon favorites " + (flag2 ? "saved" : "rejected") + " slots=" + string.Join(',', source.Select((ClientSettingsCn115.WarpFavorite f) => f.Slot)), connection.ConnectionId);
				return;
			}
			if (array[1] != 1 || array[2] != 1)
			{
				log.Write(ProtocolLogLevel.Info, "SETTINGS", $"C2377 scope={array[1]} group={array[2]} bytes={array.Length} unsupported group; recorded only", connection.ConnectionId);
				return;
			}
			request = ClientSettingsCn115.Parse(array);
			if (request.Entries.Any((ClientSettingsCn115.Entry e) => e.Key >= 298))
			{
				throw new InvalidDataException("Display settings key exceeds the native account map");
			}
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "SETTINGS", "C2S2377 not decoded: " + ex.Message, connection.ConnectionId);
			return;
		}
		byte[] array2;
		try
		{
			SqliteClientSettingsStore sqliteClientSettingsStore2 = settings;
			List<ClientSettingRecord> list2 = new List<ClientSettingRecord>();
			list2.AddRange(request.Entries.Select((ClientSettingsCn115.Entry e) => new ClientSettingRecord(e.Key, e.Value)));
			if (!sqliteClientSettingsStore2.Save(valueOrDefault, new _003C_003Ez__ReadOnlyList<ClientSettingRecord>(list2)))
			{
				log.Write(ProtocolLogLevel.Warn, "SETTINGS", "Settings save rejected; no acknowledgement", connection.ConnectionId);
				return;
			}
			array2 = ClientSettingsCn115.Saved(request, _trailer);
		}
		catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "SETTINGS", "Settings save failed: " + ex2.Message, connection.ConnectionId);
			return;
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array2, encrypt: true)), "CN115 saved client settings", ct).ConfigureAwait(continueOnCapturedContext: false);
		log.Write(ProtocolLogLevel.Info, "SETTINGS", $"Saved {request.Entries.Length} option(s): {string.Join(',', request.Entries.Select((ClientSettingsCn115.Entry e) => $"{e.Key}={e.Value}"))}", connection.ConnectionId);
	}
}
