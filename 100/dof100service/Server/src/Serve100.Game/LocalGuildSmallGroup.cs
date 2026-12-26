using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>公会小组。组长也在 Members 里。</summary>
public sealed class LocalGuildSmallGroup
{
    public uint Id { get; set; }
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>私密小组的入组密码，公开小组为空。</summary>
    public string Password { get; set; } = "";
    public ushort Leader { get; set; }
    public List<ushort> Members { get; set; } = [];
    [JsonIgnore] public bool Private=>Password.Length!=0;
}
/// <summary>ACK1774 的业务错误码，值即客户端提示分支。</summary>
public enum LocalSmallGroupError : uint {None=0,Rejected=1,Words=3,AlreadyJoined=4,Full=6,Password=8}

public static class LocalGuildSmallGroupRules
{
    public const int Groups=10;
    // 小组人数上限没有实抓依据，按公会人数上限放开。
    public const int MemberLimit=LocalGuildRules.MemberLimit;
    public static bool ValidName(string name)=>name.Length>0&&!name.Any(char.IsWhiteSpace)&&ValidText(name);
    public static bool ValidText(string text)=>!text.Any(char.IsControl)&&!text.Contains('\uFFFD');
    public static bool ValidPassword(string password)=>password.Length is >=1 and <=4&&password.All(char.IsAsciiLetterOrDigit);

    public static LocalGuildSmallGroup? Of(LocalGuild guild,ushort character)=>guild.SmallGroups.FirstOrDefault(g=>g.Members.Contains(character));
    private static LocalGuildSmallGroup? Managed(LocalGuild guild,uint id,ushort actor)
        =>guild.SmallGroups.FirstOrDefault(g=>g.Id==id&&(g.Leader==actor||guild.Master?.Id==actor));

    public static LocalSmallGroupError Create(LocalGuild guild,ushort actor,string name,string text,bool secret,string password,out LocalGuildSmallGroup? group)
    {
        group=null;
        if(!LocalGuildRules.CanManage(guild.Member(actor)!.Grade)||guild.SmallGroups.Count>=Groups)return LocalSmallGroupError.Rejected;
        if(Of(guild,actor) is not null)return LocalSmallGroupError.AlreadyJoined;
        if(!ValidName(name)||!ValidText(text))return LocalSmallGroupError.Words;
        if(secret&&!ValidPassword(password))return LocalSmallGroupError.Password;
        group=new(){Id=guild.NextSmallGroupId++,Name=name,Text=text,Password=secret?password:"",Leader=actor,Members=[actor]};
        guild.SmallGroups.Add(group);
        return LocalSmallGroupError.None;
    }
    public static LocalSmallGroupError Disband(LocalGuild guild,ushort actor,uint id)
    {
        if(Managed(guild,id,actor) is not {} group)return LocalSmallGroupError.Rejected;
        guild.SmallGroups.Remove(group);
        return LocalSmallGroupError.None;
    }
    /// <summary>小组长只能由副会长以上的组员担任。</summary>
    public static LocalSmallGroupError Appoint(LocalGuild guild,ushort actor,uint id,ushort target)
    {
        if(Managed(guild,id,actor) is not {} group||!group.Members.Contains(target)||!LocalGuildRules.CanManage(guild.Member(target)!.Grade))
            return LocalSmallGroupError.Rejected;
        group.Leader=target;
        return LocalSmallGroupError.None;
    }
    public static LocalSmallGroupError Rename(LocalGuild guild,ushort actor,uint id,string name)
    {
        if(Managed(guild,id,actor) is not {} group)return LocalSmallGroupError.Rejected;
        if(!ValidName(name))return LocalSmallGroupError.Words;
        group.Name=name;
        return LocalSmallGroupError.None;
    }
    public static LocalSmallGroupError Describe(LocalGuild guild,ushort actor,uint id,string text)
    {
        if(Managed(guild,id,actor) is not {} group)return LocalSmallGroupError.Rejected;
        if(!ValidText(text))return LocalSmallGroupError.Words;
        group.Text=text;
        return LocalSmallGroupError.None;
    }
    public static LocalSmallGroupError Protect(LocalGuild guild,ushort actor,uint id,bool secret,string password)
    {
        if(Managed(guild,id,actor) is not {} group)return LocalSmallGroupError.Rejected;
        if(secret&&!ValidPassword(password))return LocalSmallGroupError.Password;
        group.Password=secret?password:"";
        return LocalSmallGroupError.None;
    }
    public static LocalSmallGroupError Join(LocalGuild guild,ushort actor,uint id,string password)
    {
        if(guild.SmallGroups.FirstOrDefault(g=>g.Id==id) is not {} group)return LocalSmallGroupError.Rejected;
        return group.Private&&group.Password!=password?LocalSmallGroupError.Password:Enter(guild,group,actor);
    }
    public static LocalSmallGroupError Invite(LocalGuild guild,ushort actor,uint id,ushort target)
        =>Managed(guild,id,actor) is {} group&&guild.Member(target) is not null?Enter(guild,group,target):LocalSmallGroupError.Rejected;
    private static LocalSmallGroupError Enter(LocalGuild guild,LocalGuildSmallGroup group,ushort character)
    {
        if(Of(guild,character) is not null)return LocalSmallGroupError.AlreadyJoined;
        if(group.Members.Count>=MemberLimit)return LocalSmallGroupError.Full;
        group.Members.Add(character);
        return LocalSmallGroupError.None;
    }
    /// <summary>最后一人退出时解散小组；还有组员时，组长须先委任别人或主动解散。</summary>
    public static LocalSmallGroupError Leave(LocalGuild guild,ushort actor,uint id)
    {
        if(Of(guild,actor) is not {} group||group.Id!=id)return LocalSmallGroupError.Rejected;
        if(group.Leader==actor)return group.Members.Count==1?Disband(guild,actor,id):LocalSmallGroupError.Rejected;
        group.Members.Remove(actor);
        return LocalSmallGroupError.None;
    }
    public static LocalSmallGroupError Kick(LocalGuild guild,ushort actor,uint id,ushort target)
        =>Managed(guild,id,actor) is {} group&&group.Leader!=target&&group.Members.Remove(target)?LocalSmallGroupError.None:LocalSmallGroupError.Rejected;

    /// <summary>成员离开公会：退出所在小组，若是组长则小组解散。</summary>
    public static void Departed(LocalGuild guild,ushort character)
    {
        Released(guild,character);
        Of(guild,character)?.Members.Remove(character);
    }
    /// <summary>组长的公会级别变更后，小组解散（客户端 300001055、300001056 的提示）。</summary>
    public static void Released(LocalGuild guild,ushort character)=>guild.SmallGroups.RemoveAll(g=>g.Leader==character);
}
