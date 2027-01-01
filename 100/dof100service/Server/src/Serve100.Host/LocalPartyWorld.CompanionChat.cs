// FreshRoot f1a95c5e · GameServer.CompanionAdmin. Plain C17 works without a slash-command plugin.
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    private ILocalSkillCatalog? _companionSkills;
    private ILocalProgressionCatalog? _companionProgression;
    private ILocalTownRoutes? _companionRoutes;
    public LocalPartyWorld CompanionCatalog(ILocalSkillCatalog skills,ILocalProgressionCatalog progression,ILocalTownRoutes? routes=null)
    {
        _companionSkills=skills;
        _companionProgression=progression;
        _companionRoutes=routes;
        return this;
    }

    internal static bool CompanionChatPrefix(string text,out string[] args)
    {
        args=[];
        var raw=text.AsSpan().Trim();
        if(raw.Length>0&&raw[0] is '/' or '／')raw=raw[1..];
        if(!raw.StartsWith("ai",StringComparison.OrdinalIgnoreCase)&&!raw.StartsWith("队友")&&!raw.StartsWith("隊友"))return false;
        if(raw.Length>2&&!char.IsWhiteSpace(raw[2]))return false;
        args=raw[2..].ToString().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        return true;
    }

    private async ValueTask<bool> CompanionChatAsync(GameSession session,byte[] text,ushort sequence,CancellationToken token)
    {
        if(!CompanionChatPrefix(NameEncoding.GetString(text),out var args))return false;
        if(session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} owner)return true;
        // Never await an owner command, read the database or resolve skill tables under the world lock.
        bool street=args.Length>0&&args[0].ToLowerInvariant() is "street" or "街道" or "大街";
        var lines=street?Array.Empty<string>():await CompanionMessages(session,owner,args,token);
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Actor!=owner.Id||!peer.Current||!SessionCurrent(peer))return true;
            await ReplyAsync(peer,LocalPartyWorldPackets.ChatOpcode,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
            if(street)
            {
                int page=args.Length>2?-1:args.Length==1?1:args[1].ToLowerInvariant() switch
                {
                    "off" or "关"=>0,"on" or "开"=>1,"random" or "随机"=>-2,
                    var n=>int.TryParse(n,out int p)?p:-1
                };
                if(page==-2)
                {
                    peer.StreetPage=-1;
                    await ClearStreetAsync(peer,token);
                    lines=["已切回随机街景，副本入口优先安排奶和输出。"];
                }
                else if(page>=0&&page<=StreetPages.Length)
                {
                    peer.StreetPage=page;
                    lines=[page==0?"已隐藏街上候选，随行不受影响。":
                        $"公开街道第 {page}/{StreetPages.Length} 页。点击 AI 角色，选择邀请组队。"];
                }
                else lines=[$"输入 ai street 1 到 {StreetPages.Length} 切换候选，ai street off 隐藏。"];
            }
            await CompanionNoticeAsync(peer,lines,token);
            await RefreshCompanionTownAsync(peer,token);
            return true;
        }
        finally{_gate.Release();}
    }

    private static async ValueTask CompanionNoticeAsync(Peer peer,string[] lines,CancellationToken token)
    {
        var name=EncodeName("智能队友");
        var frames=lines.Select(line=>((byte)0,LocalPartyWorldPackets.ChatNoticeOpcode,
            LocalPartyWorldPackets.Chat(3,peer.Actor,peer.Group,EncodeName(line),name))).ToArray();
        await SendFramesAsync(peer,0,frames,token);
    }

    private static string CompanionStatus(LocalCharacter c)
    {
        var settings=LocalCompanionSettings.For(c);
        string picked=settings.Members.IsEmpty?"自动补位":string.Join("、",settings.Members.Select(id=>$"{id}.{settings.DisplayName(id)}"));
        if(settings.IsAutomatic&&!settings.Members.IsEmpty)picked+="，余位自动补齐";
        string state=!settings.Enabled?"已关闭":LocalCompanionTeam.Available?"已开启":"已开启城镇随行，副本不出战";
        return $"{state}。{picked}。当前最多可带 {LocalCompanionRoster.Capacity(c.Level)} 人，真人优先，以队长设定为准。";
    }

    private static readonly string[] CompanionHelp=
    [
        "【智能队友】本菜单仅自己可见。在普通或队伍聊天输入 ai、队友 或 隊友。",
        "ai list 查看职业编号，ai status 查看当前设置，ai info 6 查看装备和技能。",
        "ai on 开启，ai off 关闭，ai auto 恢复自动补位。",
        "点击 AI 角色邀请组队。单人随行时可在队伍栏移出队友，退出队伍可结束随行。",
        "攻坚营地没有邀请按钮时，5 秒内点同一位候选两次。ai street 1 到 11 换页，ai street off 隐藏候选。",
        "ai street random 恢复随机街景，副本门口和团本营地优先摆放可邀请的队友。",
        "ai set 6 1 3 或 ai 6 1 3 指定队友并开启。1、30、60 级分别解锁 1、2、3 位。",
        "ai rename 6 小雨 改名，ai 改名 6 - 恢复默认名。在城镇或营地调整，输入 ai status 查看随行状态。"
    ];

    private async ValueTask<string[]> CompanionMessages(GameSession session,LocalCharacter owner,string[] args,CancellationToken token)
    {
        var settings=LocalCompanionSettings.For(owner);
        string cmd=args.Length==0?"help":args[0].ToLowerInvariant();
        LocalCompanionSettingsCommand edit;
        switch(cmd)
        {
            case "help" or "帮助" or "幫助" or "菜单" or "菜單" or "?":
                return CompanionHelp;
            case "status" or "状态" or "狀態":
                return [CompanionStatus(owner)];
            case "list" or "列表" or "名单" or "名單":
            {
                var rows=Enumerable.Range(1,LocalCompanionRoster.Count).Chunk(4).Select(group=>
                    string.Join("  ",group.Select(i=>$"{i}.{settings.DisplayName(i)}({LocalCompanionRoster.Profile(i).Title})")));
                return [CompanionStatus(owner),..rows,"输入 ai info 编号 查看详情，ai 6 1 3 指定队友并开启。"];
            }
            case "info" or "detail" or "详情" or "詳情" or "技能" or "装备" or "裝備" or "skills" or "gear":
                if(args.Length!=2||!int.TryParse(args[1],out int focus)||focus is <1 or >LocalCompanionRoster.Count)
                    return ["输入 ai info 编号 查看详情，输入 ai list 查看编号。"];
                return CompanionDetails(owner,focus);
            case "on" or "开" or "開" or "开启" or "開啟" when args.Length==1:
                edit=new(owner.Id,LocalCompanionAction.Enable);break;
            case "off" or "关" or "關" or "关闭" or "關閉" or "解散" when args.Length==1:
                edit=new(owner.Id,LocalCompanionAction.Disable);break;
            case "auto" or "自动" or "自動" when args.Length==1:
                edit=new(owner.Id,LocalCompanionAction.Auto);break;
            case "邀请" or "invite" or "请离" or "dismiss":
            {
                if(args.Length!=2)return ["输入 ai 邀请 奶妈 或 ai 请离 6，ai list 可查编号。"];
                if(!int.TryParse(args[1],out int id))
                {
                    string name=args[1];
                    if(name.StartsWith("可邀请·"))name=name[4..];
                    else if(name.StartsWith("可邀"))name=name[2..];
                    var matches=Enumerable.Range(1,LocalCompanionRoster.Count).Where(i=>StreetTitle(i)==name
                        ||LocalCompanionRoster.Profile(i).Title==name||settings.DisplayName(i)==name).ToArray();
                    if(matches.Length==0)return ["没有找到这位智能队友，输入 ai list 查看编号。"];
                    if(matches.Length>1)return [$"有同名队友，请用编号选择（{string.Join("、",matches)}）。"];
                    id=matches[0];
                }
                await _gate.WaitAsync(token);
                try
                {
                    if(!_peers.TryGetValue(session.Id,out var peer)||peer.Actor!=owner.Id||!CompanionUsable(peer))
                        return ["请在可使用智能队友的城镇或攻坚营地操作。"];
                    var action=cmd is "邀请" or "invite"?LocalCompanionAction.Invite:LocalCompanionAction.Dismiss;
                    if(CompanionEdit(peer,action,id) is not {} change)return ["请由当前小队队长调整智能队友。"];
                    edit=change;
                }
                finally{_gate.Release();}
                break;
            }
            case "rename" or "改名":
                if(args.Length!=3||!int.TryParse(args[1],out int rename))
                    return ["输入 ai 改名 编号 新名字，名字填 - 恢复默认名。"];
                edit=new(owner.Id,LocalCompanionAction.Rename,Id:rename,Name:args[2] is "-" or "重置" or "重設"?"":args[2]);
                break;
            default:
                var numbers=cmd is "set" or "指定" or "设置" or "設置"?args[1..]:args;
                if(numbers.Length is <1 or >3||!numbers.All(n=>int.TryParse(n,out _)))
                    return ["无法识别指令。输入 ai 查看帮助，ai list 查看职业，ai 6 1 3 指定队友。"];
                edit=new(owner.Id,LocalCompanionAction.Set,numbers.Select(int.Parse).ToImmutableArray());break;
        }
        var result=await session.SubmitAsync(edit,token);
        if(result.Outcome is not LocalGameplayOutcome reply)return ["队友设置暂不可用。"];
        if(reply.Result is not (LocalGameplayStatus.Accepted or LocalGameplayStatus.Unchanged)||reply.Account.Selected is not {} next)
            return [reply.Result==LocalGameplayStatus.Rejected&&reply.Reason!=null?reply.Reason:"设置未保存，请检查角色状态。"];
        if(edit.Action==LocalCompanionAction.Rename)
            return [$"{edit.Id} 号队友现名为 {LocalCompanionSettings.For(next).DisplayName(edit.Id)}。"];
        return [CompanionStatus(next)];
    }

    private string[] CompanionDetails(LocalCharacter owner,int id)
    {
        var profile=LocalCompanionRoster.Profile(id);
        string role=profile.Role switch {1=>"近战",2=>"远程",_=>"辅助"};
        int level=LocalCompanionRoster.LevelFor(owner.Level);
        int next=LocalCompanionRoster.NextGearLevel(level);
        var lines=new List<string>
        {
            $"{id}.{LocalCompanionSettings.For(owner).DisplayName(id)}  {profile.Title}  {role}  Lv.{level}",
            $"装备第 {LocalCompanionRoster.Tier(level)} 档。"+(next==0?"已到最高档。":$"{next} 级换装。")
        };
        static string Slot(byte slot)=>slot switch
        {
            12=>"武器",14=>"上衣",15=>"肩",16=>"下装",17=>"鞋",18=>"腰带",19=>"项链",20=>"手镯",21=>"戒指",
            22=>"辅助装备",23=>"魔法石",25=>"耳环",_=>throw new ArgumentOutOfRangeException(nameof(slot))
        };
        foreach(var group in LocalCompanionRoster.Gear(id,level).Chunk(4))
            lines.Add(string.Join("  ",group.Select(x=>$"{Slot(x.Slot)} {x.Template}")));
        if(_companionSkills!=null&&_companionProgression!=null)
        {
            var skills=LocalCompanionRoster.Skills(id,level,_companionSkills,_companionProgression,new(0,1,0,false,false));
            var active=skills.Where(s=>s.Slot<14).OrderBy(s=>s.Slot);
            lines.Add($"技能共 {skills.Length} 项。"+(LocalCompanionTeam.Available?"下列为出战前预选的技能编号和等级，按房间情况调整。":"当前仅城镇随行，下列为职业技能预览。"));
            foreach(var group in active.Chunk(6))
                lines.Add(string.Join("  ",group.Select(s=>$"{s.Id} Lv.{s.Level}")));
        }
        return [..lines];
    }
}
