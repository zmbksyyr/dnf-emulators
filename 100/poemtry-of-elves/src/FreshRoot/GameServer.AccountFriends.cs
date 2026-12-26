using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Npgsql;

namespace FreshRoot;

public sealed record AccountFriendGroup(byte Icon, string Name);
public sealed record AccountFriendEntry(string AccountId, string AdventureName, byte GroupIndex, string Memo, long LastSeenUnix);
public sealed record AccountFriendRequestEntry(string AccountId, string AdventureName, string Message, byte GroupIndex, string Memo, long ExpireAtUnix);

public sealed record AccountFriendBook
{
    public AccountFriendGroup[] Groups { get; init; } = DefaultGroups();
    public AccountFriendEntry[] Friends { get; init; } = [];
    public AccountFriendRequestEntry[] Incoming { get; init; } = [];
    public AccountFriendRequestEntry[] Outgoing { get; init; } = [];

    public static AccountFriendGroup[] DefaultGroups() =>
        [new(0, "我的好友"), new(1, "组队好友"), new(2, "公会好友"), new(3, "其他")];

    public static AccountFriendBook Normalize(AccountFriendBook? book)
    {
        var defaults = DefaultGroups();
        var groups = new AccountFriendGroup[4];
        for (int i = 0; i < 4; i++)
            groups[i] = book?.Groups != null && book.Groups.Length > 0 && i < book.Groups.Length && book.Groups[i] != null
                ? book.Groups[i] with { Name = book.Groups[i].Name ?? "" }
                : defaults[i];
        return new AccountFriendBook
        {
            Groups = groups,
            Friends = book?.Friends ?? [],
            Incoming = book?.Incoming ?? [],
            Outgoing = book?.Outgoing ?? []
        };
    }
}

public sealed record FriendListRow(byte Server, ushort OnlineUid, string Name, byte Level, uint Job, byte GrowType, byte Status);
public sealed record AccountFriendInfoRow(ushort AreaId, byte ServerId, string CharName, byte Level, byte Job,
    byte GrowType, ushort ChannelNo, string AdventureName, string Memo, uint OfflineSeconds,
    bool IsOfflineMode, byte GroupIndex, byte StatusFlags, uint ExtraFlag);
public sealed record AccountFriendRequestRow(byte RequestType, string AdventureName, string Message, uint ExpireUnix);
public sealed record AccountFriendAddRequest(string AdventureName, string Message, byte GroupIndex, string Memo);
public sealed record AccountFriendAcceptRequest(string AdventureName, byte GroupIndex, string Memo);

public static class FriendPackets
{
    public const ushort FriendListNoticeOpcode = 273;
    public const ushort AccountFriendInfoNoticeOpcode = 1364;
    public const ushort AccountFriendRequestNoticeOpcode = 1365;
    public const ushort AccountFriendDeleteNoticeOpcode = 1366;
    public const ushort AccountFriendGroupNoticeOpcode = 1690;

    public const int MaxNameBytes = 29;
    public const int MaxAdventureBytes = 16;
    public const int MaxMemoBytes = 40;
    public const int MaxGroupNameBytes = 10;

    private static readonly Encoding Text = CreateEncoding();

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
    }

    public static byte[] Block(string? value, int maxBytes)
    {
        var bytes = Encode(value, maxBytes);
        var w = new List<byte>(4 + bytes.Length);
        Wire.PutU32(w, (uint)bytes.Length);
        w.AddRange(bytes);
        return w.ToArray();
    }

    private static byte[] Encode(string? value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value)) return [];
        var clean = value.Replace("\0", "");
        if (clean.Length == 0) return [];
        var full = Text.GetBytes(clean);
        if (full.Length <= maxBytes) return full;
        int lo = 0, hi = clean.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Text.GetByteCount(clean.AsSpan(0, mid)) <= maxBytes) lo = mid; else hi = mid - 1;
        }
        return lo == 0 ? [] : Text.GetBytes(clean[..lo]);
    }

    private static void PutBlock(List<byte> w, string? value, int maxBytes) => w.AddRange(Block(value, maxBytes));

    public static byte[] FriendList(bool full, IReadOnlyList<FriendListRow> rows)
    {
        var w = new List<byte>(16 + rows.Count * 48);
        Wire.PutU32(w, full ? 0u : 1u);
        Wire.PutU32(w, (uint)rows.Count);
        foreach (var r in rows)
        {
            w.Add(r.Server);
            Wire.PutU16(w, r.OnlineUid);
            PutBlock(w, r.Name, MaxNameBytes);
            w.Add(r.Level);
            Wire.PutU32(w, r.Job);
            w.Add(r.GrowType);
            w.Add(0);
            Wire.PutU32(w, 0);
            w.Add(0);
            w.Add(r.Status);
            Wire.PutU32(w, 0);
        }
        return w.ToArray();
    }

    public static byte[] FriendRemoved(byte server, string name)
    {
        var w = new List<byte>();
        Wire.PutU32(w, 2);
        Wire.PutU32(w, 1);
        w.Add(server);
        PutBlock(w, name, MaxNameBytes);
        return w.ToArray();
    }

    public static byte[] AccountFriendGroups(IReadOnlyList<AccountFriendGroup>? groups)
    {
        var w = new List<byte>(64);
        for (int i = 0; i < 4; i++)
        {
            byte icon = groups != null && i < groups.Count ? groups[i].Icon : (byte)i;
            string name = groups != null && i < groups.Count ? groups[i].Name : "";
            w.Add(icon);
            PutBlock(w, name, MaxGroupNameBytes);
        }
        return w.ToArray();
    }

    public static byte[] AccountFriendInfo(IReadOnlyList<AccountFriendInfoRow> rows)
    {
        int count = Math.Min(rows.Count, byte.MaxValue);
        var w = new List<byte>(1 + count * 64);
        w.Add((byte)count);
        for (int i = 0; i < count; i++)
        {
            var r = rows[i];
            Wire.PutU16(w, r.AreaId);
            w.Add(r.ServerId);
            PutBlock(w, r.CharName, MaxNameBytes);
            w.Add(r.Level);
            w.Add(r.Job);
            w.Add(r.GrowType);
            Wire.PutU16(w, r.ChannelNo);
            PutBlock(w, r.AdventureName, MaxAdventureBytes);
            PutBlock(w, r.Memo, MaxMemoBytes);
            Wire.PutU32(w, r.OfflineSeconds);
            w.Add(r.IsOfflineMode ? (byte)1 : (byte)0);
            w.Add(r.GroupIndex);
            w.Add(r.StatusFlags);
            Wire.PutU32(w, r.ExtraFlag);
        }
        return w.ToArray();
    }

    public static byte[] AccountFriendRequests(IReadOnlyList<AccountFriendRequestRow> rows)
    {
        int count = Math.Min(rows.Count, byte.MaxValue);
        var w = new List<byte>(1 + count * 48);
        w.Add((byte)count);
        for (int i = 0; i < count; i++)
        {
            var r = rows[i];
            w.Add(r.RequestType);
            PutBlock(w, r.AdventureName, MaxAdventureBytes);
            PutBlock(w, r.Message, MaxMemoBytes);
            Wire.PutU32(w, r.ExpireUnix);
        }
        return w.ToArray();
    }

    public static byte[] AccountFriendDeleted(string adventureName)
        => Block(adventureName, MaxAdventureBytes);

    public static byte[] AcceptedAdd(string adventureName, byte groupIndex, string memo)
    {
        var w = new List<byte> { 1 };
        PutBlock(w, adventureName, MaxAdventureBytes);
        w.Add(groupIndex);
        PutBlock(w, memo, MaxMemoBytes);
        return w.ToArray();
    }

    public static byte[] AcceptedDelete(string adventureName)
    {
        var w = new List<byte> { 1 };
        PutBlock(w, adventureName, MaxAdventureBytes);
        return w.ToArray();
    }

    public static byte[] AcceptedRefuseCancel(byte actionType, string adventureName)
    {
        var w = new List<byte> { 1, actionType };
        PutBlock(w, adventureName, MaxAdventureBytes);
        return w.ToArray();
    }

    public static byte[] AcceptedUpdateInfo(string adventureName, string memo, byte groupIndex)
    {
        var w = new List<byte> { 1 };
        PutBlock(w, adventureName, MaxAdventureBytes);
        PutBlock(w, memo, MaxMemoBytes);
        w.Add(groupIndex);
        return w.ToArray();
    }

    public static byte[] FriendAddReply(bool accepted, ushort error = 0)
        => accepted ? [1] : [0, (byte)(error & 0xFF), (byte)(error >> 8)];

    public static byte[] FriendRemoveReply(string? removed)
    {
        if (removed == null) return [0, 75, 0];
        var w = new List<byte> { 1 };
        Wire.PutU32(w, 1);
        PutBlock(w, removed, MaxAdventureBytes);
        return w.ToArray();
    }

    public static uint ReadU32(byte[] body, int offset)
        => offset + 4 <= body.Length ? BitConverter.ToUInt32(body, offset) : throw new InvalidDataException("friend packet truncated");

    public static string DecodeText(byte[] bytes)
    {
        string s = Text.GetString(bytes);
        int nul = s.IndexOf('\0');
        return nul >= 0 ? s[..nul] : s;
    }

    public static bool TryReadBlock(byte[] body, ref int pos, int maxBytes, out string value)
    {
        value = "";
        if (pos + 4 > body.Length) return false;
        uint len = BitConverter.ToUInt32(body, pos);
        if (len > (uint)maxBytes || pos + 4 + (int)len > body.Length) return false;
        value = DecodeText(body.AsSpan(pos + 4, (int)len).ToArray());
        pos += 4 + (int)len;
        return !value.Contains('\0');
    }

    public static AccountFriendAddRequest? ReadAddRequest(byte[] body)
    {
        int pos = 0;
        if (!TryReadBlock(body, ref pos, MaxAdventureBytes + 8, out string name)) return null;
        if (!TryReadBlock(body, ref pos, MaxMemoBytes + 8, out string message)) return null;
        if (pos + 1 > body.Length) return null;
        byte group = body[pos++];
        if (!TryReadBlock(body, ref pos, MaxMemoBytes + 8, out string memo)) return null;
        if (pos != body.Length || string.IsNullOrWhiteSpace(name)) return null;
        return new AccountFriendAddRequest(name.Trim(), message, group, memo);
    }

    public static AccountFriendAcceptRequest? ReadAcceptRequest(byte[] body)
    {
        int pos = 0;
        if (!TryReadBlock(body, ref pos, MaxAdventureBytes + 8, out string name)) return null;
        if (pos + 1 > body.Length) return null;
        byte group = body[pos++];
        if (!TryReadBlock(body, ref pos, MaxMemoBytes + 8, out string memo)) return null;
        if (pos != body.Length || string.IsNullOrWhiteSpace(name)) return null;
        return new AccountFriendAcceptRequest(name.Trim(), group, memo);
    }

    public static string? ReadDeleteRequest(byte[] body)
    {
        int pos = 0;
        if (!TryReadBlock(body, ref pos, MaxAdventureBytes + 8, out string name) || pos != body.Length || string.IsNullOrWhiteSpace(name)) return null;
        return name.Trim();
    }

    public static (byte Action, string Name)? ReadRefuseCancelRequest(byte[] body)
    {
        if (body.Length < 5) return null;
        byte action = body[0];
        int pos = 1;
        if (!TryReadBlock(body, ref pos, MaxAdventureBytes + 8, out string name) || pos != body.Length || string.IsNullOrWhiteSpace(name)) return null;
        return (action, name.Trim());
    }

    public static (string Name, string Memo, byte Group)? ReadUpdateInfoRequest(byte[] body)
    {
        int pos = 0;
        if (!TryReadBlock(body, ref pos, MaxAdventureBytes + 8, out string name)) return null;
        if (!TryReadBlock(body, ref pos, MaxMemoBytes + 8, out string memo)) return null;
        if (pos + 1 != body.Length || string.IsNullOrWhiteSpace(name)) return null;
        return (name.Trim(), memo, body[pos]);
    }

    public static AccountFriendGroup[]? ReadUpdateGroupsRequest(byte[] body)
    {
        if (body.Length != 61) return null;
        var groups = new AccountFriendGroup[4];
        for (int i = 0; i < 4; i++)
        {
            byte icon = body[13 + i];
            int start = 17 + i * 11;
            int len = 0;
            while (len < 11 && body[start + len] != 0) len++;
            string name = len == 0 ? "" : DecodeText(body.AsSpan(start, len).ToArray());
            groups[i] = new AccountFriendGroup(icon, name);
        }
        return groups;
    }
}

public sealed partial class CharStore
{
    public AccountFriendBook AccountFriends(CharRow row)
    {
        using var doc = JsonDocument.Parse(row.StateJson);
        if (!doc.RootElement.TryGetProperty("menu_account_friends", out var data))
            return AccountFriendBook.Normalize(null);
        return AccountFriendBook.Normalize(data.Deserialize<AccountFriendBook>());
    }

    public CharRow? EditAccountFriends(CharRow row, Func<AccountFriendBook, AccountFriendBook?> edit)
    {
        var next = edit(AccountFriendBook.Normalize(AccountFriends(row)));
        if (next == null) return null;
        return MutateState(row.AccountId, row.Id, state =>
        {
            var node = JsonNode.Parse(state)!.AsObject();
            node["menu_account_friends"] = JsonSerializer.SerializeToNode(next);
            return node.ToJsonString();
        });
    }

    public string? FindAccountByAdventureName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var wanted = name.Trim();
        using var db = new NpgsqlConnection(_cfg.ConnectionString);
        db.Open();
        using var cmd = new NpgsqlCommand("SELECT account_id, body FROM settings WHERE kind=1", db);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(1)) continue;
            var body = (byte[])reader[1];
            if (string.Equals(FriendPackets.DecodeText(body), wanted, StringComparison.OrdinalIgnoreCase))
                return reader.GetString(0);
        }
        return null;
    }
}

public sealed partial class GameServer
{
    private bool IsFriendCharacterOnline(int characterId)
        => _online.TryGetValue(characterId, out var peer) && CurrentPlayer(peer) && peer.Selected?.Id == characterId;

    private CharRow? AccountFriendPrimaryRow(string accountId, int preferredId = 0)
    {
        if (preferredId > 0 && _online.TryGetValue(preferredId, out var online) && online.Selected?.AccountId == accountId)
            return online.Selected;
        foreach (var peer in _online.Values)
            if (peer.Selected?.AccountId == accountId && CurrentPlayer(peer))
                return peer.Selected;
        return _store.ListCharacters(accountId).FirstOrDefault();
    }

    private CharRow? ResolveFriendAccountRow(string name, out string accountId)
    {
        accountId = "";
        if (string.IsNullOrWhiteSpace(name)) return null;
        string? account = _store.FindAccountByAdventureName(name.Trim());
        CharRow? row = null;
        if (account != null)
            row = AccountFriendPrimaryRow(account);
        if (row == null)
        {
            row = _store.ListAllCharacters().FirstOrDefault(x => string.Equals(x.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (row != null) account = row.AccountId;
        }
        if (row == null || string.IsNullOrEmpty(account)) return null;
        accountId = account;
        return row;
    }

    private string AdventureNameFor(string accountId, CharRow fallback)
        => _store.GetAdventureGroup(accountId) is { Length: > 0 } value ? value : fallback.Name;

    private void CollectFriendList(CharRow row, bool full, List<FriendListRow> rows, List<CharRow> targets)
        => CollectSocialRows(row, full, rows, targets);

    private void CollectSocialRows(CharRow row, bool full, List<FriendListRow> rows, List<CharRow> targets)
    {
        var all = _store.ListAllCharacters();
        foreach (var contact in _store.Contacts(row).Friends)
        {
            var target = all.FirstOrDefault(x => x.Id == contact.Id);
            bool online = target != null && IsFriendCharacterOnline(target.Id);
            var info = target ?? new CharRow(contact.Id, "", 0, contact.Name, 0, 0, "{}");
            rows.Add(new FriendListRow(1, online ? (ushort)info.Id : (ushort)0, info.Name,
                (byte)Math.Clamp(info.Level, 0, 255), (uint)Math.Max(0, info.Job),
                CharStore.GetGrowType(info), (byte)(online ? 1 : 0)));
            if (target != null) targets.Add(target);
        }
    }

    private List<AccountFriendInfoRow> BuildAccountFriendRows(AccountFriendBook book, CharRow owner)
    {
        var all = _store.ListAllCharacters();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var rows = new List<AccountFriendInfoRow>();
        foreach (var friend in book.Friends)
        {
            var onlineSession = OnlineAccountSession(friend.AccountId);
            var target = onlineSession?.Selected;
            target ??= all.FirstOrDefault(x => x.AccountId == friend.AccountId || string.Equals(x.Name, friend.AdventureName, StringComparison.OrdinalIgnoreCase));
            target ??= _store.ListCharacters(friend.AccountId).FirstOrDefault();
            bool online = target != null && IsFriendCharacterOnline(target.Id);
            if (online && target != null)
            {
                rows.Add(new AccountFriendInfoRow(0, 1, target.Name,
                    (byte)Math.Clamp(target.Level, 0, 255), (byte)Math.Clamp(target.Job, 0, 255),
                    CharStore.GetGrowType(target), 1, friend.AdventureName,
                    friend.Memo ?? "", 0u, false, friend.GroupIndex, 0, 0));
            }
            else
            {
                long seen = friend.LastSeenUnix > 0 ? friend.LastSeenUnix : 0;
                uint offline = seen > 0 && now > seen
                    ? (uint)Math.Min(now - seen, uint.MaxValue)
                    : 60u;
                rows.Add(new AccountFriendInfoRow(0, 1, "", 0, 0, 0, 0, friend.AdventureName,
                    friend.Memo ?? "", offline, false, friend.GroupIndex, 0, 0));
            }
        }
        return rows;
    }

    private static List<AccountFriendRequestRow> BuildAccountFriendRequestRows(AccountFriendBook book)
    {
        var rows = new List<AccountFriendRequestRow>();
        foreach (var r in book.Incoming)
            rows.Add(new AccountFriendRequestRow(0, r.AdventureName, r.Message, (uint)Math.Max(0, r.ExpireAtUnix)));
        foreach (var r in book.Outgoing)
            rows.Add(new AccountFriendRequestRow(1, r.AdventureName, r.Message, (uint)Math.Max(0, r.ExpireAtUnix)));
        return rows;
    }

    private async Task SendAccountFriendSnapshotAsync(Stream stream, GameSession s, bool sendCharacterList)
    {
        if (s.Selected == null) return;
        if (sendCharacterList)
        {
            var rows = new List<FriendListRow>();
            var targets = new List<CharRow>();
            CollectFriendList(s.Selected, true, rows, targets);
            await SendAsync(stream, s, 0, FriendPackets.FriendListNoticeOpcode, FriendPackets.FriendList(true, rows), "friend-list273");
        }
        var book = AccountFriendBook.Normalize(_store.AccountFriends(s.Selected));
        await SendAsync(stream, s, 0, FriendPackets.AccountFriendGroupNoticeOpcode, FriendPackets.AccountFriendGroups(book.Groups), "account-friend-groups1690");
        await SendAsync(stream, s, 0, FriendPackets.AccountFriendInfoNoticeOpcode, FriendPackets.AccountFriendInfo(BuildAccountFriendRows(book, s.Selected)), "account-friend-info1364");
        await SendAsync(stream, s, 0, FriendPackets.AccountFriendRequestNoticeOpcode, FriendPackets.AccountFriendRequests(BuildAccountFriendRequestRows(book)), "account-friend-requests1365");
    }

    private GameSession? OnlineAccountSession(string accountId, int preferredCharId = 0)
    {
        if (preferredCharId > 0 && _online.TryGetValue(preferredCharId, out var exact) && exact.Selected?.AccountId == accountId)
            return exact;
        return _online.Values.FirstOrDefault(x => x.Selected?.AccountId == accountId && CurrentPlayer(x));
    }

    // 冒险团好友写入其它角色后，同步其在线会话中的 Selected/Roster，避免后续快照仍按旧 StateJson 构造。
    private void SyncAccountFriendOnlineRow(CharRow saved)
    {
        if (saved.Id <= 0) return;
        foreach (var peer in _online.Values.ToArray())
        {
            if (peer.Selected?.Id != saved.Id || ReferenceEquals(peer.Selected, saved)) continue;
            ApplyTicketRow(peer, saved);
        }
    }

    private async Task SendAccountFriendRequestsAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null) return;
        var book = AccountFriendBook.Normalize(_store.AccountFriends(s.Selected));
        await SendAsync(stream, s, 0, FriendPackets.AccountFriendRequestNoticeOpcode, FriendPackets.AccountFriendRequests(BuildAccountFriendRequestRows(book)), "account-friend-requests1365");
    }

    private async Task SendAccountFriendListsAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null) return;
        var book = AccountFriendBook.Normalize(_store.AccountFriends(s.Selected));
        await SendAsync(stream, s, 0, FriendPackets.AccountFriendInfoNoticeOpcode, FriendPackets.AccountFriendInfo(BuildAccountFriendRows(book, s.Selected)), "account-friend-info1364");
        await SendAsync(stream, s, 0, FriendPackets.AccountFriendRequestNoticeOpcode, FriendPackets.AccountFriendRequests(BuildAccountFriendRequestRows(book)), "account-friend-requests1365");
    }

    private async Task PushAccountFriendRequestsToAccountAsync(string accountId, int preferredCharId = 0)
    {
        var session = OnlineAccountSession(accountId, preferredCharId);
        if (session?.Stream != null)
            await SendAccountFriendRequestsAsync(session.Stream, session);
    }

    private async Task PushAccountFriendListsToAccountAsync(string accountId, int preferredCharId = 0)
    {
        var session = OnlineAccountSession(accountId, preferredCharId);
        if (session?.Stream != null)
            await SendAccountFriendListsAsync(session.Stream, session);
    }

    private async Task HandleFriendRefreshAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s)) return;
        if (body.Length != 0)
            _log.Write($"friend-refresh body={body.Length} char={s.Selected?.Id}");
        await SendAccountFriendSnapshotAsync(stream, s, true);
        _log.Write($"friend-refresh char={s.Selected?.Id} ok");
    }

    private async Task HandleAccountFriendAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Selected == null)
        {
            await SendAsync(stream, s, 1, op, Packets.Fail(3), "account-friend-reject");
            return;
        }
        var row = s.Selected;
        try
        {
            switch (op)
            {
                case 1431:
                    await AccountFriendAddAsync(stream, s, row, body);
                    break;
                case 1432:
                    await AccountFriendAcceptAsync(stream, s, row, body);
                    break;
                case 1433:
                    await AccountFriendDeleteAsync(stream, s, row, body);
                    break;
                case 1434:
                    await AccountFriendRefuseCancelAsync(stream, s, row, body);
                    break;
                case 1435:
                    await AccountFriendUpdateInfoAsync(stream, s, row, body);
                    break;
                case 1675:
                    await AccountFriendUpdateGroupsAsync(stream, s, row, body);
                    break;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or IOException or NpgsqlException)
        {
            _log.Write($"account-friend-error op={op} char={row.Id} {e.GetType().Name}: {e.Message}");
            await SendAsync(stream, s, 1, op, Packets.Fail(20), "account-friend-error");
        }
    }

    private async Task AccountFriendAddAsync(Stream stream, GameSession s, CharRow row, byte[] body)
    {
        var req = FriendPackets.ReadAddRequest(body);
        if (req == null)
        {
            _log.Write($"account-friend-add parse-fail char={row.Id} len={body.Length}");
            await SendAsync(stream, s, 1, 1431, Packets.Fail(20), "account-friend-add-bad");
            return;
        }
        var target = ResolveFriendAccountRow(req.AdventureName, out string targetAccount);
        if (target == null || string.Equals(targetAccount, row.AccountId, StringComparison.Ordinal))
        {
            await SendAsync(stream, s, 1, 1431, FriendPackets.FriendAddReply(false, 3), "account-friend-add-self");
            return;
        }
        string myName = AdventureNameFor(row.AccountId, row);
        string targetName = AdventureNameFor(targetAccount, target);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long expire = now + 7L * 24 * 3600;
        ushort reason = 0;
        var senderBook = AccountFriendBook.Normalize(_store.AccountFriends(row));
        if (senderBook.Friends.Any(x => x.AccountId == targetAccount)) reason = 18;
        else if (senderBook.Friends.Length >= 100) reason = 4;
        else if (senderBook.Outgoing.Any(x => x.AccountId == targetAccount)) reason = 20;
        else if (senderBook.Outgoing.Length >= 50) reason = 95;
        if (reason != 0)
        {
            await SendAsync(stream, s, 1, 1431, FriendPackets.FriendAddReply(false, reason), "account-friend-add-reject");
            return;
        }
        var targetBook = AccountFriendBook.Normalize(_store.AccountFriends(target));
        if (targetBook.Friends.Any(x => x.AccountId == row.AccountId)) reason = 18;
        else if (targetBook.Friends.Length >= 100) reason = 4;
        else if (targetBook.Incoming.Length >= 50) reason = 95;
        if (reason != 0)
        {
            await SendAsync(stream, s, 1, 1431, FriendPackets.FriendAddReply(false, reason), "account-friend-add-reject");
            return;
        }
        byte group = req.GroupIndex <= 4 ? req.GroupIndex : (byte)0;
        var savedSender = _store.EditAccountFriends(row, b =>
        {
            var cur = AccountFriendBook.Normalize(b);
            return cur with
            {
                Outgoing = [.. cur.Outgoing, new AccountFriendRequestEntry(targetAccount, targetName, req.Message, group, req.Memo, expire)]
            };
        });
        var savedTarget = _store.EditAccountFriends(target, b =>
        {
            var cur = AccountFriendBook.Normalize(b);
            return cur with
            {
                Incoming = [.. cur.Incoming.Where(x => x.AccountId != row.AccountId),
                    new AccountFriendRequestEntry(row.AccountId, myName, req.Message, 0, "", expire)]
            };
        });
        if (savedSender == null || savedTarget == null)
        {
            await SendAsync(stream, s, 1, 1431, Packets.Fail(20), "account-friend-add-store-fail");
            return;
        }
        ApplyTicketRow(s, savedSender);
        SyncAccountFriendOnlineRow(savedTarget);
        _log.Write($"account-friend-add char={row.Id} target={targetAccount} name={req.AdventureName}");
        await SendAsync(stream, s, 1, 1431, FriendPackets.AcceptedAdd(targetName, group, req.Memo), "account-friend-add-ack1431");
        await SendAccountFriendRequestsAsync(stream, s);
        await PushAccountFriendRequestsToAccountAsync(targetAccount, target.Id);
    }

    private async Task AccountFriendAcceptAsync(Stream stream, GameSession s, CharRow row, byte[] body)
    {
        var req = FriendPackets.ReadAcceptRequest(body);
        if (req == null)
        {
            await SendAsync(stream, s, 1, 1432, Packets.Fail(20), "account-friend-accept-bad");
            return;
        }
        var book = AccountFriendBook.Normalize(_store.AccountFriends(row));
        var incoming = book.Incoming.FirstOrDefault(x => string.Equals(x.AdventureName, req.AdventureName, StringComparison.OrdinalIgnoreCase));
        var target = incoming != null ? AccountFriendPrimaryRow(incoming.AccountId) : null;
        if (incoming == null || target == null)
        {
            await SendAsync(stream, s, 1, 1432, FriendPackets.FriendAddReply(false, 21), "account-friend-accept-missing");
            return;
        }
        string myName = AdventureNameFor(row.AccountId, row);
        string targetName = AdventureNameFor(target.AccountId, target);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        byte group = req.GroupIndex <= 4 ? req.GroupIndex : (byte)0;
        var targetBook = AccountFriendBook.Normalize(_store.AccountFriends(target));
        var outgoing = targetBook.Outgoing.FirstOrDefault(x => x.AccountId == row.AccountId);
        byte targetGroup = outgoing != null && outgoing.GroupIndex <= 4 ? outgoing.GroupIndex : (byte)0;
        string targetMemo = outgoing?.Memo ?? "";
        var savedSelf = _store.EditAccountFriends(row, b =>
        {
            var cur = AccountFriendBook.Normalize(b);
            return cur with
            {
                Incoming = cur.Incoming.Where(x => x.AccountId != target.AccountId).ToArray(),
                Outgoing = cur.Outgoing.Where(x => x.AccountId != target.AccountId).ToArray(),
                Friends = cur.Friends.Any(x => x.AccountId == target.AccountId) ? cur.Friends :
                    [.. cur.Friends, new AccountFriendEntry(target.AccountId, targetName, group, req.Memo, now)]
            };
        });
        var savedTarget = _store.EditAccountFriends(target, b =>
        {
            var cur = AccountFriendBook.Normalize(b);
            return cur with
            {
                Incoming = cur.Incoming.Where(x => x.AccountId != row.AccountId).ToArray(),
                Outgoing = cur.Outgoing.Where(x => x.AccountId != row.AccountId).ToArray(),
                Friends = cur.Friends.Any(x => x.AccountId == row.AccountId) ? cur.Friends :
                    [.. cur.Friends, new AccountFriendEntry(row.AccountId, myName, targetGroup, targetMemo, now)]
            };
        });
        if (savedSelf == null || savedTarget == null)
        {
            await SendAsync(stream, s, 1, 1432, Packets.Fail(20), "account-friend-accept-store-fail");
            return;
        }
        ApplyTicketRow(s, savedSelf);
        SyncAccountFriendOnlineRow(savedTarget);
        _log.Write($"account-friend-accept char={row.Id} target={target.AccountId}");
        await SendAsync(stream, s, 1, 1432, FriendPackets.AcceptedAdd(targetName, group, req.Memo), "account-friend-accept-ack1432");
        await SendAccountFriendListsAsync(stream, s);
        await PushAccountFriendListsToAccountAsync(target.AccountId, target.Id);
    }

    private async Task AccountFriendDeleteAsync(Stream stream, GameSession s, CharRow row, byte[] body)
    {
        var name = FriendPackets.ReadDeleteRequest(body);
        if (name == null)
        {
            await SendAsync(stream, s, 1, 1433, Packets.Fail(20), "account-friend-delete-bad");
            return;
        }
        var book = AccountFriendBook.Normalize(_store.AccountFriends(row));
        var entry = book.Friends.FirstOrDefault(x => string.Equals(x.AdventureName, name, StringComparison.OrdinalIgnoreCase));
        var target = entry != null ? AccountFriendPrimaryRow(entry.AccountId) : ResolveFriendAccountRow(name, out _);
        string targetAccount = entry?.AccountId ?? "";
        if (entry == null)
        {
            await SendAsync(stream, s, 1, 1433, FriendPackets.FriendAddReply(false, 21), "account-friend-delete-missing");
            return;
        }
        var savedSelf = _store.EditAccountFriends(row, b =>
        {
            var cur = AccountFriendBook.Normalize(b);
            return cur with { Friends = cur.Friends.Where(x => x.AccountId != entry.AccountId).ToArray() };
        });
        if (savedSelf == null)
        {
            await SendAsync(stream, s, 1, 1433, Packets.Fail(20), "account-friend-delete-store-fail");
            return;
        }
        if (target != null && entry.AccountId.Length > 0)
        {
            var savedTarget = _store.EditAccountFriends(target, b =>
            {
                var cur = AccountFriendBook.Normalize(b);
                return cur with { Friends = cur.Friends.Where(x => x.AccountId != row.AccountId).ToArray() };
            });
            if (savedTarget != null)
            {
                SyncAccountFriendOnlineRow(savedTarget);
                string myName = AdventureNameFor(row.AccountId, row);
                await PushFriendDeletedAsync(entry.AccountId, target.Id, myName);
            }
        }
        ApplyTicketRow(s, savedSelf);
        _log.Write($"account-friend-delete char={row.Id} target={entry.AccountId}");
        await SendAsync(stream, s, 1, 1433, FriendPackets.AcceptedDelete(entry.AdventureName), "account-friend-delete-ack1433");
        await SendAsync(stream, s, 0, FriendPackets.AccountFriendDeleteNoticeOpcode, FriendPackets.AccountFriendDeleted(entry.AdventureName), "account-friend-deleted1366");
    }

    private async Task PushFriendDeletedAsync(string accountId, int preferredCharId, string adventureName)
    {
        GameSession? session = null;
        if (preferredCharId > 0 && _online.TryGetValue(preferredCharId, out var exact) && exact.Selected?.AccountId == accountId)
            session = exact;
        session ??= _online.Values.FirstOrDefault(x => x.Selected?.AccountId == accountId && CurrentPlayer(x));
        if (session?.Stream != null)
            await SendAsync(session.Stream, session, 0, FriendPackets.AccountFriendDeleteNoticeOpcode,
                FriendPackets.AccountFriendDeleted(adventureName), "account-friend-deleted1366");
    }

    private async Task AccountFriendRefuseCancelAsync(Stream stream, GameSession s, CharRow row, byte[] body)
    {
        var req = FriendPackets.ReadRefuseCancelRequest(body);
        if (req == null || req.Value.Action is not (4 or 5))
        {
            await SendAsync(stream, s, 1, 1434, Packets.Fail(20), "account-friend-refuse-bad");
            return;
        }
        var (action, name) = req.Value;
        var book = AccountFriendBook.Normalize(_store.AccountFriends(row));
        var source = action == 4
            ? book.Incoming.FirstOrDefault(x => string.Equals(x.AdventureName, name, StringComparison.OrdinalIgnoreCase))
            : book.Outgoing.FirstOrDefault(x => string.Equals(x.AdventureName, name, StringComparison.OrdinalIgnoreCase));
        if (source == null)
        {
            await SendAsync(stream, s, 1, 1434, FriendPackets.FriendAddReply(false, 21), "account-friend-refuse-missing");
            return;
        }
        var saved = _store.EditAccountFriends(row, b =>
        {
            var cur = AccountFriendBook.Normalize(b);
            return action == 4
                ? cur with { Incoming = cur.Incoming.Where(x => x.AccountId != source.AccountId).ToArray() }
                : cur with { Outgoing = cur.Outgoing.Where(x => x.AccountId != source.AccountId).ToArray() };
        });
        if (saved == null)
        {
            await SendAsync(stream, s, 1, 1434, Packets.Fail(20), "account-friend-refuse-store-fail");
            return;
        }
        var target = AccountFriendPrimaryRow(source.AccountId);
        if (target != null)
        {
            var savedTarget = _store.EditAccountFriends(target, b =>
            {
                var cur = AccountFriendBook.Normalize(b);
                return action == 4
                    ? cur with { Outgoing = cur.Outgoing.Where(x => x.AccountId != row.AccountId).ToArray() }
                    : cur with { Incoming = cur.Incoming.Where(x => x.AccountId != row.AccountId).ToArray() };
            });
            if (savedTarget != null) SyncAccountFriendOnlineRow(savedTarget);
        }
        ApplyTicketRow(s, saved);
        _log.Write($"account-friend-refuse char={row.Id} action={action} target={source.AccountId}");
        await SendAsync(stream, s, 1, 1434, FriendPackets.AcceptedRefuseCancel(action, source.AdventureName), "account-friend-refuse-ack1434");
        await SendAccountFriendRequestsAsync(stream, s);
        await PushAccountFriendRequestsToAccountAsync(source.AccountId);
    }

    private async Task AccountFriendUpdateInfoAsync(Stream stream, GameSession s, CharRow row, byte[] body)
    {
        var req = FriendPackets.ReadUpdateInfoRequest(body);
        if (req == null)
        {
            await SendAsync(stream, s, 1, 1435, Packets.Fail(20), "account-friend-update-bad");
            return;
        }
        var (name, memo, group) = req.Value;
        byte normalizedGroup = group <= 4 ? group : (byte)0;
        bool found = false;
        var saved = _store.EditAccountFriends(row, b =>
        {
            var cur = AccountFriendBook.Normalize(b);
            var idx = Array.FindIndex(cur.Friends, x => string.Equals(x.AdventureName, name, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return null;
            found = true;
            var friends = cur.Friends.ToArray();
            friends[idx] = friends[idx] with { Memo = memo, GroupIndex = normalizedGroup };
            return cur with { Friends = friends };
        });
        if (saved == null || !found)
        {
            await SendAsync(stream, s, 1, 1435, FriendPackets.FriendAddReply(false, 21), "account-friend-update-missing");
            return;
        }
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 1, 1435, FriendPackets.AcceptedUpdateInfo(name, memo, normalizedGroup), "account-friend-update-ack1435");
        await SendAccountFriendSnapshotAsync(stream, s, false);
    }

    private async Task AccountFriendUpdateGroupsAsync(Stream stream, GameSession s, CharRow row, byte[] body)
    {
        var groups = FriendPackets.ReadUpdateGroupsRequest(body);
        if (groups == null)
        {
            await SendAsync(stream, s, 1, 1675, Packets.Fail(20), "account-friend-groups-bad");
            return;
        }
        var saved = _store.EditAccountFriends(row, b =>
        {
            var cur = AccountFriendBook.Normalize(b);
            return cur with { Groups = groups };
        });
        if (saved == null)
        {
            await SendAsync(stream, s, 1, 1675, Packets.Fail(20), "account-friend-groups-store-fail");
            return;
        }
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 1, 1675, [1], "account-friend-groups-ack1675");
        await SendAsync(stream, s, 0, FriendPackets.AccountFriendGroupNoticeOpcode, FriendPackets.AccountFriendGroups(groups), "account-friend-groups1690");
        _log.Write($"account-friend-groups char={row.Id} saved=1");
    }
}
