using System.Net.Sockets;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 对照原版 A12：127.0.0.1:7002 "Debug control loopback"。
/// 假人程序 town_console 先连这里拿频道端口（DUMP CHANNEL），再查在线玩家/摊位/副本/决斗/队伍。
/// 协议（实录 docs/a12/control7002）：客户端发一行命令 + '\n'；服务端回
///   OK &lt;表&gt; &lt;本页行数&gt; total=N offset=M more=0|1 truncated=0
///   HEADER\t列1\t列2...
///   每行一条，tab 分隔；然后关闭连接。不认识的命令回 "OK"。
/// 只在 server.ini 配置 debug_control_port（A12 用 7002）时开启，默认关闭。
/// </summary>
public static class A12DebugControl
{
    public static string Handle(string line, GameServices services, IReadOnlyList<ChannelEndpoint> endpoints)
    {
        string[] parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[0].Equals("DUMP", StringComparison.OrdinalIgnoreCase))
            return "OK\n";

        int limit = 200, offset = 0;
        for (int i = 2; i + 1 < parts.Length; i++)
        {
            if (parts[i].Equals("LIMIT", StringComparison.OrdinalIgnoreCase)) int.TryParse(parts[i + 1], out limit);
            if (parts[i].Equals("OFFSET", StringComparison.OrdinalIgnoreCase)) int.TryParse(parts[i + 1], out offset);
        }
        limit = Math.Clamp(limit, 0, 100_000);
        offset = Math.Max(0, offset);

        string table = parts[1].ToLowerInvariant();
        (string header, List<string> rows) = table switch
        {
            "channel" => (
                "id\tport",
                endpoints.Select(e => $"{e.Id}\t{e.Port}").ToList()),
            "players" => (
                "actor\taccount\tcharacter\tname\tchannel\ttown\tarea\tx\ty\tdirection\tslot\tfatigue\tstamina\tvirtual\tvisible\tdisconnect\tapc_template",
                services.Town.DumpPlayers()),
            "store" => (
                "owner_actor\towner_character\towner_name\ttitle\topen\titem_count",
                services.Stores.DumpStores()),
            "party" => (
                "party_id\tchannel\tleader_slot\ttitle\tcapacity\tname\tmember_count\tinvite_count\thell",
                services.Parties.DumpParties()),
            "pvp" => (
                "room\tchannel\tmap\ttitle\tstate\tmode\thost\tname\tpassword\tseat_count\twinner\tstarted",
                services.Pvp.DumpRooms()),
            "dungeon" => (
                "character\tname\tleader_slot\tloading\treturning\tcurrent_room\troom_count\tlive_monsters\tkill_count\tclear_sent\tboss_clear_deadline\tboss_clear_room\trevivals\trevival_limit\thell_active\thell_difficulty\towner_return_frames\tbirth_rows\tground_items\tground_gold\tcof_rooms\tnext_object_id\tdungeon_play_ms\troom_play_started",
                []),
            _ => (string.Empty, []),
        };
        if (header.Length == 0)
            return "OK\n";

        // STORE 的 listing 行、PVP 的 seat 行是附属行，不计入分页（与原版相同：total 只数主行）。
        int total = rows.Count(r => !r.StartsWith("listing\t", StringComparison.Ordinal) && !r.StartsWith("seat\t", StringComparison.Ordinal));
        var page = new List<string>();
        int index = -1, taken = 0;
        foreach (string r in rows)
        {
            bool main = !r.StartsWith("listing\t", StringComparison.Ordinal) && !r.StartsWith("seat\t", StringComparison.Ordinal);
            if (main) index++;
            if (index < offset) continue;
            if (main && taken >= limit) break;
            if (main) taken++;
            page.Add(r);
        }
        bool more = offset + taken < total;
        var sb = new StringBuilder();
        sb.Append($"OK {table} {taken} total={total} offset={offset} more={(more ? 1 : 0)} truncated=0\n");
        sb.Append("HEADER\t").Append(header).Append('\n');
        foreach (string r in page)
            sb.Append(r).Append('\n');
        return sb.ToString();
    }

    internal static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
}

public sealed partial class TownPresence
{
    /// <summary>对照原版 A12 DUMP PLAYERS：所有已选角的在线连接。</summary>
    public List<string> DumpPlayers()
    {
        var rows = new List<string>();
        lock (_mutex)
        {
            foreach (var kv in _connections)
            {
                Connection? p = LockAlive(kv.Value);
                if (p is null || p.State.CharacterId <= 0)
                    continue;
                TownPresenceState s = p.State;
                rows.Add(string.Join('\t',
                    p.ActorId, s.AccountId, s.CharacterId, A12DebugControl.Clean(s.Name), s.Channel, s.Town, s.Area,
                    s.X, s.Y, s.Direction, s.Slot, s.Fatigue, s.Stamina, 0, p.Visible ? 1 : 0, p.Disconnect ? 1 : 0, 0));
            }
        }
        return rows;
    }
}

public sealed partial class PrivateStores
{
    /// <summary>对照原版 A12 DUMP STORE：每个摊位一行，后跟 listing 行。</summary>
    public List<string> DumpStores()
    {
        var rows = new List<string>();
        lock (_mutex)
        {
            foreach (var kv in _stores)
            {
                Store st = kv.Value;
                string title = A12DebugControl.Clean(DecodeTitle(st.TitleBytes));
                rows.Add(string.Join('\t', kv.Key, st.Owner.CharacterId, A12DebugControl.Clean(st.Owner.Name), title, st.Open ? 1 : 0, st.Items.Count));
                foreach (Store.Listing l in st.Items)
                    rows.Add($"listing\t{kv.Key}\tslot={l.Slot}\titem={l.Item.ItemKey}\tprice={l.Price}\tcount={l.Item.ItemCount}");
            }
        }
        return rows;
    }

    private static string DecodeTitle(byte[] bytes)
    {
        int n = Array.IndexOf(bytes, (byte)0);
        ReadOnlySpan<byte> span = n >= 0 ? bytes.AsSpan(0, n) : bytes;
        try { return Encoding.GetEncoding(936).GetString(span); }
        catch { return Encoding.UTF8.GetString(span); }
    }
}

public sealed partial class PartyRegistry
{
    /// <summary>对照原版 A12 DUMP PARTY。</summary>
    public List<string> DumpParties()
    {
        var rows = new List<string>();
        lock (_mutex)
        {
            foreach (var kv in _parties)
            {
                Party p = kv.Value;
                int members = p.Members.Count(m => m is not null);
                int invites = _invitations.Values.Count(i => i.SourceParty?.Id == p.Identity.Id);
                rows.Add(string.Join('\t', kv.Key, p.Identity.Channel, p.Leader, p.Title, p.Capacity,
                    A12DebugControl.Clean(p.Name), members, invites, p.Identity.Hell.Percent()));
            }
        }
        return rows;
    }
}

public sealed partial class PvpRegistry
{
    /// <summary>对照原版 A12 DUMP PVP：每个房间一行。</summary>
    public List<string> DumpRooms()
    {
        var rows = new List<string>();
        lock (_mutex)
        {
            foreach (var kv in _rooms)
            {
                Room r = kv.Value;
                PvpRoomInfo i = r.Info;
                int seats = r.Members.Count(m => m is not null);
                rows.Add(string.Join('\t', kv.Key, r.Channel, i.Map, i.Title, i.State, i.Mode, i.Host,
                    A12DebugControl.Clean(i.Name), i.Password ? 1 : 0, seats,
                    r.Winner == byte.MaxValue ? -1 : r.Winner, r.Started == 0 ? "-" : r.Started.ToString()));
            }
        }
        return rows;
    }
}
