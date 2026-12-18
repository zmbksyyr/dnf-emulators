using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;
public static partial class PastQuests
{
    public sealed record Definition(uint Id,int Level,string Job,int Grow,int Awakening,bool Epic,uint Parent,uint[] Children,uint[][] Required,uint[] Collisions,int[][] Targets,int[][] NonTargets,int[][] Answers);
    private static Lazy<Definition[]> Data = new(Load, true);
    public const int CacheSchemaVersion = 1;
    public static int Warmup() => Data.Value.Length;
    public static void ResetForTests() => Data = new Lazy<Definition[]>(Load, true);
    private static Definition[] Load()
    {
        var quests = PvfModuleCache.LoadOrBuild<Definition[]>("past-quests", CacheSchemaVersion, BuildFromPvf)
            ?? LoadLegacy();
        // 觉醒券可提前完成职业分支。「回归阿拉德」的每组前置仍须包含主线 3356。
        // 统一用于任务列表、下一步推荐和“完成过去的任务”。
        var returnQuest = quests.SingleOrDefault(q => q.Id == 3427);
        if (returnQuest != null)
        {
            for (int i = 0; i < returnQuest.Required.Length; i++)
                returnQuest.Required[i] = returnQuest.Required[i].Append(3356u).Distinct().ToArray();
        }
        return quests;
    }
    private static Definition[] LoadLegacy()
    {
        using var stream = typeof(PastQuests).Assembly.GetManifestResourceStream("FreshRoot.past-quests.json");
        return JsonSerializer.Deserialize<Definition[]>(stream)!;
    }
    private static readonly Lazy<Dictionary<uint,Definition>> EpicBranches = new(() =>
        Data.Value.Where(q => q.Epic && (q.Required.Length > 1 || q.Collisions.Length > 0)).ToDictionary(q => q.Id));
    internal static Definition EpicBranch(uint id) => EpicBranches.Value.GetValueOrDefault(id);
    private static readonly string[] Jobs={"swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"};
    private static bool CharacterMatches(Definition q,CharRow row)
    {
        bool Target(int[] t)=>t.Length==3&&t[0]==row.Job&&(t[1]<0||t[1]==(CharStore.GetGrowType(row)&15))&&(t[2]<0||t[2]==(CharStore.GetGrowType(row)>>4));
        return (q.Targets.Length==0||q.Targets.Any(Target))&&!q.NonTargets.Any(Target)&&(q.Job==""||q.Job=="all"||(row.Job>=0&&row.Job<Jobs.Length&&q.Job==Jobs[row.Job]))&&(q.Grow<0||q.Grow==(CharStore.GetGrowType(row)&15))&&(q.Awakening<0||q.Awakening==(CharStore.GetGrowType(row)>>4));
    }
    public static bool CanAcceptKnownQuest(CharRow row,uint id)
    {
        var q=Data.Value.FirstOrDefault(q=>q.Id==id);
        if(q==null)return true;
        var flags=CharStore.GetCompletedQuests(row).ToHashSet();
        return q.Level<=row.Level&&CharacterMatches(q,row)&&!q.Collisions.Any(flags.Contains)&&
            !q.Answers.Any(a=>a.Length==2&&Data.Value.Any(d=>flags.Contains(d.Id)&&d.Answers.Any(b=>b.Length==2&&a[0]==b[0]&&a[1]!=b[1])));
    }
    public static uint[] RetainedActive(CharRow row,IEnumerable<uint> completed)
    {
        var flags=completed.ToHashSet();var all=Data.Value.ToDictionary(q=>q.Id);
        return CharStore.GetAcceptedQuests(row).Where(id=>!flags.Contains(id)&&(!all.TryGetValue(id,out var q)||(CharacterMatches(q,row)&&!q.Collisions.Any(flags.Contains)&&
            !q.Answers.Any(a=>a.Length==2&&Data.Value.Any(d=>flags.Contains(d.Id)&&d.Answers.Any(b=>b.Length==2&&a[0]==b[0]&&a[1]!=b[1])))))).Distinct().ToArray();
    }
    public static uint[] Plan(CharRow row)
    {
        var before=CharStore.GetCompletedQuests(row).ToHashSet();var flags=before.ToHashSet();var active=CharStore.GetAcceptedQuests(row).ToHashSet();var all=Data.Value.ToDictionary(d=>d.Id);
        bool SkipBranchMatches(Definition q){bool T(int[] t)=>t.Length==3&&t[0]==row.Job&&(t[1]<0||t[1]==(CharStore.GetGrowType(row)&15));return q.Targets.Length>0&&q.Targets.Any(T);}
        bool Match(Definition q)=>q.Level<row.Level&&(CharacterMatches(q,row)||SkipBranchMatches(q));
        bool Tree(Definition q,HashSet<uint> pending,HashSet<uint> visiting){if(FactionQuests.Handles(q.Id)||!Match(q)||q.Answers.Any(a=>a.Length!=2||a[1]!=0||!flags.Contains((uint)a[0]))||!visiting.Add(q.Id)||q.Collisions.Any(id=>pending.Contains(id)||active.Contains(id))||q.Required.Length>0&&!q.Required.Any(g=>g.Length>0&&g.All(id=>flags.Contains(id)||pending.Contains(id))))return false;foreach(uint id in q.Children){if(flags.Contains(id)||pending.Contains(id))continue;if(!all.TryGetValue(id,out var child)||child.Parent!=q.Id||!Tree(child,pending,visiting))return false;}visiting.Remove(q.Id);pending.Add(q.Id);return true;}
        bool changed;do{changed=false;foreach(var q in Data.Value){if(flags.Contains(q.Id)||(q.Parent!=0&&!flags.Contains(q.Parent))||(!q.Epic&&q.Parent==0))continue;var pending=new HashSet<uint>();if(!Tree(q,pending,new()))continue;flags.UnionWith(pending);changed|=pending.Count>0;}}while(changed);
        return flags.Except(before).Order().ToArray();
    }
}
public sealed partial class CharStore
{
    public CharRow SkipPastQuests(CharRow expected,uint[] ids)
    {
        var completed=GetCompletedQuests(expected).Concat(ids).Distinct().Order().ToArray();
        var active=PastQuests.RetainedActive(expected,completed);
        if(ids.Length==0&&active.SequenceEqual(GetAcceptedQuests(expected)))return expected;
        var state=JsonNode.Parse(expected.StateJson).AsObject();
        state["completed_quests"]=JsonSerializer.SerializeToNode(completed);
        state["accepted_quests"]=JsonSerializer.SerializeToNode(active);
        return CommitCharacterState(expected,state.ToJsonString());
    }
}
