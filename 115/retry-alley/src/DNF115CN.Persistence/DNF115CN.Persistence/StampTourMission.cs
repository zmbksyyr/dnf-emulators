#nullable enable
using System;
using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record StampTourMission(int Group,int Id,string Type,int Goal,int DailyLimit,int WeeklyLimit,
    IReadOnlyList<int> Conditions,StampTourPrize Prize)
{
    public int Key => checked(Group*10+Id);
}

public sealed record StampTourGroup(int Group,IReadOnlyList<int> Buffs);
public sealed record StampTourProgress(int Group,int Id,string Type,int Count,int Goal,bool Claimed);
public sealed record StampTourDetail(StampTourView View,IReadOnlyList<StampTourProgress> Missions,
    IReadOnlyList<int> Groups,bool Complete,IReadOnlyList<int> ActiveBuffs)
{
    public StampTourActionStatus ActionStatus { get; init; }
}

public enum StampTourActionStatus
{
    None, Applied, Replayed, WrongEdition, InvalidMission, NotEligible, NoStamps, InvalidOperation
}

// Signals are produced by committed server business. A client never supplies counts or completion flags.
public sealed record StampTourSignal(string Key,string Type,int Count=1,int Value=0,int Day=0);

public sealed record StampTourOperation(int? Edition,string Kind,int Group=-1,int Mission=-1);
