using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private void MapQuestsRoutes(WebApplication web)
    {
        web.MapGet("/api/characters/{id:long}/quests",(long id)=>BuildQuests(id) is { } value?JsonResult(value):NotFound());
        web.MapPost("/api/characters/{id:long}/quests",(long id,HttpContext context,CancellationToken token)=>EditQuests(id,context,token));
        web.MapPost("/api/characters/{id:long}/complete-quests",(long id,HttpContext context,CancellationToken token)=>CompleteMainQuests(id,context,token));
    }

    private object? BuildQuests(long id)
    {
        var row=ReadCharacter(id);
        if(row is null)return null;
        var result=new List<(int Id,object Row)>();
        try
        {
            using var document=JsonDocument.Parse(row.Gameplay);
            if(TryGet(document.RootElement,"Quests",out var state))
            {
                AddQuests(state,"Active","active",result);
                AddQuests(state,"Cleared","completed",result);
            }
        }
        catch(JsonException) { }
        if(NativeEditing&&GmNativeCatalog.Get("quests") is {} listing)
            return QuestCatalog(row,result,listing);
        // 没有独立 GM 导出时，存档只包含已接和已完成任务。用启动时已解析的 PVF
        // 补上可搜索的未接取目录；这里只展示，接取资格仍由在线角色的任务规则判断。
        var recorded=result.Select(x=>x.Id).ToHashSet();
        foreach(var q in quests.All)
            if(q is {UnsupportedReason:null,Parent:0,Kind:not LocalQuestKind.Unsupported,Name.Length:>0}&&!recorded.Contains(q.Id))
                result.Add((q.Id,QuestRow(q.Id,q,"available")));
        return new {revision=row.Revision.ToString(CultureInfo.InvariantCulture),
            canEdit=operators.CanEditQuests(row.Account,(ushort)id),total=result.Count,
            quests=result.OrderBy(value=>value.Id).Select(value=>value.Row).ToArray()};
    }
    private static object QuestRow(ushort questId,LocalQuestDefinition? definition,string status)=>new
    {
        questId,name=definition?.Name??"",level=definition?.MinimumLevel??0,grade=definition?.Grade??"normal",status,
        account=false,accountRecorded=false,gmReady=status=="ready",trigger=status=="ready"?(object)0:"",description="",
        prerequisites=definition?.Required.SelectMany(row=>row).Distinct().ToArray()??Array.Empty<ushort>()
    };
    private void AddQuests(JsonElement state,string name,string status,List<(int Id,object Row)> result)
    {
        if(!TryGet(state,name,out var values)||values.ValueKind!=JsonValueKind.Object)return;
        foreach(var property in values.EnumerateObject())
        {
            if(!ushort.TryParse(property.Name,NumberStyles.None,CultureInfo.InvariantCulture,out ushort questId))continue;
            bool ready=status=="active"&&TryGet(property.Value,"GmReady",out var flag)&&flag.ValueKind==JsonValueKind.True;
            result.Add((questId,QuestRow(questId,quests.Get(questId),ready?"ready":status)));
        }
    }

    private async Task<IResult> EditQuests(long id,HttpContext context,CancellationToken token)
    {
        if(id is <=0 or >ushort.MaxValue)return Error("角色编号无效。");
        var body=await ReadJsonAsync(context,token);
        if(body is null)return Error("请求正文无效。");
        string? action=Text(body.Value,"action");
        LocalGmWebQuestAction? operation=action switch
        {
            "accept"=>LocalGmWebQuestAction.Accept,
            "ready"=>LocalGmWebQuestAction.Ready,
            "complete" or "complete-chain"=>LocalGmWebQuestAction.Complete,
            "give-up"=>LocalGmWebQuestAction.Abandon,
            "uncomplete" or "uncomplete-chain"=>LocalGmWebQuestAction.Uncomplete,
            _=>null
        };
        if(operation is null)
            return Error("请选择接受、标记可交、放弃、无奖励完成、取消完成或连锁操作。",501,true);
        if(!TryGet(body.Value,"questIds",out var ids)||ids.ValueKind!=JsonValueKind.Array)
            return Error("请选择任务。");
        var questIds=new List<ushort>();
        foreach(var element in ids.EnumerateArray())
        {
            if(element.ValueKind!=JsonValueKind.Number||!element.TryGetInt32(out int value)||value is <=0 or >29999)
                return Error("任务编号无效。");
            questIds.Add((ushort)value);
        }
        if(questIds.Count==0)return Error("请选择任务。");
        var row=ReadCharacter(id);
        if(row is null)return Error("角色不存在，请刷新角色列表。",404);
        Guid request=Guid.TryParse(Text(body.Value,"requestId"),out var parsed)?parsed:Guid.NewGuid();
        ushort[] targets=action=="complete-chain"?PrerequisiteClosure(quests,questIds)
            :action=="uncomplete-chain"?DependentClosure(quests,questIds):questIds.Distinct().ToArray();
        var (success,firstError,notified)=await operators.EditWebQuestsAsync(row.Account,(ushort)id,
            operation.Value,targets,request,quests,token);
        if(success==0)return Error(firstError??"任务修改失败。",409);
        string message=$"已处理 {success}/{targets.Length} 个任务。";
        if(success<targets.Length)message+="部分任务未处理："+(firstError??"");
        if(!notified)message+="已处理的任务已保存，客户端未能同步，请重选角色查看，无需重复操作。";
        return JsonResult(new {message,replay=false,detail=new { }});
    }

    internal static ushort[] PrerequisiteClosure(ILocalQuestCatalog catalog,IEnumerable<ushort> roots)
    {
        var seen=new HashSet<ushort>();
        var stack=new Stack<ushort>(roots);
        while(stack.Count>0)
        {
            ushort id=stack.Pop();
            if(!seen.Add(id))continue;
            var definition=catalog.Get(id);
            if(definition is null)continue;
            if(definition.Parent!=0)stack.Push(definition.Parent);
            foreach(var group in definition.Required)
                foreach(ushort required in group)
                    if(required!=0)stack.Push(required);
        }
        return [..seen];
    }

    internal static ushort[] DependentClosure(ILocalQuestCatalog catalog,IEnumerable<ushort> roots)
    {
        var edges=new Dictionary<ushort,List<ushort>>();
        void Edge(ushort from,ushort to)
        {
            if(from==0||to==0)return;
            if(!edges.TryGetValue(from,out var list))edges[from]=list=[];
            list.Add(to);
        }
        foreach(var definition in catalog.All)
        {
            foreach(var group in definition.Required)
                foreach(ushort required in group)Edge(required,definition.Id);
            foreach(ushort child in definition.Children)Edge(definition.Id,child);
        }
        var seen=new HashSet<ushort>();
        var queue=new Queue<ushort>(roots);
        while(queue.Count>0)
        {
            ushort id=queue.Dequeue();
            if(!seen.Add(id))continue;
            if(edges.TryGetValue(id,out var dependents))
                foreach(ushort dependent in dependents)queue.Enqueue(dependent);
        }
        return [..seen];
    }
}
