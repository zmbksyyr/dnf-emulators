using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>公会成员。Id 为角色ID（与城镇 actor 相同）。职位：1会长 2副会长 3优秀会员 4普通会员 5新进会员。</summary>
public sealed class LocalGuildMember
{
    public ushort Id { get; set; }
    public string Name { get; set; } = "";
    public string Account { get; set; } = "";
    public byte Job { get; set; }
    public byte Grow { get; set; }
    public byte Level { get; set; }
    public byte Grade { get; set; } = LocalGuildRules.MemberGrade;
    public string Memo { get; set; } = "";
    public long JoinedAt { get; set; }
    public long LastSeen { get; set; }
    public uint GuildCoin { get; set; }
    public List<LocalGuildBenefitEntry> Benefits { get; set; } = [];
    public byte[] TrainerBuffStates { get; set; } = new byte[16];
}
public sealed class LocalGuildApplication
{
    public ushort Id { get; set; }
    public string Name { get; set; } = "";
    public string Account { get; set; } = "";
    public byte Job { get; set; }
    public byte Grow { get; set; }
    public byte Level { get; set; }
    public string Message { get; set; } = "";
    public long At { get; set; }
}
public sealed class LocalGuild
{
    public uint Id { get; set; }
    public string Name { get; set; } = "";
    public string Notice { get; set; } = "";
    public string Promotion { get; set; } = "";
    public uint Tags { get; set; }
    public byte JoinMode { get; set; }
    public uint Experience { get; set; }
    public uint TodayExperience { get; set; }
    public uint GuildPoints { get; set; }
    public uint PublicFunds { get; set; }
    public uint GuildCrystal { get; set; }
    public List<LocalGuildBenefitEntry> CommonBenefits { get; set; } = [];
    private List<LocalGuildFacility>? _facilities;
    public List<LocalGuildFacility> Facilities
    {
        get => _facilities ??= LocalGuildHallRules.NewFacilities();
        set => _facilities = value;
    }
    [JsonIgnore] public byte Level => LocalGuildHallRules.ClassAndLevel(GuardianLevel,Experience).Level;
    [JsonIgnore] public byte GuildClass => LocalGuildHallRules.ClassAndLevel(GuardianLevel,Experience).Class;
    [JsonIgnore] public byte GuardianLevel => Facility(LocalGuildHallRules.GuardianStoneNpcId).Level;
    public void EnsureFacilities()
    {
        _facilities ??= [];
        foreach(uint id in LocalGuildHallRules.FacilityIds)
            if(_facilities.All(f=>f.NpcId!=id))_facilities.Add(new(){NpcId=id});
        _facilities.Sort((a,b)=>Array.IndexOf(LocalGuildHallRules.FacilityIds,a.NpcId)
            .CompareTo(Array.IndexOf(LocalGuildHallRules.FacilityIds,b.NpcId)));
    }
    public LocalGuildFacility Facility(uint npcId)
    {
        EnsureFacilities();
        return Facilities.FirstOrDefault(f=>f.NpcId==npcId)
            ??throw new InvalidDataException($"Unknown guild facility {npcId}");
    }
    public ushort CargoCapacity { get; set; } = 8;
    public List<LocalItemAsset> Cargo { get; set; } = [];
    public long CreatedAt { get; set; }
    public Dictionary<int,string> GradeNames { get; set; } = LocalGuildRules.DefaultGradeNames();
    public Dictionary<int,uint> GradePermissions { get; set; } = [];
    public List<LocalGuildMember> Members { get; set; } = [];
    public List<LocalGuildApplication> Applications { get; set; } = [];
    public LocalGuildMember? Master=>Members.FirstOrDefault(m=>m.Grade==LocalGuildRules.MasterGrade);
    public LocalGuildMember? Member(ushort id)=>Members.FirstOrDefault(m=>m.Id==id);
    public LocalGuildMember? MemberByName(string name)=>Members.FirstOrDefault(m=>LocalGuildRules.SameName(m.Name,name));
    public string GradeName(int grade)=>GradeNames.GetValueOrDefault(grade,LocalGuildRules.DefaultGradeName(grade));
    public uint PermissionsFor(int grade)=>LocalGuildRules.EditableGrade(grade)
        ?GradePermissions.GetValueOrDefault(grade,LocalGuildRules.Permissions(grade)):LocalGuildRules.Permissions(grade);
    public bool Can(ushort actor,uint mask)=>Member(actor) is {} member&&(PermissionsFor(member.Grade)&mask)==mask;
}
public sealed class LocalGuildState
{
    public uint NextId { get; set; } = 1;
    public List<LocalGuild> Guilds { get; set; } = [];
}
/// <summary>公会持久化：整份状态读写，保存须原子替换。</summary>
public interface ILocalGuildStore
{
    LocalGuildState Load();
    void Save(LocalGuildState state);
}
public sealed record LocalGuildCharacter(ushort Id,string Name,string Account,byte Job,byte Grow,byte Level);

/// <summary>公会规则错误，值即客户端 class1 失败码。</summary>
public enum LocalGuildError : ushort
{
    None=0, Gold=31, AlreadyMember=33, Generic=34, Forbidden=36, State=104, InvalidName=106, DuplicateName=107, PromoterMissing=108,
    InvalidGradeName=159, InvalidHallAction=14, InvalidBenefit=10, HallBusy=18, HallLevel=19, HallResources=22,
    InsufficientBenefitFunds=21, BenefitOwned=17, BenefitBusy=23, HallContractLimit=95,
}

public static class LocalGuildRules
{
    public const byte MasterGrade=1, ViceGrade=2, EliteGrade=3, MemberGrade=4, NewGrade=5;
    public const uint Invite=1u<<1, Notice=1u<<4, Description=1u<<5, Decide=1u<<7,
        Kick=1u<<10, Appoint=1u<<11, Cargo=1u<<15, Tags=1u<<17, PermissionMask=0x1FFFFE;
    // C740 发送器的跳转表 0xE145BC 中，2/3/6/8/9/13 原样带回，面板没有编辑入口。
    public const uint EditablePermissions=0x1FDCB2;
    public const int MemberLimit=100, NoticeMax=100, PromotionMax=60, MessageMax=60;
    public static bool EditableGrade(int grade)=>grade is >=ViceGrade and <=NewGrade;
    public static string DefaultGradeName(int grade)=>grade switch
    {MasterGrade=>"会长",ViceGrade=>"副会长",EliteGrade=>"优秀会员",MemberGrade=>"普通会员",NewGrade=>"新进会员",_=>""};
    public static Dictionary<int,string> DefaultGradeNames()=>Enumerable.Range(1,NewGrade).ToDictionary(g=>g,DefaultGradeName);
    public static bool SameName(string a,string b)=>string.Equals(a?.Trim(),b?.Trim(),StringComparison.OrdinalIgnoreCase);
    public static bool ValidName(string name)
    {
        name=name?.Trim()??"";
        int count=System.Globalization.StringInfo.ParseCombiningCharacters(name).Length;
        return count is >=2 and <=12&&name.IndexOfAny(['\r','\n','\t','\0'])<0;
    }
    /// <summary>没有自定义职位权限的旧存档也按同一默认表进行授权和显示。</summary>
    public static uint Permissions(int grade)=>grade switch
    {MasterGrade=>PermissionMask,ViceGrade=>0x4000|Kick|Notice|Invite|Decide|Cargo|LocalGuildHallRules.FacilityManage,
        EliteGrade=>Invite|Cargo,MemberGrade=>Cargo,_=>0};
    public static bool CanManage(byte grade)=>grade is MasterGrade or ViceGrade;
    public static bool ValidTags(uint tags)=>(tags&~0x7Fu)==0&&System.Numerics.BitOperations.PopCount(tags)<=3;
}

/// <summary>
/// 公会状态的唯一 owner（单锁串行）。只做规则与数据变更；在线、发包由 Host 适配层负责。
/// 每个变更方法成功后由调用方保存。
/// </summary>
public sealed class LocalGuildRegistry
{
    public LocalGuildRegistry(LocalGuildState state)
    {
        State=state;
        foreach(var guild in state.Guilds)
        {
            guild.EnsureFacilities();
            guild.CommonBenefits??=[];
            foreach(var member in guild.Members)
            {
                member.Benefits??=[];
                if(member.TrainerBuffStates is not {Length:LocalGuildHallRules.TrainerBuffSlots})
                {
                    var states=new byte[LocalGuildHallRules.TrainerBuffSlots];
                    if(member.TrainerBuffStates is { } old)Array.Copy(old,states,Math.Min(old.Length,states.Length));
                    member.TrainerBuffStates=states;
                }
            }
        }
    }
    public LocalGuildState State { get; }
    public IEnumerable<LocalGuild> Guilds=>State.Guilds;
    public LocalGuild? Find(uint id)=>State.Guilds.FirstOrDefault(g=>g.Id==id);
    public LocalGuild? FindByName(string name)=>State.Guilds.FirstOrDefault(g=>LocalGuildRules.SameName(g.Name,name));
    public LocalGuild? Of(ushort character)=>State.Guilds.FirstOrDefault(g=>g.Members.Any(m=>m.Id==character));
    public bool NameAvailable(string name)=>FindByName(name) is null;

    public (LocalGuild? Guild,LocalGuildError Error) Create(LocalGuildCharacter master,string name,string promotion,LocalGuildCharacter? founder,long now)
    {
        name=name.Trim();
        if(!LocalGuildRules.ValidName(name))return (null,LocalGuildError.InvalidName);
        if(!NameAvailable(name))return (null,LocalGuildError.DuplicateName);
        if(Of(master.Id) is not null||founder is not null&&Of(founder.Id) is not null)return (null,LocalGuildError.AlreadyMember);
        var guild=new LocalGuild{Id=State.NextId++,Name=name,Promotion=Clip(promotion,LocalGuildRules.PromotionMax),CreatedAt=now};
        guild.Members.Add(Member(master,LocalGuildRules.MasterGrade,now));
        if(founder is not null&&founder.Id!=master.Id)guild.Members.Add(Member(founder,LocalGuildRules.ViceGrade,now));
        State.Guilds.Add(guild);
        foreach(var other in State.Guilds)other.Applications.RemoveAll(a=>guild.Members.Any(m=>m.Id==a.Id));
        return (guild,LocalGuildError.None);
    }
    public LocalGuildError CheckInvite(ushort inviter,ushort target,out LocalGuild? guild)
    {
        guild=Of(inviter);
        if(guild is null||!guild.Can(inviter,LocalGuildRules.Invite))return LocalGuildError.Generic;
        if(Of(target) is not null)return LocalGuildError.AlreadyMember;
        if(guild.Members.Count>=LocalGuildRules.MemberLimit)return LocalGuildError.Generic;
        return LocalGuildError.None;
    }
    public LocalGuildError Join(uint guildId,LocalGuildCharacter character,long now)
    {
        var guild=Find(guildId);
        if(guild is null)return LocalGuildError.Generic;
        if(Of(character.Id) is not null)return LocalGuildError.AlreadyMember;
        if(guild.Members.Count>=LocalGuildRules.MemberLimit)return LocalGuildError.Generic;
        guild.Members.Add(Member(character,LocalGuildRules.MemberGrade,now));
        foreach(var g in State.Guilds)g.Applications.RemoveAll(a=>a.Id==character.Id);
        return LocalGuildError.None;
    }
    /// <summary>退出；会长只有在公会仅剩自己时退出（即解散）。</summary>
    public LocalGuildError Leave(ushort character,out LocalGuild? guild,out bool disbanded)
    {
        guild=Of(character);disbanded=false;
        if(guild?.Member(character) is not {} member)return LocalGuildError.Generic;
        if(member.Grade==LocalGuildRules.MasterGrade)
        {
            if(guild.Members.Count>1||guild.Cargo.Count!=0)return LocalGuildError.Generic;
            State.Guilds.Remove(guild);disbanded=true;return LocalGuildError.None;
        }
        guild.Members.Remove(member);
        return LocalGuildError.None;
    }
    public LocalGuildError Kick(ushort actor,string targetName,out LocalGuild? guild,out LocalGuildMember? removed)
    {
        guild=Of(actor);removed=null;
        if(guild?.Member(actor) is not {} me||!guild.Can(actor,LocalGuildRules.Kick))return LocalGuildError.Generic;
        var target=guild.MemberByName(targetName);
        if(target is null||target.Id==actor||target.Grade==LocalGuildRules.MasterGrade||target.Grade<=me.Grade)return LocalGuildError.Generic;
        guild.Members.Remove(target);removed=target;
        return LocalGuildError.None;
    }
    public LocalGuildError Delegate(ushort actor,string targetName,out LocalGuild? guild,out LocalGuildMember? target)
    {
        guild=Of(actor);target=null;
        if(guild?.Member(actor) is not {Grade:LocalGuildRules.MasterGrade} me)return LocalGuildError.Generic;
        target=guild.MemberByName(targetName);
        if(target is null||target.Id==actor)return LocalGuildError.Generic;
        me.Grade=LocalGuildRules.ViceGrade;target.Grade=LocalGuildRules.MasterGrade;
        return LocalGuildError.None;
    }
    public LocalGuildError ChangeGrade(ushort actor,string targetName,byte grade,out LocalGuild? guild,out LocalGuildMember? target)
    {
        guild=Of(actor);target=null;
        if(guild?.Member(actor) is not {} me||!guild.Can(actor,LocalGuildRules.Appoint))return LocalGuildError.Generic;
        if(!LocalGuildRules.EditableGrade(grade)||grade<=me.Grade)return LocalGuildError.Generic;
        target=guild.MemberByName(targetName);
        if(target is null||target.Id==actor||target.Grade<=me.Grade)return LocalGuildError.Generic;
        target.Grade=grade;
        return LocalGuildError.None;
    }
    public LocalGuildError ChangePermissions(ushort actor,byte grade,uint mask,out LocalGuild? guild)
    {
        guild=Of(actor);
        if(guild?.Master?.Id!=actor)return LocalGuildError.Forbidden;
        if(!LocalGuildRules.EditableGrade(grade)||((mask^guild.PermissionsFor(grade))&~LocalGuildRules.EditablePermissions)!=0)
            return LocalGuildError.Generic;
        guild.GradePermissions[grade]=mask;
        return LocalGuildError.None;
    }
    public LocalGuildError RenameGrade(ushort actor,byte grade,string name,out LocalGuild? guild)
    {
        guild=Of(actor);
        if(guild?.Master?.Id!=actor)return LocalGuildError.Forbidden;
        if(!LocalGuildRules.EditableGrade(grade))return LocalGuildError.Generic;
        name=name.Trim();
        if(name.Length is 0 or >23||name.Any(char.IsControl)||name.Contains('\uFFFD'))return LocalGuildError.InvalidGradeName;
        for(int i=1;i<=LocalGuildRules.NewGrade;i++)
            if(i!=grade&&LocalGuildRules.SameName(guild.GradeName(i),name))return LocalGuildError.InvalidGradeName;
        guild.GradeNames[grade]=name;
        return LocalGuildError.None;
    }
    public LocalGuildError SetNotice(ushort actor,string text,out LocalGuild? guild)
    {
        guild=Of(actor);
        if(guild is null||!guild.Can(actor,LocalGuildRules.Notice))return LocalGuildError.Generic;
        guild.Notice=Clip(text,LocalGuildRules.NoticeMax);
        return LocalGuildError.None;
    }
    public LocalGuildError SetMemo(ushort actor,string text,out LocalGuild? guild)
    {
        guild=Of(actor);
        if(guild?.Member(actor) is not {} member||text.Any(char.IsControl)||text.Contains('\uFFFD'))return LocalGuildError.Generic;
        member.Memo=text;
        return LocalGuildError.None;
    }
    public LocalGuildError SetRecruitment(ushort actor,uint mask,string promotion,byte webpage,uint tags,byte mode,out LocalGuild? guild)
    {
        guild=Of(actor);
        const uint join=LocalGuildRules.Invite,description=LocalGuildRules.Description,interests=LocalGuildRules.Tags;
        if(guild is null||!guild.Can(actor,mask)||mask==0||(mask&~(join|description|interests))!=0
            ||(mask&join)!=0&&mode>1||(mask&interests)!=0&&!LocalGuildRules.ValidTags(tags)
            ||(mask&description)!=0&&(webpage!=0||promotion.Length>80||promotion.Contains('\uFFFD')
                ||promotion.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n'))))return LocalGuildError.Generic;
        if((mask&description)!=0)guild.Promotion=promotion;
        if((mask&join)!=0)guild.JoinMode=mode;
        if((mask&interests)!=0)guild.Tags=tags;
        return LocalGuildError.None;
    }
    public LocalGuildError Disband(ushort actor,out LocalGuild? guild)
    {
        guild=Of(actor);
        if(guild?.Member(actor) is not {Grade:LocalGuildRules.MasterGrade}||guild.Cargo.Count!=0)return LocalGuildError.Generic;
        State.Guilds.Remove(guild);
        return LocalGuildError.None;
    }
    public LocalGuildError MoveCargo(ushort actor,ushort from,uint sourceId,ushort to,uint destinationId,out LocalGuild? guild)
    {
        guild=Of(actor);
        if(guild is null||!guild.Can(actor,LocalGuildRules.Cargo))return LocalGuildError.Forbidden;
        if(from==to||from>=guild.CargoCapacity||to>=guild.CargoCapacity)return LocalGuildError.Generic;
        var items=guild.Cargo;
        int source=items.FindIndex(item=>item.Slot==from),destination=items.FindIndex(item=>item.Slot==to);
        if(source<0||items[source].Template.TemplateId!=sourceId
            ||(destination>=0?items[destination].Template.TemplateId:0)!=destinationId)return LocalGuildError.Generic;
        items[source]=items[source] with {Slot=to};
        if(destination>=0)items[destination]=items[destination] with {Slot=from};
        return LocalGuildError.None;
    }
    public LocalGuildError Apply(string guildName,LocalGuildCharacter character,string message,long now,out LocalGuild? guild)
    {
        guild=FindByName(guildName);
        if(guild is null)return LocalGuildError.Generic;
        if(Of(character.Id) is not null)return LocalGuildError.AlreadyMember;
        // 直接加入时先校验会籍和容量。Join 只在入会成功后清理本人的旧申请。
        if(guild.JoinMode==1)return guild.Master is null?LocalGuildError.Generic:Join(guild.Id,character,now);
        foreach(var g in State.Guilds)g.Applications.RemoveAll(a=>a.Id==character.Id);
        guild.Applications.Add(new(){Id=character.Id,Name=character.Name,Account=character.Account,Job=character.Job,
            Grow=character.Grow,Level=character.Level,Message=Clip(message,LocalGuildRules.MessageMax),At=now});
        return LocalGuildError.None;
    }
    public LocalGuildError CancelApply(ushort character,uint guildId)
    {
        int removed=0;
        foreach(var g in State.Guilds)if(guildId==0||g.Id==guildId)removed+=g.Applications.RemoveAll(a=>a.Id==character);
        return removed>0?LocalGuildError.None:LocalGuildError.Generic;
    }
    public LocalGuildApplication? PendingOf(ushort character,out LocalGuild? guild)
    {
        guild=State.Guilds.FirstOrDefault(g=>g.Applications.Any(a=>a.Id==character));
        return guild?.Applications.First(a=>a.Id==character);
    }
    public LocalGuildError Decide(ushort actor,ushort applicant,bool approve,long now,out LocalGuild? guild,out LocalGuildApplication? application)
    {
        guild=Of(actor);application=null;
        if(guild is null||!guild.Can(actor,LocalGuildRules.Decide))return LocalGuildError.Generic;
        application=guild.Applications.FirstOrDefault(a=>a.Id==applicant);
        if(application is null)return LocalGuildError.Generic;
        if(!approve){guild.Applications.Remove(application);return LocalGuildError.None;}
        // 审批期间可能已满员，失败应保留原申请。
        return Join(guild.Id,new(application.Id,application.Name,application.Account,application.Job,application.Grow,application.Level),now);
    }
    /// <summary>刷新在线成员的名字/等级/职业快照并记录最后在线时间。</summary>
    public bool Touch(LocalGuildCharacter character,long now)
    {
        var member=Of(character.Id)?.Member(character.Id);
        if(member is null)return false;
        member.Name=character.Name;member.Level=character.Level;member.Job=character.Job;member.Grow=character.Grow;
        if(!string.IsNullOrEmpty(character.Account))member.Account=character.Account;
        member.LastSeen=now;
        return true;
    }
    /// <summary>把已到期的设施升级结算为等级+1，并清理已过期的契约截止时间。</summary>
    public bool AdvanceFacilities(long now)
    {
        bool changed=false;
        foreach(var guild in State.Guilds)
        {
            foreach(var facility in guild.Facilities)
            {
                if(facility.UpgradeEndsAt>0&&facility.UpgradeEndsAt<=now)
                {
                    facility.Level=Math.Min(LocalGuildHallRules.MaxLevel(facility.NpcId),checked((byte)(facility.Level+1)));
                    facility.UpgradeEndsAt=0;
                    changed=true;
                }
                if(LocalGuildHallRules.IsContractNpc(facility.NpcId)&&facility.ContractEndsAt>0&&facility.ContractEndsAt<=now)
                {
                    facility.ContractEndsAt=0;
                    changed=true;
                }
            }
            if(guild.CommonBenefits.RemoveAll(e=>e.ExpireAt>0&&e.ExpireAt<=now)>0)changed=true;
            foreach(var member in guild.Members)
                if(member.Benefits.RemoveAll(e=>e.ExpireAt>0&&e.ExpireAt<=now)>0)changed=true;
        }
        return changed;
    }
    /// <summary>C1762 action 1：扣公共资金/结晶并设置设施的升级截止时间。</summary>
    public LocalGuildError UpgradeFacility(ushort actor,uint npcId,long now,out LocalGuild? guild,out LocalGuildFacility? facility)
    {
        guild=Of(actor);facility=null;
        if(guild?.Member(actor) is null||!guild.Can(actor,LocalGuildHallRules.FacilityManage))return LocalGuildError.InvalidHallAction;
        if(!LocalGuildHallRules.IsFacility(npcId))return LocalGuildError.InvalidHallAction;
        facility=guild.Facility(npcId);
        if(facility.UpgradeEndsAt>0&&facility.UpgradeEndsAt>now)return LocalGuildError.HallBusy;
        var tier=LocalGuildHallRules.GetUpgradeTier(npcId,facility.Level);
        if(tier is null)return LocalGuildError.InvalidHallAction;
        var (cls,level)=LocalGuildHallRules.ClassAndLevel(guild.GuardianLevel,guild.Experience);
        if(cls<tier.RequiredClass||(cls==tier.RequiredClass&&level<tier.RequiredLevel))return LocalGuildError.HallLevel;
        if(guild.PublicFunds<tier.PublicFunds||guild.GuildCrystal<tier.GuildCrystal)return LocalGuildError.HallResources;
        long ends=now+tier.Days*86400L;
        if(ends<0||ends>uint.MaxValue)return LocalGuildError.InvalidHallAction;
        guild.PublicFunds-=tier.PublicFunds;
        guild.GuildCrystal-=tier.GuildCrystal;
        facility.UpgradeEndsAt=(uint)ends;
        return LocalGuildError.None;
    }
    /// <summary>C1762 action 2：续约契约 NPC。选项值 0/1/2 与直接天数 7/15 都按 1/7/15 天解释。</summary>
    public LocalGuildError ContractFacility(ushort actor,uint npcId,uint optionOrDays,long now,out LocalGuild? guild,out LocalGuildFacility? facility)
    {
        guild=Of(actor);facility=null;
        if(guild?.Member(actor) is null||!guild.Can(actor,LocalGuildHallRules.FacilityManage))return LocalGuildError.InvalidHallAction;
        if(!LocalGuildHallRules.IsContractNpc(npcId))return LocalGuildError.InvalidHallAction;
        facility=guild.Facility(npcId);
        if(!LocalGuildHallRules.TryContractOption(facility.Level,optionOrDays,out var option))return LocalGuildError.InvalidHallAction;
        long baseTime=Math.Max(facility.ContractEndsAt,now);
        long newEnd=baseTime+option.Days*86400L;
        if(newEnd>now+LocalGuildHallRules.MaxContractDays*86400L)return LocalGuildError.HallContractLimit;
        if(newEnd>uint.MaxValue)return LocalGuildError.InvalidHallAction;
        if(guild.PublicFunds<option.PublicFundsCost)return LocalGuildError.HallResources;
        guild.PublicFunds-=option.PublicFundsCost;
        facility.ContractEndsAt=(uint)newEnd;
        return LocalGuildError.None;
    }
    /// <summary>C1762 action 3：购买非制作类大厅福利。公共项扣公共资金，个人项/训练官 Buff 扣个人公会硬币。</summary>
    public LocalGuildError PurchaseBenefit(ushort actor,uint requestedNpcId,uint benefitId,long now,out LocalGuild? guild,
        out LocalGuildMember? member,out LocalGuildBenefitSpec? spec,out LocalGuildBenefitEntry? entry)
    {
        guild=Of(actor);member=guild?.Member(actor);spec=null;entry=null;
        if(guild is null||member is null)return LocalGuildError.InvalidHallAction;
        if(!LocalGuildHallRules.BenefitSpecs.TryGetValue(benefitId,out var found)||LocalGuildHallRules.IsCraftBenefit(found))
            return LocalGuildError.InvalidBenefit;
        if(requestedNpcId!=0&&requestedNpcId!=found.NpcId)return LocalGuildError.InvalidBenefit;
        if(guild.Facility(found.NpcId).Level<found.RequiredNpcLevel)return LocalGuildError.InvalidBenefit;
        spec=found;
        if(LocalGuildHallRules.IsTrainerBenefit(benefitId))
        {
            int slot=checked((int)(benefitId-5001));
            if(member.TrainerBuffStates[slot]>=2)return LocalGuildError.BenefitOwned;
            if(member.GuildCoin<found.GuildCoinCost)return LocalGuildError.InsufficientBenefitFunds;
            member.GuildCoin-=found.GuildCoinCost;
            member.TrainerBuffStates[slot]=2;
            return LocalGuildError.None;
        }
        long expiry=found.DurationMinutes>0?now+found.DurationMinutes*60L:0;
        if(expiry>uint.MaxValue)return LocalGuildError.InvalidHallAction;
        if(found.IsCommon)
        {
            if(!guild.Can(actor,LocalGuildHallRules.FacilityManage))return LocalGuildError.InvalidBenefit;
            if(guild.PublicFunds<found.PublicFundsCost)return LocalGuildError.InsufficientBenefitFunds;
            guild.PublicFunds-=found.PublicFundsCost;
            entry=UpsertBenefit(guild.CommonBenefits,found,(uint)expiry);
        }
        else
        {
            if(member.GuildCoin<found.GuildCoinCost)return LocalGuildError.InsufficientBenefitFunds;
            member.GuildCoin-=found.GuildCoinCost;
            entry=UpsertBenefit(member.Benefits,found,(uint)expiry);
        }
        return LocalGuildError.None;
    }
    private static LocalGuildBenefitEntry UpsertBenefit(List<LocalGuildBenefitEntry> list,LocalGuildBenefitSpec spec,uint expiry)
    {
        list.RemoveAll(e=>e.BenefitId==spec.BenefitId);
        var entry=new LocalGuildBenefitEntry{BenefitId=spec.BenefitId,CountOrValue=spec.Value,ExpireAt=expiry};
        list.Add(entry);
        return entry;
    }
    /// <summary>C1762 action 6：保存已购买训练官 Buff 的启用槽位，最多12个。</summary>
    public LocalGuildError SaveTrainerSlots(ushort actor,IReadOnlyList<uint> activeIds,long now,out LocalGuild? guild,out LocalGuildMember? member)
    {
        guild=Of(actor);member=guild?.Member(actor);
        if(member is null)return LocalGuildError.InvalidHallAction;
        var active=new HashSet<uint>();
        foreach(uint id in activeIds)
        {
            if(id==0)continue;
            if(!LocalGuildHallRules.IsTrainerBenefit(id))return LocalGuildError.InvalidHallAction;
            if(member.TrainerBuffStates[(int)(id-5001)]is not (2 or 3))return LocalGuildError.InvalidHallAction;
            active.Add(id);
        }
        if(active.Count>12)return LocalGuildError.InvalidHallAction;
        for(int i=0;i<member.TrainerBuffStates.Length;i++)
            if(member.TrainerBuffStates[i]is 2 or 3)member.TrainerBuffStates[i]=active.Contains((uint)(5001+i))?(byte)3:(byte)2;
        return LocalGuildError.None;
    }
    private static LocalGuildMember Member(LocalGuildCharacter c,byte grade,long now)
        =>new(){Id=c.Id,Name=c.Name,Account=c.Account,Job=c.Job,Grow=c.Grow,Level=c.Level,Grade=grade,JoinedAt=now,LastSeen=now};
    private static string Clip(string? text,int max)
    {
        text=(text??"").Replace("\0","").Trim();
        return text.Length<=max?text:text[..max];
    }
}
