using System.Buffers.Binary;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class SharedDungeonCatalogTests
{
    internal static void Run()
    {
        byte[] entry=new byte[32];BinaryPrimitives.WriteUInt32LittleEndian(entry,5);
        if(!SharedDungeonCatalog.AcceptsEntry(entry))throw new Exception("The resource-defined dungeon remains blocked");
        entry[31]=1;if(SharedDungeonCatalog.AcceptsEntry(entry))throw new Exception("Bad entry padding admitted");entry[31]=0;
        entry[4]=5;if(SharedDungeonCatalog.AcceptsEntry(entry))throw new Exception("Out-of-range difficulty admitted");entry[4]=0;
        entry[0]=0;if(SharedDungeonCatalog.AcceptsEntry(entry))throw new Exception("Zero dungeon admitted");
        entry[0]=6;if(!SharedDungeonCatalog.AcceptsEntry(entry))throw new Exception("Native admission is still limited to the geometry cache");
        byte[] info=[5,0,0,0,0,0,0,0,3,2];var layout=SharedDungeonCatalog.Select(info);
        if(layout.Dungeon!=5||layout.Rooms.Count!=8||layout.Rooms[(3,2)].Map!=58561)throw new Exception("Native map catalog identity differs");
        foreach(var edge in new[]{(0,1,1,1),(1,1,1,0),(1,0,2,0),(2,0,2,1),(2,1,2,2),(2,2,3,2),(2,2,1,2),(1,2,1,1)})
            CertifiedDungeon3.Move((byte)edge.Item1,(byte)edge.Item2,(byte)edge.Item3,(byte)edge.Item4,layout);
        Refused(()=>CertifiedDungeon3.Move(1,1,2,1,layout));
        info[8]=2;Refused(()=>SharedDungeonCatalog.Select(info));info[8]=3;
        info[7]=1;Refused(()=>SharedDungeonCatalog.Select(info));
        // Required actors are identities from the catalog, not an assumed prefix count.
        var sparse=layout.Rooms[(0,1)] with{RequiredDefinitions=new HashSet<uint>{2,9}};
        bool Needs(uint index)=>sparse.Requires(new(index,500,1,5,0,0,false,0));
        if(Needs(0)||!Needs(2)||!Needs(9))throw new Exception("Nonblocking and sparse actor requirements were conflated");
        Console.WriteLine(JsonSerializer.Serialize(new{test="shared-dungeon-catalog",passed=true,dungeons=new[]{3,5},reciprocalDoors=true,requiredActorIdentities=true}));
        static void Refused(Action action){try{action();}catch(InvalidDataException){return;}throw new Exception("Unsupported shared map transition was accepted");}
    }
}
