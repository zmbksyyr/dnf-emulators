using System;
using System.Buffers.Binary;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Premiums(SqlitePremiumStore store, TimeProvider? time = null, PvfPremiumEffects? effects = null)
{
	public Cn115CubeContract? CubeContract { get; set; }

	public Cn115DevilContracts? DevilContracts { get; set; }

	public byte[][] SelectionPrivileges(long account)
	{
		long now = (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
		return (from s in store.List(account)
			where s.UntilSeconds > now
			select s).Select(delegate(PremiumState s)
		{
			byte[] obj = new byte[9] { s.Type, 0, 0, 0, 0, 0, 0, 0, 0 };
			BinaryPrimitives.WriteInt64LittleEndian(obj.AsSpan(1), s.UntilSeconds - now);
			return obj;
		}).ToArray();
	}

	public static uint ApplyExperienceBonus(uint amount, int percent)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(percent, "percent");
		checked
		{
			return (uint)(amount + unchecked(checked(unchecked((ulong)amount) * unchecked((ulong)checked((uint)percent))) / 100));
		}
	}

	public int ExperienceBonusPercent(long account)
	{
		if (effects == null)
		{
			return 0;
		}
		long now = (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
		return (from p in store.List(account)
			where p.UntilSeconds > now
			select effects.ExperienceBonusPercent(p.Type)).DefaultIfEmpty(0).Max();
	}

	




	public int BlackDiamondExperiencePercent(long account)
	{
		if (effects == null)
		{
			return 0;
		}
		long now = (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
		int best = 0;
		foreach (PremiumState row in store.List(account))
		{
			if (row.UntilSeconds <= now || !Cn115PremiumGate.EffectEnabled(row.Type))
			{
				continue;
			}
			int percent = effects.BlackDiamondExperienceBonusPercent(row.Type);
			if (percent > best)
			{
				best = percent;
			}
		}
		return best;
	}

	public int SkillLevelBonus(long account)
	{
		if (effects == null)
		{
			return 0;
		}
		long now = (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
		return (from p in store.List(account)
			where p.UntilSeconds > now
			select effects.SkillLevelBonus(p.Type)).DefaultIfEmpty(0).Max();
	}

	public int EquipmentLevelBonus(long account, int rarity)
	{
		if (effects == null)
		{
			return 0;
		}
		long now = (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
		return (from p in store.List(account)
			where p.UntilSeconds > now
			select effects.EquipmentLevelBonus(p.Type, rarity)).DefaultIfEmpty(0).Max();
	}

	public async Task SendAsync(GameConnectionState connection, long account, CancellationToken ct)
		=> await SendAsync(connection, account, ct, static () => true);

	public async Task SendAsync(GameConnectionState connection, long account, CancellationToken ct, Func<bool> canSend)
	{
		ct.ThrowIfCancellationRequested();
		if (!canSend()) return;
		if (connection.Session.AccountId != account)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		long now = (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
		PremiumState[] array = store.List(account);
		foreach (PremiumState premiumState in array)
		{
			ct.ThrowIfCancellationRequested();
			if (!canSend()) return;
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 66, Cn115PacketCipher.Transform(keys, 66, PremiumContractCn115.Build(premiumState.Type, Math.Max(0L, premiumState.UntilSeconds - now)), encrypt: true)), "CN115 persisted premium duration", ct);
		}
		if (!canSend()) return;
		if (CubeContract != null)
		{
			long? selectedCharacterId = connection.Session.SelectedCharacterId;
			if (selectedCharacterId.HasValue)
			{
				long valueOrDefault = selectedCharacterId.GetValueOrDefault();
				await CubeContract.SendSnapshotAsync(connection, account, valueOrDefault, ct);
			}
		}
		if (DevilContracts != null)
		{
			ct.ThrowIfCancellationRequested();
			if (!canSend()) return;
			await DevilContracts.SendAsync(connection, account, ct);
		}
	}
}
