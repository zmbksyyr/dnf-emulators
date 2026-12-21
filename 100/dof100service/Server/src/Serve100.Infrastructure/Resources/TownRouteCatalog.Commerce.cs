using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    // Commerce and roads share the permission parser, phase order and phase-exempt
    // scenes. This directory owns immutable resource facts, never online state.
    internal sealed class CommerceScenes
    {
        private readonly Dictionary<AreaKey,Area> _areas=[];
        private readonly Dictionary<ushort,ImmutableArray<PhaseRule>> _phases=[];
        private readonly Dictionary<string,ImmutableHashSet<uint>> _maps=new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,string> _importHashes=new(StringComparer.OrdinalIgnoreCase);
        internal string? ImportedResourceHash(string path)=>_importHashes.GetValueOrDefault(path);
        private readonly Gaps _gaps=new();
        public int TownCount=>_phases.Count;
        public int AreaCount=>_areas.Count;
        public ImmutableArray<TownRoutingGap> Gaps=>_gaps.Freeze();
        public IEnumerable<uint> Npcs=>_maps.Values.SelectMany(ids=>ids).Distinct();
        public bool HasNpc(LocalCharacter character,uint npc)
        {
            var key=new AreaKey(character.Town,character.Area);
            if(npc==0 || !_areas.TryGetValue(key,out var area) || !area.Permission.Allows(character.Level,character))return false;
            var rules=_phases[key.Town];
            if(!PhaseExempt(key) && rules.Any(rule=>rule.Kind is not ("completed quest" or "by event" or "depend townarea event")))return false;
            string Variant(int index)=>index<0 || area.Phases.IsEmpty?area.Path:index<area.Phases.Length?area.Phases[index]:"";
            IEnumerable<string> maps;
            if(PhaseExempt(key))maps=[area.Path];
            else if(CompletedPhase(rules,character) is {} phase)maps=[Variant(phase)];
            // Mode4 first requires a town/area event entry (04F4C737..75B).
            // This host has no NOTI589 publisher. Mode3 is different: a missing
            // town event can match zero, so retain its conservative intersection.
            else maps=rules.Where(rule=>rule.Kind=="by event").Select(rule=>Variant(rule.Index)).Prepend(area.Path);
            return maps.Distinct(StringComparer.OrdinalIgnoreCase).All(path=>_maps.TryGetValue(path,out var ids)&&ids.Contains(npc));
        }
        public static CommerceScenes Read(CommerceResourceTexts resources)
        {
            var result=new CommerceScenes();var towns=resources.Index("town");
            if(towns.Count>MaximumTowns)throw new InvalidDataException("Commerce town index exceeds its capacity");
            foreach(var (id,path) in towns.OrderBy(row=>row.Key))
            {
                if(id is <0 or >byte.MaxValue)throw new InvalidDataException("Commerce town ID exceeds native range");
                ushort town=(ushort)id;string text=resources.Text(path);Bounded(text);
                result._phases.Add(town,ReadPhases(text,new(town,0),path,result._gaps));
                var blocks=Blocks(text,"area");
                if(blocks.Count>256 || BareTagCount(text,"area")!=blocks.Count || BareTagCount(text,"/area")!=blocks.Count)
                    throw new InvalidDataException("Commerce town areas have invalid boundaries or capacity");
                foreach(System.Text.RegularExpressions.Match block in blocks)
                {
                    string body=block.Groups[1].Value;var header=Match(body,@"\A\s*(\d+)\s+`([^`]+\.map)`");
                    if(!header.Success || Number(header.Groups[1].Value)>byte.MaxValue)throw new InvalidDataException("Commerce area header is invalid");
                    var key=new AreaKey(town,(ushort)Number(header.Groups[1].Value));string map=Path(header.Groups[2].Value,"map",".map");
                    var permissions=Blocks(body,"permission");
                    var permission=ReadPermission(permissions.Count==1?permissions[0].Groups[1].Value:"",false,
                        reason=>result._gaps.Add(key,path,reason),key==new AreaKey(82,0));
                    if(permissions.Count>1 || BareTagCount(body,"permission")!=permissions.Count || BareTagCount(body,"/permission")!=permissions.Count)
                        permission=permission with {Blocked=true};
                    var variants=Blocks(body,"phase");
                    if(variants.Count>1 || BareTagCount(body,"phase")!=variants.Count || BareTagCount(body,"/phase")!=variants.Count)
                        permission=permission with {Blocked=true};
                    var phases=variants.Count==1?Matches(variants[0].Groups[1].Value,@"`([^`]+\.map)`").Select(m=>Path(m.Groups[1].Value,"map",".map")).ToImmutableArray():[];
                    if(phases.Length>256 || !result._areas.TryAdd(key,new(key,map,permission,phases,null,null)))
                        throw new InvalidDataException("Commerce area is duplicated or exceeds phase capacity");
                    foreach(string mapPath in phases.Prepend(map).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if(result._maps.ContainsKey(mapPath))continue;
                        if(result._maps.Count>=MaximumMaps)throw new InvalidDataException("Commerce map directory exceeds capacity");
                        string? script=resources.OptionalText(mapPath);
                        if(script is null){result._gaps.Add(key,mapPath,"Map is unavailable; NPC placement stays closed");continue;}
                        var placements=TownNpcPlacements.Read(script);
                        ImmutableArray<uint> signedY=[];
                        bool seriaImport=key==Home&&mapPath.Equals(TownNpcPlacements.SeriaRoomMap,StringComparison.OrdinalIgnoreCase)
                            ||TownNpcPlacements.IsSeriaTownImport(mapPath,script);
                        if(seriaImport)
                        {
                            try
                            {
                                var imported=TownNpcPlacements.ReadSeriaCommerce(mapPath,script,resources.Hash(mapPath),dependency=>
                                {
                                    string? importedText=resources.OptionalText(dependency);
                                    return importedText is null?null:(importedText,resources.Hash(dependency));
                                });
                                placements=imported.Npcs;signedY=imported.SignedYActors;
                                result._importHashes[mapPath]=imported.ResourceHash;
                            }
                            catch(InvalidDataException ex){placements=[];result._gaps.Add(key,mapPath,ex.Message);}
                            catch(FileNotFoundException ex){placements=[];result._gaps.Add(key,mapPath,ex.Message);}
                        }
                        result._maps.Add(mapPath,placements.Select(row=>row.Id).Concat(signedY).ToImmutableHashSet());
                        if(placements.IsEmpty && signedY.IsEmpty && BareTagCount(script,"NPC")>0)
                            result._gaps.Add(key,mapPath,"No supported unconditional NPC placement");
                        if(!seriaImport&&BareTagCount(script,"import script")>0)
                            result._gaps.Add(key,mapPath,"Imported NPC placements require their own resolved resource; only explicit local placements are admitted");
                    }
                }
            }
            return result;
        }
    }
}
