using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class TownRouteCatalogTests
{
    internal const string MiangBody="7A00000000FE010701057D00000000004588D71700";
    internal static LocalTownRoutes MiangRoutes(bool wrongRole=false,bool moved=false,bool conditional=false,bool missingRoad=false)
    {
        var f=new CatalogFixture();
        f.Maps[CatalogFixture.Path("seria_room")]+="[town movable area with animation]\n[movable area]\n[area]\n363 327 150 40\n[is seria room warp]\n1\n[/movable area]\n[/town movable area with animation]\n";
        f.Add(125,0,"miang",(missingRoad?Ordinary():Ordinary("625 189 100 50 122 0"))
            +"[NPC]\n400001114 `[right]` 679 232 0\n[/NPC]\n",Permission("[need level]\n100\n"+Quests("need quest",8717)));
        f.Add(122,0,"observatory",Ordinary("527 214 1 1 121 0")
            +"[NPC]\n400001093 `[left]` "+(moved?"512":"511")+" 192 0\n[/NPC]\n",Permission("[need level]\n17\n"));
        f.Add(121,0,"hall",Ordinary("380 203 0 0 122 0"),Permission("[need level]\n17\n"));
        var npcs=new Dictionary<uint,string>
        {
            [400001114]="[role]\n`[move town]` "+(wrongRole?"400001092":"400001093")+" `[odd tool real]` 0 `[odd tool virtual]` 0 `[disjoint item]` 0 `[compass tool]` 0\n[/role]\n"
                +(conditional?"[npc role data]\n`[move town]`\n[open quest]\n8927\n[/open quest]\n[/npc role data]\n":""),
            [400001093]="[role]\n`[move town]` 400001092 `[enter town]` 400001114\n[/role]\n"
        };
        return LocalTownRoutes.ParseCatalog(f.Towns,f.Maps,CatalogWarpXui,npcs);
    }
    private static Task MiangTransfer()
    {
        CheckMiangTransfer(MiangRoutes());
        var source=Character(100,8717) with {Town=125,Area=0,X=575,Y=380,Direction=5};
        foreach(var broken in new[]{MiangRoutes(wrongRole:true),MiangRoutes(moved:true),MiangRoutes(conditional:true),MiangRoutes(missingRoad:true)})
            Check.True(!broken.AllowsNpcWarp(source,LocalTownRules.Point(source),Point(122,0,510,263),400001093));
        return Task.CompletedTask;
    }
    private static void CheckMiangTransfer(LocalTownRoutes routes)
    {
        var request=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString(MiangBody));
        Check.Equal(400001093u,request.CanonicalTargetNpcId);Check.Equal((byte)0,request.CanonicalSeriaWarpKind);
        var from=Point(125,0,575,380);var to=Point(122,0,510,263);
        LocalCharacter Source(byte level,params ushort[] quests)=>Character(level,quests) with {Town=125,Area=0,X=575,Y=380,Direction=5};
        var actor=Source(100,8717);
        Check.True(routes.AllowsNpcWarp(actor,from,to,request.CanonicalTargetNpcId),"Observed Huaiyin to observatory C36");
        Check.True(!routes.AllowsNpcWarp(Source(100),from,to,400001093));
        Check.True(!routes.AllowsNpcWarp(Source(99,8717),from,to,400001093));
        Check.True(!routes.AllowsNpcWarp(actor,from,to,400001092));
        Check.True(!routes.AllowsNpcWarp(actor,Point(125,1,575,380),to,400001093));
        foreach(var bad in new[]{to with {X=511},to with {Y=262},to with {Direction=4},to with {Town=121},to with {Area=1}})
            Check.True(!routes.AllowsNpcWarp(actor,from,bad,400001093));
        var inside=actor with {Town=122,X=510,Y=263};
        Check.True(!routes.AllowsNpcWarp(inside,to,from,400001114));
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
            var forged=(byte[])body.Clone();forged[5]++;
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
