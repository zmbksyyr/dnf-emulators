using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Npgsql;

namespace FreshRoot;

public static class GuildDungeon
{
    public record Doll(int Apc,int Level,int Min,int Duration,int Cooldown);
    public record Rules(SpecialDungeons.Layout[] Layouts,Dictionary<uint,int[][]> Rooms,
        Dictionary<int,Doll> Dolls,Dictionary<uint,Dictionary<int,Dictionary<string,string[]>>> Cards,HashSet<int> BeadItems);
    public static readonly Lazy<Rules> Catalog=new(()=>{
        using var file=typeof(GuildDungeon).Assembly.GetManifestResourceStream("FreshRoot.guild-workshop.json.gz")!;
        using var gzip=new GZipStream(file,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Rules>(gzip)!;
    });
    public static SpecialDungeons.Layout Find(uint id)=>id is 8500 or 8503 or 8504 or 8505 or 8507 or 8508
        ?Catalog.Value.Layouts.Single(x=>x.Id==id):null;
    public static (ushort,uint,byte,byte,byte,byte)[] Placements(uint map,int level)=>
        Catalog.Value.Rooms[map].Select(m=>((ushort)m[0],(uint)m[1],(byte)Math.Clamp(level,1,100),(byte)m[3],(byte)m[4],(byte)m[5])).ToArray();

    public static bool BossDefeated(GameSession s)
    {
        var layout=Find(s.DungeonId);
        return layout!=null&&s.MapId==layout.Boss&&s.KilledByMap.TryGetValue(layout.Boss,out var killed)
            &&Catalog.Value.Rooms[layout.Boss].Any(m=>m[3]==3&&killed.Contains((uint)m[0]));
    }
}

public static class EquipmentEnchants
{
    // Preserve raw PVF option units. The client already applies the card in the
    // 153-byte equipment row; adding it to the base stats would count it twice.
    public static object[] Equipped(CharRow row)
    {
        var states=CharStore.GetCraftState(row);
        var result=new List<object>();
        foreach(var e in CharStore.GetEquipment(row))
        {
            if(!states.TryGetValue(65536+e.EquipSlot,out var item)||item.Item!=e.ItemId||item.EnchantCard==0)continue;
            if(!GuildDungeon.Catalog.Value.Cards.TryGetValue(item.EnchantCard,out var stages)||
               !stages.TryGetValue(0,out var options))continue;
            result.Add(new{e.EquipSlot,e.ItemId,item.EnchantCard,options});
        }
        return result.ToArray();
    }
}

public static partial class Packets
{
    private static void LoadGuildRooms()
    {
        foreach(var layout in GuildDungeon.Catalog.Value.Layouts)
            foreach(var room in layout.Rooms)
                StartMapRooms[room.Id]=(room.X,room.Y,GuildDungeon.Placements(room.Id,86));
    }
}

public sealed partial class CharStore
{
    internal Guild GuildMembership(int id)
    {
        if(!PostgresUp)
        {
            lock(_gate)return _file.GuildRegistry.Guilds.SingleOrDefault(g=>g.Members.ContainsKey(id));
        }
        try
        {
            using var db=new NpgsqlConnection(_cfg.ConnectionString);
            db.Open();
            using var cmd=new NpgsqlCommand("SELECT to_regclass('fresh_guilds')::text",db);
            if(cmd.ExecuteScalar() is not string)return null;
            cmd.CommandText="SELECT registry FROM fresh_guilds WHERE world=1";
            return cmd.ExecuteScalar() is string s?JsonSerializer.Deserialize<GuildBook>(s)!.Guilds.SingleOrDefault(g=>g.Members.ContainsKey(id)):null;
        }
        catch(Exception ex){_log.Write("Guild read failed "+ex.GetType().Name);return null;}
    }

    public CharRow UseDoll(CharRow expected,int slot,int item,long now)
    {
        if(!GuildDungeon.Catalog.Value.Dolls.TryGetValue(item,out var rule)||expected.Level<rule.Min)return null;
        var root=JsonNode.Parse(expected.StateJson)!.AsObject();
        if((root["doll_cooldown_until"]?.GetValue<long>()??0)>now)return null;
        var inv=GetInventory(expected);
        var source=inv.FirstOrDefault(i=>i.ItemId==item&&i.Slot==slot&&i.Count>0);
        if(source.Count==0)return null;
        inv.Remove(source);
        if(source.Count>1)inv.Add((slot,item,source.Count-1));
        root["doll_cooldown_until"]=checked(now+rule.Cooldown);
        return CommitCharacterState(expected,WithInventory(root.ToJsonString(),inv));
    }
}

public sealed partial class GameServer
{
    private bool GuildEntryAllowed(GameSession s)
    {
        if(!CurrentPlayer(s)||s.Selected.Level<50||s.SpecialRunKind!=0)return false;
        var guild=_store.GuildMembership(s.Selected.Id);
        if(guild==null)return false;
        if(s.PartyId!=0 && _parties.Members(s.PartyId).Any(m=>!guild.Members.ContainsKey((int)m.Item2)))return false;
        s.GuildInstance=guild.Id;
        return true;
    }

    private const long GuildClearRewardBox = 490011649; // 公会守护珠礼袋（PVF guilddungeonstyle: gauge ratio 99/100）
    private async Task CreditGuildClearAsync(Stream stream, GameSession s)
    {
        if(!GuildDungeon.BossDefeated(s)||s.GuildInstance==0||s.DungeonEnteredAt==default)return;
        try{
            _store.GuildAction(s.Selected,"dungeon-clear",s.GuildInstance,amount:(int)s.DungeonId,
                clearTime:s.DungeonEnteredAt.UtcTicks);
            var guild=_store.FindGuildById(s.GuildInstance);
            if(guild!=null)
                foreach(var peer in OnlineGuildSessions(guild).ToArray())
                    await SendToSessionAsync(peer,0,731,GuildClientPackets.DungeonInfo(guild),"guild-clear-info731");
        }
        catch(Exception ex){_log.Write($"guild clear rejected char={s.Selected.Id} dungeon={s.DungeonId} error={ex.GetType().Name}");}
        // 110 LocalGuildDungeonProgressRules.Grants: 每人每次通关按当前净化度档位发放 490011649×1。
        try
        {
            var add=_store.AddInventoryItem(s.Selected.AccountId,s.Selected.Id,GuildClearRewardBox,1);
            if(add.Row==null){_log.Write($"DIAG guild-clear-reward-failed char={s.Selected.Id} item={GuildClearRewardBox}");return;}
            ApplyTicketRow(s,add.Row);
            if(add.Slot>=0)
                await SendAsync(stream,s,0,14,Packets.UpdateItem14(add.Slot,GuildClearRewardBox,add.NewCount,
                    CharStore.GetUnsealed(s.Selected),CharStore.GetDurability(s.Selected)),"guild-clear-box14");
            _log.Write($"DIAG guild-clear-reward char={s.Selected.Id} dungeon={s.DungeonId} item={GuildClearRewardBox} slot={add.Slot} count={add.NewCount}");
        }
        catch(Exception ex){_log.Write($"DIAG guild-clear-reward-failed char={s.Selected.Id} error={ex.GetType().Name}");}
    }
}
