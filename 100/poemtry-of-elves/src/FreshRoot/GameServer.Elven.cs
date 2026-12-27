using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow SetJewelRing(CharRow row, int[] gems, DateTimeOffset now, bool tree)
    {
        var data = SeasonCatalog.Data;
        if (gems.Length != 3 || gems.Distinct().Count() != 3 || gems.Any(i => !data.Gems.Contains(i))) return null;
        var recipe = new string(gems.Select(i => (char)('A' + Array.IndexOf(data.Gems, i))).Order().ToArray());
        if (!data.Recipes.TryGetValue(recipe, out var id)) return null;
        var inv = GetInventory(row);
        foreach (int gem in gems) if (!BladeSongConsume(inv, gem, 1, new())) return null;
        var state = GetSeason(row.AccountId); state.Reset(now);
        state.Ring = id;
        state.RingOwner = row.Id;
        state.HasOpal = recipe.Contains('B');
        state.RingUses = id switch
        {
            14 or 18 or 21 => 10,
            17 or 23 or 24 => 8,
            31 => 5,
            16 or 22 or 25 or 27 or 28 or 30 or 32 or 37 or 39 or 40 or 44 => 2,
            _ => 0
        };
        state.RingUntil = state.RingUses == 0 ? now.AddHours(1).ToUnixTimeSeconds() : 0;
        bool discovered = state.Recipes.Add(id);
        if (tree)
        {
            state.Advance(3); state.Advance(7); state.Advance(14);
            if (discovered) state.Advance(15);
        }
        return SettleSeason(row, state, inv);
    }
}

public sealed partial class GameServer
{
    private async Task JewelAsync(Stream stream, GameSession s, byte[] body)
    {
        var old = s.Selected;
        CharRow next = null;
        if (CurrentPlayer(s) && s.Phase == "Town" && s.Town == 156 && Activities.Active(4181) &&
            body.Length == 20 && BitConverter.ToInt32(body, 4) == 1)
        {
            var gems = Enumerable.Range(0, 3).Select(i => BitConverter.ToInt32(body, 8 + i * 4)).ToArray();
            next = _store.SetJewelRing(old, gems, DateTimeOffset.UtcNow, Activities.Active(4182));
        }
        if (next != null)
        {
            ApplyTicketRow(s, next);
            await SendCraftChangesAsync(stream, s, old);
        }
        _log.Write($"season jewel char={old?.Id} length={body.Length} ok={next != null}");
        await SendBladeSongReplyAsync(stream, s, 681, next != null, eventId: 4181);
        if(next!=null)await PublishPanelsAsync(stream,s);
    }

    // These commands carry client-side tower actions. Advance only the next
    // stage of an active attempt and consume research according to the PVF.
    private async Task DefenseAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        int value = body.Length switch { 1 => body[0], 4 => BitConverter.ToInt32(body), _ => -1 };
        bool native=op==1955&&body.Length==261;
        int mode=native?BitConverter.ToInt32(body,13):-1;
        if(native)value=mode is 0 or 2?0:-1;
        if(op==1954&&body.Length==15)value=BitConverter.ToUInt16(body,13);
        bool ok = false;
        if (CurrentPlayer(s) && s.Phase == "Town" && s.Town == 156 && Activities.Active(4180))
        {
            var now = DateTimeOffset.UtcNow;
            var st = _store.GetSeason(s.Account); st.Reset(now);
            bool tree = Activities.Active(4182);
            bool active = s.DefenseStart != default && now - s.DefenseStart < TimeSpan.FromHours(2)
                && CharStore.FatigueDay(s.DefenseStart) == st.Day && s.DefenseStage < 30;
            if(native && mode==3){s.DefenseStart=default;s.DefenseAction=false;ok=true;}
            if(native && mode==2 && active)ok=true;
            if (op == 1954 && SeasonCatalog.Data.Research.TryGetValue(value, out var node) && node[1] > 0 &&
               (node[0] < 0 || st.Counts.ContainsKey("tech/" + node[0])) && st.Research >= node[1] && st.Take("tech/" + value))
            {
                st.Research -= node[1];
                ok = await CommitSeasonAsync(stream, s, st);
            }
            if (op == 1953 && active && body.Length is >= 1 and <= 64)
            {
                s.DefenseAction = true;
                ok = true;
            }
            if (op == 1955 && value == 0 && !active && st.Take("d/defense", SeasonCatalog.Data.DefenseTries + st.Counts.GetValueOrDefault("d/extra")))
            {
                if (tree)
                {
                    st.Advance(1);
                    if (st.Take("d/play")) st.Advance(11);
                }
                ok = await CommitSeasonAsync(stream, s, st);
                if (ok) { s.DefenseStart = now; s.DefenseStage = 0; s.DefenseAction = false; }
            }
            if (op == 1955 && active && s.DefenseAction && value == s.DefenseStage + 1 && value <= 30)
            {
                st.MaxDefense = Math.Max(st.MaxDefense, value);
                st.Research = checked(st.Research + SeasonCatalog.Data.DefenseStages[value - 1]);
                if (tree && value % 10 == 0) st.Advance(12);
                if (tree && value == 30) { st.Advance(5); st.Advance(13); }
                ok = await CommitSeasonAsync(stream, s, st);
                if (ok) { s.DefenseStage = value; s.DefenseAction = false; }
            }
        }
        _log.Write($"season defense char={s.Selected?.Id} op={op} size={body.Length} value={value} stage={s.DefenseStage} ok={ok}");
        var ack=new byte[1+(native?8:body.Length==15&&op==1954?7:op==1953?21:0)];ack[0]=1;
        if(native)BitConverter.TryWriteBytes(ack.AsSpan(1),mode);
        if(op==1954&&ack.Length==8){BitConverter.TryWriteBytes(ack.AsSpan(1),_store.GetSeason(s.Account).Research);BitConverter.TryWriteBytes(ack.AsSpan(5),(short)value);ack[7]=1;}
        await SendAsync(stream, s, 1, op, ok ? ack : Packets.Fail(20), "elven-defense");
        if(ok)await PublishPanelsAsync(stream,s);
    }
}
