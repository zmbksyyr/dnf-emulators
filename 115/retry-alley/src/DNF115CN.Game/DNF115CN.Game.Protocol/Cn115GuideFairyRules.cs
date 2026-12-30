#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Public, read-only rule data for the local help panel; not native preference storage.</summary>
public sealed record Cn115GuideFairyRule(int Id,string Target,string Condition,int[] Args,bool Once,string Tip);

public static class Cn115GuideFairyRules
{
    public const string SourcePath="etc/guidefairy/guidefairy.etc";
    // [SERVER_POLICY] Local help text, not a substitution for an official assistant response.
    private static readonly Dictionary<int,string> Tips=new()
    {
        [10]="成长指南会列出当前阶段的目标。可以先选一项目标，再查看它的完成条件。",
        [20]="遇到无法参与的内容，先核对等级、前置任务和入场条件。",
        [30]="选图前先看地区和任务标记，确认目标地下城在当前区域。",
        [31]="当前区域有多个入口。请对照任务提示中的地下城名称，不要只看图标。",
        [32]="先选中目标地下城，再核对入场消耗和推荐等级。",
        [33]="正在选择剧情模式。若未出现目标，请检查当前追踪的主线任务。",
        [40]="可接取第一次觉醒任务。在任务列表中找到觉醒条目，查看起始 NPC。",
        [41]="可接取第二次觉醒任务。先确认职业和已完成的觉醒阶段。",
        [42]="第一次觉醒进行中。追踪任务，按当前步骤的提示前往目标地点。",
        [43]="第二次觉醒进行中。完成本环后，返回任务提示所列的 NPC。",
        [44]="主线任务可接取。打开任务列表，选择主线分类并查看要求。",
        [45]="主线任务进行中。若目标是对话或移动，请先按提示抵达对应场景。",
        [50]="打开技能栏查看可学习的技能和剩余点数。学习后可将技能放到快捷栏。",
        [60]="背包负重较高。先把暂时不用的物品存到仓库，再继续冒险。"
    };
    public static IReadOnlyList<Cn115GuideFairyRule> Load(PvfContentSource source)
    {
        var tree=PvfSectionTree.Build(PvfTokens.Sections(source.Read(SourcePath),quotedLabels:false));
        var rules=new List<Cn115GuideFairyRule>();
        foreach(var block in tree.All("ui component"))
        {
            if(block.Tokens.Count!=1 || !block.Tokens[0].IsInteger || !Tips.TryGetValue(block.Tokens[0].Bits,out string? tip))
                throw new InvalidDataException("Unknown guide component");
            var target=block.All("target").Single().First??throw new InvalidDataException("Missing guide target");
            var rule=block.All("condition").SingleOrDefault();
            var condition=rule?.First??"";
            int[] args=rule?.Tokens.Skip(1).Select(t=>t.IsInteger?t.Bits:throw new InvalidDataException("Invalid guide parameter")).ToArray()??Array.Empty<int>();
            bool known=(target,condition) switch
            {
                ("growth guide","")=>args.Length==0,
                ("select dungeon","worldmap index")=>args.Length>0 && args.All(x=>x>0),
                ("select dungeon","select dungeon scenario mode")=>args.Length==0,
                ("quest","enable 1st awakening" or "enable 2nd awakening" or "on going 1st awakening" or "on going 2nd awakening" or "enable epic quest" or "on going epic quest")=>args.Length==0,
                ("skill","level")=>args.Length==2 && args[0]<=args[1],
                ("inventory","inventory weight rate")=>args.Length==1 && args[0] is >=0 and <=100,
                _=>false
            };
            if(!known || !block.All("appear only once").Any())throw new InvalidDataException("Unrecognized guide condition");
            rules.Add(new(block.Tokens[0].Bits,target,condition,args,true,tip));
        }
        if(rules.Select(r=>r.Id).Distinct().Count()!=Tips.Count || rules.Count!=Tips.Count)
            throw new InvalidDataException("Incomplete guide component list");
        return rules;
    }
}
