using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task ActualGiftMail()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var items=new LocalPvfItemTemplates(pvf);
        var commerce=new LocalCommerceCatalog(pvf);
        var f=await LocalGmGameTests.New("pvf-gift-mail");
        var executor=new LocalCommerceExecutor(f.Store,commerce,items,new LocalGmExecutor(f.Store,
            new LocalGameplayRulesTests.QuestCatalog(),items.GetGm,new(["local"]),new FoundationExecutor()));
        async Task<IModuleOutcome> Run(SessionCommand command)=>
            f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
        ushort sequence=0;
        async Task<LocalItemAsset> Receive(uint id,uint count)
        {
            items.PrepareGm(id);
            var mail=new LocalGmWebCommand(new LocalGmMailGrantCommand("local",f.Account.Selected!.Id,id,count,Guid.NewGuid(),"PVF gift"));
            var result=(LocalGmOutcome)await Run(mail);
            Check.True(result.Result==LocalGmStatus.Granted,$"Gift mail {id}: {result.Reason}");
            Check.Equal(LocalGmStatus.Replay,((LocalGmOutcome)await Run(mail)).Result);
            var attachment=f.Account.Selected!.Gameplay.Mailbox.Mails.SelectMany(m=>m.Attachments)
                .Single(a=>!a.Claimed&&a.Asset.Template.TemplateId==id);
            Check.Equal((long?)int.MaxValue,attachment.Asset.Attributes.ExpiresAt);
            Check.Equal(int.MaxValue,BinaryPrimitives.ReadInt32LittleEndian(attachment.Asset.Raw119.AsSpan(56,4)));
            var claim=(LocalCommerceOutcome)await Run(new LocalMailClaimCommand(++sequence,[attachment.ClaimId]));
            Check.True(claim.Result==LocalCommerceStatus.MailClaimed,$"Gift claim {id}: {claim.Reason}");
            await f.ColdUnchanged(f.Assets);
            var row=LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==attachment.Asset.InstanceId);
            Check.Equal(count,row.Count);Check.Equal(attachment.Asset.Attributes.ExpiresAt,row.Attributes.ExpiresAt);
            return row;
        }
        await Receive(490709585,1);
        foreach(var (id,reward,count) in new (uint,uint,uint)[]{(490709466,24,40),(490709754,490709797,100)})
        {
            var box=await Receive(id,2);
            var open=new LocalCashPackageOpenCommand(++sequence,box.Slot){RequestOpcode=160,RandomRequest=true,OpenCount=2};
            var result=(LocalCommerceOutcome)await Run(open);
            Check.True(result.Result==LocalCommerceStatus.PackageOpened,$"Batch {id}: {result.Reason}");
            Check.Equal(count,result.GiftRewards.Single().Count);Check.Equal(reward,result.GiftRewards.Single().TemplateId);
            Check.Equal(count,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==reward).Count);
            await f.ColdUnchanged(f.Assets);
        }
        // This real gift has [stack limit] 1 and a seven-day lifetime. One GM
        // request creates two claims with distinct identities and one deadline.
        foreach(var (id,count) in new (uint,uint)[]{(490017630,2),(114010043,1)})
        {
            items.PrepareGm(id);
            var template=items.GetGm(id)!;
            Check.Equal(1u,template.StackLimit);
            Check.Equal(id==114010043,template.InitialSealed);
            var command=new LocalGmWebCommand(new LocalGmMailGrantCommand("local",f.Account.Selected!.Id,id,count,Guid.NewGuid(),"GM mail"));
            var result=(LocalGmOutcome)await Run(command);
            Check.True(result.Result==LocalGmStatus.Granted,$"GM send {id}: {result.Reason}");
            Check.Equal(LocalGmStatus.Replay,((LocalGmOutcome)await Run(command)).Result);
            var letter=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.Attachments.Any(a=>a.Asset.Template.TemplateId==id));
            Check.Equal((int)count,letter.Attachments.Length);
            foreach(var attachment in letter.Attachments)
            {
                Check.Equal(1u,attachment.Asset.Count);
                if(id==490017630)Check.Equal((long?)letter.Created+7*86400,attachment.Asset.Attributes.ExpiresAt);
                else {Check.Equal((byte)1,attachment.Asset.Attributes.Binding);Check.Equal((byte)1,attachment.Asset.Raw119[13]);}
            }
            var claim=(LocalCommerceOutcome)await Run(new LocalMailClaimCommand(++sequence,letter.Attachments.Select(a=>a.ClaimId).ToImmutableArray()));
            Check.True(claim.Result==LocalCommerceStatus.MailClaimed,$"GM claim {id}: {claim.Reason}");
            await f.ColdUnchanged(f.Assets);
            foreach(var attachment in letter.Attachments)
            {
                var item=LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==attachment.Asset.InstanceId);
                Check.Equal(attachment.Asset.Attributes.ExpiresAt,item.Attributes.ExpiresAt);
                Check.Equal(attachment.Asset.Attributes.Binding,item.Attributes.Binding);
            }
        }
        var archived=await Receive(490023499,1);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            foreach(uint id in new uint[]{490023499,490023500,490023501,490023502,490023503})
            {
                items.PrepareGm(id);
                var ordinary=items.GetGm(id)! with {PvfGiftItem=false,ResourceExpiration=null,
                    WeaponQualification=LocalWeaponQualification.Unknown};
                var row=archived with {Template=ordinary,Attributes=new(0,0),Raw119=new byte[119].ToImmutableArray()};
                Check.True(LocalFateStageBoxes.ProjectDeadline(row));
                Check.Equal(int.MaxValue,BinaryPrimitives.ReadInt32LittleEndian(LocalAssetsModule.ItemView(row).Raw119.AsSpan(56)));
                Check.True(row.Raw119.All(b=>b==0));
                Check.True(!LocalFateStageBoxes.ProjectDeadline(row with {Template=ordinary with {ResourceHash=new string('A',64)}}));
                Check.True(!LocalFateStageBoxes.ProjectDeadline(row with {Attributes=row.Attributes with {ExpiresAt=1}}));
                if(id==490023499)
                {
                    var reward=new LocalItemTemplate(490023498,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,
                        new string('B',64)){AccountCommonInventory=true};
                    var def=FateRulesTests.Definition() with {ArchivedEventReactivated=true,
                        StageBoxes=ImmutableDictionary<uint,LocalFateBoxRule>.Empty.Add(id,new(ordinary,reward,10,1))};
                    var body=new Serve100.Protocol.PacketWriter().U16(row.Slot).U32(1).Bytes().ToImmutableArray();
                    var plan=LocalFateBoxRules.Plan(f.Account,f.Assets,def,new(++sequence,row.Slot,1,body));
                    Check.Equal(10u,plan.Granted);
                }
            }
            Check.True(!LocalFateStageBoxes.ProjectDeadline(archived));
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
