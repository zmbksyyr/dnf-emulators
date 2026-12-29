using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record ExplorerCollectionPlan(uint Group, IReadOnlyList<uint> Items, int Required, bool Supported, IReadOnlyList<MailAttachment> Rewards);
