#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const string CommandKey = "skill_commands";

    internal static Dictionary<int,int[]>? SkillCommands(CharRow row)
    {
        if (!row.StateJson.Contains("\"skill_commands\"")) return null;
        return JsonNode.Parse(row.StateJson)?[CommandKey]?.Deserialize<Dictionary<int,int[]>>();
    }

    internal CharRow? SaveSkillCommands(CharRow row,ushort op,byte[] body,bool master)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(op==332)
        {
            if(body.Length is not (0 or 4))return null;
            if(!root.Remove(CommandKey))return row;
        }
        else
        {
            if(op!=331 || body.Length==0)return null;
            int offset=1;
            var seen=new HashSet<int>();
            var commands=SkillCommands(row) ?? new();
            var learned=GetSkillTreeSnapshots(row,master).SelectMany(t=>t.Skills)
                .Where(t=>t.Level>0).Select(t=>t.Skill).ToHashSet();
            for(int i=0;i<body[0];i++)
            {
                if(offset+3>body.Length)return null;
                int id=BitConverter.ToUInt16(body,offset);
                int size=body[offset+2];
                offset+=3;
                if(id==0 || size is <1 or >5 || offset+size>body.Length || !seen.Add(id) ||
                   !learned.Contains(id) || SkillBranches.Get(row.Job,id,GetGrowType(row))?.Active!=true)return null;
                var keys=new int[size];
                for(int j=0;j<size;j++)
                {
                    int key=body[offset++];
                    if(j+1==size ? key is not (4 or 5 or 6 or 8) || (size==1 && key is 5 or 6)
                                 : key is 7 or >12)return null;
                    keys[j]=key;
                }
                commands[id]=keys;
            }
            // Both native request variants occur with an optional four-byte trailer.
            if(body.Length-offset is not (0 or 4))return null;
            if(seen.Count==0)return row;
            root[CommandKey]=JsonSerializer.SerializeToNode(commands);
        }
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private async Task SkillCommandAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        var valid=CurrentPlayer(s) && !IsDuelChannel(s) &&
            (s.Phase=="Town" || s.Phase=="Dungeon" && Packets.IsTrainingRoom(s.DungeonId));
        var saved=valid && s.Selected!=null ? _store.SaveSkillCommands(s.Selected,op,body,SkillMasterForDisplay(s)) : null;
        if(saved!=null)ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,op,saved==null?new byte[3]:new byte[]{1},"skill-command");
        _log.Write($"DIAG skill-command char={s.Selected?.Id} op={op} len={body.Length} saved={saved!=null}");
    }
}
