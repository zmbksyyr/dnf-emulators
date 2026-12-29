#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>[SERVER_POLICY] Explicit private local commands. Not a mapping for the native mission window.</summary>
public static class Cn115MainMissionCommands
{
    public static bool IsReserved(string text)=>text=="!mm" || text.StartsWith("!mm ",StringComparison.Ordinal)
        || text=="!畅玩" || text.StartsWith("!畅玩 ",StringComparison.Ordinal);

    public static IReadOnlyList<string> Execute(Cn115MainMissionService service,long account,long character,string text,Action check,string? requestKey=null)
    {
        var tokens=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length==5 && tokens[0] is "!mm" or "!畅玩" && tokens[1] is "change" or "更换")
        {
            int cycle=tokens[2] is "day" or "日"?0:tokens[2] is "week" or "周"?1:-1;
            if(cycle<0 || !int.TryParse(tokens[3],out int slot) || slot is <1 or >4 || !int.TryParse(tokens[4],out int mission) || requestKey==null)
                return new[]{"[畅玩] 更换格式 !畅玩 更换 日/周 槽位1-4 任务编号"};
            var r=service.Change(account,character,cycle,slot-1,mission,requestKey,check);
            return new[]{$"[畅玩更换] #{r.Previous} → #{r.Mission} 次数 {r.Changes} 花费 {r.Cost} 金币 {r.Gold} {(r.Applied?"已保存":"已处理")}"};
        }
        if(tokens.Length>=2 && tokens[0] is "!畅玩" or "!mm" && tokens[1]=="领取")
        {
            if(tokens.Length is <5 or >6 || tokens[2] is not ("日" or "周") || tokens[3].Length!=8 || !int.TryParse(tokens[3],out int key) ||
                (tokens.Length==6 && tokens[5]!="休憩") || requestKey==null)
                return new[]{"[畅玩] 领取格式 !畅玩 领取 日/周 当前周期 任务编号/累计/全部 [休憩]"};
            int target=tokens[4] switch{"累计"=>-1,"全部"=>-2,_=>int.TryParse(tokens[4],out int id) && id>=0?id:throw new ArgumentException("Invalid mission")};
            var receipt=service.Claim(account,character,tokens[2]=="日"?0:1,key,target,tokens.Length==6,check);
            return new[]{$"[畅玩领取] {tokens[2]} {key} 领取 {receipt.Claimed} 积分 {receipt.Points} 休憩 {receipt.Rest} 邮件 {receipt.Mails} 累计{(receipt.Accumulated?"已领":"未领")}"};
        }
        MainMissionAction? action=text switch
        {
            "!mm" or "!mm view" or "!畅玩" or "!畅玩 查看" => MainMissionAction.View,
            "!mm roster" or "!畅玩 名单" => MainMissionAction.ViewRoster,
            "!mm bind" or "!畅玩 确认" => MainMissionAction.ConfirmBinding,
            "!mm cancel" or "!畅玩 取消" => MainMissionAction.CancelBinding,
            _ => null
        };
        if(action==null) return new[]{"[畅玩] !畅玩 查看，!畅玩 名单，!畅玩 确认 绑定，!畅玩 取消 放弃本次操作"};
        var p=service.Open(account,character,action.Value,check);
        if(p.Access==MainMissionAccess.LevelRequired)return new[]{$"[畅玩] 需要{p.MinimumLevel}级，当前{p.Level}级"};
        if(action==MainMissionAction.ViewRoster)
        {
            var rows=new List<string>{$"[畅玩名单] {p.Period.Day} 今日绑定 {p.BindingCount}/{p.BindingLimit}"};
            for(int seat=0;seat<p.BindingLimit;seat++)
            {
                var member=p.Roster.SingleOrDefault(s=>s.Position==seat);
                if(member==null){rows.Add($"[第{seat+1}位] 空位");continue;}
                string name=new string(member.Name.Where(c=>!char.IsControl(c)).Take(24).ToArray());
                string selected=member.Character==character?"（当前）":"";
                string claimed=member.AccumulatedClaimed?"累计已领":"累计未领";
                rows.Add($"[第{seat+1}位] {name}{selected} Lv.{member.Level} 日积分 {member.DailyPoints} 完成 {member.Completed}/4 已领 {member.Claimed}/4 {claimed}");
            }
            return rows;
        }
        if(p.Access==MainMissionAccess.BindingLimit)return new[]{$"[畅玩] 今日绑定已满 {p.BindingCount}/{p.BindingLimit}"};
        if(p.Access==MainMissionAccess.Unbound)return new[]{action==MainMissionAction.CancelBinding
            ? "[畅玩] 已取消，未绑定" : $"[畅玩] 未绑定 {p.BindingCount}/{p.BindingLimit}，输入 !畅玩 确认 或 !畅玩 取消；!畅玩 名单 查看绑定"};
        var result=new List<string>{$"[畅玩] 已绑定 第{p.BindingSlot+1}位，今日 {p.BindingCount}/{p.BindingLimit} 日期 {p.Period.Day}；!畅玩 名单"};
        Append("日",p.Daily!);Append("周",p.Weekly!);
        return result;

        void Append(string kind,MainMissionTab tab)
        {
            string cumulative=tab.AccumulatedClaimed?"已领":tab.Points==tab.Cap?"达标未领":"未达标";
            string preview=kind!="日"?"":tab.LimitPreview is {} bonus
                ? $" 限时加奖：{bonus.Item}×{bonus.Quantity}（预览）" : " 限时加奖：无";
            if(kind=="日")preview+=$" 休憩 {tab.RestAvailable}";
            result.Add($"[畅玩{kind}] {tab.Period} 积分 {tab.Points}/{tab.Cap} 累计奖励{cumulative} 免费更换 {tab.FreeChangesRemaining}{preview}");
            foreach(var card in tab.Slots)
            {
                string status=card.Claimed?"已领":card.Completed?"完成未领":"进度";
                status+=$" {card.Progress}/{card.Target}";
                if(card.SecondaryTarget is int goal)status+=$"，{card.Secondary}/{goal}";
                string title=new string(card.Title.Where(c=>!char.IsControl(c)).Take(38).ToArray());
                result.Add($"[畅玩{kind}{card.Position+1}] #{card.Mission} {title} +{card.Points} {status}");
            }
        }
    }
}
