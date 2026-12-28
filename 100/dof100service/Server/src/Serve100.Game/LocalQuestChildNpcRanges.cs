using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalQuestChildRangeBinding(ushort Parent,string ParentHash,ushort PreviousChild)
{
    public ImmutableArray<ushort> HiddenOnClear {get;init;}=[];
}

public static class LocalQuestChildNpcRanges
{
    public static bool Supported(LocalQuestDefinition? q)=>q is {Kind:LocalQuestKind.ReachRange,Grade:"sub",Subtype:0,UnsupportedReason:null}
        &&q.ChildRangeBinding is {} binding&&binding.Parent==q.Parent&&binding.Parent>0&&binding.Parent!=q.Id
        &&binding.PreviousChild>0&&binding.PreviousChild!=q.Id&&binding.PreviousChild!=q.Parent
        &&binding.ParentHash.Length==64&&binding.ParentHash.All(Uri.IsHexDigit)
        &&q.NpcRangeTarget is {} target&&q.DestinationDungeons.IsEmpty&&q.Children.IsEmpty
        &&q.Data is [>0,>0,>0]&&target.NpcId==q.Data[0]&&target.Town is >0 and <=byte.MaxValue&&target.Area<=byte.MaxValue;

    public static bool Qualified(LocalCharacter c,LocalQuestDefinition q)
    {
        if(q.Grade!="sub"||q.Subtype!=0)return true;
        if(!Supported(q))return false;
        var binding=q.ChildRangeBinding!;var state=c.Gameplay.Quests;
        if(state.Cleared.GetValueOrDefault(binding.Parent)!=0||state.Cleared.GetValueOrDefault(binding.PreviousChild)!=1
            ||state.Active.ContainsKey(binding.PreviousChild)||!state.Active.TryGetValue(binding.Parent,out var parent)
            ||parent.ObjectiveHash!=binding.ParentHash||parent.Remaining.IsDefault||parent.Remaining.Length!=1||parent.Receipts is null)
            return false;
        return binding.HiddenOnClear.All(id=>state.Cleared.GetValueOrDefault(id)==0);
    }
}
