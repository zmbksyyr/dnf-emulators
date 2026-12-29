#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// The only source of an effect is an exact live PVF cell backed by one escrowed unit.
public sealed class Cn115BoxProjection(SqliteWindowActivityStore store,Cn115BoxOperations boxes)
{
    // 56.2.17.0 ui.chn.str, [Box Explain]: precisely these twelve tabs say account-wide.
    // [SERVER_POLICY] Older tabs are personal. Each distinct tab/cell counts at most once
    // per eligible character, even if siblings hold duplicate deposits. No ownership transfer.
    private static bool AccountWide(int box)=>box is >=10 and <=21;

    public IReadOnlyDictionary<string,long> Read(CharacterRecord character)
    {
        var total=new Dictionary<string,long>(StringComparer.Ordinal);
        var eligible=store.CollectionDeposits(character.AccountId,character.Id)
            .Where(r=>r.Owner==character.Id || AccountWide(r.Box));
        foreach(var group in eligible.GroupBy(r=>r.Box))
        {
            if(!boxes.Catalog.TryFind(group.Key,out var box) || !box.PositionLayoutVerified)continue;
            var slots=group.Where(r=>box.VisibleItems.Contains(r.Item))
                .Select(r=>new Cn115CollectBoxSlot(r.Position,r.Item,1));
            foreach(var pair in boxes.Buffs.ForSlots(box,slots))
                total[pair.Key]=checked(total.GetValueOrDefault(pair.Key)+pair.Value);
        }
        return total;
    }

    // Only like-for-like fields in PvfGameContent.CharacterStats. Never substitute weapon
    // attack for strength or elemental attack for resistance. No new client fields.
    internal static byte[] Combat(CharacterRecord role,ReadOnlySpan<byte> template,IReadOnlyDictionary<string,long>? bonus)
    {
        var stats=PvfCharacterStats.Default;
        if(bonus==null || bonus.Count==0)return stats.Build(role,template);
        long[] vector=stats.Calculate(role.Job,role.Growth,role.Level);
        checked
        {
            vector[2]+=10*bonus.GetValueOrDefault("physical attack");
            vector[3]+=10*bonus.GetValueOrDefault("physical defense");
            vector[4]+=10*bonus.GetValueOrDefault("magical attack");
            vector[5]+=10*bonus.GetValueOrDefault("magical defense");
            for(int i=6;i<=9;i++)vector[i]+=10*bonus.GetValueOrDefault("all elemental resistance");
            // [SERVER_POLICY] Enchant speed is already in tenths of a percent (10 = 1%).
            vector[13]+=bonus.GetValueOrDefault("move speed");
            vector[14]+=bonus.GetValueOrDefault("attack speed");
            vector[15]+=bonus.GetValueOrDefault("cast speed");
        }
        return CharacterCombatCn115.Build(vector,template);
    }
}
