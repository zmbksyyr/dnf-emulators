using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class TownRouteCatalogTests
{
    private static Task NormalRaidTransfer()
    {
        static string Actor(uint id,int x,int y)=>$"[NPC]\n{id} `[left]` {x} {y} 0\n[/NPC]\n";
        var f=new CatalogFixture();
        f.Maps[CatalogFixture.Path("outdoor")]+=Actor(400000040,2146,160);
        f.Add(115,0,"front",Actor(400000041,862,315),Permission("[need level]\n90\n"));
        f.Add(60,1,"graveyard",Actor(8001,1147,190),Permission("[need level]\n93\n"+Quests("need quest or",6201,6212)));
        f.Add(118,0,"normal",Actor(400000062,379,199),Permission("[need level]\n95\n"+Quests("need quest or",6211,6219)));
        CheckNormalRaidTransfer(LocalTownRoutes.ParseCatalog(f.Towns,f.Maps));
        return Task.CompletedTask;
    }

    private static void CheckNormalRaidTransfer(LocalTownRoutes routes)
    {
        var field=Point(38,0,2146,190);var frontline=Point(115,0,862,345);
        var grave=Point(60,1,1147,220);var camp=Point(118,0,379,229);
        bool Warp(LocalCharacter actor,LocalTownPoint from,LocalTownPoint to,uint npc)=>
            routes.AllowsPosition(actor with {Town=from.Town,Area=from.Area,X=from.X,Y=from.Y},to);
        var soldier=Character(90,8681);
        Check.True(Warp(soldier,field,frontline,400000041),"Support soldier to Last Defense");
        Check.True(Warp(soldier,frontline,field,400000040),"Support soldier to Elvengard");
        var back=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString("2600000000F408DC00057300000000002884D71700"));
        var actual=Point((ushort)back.Town,back.Area,back.X,back.Y,back.Direction);
        Check.Equal(Point(38,0,2292,220),actual);
        Check.True(back.PreviousTown==115&&back.PreviousArea==0&&back.CanonicalTargetNpcId==400000040);
        Check.True(Warp(soldier,frontline,actual,back.CanonicalTargetNpcId),"Observed Last Defense return C36");
        var arthur=Character(95,6201,6211);
        Check.True(Warp(arthur,grave,camp,400000062),"Arthur to normal camp");
        Check.True(Warp(arthur,camp,grave,8001),"Arthur to Ashy Graveyard");
        var returnRequest=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString("3C0000000174045A0005760000000000411F000000"));
        var street=Point((ushort)returnRequest.Town,returnRequest.Area,returnRequest.X,returnRequest.Y,returnRequest.Direction);
        var movedInCamp=Point(118,0,361,229);
        Check.Equal(Point(60,1,1140,90),street);
        Check.True(returnRequest.PreviousTown==118&&returnRequest.PreviousArea==0&&returnRequest.CanonicalTargetNpcId==8001);
        Check.True(Warp(arthur,movedInCamp,street,returnRequest.CanonicalTargetNpcId),"Observed Arthur return C36");
    }
}
