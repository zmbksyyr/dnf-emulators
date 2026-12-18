using System.Buffers.Binary;
using System.Text.Json;

namespace Dnf100.Multiplayer;

// Shared geometry comes from the 100 PVF and its matching room definitions.
// Each native carrier still independently authorizes admission and commits rewards.
// ServerS5A9's leader/follower separation is retained; mismatched native mazes are
// retired before publication instead of substituting another version's map.
internal static class SharedDungeonCatalog
{
    private static readonly Dictionary<(uint Dungeon,byte Maze),CertifiedDungeon3.Layout> additional=Load();

    internal static bool AcceptsEntry(ReadOnlySpan<byte> body)
    {
        if(body.Length!=32||body[4]>4||body.Slice(25).IndexOfAnyExcept((byte)0)>=0)return false;
        uint id=BinaryPrimitives.ReadUInt32LittleEndian(body);
        return id is >0 and <=int.MaxValue;
    }

    // Geometry already verified against native runs can reject impossible moves
    // early. Other maps are authorized by all native carriers, never by this cache.
    internal static CertifiedDungeon3.Layout? KnownLayout(ReadOnlySpan<byte> info)
    {
        if(info.Length<10)throw new InvalidDataException("Truncated native dungeon information");
        uint id=BinaryPrimitives.ReadUInt32LittleEndian(info);
        if(info[4]==0&&BinaryPrimitives.ReadUInt16LittleEndian(info.Slice(5))==0&&
            (id==3&&info[7]<2||additional.ContainsKey((id,info[7]))))return Select(info);
        return null;
    }

    internal static CertifiedDungeon3.Layout Select(ReadOnlySpan<byte> info)
    {
        if(info.Length<10)throw new InvalidDataException("Truncated native dungeon information");
        uint id=BinaryPrimitives.ReadUInt32LittleEndian(info);
        if(id==3)return CertifiedDungeon3.Select(info);
        var layout=additional.GetValueOrDefault((id,info[7]))
            ??throw new InvalidDataException("Native maze has no shared room definition");
        if(info[4]!=0||BinaryPrimitives.ReadUInt16LittleEndian(info.Slice(5))!=0||
            !layout.Rooms.TryGetValue((info[8],info[9]),out var boss)||!boss.Boss)
            throw new InvalidDataException("Native maze difficulty or boss differs from its room definition");
        return layout;
    }

    private static Dictionary<(uint,byte),CertifiedDungeon3.Layout> Load()
    {
        using var doc=JsonDocument.Parse(typeof(SharedDungeonCatalog).Assembly.GetManifestResourceStream("Dnf100.SharedDungeonCatalog")!);
        if(doc.RootElement.GetProperty("schema").GetString()!="Dnf100.SharedDungeonCatalog/v1")throw new InvalidDataException("Unsupported shared dungeon resource schema");
        var result=new Dictionary<(uint,byte),CertifiedDungeon3.Layout>();
        foreach(var source in doc.RootElement.GetProperty("layouts").EnumerateArray())
        {
            uint id=source.GetProperty("dungeon").GetUInt32();byte maze=source.GetProperty("maze").GetByte();
            var rooms=new Dictionary<(byte,byte),CertifiedDungeon3.Room>();
            foreach(var row in source.GetProperty("rooms").EnumerateArray())
            {
                var actors=row.GetProperty("actors").EnumerateArray().ToArray();
                var required=actors.Where(a=>a.GetProperty("required").GetBoolean()).Select(a=>a.GetProperty("definition").GetUInt32()).ToHashSet();
                var room=new CertifiedDungeon3.Room(row.GetProperty("x").GetByte(),row.GetProperty("y").GetByte(),row.GetProperty("map").GetUInt32(),row.GetProperty("boss").GetBoolean(),true,row.GetProperty("doors").GetByte(),
                    actors.Select(a=>new CertifiedDungeon3.Actor(a.GetProperty("definition").GetUInt32(),a.GetProperty("code").GetUInt32(),a.GetProperty("type").GetByte(),a.GetProperty("attached").GetBoolean(),a.GetProperty("attachmentIndex").GetByte())).ToArray(),required.Count){RequiredDefinitions=required};
                if(row.GetProperty("companions").GetInt32()!=0||room.NativeActors.Length>255||room.NativeActors.Select(a=>a.Definition).Distinct().Count()!=room.NativeActors.Length)
                    throw new InvalidDataException("Shared room has unsupported or duplicate actors");
                rooms.Add((room.X,room.Y),room);
            }
            var layout=new CertifiedDungeon3.Layout(maze,source.GetProperty("startX").GetByte(),source.GetProperty("startY").GetByte(),rooms){Dungeon=id};
            if(!rooms.ContainsKey((layout.StartX,layout.StartY))||rooms.Values.Count(r=>r.Boss)!=1)throw new InvalidDataException("Shared layout lacks an unambiguous start or boss");
            foreach(var room in rooms.Values)
            {
                if(room.Doors>15)throw new InvalidDataException("Shared room door mask exceeds its width");
                foreach(var (dx,dy,bit,reverse) in new[]{(1,0,1,4),(0,-1,2,8),(-1,0,4,1),(0,1,8,2)})
                    if((room.Doors&bit)!=0&&(!rooms.TryGetValue((unchecked((byte)(room.X+dx)),unchecked((byte)(room.Y+dy))),out var other)||(other.Doors&reverse)==0))
                        throw new InvalidDataException("Shared room door is not reciprocal");
            }
            result.Add((id,maze),layout);
        }
        return result;
    }
}
