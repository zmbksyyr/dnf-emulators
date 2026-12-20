using FreshRoot;
using static System.BitConverter;

internal static class MiangSpawnChecks
{
    public static void Run()
    {
        var cat = MiangCatalog.Current;
        int layouts = 0, cases = 0, chests = 0, altars = 0;
        foreach (var c in cat.CompassesByItemId.Values)
        {
            var def = cat.Dungeons.Dungeons[c.DungeonId];
            var floor = cat.FloorsById[c.Floor];
            void Require(bool ok, string what)
            {
                if (!ok) throw new Exception($"Miang {c.ItemId}: {what}");
            }
            if(!c.Damaged && !c.Special)
            {
                var issued = cat.CreateCompassRaw(c.ItemId,new Random(23));
                Require(issued[137]==Math.Min(def.BaseFollower,def.Altars.Length-cat.Villains(issued).Length),"issue");
                for (int beasts=0;beasts<=def.Altars.Length;beasts++)
                for (int stored=0;stored<=def.BaseFollower;stored++)
                {
                    byte[] raw=(byte[])issued.Clone();
                    Array.Clear(raw,128,8);
                    for(int n=0;n<beasts;n++) raw[128+n]=(byte)(146+n);
                    raw[137]=(byte)stored;
                    int expected=Math.Min(stored,def.Altars.Length-beasts);
                    var state=JadeInventory.AddCompass("{}",0,c.ItemId,raw);
                    var item=JadeInventory.ReadCompassState(state).Single();
                    Require(item.Raw[137]==expected,"bag preserves follower count");
                    var run=new MiangRunState(c,item.Raw,1,"check",123);
                    Require(run.BuildDungeonInfo1926()[9]==expected,"entry count");
                    Require(run.MonsterRoles.Values.Sum(m=>m.Values.Count(v=>v=="follower"))==expected,"spawn count");
                    Require(run.MonsterRoles.Values.Sum(m=>m.Values.Count(v=>v=="villain"))==beasts,"beast count");
                    if(beasts>0)
                    {
                        item.Raw[128]=173;
                        cat.NormalizeCounts(c,item.Raw);
                        Require(item.Raw[137]==expected,"reroll refilled empty altar");
                        var washed=new MiangRunState(c,item.Raw,1,"check",123);
                        Require(washed.MonsterRoles.Values.Sum(m=>m.Values.Count(v=>v=="villain"))==beasts-1 &&
                            washed.MonsterRoles.Values.Sum(m=>m.Values.Count(v=>v=="follower"))==expected,"washed spawns");
                    }
                }
            }
            int roll = 0;
            foreach (var layout in def.Layouts)
            {
                int seed = 0;
                while (new Random(seed).Next(100) != roll) seed++;
                roll += layout.Weight;
                layouts++;
                for (int mode=0; mode<6; mode++)
                {
                    var raw = cat.CreateCompassRaw(c.ItemId,new Random(seed));
                    Array.Clear(raw,128,8);
                    raw[136]=floor.NormalCount;
                    raw[137]=floor.FollowerCount;
                    if (mode == 0) { raw[128]=5; raw[129]=121; }
                    if (mode == 1) GetBytes((ushort)(floor.NormalCount*floor.FollowerCount)).CopyTo(raw,138);
                    if (mode >= 2) raw[128]=(byte)(144+mode);
                    var run = new MiangRunState(c,raw,1,"check",seed);
                    var info=run.BuildDungeonInfo1926();
                    Require(info.Take(8).SequenceEqual(raw.Skip(128).Take(8)) && info[8]==run.NormalCount && info[9]==run.FollowerCount,"wire counts");
                    Require(run.Template.Rooms.Select(r=>r.MapId).SequenceEqual(layout.Maps),"maze");
                    var roles=run.MonsterRoles.Values.SelectMany(x=>x.Values).ToArray();
                    Require(roles.Count(x=>x=="boss")==1,"boss");
                    Require(roles.Count(x=>x=="common")==run.NormalCount && roles.Count(x=>x=="follower")==run.FollowerCount,"counts");
                    bool beast=mode>=2 && !c.Special && !c.Damaged && def.Altars.Length>0;
                    Require(roles.Count(x=>x=="villain")== (beast?1:0),"villain");
                    if (!c.Special && !c.Damaged)
                    {
                        if (mode==1) Require(run.NormalCount>def.BaseNormal,"fusion");
                        else Require(run.NormalCount==def.BaseNormal,"base");
                        if (c.Floor==1) Require((mode==1 || run.NormalCount==21) && run.FollowerCount==0,"floor one");
                    }
                    foreach(var room in run.Template.Rooms)
                    {
                        var map=cat.Dungeons.Maps[room.MapId];
                        var ms=run.RoomMonsters[(uint)room.Index];
                        var packet=Packets.StartMap((uint)room.MapId,12345,null,0,ms,100);
                        Require(ms.Length<=map.EventPos.Length+map.Monsters.Length,"positions");
                        for(int j=0;j<ms.Length;j++)
                        {
                            var m=ms[j];
                            var role=run.MonsterRoles[(uint)room.Index][m.Actor];
                            int pos=19+22*j;
                            Require(packet[pos+13]==m.Type && m.Type!=2 && ToUInt32(packet,pos+8)==m.Code && ToUInt32(packet,pos+17)==100,"spawn");
                            Require((role=="boss")==run.IsBoss(room.Index),"boss location");
                            Require((role=="follower" || role=="villain")==def.Altars.Contains(room.Index),"altar location");
                            if(role=="villain") Require(m.Code==new uint[]{407000676,407000677,407000678,407000683}[mode-2],"beast id");
                            if(role=="chest"){chests++;Require(m.Code is >=407001240 and <=407001255,"chest");}
                            if(m.Type==4) altars++;
                        }
                    }
                    cases++;
                }
            }
            Require(roll==100,"weights");
        }
        Console.WriteLine($"PASS spawn layouts={layouts} cases={cases} chest={chests} altar={altars}");
    }
}
