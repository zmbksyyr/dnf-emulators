using System.Collections;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json.Serialization;
using PvfLib;

namespace Dnf100.Multiplayer.Raids;

internal readonly record struct NativeRaidCell(byte X,byte Y);
internal sealed record NativeRaidActorSource(uint Definition,uint Template,byte Level,byte Type,bool Attached,
    byte AttachmentIndex,uint Team,bool CountsForClear);
internal sealed record NativeRaidRoomSource(NativeRaidCell Cell,int Map,string Resource,byte Doors,bool Boss,
    ImmutableArray<NativeRaidActorSource> Actors,int PassiveObjects,int AiCharacters,
    [property:JsonIgnore]NativeDungeonRoom Canonical)
{
    internal ImmutableArray<int> OzmaPortals {get;init;}=[];
    internal ImmutableArray<uint> PassiveCodes {get;init;}=[];
    internal static bool Adjacent(NativeRaidRoomSource from,NativeRaidRoomSource to)
    {
        var (exit,entry)=(to.Cell.X-from.Cell.X,to.Cell.Y-from.Cell.Y) switch
        {(1,0)=>(1,4),(-1,0)=>(4,1),(0,1)=>(8,2),(0,-1)=>(2,8),_=>(0,0)};
        return (from.Doors&exit)!=0&&(to.Doors&entry)!=0;
    }
}
internal sealed record NativeRaidWarp(NativeRaidCell From,NativeRaidCell To);
internal sealed record OzmaChariotPassage(int Map,TimeSpan Duration);
internal readonly record struct NativeRaidSpawnPoint100(int X,int Y,int Z);
internal sealed record NativeRaidBossPlacement100(NativeRaidCell Entrance,NativeRaidCell Room,ImmutableArray<int> BossMaps);
internal sealed record NativeRaidRandomBoss100(ImmutableArray<int> Templates,ImmutableArray<NativeRaidBossPlacement100> Placements,byte Level);
internal sealed record NativeRaidBossSelection100(NativeRaidCell Entrance,NativeRaidCell Room,int Map,int Template)
{
    internal const uint Definition=10_000;
    internal const byte Type=3;
}
internal sealed record NativeRaidLayout(int Dungeon,int Maze,NativeRaidCell Entrance,NativeRaidCell Boss,
    ImmutableArray<NativeRaidRoomSource> Rooms,ImmutableArray<NativeRaidWarp> Warps,
    [property:JsonIgnore]ImmutableArray<byte> Information)
{
    internal bool IsOzmaHub=>Rooms.Any(room=>!room.OzmaPortals.IsEmpty);
    internal int? CoinLimit {get;init;}
    internal bool IndividualMapMovement {get;init;}
    internal OzmaChariotPassage? Chariot {get;init;}
    internal NativeRaidRandomBoss100? RandomBoss {get;init;}
    internal NativeRaidBossSelection100? SelectedBoss {get;init;}

    internal NativeRaidLayout SelectRandomBoss(Func<int,int> choose)
    {
        if(RandomBoss is null||SelectedBoss is not null)return this;
        if(RandomBoss.Templates is not [var template]||RandomBoss.Placements.IsEmpty)
            throw new InvalidDataException($"Raid dungeon {Dungeon} has no single authored random boss");
        var placement=RandomBoss.Placements[choose(RandomBoss.Placements.Length)];
        var targets=Rooms.ToDictionary(room=>room.Cell);
        var visited=new HashSet<NativeRaidCell>{placement.Entrance};
        var pending=new Queue<NativeRaidCell>();
        pending.Enqueue(placement.Entrance);
        while(pending.TryDequeue(out var cell))
            foreach(var map in Rooms.Where(map=>NativeRaidRoomSource.Adjacent(targets[cell],map)))
                if(visited.Add(map.Cell))pending.Enqueue(map.Cell);
        var selected=targets[placement.Room];
        if(!visited.Contains(placement.Room)||!placement.BossMaps.Contains(selected.Map))
            throw new InvalidDataException($"Raid dungeon {Dungeon} has an unreachable random boss position");
        var choice=new NativeRaidBossSelection100(placement.Entrance,placement.Room,selected.Map,template);
        var information=Information.SetItem(8,placement.Room.X).SetItem(9,placement.Room.Y);
        var rooms=Rooms.Select(room=>room.Cell==placement.Room?AddRaidBoss(room,choice,RandomBoss.Level):room with{Boss=false}).ToImmutableArray();
        return this with{Entrance=placement.Entrance,Boss=placement.Room,Rooms=rooms,
            Information=information,SelectedBoss=choice};
    }

    private static NativeRaidRoomSource AddRaidBoss(NativeRaidRoomSource room,NativeRaidBossSelection100 choice,byte level)
    {
        if(room.AiCharacters!=0||room.Actors.Length!=room.Canonical.Actors.Length)
            throw new InvalidDataException("A random boss cannot share the projected AI actor rows");
        ushort id=Enumerable.Range(1,room.Canonical.Actors.Length+1).Select(value=>(ushort)value)
            .First(value=>room.Canonical.Actors.All(actor=>actor.NativeId!=value));
        uint template=checked((uint)choice.Template);
        var actor=new NativeRaidActorSource(NativeRaidBossSelection100.Definition,template,level,NativeRaidBossSelection100.Type,false,0,100,true);
        return room with{Boss=true,Actors=room.Actors.Add(actor),Canonical=room.Canonical.WithRaidBoss(id,template,level)};
    }
}

// Raid areas own their admission. Compile their indexed rooms with the CN100
// helper's original maze, actor and object builders without calling its town
// entrance or creating any player session.
internal sealed class NativeRaidRoomCompiler
{
    private const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    private readonly ConstructorInfo createSource;
    private readonly MethodInfo freeze,readRoom,createMapBody,writeMapBody,createInfoBody,writeInfoBody,readMapSelection;
    private readonly FieldInfo doors;

    internal NativeRaidRoomCompiler()
    {
        var assembly=Assembly.Load("DfoServer");
        var admission=assembly.GetType("DfoServer.Game.Dungeon.Client100DungeonAdmission",true)!;
        var maze=assembly.GetType("DfoServer.Game.Dungeon.Client100NormalMazeDefinition",true)!;
        createSource=admission.GetConstructors(Flags).Single(ctor=>ctor.GetParameters().Take(5).Select(p=>p.ParameterType)
            .SequenceEqual(new[]{typeof(CnDungeonDefinition),typeof(CnDungeonMaze),typeof(ImmutableDictionary<int,CnMapDefinition>),
                typeof(ImmutableDictionary<int,CnMonsterDefinition>),typeof(CnWorldDocument)}));
        freeze=maze.GetMethods(Flags).Single(method=>method.IsStatic&&method.ReturnType==maze&&method.GetParameters() is
            [var first,{ParameterType:{ } pick},{ParameterType:{ } group},_]&&first.ParameterType==admission&&
            pick==typeof(Func<int,int>)&&group==typeof(Func<int,int>));
        readRoom=maze.GetMethods(Flags).Single(method=>!method.IsStatic&&method.ReturnType.Name=="Client100RoomDefinition"&&
            method.GetParameters().Select(p=>p.ParameterType).SequenceEqual(new[]{typeof(int),typeof(int)}));
        var body=assembly.GetType("DfoServer.Network.Builders.Client100StartMapBody",true)!;
        var projection=assembly.GetTypes().Single(type=>type.Name=="Client100NormalProjection");
        createMapBody=projection.GetMethods(Flags).Single(method=>method.IsStatic&&method.ReturnType==body&&method.GetParameters()
            .Select(p=>p.ParameterType).SequenceEqual(new[]{readRoom.ReturnType,typeof(uint),typeof(bool),typeof(IReadOnlyCollection<ushort>)}));
        var writer=assembly.GetType("DfoServer.Network.Builders.Client100DungeonEntryBodyBuilder",true)!;
        writeMapBody=writer.GetMethods(Flags).Single(method=>method.IsStatic&&method.ReturnType==typeof(byte[])&&
            method.GetParameters().Select(p=>p.ParameterType).SequenceEqual(new[]{body}));
        var info=assembly.GetType("DfoServer.Network.Builders.Client100DungeonInfoBody",true)!;
        createInfoBody=projection.GetMethods(Flags).Single(method=>method.IsStatic&&method.ReturnType==info&&method.GetParameters()
            .Select(p=>p.ParameterType).SequenceEqual(new[]{maze,typeof(byte),typeof(ushort)}));
        writeInfoBody=writer.GetMethods(Flags).Single(method=>method.IsStatic&&method.ReturnType==typeof(byte[])&&
            method.GetParameters().Select(p=>p.ParameterType).SequenceEqual(new[]{info}));
        doors=maze.GetField("passageMasks",Flags)??throw new MissingFieldException(maze.Name,"passageMasks");
        readMapSelection=typeof(Cn20210930WorldResourceReader).GetMethods(Flags).Single(method=>method.IsStatic&&
            method.ReturnType==typeof(ImmutableArray<CnMazeMapSelection>)&&
            method.GetParameters().Select(p=>p.ParameterType).SequenceEqual(new[]{typeof(ImmutableArray<CnWorldToken>),typeof(List<CnWorldIssue>)}));
    }

    // Sirocco writes one maze with top-level fields. The normal reader expects
    // a [maze info] wrapper. Keep the original coordinates and candidates.
    internal CnDungeonMaze ReadFlatMaze(Cn20210930WorldResourceReader reader,CnDungeonDefinition dungeon,out NativeRaidRandomBoss100? randomBoss)
    {
        var fields=dungeon.Document.Fields;
        var table=fields.Single(field=>field.Tag=="[map specification]");
        var issues=new List<CnWorldIssue>();
        var choices=(ImmutableArray<CnMazeMapSelection>)readMapSelection.Invoke(null,[table.Values,issues])!;
        var size=Numbers("[size]");var start=Numbers("[start map]");var boss=Numbers("[boss map]");
        var pattern=fields.Single(field=>field.Tag=="[greed]");
        string greed=pattern.Values is [{Type:6,Reference:{} text}]?text:throw new InvalidDataException("Raid maze lacks a valid greed table");
        if(issues.Count>0||size is not [>0,>0]||start.Length!=2||boss.Length!=2||choices.IsEmpty||
           choices.Select(row=>(row.X,row.Y)).Distinct().Count()!=choices.Length||
           choices.Any(row=>row.X<0||row.Y<0||row.X>=size[0]||row.Y>=size[1]))
            throw new InvalidDataException($"Invalid flat raid maze for {dungeon.Document.Source.Path}");
        var exact=choices.Where(row=>row.Candidates.Length==1).Select(row=>
            new CnMazeMap(row.Kind,row.X,row.Y,row.Candidates[0].MapId,row.ByteOffset)).ToImmutableArray();
        var random=fields.Select((field,index)=>(field,index)).Where(row=>row.field.Tag=="[random boss map]").ToArray();
        randomBoss=null;
        if(random is [(var opening,var from)])
        {
            int stop=Array.FindIndex(fields.ToArray(),from+1,field=>field.Tag=="[/random boss map]");
            if(stop<=from)throw new InvalidDataException($"Unclosed random boss layout at {opening.ByteOffset}");
            var scope=fields[(from+1)..stop];
            var templates=Numbers("[boss index]",scope);
            var coordinates=Numbers("[coordinates]",scope);
            if(templates.IsEmpty||templates.Any(template=>template<=0)||coordinates.IsEmpty||coordinates.Length%4!=0||
               Numbers("[basis level]") is not [>0 and <=byte.MaxValue] levels)
                throw new InvalidDataException("Invalid Sirocco random boss source");
            foreach(int template in templates)reader.ReadMonster(template);
            var placements=coordinates.Chunk(4).Select(row=>{
                // Native 2.2 publishes the first two values as the entry and
                // the next two as the selected boss cell.
                var entry=choices.SingleOrDefault(choice=>choice.X==row[0]&&choice.Y==row[1]);
                var destination=choices.SingleOrDefault(choice=>choice.X==row[2]&&choice.Y==row[3]);
                if(entry is null||destination is null||row.Any(value=>value is <0 or >byte.MaxValue))
                    throw new InvalidDataException($"Sirocco random boss coordinates are unsupported for {dungeon.Document.Source.ResourceId}: {string.Join(',',row)}");
                return new NativeRaidBossPlacement100(new((byte)row[0],(byte)row[1]),new((byte)row[2],(byte)row[3]),
                    destination.Candidates.Select(candidate=>candidate.MapId).ToImmutableArray());
            }).ToImmutableArray();
            randomBoss=new(templates,placements,checked((byte)levels[0]));
            boss=[placements[0].Room.X,placements[0].Room.Y];
            start=[placements[0].Entrance.X,placements[0].Entrance.Y];
            var initial=fields.Single(field=>field.Tag=="[start map]");
            var authored=fields.Single(field=>field.Tag=="[boss map]");
            fields=fields.SetItem(fields.IndexOf(initial),initial with
                {Values=[initial.Values[0] with{Value=start[0]},initial.Values[1] with{Value=start[1]}]});
            fields=fields.SetItem(fields.IndexOf(authored),authored with
                {Values=[authored.Values[0] with{Value=boss[0]},authored.Values[1] with{Value=boss[1]}]});
        }
        else if(random.Length!=0)throw new InvalidDataException("Sirocco raid repeats its random boss placement");
        return new(0,table.ByteOffset,dungeon.Document.Source.PayloadBytes,size,greed,exact,start,boss,[],fields,[]){MapSelections=choices};

        ImmutableArray<int> Numbers(string name,ImmutableArray<CnWorldField> scope=default)
        {
            var values=(scope.IsDefault?fields:scope).Single(field=>field.Tag==name).Values;
            if(values.Any(value=>value.Type!=0))throw new InvalidDataException("Raid maze contains a non-numeric position");
            return values.Select(value=>value.Value).ToImmutableArray();
        }
    }

    internal NativeRaidLayout Compile(Cn20210930WorldResourceReader reader,CnDungeonDefinition dungeon,CnDungeonMaze maze,
        bool preserveExternalWarpOperands=false,bool requireCountedBoss=true)
    {
        int id=dungeon.Document.Source.ResourceId??throw new InvalidDataException("Raid dungeon needs an indexed identity");
        if(!maze.QuestConnection.IsEmpty||maze.Size is not [>0 and <=byte.MaxValue,>0 and <=byte.MaxValue])
            throw new InvalidDataException($"Raid dungeon {id} lacks an ordinary raid geometry");
        // The native census keeps the last authored pool for each map kind and grid cell.
        var pools=maze.MapSelections.GroupBy(row=>(row.Kind,row.X,row.Y)).Select(group=>group.Last());
        var maps=pools.SelectMany(row=>row.Candidates).Select(row=>row.MapId).Distinct()
            .ToImmutableDictionary(map=>map,reader.ReadMap);
        var monsters=maps.Values.SelectMany(map=>map.Monsters).Select(monster=>monster.MonsterId).Distinct()
            .ToImmutableDictionary(monster=>monster,reader.ReadMonster);
        var args=createSource.GetParameters().Select(parameter=>parameter.HasDefaultValue?parameter.DefaultValue:null).ToArray();
        if(dungeon.BasisLevel is null)
        {
            // In Ozma the level field follows the maze, outside the part
            // projected into the stock reader's header properties.
            if(dungeon.Document.Fields.Single(field=>field.Tag=="[basis level]").Values is not [{Type:0,Value:>0} level])
                throw new InvalidDataException($"Raid dungeon {id} has no authored basis level");
            dungeon=dungeon with{BasisLevel=level.Value};
        }
        args[0]=dungeon;args[1]=maze;args[2]=maps;args[3]=monsters;
        try
        {
            var source=createSource.Invoke(args);
            var native=freeze.Invoke(null,[source,(Func<int,int>)(_=>0),(Func<int,int>)(_=>0),null])!;
            var masks=(ImmutableArray<byte>)doors.GetValue(native)!;
            var entry=new NativeRaidCell(Get<byte>(native,"StartX"),Get<byte>(native,"StartY"));
            var boss=new NativeRaidCell(Get<byte>(native,"BossX"),Get<byte>(native,"BossY"));
            var rooms=Rows(native,"Rooms").Select(room=>{
                var cell=new NativeRaidCell(Get<byte>(room,"GridX"),Get<byte>(room,"GridY"));
                int map=Get<int>(room,"MapId");
                var definition=readRoom.Invoke(native,[(int)cell.X,(int)cell.Y])!;
                var actors=Rows(definition,"Actors").Select(actor=>new NativeRaidActorSource(Get<uint>(actor,"DefinitionIndex"),
                    Get<uint>(actor,"Code"),Get<byte>(actor,"Level"),Get<byte>(actor,"ActorType"),Get<byte>(actor,"AttachedFlag")!=0,
                    unchecked((byte)Get<sbyte>(actor,"AttachmentIndex")),Get<uint>(actor,"Team"),Get<bool>(actor,"CanCountForClear"))).ToImmutableArray();
                int ai=Rows(definition,"AiCharacters").Count();
                var packetBody=createMapBody.Invoke(null,[definition,1u,false,Array.Empty<ushort>()]);
                var canonical=new NativeDungeonRoom((byte[])writeMapBody.Invoke(null,[packetBody])!);
                if(canonical.Map!=map||canonical.X!=cell.X||canonical.Y!=cell.Y||canonical.Actors.Length!=actors.Length+ai||
                   !canonical.Actors.Take(actors.Length).Select(row=>(row.Definition,row.Code,row.Level,row.Type,row.Attached,row.AttachmentIndex))
                    .SequenceEqual(actors.Select(row=>(row.Definition,row.Template,row.Level,row.Type,row.Attached,row.AttachmentIndex))))
                    throw new InvalidDataException($"Native room projection changed the authored roster for {map}");
                var passiveCodes=Rows(definition,"OrdinaryPassiveObjects").Select(row=>Get<uint>(row,"Code")).ToImmutableArray();
                return new NativeRaidRoomSource(cell,map,maps[map].Document.Source.Path,masks[cell.X+cell.Y*maze.Size[0]],
                    cell==boss,actors,passiveCodes.Length,ai,canonical){PassiveCodes=passiveCodes};
            }).ToImmutableArray();
            var warps=ReadWarps(maze.RawFields,rooms,preserveExternalWarpOperands);
            if(!rooms.Any(room=>room.Cell==entry)||rooms.Count(room=>room.Boss)!=1||
               requireCountedBoss&&!rooms.Single(room=>room.Boss).Actors.Any(actor=>actor.CountsForClear))
                throw new InvalidDataException($"Raid dungeon {id} has no compiled boss objective");
            byte difficulty=checked((byte)(dungeon.DesignatedDifficulty??0));
            var info=createInfoBody.Invoke(null,[native,difficulty,(ushort)0]);
            var information=(byte[])writeInfoBody.Invoke(null,[info])!;
            if(information.Length<10||BinaryPrimitives.ReadUInt32LittleEndian(information)!=id||information[4]!=difficulty||
               information[7]!=maze.Ordinal||information[8]!=boss.X||information[9]!=boss.Y)
                throw new InvalidDataException($"Native raid selection changed the dungeon or boss cell for {id}");
            return new(id,maze.Ordinal,entry,boss,rooms,warps,information.ToImmutableArray()){
                IndividualMapMovement=dungeon.Document.Fields.LastOrDefault(field=>field.Tag=="[individual map movement]")?.Values is [{Type:0,Value:1}]};
        }
        catch(TargetInvocationException error)
        { throw new InvalidDataException($"Could not compile raid dungeon {id} from its native room source",error.InnerException??error); }
    }

    private static ImmutableArray<NativeRaidWarp> ReadWarps(ImmutableArray<CnWorldField> fields,ImmutableArray<NativeRaidRoomSource> rooms,
        bool preserveExternalOperands)
    {
        int start=-1,end=-1;
        for(int i=0;i<fields.Length;i++)
        {
            if(fields[i].Tag=="[warp map condition]")start=start<0?i:throw new InvalidDataException("Repeated raid warp source");
            if(fields[i].Tag=="[/warp map condition]")end=end<0?i:throw new InvalidDataException("Repeated raid warp closure");
        }
        if(start<0&&end<0)return [];
        if(start<0||end<=start||(end-start)%2==0)throw new InvalidDataException("Malformed raid warp rows");
        var result=ImmutableArray.CreateBuilder<NativeRaidWarp>();
        for(int i=start+1;i<end;i+=2)
        {
            var from=Cell(fields[i],"[source grid pos]");var to=Cell(fields[i+1],"[dest grid pos]");
            if(!preserveExternalOperands&&(!rooms.Any(room=>room.Cell==from)||!rooms.Any(room=>room.Cell==to)))
                throw new InvalidDataException("Raid warp points outside the compiled geometry");
            result.Add(new(from,to));
        }
        return result.ToImmutable();

        static NativeRaidCell Cell(CnWorldField row,string tag)=>row.Tag==tag&&row.Values is [{Type:0} x,{Type:0} y]
            ?new(checked((byte)x.Value),checked((byte)y.Value)):throw new InvalidDataException("Invalid raid warp coordinate");
    }

    private static object Property(object row,string name)=>row.GetType().GetProperty(name,Flags)!.GetValue(row)!;
    private static T Get<T>(object row,string name)=>(T)Convert.ChangeType(Property(row,name),typeof(T));
    private static IEnumerable<object> Rows(object row,string name)=>((IEnumerable)Property(row,name)).Cast<object>();
}
