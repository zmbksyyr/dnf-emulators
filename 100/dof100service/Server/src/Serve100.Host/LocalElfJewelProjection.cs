using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// 典藏 1.7 Activities03/GameServer.JewelEnchant03.cs、GameServer.JewelNative03.cs。
// 只改 N2 的战斗副本。原卡的升级阶段、装备和技能页不写回存档。
public static class LocalElfJewelProjection
{
    public static LocalCharacterView? Apply(LocalCharacterView original,int set)
    {
        if(set is not (19 or 36 or 42))return null;
        var host=original.Worn.Where(x=>x.Slot is >=12 and <=24 and not 18&&x.Durability>0&&x.Raw119.Length==119)
            .Select(x=>(Row:x,Card:BitConverter.ToUInt32(x.Raw119,14)))
            .Where(x=>JewelEnchantTable03.Cards.TryGetValue(x.Card,out var profile)&&x.Row.Raw119[18]<profile.Levels)
            .OrderBy(x=>x.Card==0?0:JewelEnchantTable03.Cards[x.Card].Solo?2:1).ThenBy(x=>x.Row.Slot).FirstOrDefault();
        if(host.Row==null)return null;
        var profile=JewelEnchantTable03.Cards[host.Card];
        uint temporary=(uint)(490851475+4*profile.Group+(set==19?0:set==36?2:3));
        var core=host.Row.Raw119.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(14),temporary);
        var rows=original.Worn.Select(x=>x.Slot==host.Row.Slot?x with {Raw119=core}:x).ToArray();
        var stats=original.Stats.ToArray();
        if(set==19)
        {
            // ACG 中 G 提升三速 20%。A、C 和组合技能写入同一张临时附魔。
            ulong speed=BitConverter.ToUInt32(stats,68);
            BinaryPrimitives.WriteUInt32LittleEndian(stats.AsSpan(68),(uint)Math.Min(uint.MaxValue,(speed*120+50)/100));
            foreach(int p in new[]{72,74})BinaryPrimitives.WriteUInt16LittleEndian(stats.AsSpan(p),
                (ushort)Math.Min(ushort.MaxValue,(BitConverter.ToUInt16(stats,p)*120+50)/100));
        }
        else
        {
            // CDE / DEF 中 E 的属性来自原角色资料。
            BinaryPrimitives.WriteUInt16LittleEndian(stats.AsSpan(66),(ushort)Math.Min(ushort.MaxValue,BitConverter.ToUInt16(stats,66)+360));
        }
        return original with {Stats=stats,Worn=rows};
    }
    public static LocalCharacterView Combat(RouteContext context,LocalCharacterView original)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalElfSession>() is not {BattleSet:>0} ring||ring.Actor!=original.Id||
            snapshot.Get<LocalAccountSnapshot>() is not {} account||ring.Epoch!=account.Epoch||
            snapshot.Get<LocalDungeonState>()?.Current(account)!=true||
            snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}||
            !LocalFestivalCalendar.Active(4181)||DateTimeOffset.UtcNow.ToUnixTimeSeconds()>=ring.Until)return original;
        return Apply(original,ring.BattleSet)??original;
    }
}
