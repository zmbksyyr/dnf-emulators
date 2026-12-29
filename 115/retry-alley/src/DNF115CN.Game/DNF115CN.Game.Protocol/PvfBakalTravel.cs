using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class PvfBakalTravel(PvfModernRaidCatalog.Entry rules)
{
	private readonly PvfBakalNavigation navigation = rules.BakalNavigation ?? throw new InvalidDataException("Missing Bakal navigation");

	private readonly PvfBakalEncounters encounters = rules.BakalEncounters ?? throw new InvalidDataException("Missing Bakal encounters");

	private static bool Matches(BakalBattleCn115.Crossing request, PvfBakalNavigation.Destination route)
	{
		int dungeon = request.Dungeon;
		int difficulty = request.Difficulty;
		int x = request.X;
		int y = request.Y;
		int spawnX = request.SpawnX;
		int spawnY = request.SpawnY;
		int width = request.Width;
		int height = request.Height;
		int dungeon2 = route.Dungeon;
		int difficulty2 = route.Difficulty;
		int x2 = route.X;
		int y2 = route.Y;
		int spawnX2 = route.SpawnX;
		int spawnY2 = route.SpawnY;
		int width2 = route.Width;
		int height2 = route.Height;
		if (dungeon == dungeon2 && difficulty == difficulty2 && x == x2 && y == y2 && spawnX == spawnX2 && spawnY == spawnY2 && width == width2)
		{
			return height == height2;
		}
		return false;
	}

	public PvfBakalNavigation.Destination Camp(int town, int area, BakalBattleCn115.Crossing request)
	{
		if (rules.WaitingRoom.Length == 0 || town != rules.WaitingRoom[0] || !navigation.Camps.TryGetValue(area, out PvfBakalNavigation.Camp value) || !Matches(request, value.Exit))
		{
			throw new InvalidDataException("Bakal crossing is not this camp's authored exit");
		}
		return value.Exit;
	}

	public PvfBakalNavigation.Destination Cross(int currentDungeon, int currentMap, BakalBattleCn115.Crossing request)
	{
		PvfBakalNavigation.Destination[] array = (from r in navigation.Routes
			where r.Dungeon == currentDungeon && r.Map == currentMap && Matches(request, r.Target)
			select r.Target).Distinct().ToArray();
		if (array.Length != 1)
		{
			throw new InvalidDataException("Bakal crossing is not installed in the owned map");
		}
		return array[0];
	}

	public PvfBakalEncounters.Encounter? Encounter(PvfBakalNavigation.Destination target, string? worldMonster)
	{
		if (!encounters.Encounters.TryGetValue(target.Dungeon, out PvfBakalEncounters.Encounter value))
		{
			return null;
		}
		if (!navigation.Routes.Any((PvfBakalNavigation.Route r) => r.Target == target) && !navigation.Camps.Values.Any((PvfBakalNavigation.Camp c) => c.Exit == target))
		{
			throw new InvalidDataException("External Bakal crossing is not an authored destination");
		}
		if (worldMonster == null)
		{
			return null;
		}
		if (worldMonster != value.Name)
		{
			throw new InvalidDataException("Bakal encounter differs from its world generation");
		}
		return value;
	}

	public PvfBakalEncounters.Encounter NormalReturn(int currentDungeon, int currentMap, BakalBattleCn115.Movement request)
	{
		if (encounters.Encounters.TryGetValue(currentDungeon, out PvfBakalEncounters.Encounter value) && currentMap == value.BattleMap)
		{
			int x = request.X;
			int y = request.Y;
			ushort spawnX = request.SpawnX;
			ushort spawnY = request.SpawnY;
			ushort width = request.Width;
			ushort height = request.Height;
			int normalX = value.NormalX;
			int normalY = value.NormalY;
			int returnX = value.ReturnX;
			int returnY = value.ReturnY;
			int returnWidthX = value.ReturnWidthX;
			int returnWidthY = value.ReturnWidthY;
			if (x == normalX && y == normalY && spawnX == returnX && spawnY == returnY && width == returnWidthX && height == returnWidthY)
			{
				return value;
			}
		}
		throw new InvalidDataException("Bakal normal-map return differs from the installed boss death script");
	}
}
