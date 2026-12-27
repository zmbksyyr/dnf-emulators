using System.Collections.Generic;

namespace DNF115CN.Protocol.Game;

public sealed record SkillMaterialRequestCn115(byte List, IReadOnlyList<SkillMaterialEntryCn115> Entries);
