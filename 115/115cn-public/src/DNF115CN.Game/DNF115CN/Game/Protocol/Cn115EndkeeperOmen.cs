using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 115 级终末调律者 4 槽「调律征兆」状态机与 S2830/S2831 线协议编码。
/// 规则读取当前 PVF 的 contents/2026/endkeeperoforder/etc/endkeeperoforder.ctp 与
/// etc/rewardboostinfo/endkeeperoforder/normal.ctp [coupon drop table]，
/// 入场冻结并持久化于 R167 快照，通关幂等提交一次（endkeeper-omen:{runId}:{i}:{item}）。
/// </summary>
public sealed class Cn115EndkeeperOmen
{
	public sealed record OmenDecision(
		long AccountId,
		long CharacterId,
		uint Dungeon,
		int Roll,
		int Outcome,
		int[] Before,
		int[] After,
		int[] Rewards,
		int Count,
		bool FirstOmenObtained,
		bool ForcedFirst);

	public sealed record OmenCommitResult(bool Saved, int RewardsGranted);

	private sealed record CouponDropEntry(int Item, long Weight);

	private sealed record CouponRow(int ObtainProb, int DropProb, CouponDropEntry[] List);

	private readonly SqliteCharacterStore characters;
	private readonly Cn115Inventory inventory;
	private readonly SqliteEndkeeperProgressStore omenStore;
	private readonly CouponRow[] couponRows;
	private readonly uint omenDungeon;
	private readonly int firstOmenClearCount;

	public bool Enabled => couponRows.Length > 0;
	public uint OmenDungeon => omenDungeon;
	public int FirstOmenClearCount => firstOmenClearCount;

	public Cn115EndkeeperOmen(
		PvfGameContent content,
		SqliteCharacterStore characters,
		Cn115Inventory inventory,
		SqliteEndkeeperProgressStore omenStore)
	{
		this.characters = characters;
		this.inventory = inventory;
		this.omenStore = omenStore;
		(omenDungeon, firstOmenClearCount) = LoadOmenConfig(content);
		couponRows = LoadCouponRows(content, omenDungeon);
	}

	private static (uint Dungeon, int FirstClearCount) LoadOmenConfig(PvfGameContent content)
	{
		const string path = "contents/2026/endkeeperoforder/etc/endkeeperoforder.ctp";
		try
		{
			if (content.Source.Contains(path))
			{
				PvfCtpTable ctp = new(content.Source.ReadRaw(path));
				int dungeon = RootInt(ctp, "[dungeon index]");
				int first = RootInt(ctp, "[first omen clear count]");
				if (dungeon > 0 && first > 0)
				{
					return ((uint)dungeon, first);
				}
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine("[ENDKEEPER] omen config read failed: " + ex.Message);
		}
		return (Cn110TunerAdmission.Final, 30);
	}

	private static CouponRow[] LoadCouponRows(PvfGameContent content, uint expectedDungeon)
	{
		const string path = "etc/rewardboostinfo/endkeeperoforder/normal.ctp";
		if (!content.Source.Contains(path))
		{
			return Array.Empty<CouponRow>();
		}
		PvfCtpTable ctp = new(content.Source.ReadRaw(path));
		PvfCtpTable.Record? dungeonRoot = ctp.Records.FirstOrDefault(r => r.Key == "[dungeon index]");
		if (dungeonRoot == null || dungeonRoot.Values.Length == 0 || (uint)dungeonRoot.Values[0].Integer != expectedDungeon)
		{
			return Array.Empty<CouponRow>();
		}
		List<CouponRow> coupons = new();
		foreach (PvfCtpTable.Record root in ctp.Records.Where(r => r.Parent == -1 && r.Key == "[coupon drop table]"))
		{
			int obtain = ReadInt(ctp, root, "[obtain prob]");
			int drop = ReadInt(ctp, root, "[drop prob]");
			CouponDropEntry[] list = ReadList(ctp, root, "[drop list]") ?? Array.Empty<CouponDropEntry>();
			coupons.Add(new CouponRow(obtain, drop, list));
		}
		return coupons.ToArray();
	}

	private static int RootInt(PvfCtpTable ctp, string key)
	{
		PvfCtpTable.Record? root = ctp.Records.FirstOrDefault(r => r.Parent == -1 && r.Key == key);
		return root == null || root.Values.Length == 0 ? 0 : root.Values[0].Integer;
	}

	private static int ReadInt(PvfCtpTable ctp, PvfCtpTable.Record parent, string key)
	{
		PvfCtpTable.Record? child = Child(ctp, parent, key);
		return child == null || child.Values.Length == 0 ? 0 : child.Values[0].Integer;
	}

	private static CouponDropEntry[]? ReadList(PvfCtpTable ctp, PvfCtpTable.Record parent, string key)
	{
		PvfCtpTable.Record? child = Child(ctp, parent, key);
		if (child == null || child.Values.Length % 3 != 0)
		{
			return null;
		}
		List<CouponDropEntry> list = new();
		for (int i = 0; i < child.Values.Length; i += 3)
		{
			int weight = child.Values[i + 1].Integer;
			int item = child.Values[i + 2].Integer;
			if (item > 0 && weight > 0)
			{
				list.Add(new CouponDropEntry(item, weight));
			}
		}
		return list.ToArray();
	}

	private static PvfCtpTable.Record? Child(PvfCtpTable ctp, PvfCtpTable.Record parent, string key)
	{
		var link = parent.Children.FirstOrDefault(c => c.Key == key);
		return link.Records == null || link.Records.Length == 0 ? null : ctp.Records[link.Records[0]];
	}

	private static int[] NormalizeCoupons(int[]? coupons)
	{
		if (coupons == null || coupons.Length == 0)
		{
			return Array.Empty<int>();
		}
		List<int> list = new(4);
		foreach (int coupon in coupons)
		{
			if (coupon <= 0 || list.Contains(coupon)) break;
			list.Add(coupon);
			if (list.Count == 4) break;
		}
		return list.ToArray();
	}

	public OmenDecision? PrepareOmen(CharacterRecord player, uint dungeon, Random random)
	{
		if (dungeon != omenDungeon || couponRows.Length == 0)
		{
			return null;
		}
		EndkeeperProgressRecord saved = omenStore.Load(player.AccountId, player.Id);
		int[] before = NormalizeCoupons(saved.Coupons);
		if (before.Length > 4)
		{
			throw new InvalidDataException($"Invalid current CN Endkeeper omen table: dungeon={dungeon} held={before.Length} rows={couponRows.Length}");
		}
		int count = Math.Max(0, saved.FreeEntryClears);
		bool hasCarry = saved.FirstOmenObtained || before.Length != 0;
		bool first = !hasCarry && dungeon == omenDungeon && (long)count + 1 >= firstOmenClearCount;
		int rowIndex = Math.Min(before.Length, couponRows.Length - 1);
		CouponRow row = couponRows[rowIndex];
		int nextStage = before.Length + 1;
		CouponDropEntry[] eligible = (before.Length < 4 && nextStage < couponRows.Length && couponRows[nextStage].List.Length > 0)
			? couponRows[nextStage].List.Where(e => e.Item > 0 && !before.Contains(e.Item)).ToArray()
			: Array.Empty<CouponDropEntry>();
		bool canObtain = eligible.Length > 0;
		int effectiveObtainProb = canObtain ? Math.Max(0, row.ObtainProb) : 0;
		int effectiveDropProb = before.Length > 0 ? Math.Max(0, row.DropProb) : 0;
		int roll = random.Next(1_000_000);
		int[] after;
		int[] rewards;
		int outcome;
		if (canObtain && (first || roll < effectiveObtainProb))
		{
			int chosen = Pick(eligible, random).Item;
			after = before.Append(chosen).ToArray();
			rewards = Array.Empty<int>();
			outcome = 1;
		}
		else if (before.Length > 0 && roll < effectiveObtainProb + effectiveDropProb)
		{
			after = Array.Empty<int>();
			rewards = before.ToArray();
			outcome = 2;
		}
		else
		{
			after = before.ToArray();
			rewards = Array.Empty<int>();
			outcome = before.Length != 0 ? 4 : 0;
		}
		bool firstOmen = hasCarry || outcome == 1;
		return new OmenDecision(player.AccountId, player.Id, dungeon, roll, outcome, before, after, rewards, count, firstOmen, first);
	}

	public static byte[] BuildPartyState(OmenDecision decision, bool cleared)
	{
		byte[] payload = new byte[69];
		int count = Math.Min(decision.After.Length, 4);
		for (int i = 0; i < count; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(i * 4), decision.After[i]);
		}
		payload[16] = cleared ? (byte)0 : (byte)(decision.After.Length > 0 ? 4 : 0);
		payload[68] = cleared ? (byte)1 : (byte)0;
		return payload;
	}

	public static byte[] BuildCounterState(OmenDecision decision)
	{
		byte[] payload = new byte[20];
		int count = Math.Min(decision.After.Length, 4);
		for (int i = 0; i < count; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(i * 4), decision.After[i]);
		}
		BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(16), checked(decision.Count + 1));
		return payload;
	}

	public OmenCommitResult CommitOmen(OmenDecision decision, string runId)
	{
		string normalizedRun = NormalizeRunKey(runId);
		string commitKey = $"ordinary:endkeeper-omen-commit:{normalizedRun}";
		if (inventory.Store.HasCharacterGrant(decision.AccountId, decision.CharacterId, commitKey))
		{
			return new OmenCommitResult(false, 0);
		}
		CharacterRecord? player = characters.Find(decision.AccountId, decision.CharacterId);
		if (player == null)
		{
			return new OmenCommitResult(false, 0);
		}
		int granted = 0;
		List<int> undelivered = new();
		if (decision.Rewards.Length > 0)
		{
			for (int i = 0; i < decision.Rewards.Length; i++)
			{
				int item = decision.Rewards[i];
				string key = $"ordinary:endkeeper-omen:{normalizedRun}:{i}:{item}";
				if (inventory.Store.HasCharacterGrant(player.AccountId, player.Id, key))
				{
					continue;
				}
				bool delivered = false;
				try
				{
					byte[] core = inventory.NewGroundState((uint)item, 1);
					Cn115Inventory.GroundPickup? pickup = inventory.PlanGroundPickup(player, core);
					if (pickup != null && inventory.ApplyGroundPickup(player, key, 0u, pickup))
					{
						delivered = true;
						granted++;
					}
					else
					{
						long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
						MailAttachment attachment = new((uint)item, 1u, core, Array.Empty<byte>(), Array.Empty<byte>());
						SpecialDungeonMail mail = new(
							DeterministicMailRequestId(key),
							"终末调律者",
							nowSec,
							checked(nowSec + 30L * 86400),
							new[] { attachment });
						if (inventory.Store.ApplyDungeonReward(
							player.AccountId,
							player.Id,
							key,
							player.Experience,
							0u,
							player.Level,
							0u,
							mail: mail))
						{
							delivered = true;
							granted++;
						}
					}
				}
				catch (Exception ex)
				{
					Console.WriteLine($"[ENDKEEPER] omen reward grant failed item={item}: {ex.Message}");
				}
				if (!delivered)
				{
					undelivered.Add(item);
				}
			}
		}
		if (undelivered.Count > 0)
		{
			if (granted > 0)
			{
				EndkeeperProgressRecord currentPartial = omenStore.Load(decision.AccountId, decision.CharacterId);
				omenStore.Save(
					decision.AccountId,
					decision.CharacterId,
					undelivered.ToArray(),
					Math.Max(currentPartial.FreeEntryClears, decision.Count),
					decision.FirstOmenObtained);
			}
			return new OmenCommitResult(false, granted);
		}
		int savedCount = checked(decision.Count + 1);
		EndkeeperProgressRecord current = omenStore.Load(decision.AccountId, decision.CharacterId);
		bool saved = current.FreeEntryClears >= savedCount
			|| omenStore.Save(decision.AccountId, decision.CharacterId, decision.After, savedCount, decision.FirstOmenObtained);
		if (saved)
		{
			inventory.Store.ApplyDungeonReward(
				player.AccountId,
				player.Id,
				commitKey,
				player.Experience,
				0u,
				player.Level,
				0u);
		}
		return new OmenCommitResult(saved, granted);
	}

	private static string NormalizeRunKey(string runId)
	{
		if (string.IsNullOrWhiteSpace(runId))
		{
			return "empty";
		}
		if (runId.Length <= 80)
		{
			return runId;
		}
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(runId)));
	}

	private static Guid DeterministicMailRequestId(string key)
	{
		byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
		Guid id = new(hash.AsSpan(0, 16));
		return id == Guid.Empty ? new Guid(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0) : id;
	}

	private static CouponDropEntry Pick(CouponDropEntry[] table, Random random)
	{
		long total = table.Sum(t => t.Weight);
		long pick = random.NextInt64(total);
		foreach (CouponDropEntry entry in table)
		{
			pick -= entry.Weight;
			if (pick < 0)
			{
				return entry;
			}
		}
		return table[^1];
	}
}
