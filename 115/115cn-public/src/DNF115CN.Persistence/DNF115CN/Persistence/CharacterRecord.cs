namespace DNF115CN.Persistence;

public sealed record CharacterRecord(long Id, long AccountId, int Slot, string Name, byte[] NameBytes, byte Job, byte Growth, byte Level, long Experience = 0L, bool TutorialCompleted = false, byte Awakening = 0, uint TownId = 38u, uint AreaId = 0u, ushort X = 1677, ushort Y = 222, byte TownState = 5, byte EquipmentSlots = 0, bool CreatedAsOdyssey = false, bool OdysseyGraduated = false, byte[]? CreationOptions = null, byte FixedSlot = 0)
{
	public bool IsOdyssey
	{
		get
		{
			if (CreatedAsOdyssey)
			{
				return !OdysseyGraduated;
			}
			return false;
		}
	}
}
