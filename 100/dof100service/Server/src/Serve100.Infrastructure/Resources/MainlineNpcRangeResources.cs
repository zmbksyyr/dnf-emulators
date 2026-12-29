using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Confirmed mainline NPC objectives with frozen placements and visibility inputs.
internal static class MainlineNpcRangeResources
{
    internal static bool IsWestCoastDock(ushort id,string grade,ImmutableArray<int> data,string text)=>
        id==7978&&grade=="mission"&&data is [11,50,50]
        &&LocalGameplayResourceText.Scalar(text,"npc index",-1)==100000115
        &&LocalGameplayResourceText.Scalar(text,"complete npc index",-1)==100000129
        &&LocalGameplayResourceText.Scalar(text,"pre required quest",-1)==7977
        &&LocalGameplayResourceText.Section(text,"main quest").Length==0;

    internal static LocalQuestDefinition Prepare(PvfResourceProvider resources,TownRouteCatalog routes,LocalQuestDefinition quest)
    {
        uint npcId=checked((uint)quest.Data[0]);
        bool hiddenNpc=npcId is 100000091 or 100000374;
        // 歌兰蒂斯只在联盟营地剧情阶段出现。其他目标来自当前任务对应的城镇地图。
        bool dock=quest.Grade=="mission"&&npcId==11;
        var (townId,area)=dock?((ushort)40,(ushort)1):npcId==100000374?((ushort)40,(ushort)3):routes.QuestNpcArea(npcId,quest);
        var towns = resources.ReadIndex("town", 1024 * 1024);
        var npcs = resources.ReadIndex("npc", 1024 * 1024);
        if (!towns.Entries.TryGetValue(townId, out string? townPath) || !npcs.Entries.TryGetValue(npcId, out string? npcPath))
            throw new InvalidDataException("NPC range town or NPC index entry is missing");
        townPath = LocalGameplayResourceText.Path(townPath, "town");
        npcPath = LocalGameplayResourceText.Path(npcPath, "npc");
        string npcHash = resources.Probe(npcPath).Sha256;
        string hiddenHash = resources.Probe(TownNpcPlacements.HiddenNpcPath).Sha256;
        string hidden=resources.ReadText(TownNpcPlacements.HiddenNpcPath, 1024 * 1024), npc=resources.ReadText(npcPath,1024*1024);
        string visibilityHash="";
        if(hiddenNpc)
        {
            MainlineHiddenNpcRangeResources.ValidateHidden(hidden,npc,npcHash,npcId);
            visibilityHash=MainlineHiddenNpcRangeResources.VisibilityHash(resources,npcId);
        }
        else TownNpcPlacements.ValidateVisibility(hidden,npc,npcId);
        string town=resources.ReadText(townPath,1024*1024),townHash=resources.Probe(townPath).Sha256;
        if(dock)
        {
            var dockEvidence=new StringBuilder().Append(townHash).Append(hiddenHash).Append(npcHash);
            var phases=routes.WestCoastDockPhases(path=>dockEvidence.Append(resources.Probe(path).Sha256));
            var first=phases[0];
            string proof=Hash(dockEvidence.ToString());
            return quest with {NpcRangeTarget=new(npcId,townId,first.Area,first.X,first.Y,proof)
                {Visibility=new(quest.Id,proof){Phases=phases}},Hash=Hash(quest.Hash+"\n"+proof)};
        }
        (string Text,string Hash) ReadMap(string path)=>(resources.ReadText(path,1024*1024),resources.Probe(path).Sha256);
        var target=npcId==100000374?MainlineHiddenNpcRangeResources.FreezeGrandis(town,townHash,ReadMap)
            :TownNpcPlacements.FreezeTarget(town,townHash,ReadMap,npcId,townId,area);
        if(npcId==100000091 && (target.X!=573||target.Y!=88))throw new InvalidDataException("Ron target moved outside the confirmed quest scene");
        string evidence=target.ResourceHash+"\n"+hiddenHash+"\n"+npcHash+(hiddenNpc?"\n"+visibilityHash:"");
        // 最早接入的NPC13 目标直接把资源串纳入任务摘要，保留已接任务的原有进度。
        string objective=npcId==13?evidence:Hash(evidence);
        if(npcId!=13)target=target with {ResourceHash=objective,Visibility=hiddenNpc?new(quest.Id,visibilityHash):null};
        return quest with {NpcRangeTarget=target,Hash=Hash(quest.Hash+"\n"+objective)};
        static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
