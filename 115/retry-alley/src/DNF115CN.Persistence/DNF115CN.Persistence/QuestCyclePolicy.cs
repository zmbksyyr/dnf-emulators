namespace DNF115CN.Persistence;

public enum QuestCycleKind
{
	Daily,
	Repeatable
}

public sealed record QuestCyclePolicy(QuestCycleKind Kind, bool AccountScoped, bool ServerGroupScoped = false);
