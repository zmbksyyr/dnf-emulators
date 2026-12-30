using System;
using System.Buffers.Binary;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record WisdomRun(LegacyHellRun Waves, uint FinalMonster, byte Rarity, byte[][] Cores, byte[] Preview)
{
	public bool Final(QuestAdventureState run)
	{
		if (run.CurrentRoom.Map.MapId == Waves.Route.Map)
		{
			return run.CurrentRoom.Map.Records.Any((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == FinalMonster && run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))));
		}
		return false;
	}
}
