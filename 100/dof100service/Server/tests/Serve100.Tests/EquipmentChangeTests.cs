using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentChangeTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Equipment C874 actual epic and Siroco pools, exclusions and weights",Pools);
        yield return ("Equipment C874 in-place conversion, replay, invalid ticket and atomic inventory",Exchange);
    }
    private static Task Pools()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);
        var catalog=new LocalEquipmentChangeCatalog(provider,items);
        var outputs=new HashSet<uint>();
        foreach(uint id in new uint[]{490708136,490709149,490709468,490019164,490022016,490708193,490708779,490709332,490709354,
            490709184,490709236,490709414,490023698})
        {
            var rule=catalog.Rule(id)??throw new InvalidDataException($"Missing C874 equipment group {id}");
            foreach(var group in rule.Groups)
            {
                foreach(var item in group.Outputs)outputs.Add(item.Item);
                foreach(uint input in group.Inputs)
                {
                    var expected=group.Outputs.Where(x=>!rule.ExcludeInput||x.Item!=input).ToArray();
                    Check.Equal(expected[0].Item,LocalEquipmentChangeRules.Draw(rule,input,_=>0));
                    Check.Equal(expected[^1].Item,LocalEquipmentChangeRules.Draw(rule,input,i=>i-1));
                }
            }
        }
        foreach(var id in outputs)Check.Equal(id,catalog.Output(id).TemplateId);
        Check.Equal(452,catalog.Rule(490708136)!.Groups.Single().Inputs.Length);
        Check.Equal(124,catalog.Rule(490708136)!.Groups.Single().Outputs.Length);
        Check.Equal(11,catalog.Rule(490708193)!.Groups.Length);
        Check.Equal(15,catalog.Rule(490709184)!.Groups.Single().Inputs.Length);
        Check.True(catalog.Rule(490709236)!.ExcludeInput&&!catalog.Rule(490709236)!.ResetWork);
        Check.True(catalog.Rule(10325816)==null&&catalog.Rule(490021300)==null);
        var one=new LocalEquipmentChangeRule([new([1],[new(1,4),new(2,1)])],false,true);
        Check.Equal(1u,LocalEquipmentChangeRules.Draw(one,1,_=>3));
        Check.Equal(2u,LocalEquipmentChangeRules.Draw(one,1,_=>4));
        Check.Equal(2u,LocalEquipmentChangeRules.Draw(one with {ExcludeInput=true},1,_=>0));
        return Task.CompletedTask;
    }
    private static async Task Exchange()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);
        var catalog=new LocalEquipmentChangeCatalog(provider,items);
        await using var f=await ActivityFixture.New("equipchange",(store,inner,clock)=>new LocalEquipmentChangeExecutor(store,catalog,inner));
        var routes=new RouteRegistry(LocalPetChangeModule.Routes([]));
        uint[] tickets=[490709184,490709236,490708136,490708193];
        foreach(var id in tickets)
        {
            items.PrepareGm(id);
            var ticket=items.GetGm(id)!;
            var rule=catalog.Rule(id)!;
            var group=rule.Groups[0];
            var source=catalog.Output(group.Inputs[0]);
            var now=DateTimeOffset.UtcNow;
            var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
                LocalGiftBoxRules.Grant(source,1,now),LocalGiftBoxRules.Grant(ticket,1,now));
            using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,assets,default))
            {save.Commit();await f.Reseed(save.ProposedAccount);}
            var row=f.Assets.Items.Last(x=>x.Location==0&&x.Template.TemplateId==source.TemplateId);
            var tool=f.Assets.Items.Single(x=>x.Location==0&&x.Template.TemplateId==id);
            var req=new LocalEquipmentChangeCommand((ushort)Array.IndexOf(tickets,id),row.Slot,source.TemplateId,tool.Slot);
            var locked=f.Assets with {Items=f.Assets.Items.Replace(row,row with {Attributes=row.Attributes with {Locked=true}})};
            Check.Throws<InvalidDataException>(()=>LocalEquipmentChangeRules.Plan(f.Account,locked,req,catalog,now,_=>0));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentChangeRules.Plan(f.Account,f.Assets,req with {Ticket=row.Slot},catalog,now,_=>0));
            async Task Call(uint target)
            {
                f.Frames.Clear();
                var body=new PacketWriter().U8(0).U16(row.Slot).U32(target).U16(tool.Slot).Bytes();
                var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,874,req.Sequence,body),
                    TransportKind.Game,PacketDirection.ClientToServer);
                Check.True(routes.TryGet(packet.Key,out var handler));
                await handler.HandleAsync(packet,f.Context,default);
            }
            await Call(1);
            Check.Bytes([0,22,0],f.Frames[0].Body);
            await Call(row.Template.TemplateId);
            Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{13,874}),id.ToString());
            Check.Bytes(LocalPetChangePackets.Accepted(0,row.Slot),f.Frames[1].Body);
            var output=f.Assets.Items.Single(x=>x.Location==0&&x.Slot==row.Slot);
            Check.True(group.Outputs.Any(x=>x.Item==output.Template.TemplateId));
            Check.True(!rule.ExcludeInput||output.Template.TemplateId!=row.Template.TemplateId);
            Check.True(row.InstanceId!=output.InstanceId&&output.InstanceId!=Guid.Empty);
            Check.True(f.Assets.Items.All(x=>x.InstanceId!=tool.InstanceId));
            var revision=f.Assets.Revision;
            await Call(row.Template.TemplateId);
            Check.Equal(revision,f.Assets.Revision);
            Check.Bytes([0,22,0],f.Frames[^1].Body);
            Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        }
    }
}
