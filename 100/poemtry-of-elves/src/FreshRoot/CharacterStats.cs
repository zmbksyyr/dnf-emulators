using System;

namespace FreshRoot;

// DIAG fix-stat-recalc: base-stat computation for the op2 (Mode1) stat
// block, following S100 CharacterStatCatalog / CharacterGrowthTable /
// CharacterStatService.Ensure / CharacterPackets.Stats.
//
// The old op2 stat block was a copied template (a Lv.2 swordman's values:
// HP 12050, MP 12150, ...), so a Lv.100 character's equip/unequip showed
// no stat change at all. Mode1Dynamic now overwrites the template's
// 92-byte stat block (bytes [40,132) of the op2 body) with the values
// computed here.
//
// BASE-ONLY DECISION (do not "fix" by adding equipment here): S100 never
// adds equipment stats server-side — CharacterPackets.Stats reads the
// character's stored base stats, and there is no EquipmentStat service in
// the decompile; the client computes equipment stats locally from the
// item list + PVF. Adding equipment here would also overflow the wire:
// the five Lv.100 leather pieces alone sum to 8320 physical defense,
// and 8320*10 + base 5025 = 88225 exceeds the U16 max 65535, so the
// field cannot hold total defense in tenths. Equipment (and seal)
// contributions are client-side; the server's job is correct base stats
// plus legal seal ids (SealCatalog), which un-corrupts the client's own
// local computation.
//
// Formula (S100 CharacterGrowthTable.Compute + CharacterStatService.Ensure):
//   tenths = (initial + perLevel * (level - 1)) * 10
//   hp_tenths += 9800 (base_bonus_hp_tenths), mp_tenths += 10500
//   (base_bonus_mp_tenths), then Wire16-clamp the U16 fields.
// Verified: Lv.100 Ghostblade (growtype 6) -> HP 61100, MP 31700,
// STR/VIT 5025, INT/SPI 4005, dark 200, light -200, invLimit 777000,
// MP regen 2975, move 8500, atkSpd 8500, castSpd 7000, hitRec 7980,
// jump 4300, weight 500000. Lv.2 swordman (growtype 1) reproduces the
// old template exactly (HP 12050, MP 12150, STR 123, invLimit 483000,
// MP regen 525), which confirms the formula and the template's origin.
//
// Sources (PVF Script.pvf, Character/Swordman/Swordman.chr):
//   [initial value]: HP 180, MP 140, physAtk 7.5, physDef 7.5, magAtk 4.5,
//     magDef 4.5, dark 20, light -20, invLimit 48000, MP regen 50,
//     move 850, atkSpd 850, castSpd 700, hitRec 600, jump 430, weight 50000.
//     (No HP regen, fire/water resistance, or independent attack -> 0.)
//   [growtype N] per-level (N = (grow_type & 0xF) + 1):
//     1 剑魂: HP 45, MP 25, phys 4.8, mag 4.2, inv 300, mpRegen 2.5, hitRec 1.5
//     2 鬼泣: HP 50, MP 20, phys 5, mag 4, inv 300, mpRegen 2.5, hitRec 2
//     3 狂战: HP 40, MP 30, phys 3.5, mag 5.5, inv 300, mpRegen 5, hitRec 1
//     4 阿修罗: HP 55, MP 15, phys 5.5, mag 3.5, inv 300, mpRegen 2.5, hitRec 2
//     5 剑影(5): HP 45, MP 25, phys 3, physDef 4.5, mag 6, magDef 4.5,
//       inv 300, mpRegen 4, hitRec 2
//     6 剑影: HP 50, MP 20, phys 5, mag 4, inv 300, mpRegen 2.5, hitRec 2
//   NOTE: growtype 5's physAtk (3.0) differs from its physDef (4.5), and
//   its magAtk (6.0) differs from its magDef (4.5); the other growtypes
//   share one phys and one mag value. The table below keeps Atk and Def
//   separate for that reason.
//
// TODO (not fabricated): only job 0 (Swordman) has a real growth table
// here. Other jobs fall back to the Swordman table so they at least get
// level-scaled values instead of the Lv.2 template; their own .chr
// tables (Fighter/Gunner/Mage/Priest/Thief/Knight/DemonicLancer/
// Agent/...) still need to be extracted from Script.pvf and embedded.
public static class CharacterStats
{
	// Swordman initial values (PVF [initial value]).
	private const double InitHp = 180, InitMp = 140;
	private const double InitPhysAtk = 7.5, InitPhysDef = 7.5;
	private const double InitMagAtk = 4.5, InitMagDef = 4.5;
	private const double InitDark = 20, InitLight = -20;
	private const double InitInvLimit = 48000, InitMpRegen = 50;
	private const double InitMove = 850, InitAtkSpd = 850, InitCastSpd = 700;
	private const double InitHitRec = 600, InitJump = 430, InitWeight = 50000;

	// S100 CharacterStatService.Ensure base bonuses (tenths).
	private const int BaseBonusHpTenths = 9800;
	private const int BaseBonusMpTenths = 10500;

	// Swordman per-level growth by growtype number (1..6).
	// (Hp, Mp, PhysAtk, PhysDef, MagAtk, MagDef, InvLimit, MpRegen, HitRec)
	private static readonly (double Hp, double Mp, double PhysAtk, double PhysDef, double MagAtk, double MagDef, double InvLimit, double MpRegen, double HitRec)[] SwordmanGrowth =
	{
		(45, 25, 4.8, 4.8, 4.2, 4.2, 300, 2.5, 1.5), // 1 剑魂
		(50, 20, 5.0, 5.0, 4.0, 4.0, 300, 2.5, 2.0), // 2 鬼泣
		(40, 30, 3.5, 3.5, 5.5, 5.5, 300, 5.0, 1.0), // 3 狂战
		(55, 15, 5.5, 5.5, 3.5, 3.5, 300, 2.5, 2.0), // 4 阿修罗
		(45, 25, 3.0, 4.5, 6.0, 4.5, 300, 4.0, 2.0), // 5
		(50, 20, 5.0, 5.0, 4.0, 4.0, 300, 2.5, 2.0), // 6 剑影
	};

	public struct BaseStats
	{
		public uint HpMax, MpMax;
		public ushort Strength, Vitality, Intelligence, Spirit;
		public short Fire, Water, Dark, Light;
		public uint InventoryLimit;
		public ushort HpRegen, MpRegen;
		public uint MoveSpeed;
		public ushort AttackSpeed, CastSpeed, HitRecovery, JumpPower;
		public uint Weight;
	}

	private static int ToTenths(double v) => (int)Math.Round(v * 10.0);

	// S100 Wire16: str/vit/int/spi clamp to [0, 65535]; the resistances
	// clamp to the signed range and are stored as two's-complement U16.
	private static ushort Wire16Unsigned(double tenths)
	{
		int v = ToTenths(tenths);
		if (v < 0) v = 0;
		if (v > 65535) v = 65535;
		return (ushort)v;
	}

	private static ushort Wire16Signed(double tenths)
	{
		int v = ToTenths(tenths);
		if (v < -32768) v = -32768;
		if (v > 32767) v = 32767;
		return (ushort)(short)v;
	}

	private static ushort Wire16Plain(int v)
	{
		if (v < 0) v = 0;
		if (v > 65535) v = 65535;
		return (ushort)v;
	}

	public static BaseStats ComputeBase(int job, int level, int growType)
	{
		int lv = Math.Max(1, level);
		int n = lv - 1;
		// growtype number 1..6; unknown/out-of-range falls back to 1.
		int gtNum = (growType & 0xF) + 1;
		if (gtNum < 1 || gtNum > 6) gtNum = 1;
		var g = SwordmanGrowth[gtNum - 1];
		// TODO: job != 0 still uses the Swordman table (see header). Only
		// the fallback is in effect; no other job's table is fabricated.
		_ = job;

		var s = new BaseStats
		{
			HpMax = (uint)Math.Max(0, ToTenths(InitHp + g.Hp * n) + BaseBonusHpTenths),
			MpMax = (uint)Math.Max(0, ToTenths(InitMp + g.Mp * n) + BaseBonusMpTenths),
			Strength = Wire16Unsigned(InitPhysAtk + g.PhysAtk * n),
			Vitality = Wire16Unsigned(InitPhysDef + g.PhysDef * n),
			Intelligence = Wire16Unsigned(InitMagAtk + g.MagAtk * n),
			Spirit = Wire16Unsigned(InitMagDef + g.MagDef * n),
			Fire = 0,
			Water = 0,
			Dark = (short)ToTenths(InitDark),
			Light = (short)ToTenths(InitLight),
			InventoryLimit = (uint)Math.Max(0, ToTenths(InitInvLimit + g.InvLimit * n)),
			HpRegen = 0,
			MpRegen = Wire16Plain(ToTenths(InitMpRegen + g.MpRegen * n)),
			MoveSpeed = (uint)Math.Max(0, ToTenths(InitMove)),
			AttackSpeed = Wire16Plain(ToTenths(InitAtkSpd)),
			CastSpeed = Wire16Plain(ToTenths(InitCastSpd)),
			HitRecovery = Wire16Plain(ToTenths(InitHitRec + g.HitRec * n)),
			JumpPower = Wire16Plain(ToTenths(InitJump)),
			Weight = (uint)Math.Max(0, ToTenths(InitWeight)),
		};
		return s;
	}

	// 92-byte stat block in S100 CharacterPackets.Stats layout, to be
	// written at op2 body offset 40 (bytes [40,132)).
	public static byte[] BuildStatsBlock(int job, int level, int growType)
	{
		BaseStats s = ComputeBase(job, level, growType);
		byte[] b = new byte[92];
		BitConverter.GetBytes(s.HpMax).CopyTo(b, 0);
		BitConverter.GetBytes(s.MpMax).CopyTo(b, 4);
		BitConverter.GetBytes(s.Strength).CopyTo(b, 8);
		BitConverter.GetBytes(s.Vitality).CopyTo(b, 10);
		BitConverter.GetBytes(s.Intelligence).CopyTo(b, 12);
		BitConverter.GetBytes(s.Spirit).CopyTo(b, 14);
		BitConverter.GetBytes((ushort)s.Fire).CopyTo(b, 16);
		BitConverter.GetBytes((ushort)s.Water).CopyTo(b, 18);
		BitConverter.GetBytes((ushort)s.Dark).CopyTo(b, 20);
		BitConverter.GetBytes((ushort)s.Light).CopyTo(b, 22);
		// 18 status resistances (offsets 24..60) stay 0.
		BitConverter.GetBytes(s.InventoryLimit).CopyTo(b, 60);
		BitConverter.GetBytes(s.HpRegen).CopyTo(b, 64);
		BitConverter.GetBytes(s.MpRegen).CopyTo(b, 66);
		BitConverter.GetBytes(s.MoveSpeed).CopyTo(b, 68);
		BitConverter.GetBytes(s.AttackSpeed).CopyTo(b, 72);
		BitConverter.GetBytes(s.CastSpeed).CopyTo(b, 74);
		BitConverter.GetBytes(s.HitRecovery).CopyTo(b, 76);
		BitConverter.GetBytes(s.JumpPower).CopyTo(b, 78);
		BitConverter.GetBytes(s.Weight).CopyTo(b, 80);
		b[84] = 100;
		// offsets 85..92 stay 0.
		return b;
	}
}
