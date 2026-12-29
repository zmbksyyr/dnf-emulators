#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using Session=DNF115CN.Persistence.SqliteWindowActivityStore.Session;

namespace DNF115CN.Game.Protocol;

/// [SERVER_POLICY] Native requests can open a puzzle, stage a preview or reconcile owned equipment.
/// Only an explicit personal confirmation can spend a material, debit gold or issue an award.
public sealed partial class Cn115WindowActivities(SqliteWindowActivityStore store,PvfWindowActivities catalog,
    Cn115Inventory inventory,Cn115ShopInventory shop,Cn115BootstrapOptions options,ICharacterStore characters,TimeProvider? clock=null)
{
    public Cn115BoxOperations? Boxes { get; init; }
    public Cn115EndkeeperOmen? Omen { get; init; }
    public Cn115FestivalUse? Festival { get; init; }
    public Cn115CreatedItemExchange? Winter { get; init; }
    private long Now => (clock??TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
    public static bool Reserved(string text) => text.Split(' ',2)[0] is "!ill" or "!look" or "!epic" or "!box" or "!omen" or "!festival" or "!winter" or "!eventshop" or "!study" or "!war";
    private static int Number(string token) => int.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out var n)?n:-1;

    public WindowOutcome Execute(long account,long character,string text,Action selected)
    {
        var args=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(args.Length==0 || !Reserved(text))return new(false,"未知操作");
        if(args[0]=="!eventshop")return Winter?.ExecuteEvent(account,character,args,selected) ?? new WindowOutcome(false,"活动兑换未启用");
        if(args[0]=="!winter")return Winter?.Execute(account,character,args,selected) ?? new WindowOutcome(false,"冬季兑换未启用");
        if(args[0]=="!festival")return Festival?.Execute(account,character,args,selected) ?? new WindowOutcome(false,"节庆物品未启用");
        var epicMoment=EpicNow(account,character);
        void Current()
        {
            selected();
            if(args[0]=="!epic" && EpicDay(EpicNow(account,character))!=EpicDay(epicMoment))
                throw new System.IO.InvalidDataException("Epic activity day changed during operation");
        }
        return store.Run(account,character,Current,s=>args[0] switch
        {
            "!war" => characters.Find(account,character) is {} owner
                ? Cn115PersonalWar.Window(s,owner,inventory,args,Now) : new(false,"角色不可用"),
            "!study" => Study(s,args),
            "!omen" => Omen?.Execute(s,args) ?? new WindowOutcome(false,"调律征兆未启用"),
            "!box" => Boxes?.Execute(s,args) ?? new WindowOutcome(false,"收集箱未启用"),
            "!epic" => Epic(s,args,epicMoment),
            "!look" => Look(s,args),
            _ => Quiz(s,character,args)
        });
    }
    public WindowOutcome Inspect(long account,long character,Action selected,int mode,int slot)
        =>store.Run(account,character,selected,s=>Preview(s,mode,slot));
    public WindowOutcome OpenQuiz(long account,long character,Action selected)
        =>store.Run(account,character,selected,s=>Show(s.Quiz()));
    public WindowOutcome Reconcile(long account,long character,Action selected)
        =>store.Run(account,character,selected,s=>Epic(s,new[]{"!epic"},EpicNow(account,character)));

    private WindowOutcome Show(WindowQuiz quiz,bool changed=false)
    {
        if(quiz.Tier==4)return new(true,"[幻象] 三阶已完成",changed,Value:3);
        var rows=catalog.Quizzes[quiz.Tier];var puzzle=rows[quiz.Offset%rows.Length];
        return new(true,$"[幻象] 第{quiz.Tier}阶 题{puzzle.Id} 材料 {puzzle.Symbols}；!ill solve {quiz.Revision} {puzzle.Symbols} 或 !ill change {quiz.Revision}（{catalog.ChangeCosts[quiz.Tier-1]}金币）；!ill stone {quiz.Revision} 预览守护石",changed,quiz.Revision.ToString(CultureInfo.InvariantCulture),quiz.Tier-1);
    }
    private WindowOutcome Quiz(Session s,long character,string[] args)
    {
        var quiz=s.Quiz();if(args.Length==1)return Show(quiz);
        if(quiz.Tier>3 || args.Length<3 || Number(args[2])!=quiz.Revision)return new(false,"题目已更新，请使用 !ill");
        var rows=catalog.Quizzes[quiz.Tier];var puzzle=rows[quiz.Offset%rows.Length];
        if(args[1]=="stone") return Stone(s,character,quiz,args);
        if(args.Length==3 && args[1]=="change")
        {
            if(!s.Advance(quiz,false,(quiz.Offset+1)%rows.Length,catalog.ChangeCosts[quiz.Tier-1]))return new(false,"金币不足或题目已更新");
            return Show(s.Quiz(),true);
        }
        if(args.Length!=4 || args[1]!="solve" || !string.Equals(args[3],puzzle.Symbols,StringComparison.OrdinalIgnoreCase))return new(false,"材料顺序不符");
        if(!s.Consume(puzzle.Materials,options.ShopMaterialFirstSlot,options.ShopMaterialLastSlot,CurrentIngredient) || !s.Advance(quiz,true,0,0))
            return new(false,"材料不足，未扣除");
        return Show(s.Quiz(),true);
    }

    private bool CurrentIngredient(InventoryItemRecord row)
    {
        if(row.State.Length!=212)return false;
        var now=(clock??TimeProvider.System).GetUtcNow();
        if(Cn115ItemExpiration.IsExpired(row.State,null,now,inventory.ItemsNeverExpire))return false;
        if(inventory.ItemsNeverExpire || inventory.LocalCalendar==null || !Cn115Inventory.DailyIllusionItem(row.Item))return true;
        uint expiry=BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(Cn115ItemExpiration.Offset));
        return expiry>now.ToUnixTimeSeconds() && expiry<=Cn115LocalActivityCalendar.NextDailyReset(now).ToUnixTimeSeconds();
    }

    // [SERVER_POLICY] Local preview/confirmation only. The pinned Chinese
    // description specifies exactly one guardian stone, guaranteed success and
    // no other materials. Consume and advance one tier in the same transaction.
    private WindowOutcome Stone(Session s,long character,WindowQuiz quiz,string[] args)
    {
        uint item=catalog.IllusionStone;
        if(args.Length is not (3 or 4) || shop.Stackable(item)?.Path!=PvfWindowActivities.StonePath)
            return new(false,"守护石使用条件不满足");
        var row=s.Inventory().FirstOrDefault(r=>r.Item==item && r.Address.Space==0
            && r.Address.Slot>=options.ShopMaterialFirstSlot && r.Address.Slot<=options.ShopMaterialLastSlot && CurrentIngredient(r));
        if(row==null || row.State.Length!=212 || BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2))!=item
            || BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6)) is 0 or >int.MaxValue)
            return new(false,"材料栏需要龙魂守护石×1，未扣除");
        string key=FormattableString.Invariant($"ill:{character}:{quiz.Tier}:{quiz.Offset}:{quiz.Revision}:{row.Instance}:{row.Address.Slot}:{Convert.ToHexString(row.State)}");
        string code=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)).AsSpan(0,6));
        if(args.Length==3)
            return new(true,$"[幻象] 第{quiz.Tier}阶，消耗龙魂守护石×1，必定成功，不扣其他材料或金币。确认：!ill stone {quiz.Revision} {code}",Code:code);
        if(args[3]!=code || !s.Consume(new[]{item},options.ShopMaterialFirstSlot,options.ShopMaterialLastSlot,CurrentIngredient)
            || !s.Advance(quiz,true,0,0))return new(false,"守护石或题目有变，未扣除，请重新预览");
        return Show(s.Quiz(),true);
    }

    private bool Deliver(Session s,string key,uint item,uint amount)
    {
        if(shop.Reject(item,allowQuest:true)!=null)return false;
        var plan=shop.Plan(s.Inventory(),new[]{(item,amount)},allowQuestItems:true);
        return plan!=null && s.Deliver(key,item,amount,plan.NewItems,plan.Updates);
    }
    private WindowOutcome Epic(Session s,string[] args,DateTimeOffset moment)
    {
        if(args.Length>1 && args[1]=="roulette")return EpicRoulette(s,args,moment);
        if(args.Length>1 && args[1] is "missions" or "mission")return EpicMission(s,args,moment);
        int count=s.Collect(catalog.Targets);
        if(args.Length==1)return new(true,$"[史诗收集] {count}/{catalog.Targets.Count}，已领 {s.Awards()}/10；!epic claim 档位数量",Value:count);
        if(args.Length!=3 || args[1]!="claim" || !catalog.Rewards.TryGetValue(Number(args[2]),out var row) || count<row.Target)
            return new(false,"档位未达成");
        if(!s.MarkAward(row.Target,row.Item,row.Count))return new(false,"该档已领取");
        if(!Deliver(s,$"epic-book:{row.Target}",row.Item,row.Count))return new(false,"背包空间或物品条件不满足，未领取");
        return new(true,$"[史诗收集] {row.Target} 档已领取 {row.Item} × {row.Count}",true,Value:count);
    }
    private InventoryItemRecord? Source(Session s,int slot)
    {
        if(slot<9 || slot>options.EquipmentBagLastSlot)return null;
        var row=s.Inventory().SingleOrDefault(x=>x.Address.Space==0 && x.Address.Slot==slot);
        return row!=null && row.State.Length==212 && BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2))==row.Item
            && inventory.Rule(row.Item)?.Type=="[weapon]" ? row : null;
    }
    private WindowOutcome Preview(Session s,int mode,int slot)
    {
        if(!catalog.Recipes.TryGetValue(mode,out var rule) || Source(s,slot) is not {} source)return new(false,"制作类型或装备栏位无效");
        if(s.Owned(source.Item,mode))return new(false,"该外观已登记");
        long now=Now;var p=s.Draft();
        if(p==null || p.Instance!=source.Instance || p.Source!=source.Item || p.Mode!=mode || p.Slot!=slot || p.Until<=now)
        {
            p=new(Convert.ToHexString(RandomNumberGenerator.GetBytes(6)),mode,source.Instance,source.Item,(short)slot,now+600);
            s.Preview(p);
        }
        return Describe(p,rule);
    }
    private static WindowOutcome Describe(AppearanceDraft p,PvfWindowActivities.Recipe recipe) =>
        new(true,$"[外观] 保留 {p.Source}，消耗 {recipe.Material}×1，产出 {recipe.Result}；!look ok {p.Code} 或 !look cancel {p.Code}",Code:p.Code);
    private WindowOutcome Look(Session s,string[] args)
    {
        if(args.Length==4 && args[1]=="preview")return Preview(s,Number(args[2]),Number(args[3]));
        var draft=s.Draft();
        if(args.Length==1)return draft!=null && draft.Until>Now ? Describe(draft,catalog.Recipes[draft.Mode]) : new(true,$"[外观] 已登记 {s.Looks()} 项；!look preview 类型 栏位",Value:s.Looks());
        if(args.Length!=3 || draft==null || !string.Equals(args[2],draft.Code,StringComparison.Ordinal))return new(false,"无匹配的制作预览");
        if(args[1]=="cancel")return new(s.Clear(draft.Code),"已取消预览");
        if(args[1]!="ok" || draft.Until<=Now || Source(s,draft.Slot) is not {} current || current.Instance!=draft.Instance || current.Item!=draft.Source)
            return new(false,"装备已变更或预览失效");
        var recipe=catalog.Recipes[draft.Mode];
        if(!s.Register(draft,recipe.Material,recipe.Result) || !s.Consume(new[]{recipe.Material},options.ShopMaterialFirstSlot,options.ShopMaterialLastSlot)
            || !Deliver(s,$"appearance:{draft.Source}:{draft.Mode}",recipe.Result,1))return new(false,"材料、容量或登记条件不满足，未扣除");
        return new(true,$"[外观] 已登记 {draft.Source}，产出 {recipe.Result} × 1",true,Value:s.Looks());
    }
    public async Task Refresh(GameConnectionState connection,long account,long character,CancellationToken ct,Func<bool> selected,bool refreshStats=false)
    {
        if(ct.IsCancellationRequested || !selected() || characters.Find(account,character) is not {} role)return;
        await inventory.SendBagsAsync(connection,role,ct,selected,includeAncillary:false).ConfigureAwait(false);
        if(refreshStats && !ct.IsCancellationRequested && selected())
            await inventory.RefreshAsync(connection,role,ct,selected,includeAncillary:false).ConfigureAwait(false);
    }
}

