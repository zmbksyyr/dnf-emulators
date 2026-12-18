using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class CertifiedDungeon3
{
    internal sealed record Actor(uint Definition,uint Code,byte Type,bool Attached,byte AttachmentIndex);
    internal sealed record Room(byte X,byte Y,uint Map,bool Boss,bool Validated,byte Doors,Actor[] NativeActors,int RequiredActors)
    {
        internal IReadOnlySet<uint>? RequiredDefinitions {get;init;}
        internal bool Requires(NativeDungeonRoom.Actor actor)=>RequiredDefinitions?.Contains(actor.Definition)??actor.Definition<RequiredActors;
    }
    internal sealed record Layout(byte Id,byte StartX,byte StartY,Dictionary<(byte,byte),Room> Rooms)
    {
        internal uint Dungeon {get;init;}=3;
    }
    private static readonly Layout[] layouts=[Load("Dnf100.CertifiedDungeon3",0),Load("Dnf100.CertifiedDungeon3Maze1",1)];
    private static Layout Load(string resource,byte maze)
    {
        using var doc=JsonDocument.Parse(typeof(CertifiedDungeon3).Assembly.GetManifestResourceStream(resource)!);var root=doc.RootElement;
        if(root.GetProperty("pvfSha256").GetString()!="8d305cf207b2372a4e73fd308f3964eccfcdcd65f7a2f097b22c42c70ef3a465"||root.GetProperty("dungeon").GetInt32()!=3||root.GetProperty("maze").GetByte()!=maze)throw new InvalidDataException("Certified dungeon resource identity differs");
        var result=root.GetProperty("rooms").EnumerateArray().Select(r=>new Room(r.GetProperty("x").GetByte(),r.GetProperty("y").GetByte(),r.GetProperty("map").GetUInt32(),r.GetProperty("boss").GetBoolean(),r.GetProperty("validated").GetBoolean(),r.GetProperty("doors").GetByte(),r.GetProperty("nativeActors").EnumerateArray().Select(a=>new Actor(a.GetProperty("definition").GetUInt32(),a.GetProperty("code").GetUInt32(),a.GetProperty("type").GetByte(),a.GetProperty("attached").GetBoolean(),a.GetProperty("attachmentIndex").GetByte())).ToArray(),r.TryGetProperty("requiredActors",out var count)?count.GetInt32():r.GetProperty("hostiles").GetArrayLength())).ToDictionary(r=>(r.X,r.Y));
        var start=root.GetProperty("start");var boss=root.GetProperty("boss");
        var startPos=(start[0].GetByte(),start[1].GetByte());
        var bossPos=(boss[0].GetByte(),boss[1].GetByte());
        if(!result.ContainsKey(startPos)||!result.TryGetValue(bossPos,out var bossRoom)||!bossRoom.Boss||result.Values.Count(r=>r.Boss)!=1)throw new InvalidDataException("Certified PVF start or boss differs");
        foreach(var room in result.Values){
            if(room.Doors>15||room.RequiredActors<1||room.RequiredActors>room.NativeActors.Length)throw new InvalidDataException("Certified PVF room rules differ");
            foreach(var (dx,dy,bit,reverse) in new[]{(1,0,1,4),(0,-1,2,8),(-1,0,4,1),(0,1,8,2)}){
                if((room.Doors&bit)==0)continue;int x=room.X+dx,y=room.Y+dy;
                if(x is <0 or >255||y is <0 or >255||!result.TryGetValue(((byte)x,(byte)y),out var next)||(next.Doors&reverse)==0)throw new InvalidDataException("Certified PVF doors are not reciprocal");
            }
        }
        return new(maze,startPos.Item1,startPos.Item2,result);
    }
    internal static Layout Select(ReadOnlySpan<byte> info)
    {
        if(info.Length<8||System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(info)!=3||info[7]>=layouts.Length)throw new InvalidDataException("Native maze is outside the certified dungeon catalog");
        return layouts[info[7]];
    }
    internal static Room Check(NativeDungeonRoom room,Layout? layout=null)
    {
        var rooms=(layout??layouts[0]).Rooms;
        if(!rooms.TryGetValue((room.X,room.Y),out var definition)||!definition.Validated||definition.Map!=room.Map||room.PrivateObjectKeys.Length!=0||room.Actors.Length!=definition.NativeActors.Length)throw new InvalidDataException("Native room is outside the certified dungeon route");
        for(int i=0;i<room.Actors.Length;i++){var actual=room.Actors[i];var expected=definition.NativeActors[i];if((actual.Definition,actual.Code,actual.Type,actual.Attached,actual.AttachmentIndex)!=(expected.Definition,expected.Code,expected.Type,expected.Attached,expected.AttachmentIndex))throw new InvalidDataException("Native actor semantics differ from the certified PVF/native contract");}
        return definition;
    }
    internal static Room Move(byte fromX,byte fromY,byte targetX,byte targetY,Layout? layout=null)
    {
        var rooms=(layout??layouts[0]).Rooms;
        int dx=targetX-fromX,dy=targetY-fromY;int bit=(dx,dy) switch{(1,0)=>1,(0,-1)=>2,(-1,0)=>4,(0,1)=>8,_=>0};
        if(bit==0||!rooms.TryGetValue((fromX,fromY),out var source)||!source.Validated||(source.Doors&bit)==0||!rooms.TryGetValue((targetX,targetY),out var target)||!target.Validated)throw new InvalidDataException("Room move has no certified PVF door");return target;
    }
    internal static void TestDoors()
    {
        byte[] info=[3,0,0,0,0,0,0,1];var second=Select(info);
        if(Move(2,0,3,0,second).Map!=76125||Move(3,0,4,0,second).Map!=76126||second.Rooms.Count!=6)throw new Exception("Quest route was not resolved by its own map data");
        foreach(var edge in new[]{(0,1,1,1),(1,1,1,0),(1,0,1,1),(1,1,2,1),(2,1,2,0),(2,0,3,0)})Move((byte)edge.Item1,(byte)edge.Item2,(byte)edge.Item3,(byte)edge.Item4);
        foreach(var edge in new[]{(1,0,2,0),(2,0,1,0),(0,0,1,0),(1,1,2,0),(1,0,0,0)}){
            bool rejected=false;try{Move((byte)edge.Item1,(byte)edge.Item2,(byte)edge.Item3,(byte)edge.Item4);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("A room without a reciprocal PVF door was admitted");
        }
    }
}
