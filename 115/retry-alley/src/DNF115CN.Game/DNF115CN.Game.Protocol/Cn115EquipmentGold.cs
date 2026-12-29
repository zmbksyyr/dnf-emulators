using System.IO;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115EquipmentGold
{
	public sealed record Plan(uint WalletBefore, uint WalletCost, EquipmentAccountGoldConsumption? AccountGold);

	public static Plan Quote(SqliteInventoryStore store, CharacterRecord character, uint total, bool allowAccountVault)
	{
		uint num = checked((uint)store.Gold(character.AccountId, character.Id));
		if (total <= num)
		{
			return new Plan(num, total, null);
		}
		if (!allowAccountVault)
		{
			throw new InvalidDataException("Insufficient carried equipment gold");
		}
		AccountVaultGoldBalance accountVaultGoldBalance = store.AccountVaultGold(character.AccountId, character.Id);
		uint num2 = total - num;
		if ((object)accountVaultGoldBalance == null || accountVaultGoldBalance.Capacity == 0 || accountVaultGoldBalance.Gold < num2)
		{
			throw new InvalidDataException("Insufficient carried and account-vault equipment gold");
		}
		return new Plan(num, num, new EquipmentAccountGoldConsumption(accountVaultGoldBalance.Capacity, accountVaultGoldBalance.Gold, num2));
	}
}
