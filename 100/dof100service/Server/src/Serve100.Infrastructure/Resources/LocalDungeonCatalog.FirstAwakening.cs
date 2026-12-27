using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private LocalDungeonDefinition FirstAwakeningTransfer(LocalDungeonDefinition definition,ResourceIndex maps)
    {
        var room=definition.Rooms.SingleOrDefault(r=>r.MapId==57792);
        if(room is null)return definition;
        // Read the linked ACT and the class-specific movies from this PVF.
        // The map graph and actor sequence below define the supported transfer.
        var sources=new List<string>{maps.Entries[57792],maps.Entries[53663],maps.Entries[53545]};
        string ActionText(uint map)
        {
            string path=maps.Entries[map];
            string script=Section(resources.ReadText(path,Budget),"basic action").Trim().Trim('`').Replace('\\','/');
            string action=path[..(path.LastIndexOf('/')+1)]+script;
            sources.Add(action);
            return resources.ReadText(action,Budget);
        }
        string entry=ActionText(57792),transit=ActionText(53663);
        var destination=Numbers(Block(transit,"MOVE MAP"));
        if(destination.Length<2||destination[0]!=3||destination[1]!=1)
            throw new InvalidDataException("First-awakening ACT destination differs from the dungeon graph");
        var movies=resources.ReadIndex("cinematic",Budget);
        var movieIds=Matches(entry,@"^\[CINEMATIC\]\s+(\d+)").Select(m=>Number(m.Groups[1].Value)).Distinct().ToArray();
        if(movieIds.Length<2)throw new InvalidDataException("First-awakening ACT has no class transition");
        foreach(long id in movieIds)
        {
            string path=movies.Entries[id];
            sources.Add(path);
            if(id!=movieIds[0]&&!resources.ReadText(path,Budget).Contains("[CHANGE MAP]",StringComparison.Ordinal))
                throw new InvalidDataException("First-awakening class movie has no layer transition");
        }
        if(!room.MapAliases.SetEquals([53663])||room.CinematicLayer is not null
            ||!room.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{65455,65456,63821,65455})
            ||!definition.Rooms.Any(r=>r.X==3&&r.Y==1&&r.MapId==53545))
            throw new InvalidDataException("First-awakening transit graph differs from its scripts");
        string layerText=resources.ReadText(maps.Entries[53663],Budget);
        if(!string.IsNullOrWhiteSpace(Block(layerText,"monster",optional:true))
            ||!string.IsNullOrWhiteSpace(Block(layerText,"ai character",optional:true)))
            throw new InvalidDataException("First-awakening transit layer must contain no combat actors");
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',sources.Select(s=>s+":"+resources.Probe(s).Sha256)))));
        var layer=new LocalDungeonRoom(room.X,room.Y,53663,[],0)
            {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
        var projected=room with {CinematicLayer=layer,MapAliases=room.MapAliases.Remove(53663),ScriptTransfer=new(3,1,53545,hash,[0,1,3])};
        return definition with {Rooms=definition.Rooms.Select(r=>r==room?projected:r).ToImmutableArray(),
            ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(definition.ResourceHash+"\n"+hash)))};
    }
}
