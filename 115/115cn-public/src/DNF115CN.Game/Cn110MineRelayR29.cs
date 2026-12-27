#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110MineRelayR29
{
    public sealed record Result(bool Accepted, string Notice);
    private static readonly uint[] Thresholds = [33249,47488,69300];

    public static bool IsOrder(byte[] title) => title.AsSpan().StartsWith("#mine"u8) &&
        (title.Length == 5 || title[5] == (byte)' ');

    // The client keeps the actual recruitment title in the party snapshot. It contains the
    // tier and ordered extra character IDs. The current leader always occupies the first seat.
    public static Result Check(byte[] title, CharacterRecord leader, Func<long,CharacterRecord?> find,
        Func<CharacterRecord,uint> fame)
    {
        if (!IsOrder(title) || title.Length > 48 || title.Any(b => b < 32 || b > 126))
            return new(false,"铁矿编队格式：#mine 档位 [角色号 ...]，当前角色自动领队。");
        var words=Encoding.ASCII.GetString(title).Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 1) return new(false,"铁矿编队：#mine 1、2 或 3，后接最多三个本账号角色号。");
        if (words.Length > 5 || words[1] is not ("1" or "2" or "3"))
            return new(false,"铁矿仅支持三档、每队一至四名不同角色。");
        int tier=words[1][0]-'0';
        var lineup=new List<CharacterRecord>{leader};
        foreach (var text in words.Skip(2))
        {
            if (!long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out long id) ||
                id <= 0 || lineup.Any(c=>c.Id==id)) return new(false,"角色号无效或接力角色重复。");
            var alt=find(id);
            if (alt==null || alt.AccountId!=leader.AccountId || alt.Id!=id) return new(false,"只可选择本账号现有角色。");
            lineup.Add(alt);
        }
        ulong total=0;
        foreach (var actor in lineup)
        {
            if (actor.Level < 115 || actor.Awakening < 3) return new(false,$"{actor.Name} 需要115级并完成三次觉醒。");
            uint actual=fame(actor);
            if (actual<Thresholds[0]) return new(false,$"{actor.Name} 名望不足 {Thresholds[0]}。");
            total+=actual;
        }
        ulong average=total/(uint)lineup.Count;
        if (average<Thresholds[tier-1]) return new(false,$"铁矿{tier}档需要平均名望 {Thresholds[tier-1]}，当前 {average}。");
        return new(true,$"铁矿{tier}档接力编队：{string.Join(" → ",lineup.Select(c=>c.Name))}。平均名望 {average}。");
    }
}
