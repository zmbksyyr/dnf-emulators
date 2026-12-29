namespace DNF115CN.Game.Protocol;

public static class Cn115LegacyRaidKillMission
{
	public static string? Resolve(byte actorType, bool bossDeath, bool nonBlocking, bool clearSignal)
	{
		if (actorType == 3)
		{
			return bossDeath ? "Kill_BossMonster" : null;
		}

		if (actorType is 0 or 2 && (!nonBlocking || clearSignal))
		{
			return "Kill_Monster";
		}

		return null;
	}
}
