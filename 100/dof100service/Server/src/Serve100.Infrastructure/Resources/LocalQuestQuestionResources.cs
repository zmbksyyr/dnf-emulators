using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>问答类任务的资源解析与 NPC 范围目标准备。</summary>
internal static class LocalQuestQuestionResources
{
    private const string DanaHash="EF82936B2E574D416BEF29DC7E77D0DB9ABC82FA7911F38D5FB40F85D8125301";
    internal static byte Parse(ushort id,string grade,int subtype,ImmutableArray<int> data,string text)
    {
        int expected=id==3868?3:id==3869?2:0;
        if(expected==0||grade!="epic"||subtype!=-1||!data.SequenceEqual(new[]{331})
            ||LocalGameplayResourceText.Scalar(text,"npc index",-1)!=331
            ||LocalGameplayResourceText.Scalar(text,"complete npc index",-1)!=-1
            ||!Regex.IsMatch(LocalGameplayResourceText.Section(text,"go guide"),@"\A22\s+3\s+331\s+-1\s+`\[bottom\]`\z"))
            throw new InvalidDataException("Question has no confirmed native NPC choice owner");
        var blocks=LocalGameplayResourceText.Blocks(text,"question info");
        if(blocks.Length!=1||Regex.Matches(text,@"(?m)^\[/question info\]\s*$").Count!=1)throw new InvalidDataException("Question requires one complete option declaration");
        string raw=blocks[0];var values=Regex.Matches(raw,@"\G\s*`(?<value>[^`]+)`\s*");
        if(values.Count!=expected+2||values[^1].Index+values[^1].Length!=raw.Length
            ||values.Any(m=>string.IsNullOrWhiteSpace(m.Groups["value"].Value)))
            throw new InvalidDataException("Question title, text or option count differs from the confirmed resource");
        return checked((byte)expected);
    }
    internal static LocalQuestNpcRangeTarget Prepare(PvfResourceProvider resources,LocalQuestDefinition q)
    {
        if(q.Id is not (3868 or 3869))throw new InvalidDataException("Unknown question placement");
        var towns=resources.ReadIndex("town",1024*1024);var npcs=resources.ReadIndex("npc",1024*1024);
        if(!towns.Entries.TryGetValue(22,out string? townPath)||!npcs.Entries.TryGetValue(331,out string? npcPath))
            throw new InvalidDataException("Question town or NPC index is missing");
        townPath=LocalGameplayResourceText.Path(townPath,"town");npcPath=LocalGameplayResourceText.Path(npcPath,"npc");
        string npcHash=resources.Probe(npcPath).Sha256,hiddenHash=resources.Probe(TownNpcPlacements.HiddenNpcPath).Sha256;
        TownNpcPlacements.ValidateVisibility(resources.ReadText(TownNpcPlacements.HiddenNpcPath,1024*1024),
            resources.ReadText(npcPath,1024*1024),npcHash,331,DanaHash);
        (string Text,string Hash) ReadMap(string path)=>(resources.ReadText(path,1024*1024),resources.Probe(path).Sha256);
        var target=TownNpcPlacements.FreezeTarget(resources.ReadText(townPath,1024*1024),resources.Probe(townPath).Sha256,ReadMap,331,22,3);
        if(target.X!=1369||target.Y!=223)throw new InvalidDataException("Question NPC moved outside the confirmed scene");
        return target with {ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ResourceHash+"\n"+npcHash+"\n"+hiddenHash)))};
    }
}
