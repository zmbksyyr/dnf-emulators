using System;
using System.IO;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115EquipmentGold
{
	public sealed record Plan(uint WalletBefore, uint WalletCost, EquipmentAccountGoldConsumption? AccountGold);

    internal sealed record Shortage(uint Required, bool IncludesVault);

    internal static InvalidDataException Insufficient(string diagnostic, uint required, bool includesVault)
    {
        var error = new InvalidDataException(diagnostic);
        error.Data[typeof(Cn115EquipmentGold)] = new Shortage(required, includesVault);
        return error;
    }

	public static Plan Quote(SqliteInventoryStore store, CharacterRecord character, uint total, bool allowAccountVault, bool preferAccountVault = false)
	{
		uint num = checked((uint)store.Gold(character.AccountId, character.Id));
		if (preferAccountVault && allowAccountVault && total > 0)
		{
			AccountVaultGoldBalance accountVaultGold = store.AccountVaultGold(character.AccountId, character.Id);
			if (accountVaultGold != null && accountVaultGold.Capacity != 0 && accountVaultGold.Gold > 0)
			{
				uint vaultUse = Math.Min(total, accountVaultGold.Gold);
				uint walletUse = total - vaultUse;
				if (walletUse > num)
					throw Insufficient("Insufficient carried and account-vault equipment gold", total, true);
				return new Plan(num, walletUse, new EquipmentAccountGoldConsumption(accountVaultGold.Capacity, accountVaultGold.Gold, vaultUse));
			}
		}
		if (total <= num)
		{
			return new Plan(num, total, null);
		}
		if (!allowAccountVault)
		{
			throw Insufficient("Insufficient carried equipment gold", total, false);
		}
		AccountVaultGoldBalance accountVaultGoldBalance = store.AccountVaultGold(character.AccountId, character.Id);
		uint num2 = total - num;
		if ((object)accountVaultGoldBalance == null || accountVaultGoldBalance.Capacity == 0 || accountVaultGoldBalance.Gold < num2)
		{
			throw Insufficient("Insufficient carried and account-vault equipment gold", total, true);
		}
		return new Plan(num, num, new EquipmentAccountGoldConsumption(accountVaultGoldBalance.Capacity, accountVaultGoldBalance.Gold, num2));
	}
}
