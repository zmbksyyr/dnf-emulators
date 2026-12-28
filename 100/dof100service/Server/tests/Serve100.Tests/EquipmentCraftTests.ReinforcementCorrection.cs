using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class EquipmentCraftTests
{
    internal static async Task ReinforcementCorrection()
    {
        var f=await Seed("reinforcement-correction");
        var templates=new Templates();
        var cost=new LocalEquipmentCraftQuote(100,Material,2,75000,2,3,ImmutableDictionary<uint,uint>.Empty)
            {ResourceHash=Hash,CompensationStep=1000};
        LocalItemAttributes Run(byte stage,byte count11,byte count12,int draw,
            LocalEquipmentTicketDefinition? tool=null,uint id=Weapon,LocalEquipmentCraftMethod method=LocalEquipmentCraftMethod.Reinforce)
        {
            var before=Replace(f.Assets,id,x=>LocalEquipmentCraftRules.WithAttributes(x,x.Attributes with {
                Reinforcement=stage,Reinforce11=count11,Reinforce12=count12,AmplificationType=method==LocalEquipmentCraftMethod.Amplify?(byte)1:(byte)0
            }));
            var command=Command(before,method,id);
            if(tool!=null)command=command with {MaterialSlot=(short)Item(before,Bead).Slot};
            var catalog=new Catalog{Cost=cost with {FailureWeight=stage==11?85000:75000},
                Tickets=tool==null?ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty:
                    ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty.Add(Bead,tool)};
            var plan=LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,templates,draw);
            Check.True(LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,catalog,templates)
                .Contains(Item(before,id).InstanceId));
            return Item(plan.Assets,id).Attributes;
        }
        Check.True(Run(10,0,2,74999) is {Reinforcement:7,Reinforce11:1,Reinforce12:2});
        Check.True(Run(10,1,2,73999) is {Reinforcement:7,Reinforce11:2,Reinforce12:2});
        Check.True(Run(10,1,2,74000) is {Reinforcement:11,Reinforce11:0,Reinforce12:2});
        Check.True(Run(11,0,2,82999) is {Reinforcement:8,Reinforce11:0,Reinforce12:3});
        Check.True(Run(11,0,2,83000) is {Reinforcement:12,Reinforce11:0,Reinforce12:0});
        Check.True(Run(10,75,0,0) is {Reinforcement:11,Reinforce11:0});
        Check.True(Run(9,1,2,74999) is {Reinforcement:6,Reinforce11:1,Reinforce12:2});
        Check.True(Run(10,0,0,0,id:Armor) is {Reinforce11:0,Reinforce12:0});
        Check.True(Run(10,0,0,0,method:LocalEquipmentCraftMethod.Amplify) is {Reinforce11:0,Reinforce12:0});
        var device=new LocalEquipmentTicketDefinition(Bead,LocalEquipmentTicketKind.PortableReinforce,0,[],Hash);
        Check.True(Run(10,1,2,74000,device) is {Reinforcement:11,Reinforce11:0,Reinforce12:2});
        Check.True(Run(10,1,2,73999,device) is {Reinforcement:7,Reinforce11:2,Reinforce12:2});
        var ticket=device with {Kind=LocalEquipmentTicketKind.Reinforce,Level=11,ChancePercent=50};
        Check.True(Run(7,1,2,50000,ticket) is {Reinforcement:7,Reinforce11:1,Reinforce12:2});
        Check.True(Run(7,1,2,49999,ticket) is {Reinforcement:11,Reinforce11:0,Reinforce12:2});
        Check.True(Run(7,1,2,49999,ticket with {Level=12}) is {Reinforcement:12,Reinforce11:0,Reinforce12:0});
    }
}
