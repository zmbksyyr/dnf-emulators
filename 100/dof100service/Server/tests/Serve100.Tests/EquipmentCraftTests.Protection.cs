using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class EquipmentCraftTests
{
    private static async Task Protection()
    {
        var f=await Seed("protection");var templates=new Templates();
        const string basic="[stackable type]\n`[material]` 0\n[usable job]\n`[all]`\n[/usable job]\n";
        LocalEquipmentTicketDefinition Parse(string action,string extra="")=>LocalEquipmentCraftCatalog.ParseTicket(Bead,
            basic+"[action type]\n`["+action+"]`\n[/action type]\n"+extra,Hash)!;
        var reinforce=Parse("protect equipment");
        var amplify=Parse("amplify protect equipment","[action usable place]\n`[village]` `[seria room]` `[dont use assult]`\n[/action usable place]\n");
        Check.Equal(LocalEquipmentTicketKind.ProtectReinforce,reinforce.Kind);
        Check.Equal(LocalEquipmentTicketKind.ProtectAmplify,amplify.Kind);
        Check.Throws<InvalidDataException>(()=>Parse("protect equipment","[action usable place]\n`[dungeon]`\n[/action usable place]\n"));
        var cost=new LocalEquipmentCraftQuote(100,Material,2,50000,3,0,ImmutableDictionary<uint,uint>.Empty.Add(Reward,7)){ResourceHash=Hash};
        Catalog Rules(LocalEquipmentTicketDefinition guard,LocalEquipmentTicketKind? device=null)
        {
            var tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty.Add(Bead,guard);
            if(device is {} kind)tickets=tickets.Add(Material,new(Material,kind,14,[],Hash));
            return new(){Cost=cost,Tickets=tickets};
        }
        foreach(bool amp in new[]{false,true})
        {
            var method=amp?LocalEquipmentCraftMethod.Amplify:LocalEquipmentCraftMethod.Reinforce;
            var guard=amp?amplify:reinforce;var rules=Rules(guard);
            var before=Replace(f.Assets,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with
            {
                Reinforcement=12,Forge=3,Enchantment=Card,AmplificationType=amp?(byte)1:(byte)0,
                AmplificationValue=amp?(ushort)7:(ushort)0,MagicSeal=new(new(74,23,24),null,null,244,1300,Hash)
            }));
            var source=Item(before,Weapon);var voucher=Item(before,Bead);
            var command=Command(before,method) with {ProtectionSlot=(short)voucher.Slot};
            LocalEquipmentCraftPlan Plan(int draw,LocalAssetsSnapshot? assets=null,Catalog? config=null,
                LocalEquipmentCraftCommand? use=null,LocalAccountSnapshot? account=null)=>
                LocalEquipmentCraftRules.Plan(account??f.Account,assets??before,use??command,config??rules,templates,draw);
            foreach(int draw in new[]{0,99999})
            {
                var plan=Plan(draw);bool success=draw==99999;
                Check.Equal(success,plan.Result.Succeeded);Check.Equal(success?(byte)0:(byte)2,plan.Result.ResultCode);
                Check.Equal<short?>(success?null:command.ProtectionSlot,plan.Result.ConsumedProtectionSlot);
                var target=Item(plan.Assets,Weapon);await AssertTarget(source,target);
                Check.Equal(source.Attributes with {Reinforcement=success?(byte)13:(byte)0},target.Attributes);
                Check.Equal(target.Attributes.Reinforcement,target.Raw119[10]);
                Check.Equal(success?3u:2u,Item(plan.Assets,Bead).Count);
                Check.Equal(18u,Item(plan.Assets,Material).Count);Check.Equal(before.Gold-100,plan.Assets.Gold);
                Check.True(plan.Assets.Items.All(x=>x.Template.TemplateId!=Reward));
                Check.True(LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,rules,templates).Contains(source.InstanceId));
                Check.Equal(amp?38:16,LocalBattlePassGameplayEvents.Events(f.Account,before,f.Account.Selected!,plan.Assets).Single().EventType);
            }
            var portable=Rules(guard,amp?LocalEquipmentTicketKind.PortableAmplify:LocalEquipmentTicketKind.PortableReinforce);
            var last=Replace(before,Bead,x=>x with {Count=1});
            var paid=Plan(0,last,portable);
            Check.True(paid.Assets.Items.All(x=>x.InstanceId!=voucher.InstanceId));
            Check.Equal(19u,Item(paid.Assets,Material).Count);Check.Equal(before.Gold,paid.Assets.Gold);
            Check.Equal(0,LocalBattlePassGameplayEvents.Events(f.Account,last,f.Account.Selected!,paid.Assets).Length);
            foreach(var invalid in new[]{amp?reinforce:amplify,guard with {MinimumEquipmentLevel=61},guard with {ResourceHash=OtherHash},
                guard with {Kind=LocalEquipmentTicketKind.PortableReinforce}})
                Check.Throws<InvalidDataException>(()=>Plan(99999,config:Rules(invalid)));
            foreach(var attr in new[]{voucher.Attributes with {Locked=true},voucher.Attributes with {NativeSortLocked=true},voucher.Attributes with {ExpiresAt=1}})
                Check.Throws<InvalidDataException>(()=>Plan(99999,Replace(before,Bead,x=>x with {Attributes=attr})));
            foreach(var invalid in new[]{command with {ProtectionSlot=command.MaterialSlot},command with {ProtectionSlot=-2},
                command with {ProtectionSlot=119},command with {Method=LocalEquipmentCraftMethod.Forge},
                command with {MaterialSlot=command.ProtectionSlot,ProtectionSlot=-1}})
                Check.Throws<InvalidDataException>(()=>Plan(99999,use:invalid));
            Check.Throws<InvalidDataException>(()=>Plan(99999,config:Rules(guard,amp?LocalEquipmentTicketKind.Amplify:LocalEquipmentTicketKind.Reinforce)));
            var safe=Rules(guard);safe.Cost=cost with {PenaltyType=2};
            Check.Throws<InvalidDataException>(()=>Plan(99999,config:safe));
            var unprotected=command with {ProtectionSlot=-1};
            foreach(var attr in new[]{source.Attributes with {DisjointRestricted=true},source.Attributes with {Amalgamation=Armor}})
            {
                var restricted=Replace(before,Weapon,x=>x with {Attributes=attr});
                Check.Throws<InvalidDataException>(()=>Plan(99999,restricted,use:unprotected));
                Check.Equal(attr with {Reinforcement=0},Item(Plan(0,restricted).Assets,Weapon).Attributes);
            }
            var hero=f.Account.Selected!;
            var registered=hero with {Gameplay=hero.Gameplay with {BuffRegistration=new(1,ImmutableDictionary<byte,Guid>.Empty.Add(12,source.InstanceId))}};
            Check.Throws<InvalidDataException>(()=>Plan(99999,use:unprotected,account:f.Account with {Selected=registered}));
        }
    }
}
