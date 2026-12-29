using System.Collections.Generic;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record QuestMaterialPlan(IReadOnlyList<InventoryItemRecord> Inventory, IReadOnlyList<QuestRecord> Quests, Cn115StackGrantPlanner.Plan Grant, bool BagFull);
