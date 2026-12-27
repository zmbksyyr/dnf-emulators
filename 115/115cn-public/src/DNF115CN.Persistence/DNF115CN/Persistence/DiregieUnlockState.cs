using System;

namespace DNF115CN.Persistence;

public sealed record DiregieUnlockState(long Revision, string RulesHash, uint Quality, long WeaponInstance = 0L);

public sealed record DiregieUnlockChange(DiregieUnlockState? Before, DiregieUnlockState After);
