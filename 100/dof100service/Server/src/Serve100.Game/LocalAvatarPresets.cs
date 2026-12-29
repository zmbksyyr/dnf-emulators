using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// Only the non-active pages hold references. The active page always follows the real C19 endpoints.
public sealed record LocalAvatarPresetPiece(ushort Slot,Guid InstanceId,Guid? AppearanceId);
public sealed record LocalAvatarPresetPage(byte Id,string Name,ImmutableArray<LocalAvatarPresetPiece> Pieces);
public sealed record LocalAvatarPresets(byte Active,ImmutableArray<LocalAvatarPresetPage> Pages,long CooldownUntil=0)
{
    public static LocalAvatarPresets Initial {get;}=new(0,[new(0,"",[]),new(1,"",[])]);
}
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAvatarPresets? AvatarPresets {get;init;}
}

public enum LocalAvatarPresetAction { Rename,Apply,Swap,Expand }
public sealed record LocalAvatarPresetCommand(ushort Sequence,LocalAvatarPresetAction Action,byte Page=0,
    byte Other=0,string? Name=null,ushort Slot=0):SessionCommand;
public sealed record LocalAvatarPresetTicket(uint CooldownMilliseconds);
public sealed record LocalAvatarPresetPlan(LocalAvatarPresetCommand Request,long Now,bool AllowPremium,
    Func<uint,LocalAvatarPresetTicket?> Ticket,LocalCharacter Character,LocalAssetsSnapshot Assets,bool Trimmed=false);

public static class LocalAvatarPresetRules
{
    public const int Maximum=6;
    public const uint TicketId=490704493;
    public static bool ValidName(string? name)=>name is {Length:<=8}
        && !name.Any(c=>char.IsControl(c)||char.IsSurrogate(c)||c is '\u2028' or '\u2029');

    // SQLite rehydrates each immutable array. Compare page order and UID values across independent reads.
    public static bool Same(LocalAvatarPresets? left,LocalAvatarPresets? right)=>ReferenceEquals(left,right)
        ||left!=null&&right!=null&&left.Active==right.Active&&left.CooldownUntil==right.CooldownUntil
        &&left.Pages.Length==right.Pages.Length&&left.Pages.Zip(right.Pages).All(pair=>
            pair.First.Id==pair.Second.Id&&pair.First.Name==pair.Second.Name
            &&pair.First.Pieces.SequenceEqual(pair.Second.Pieces));

    public static LocalAvatarPresets Read(LocalGameplayProfile profile)
    {
        var state=profile.AvatarPresets??LocalAvatarPresets.Initial;
        var pages=state.Pages;
        if(pages.IsDefault||pages.Length is <2 or >Maximum||state.Active>=pages.Length
            ||pages.Any(p=>p is null||p.Id>=pages.Length||!ValidName(p.Name)||p.Pieces.IsDefault||p.Pieces.Length>12
                ||p.Id==state.Active&&!p.Pieces.IsEmpty
                ||p.Pieces.Any(x=>x is null||x.Slot>11||x.InstanceId==Guid.Empty||x.AppearanceId==Guid.Empty)
                ||p.Pieces.Select(x=>x.Slot).Distinct().Count()!=p.Pieces.Length
                ||p.Pieces.Select(x=>x.InstanceId).Distinct().Count()!=p.Pieces.Length)
            ||pages.Select(p=>p.Id).Distinct().Count()!=pages.Length)
            throw new InvalidDataException("Invalid avatar preset layout");
        return state;
    }

    public static void RequirePurchase(LocalCharacter actor,LocalAssetsSnapshot before,long count)
    {
        if(count<=0)return;
        long held=LocalItemRules.All(before).Where(row=>row.Location==0&&row.Template.TemplateId==TicketId).Sum(row=>(long)row.Count);
        if(count>Maximum-Read(actor.Gameplay).Pages.Length-held)
            throw new InvalidDataException("装扮预设橱窗最多6个，请检查已开橱窗和背包里的扩展券。");
    }

    private static bool Live(LocalSpecialAsset item,long seconds)=>item.Attributes.ExpiresAt is not {} expiry||expiry>seconds;
    public static ImmutableArray<LocalAvatarPresetPiece> Wearing(LocalGameplayProfile profile,long seconds)
    {
        var rows=profile.SpecialAssets.Items;
        return [..rows.Where(x=>x.Location==3&&x.Avatar is not null&&Live(x,seconds)).OrderBy(x=>x.Slot).Select(x=>
        {
            // C19 stores the clone's display template. Bind the source only if it is an owned, live bag instance.
            var donor=x.Slot<=7&&x.Avatar!.Option is >0 and <uint.MaxValue
                ?rows.FirstOrDefault(r=>r.Location==1&&r.Avatar is not null&&r.Template.WornSlot==x.Slot
                    &&r.Template.TemplateId==x.Avatar.Option&&Live(r,seconds)):null;
            return new LocalAvatarPresetPiece(x.Slot,x.InstanceId,donor?.InstanceId);
        })];
    }

    public static LocalAvatarPresetPage Resolve(LocalGameplayProfile profile,LocalAvatarPresetPage page,long seconds)
    {
        var rows=profile.SpecialAssets.Items;
        var pieces=ImmutableArray.CreateBuilder<LocalAvatarPresetPiece>();
        foreach(var piece in page.Pieces)
        {
            var row=rows.SingleOrDefault(x=>x.InstanceId==piece.InstanceId&&x.Avatar is not null);
            if(row is null||!Live(row,seconds)||!LocalSpecialAssetsRules.FitsWornSlot(row.Template,piece.Slot))continue;
            var appearance=piece.AppearanceId is {} look&&piece.Slot<=7&&rows.Any(x=>x.InstanceId==look&&x.Avatar is not null
                &&x.Template.WornSlot==piece.Slot&&Live(x,seconds)&&!page.Pieces.Any(p=>p.InstanceId==look))?piece.AppearanceId:null;
            pieces.Add(piece with {AppearanceId=appearance});
        }
        return page with {Pieces=pieces.ToImmutable()};
    }

    public static LocalAvatarPresetPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAvatarPresetCommand request,long now,bool allowPremium,Func<uint,LocalAvatarPresetTicket?> ticket)
    {
        var actor=account.Selected??throw new InvalidDataException("No avatar preset owner");
        if(account.Phase!=LocalEntryPhase.TownReady||now<=0)throw new InvalidDataException("请在城镇使用装扮预设。");
        var profile=actor.Gameplay;
        var state=Read(profile);
        var pages=state.Pages;
        var next=before;
        var trimmed=false;
        if(request.Page>=pages.Length)throw new InvalidDataException("请先开启这个装扮预设橱窗。");
        int index=pages.IndexOf(pages.Single(p=>p.Id==request.Page));
        switch(request.Action)
        {
            case LocalAvatarPresetAction.Rename:
                if(!ValidName(request.Name))throw new InvalidDataException("装扮预设名称不能超过8个字。");
                pages=pages.SetItem(index,pages[index] with {Name=request.Name!});
                break;
            case LocalAvatarPresetAction.Swap:
                // C1587 uses the two presentation positions. Page IDs and the active ID stay unchanged.
                if(request.Other>=pages.Length||request.Page==request.Other)throw new InvalidDataException("装扮预设位置无效。");
                pages=pages.SetItem(request.Page,pages[request.Other]).SetItem(request.Other,pages[request.Page]);
                break;
            case LocalAvatarPresetAction.Expand:
                if(pages.Length==Maximum)throw new InvalidDataException("装扮预设橱窗已达到6个。");
                if(state.CooldownUntil>now)throw new InvalidDataException("装扮预设橱窗扩展券冷却中。");
                var source=LocalUseItemRules.Source(before,request.Slot,TicketId,now);
                var rule=ticket(source.Template.TemplateId)??throw new InvalidDataException("装扮预设橱窗扩展券资源不匹配。");
                LocalUseItemRules.RequireCharacter(actor,source.Template.MinimumLevel,LocalProgressionRules.MaximumLevel,source.Template.UsableJobs);
                next=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new());
                pages=pages.Add(new((byte)pages.Length,"",[]));
                state=state with {CooldownUntil=checked(now+rule.CooldownMilliseconds)};
                break;
            case LocalAvatarPresetAction.Apply:
                if(request.Page==state.Active)throw new InvalidDataException("已穿戴这个预设。");
                LocalSpecialAssetsRules.Validate(profile.SpecialAssets);
                var target=Resolve(profile,pages[index],now/1000);
                if(!target.Pieces.SequenceEqual(pages[index].Pieces))
                {
                    // Do not undress someone on a stale selection. Commit only the pruned references.
                    pages=pages.SetItem(index,target);
                    trimmed=true;
                    break;
                }
                var worn=Wearing(profile,now/1000);
                profile=Wear(account,profile,target,allowPremium);
                int from=pages.IndexOf(pages.Single(p=>p.Id==state.Active));
                pages=pages.SetItem(from,pages[from] with {Pieces=worn}).SetItem(index,target with {Pieces=[]});
                state=state with {Active=request.Page};
                break;
            default: throw new InvalidDataException("Invalid avatar preset action");
        }
        return new(request,now,allowPremium,ticket,actor with {Gameplay=profile with {AvatarPresets=state with {Pages=pages}}},next,trimmed);
    }

    private static LocalGameplayProfile Wear(LocalAccountSnapshot account,LocalGameplayProfile profile,
        LocalAvatarPresetPage target,bool allowPremium)
    {
        // Incoming first. Each real C19 swap can free a slot for an outgoing piece, even with a full bag.
        foreach(var piece in target.Pieces)
        {
            var rows=profile.SpecialAssets.Items;
            var incoming=rows.Single(x=>x.InstanceId==piece.InstanceId);
            if(incoming.Location==3&&incoming.Slot==piece.Slot)continue;
            var outgoing=rows.SingleOrDefault(x=>x.Location==3&&x.Slot==piece.Slot);
            profile=LocalSpecialMoveRules.Plan(account,profile,new(0,incoming.Location,incoming.Slot,
                incoming.Template.TemplateId,1,3,piece.Slot,outgoing?.Template.TemplateId??0,0,uint.MaxValue,0,0),allowPremium).Next;
        }
        foreach(var row in profile.SpecialAssets.Items.Where(x=>x.Avatar is not null&&x.Location==3
            &&!target.Pieces.Any(p=>p.InstanceId==x.InstanceId)))
            profile=LocalSpecialMoveRules.Plan(account,profile,new(0,3,row.Slot,row.Template.TemplateId,1,
                1,ushort.MaxValue,0,0,uint.MaxValue,0,0),allowPremium).Next;
        var changed=profile.SpecialAssets.Items.ToBuilder();
        foreach(var piece in target.Pieces.Where(p=>p.Slot<=7))
        {
            var row=changed.Single(x=>x.InstanceId==piece.InstanceId&&x.Location==3&&x.Slot==piece.Slot);
            uint appearance=piece.AppearanceId is {} id?changed.Single(x=>x.InstanceId==id&&x.Location==1).Template.TemplateId:0;
            if(row.Avatar!.Option==appearance)continue;
            if(row.Attributes.Locked)throw new InvalidDataException("装扮已锁定。");
            changed[changed.IndexOf(row)]=row with {Avatar=row.Avatar with {Option=appearance}};
        }
        return profile with {SpecialAssets=profile.SpecialAssets with {Items=changed.ToImmutable()}};
    }

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarPresetPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Now,plan.AllowPremium,plan.Ticket);
        if(expected.Trimmed!=plan.Trimmed||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Avatar preset differs from the owned instances or ticket debit");
    }
}
