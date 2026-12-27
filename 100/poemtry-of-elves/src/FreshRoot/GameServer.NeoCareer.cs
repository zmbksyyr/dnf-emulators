#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class NeoDimensionCN
{
    internal const uint CareerBook=490025098;
}

public sealed partial class CharStore
{
    // The native class-change book changes the low nibble of an existing career.
    // It neither selects a character for a level event nor completes any quests.
    internal CharRow? UseCareerBook(CharRow row,ushort slot,byte branch,out string reason)
    {
        reason="请确认职业、换装和转换书。";
        var swap=ProjectSkillSwitch(row);
        if(row.Level!=100 || row.Job is 9 or 10 || swap.Skill!=0 || swap.Rows.Count!=0 ||
            !AllowedBagPosition(row,NeoDimensionCN.CareerBook,slot))return null;
        int old=GetGrowType(row);
        if((old&15)==0 || (old>>4)>3)return null;
        reason="请选择同一角色系内的其他转职。";
        if (branch is <1 or >5 || branch==(old&15) || !SkillBranches.HasBranch(row.Job,branch)) return null;
        byte target=(byte)((old&0xf0)|branch);
        for (int stage=1;stage<=target>>4;stage++)
            if (AwakeningProfiles.Get(row.Job,branch,stage)==null)
            {
                reason="本版缺少这个转职的觉醒资料，无法保留原觉醒阶段。";
                return null;
            }
        reason="请整理技能栏后重试。";
        Dictionary<int,(int Level,int Slot)>? skills;
        try { skills=CareerSkills(row,target); }
        catch (InvalidDataException) { return null; }
        if (skills==null) return null;
        reason="转换书或角色状态已经变化，请重新选择。";
        var root=PrepareBagRemoval(row,[(0u,slot,NeoDimensionCN.CareerBook,1L)],out var bag);
        if (root==null) return null;
        root["grow_type"]=target;
        root["skills"]=ToSkillArray(skills);
        root["sp_spent"]=0L;
        if(IsSkillTreeExpanded(row))
        {
            var other=CareerSkills(row,target,true);
            if(other==null) return null;
            root[SkillTreeInactiveKey]=ToSkillArray(other);
            root[SkillTreeInactiveSpKey]=0L;
        }
        if (WriteReceivedItems(row,root.ToJsonString(),bag) is not {} state) return null;
        var after=row with {StateJson=state};
        if (CareerConflict(row,after) is {} conflict)
        {
            reason=conflict;
            return null;
        }

        return CommitCharacterState(row,state);
    }
}
