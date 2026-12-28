using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class EquipmentCraftTests
{
    private static void CheckRandomEquipmentTickets(QuestCinematicTests.Fixture fixture,LocalEquipmentCraftCommand command,
        Func<string,LocalEquipmentTicketDefinition> parse)
    {
        var before=fixture.Assets;
        var templates=new Templates();
        var use=command with {Method=LocalEquipmentCraftMethod.Reinforce};
        LocalEquipmentCraftPlan Plan(LocalEquipmentTicketDefinition ticket,int draw,LocalAssetsSnapshot? assets=null,
            LocalEquipmentCraftCommand? request=null)
        {
            var catalog=new Catalog{Tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty.Add(AmplifyTicket,ticket)};
            var source=assets??before;
            var plan=LocalEquipmentCraftRules.Plan(fixture.Account,source,request??use,catalog,templates,draw);
            Check.True(LocalEquipmentCraftRules.ValidateTransition(fixture.Account,source,fixture.Account.Selected!,
                plan.Assets,catalog,templates).Contains(Item(source,Weapon).InstanceId));
            Check.True(LocalItemRules.All(plan.Assets).All(row=>row.Template.TemplateId!=AmplifyTicket));
            Check.Equal(source.Gold,plan.Assets.Gold);
            return plan;
        }
        static string Random(string table,int seal=0,int slot=1,string grades="4 6")=>
            $"[enchant random]\n[er_grade]\n{grades}\n[er_slot]\n{slot}\n[er_seal]\n{seal}\n[er_enchant]\n{table}\n[/er_enchant]\n[/enchant random]\n";
        // 490705779 permits Lv1–100 equipment. The two neighboring draws cross the first weight boundary.
        const string table="6 7 46400 8 40000 9 10000 10 3000 11 500 12 100";
        var limited=parse("[check usable itemlevel]\n1 100\n"+Random(table,slot:0));
        Check.Equal((byte)7,Plan(limited,46399).Result.NewLevel);
        Check.Equal((byte)8,Plan(limited,46400).Result.NewLevel);
        Check.Equal((byte)12,Plan(limited,99999).Result.NewLevel);
        Check.Throws<InvalidDataException>(()=>Plan(parse("[check usable itemlevel]\n1 59\n"+Random(table)),0));
        Check.Throws<InvalidDataException>(()=>Plan(parse(Random(table,slot:2)),0));
        Check.Throws<InvalidDataException>(()=>Plan(parse(Random(table,grades:"0 1 2 3 5 6")),0));
        Check.Throws<InvalidDataException>(()=>parse(Random(table,seal:3)));
        var onlyOpen=parse(Random(table,seal:2));
        var sealedItem=Replace(before,Weapon,row=>row with
        {
            Template=row.Template with {InitialSealed=true,PvfGiftItem=true},
            Raw119=row.Raw119.SetItem(13,1),Attributes=row.Attributes with {Binding=1}
        });
        Check.Throws<InvalidDataException>(()=>Plan(onlyOpen,0,sealedItem));
        Check.Equal((byte)7,Plan(onlyOpen,0,Replace(sealedItem,Weapon,LocalBindingOnWearRules.Unseal)).Result.NewLevel);
        Check.Equal((byte)1,Item(Plan(limited,0,sealedItem).Assets,Weapon).Attributes.Binding);
        Check.Throws<InvalidDataException>(()=>Plan(parse(Random(table,seal:1)),0));

        const string forge="[action type]\n`[random upgrade separate]`\n[/action type]\n";
        var partial=parse(forge+Random("4 3 80000 4 19000 5 100 6 100"));
        Check.Equal(LocalEquipmentTicketKind.Forge,partial.Kind);
        Check.Throws<InvalidDataException>(()=>parse(forge+Random("1 9 100000")));
        Check.Throws<InvalidDataException>(()=>parse(forge+Random("1 6 100000",slot:2)));
        Check.Throws<InvalidDataException>(()=>parse(forge+forge+Random("1 6 100000")));
        Check.Throws<InvalidDataException>(()=>Plan(partial,0));
        var weapon=Replace(before,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Forge=7,Reinforcement=10}));
        var forging=use with {Method=LocalEquipmentCraftMethod.Forge};
        foreach(var (draw,level) in new[]{(0,3),(80000,4),(99000,5),(99199,6),(99200,7),(99999,7)})
        {
            var result=Plan(partial,draw,weapon,forging);
            Check.Equal(draw<99200,result.Result.Succeeded);
            Check.Equal((byte)level,Item(result.Assets,Weapon).Raw119[0x57]);
            Check.Equal((byte)10,Item(result.Assets,Weapon).Raw119[10]);
        }
        // 2683624 puts the action after the table. Failed fixed tickets and random tickets use different restrictions.
        Check.Equal((byte)5,Plan(parse(Random("3 5 90000 6 9000 7 1000")+forge),0,weapon,forging).Result.NewLevel);
    }
}
