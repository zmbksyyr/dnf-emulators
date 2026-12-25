using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    public bool AllowsMovement(LocalCharacter character,LocalTownPoint point)
    {
        if(!LocalTownRules.SameArea(LocalTownRules.Point(character),point))return false;
        var snapshot=Current();var key=new AreaKey(point.Town,point.Area);
        if(Position(snapshot,key,character.Level,point.X,point.Y,character))return true;
        // A final hand-in closes admission while the return NPC remains reachable.
        // Retain every other resource condition and signed coordinate bound.
        ushort last=key switch { (82,0)=>6423,(75,0)=>6066,_=>0 };
        return last!=0 && character.Gameplay.Quests.Cleared.GetValueOrDefault(last)>0
            && point.X<=short.MaxValue && point.Y<=short.MaxValue && snapshot.Areas.TryGetValue(key,out var area)
            && area.Permission.Except.SequenceEqual(new ushort[]{last})
            && (area.Permission with {Except=[]}).Allows(character.Level,character)
            && EffectiveMaps(snapshot,area,character).All(path=>snapshot.Maps.ContainsKey(path));
    }
    private enum NpcWarpKind { EpisodeEntry,EpisodeReturn,MiangToObservatory,NormalRaid }
    private sealed record NpcWarp(AreaKey Source,AreaKey Target,TownNpcPlacements.Placement SourceNpc,
        TownNpcPlacements.Placement TargetNpc,LocalTownPoint Destination,NpcWarpKind Kind);
    private static ImmutableArray<NpcWarp> ReadEpisodeNpcWarps(IReadOnlyDictionary<AreaKey,Area> areas,
        IReadOnlyDictionary<string,Map> maps,IReadOnlyDictionary<uint,string>? definitions,Gaps gaps,bool tower=false)
    {
        var outside=new AreaKey(22,4);var episode=new AreaKey(tower?(ushort)75:(ushort)82,0);
        uint originId=tower?353u:352u,arrivalId=tower?100000257u:100000338u;
        if(!areas.ContainsKey(episode))return [];
        try
        {
            if(!areas.ContainsKey(outside) || definitions is null || !definitions.TryGetValue(originId,out string? source)
                || !definitions.TryGetValue(arrivalId,out string? target))throw new InvalidDataException("Episode NPC scripts are unavailable");
            Role(source,arrivalId,tower);Role(target,originId,false);
            string data=LocalGameplayResourceText.Section(source,"npc role data");
            var prefix=Regex.Match(data,@"\A\s*`\[move town\]`",RegexOptions.CultureInvariant);
            if(!prefix.Success)throw new InvalidDataException("Episode NPC role is not move-town");
            data=data[prefix.Length..];
            (string,int[])[] stages=tower
                ?[("in progress quest",[6061]),("open quest",[6061,6062,6063,6064,6065]),("close quest",[6066])]
                :[("in progress quest",[6420]),("open quest",[6420,6421,6422]),("close quest",[6423])];
            foreach(var (tag,expected) in stages)
                if(!LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(data,tag)).SequenceEqual(expected))
                    throw new InvalidDataException("Episode NPC quest conditions differ from supported resource");
            string remaining=Regex.Replace(data,@"\[(in progress quest|open quest|close quest)\].*?\[/\1\]","",RegexOptions.Singleline|RegexOptions.CultureInvariant);
            if(!string.IsNullOrWhiteSpace(remaining) || LocalGameplayResourceText.Section(target,"npc role data").Length!=0)
                throw new InvalidDataException("Episode NPC has an unsupported additional role condition");
            var a=Placement(outside,originId);var b=Placement(episode,arrivalId);
            if(a.Y>short.MaxValue-30 || b.Y>short.MaxValue-30)throw new InvalidDataException("Episode NPC arrival exceeds coordinate capacity");
            return [new(outside,episode,a,b,new(episode.Town,0,b.X,(ushort)(b.Y+30),5),NpcWarpKind.EpisodeEntry),
                new(episode,outside,b,a,new(22,4,a.X,(ushort)(a.Y+30),5),NpcWarpKind.EpisodeReturn)];
            void Role(string text,uint destination,bool shop)
            {
                string body=LocalGameplayResourceText.Section(text,"role");
                string expected=shop?@"`\[item shop\]`\s+244\s+":"";
                if(!Regex.IsMatch(body,@"\A\s*"+expected+@"`\[move town\]`\s+"+destination+@"\s*\z",RegexOptions.CultureInvariant))
                    throw new InvalidDataException("Episode NPC move-town target differs from the supported pair");
            }
            TownNpcPlacements.Placement Placement(AreaKey key,uint id)
            {
                if(!maps.TryGetValue(areas[key].Path,out var map))throw new InvalidDataException("Episode NPC base map is unavailable");
                var rows=map.Npcs.Where(n=>n.Id==id).ToArray();
                return rows.Length==1?rows[0]:throw new InvalidDataException("Episode NPC requires one unconditional base-map placement");
            }
        }
        catch(InvalidDataException ex)
        {gaps.Add(episode,$"npc/{originId}+{arrivalId}",ex.Message+"; NPC transfer stays closed");return [];}
    }
    public bool AllowsNpcWarp(LocalCharacter character,LocalTownPoint from,LocalTownPoint to,uint targetNpcId)
    {
        var snapshot=Current();
        var warp=snapshot.NpcWarps.SingleOrDefault(w=>w.TargetNpc.Id==targetNpcId && w.Source==new AreaKey(from.Town,from.Area));
        // Both island NPCs stand at Y=212. Native C36 returns to Y=254,
        // while the resource-derived destination is Y=242.
        bool nativeReturn=warp is {Kind:NpcWarpKind.EpisodeReturn,Destination:{Town:22,Area:4,Y:242,Direction:5}}
            && to==(warp.Destination with {Y=254})
            && (warp.Source,warp.SourceNpc,warp.TargetNpc) is
                ((82,0),{Id:100000338,X:383,Y:210},{Id:352,X:657,Y:212}) or
                ((75,0),{Id:100000257,X:524,Y:208},{Id:353,X:911,Y:212});
        // The island's Erica menu sends 524/148 in C36. The event NPC itself
        // stands at 524/208. Preserve the resource-derived 524/238 route too.
        bool ericaEntry=warp is {Kind:NpcWarpKind.EpisodeEntry,SourceNpc:{Id:353,X:911,Y:212},
                TargetNpc:{Id:100000257,X:524,Y:208}}
            && warp.Source==new AreaKey(22,4) && warp.Destination==new LocalTownPoint(75,0,524,238,5)
            && to==new LocalTownPoint(75,0,524,148,5);
        if(warp is null || (to!=warp.Destination && !nativeReturn && !ericaEntry && !IsNormalRaidReturn(warp,to))
            || from.Direction>7 || from.X>short.MaxValue || from.Y>short.MaxValue
            || character.Town!=from.Town || character.Area!=from.Area
            || !Position(snapshot,warp.Target,character.Level,to.X,to.Y,character))return false;
        bool Cleared(ushort id)=>character.Gameplay.Quests.Cleared.GetValueOrDefault(id)>0;
        bool Started(ushort id)=>Cleared(id) || character.Gameplay.Quests.Active.ContainsKey(id);
        if(warp.Kind==NpcWarpKind.NormalRaid)
        {
            // 天界支援兵由 8681 完成后显示。亚瑟的前置取自 118/0 的 need quest or。
            if(!Position(snapshot,warp.Source,character.Level,from.X,from.Y,character)
                ||warp.SourceNpc.Id==400000040&&!Cleared(8681))return false;
        }
        else if(warp.Kind==NpcWarpKind.MiangToObservatory)
        {
            if(!Position(snapshot,warp.Source,character.Level,from.X,from.Y,character)
                || !Road(snapshot,warp.Source,warp.Target,character.Level,character))return false;
        }
        else if(warp.Kind==NpcWarpKind.EpisodeEntry)
        {
            bool tower=warp.Target.Town==75;
            if(!Position(snapshot,warp.Source,character.Level,from.X,from.Y,character)
                || (tower?!Started(6061)||Cleared(6066):!Started(6420)||Cleared(6423)))return false;
        }
        else if(character.Level<95 || (warp.Source.Town==75?!Started(6061)&&!Cleared(6066):!Started(6420)&&!Cleared(6423)))return false;
        // After the final quest the episode area no longer admits entry. Its explicitly
        // declared return NPC remains usable to leave the persisted scene.
        return Present(warp.Source,warp.SourceNpc) && Present(warp.Target,warp.TargetNpc);
        bool Present(AreaKey key,TownNpcPlacements.Placement npc)=>snapshot.Areas.TryGetValue(key,out var area)
            && EffectiveMaps(snapshot,area,character).All(path=>snapshot.Maps.TryGetValue(path,out var map)
                && map.Npcs.Contains(npc));
    }
}
