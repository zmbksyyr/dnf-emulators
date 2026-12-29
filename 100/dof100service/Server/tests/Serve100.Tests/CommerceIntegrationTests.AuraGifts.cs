using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    public static IEnumerable<(string,Func<Task>)> FullAuraGiftCases()
    {
        yield return("Gift aura actual three boxes every candidate TCP rollback replay sockets and cold restore",ActualAuraGifts);
        yield return("Gift aura timed model rows and dragon nested boxes actual PVF preserve all choices and expiry",ActualTimedAuraGifts);
        yield return("Gift avatar Spring 2021 captured C160 grants eight costume parts and a weapon with no ability",ActualSpringAvatarGift);
    }
    private static Task ActualSpringAvatarGift()
    {
        const uint box=490707999;
        // Native C160 sequence 2217, quick slot 5. Nine choices, weapon ability FF and five padding bytes.
        byte[] wire=Convert.FromHexString("0500010000000000A22BEF176952EF175579EF171DB6EE173168EE1720DDEE17228FEE175304EF1723EEEF17"+
            "09A22BEF17046952EF17045579EF17021DB6EE17023168EE170920DDEE1704228FEE17005304EF170023EEEF17FF000000000000");
        var native=NativeGameCodec.Enabled;bool strict=ResourcePins.Strict;
        using var config=EffectiveConfiguration.Load(Program.Root);
        try
        {
            NativeGameCodec.Enabled=true;
            _=LocalCommerceModule.Routes().ToArray();
            Check.Equal(96,wire.Length);
            var request=LocalCommercePackets.ReadGiftBoxUse(NativePaddedRequestTests.Selected(160,wire,wire[..91]).Body);
            Check.Equal((ushort)5,request.Slot);
            Check.True(!request.Random&&request.OpenCount==1);
            var command=new LocalCashPackageOpenCommand(2217,request.Slot)
            {
                RequestOpcode=160,Category=request.Category,Subcategory=request.Subcategory,
                Candidates=request.Candidates.Select(c=>new LocalGiftBoxRequestChoices(
                    c.Items.Select(id=>new LocalGiftBoxSelection(id,0)).ToImmutableArray(),
                    c.Attributes.Select(a=>new LocalGiftBoxAttributeSelection(a.TemplateId,a.Ability)).ToImmutableArray())).ToImmutableArray()
            };
            ResourcePins.Strict=!string.Equals(config.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
            using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
            var catalog=new LocalPvfGiftBoxCatalog(provider);catalog.Prepare([box]);
            var definition=catalog.Get(box)??throw new InvalidDataException(catalog.UnavailableReasons.GetValueOrDefault(box));
            var choices=LocalGiftBoxRules.ResolveChoices(command,definition.SelectionCount);
            Check.Equal(9,choices.Items.Length);
            Check.Equal(9,choices.Attributes.Length);
            Check.Equal((byte)255,choices.Attributes[^1].Ability);
            var (account,before)=GiftState(definition.Template);
            account=account with {Selected=account.Selected! with {Level=100}};
            before=before with {Items=[GiftRow(definition.Template,request.Slot)]};
            var invalid=choices.Attributes.SetItem(0,choices.Attributes[0] with {Ability=255});
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,request.Slot,choices.Items,definition,GiftNow,
                request.Category,request.Subcategory,invalid));
            var plan=LocalGiftBoxRules.Plan(account,before,request.Slot,choices.Items,definition,GiftNow,
                request.Category,request.Subcategory,choices.Attributes);
            Check.Equal(1,plan.Debits.Length);
            Check.True(!LocalItemRules.All(plan.Assets).Any());
            var avatars=plan.Character.Gameplay.SpecialAssets.Items;
            Check.Equal(9,avatars.Length);
            Check.Equal(9,avatars.Select(a=>a.Slot).Distinct().Count());
            foreach(var selected in choices.Attributes)
            {
                var piece=avatars.Single(a=>a.Template.TemplateId==selected.TemplateId);
                Check.True(piece.Avatar is not null);
                byte expected=selected.Ability==255?(byte)0:selected.Ability;
                Check.Equal((ushort)expected,piece.Attributes.Durability);
                Check.Equal(expected,piece.Core153[11]);
            }
            return Task.CompletedTask;
        }
        finally{NativeGameCodec.Enabled=native;ResourcePins.Strict=strict;}
    }
    private const string BaseGiftAura="[equipment type]\n`[aurora avatar]` 0\n[usable job]\n`[all]`\n[attach type]\n`[trade]`\n";
    private static Task GiftAuraModels()
    {
        foreach(bool sockets in new[]{false,true})
        {
            string text=BaseGiftAura+(sockets?"[emblem socket default]\n`[M socket]` `[M socket]`\n[/emblem socket default]\n":"");
            var product=LocalPvfGiftSpecialResources.Parse(990123,text,Hash,3);
            var grant=LocalGiftSpecialRewards.Create(product,0,GiftNow,123);
            Check.Equal((ushort)9,grant.Template.WornSlot);Check.True(grant.Attributes.ExpiresAt is null);
            Check.Equal(sockets?30:0,grant.Avatar!.Sockets.Length);
            if(sockets){Check.Equal((ushort)0xFFEF,BinaryPrimitives.ReadUInt16LittleEndian(grant.Avatar.Sockets.AsSpan()));Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(grant.Avatar.Sockets.AsSpan()[2..]));}
            var timed=LocalPvfGiftSpecialResources.Parse(990123,text+"[usable period]\n15\n",Hash,3,verifiedLifetimeSeconds:15*86400);
            Check.Equal(GiftNow.ToUnixTimeSeconds()+15*86400,LocalGiftSpecialRewards.Create(timed,0,GiftNow).Attributes.ExpiresAt!.Value);

        }

        return Task.CompletedTask;
    }
    private sealed class AuraGiftItems(LocalGiftBoxDefinition definition):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==definition.Template.TemplateId?definition.Template:
            definition.Categories.SelectMany(c=>c.Rewards).Concat(definition.RandomPools.SelectMany(p=>p.Entries.Select(e=>e.Reward)))
                .FirstOrDefault(r=>r.TemplateId==id)?.Template??new Items().Get(id);
    }
    private static async Task ActualAuraGifts()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalPvfGiftBoxCatalog(provider);catalog.Prepare([490709340,490705182,490705183]);
        foreach(uint box in new uint[]{490709340,490705182,490705183})
        {
            var definition=catalog.Get(box)??throw new InvalidDataException(catalog.UnavailableReasons.GetValueOrDefault(box));
            var rewards=definition.RandomUse?definition.RandomPools.Single().Entries.Select(x=>x.Reward).ToArray():definition.Categories.Single().Rewards.ToArray();
            Check.Equal(box==490709340?1:box==490705182?4:3,rewards.Length);
            foreach(var reward in rewards)
            {
                Check.True(reward.UnavailableReason is null,reward.UnavailableReason??"");
                var product=reward.SpecialProduct??throw new InvalidDataException("Aura reward has no complete special factory");
                var grant=LocalGiftSpecialRewards.Create(product,0,GiftNow,123);
                Check.Equal((ushort)9,product.Template.WornSlot);Check.True(grant.Attributes.ExpiresAt is null);
                Check.Equal(box==490709340?0:30,grant.Avatar!.Sockets.Length);
                var (account,assets)=GiftState(definition.Template);
                var obtained=LocalGiftBoxRules.Grant(definition.Template,1,GiftNow);
                assets=assets with {Items=[assets.Items.Single() with {Attributes=obtained.Attributes,Raw119=obtained.Raw119}]};
                var plan=LocalGiftBoxRules.Plan(account,assets,65,definition.RandomUse?[]:[new(reward.TemplateId,0)],definition,GiftNow,random:_=>0);
                Check.Equal(1,plan.Character.Gameplay.SpecialAssets.Items.Length);Check.Equal(reward.TemplateId,plan.Character.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);
            }
            await VerifyAuraGiftTcp(definition,rewards[0]);
        }
    }

    private static async Task VerifyAuraGiftTcp(LocalGiftBoxDefinition definition,LocalGiftBoxReward reward,long? expectedSeconds=null)
    {
            string folder=Path.Combine(Program.Work,"aura-gift-"+definition.Template.TemplateId);Directory.CreateDirectory(folder);string path=Path.Combine(folder,"commerce.db");await Seed(path);
            var store=new SqliteStateStore(path);LocalAccountSnapshot seeded;
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();seeded=login.Proposed;}
            using(var select=await store.PrepareSaveAsync(seeded,seeded with {Phase=LocalEntryPhase.TownReady,Selected=seeded.Characters.Single()},false,default))
            {select.Commit();seeded=select.Proposed;}
            var before=await store.ReadAssetsAsync(seeded,default);
            var source=LocalGiftBoxRules.Grant(definition.Template,1,DateTimeOffset.UtcNow);
            var added=LocalAssetMutations.PlanChange(seeded,before,[],[source],new());
            using(var write=await store.PrepareGameplayChangeAsync(seeded,before,seeded.Selected!,added,default)){write.Commit();seeded=write.ProposedAccount;}
            using(var exit=await store.PrepareSaveAsync(seeded,seeded with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
            LocalSpecialAssetsState committed;
            bool avatar=reward.SpecialProduct is not null;
            await using(var fixture=await Fixture.Create(folder,commerce:new GiftCatalog(definition),items:new AuraGiftItems(definition)))
            {
                using var socket=await fixture.Open();await Enter(socket);
                var initial=await fixture.Store.ReadAssetsAsync(fixture.Account,default);ushort slot=initial.Items.Single(x=>x.Template.TemplateId==definition.Template.TemplateId).Slot;
                byte[] body=definition.RandomUse?new PacketWriter().U16(slot).U32(1).Bytes():new PacketWriter().U16(slot).U32(1).U8(0).U8(0).U32(reward.TemplateId).U8(0).U8(0).Bytes();
                if(!definition.RandomUse&&reward.SpecialProduct?.Abilities.Count>1)
                    body=new PacketWriter().U16(slot).U32(1).U8(0).U8(0).U32(reward.TemplateId).U8(1).U32(reward.TemplateId).U8(0).U8(0).Bytes();
                Sql(path,"CREATE TRIGGER aura_gift_failure BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'aura gift rollback'); END");
                await Send(socket,160,body,91);Check.Equal((byte)0,(await Expected(socket,1,160,91)).Body[0]);
                Check.True(LocalItemRules.SameAssets(initial,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
                Sql(path,"DROP TRIGGER aura_gift_failure");
                async Task Opened(ushort sequence)
                {
                    await Send(socket,160,body,sequence);Check.Equal((byte)1,(await Expected(socket,1,160,sequence)).Body[0]);
                    await Expected(socket,0,13,sequence);if(avatar)Check.Equal((byte)1,(await Expected(socket,0,13,sequence)).Body[0]);
                }
                await Opened(92);long revision=fixture.Account.Selected!.Revision;await Opened(92);Check.Equal(revision,fixture.Account.Selected.Revision);
                committed=fixture.Account.Selected.Gameplay.SpecialAssets;Check.Equal(avatar?1:0,committed.Items.Length);
                if(!avatar)Check.Equal(reward.Count,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Items.Single().Count);
                if(expectedSeconds is {} seconds){var item=committed.Items.Single();Check.True(item.Attributes.ExpiresAt is {} expiry&&Math.Abs(expiry-DateTimeOffset.UtcNow.ToUnixTimeSeconds()-seconds)<30);Check.Equal(item.Attributes.ExpiresAt!.Value,(long)BinaryPrimitives.ReadInt32LittleEndian(item.Core153.AsSpan()[56..]));}
                Check.True((await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Items.All(x=>x.Template.TemplateId!=definition.Template.TemplateId));
            }
            var cold=new SqliteStateStore(path);using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default))
            {Check.True(LocalSpecialAssetsRules.SameState(committed,login.Proposed.Characters.Single().Gameplay.SpecialAssets));}
    }
}
