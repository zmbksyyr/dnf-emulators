using System;using System.Collections.Generic;using System.Linq;using System.Text.Json;
namespace FreshRoot;
public static class TutorialCatalog {
 public sealed record Route(int Job,int Grow,uint Dungeon,int[] Town,int[] Position,bool EventOnly);
 public sealed record Tile(uint Id,byte X,byte Y);
 public sealed record Layout(uint Id,byte Maze,byte BossX,byte BossY,Tile[] Rooms);
 public sealed record Room(uint Id,byte X,byte Y,long[][] Monsters,int[] Enemies,Dictionary<ushort,uint> Indexes,Dictionary<ushort,uint> Teams);
 private sealed record Data(Route[] Routes,Layout[] Layouts,Room[] Rooms);
 private static readonly Lazy<Data> Source=new(()=>{
    using var input=PvfAssetCache.Open("FreshRoot.tutorial-data.json");
    var data=JsonSerializer.Deserialize<Data>(input)!;
    var layout=data.Layouts.LastOrDefault(l=>l.Id==BladeSongDungeons.TutorialId);
    if(layout==null)return data;
    // Preserve the first tutorial actor (401) and the original PVF indexes.
    // Renumber every reference together before publishing the catalog.
    int next=401;
    foreach(var tile in layout.Rooms)
    {
        int index=Array.FindLastIndex(data.Rooms,r=>r.Id==tile.Id);
        if(index<0)continue;
        var room=data.Rooms[index];
        var ids=room.Monsters.ToDictionary(m=>checked((ushort)m[0]),m=>checked((ushort)next++));
        foreach(var m in room.Monsters)m[0]=ids[(ushort)m[0]];
        data.Rooms[index]=room with {
            Enemies=room.Enemies.Select(id=>(int)ids[(ushort)id]).ToArray(),
            Indexes=room.Indexes.ToDictionary(x=>ids[x.Key],x=>x.Value),
            Teams=room.Teams.ToDictionary(x=>ids[x.Key],x=>x.Value)
        };
    }
    return data;
 });
 public static Route[] Routes=>Source.Value.Routes;
 public static Layout[] Layouts=>Source.Value.Layouts.GroupBy(x=>x.Id).Select(x=>x.Last()).ToArray();
 public static Room[] Rooms=>Source.Value.Rooms.GroupBy(x=>x.Id).Select(x=>x.Last()).ToArray();
 public static Route For(CharRow row)=>Routes.FirstOrDefault(x=>x.Job==row.Job&&x.Grow==(CharStore.GetGrowType(row)&15)&&x.EventOnly)??Routes.Single(x=>x.Job==row.Job&&!x.EventOnly);
 public static Layout Find(uint dungeon)=>Layouts.FirstOrDefault(x=>x.Id==dungeon);
 public static Room Map(uint map)=>Rooms.FirstOrDefault(x=>x.Id==map);
 public static bool IsTutorial(uint dungeon)=>Find(dungeon)!=null;
 public static bool IsBoss(uint map)=>Layouts.Any(l=>l.Rooms.Any(r=>r.Id==map&&r.X==l.BossX&&r.Y==l.BossY));
 public static void ApplyInfo(byte[] info,uint dungeon){var l=Find(dungeon);if(l==null)return;info[7]=l.Maze;info[8]=l.BossX;info[9]=l.BossY;}
}
public static partial class Packets {
 // 教程房间全部注入 StartMapRooms。53127/53128 在 Packets 的初始表里已有手写条目，
 // 53129/53130（男鬼剑 7115 的后续房间和 Boss 房）一直缺失，导致 IsDungeonSupported(7115)
 // 恒为 false，男鬼剑新建角色一进图就弹"该副本暂不支持进入"。现在统一按教程数据注册。
 private static void LoadTutorialRooms(){foreach(var r in TutorialCatalog.Rooms){StartMapRooms[r.Id]=(r.X,r.Y,r.Monsters.Select(m=>((ushort)m[0],(uint)m[1],(byte)m[2],(byte)m[3],m[5]==255?(byte)0:(byte)m[4],(byte)m[5])).ToArray());}}
}
