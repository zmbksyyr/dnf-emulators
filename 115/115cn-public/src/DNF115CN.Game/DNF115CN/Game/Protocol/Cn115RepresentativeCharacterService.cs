#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RepresentativeCharacterService
{
    public const ushort SetRepresentativeOpcode = 2387;
    public const ushort InitCommunityStateOpcode = 2415;
    public const int CharacterInfoRequestType = 6;

    private static readonly Encoding Cp936 = InitializeCp936();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false
    };

    private readonly Cn115RepresentativeCharacterStore _store;
    private readonly ICharacterStore _characters;
    private readonly Cn115Inventory _inventory;
    private readonly SqliteInventoryStore _inventoryStore;
    private readonly Cn110AvatarPresetStore? _avatarPresetStore;
    private readonly Cn110PreferenceStore? _preferences;
    private readonly Cn110ExpertJobs? _expertJobs;
    private readonly byte _defaultServerNo;
    private readonly IProtocolLog _log;
    private readonly Func<IEnumerable<GameConnectionState>>? _activeConnectionsProvider;
    private readonly Func<string?, long?>? _fallbackApiTokenResolver;

    public Cn115RepresentativeCharacterService(
        Cn115RepresentativeCharacterStore store,
        ICharacterStore characters,
        Cn115Inventory inventory,
        SqliteInventoryStore inventoryStore,
        Cn110AvatarPresetStore? avatarPresetStore,
        Cn110PreferenceStore? preferences,
        Cn110ExpertJobs? expertJobs,
        byte defaultServerNo,
        IProtocolLog log,
        Func<IEnumerable<GameConnectionState>>? activeConnectionsProvider = null,
        Func<string?, long?>? fallbackApiTokenResolver = null)
    {
        _store = store;
        _characters = characters;
        _inventory = inventory;
        _inventoryStore = inventoryStore;
        _avatarPresetStore = avatarPresetStore;
        _preferences = preferences;
        _expertJobs = expertJobs;
        _defaultServerNo = defaultServerNo == 0 ? (byte)1 : defaultServerNo;
        _log = log;
        _activeConnectionsProvider = activeConnectionsProvider;
        _fallbackApiTokenResolver = fallbackApiTokenResolver;
    }

    private static Encoding InitializeCp936()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936);
    }

    public sealed class SetHandler(Cn115RepresentativeCharacterService service) : IGameMessageHandler
    {
        public byte Category => 1;
        public ushort OpCode => SetRepresentativeOpcode;
        public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
            service.HandleSetAsync(connection, frame, ct);
    }

    public sealed class InitCommunityStateHandler(IProtocolLog log) : IGameMessageHandler
    {
        public byte Category => 1;
        public ushort OpCode => InitCommunityStateOpcode;

        public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
        {
            var owner = connection.Session.ReadIdentity();
            if (frame.Length != 13 || !connection.Session.Owns(owner) ||
                connection.Cn115KeyMaterial is not { Length: 334 }) return Task.CompletedTask;

            // Empty C2415 has a status-only S2415, not the N2415 White Cloud notification.
            // This initializes the community UI; only C2387 changes the user's representative.
            return Cn115TitleBookWire.SendAsync(connection, 1, OpCode, [1], "COMMUNITY-INIT", log, ct);
        }
    }

    // DNF(1).exe 0x146af2ef0 (RepresentCharacterSettingWindow::onEvent lambda):
    // Sends C2387 with 3 logical bytes: [0]=pad/unused, [1]=usePreset (0 or 1), [2]=presetIndex (0 or 1..N).
    // Reply S2387 (0x144f72a80) takes only standard CMD status (byte[0]=1 on success, else [0, errLo, errHi]).
    // On success, client pushes own RepresentAccountName to CommunityWindowVer3 queue (0x1442d5d00)
    // and fetches updated profile via HTTP POST req_type=6 (0x1442d1a80 -> 0x1442d5860 -> 0x1442d0cd0).
    public static byte ParseSetRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length < 3 || body.Length > 24)
        {
            throw new InvalidDataException($"Invalid C2387 length {body.Length}");
        }
        byte usePreset = body[1];
        byte preset = body[2];
        if (usePreset == 0)
        {
            return 0;
        }
        if (usePreset == 1 && preset is >= 1 and <= 10)
        {
            return preset;
        }
        throw new InvalidDataException($"Invalid C2387 preset flag={usePreset} preset={preset}");
    }

    public async Task HandleSetAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account is not long account || stamp.Character is not long characterId ||
            !connection.Session.Owns(stamp) || connection.Cn115KeyMaterial is not { Length: 334 } keys ||
            frame.Length is < 21 or > 37 || (frame.Length - 13) % 8 != 0)
        {
            return;
        }

        byte[] response;
        byte preset = 0;
        try
        {
            byte[] plain = Cn115PacketCipher.Transform(keys, SetRepresentativeOpcode, frame.Span.Slice(13), encrypt: false);
            preset = ParseSetRequest(plain);
            if (preset > 0 && _avatarPresetStore != null)
            {
                AvatarPresetSnapshot? snapshot = _avatarPresetStore.Read(account, characterId);
                if (snapshot != null && preset > snapshot.State.Capacity)
                {
                    throw new InvalidDataException($"Requested preset {preset} exceeds capacity {snapshot.State.Capacity}");
                }
            }
            bool saved = _store.Save(account, characterId, preset);
            response = saved ? [1] : [0, 1, 0];
            _log.Write(ProtocolLogLevel.Info, "REPRESENT-CHAR", $"C2387 account={account} char={characterId} preset={preset} saved={saved}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or SqliteException or OverflowException)
        {
            response = [0, 1, 0];
            _log.Write(ProtocolLogLevel.Warn, "REPRESENT-CHAR", $"C2387 rejected: {ex.Message}", connection.ConnectionId);
        }

        if (!connection.Session.Owns(stamp))
        {
            return;
        }
        if (response[0] == 1 && _characters.Find(account, characterId) is { } selfChar && selfChar.NameBytes.Length is > 0 and <= 16)
        {
            // Ensure AccountFriendManager->field_0x48 (RepresentAccountName) is populated right before S2387
            // triggers CommunityWindowVer3 (0x1442d5d00) to enqueue an HTTP req_type=6 profile refresh.
            await Cn115RaidRecruitment.Send(connection, 0, 1363, Cn115QuestAdventure.BuildSettlementName1363(selfChar), ct).ConfigureAwait(false);
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
        }
        await Cn110ClientPreferences.SendAsync(connection, stamp, 1, SetRepresentativeOpcode, response, compressed: false, ct).ConfigureAwait(false);
    }

    public static bool IsCharacterInfoRequest(string? rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return false;
        }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawBody);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            return doc.RootElement.TryGetProperty("req_type", out JsonElement reqType) &&
                   reqType.TryGetInt32(out int typeValue) &&
                   typeValue == CharacterInfoRequestType;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public string HandleHttpRequestJson(string rawBody)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(rawBody))
            {
                return EmptyResponse();
            }
            using JsonDocument doc = JsonDocument.Parse(rawBody);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return EmptyResponse();
            }
            string? apiToken = root.TryGetProperty("api", out JsonElement apiEl) && apiEl.ValueKind == JsonValueKind.String
                ? apiEl.GetString()
                : null;
            if (!root.TryGetProperty("member_name", out JsonElement namesEl) || namesEl.ValueKind != JsonValueKind.Array)
            {
                return EmptyResponse();
            }

            (long? callerAccountId, long? callerCharacterId, byte callerServerNo) = ResolveCaller(apiToken);
            CharacterRecord? callerCharacter = callerAccountId.HasValue && callerCharacterId.HasValue
                ? _characters.Find(callerAccountId.Value, callerCharacterId.Value)
                : null;

            List<object> entries = new();
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (JsonElement nameEl in namesEl.EnumerateArray())
            {
                if (nameEl.ValueKind != JsonValueKind.String)
                {
                    continue;
                }
                string? memberName = nameEl.GetString();
                if (string.IsNullOrWhiteSpace(memberName) || !seen.Add(memberName))
                {
                    continue;
                }

                object? entry = BuildEntry(memberName, callerAccountId, callerCharacter, callerServerNo);
                if (entry != null)
                {
                    entries.Add(entry);
                }
            }

            _log.Write(ProtocolLogLevel.Debug, "REPRESENT-CHAR", $"HTTP req_type=6 callerAcc={callerAccountId?.ToString() ?? "none"} requested={seen.Count} returned={entries.Count}");
            return JsonSerializer.Serialize(new
            {
                error = 0,
                character_info = entries
            }, JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn, "REPRESENT-CHAR", $"HTTP req_type=6 error: {ex.Message}");
            return EmptyResponse();
        }
    }

    private object? BuildEntry(string memberName, long? callerAccountId, CharacterRecord? callerCharacter, byte callerServerNo)
    {
        // Case 1: Caller querying their own RepresentAccountName (N1363 sends active character's name).
        if (callerAccountId.HasValue && callerCharacter != null &&
            string.Equals(callerCharacter.Name, memberName, StringComparison.OrdinalIgnoreCase))
        {
            return BuildAccountRepresentativeEntry(memberName, callerAccountId.Value, callerServerNo);
        }

        // Case 2: Lookup by character name in database.
        (long AccountId, long CharacterId)? match = _store.FindCharacterByName(memberName);
        if (!match.HasValue)
        {
            return null;
        }

        // Case 2a: Same-account AI companion alt shown in N1364 friend list -> show that alt's own appearance.
        if (callerAccountId.HasValue && match.Value.AccountId == callerAccountId.Value &&
            (!callerCharacter?.Id.Equals(match.Value.CharacterId) ?? true))
        {
            CharacterRecord? alt = _characters.Find(match.Value.AccountId, match.Value.CharacterId);
            if (alt != null)
            {
                return BuildCharacterJson(memberName, alt, preset: 0, serverGroup: callerServerNo, accountIdForMessage: match.Value.AccountId);
            }
        }

        // Case 2b: Another account (or caller without matched API token) -> use that account's designated representative character.
        byte serverNo = callerAccountId == match.Value.AccountId ? callerServerNo : _defaultServerNo;
        return BuildAccountRepresentativeEntry(memberName, match.Value.AccountId, serverNo);
    }

    private object BuildAccountRepresentativeEntry(string memberName, long accountId, byte serverNo)
    {
        RepresentativeCharacterRecord? rep = _store.Read(accountId);
        CharacterRecord? repChar = rep != null ? _characters.Find(accountId, rep.CharacterId) : null;
        if (rep != null && repChar != null)
        {
            return BuildCharacterJson(memberName, repChar, rep.Preset, serverGroup: serverNo, accountIdForMessage: accountId);
        }

        // Representative character not designated yet: return server_group=0 so client keeps the "+" button
        // while still delivering the account's community state_message (C2388).
        return new
        {
            member_name = memberName,
            server_group = 0,
            charac_name = string.Empty,
            job = 0,
            growth_type = 0,
            level = 0,
            fame_value = 0,
            reputation = 0,
            expert_job = 0,
            expert_job_exp = 0,
            state_message = ReadStateMessage(accountId),
            weapon_index = 0,
            weapon_skin_index = 0,
            grow_avatar_visible_option = 0,
            avatar_index = new int[12],
            avatar_color1 = new int[12],
            avatar_color2 = new int[12]
        };
    }

    private object BuildCharacterJson(string memberName, CharacterRecord character, byte preset, byte serverGroup, long accountIdForMessage)
    {
        int[] avatarIndex = new int[12];
        int[] avatarColor1 = new int[12];
        int[] avatarColor2 = new int[12];
        int weaponIndex = 0;
        int weaponSkinIndex = 0;

        try
        {
            IReadOnlyList<InventoryItemRecord> items = _inventory.Items(character);
            Dictionary<long, InventoryItemRecord> byInstance = items.ToDictionary(i => i.Instance);
            IReadOnlyDictionary<long, long> links = _inventoryStore.AppearanceLinks(character.AccountId, character.Id);

            InventoryItemRecord? weapon = items.FirstOrDefault(i => i.Address.Space == Cn115EquipmentSlots.EquippedSpace && i.Address.Slot == 12);
            if (weapon != null)
            {
                weaponIndex = checked((int)weapon.Item);
                if (links.TryGetValue(weapon.Instance, out long weaponLookId) && byInstance.TryGetValue(weaponLookId, out InventoryItemRecord? weaponLook))
                {
                    weaponSkinIndex = checked((int)weaponLook.Item);
                }
            }

            bool loadedFromPreset = false;
            if (preset > 0 && _avatarPresetStore != null)
            {
                AvatarPresetSnapshot? snapshot = _avatarPresetStore.Read(character.AccountId, character.Id);
                AvatarPresetPage? page = snapshot?.Pages.FirstOrDefault(p => p.Index == preset - 1);
                if (page != null && page.Bindings.Length > 0)
                {
                    foreach (AvatarPresetBinding binding in page.Bindings)
                    {
                        if (binding.Position >= 12)
                        {
                            continue;
                        }
                        InventoryItemRecord? displayed = null;
                        if (binding.AppearanceInstance is long lookInst && byInstance.TryGetValue(lookInst, out InventoryItemRecord? lookItem))
                        {
                            displayed = lookItem;
                        }
                        else if (byInstance.TryGetValue(binding.MainInstance, out InventoryItemRecord? mainItem))
                        {
                            displayed = mainItem;
                        }
                        if (displayed != null)
                        {
                            WriteAvatarSlot(binding.Position, displayed, avatarIndex, avatarColor1, avatarColor2);
                        }
                    }
                    loadedFromPreset = true;
                }
            }

            if (!loadedFromPreset)
            {
                foreach (InventoryItemRecord item in items)
                {
                    if (item.Address.Space != Cn115EquipmentSlots.EquippedSpace || item.Address.Slot is < 0 or >= 12)
                    {
                        continue;
                    }
                    InventoryItemRecord displayed = item;
                    if (links.TryGetValue(item.Instance, out long lookId) &&
                        byInstance.TryGetValue(lookId, out InventoryItemRecord? lookItem) &&
                        _inventory.Shape(lookItem.Item) == TownEquipmentCn115.Shape.Avatar)
                    {
                        displayed = lookItem;
                    }
                    WriteAvatarSlot(item.Address.Slot, displayed, avatarIndex, avatarColor1, avatarColor2);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn, "REPRESENT-CHAR", $"Visual snapshot fallback char={character.Id}: {ex.Message}");
        }

        int fame = 0;
        try
        {
            fame = checked((int)Math.Min(_inventory.Fame(character), int.MaxValue));
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn, "REPRESENT-CHAR", $"Fame fallback char={character.Id}: {ex.Message}");
        }
        Cn110ExpertJobState? expert = _expertJobs?.Read(character);
        int packedGrowth = AwakeningCn115.PackGrowth(character.Growth, character.Awakening);

        return new
        {
            member_name = memberName,
            server_group = (int)(serverGroup == 0 ? _defaultServerNo : serverGroup),
            charac_name = character.Name,
            job = (int)character.Job,
            growth_type = packedGrowth,
            level = (int)character.Level,
            fame_value = fame,
            reputation = 0,
            expert_job = (int)(expert?.Job ?? 0),
            expert_job_exp = checked((int)Math.Min(expert?.Experience ?? 0u, int.MaxValue)),
            state_message = ReadStateMessage(accountIdForMessage),
            weapon_index = weaponIndex,
            weapon_skin_index = weaponSkinIndex,
            grow_avatar_visible_option = 0,
            avatar_index = avatarIndex,
            avatar_color1 = avatarColor1,
            avatar_color2 = avatarColor2
        };
    }

    private static void WriteAvatarSlot(int slot, InventoryItemRecord item, int[] avatarIndex, int[] avatarColor1, int[] avatarColor2)
    {
        avatarIndex[slot] = checked((int)item.Item);
        if (item.Auxiliary.Length >= 4)
        {
            avatarColor1[slot] = BinaryPrimitives.ReadUInt16LittleEndian(item.Auxiliary.AsSpan(0, 2));
            avatarColor2[slot] = BinaryPrimitives.ReadUInt16LittleEndian(item.Auxiliary.AsSpan(2, 2));
        }
        else if (item.Auxiliary.Length >= 2)
        {
            avatarColor1[slot] = BinaryPrimitives.ReadUInt16LittleEndian(item.Auxiliary.AsSpan(0, 2));
        }
    }

    private string ReadStateMessage(long accountId)
    {
        if (_preferences == null || accountId <= 0)
        {
            return string.Empty;
        }
        byte[]? raw = _preferences.Read(accountId, "message", 0);
        if (raw == null || raw.Length == 0)
        {
            return string.Empty;
        }
        int end = Array.IndexOf(raw, (byte)0);
        ReadOnlySpan<byte> span = end >= 0 ? raw.AsSpan(0, end) : raw.AsSpan();
        return span.Length == 0 ? string.Empty : Cp936.GetString(span);
    }

    // DNF(1).exe 0x1442d5860 computes SHA256($"{serverNo:x2}{relaySessionKey:x16}{actorKey:x4}")
    // where actorKey is (ushort)selectedCharacterId (0x14409c420(LocalPlayer)).
    private (long? AccountId, long? CharacterId, byte ServerNo) ResolveCaller(string? apiToken)
    {
        if (!string.IsNullOrWhiteSpace(apiToken) && _activeConnectionsProvider != null)
        {
            string needle = apiToken.Trim();
            foreach (GameConnectionState conn in _activeConnectionsProvider())
            {
                var id = conn.Session.ReadIdentity();
                if (id.Account is not long accId || conn.RelaySessionKey == 0)
                {
                    continue;
                }
                byte srv = conn.Cn115ServerNo;
                ulong key = conn.RelaySessionKey;
                ushort actorKey = id.Character is > 0 and <= ushort.MaxValue ? (ushort)id.Character.Value : (ushort)0;
                if (MatchesToken(needle, srv, key, actorKey) ||
                    MatchesToken(needle, srv, key, conn.Cn115ChannelNo) ||
                    MatchesToken(needle, srv, key, ushort.MaxValue) ||
                    MatchesToken(needle, srv, key, 0) ||
                    (srv != 1 && (MatchesToken(needle, 1, key, actorKey) || MatchesToken(needle, 1, key, conn.Cn115ChannelNo))) ||
                    (srv != 0 && (MatchesToken(needle, 0, key, actorKey) || MatchesToken(needle, 0, key, conn.Cn115ChannelNo))))
                {
                    return (accId, id.Character, srv == 0 ? _defaultServerNo : srv);
                }
            }
        }
        long? fallbackAcc = _fallbackApiTokenResolver?.Invoke(apiToken);
        return (fallbackAcc, null, _defaultServerNo);
    }

    private static bool MatchesToken(string needle, byte serverNo, ulong key, ushort word) =>
        key != 0 && string.Equals(needle, Cn110BufferRentalService.ComputeApiToken(serverNo, key, word), StringComparison.OrdinalIgnoreCase);

    private static string EmptyResponse() =>
        JsonSerializer.Serialize(new { error = 0, character_info = Array.Empty<object>() }, JsonOptions);
}
