using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// 优享礼遇装备租赁 C1769：本版 etc 动态解析、12 件发放/属性/Raw119、S1769 125B、
// N1632 资格字节、拒绝不改状态、到期/换日回收与持久化。
internal static class LocalPrivilegeRentalTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Privilege rental etc maps sixteen job groups and dynamic packages",Catalog);
        yield return("Privilege C1769 grants twelve leases with attributes, 125B ACK and panel eligibility",Grant);
        yield return("Privilege rental refusals keep state and inventory unchanged",Refusals);
        yield return("Privilege lease expiry removes bag and worn pieces at the earlier deadline",Expiry);
        yield return("Privilege day rollover resets renter and leases can be chosen again",Rollover);
    }

    private static PvfResourceProvider Pvf()=>new(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
    private static byte[] RentBody(byte job,byte index,bool buff,bool auto=false)
    {
        var body=new byte[17];body[13]=job;body[14]=index;body[15]=(byte)(buff?1:0);body[16]=(byte)(auto?1:0);return body;
    }
    private static byte[] ClaimBody(int group,int key)
    {var body=new byte[21];BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13),group);BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(17),key);return body;}
    private static LocalItemAsset[] Leases(LocalAssetsSnapshot assets,byte kind)
        =>LocalItemRules.All(assets).Where(row=>row.Attributes.PrivilegeLease==kind).ToArray();
    private static ushort[] Slots(byte[] ack)
    {
        var slots=new ushort[12];
        for(int i=0;i<12;i++)slots[i]=BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(37+i*3+1));
        return slots;
    }
    private static WirePacket Frame(WirePacket[] frames,byte cls,ushort opcode)=>frames.Single(x=>x.Class==cls&&x.Opcode==opcode);

    // 真实 PVF 模板只用于资源测试：确认 16 组/66 选项/129 包与所有装备都存在。
    private static Task Catalog()
    {
        using var pvf=Pvf();
        var catalog=new LocalPrivilegeRentalCatalog(pvf);
        Check.Equal(16,catalog.GroupCount);Check.Equal(66,catalog.SelectTypeCount);Check.Equal(129,catalog.PackageCount);
        Check.True(catalog.Find(3,4,true).IsDefaultOrEmpty);Check.Equal(12,catalog.Find(3,4,false).Length);
        // etc 的 [group] 顺序不是 job id，必须按名称映射。
        Check.Equal("swordman",catalog.Jobs[0]);Check.Equal("at swordman",catalog.Jobs[11]);Check.Equal("at fighter",catalog.Jobs[7]);
        Check.Equal("at mage",catalog.Jobs[8]);Check.Equal("demonic swordman",catalog.Jobs[9]);Check.Equal("creator mage",catalog.Jobs[10]);
        Check.Equal("gun blader",catalog.Jobs[15]);
        var sword=catalog.Find(0,0,false);
        Check.Equal(12,sword.Length);
        Check.Equal(401040084u,sword[0].Item);Check.Equal(11,sword[0].Upgrade);Check.Equal((byte)7,sword[0].Forge);Check.Equal(10312123u,sword[0].Card);
        Check.Equal(400170157u,sword[1].Item);Check.Equal(0,sword[1].Upgrade);
        Check.Equal(401040073u,catalog.Find(0,0,true)[0].Item);Check.Equal(0u,catalog.Find(0,0,true)[0].Card);
        Check.Equal(401030095u,catalog.Find(11,0,false)[0].Item);
        Check.Equal(402010083u,catalog.Find(7,3,false)[0].Item);
        Check.Equal(402000082u,catalog.Find(1,0,false)[0].Item);
        Check.Equal(404000080u,catalog.Find(2,0,false)[0].Item);
        Check.Equal(406040081u,catalog.Find(10,0,false)[0].Item);
        Check.Equal(408000080u,catalog.Find(4,0,false)[0].Item);
        Check.Equal(409010078u,catalog.Find(6,0,false)[0].Item);
        Check.Equal(414010081u,catalog.Find(13,0,false)[0].Item);
        Check.Equal(416030046u,catalog.Find(15,3,false)[0].Item);
        Check.True(catalog.Find(0,200,false).IsDefaultOrEmpty);Check.True(catalog.Find(16,0,false).IsDefaultOrEmpty);
        Check.True(catalog.Entries.All(entry=>entry.Value.Length==12&&entry.Value.Select(p=>p.Item).Distinct().Count()==12));
        // 每个包里的 item 都必须能在本版 PVF 解析成非堆叠的装备/武器模板。
        var items=new LocalPvfItemTemplates(pvf);
        items.Prepare(catalog.Entries.SelectMany(entry=>entry.Value).Select(piece=>piece.Item).Distinct());
        var missing=catalog.Entries.SelectMany(entry=>entry.Value).Where(piece=>items.Get(piece.Item) is null).Select(piece=>piece.Item).Distinct().ToArray();
        Check.True(missing.Length==0,"Missing rental equipment templates: "+string.Join(",",missing));
        Check.True(catalog.Entries.SelectMany(entry=>entry.Value).All(piece=>items.Get(piece.Item)!.Kind!=LocalItemKind.Stackable));
        // 真实主套和增益套逐件走新资产校验，尤其是已有强化、锻造和附魔的武器。
        var now=DateTimeOffset.UtcNow;
        foreach(var entry in catalog.Entries)
            foreach(var piece in entry.Value)
            {
                var grant=LocalPrivilegeLeaseRules.Grant(items.Get(piece.Item)!,piece,LocalPrivilegeLeaseRules.Kind(entry.Key.Buff),nextSix(now),now);
                var row=new LocalItemAsset(Guid.Empty,grant.Template,grant.Count,0,grant.Template.FirstBagSlot,grant.Attributes,grant.Raw119,[]);
                Check.True(LocalPrivilegeLeaseRules.NewLease(row)&&LocalItemRules.SupportedNew(row),$"Unsupported rental piece: {entry.Key}, {piece.Item}");
            }
        // 12 件彼此不争用同一穿戴槽（参照台湾 PlanPrivilegeLease 的 12 个独立穿戴位）。
        foreach(var entry in catalog.Entries.Where(entry=>entry.Key.Buff==false))
        {
            var worn=entry.Value.Select(piece=>items.Get(piece.Item)!).Select(t=>t.Kind==LocalItemKind.Weapon?(ushort)12:t.WornSlot).ToArray();
            Check.True(worn.Distinct().Count()==12,$"Rental package shares a worn slot: {entry.Key}");
        }
        return Task.CompletedTask;
    }

    private static async Task Grant()
    {
        await using var flow=await RentalFlow.Open("rent-grant");
        // 换装扣除旧件时通用资产层也会按系统时钟校验有效期。
        flow.F.Time.Now=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).AddDays(1);
        await flow.BuyAsync();
        var f=flow.F;var character=f.Account.Selected!;byte job=character.Job;
        var pieces=flow.Catalog.Find(job,0,false);
        Check.Equal(12,pieces.Length);
        var privilege=f.Account.Premium.Privilege;
        long end=LocalPrivilegeLeaseRules.End(privilege,f.Time.Now);
        Check.Equal(f.Time.Now.ToUnixTimeSeconds()+30*86400,privilege.ExpiresAt);
        Check.True(nextSix(f.Time.Now)==end);
        var beforeRevision=f.Assets.Revision;
        var frames=await flow.Send(LocalPrivilegePackets.RentOpcode,RentBody(job,0,false,auto:true));
        var ack=Frame(frames,1,1769).Body;
        Check.True(ack.Length==125,$"C1769 expected 125 bytes, got {ack.Length}: {flow.LastResult}");
        Check.Equal((byte)1,ack[0]);
        for(int i=1;i<=120;i++)if(i is <37 or >=73)Check.Equal((byte)0xFF,ack[i]);
        for(int i=121;i<125;i++)Check.Equal((byte)0,ack[i]);
        var slots=Slots(ack);
        var leases=Leases(f.Assets,9);
        Check.Equal(12,leases.Length);
        Check.Equal(beforeRevision+1,f.Assets.Revision);
        for(int i=0;i<12;i++)
        {
            int at=37+i*3;
            Check.Equal((byte)0,ack[at]);
            var row=leases.Single(x=>x.Slot==slots[i]);
            Check.True(row.Location==0);
            Check.Equal(pieces[i].Item,row.Template.TemplateId);
            Check.Equal((byte)pieces[i].Upgrade,row.Attributes.Reinforcement);
            Check.Equal(pieces[i].Forge,row.Attributes.Forge);
            Check.Equal(pieces[i].Card,row.Attributes.Enchantment);
            Check.Equal((byte)0,row.Attributes.EnchantUpgradeCount);
            Check.Equal((byte)9,row.Attributes.PrivilegeLease);
            Check.True(row.Attributes.DisjointRestricted&&row.Attributes.EpicExchangeInstance&&row.Attributes.BanTransportStone);
            Check.Equal(end,row.Attributes.ExpiresAt);
            Check.Equal(row.Template.MaximumDurability,row.Attributes.Durability);
            Check.Equal((byte)pieces[i].Upgrade,row.Raw119[10]);
            Check.Equal(pieces[i].Forge,row.Raw119[0x57]);
            Check.Equal(pieces[i].Card,BinaryPrimitives.ReadUInt32LittleEndian(row.Raw119.AsSpan(14,4)));
            Check.Equal((byte)0,row.Raw119[18]);
            Check.Equal((int)end,BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4)));
            Check.Equal(row.Attributes.Binding,row.Raw119[13]);
            Check.True(LocalPrivilegeLeaseRules.NewLease(row),"lease piece must be a complete supported new asset");
            Check.True(!LocalPrivilegeLeaseRules.NewLease(row with {Raw119=row.Raw119.SetItem(10,(byte)(row.Raw119[10]^1))}),
                "lease reinforcement byte must agree with its attribute");
        }
        // 穿戴/背包 N13 先于 ACK1769，ACK 之后才是刷新后的 N1632。
        int wornAt=Array.FindIndex(frames,x=>x.Class==0&&x.Opcode==13&&x.Body.AsSpan().SequenceEqual(LocalAssetsModule.WornPacket(f.Assets)));
        int bagAt=Array.FindIndex(frames,x=>x.Class==0&&x.Opcode==13&&x.Body.AsSpan().SequenceEqual(LocalAssetsModule.BagPacket(f.Assets)));
        int ackAt=Array.FindIndex(frames,x=>x.Class==1&&x.Opcode==1769);
        int panelAt=Array.FindIndex(frames,x=>x.Class==0&&x.Opcode==1632);
        Check.True(wornAt>=0&&bagAt>=0&&ackAt>=0&&panelAt>=0,"rental must send worn, bag, ACK and panel");
        Check.True(wornAt<ackAt&&bagAt<ackAt&&ackAt<panelAt,"rental packet order is worn/bag, ACK1769, N1632");
        var panel=frames[panelAt].Body;Check.Equal(26,panel.Length);
        Check.Equal((byte)0,panel[0]);Check.Equal((byte)1,panel[25]); // 当前角色即今日租用者：仍可租其它套装
        Check.Equal((byte)1,panel[8]);
        var state=f.Account.Premium.Privilege;
        Check.Equal((int)character.Id,state.Renter);Check.Equal(0,state.Main);Check.Equal(-1,state.Buff);
        Check.Equal(LocalPrivilegeRules.Day(f.Time.Now),state.LastDay);
        // 落库后由新 store 实例读回：账号资格与 12 件租件都在。
        var cold=SqliteStateStore.OpenPlayers(f.Path,Path.GetDirectoryName(f.Path)!,clock:f.Time);
        var reloaded=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(state,reloaded.Premium.Privilege);
        var reloadedAssets=await cold.ReadAssetsAsync(reloaded,default);
        var back=Leases(reloadedAssets,9);Check.Equal(12,back.Length);
        Check.True(slots.Order().SequenceEqual(back.Select(x=>x.Slot).Order()),"persisted lease slots differ from ACK");

        // 同角色当日可再租增益套；主套保留，Renter 不变。
        var buffPieces=flow.Catalog.Find(job,0,true);
        var buffFrames=await flow.Send(LocalPrivilegePackets.RentOpcode,RentBody(job,0,true));
        var buffAck=Frame(buffFrames,1,1769).Body;Check.Equal((byte)1,buffAck[0]);
        Check.Equal(12,Leases(f.Assets,10).Length);Check.Equal(12,Leases(f.Assets,9).Length);
        var buffSlots=Slots(buffAck);
        var buffLeases=Leases(f.Assets,10);
        for(int i=0;i<12;i++)
        {
            var row=buffLeases.Single(x=>x.Slot==buffSlots[i]);
            Check.Equal(buffPieces[i].Item,row.Template.TemplateId);
            Check.Equal((byte)10,row.Attributes.PrivilegeLease);
            Check.Equal(end,row.Attributes.ExpiresAt);
        }
        var both=f.Account.Premium.Privilege;
        Check.Equal((int)character.Id,both.Renter);Check.Equal(0,both.Main);Check.Equal(0,both.Buff);

        // 同类型不同 index：替换旧主套 12 件，增益套保持；同 index 重复再被拒。
        var secondPieces=flow.Catalog.Find(job,1,false);
        var secondFrames=await flow.Send(LocalPrivilegePackets.RentOpcode,RentBody(job,1,false));
        var secondAck=Frame(secondFrames,1,1769).Body;Check.True(secondAck[0]==1,$"C1769 replace: {flow.LastResult}");
        var secondLeases=Leases(f.Assets,9);
        Check.Equal(12,secondLeases.Length);
        Check.True(secondLeases.Select(r=>r.Template.TemplateId).OrderBy(x=>x).SequenceEqual(secondPieces.Select(p=>p.Item).OrderBy(x=>x)),
            "different main index must replace the old main set");
        Check.Equal(12,Leases(f.Assets,10).Length);
        var replaced=f.Account.Premium.Privilege;Check.Equal(1,replaced.Main);Check.Equal(0,replaced.Buff);
        var revision=f.Assets.Revision;var savedState=f.Account.Premium.Privilege;
        var repeat=await flow.Send(LocalPrivilegePackets.RentOpcode,RentBody(job,1,false));
        Check.Bytes([0,20],Frame(repeat,1,1769).Body);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(savedState,f.Account.Premium.Privilege);
        Check.Equal(12,Leases(f.Assets,9).Length);
    }

    private static async Task Refusals()
    {
        // 1) 无特权：不发放、不改资产，回 [0,20]；面板显示未生效且不可租。
        await using(var none=await RentalFlow.Open("rent-none"))
        {
            var f=none.F;var before=f.Assets.Revision;var character=f.Account.Selected!;
            var frames=await none.Send(LocalPrivilegePackets.RentOpcode,RentBody(character.Job,0,false));
            Check.Bytes([0,20],Frame(frames,1,1769).Body);
            Check.Equal(before,f.Assets.Revision);Check.Equal(LocalPrivilegeState.Empty,f.Account.Premium.Privilege);
            Check.Equal(0,LocalItemRules.All(f.Assets).Count(r=>r.Attributes.PrivilegeLease!=0));
            var panel=Frame(frames,0,1632).Body;Check.Equal((byte)2,panel[0]);Check.Equal((byte)0,panel[25]);
        }
        // 2) 已开通后：非本职业、无效 index、同 index 重复、其他角色占用都拒绝且不改状态。
        await using var flow=await RentalFlow.Open("rent-refuse");
        await flow.BuyAsync();
        var fx=flow.F;var me=fx.Account.Selected!;
        var revision=fx.Assets.Revision;var state=fx.Account.Premium.Privilege;
        byte other=(byte)((me.Job+1)%16);
        var wrongJob=await flow.Send(LocalPrivilegePackets.RentOpcode,RentBody(other,0,false));
        Check.Bytes([0,20],Frame(wrongJob,1,1769).Body);
        Check.Equal(revision,fx.Assets.Revision);Check.Equal(state,fx.Account.Premium.Privilege);
        Check.Equal(0,Leases(fx.Assets,9).Length);
        var badIndex=await flow.Send(LocalPrivilegePackets.RentOpcode,RentBody(me.Job,255,false));
        Check.Bytes([0,20],Frame(badIndex,1,1769).Body);
        Check.Equal(revision,fx.Assets.Revision);Check.Equal(state,fx.Account.Premium.Privilege);
        // 非法请求长度/标志也只回失败。
        var shortBody=await flow.Send(LocalPrivilegePackets.RentOpcode,new byte[16]);
        Check.Bytes([0,20],Frame(shortBody,1,1769).Body);
        var badFlagBody=RentBody(me.Job,0,false);badFlagBody[15]=2;
        var badFlag=await flow.Send(LocalPrivilegePackets.RentOpcode,badFlagBody);
        Check.Bytes([0,20],Frame(badFlag,1,1769).Body);
        Check.Equal(revision,fx.Assets.Revision);Check.Equal(state,fx.Account.Premium.Privilege);

        // 先由当前角色租主套，再建第二角色并切换：当日占用拒绝。
        var first=await flow.Send(LocalPrivilegePackets.RentOpcode,RentBody(me.Job,0,false));
        Check.Equal((byte)1,Frame(first,1,1769).Body[0]);
        var rented=fx.Account.Premium.Privilege;Check.Equal((int)me.Id,rented.Renter);
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var account=fx.Account;
        using(var list=await fx.Store.PrepareSaveAsync(account,account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();account=list.Proposed;}
        using(var write=await fx.Store.PrepareCreateAsync(account,"RentalAlt",template,1,default)){write.Commit();account=write.Proposed;}
        var alt=account.Characters.Single(c=>c.Name=="RentalAlt");
        using(var write=await fx.Store.PrepareSaveAsync(account,account with {Selected=alt,Phase=LocalEntryPhase.TownReady},false,default))
        {write.Commit();account=write.Proposed;}
        await fx.Reseed(account);
        var altRevision=fx.Assets.Revision;
        var occupied=await flow.Send(LocalPrivilegePackets.RentOpcode,RentBody(alt.Job,0,false));
        Check.Bytes([0,20],Frame(occupied,1,1769).Body);
        Check.Equal(altRevision,fx.Assets.Revision);
        Check.Equal((int)me.Id,fx.Account.Premium.Privilege.Renter);
        Check.Equal(0,Leases(fx.Assets,9).Length);
        var occupiedPanel=Frame(occupied,0,1632).Body;Check.Equal((byte)0,occupiedPanel[0]);Check.Equal((byte)0,occupiedPanel[25]);
    }

    private static async Task Expiry()
    {
        await using var flow=await RentalFlow.Open("rent-expiry");
        await flow.BuyAsync();
        var f=flow.F;var character=f.Account.Selected!;byte job=character.Job;
        // 把特权到期改到当天 1 小时后，验证租件到期=min(次日06:00, 特权到期)。
        var shortState=f.Account.Premium.Privilege with {ExpiresAt=f.Time.Now.ToUnixTimeSeconds()+3600};
        f.Write("s9a1_privilege_service",JsonSerializer.Serialize(shortState));
        var account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        await f.Reseed(account);
        // 玩家自有装备（非租赁标记）同样放在背包，回收时不得误删。
        var ownedTemplate=new LocalItemTemplate(999001,LocalItemKind.Equipment,9,64,13,1,100,1,ushort.MaxValue,new string('B',64)){WornSlotIsNative=true};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(ownedTemplate,1,f.Time.Now)),default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        var ownedId=LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==999001).InstanceId;
        var rented=await flow.Send(LocalPrivilegePackets.RentOpcode,RentBody(job,0,false));
        Check.Equal((byte)1,Frame(rented,1,1769).Body[0]);
        long end=shortState.ExpiresAt;
        var leases=Leases(f.Assets,9);Check.Equal(12,leases.Length);
        Check.True(leases.All(row=>row.Attributes.ExpiresAt==end),"lease must expire at the earlier privilege deadline");
        // 把其中一件装备穿到身上，验证穿戴中的到期租件同样被回收。
        var wornTarget=leases.First(row=>row.Template.Kind==LocalItemKind.Equipment);
        var moved=LocalItemRules.All(f.Assets).Select(row=>row.InstanceId==wornTarget.InstanceId?row with {Location=3,Slot=row.Template.WornSlot}:row).ToArray();
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,LocalItemRules.WithItems(f.Assets,moved),default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        Check.True(Leases(f.Assets,9).Any(row=>row.Location==3));
        // 超过特权到期时间；下一次 C1632 入口自动回收。
        f.Time.Now=DateTimeOffset.FromUnixTimeSeconds(end+1).ToOffset(TimeSpan.FromHours(8));
        var frames=await flow.Send(LocalPrivilegePackets.PanelOpcode,ClaimBody(9,0));
        Check.Equal(0,LocalItemRules.All(f.Assets).Count(row=>row.Attributes.PrivilegeLease!=0));
        Check.True(LocalItemRules.All(f.Assets).Any(row=>row.InstanceId==ownedId&&row.Template.TemplateId==999001),"player-owned equipment must survive lease cleanup");
        Check.True(f.Account.Selected!.Worn.All(row=>row.Attributes.PrivilegeLease==0));
        Check.True(frames.Any(x=>x.Class==0&&x.Opcode==13&&x.Body.AsSpan().SequenceEqual(LocalAssetsModule.BagPacket(f.Assets))),"cleanup must refresh the bag");
        Check.True(frames.Any(x=>x.Class==0&&x.Opcode==13&&x.Body.AsSpan().SequenceEqual(LocalAssetsModule.WornPacket(f.Assets))),"cleanup must refresh worn equipment");
        var panel=Frame(frames,0,1632).Body;Check.Equal((byte)2,panel[0]);Check.Equal((byte)0,panel[25]);
        // 落库读回：到期的租件不会复活，自有装备仍在。
        var cold=SqliteStateStore.OpenPlayers(f.Path,Path.GetDirectoryName(f.Path)!,clock:f.Time);
        var reloaded=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var reloadedAssets=await cold.ReadAssetsAsync(reloaded,default);
        Check.Equal(0,LocalItemRules.All(reloadedAssets).Count(row=>row.Attributes.PrivilegeLease!=0));
        Check.True(LocalItemRules.All(reloadedAssets).Any(row=>row.InstanceId==ownedId));
    }

    private static async Task Rollover()
    {
        await using var flow=await RentalFlow.Open("rent-rollover");
        await flow.BuyAsync();
        var f=flow.F;var character=f.Account.Selected!;byte job=character.Job;
        var first=await flow.Send(LocalPrivilegePackets.RentOpcode,RentBody(job,0,false));
        Check.Equal((byte)1,Frame(first,1,1769).Body[0]);
        var leased=Leases(f.Assets,9);Check.Equal(12,leased.Length);
        var end=leased[0].Attributes.ExpiresAt;
        Check.True(nextSix(f.Time.Now)==(end??0));
        var before=f.Account.Premium.Privilege;
        Check.Equal((int)character.Id,before.Renter);Check.Equal(0,before.Main);
        // 次日 06:00 换日：面板入口先回收旧租件，再登记登录日并重置资格。
        f.Time.Now=DateTimeOffset.FromUnixTimeSeconds(end!.Value).ToOffset(TimeSpan.FromHours(8));
        var frames=await flow.Send(LocalPrivilegePackets.PanelOpcode,ClaimBody(9,0));
        Check.Equal(0,LocalItemRules.All(f.Assets).Count(row=>row.Attributes.PrivilegeLease!=0));
        var state=f.Account.Premium.Privilege;
        Check.Equal(0,state.Renter);Check.Equal(-1,state.Main);Check.Equal(-1,state.Buff);
        Check.Equal(before.Days+1,state.Days);
        Check.Equal(LocalPrivilegeRules.Day(f.Time.Now),state.LastDay);
        var panel=Frame(frames,0,1632).Body;Check.Equal((byte)0,panel[0]);Check.Equal((byte)1,panel[25]); // Renter==0：今日可租
        // 换日后同一角色重新租用成功，并写入新的资格。
        var again=await flow.Send(LocalPrivilegePackets.RentOpcode,RentBody(job,0,false));
        Check.Equal((byte)1,Frame(again,1,1769).Body[0]);
        Check.Equal(12,Leases(f.Assets,9).Length);
        var renewed=f.Account.Premium.Privilege;Check.Equal((int)character.Id,renewed.Renter);Check.Equal(0,renewed.Main);
        Check.True(nextSix(f.Time.Now)==(Leases(f.Assets,9)[0].Attributes.ExpiresAt??0));
    }

    private static long nextSix(DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
        if(reset<=local)reset=reset.AddDays(1);
        return reset.ToUnixTimeSeconds();
    }

    private sealed class Pass:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>ValueTask.FromResult(new RouteResult("accepted"));
    }
    private sealed class Shop:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity==LocalPrivilegeRules.Commodity
            ?LocalPrivilegeRules.Offer:throw new InvalidDataException("Unknown product");
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    // 测试租件用受控模板：首件为武器，其余 11 件落在互不冲突的普通穿戴槽；等级门槛为 1，
    // 这样低等级夹具角色也能把租件穿到身上，验证穿戴中的到期回收。真实资源存在性由 Catalog 用例核对。
    private sealed class RentalTemplates:ILocalItemTemplates
    {
        private readonly Dictionary<uint,LocalItemTemplate> _templates=new();
        public RentalTemplates(LocalPrivilegeRentalCatalog catalog)
        {
            ushort[] worn=[13,14,15,16,17,18,19,20,21,22,23];
            foreach(var entry in catalog.Entries)
                for(int i=0;i<entry.Value.Length;i++)
                {
                    var piece=entry.Value[i];
                    if(_templates.ContainsKey(piece.Item))continue;
                    bool weapon=i==0;
                    _templates[piece.Item]=new(piece.Item,weapon?LocalItemKind.Weapon:LocalItemKind.Equipment,9,64,
                        weapon?(ushort)12:worn[i-1],1,100,1,ushort.MaxValue,new string('A',64)){WornSlotIsNative=!weapon};
                }
        }
        public LocalItemTemplate? Get(uint template)=>_templates.GetValueOrDefault(template);
    }

    private sealed class RentalFlow:IAsyncDisposable
    {
        public required ActivityFixture F;
        public required PvfResourceProvider Pvf;
        public required LocalPrivilegeRentalCatalog Catalog;
        public required Dictionary<ushort,IFrameHandler> Routes;
        public ushort Sequence=1;
        public RouteResult? LastResult;
        public async Task<WirePacket[]> Send(ushort opcode,byte[] body)
        {
            F.Frames.Clear();
            LastResult=await Routes[opcode].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,Sequence++,body),
                TransportKind.Game,PacketDirection.ClientToServer),F.Context,default);
            return F.Frames.ToArray();
        }
        public async Task BuyAsync()
        {
            var rich=F.Assets with {Cera=20000};
            using(var wallet=await F.Store.PrepareGameplayChangeAsync(F.Account,F.Assets,F.Account.Selected!,
                LocalAssetMutations.PlanChange(F.Account,F.Assets,[],[],new(Cera:20000-F.Assets.Cera)),default))
            {wallet.Commit();await F.Reseed(wallet.ProposedAccount);}
            Check.Equal(rich.Cera,F.Assets.Cera);
            var buy=(LocalCommerceOutcome)(await F.Session.SubmitAsync(new LocalCashBuyCommand(900,LocalPrivilegeRules.Commodity)
                {Selections=[new(LocalPrivilegeRules.Commodity,0,255,255)]})).Outcome!;
            Check.True(buy.Result==LocalCommerceStatus.CashBought,buy.Reason??buy.Status);
            Check.True(F.Account.Premium.Privilege.Active(F.Time.Now));
        }
        public static async Task<RentalFlow> Open(string name)
        {
            var pvf=Pvf();var catalog=new LocalPrivilegeRentalCatalog(pvf);var templates=new RentalTemplates(catalog);
            ActivityFixture? f=null;
            f=await ActivityFixture.New(name,(store,inner,clock)=>new LocalCommerceExecutor(store,new Shop(),templates,
                new LocalPrivilegeExecutor(store,templates,new LocalTeleportExecutor(store,new LocalTeleportTests.Catalog(),new LocalTeleportTests.Towns(),
                    new LocalAssetsExecutor(store,inner,templates),()=>clock.Now.ToUnixTimeMilliseconds()),()=>clock.Now,rentals:catalog),clock:()=>clock.Now));
            var routes=LocalPrivilegeModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,38),new Pass())],_=>{ },()=>f.Time.Now,
                rentals:catalog,prepareItems:_=>{ }).ToDictionary(x=>x.Key.Opcode,x=>x.Value);
            return new RentalFlow{F=f,Pvf=pvf,Catalog=catalog,Routes=routes};
        }
        public async ValueTask DisposeAsync()
        {
            Pvf.Dispose();
            await F.DisposeAsync();
        }
    }
}
