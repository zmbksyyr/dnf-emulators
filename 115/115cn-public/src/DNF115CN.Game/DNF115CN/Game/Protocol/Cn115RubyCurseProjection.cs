using System;
using System.IO;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RubyCurseProjection(PvfRubyCurseCatalog catalog, byte[] reservedCharacter)
{
	public byte[] Character(RubyCurseAccount account, long character, RubyCurseRun? active = null)
	{
		int completedFloor;
		if (active?.Encounter == null)
		{
			completedFloor = account.Character(character).Completed;
		}
		else
		{
			completedFloor = (active.Hidden ? active.Floor : (active.Floor - 1));
		}
		return RubyCurseCn115.Character(completedFloor, reservedCharacter);
	}

	public byte[] Account(RubyCurseAccount account, byte refresh)
	{
		return RubyCurseCn115.Account(account.Boxes, account.Claimed, refresh, account.ReservedAccountValue);
	}

	public byte[] Entry(RubyCurseRun run, RubyCurseAccount account)
	{
		if (run.Encounter == null)
		{
			throw new InvalidDataException("Ruby entry requires a scene");
		}
		RubyCurseAccount.Route route = account.Character(run.Owner.Character).Route;
		return RubyCurseCn115.Cleared(finished: false, run.Hidden ? run.Encounter.Dungeon : 0, checked((byte)(run.Hidden ? (PortalFloor(route ?? throw new InvalidDataException("Missing hidden route")) - 1) : 0)));
	}

	public byte[] Clear(RubyCurseRun run, RubyCurseAccount account)
	{
		RubyCurseAccount.Route route = account.Character(run.Owner.Character).Route;
		if (run.State != RubyCurseRun.RunState.Cleared || !run.RewardCommitted || route?.Floor != run.Floor)
		{
			throw new InvalidDataException("Ruby route is not committed");
		}
		return RubyCurseCn115.Cleared(run.Floor >= catalog.MaximumFloor, (!run.Hidden && !route.HiddenEntered) ? route.HiddenDungeon : 0, checked((byte)((run.Hidden || route.NextFloor > run.Floor + 1) ? (PortalFloor(route) - 1) : 0)));
	}

	public byte[] Town(RubyCurseAccount account, long character)
	{
		RubyCurseAccount.Progress progress = account.Character(character);
		RubyCurseAccount.Route route = progress.Route;
		return RubyCurseCn115.Cleared(progress.Completed >= catalog.MaximumFloor, ((object)route != null && route.HiddenEntered && !route.HiddenCompleted) ? route.HiddenDungeon : 0, checked((byte)(((object)route != null && route.NextFloor > route.Floor + 1) ? (route.NextFloor - 1) : 0)));
	}

	public int ResolvePortal(RubyCurseRun run, RubyCurseAccount account, int requested)
	{
		RubyCurseAccount.Route route = account.Character(run.Owner.Character).Route;
		if (run.State != RubyCurseRun.RunState.Cleared || !run.RewardCommitted || route?.Floor != run.Floor)
		{
			return 0;
		}
		if (!run.Hidden && route.HiddenDungeon != 0 && !route.HiddenEntered && requested == route.HiddenDungeon)
		{
			return requested;
		}
		if (route.NextFloor > catalog.MaximumFloor)
		{
			return 0;
		}
		int dungeon = catalog.Floors[route.NextFloor].Dungeon;
		bool flag = !run.Hidden && run.Floor < catalog.MaximumFloor && requested == catalog.Floors[run.Floor + 1].Dungeon;
		bool flag2 = run.Hidden && requested == catalog.Floors[PortalFloor(route)].Dungeon;
		if (!((requested == dungeon) | flag | flag2))
		{
			return 0;
		}
		return dungeon;
	}

	private int PortalFloor(RubyCurseAccount.Route route)
	{
		return Math.Min(route.NextFloor, catalog.MaximumFloor - 1);
	}
}
