namespace Dnf100.Multiplayer;

// Capacity and entry tickets come from the PVF scripts whose waiting rooms
// match each native channel's town. Channel 45 uses fiendwar_kr. The other
// fiendwar script uses town 98 and has a different ticket.
internal sealed record RaidClient100Definition(byte Channel,byte Type,uint Town,byte Area,int Capacity,int EntryTicket,byte? StagingArea=null)
{
    internal int Squads=>Capacity/4;
    internal bool Prey=>Type==3;
    internal bool IsHardSirocco=>this==SiroccoHard;
    internal bool IsRecruitingArea(byte area)=>area==Area||area==StagingArea;
    internal static readonly RaidClient100Definition Fiendwar=new(45,2,57,1,8,10306760);
    internal static readonly RaidClient100Definition PreyRaid=new(50,3,59,1,12,10308560,StagingArea:2);
    internal static readonly RaidClient100Definition Sirocco=new(67,6,83,0,16,10316036,StagingArea:1);
    internal static readonly RaidClient100Definition SiroccoHard=new(67,6,83,0,16,490018323,StagingArea:1);
    internal static readonly RaidClient100Definition Ozma=new(76,7,98,0,12,490021188,StagingArea:1);
    internal static RaidClient100Definition? ForChannel(int channel)=>channel switch
    {45=>Fiendwar,50=>PreyRaid,67=>Sirocco,76=>Ozma,_=>null};
    internal static RaidClient100Definition? ForPort(int port)=>ForChannel(port-10000);
    internal bool Matches(RaidClient100Channel? channel,byte nativeType)=>channel is {Group:1}&&channel.Channel==Channel&&nativeType==Channel;
    internal bool ValidPreyPosition(uint value)=>Prey&&(value==0||value/10>=1&&value/10<=Squads&&value%10 is >=1 and <=4);
}
