#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115StudyCredit
{
    public const uint Item=490025699;
    public static bool Matches(PvfContentRecord? script)
    {
        if(script is null || script.Id!=Item || script.Path.Replace('\\','/')!="stackable/490025001/chn_490025699.stk")return false;
        bool Row(string tag,params object[] expected)
        {
            if(!script.Sections.TryGetProperty(tag,out var rows) || rows.ValueKind!=JsonValueKind.Array || rows.GetArrayLength()!=1 ||
                rows[0].ValueKind!=JsonValueKind.Array || rows[0].GetArrayLength()!=expected.Length)return false;
            for(int i=0;i<expected.Length;i++)
            {
                var value=rows[0][i];
                if(expected[i] is int n ? value.ValueKind!=JsonValueKind.Number || !value.TryGetInt32(out int v) || v!=n :
                    value.ValueKind!=JsonValueKind.String || value.GetString()!=(string)expected[i])return false;
            }
            return true;
        }
        return Row("[stackable type]","[waste]",0) && Row("[action type]","[event action]",4180,1) &&
            Row("[attach type]","[account]") && Row("[impossible contents]","ban redeemitem") &&
            Row("[action usable place]","[seria room]","[village]") && Row("[minimum level]",1) && Row("[usable job]","[all]") &&
            !script.Sections.TryGetProperty("[use action packet]",out _);
    }

    // The pinned description explicitly credits one point. No redemption, skill, entry or timed stat is implied.
    public static InventoryUseResult Use(CharacterRecord role,SqliteInventoryStore store,Cn115Inventory bags,
        PvfContentRecord script,InventoryItemRecord source,StackableUseCn115.Request request,string key,byte[] identity,
        TimeProvider clock,Action requireTown)
    {
        if(!Matches(script) || !role.TutorialCompleted || role.Level<1 || source.Item!=Item || request.Item!=Item || request.Instance!=source.Instance || request.Slot!=source.Address.Slot || request.Space!=source.Address.Space ||
            source.Address.Space!=0 || source.Address.Slot<3 || source.State.Length!=212 || source.Sockets.Length!=0 ||
            source.Auxiliary.Length!=0 || source.Fusion is {Length:>0} || BinaryPrimitives.ReadInt16LittleEndian(source.State)!=source.Address.Slot ||
            BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2))!=Item || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6))!=1)
            throw new InvalidDataException("Invalid study item");
        void Current()
        {
            requireTown();var now=clock.GetUtcNow();
            if(bags.LocalCalendar?.ReadItemDates(script).MayUse(now)!=true || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(Cn115ItemExpiration.Offset)) is 0 or uint.MaxValue ||
                Cn115ItemExpiration.IsExpired(source.State,null,now,false))throw new InvalidDataException("Study item unavailable");
        }
        Current();
        return store.UseOnceValidated(Current,role.AccountId,role.Id,key,identity,source,null,Array.Empty<InventoryGrant>(),
            StackableUseCn115.BuildSuccess(request),nowSeconds:clock.GetUtcNow().ToUnixTimeSeconds(),ensureCurrentSelection:Current,
            commitDomain:(db,tx)=>SqliteWindowActivityStore.CreditStudy(db,tx,role.AccountId,role.Id,source.Instance,key,clock.GetUtcNow().ToUnixTimeSeconds()))
            ?? throw new InvalidDataException("Study credit did not commit");
    }
}

public sealed partial class Cn115WindowActivities
{
    // [SERVER_POLICY] The unlisted native stages are not simulated. A real 9607 settlement is required.
    private WindowOutcome Study(SqliteWindowActivityStore.Session session,string[] args)
    {
        var (points,claimed,eligible)=session.StudyStatus();
        if(args.Length==1)return new(true,$"[精灵战歌·单机] 账号研究点 {points}。"+(claimed?"已领取。":eligible?"可用 !study claim 领取。":"通关9607后可领取。"));
        if(args is not ["!study","claim"])return new(false,"[精灵战歌·单机] 请使用 !study 或 !study claim。");
        if(claimed)return new(true,"[精灵战歌·单机] 账号已领取，不重复发放。");
        if(!eligible)return new(false,"[精灵战歌·单机] 需要本角色通关9607。");
        const uint item=Cn115StudyCredit.Item;var script=shop.Stackable(item);var now=(clock??TimeProvider.System).GetUtcNow();
        if(script==null || !Cn115StudyCredit.Matches(script) || inventory.LocalCalendar is not { } calendar || !calendar.ReadItemDates(script).MayUse(now) ||
            calendar.AbsoluteSourceDeadline(script,now) is not { } until || until<=now)return new(false,"[精灵战歌·单机] 研究道具配置不可用。");
        var plan=shop.Plan(session.Inventory(),new[]{(item,1u)});
        if(plan==null || plan.Updates.Length!=0 || plan.NewItems.Length!=1 || plan.NewItems[0].Address.Space!=0 ||
            plan.NewItems[0].State.Length!=212 || Math.Abs((long)BinaryPrimitives.ReadUInt32LittleEndian(plan.NewItems[0].State.AsSpan(Cn115ItemExpiration.Offset))-until.ToUnixTimeSeconds())>1)
            return new(false,"[精灵战歌·单机] 请确认背包空间和道具时限。");
        if(!session.MarkStudyReward(now.ToUnixTimeSeconds()) || !session.Deliver("study:9607",item,1,plan.NewItems,plan.Updates))
            return new(false,"[精灵战歌·单机] 未发放，请重新查询。");
        return new(true,"[精灵战歌·单机] 已领取研究点数道具×1，30天内在城镇使用，账号研究点+1。",true);
    }
}
