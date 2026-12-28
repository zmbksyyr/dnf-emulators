using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class TownRouteCatalogTests
{
    internal const string MiangBody="7A00000000FE010701057D00000000004588D71700";
    internal static LocalTownRoutes MiangRoutes()
    {
        var f=new CatalogFixture();
        f.Maps[CatalogFixture.Path("seria_room")]+="[town movable area with animation]\n[movable area]\n[area]\n363 327 150 40\n[is seria room warp]\n1\n[/movable area]\n[/town movable area with animation]\n";
        f.Add(125,0,"miang",Ordinary("625 189 100 50 122 0")
            +"[NPC]\n400001114 `[right]` 679 232 0\n[/NPC]\n",Permission("[need level]\n100\n"+Quests("need quest",8717)));
        f.Add(122,0,"observatory",Ordinary("527 214 1 1 121 0")
            +"[NPC]\n400001093 `[left]` 511 192 0\n[/NPC]\n",Permission("[need level]\n17\n"));
        f.Add(121,0,"hall",Ordinary("380 203 0 0 122 0"),Permission("[need level]\n17\n"));
        return LocalTownRoutes.ParseCatalog(f.Towns,f.Maps,CatalogWarpXui);
    }
    private static Task MiangTransfer()
    {
        CheckMiangTransfer(MiangRoutes());
        return Task.CompletedTask;
    }
    private static void CheckMiangTransfer(LocalTownRoutes routes)
    {
        var request=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString(MiangBody));
        Check.Equal(400001093u,request.CanonicalTargetNpcId);Check.Equal((byte)0,request.CanonicalSeriaWarpKind);
        var from=Point(125,0,575,380);var to=Point(122,0,510,263);
        LocalCharacter Source(byte level,params ushort[] quests)=>Character(level,quests) with {Town=125,Area=0,X=575,Y=380,Direction=5};
        var actor=Source(100,8717);
        Check.True(routes.AllowsPosition(actor,to),"Observed Huaiyin to observatory C36");
        var inside=actor with {Town=122,X=510,Y=263};
        Check.True(routes.AllowsTransition(inside,to,Point(121,0)),"Observatory retains the declared road to Xingluo Hall");
        Check.True(routes.AllowsPosition(Character(17),to));Check.True(!routes.AllowsPosition(Character(16),to));
        Check.Equal(routes.RoomEntryPoint,routes.RoomEntry(inside));
    }
}

internal static partial class TownTransitionTests
{
    private static async Task MiangNpcTransfer()
    {
        await using var f=await Fixture.Create(townRoutes:TownRouteCatalogTests.MiangRoutes());ushort id;
        using(var first=await Open(f)){id=await CreateReady(first,"MIANGNPC");}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        SeedTownCharacter(f,id,100,new(38,1,450,234,5),8717);
        using(var client=await Open(f))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0,equipmentSlotMask:0x13);
            await LocalEntryTests.Send(client,36,WarpBody(125,0,575,380,5),720);
            await ReadAreaAndTown(client,720,id,125,0,575,380,5);
            byte[] body=Convert.FromHexString(TownRouteCatalogTests.MiangBody);
            var forged=(byte[])body.Clone();forged[0]++;
            await RefusedTownChange(f,client,forged,721);
            await LocalEntryTests.Send(client,36,body,723);await ReadAreaAndTown(client,723,id,122,0,510,263,5);
            int commits=f.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,36,body,724);await ReadAreaAndTown(client,724,id,122,0,510,263,5);
            Check.Equal(commits,f.Boundary.SuccessfulSaveCommits);
            Check.Equal(new LocalTownPoint(122,0,510,263,5),LocalTownRules.Point(f.State.Selected!));
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnected=await Open(f);
        await LocalEntryTests.List(reconnected);await EnterTown(reconnected,2,id,state:0,equipmentSlotMask:0x13);
        AssertReturnPoint(f,new(38,0,433,311,5));
    }
}
