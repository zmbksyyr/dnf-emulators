namespace Serve100.Game;

/// <summary>公会成员。Id 为角色ID（与城镇 actor 相同）。职位：1会长 2副会长 3优秀会员 4普通会员。</summary>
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
    public byte JoinMode { get; set; }
    public byte Level { get; set; } = 1;
    public uint Experience { get; set; }
    public long CreatedAt { get; set; }
    public Dictionary<int,string> GradeNames { get; set; } = LocalGuildRules.DefaultGradeNames();
    public List<LocalGuildMember> Members { get; set; } = [];
    public List<LocalGuildApplication> Applications { get; set; } = [];
    public LocalGuildMember? Master=>Members.FirstOrDefault(m=>m.Grade==LocalGuildRules.MasterGrade);
    public LocalGuildMember? Member(ushort id)=>Members.FirstOrDefault(m=>m.Id==id);
    public LocalGuildMember? MemberByName(string name)=>Members.FirstOrDefault(m=>LocalGuildRules.SameName(m.Name,name));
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
    None=0, Gold=31, AlreadyMember=33, Generic=34, State=104, InvalidName=106, DuplicateName=107, PromoterMissing=108,
}

public static class LocalGuildRules
{
    public const byte MasterGrade=1, ViceGrade=2, EliteGrade=3, MemberGrade=4;
    public const int MemberLimit=100, NoticeMax=100, PromotionMax=60, MessageMax=60;
    public static Dictionary<int,string> DefaultGradeNames()=>new(){[1]="会长",[2]="副会长",[3]="优秀会员",[4]="普通会员"};
    public static bool SameName(string a,string b)=>string.Equals(a?.Trim(),b?.Trim(),StringComparison.OrdinalIgnoreCase);
    public static bool ValidName(string name)
    {
        name=name?.Trim()??"";
        int count=System.Globalization.StringInfo.ParseCombiningCharacters(name).Length;
        return count is >=2 and <=12&&name.IndexOfAny(['\r','\n','\t','\0'])<0;
    }
    /// <summary>op70 职位权限掩码：会长全权，副会长固定子集（同 90CN 默认表）。</summary>
    public static uint Permissions(int grade)=>grade switch{MasterGrade=>0x3FFFF,ViceGrade=>0x4400|1<<4,_=>0};
    public static bool CanInvite(byte grade)=>grade is >=MasterGrade and <=EliteGrade;
    public static bool CanManage(byte grade)=>grade is MasterGrade or ViceGrade;
}

/// <summary>
/// 公会状态的唯一 owner（单锁串行）。只做规则与数据变更；在线、发包由 Host 适配层负责。
/// 每个变更方法成功后由调用方保存。
/// </summary>
public sealed class LocalGuildRegistry(LocalGuildState state)
{
    public LocalGuildState State { get; } = state;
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
        if(guild?.Member(inviter) is not {} actor||!LocalGuildRules.CanInvite(actor.Grade))return LocalGuildError.Generic;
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
            if(guild.Members.Count>1)return LocalGuildError.Generic;
            State.Guilds.Remove(guild);disbanded=true;return LocalGuildError.None;
        }
        guild.Members.Remove(member);
        return LocalGuildError.None;
    }
    public LocalGuildError Kick(ushort actor,string targetName,out LocalGuild? guild,out LocalGuildMember? removed)
    {
        guild=Of(actor);removed=null;
        if(guild?.Member(actor) is not {} me||!LocalGuildRules.CanManage(me.Grade))return LocalGuildError.Generic;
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
        if(guild?.Member(actor) is not {Grade:LocalGuildRules.MasterGrade})return LocalGuildError.Generic;
        if(grade is <LocalGuildRules.ViceGrade or >LocalGuildRules.MemberGrade)return LocalGuildError.Generic;
        target=guild.MemberByName(targetName);
        if(target is null||target.Id==actor||target.Grade==LocalGuildRules.MasterGrade)return LocalGuildError.Generic;
        target.Grade=grade;
        return LocalGuildError.None;
    }
    public LocalGuildError SetNotice(ushort actor,string text,out LocalGuild? guild)
    {
        guild=Of(actor);
        if(guild?.Member(actor) is not {} me||!LocalGuildRules.CanManage(me.Grade))return LocalGuildError.Generic;
        guild.Notice=Clip(text,LocalGuildRules.NoticeMax);
        return LocalGuildError.None;
    }
    public LocalGuildError Disband(ushort actor,out LocalGuild? guild)
    {
        guild=Of(actor);
        if(guild?.Member(actor) is not {Grade:LocalGuildRules.MasterGrade})return LocalGuildError.Generic;
        State.Guilds.Remove(guild);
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
        if(guild?.Member(actor) is not {} me||!LocalGuildRules.CanManage(me.Grade))return LocalGuildError.Generic;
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
    private static LocalGuildMember Member(LocalGuildCharacter c,byte grade,long now)
        =>new(){Id=c.Id,Name=c.Name,Account=c.Account,Job=c.Job,Grow=c.Grow,Level=c.Level,Grade=grade,JoinedAt=now,LastSeen=now};
    private static string Clip(string? text,int max)
    {
        text=(text??"").Replace("\0","").Trim();
        return text.Length<=max?text:text[..max];
    }
}
