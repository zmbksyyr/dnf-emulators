using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task RaidSearchAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town") return;
        // Each raid group in this channel table has one endpoint. Local waiting users
        // are already in N579. N742 is only the additional remote waiting pool.
        if (body.Length == 1 && body[0] == 1)
        {
            await SendAsync(stream,s,0,579,RaidWaitingPacket(s),"raid-local-refresh579");
            await SendAsync(stream,s,0,742,new byte[4],"raid-other-waiting742");
            return;
        }
        // C825 mode 0: 12-byte filter block followed by a U32 length and GBK text.
        // Return a complete empty result even for a bad query to clear the UI pending flag.
        bool valid = body.Length is >=17 and <=273 && body[0]==0 &&
                     BitConverter.ToUInt32(body,13)==body.Length-17;
        int offset = valid ? (int)Math.Min((uint)int.MaxValue,BitConverter.ToUInt32(body,1)) : 0;
        string term = valid ? Encoding.GetEncoding(54936).GetString(body,17,body.Length-17).TrimEnd('\0').Trim() : "";
        var results = new List<(AntonRaid Raid,CharRow Leader,CharRow[] Members)>();
        if (valid)
        {
            foreach (var peer in _online.Values.OrderBy(p=>p.Selected?.Id))
            {
                var raid = peer.Anton;
                var leader = peer.Selected;
                if (peer.GamePort!=s.GamePort || raid==null || leader==null ||
                    raid.CharacterId!=leader.Id || !CurrentPlayer(peer) ||
                    !(raid.Title.Contains(term,StringComparison.OrdinalIgnoreCase) ||
                      leader.Name.Contains(term,StringComparison.OrdinalIgnoreCase))) continue;
                var members=RaidSessions(peer).Select(m=>m.Selected).ToArray();
                if (members.Length is >0 and <=255) results.Add((raid,leader,members));
            }
        }
        var page=results.Skip(offset).Take(33).ToArray();
        var w=new List<byte>();
        Wire.PutU32(w,(uint)results.Count);
        Wire.PutU32(w,(uint)results.Count);
        Wire.PutU32(w,(uint)page.Length);
        foreach (var row in page) AntonPackets.SearchEntry(w,row.Raid,row.Leader,row.Members);
        await SendAsync(stream,s,0,743,w.ToArray(),
            $"raid-search743 char={s.Selected.Id} valid={valid} len={body.Length} offset={offset} count={page.Length}");
    }
}
