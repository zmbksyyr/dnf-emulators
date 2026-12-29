using System;
using System.Buffers.Binary;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// S2C op=205 <c>ENUM_NOTIPACKET_EXPERT_JOB_INFO</c>.
/// Client handler: sub_14502BF70, cat0/205 (not sub_14502BBC0, which is op558).
/// Every branch starts with u8 job, u8 state.
/// States 1/2/4 read u8 count followed by count*u32.
/// State 1 additionally reads u8 n, n*u8, u32 machine level, u32 endurance.
/// State 3 reads just u32 machine level, u32 endurance after the state byte.
/// </summary>
public static class Cn115ExpertJobInfoWire
{
	public const ushort OpCode = 205;

    /// <summary>N205 projects machine state. Base profession progress remains in the character profile.</summary>
    public static byte[]? BuildForCharacter(long character, CharacterExpertJobRecord profile, Cn115ExpertStores? stores)
    {
        var job = (ExpertJobCn115)profile.Job;
        if (!Cn115ExpertStores.HasMachine(job)) return BuildPlain(profile.Job, profile.Level, profile.Experience);
        ExpertMachineCn115? machine = stores?.Machine(character, job);
        var row = machine == null ? null : stores?.Rules?.Find(job)?.RepairAt(machine.Level);
        if (machine == null || row == null || machine.Durability < 0 || machine.Durability > row.Maximum) return null;
        return BuildPlain(profile.Job, machine.Level, machine.Durability);
    }


	/// <summary>
	/// state=3 body: the handler reads level/exp straight after the state byte and
	/// does not consume a count/list, so this variant is exactly 10 bytes.
	/// </summary>
	public static byte[] BuildDirect(byte job, uint level, long experience)
	{
		byte[] array = new byte[10];
		array[0] = job;
		array[1] = 3;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2, 4), level);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6, 4), checked((uint)Math.Max(0L, experience)));
		return array;
	}

	/// <summary>
	/// state=1 body. After the (empty) u32 vector the handler reads
	/// <c>u8 n</c> followed by <c>n</c> job ids into the vector at user+0x28 —
/// a job-id vector — then level/exp. The vector's UI gating meaning has not
/// been established; keep the existing own-job default without calling it an unlock.
	/// </summary>
	public static byte[] BuildPlain(byte job, byte level, long experience, byte state = 1, byte[]? enabledJobs = null)
	{
		if (state == 3) return BuildDirect(job, level, experience);
		if (state is 2 or 4) return new byte[] { job, state, 0 };
		if (state != 1) throw new ArgumentOutOfRangeException(nameof(state));
		byte[] jobs = enabledJobs ?? new[] { job };
		if (jobs.Length > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(enabledJobs));
		byte[] array = new byte[4 + jobs.Length + 8];
		array[0] = job;
		array[1] = state;
		array[2] = 0;            // count (u32 vector entries)
		array[3] = (byte)jobs.Length;
		Array.Copy(jobs, 0, array, 4, jobs.Length);
		int tail = 4 + jobs.Length;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(tail, 4), level);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(tail + 4, 4), checked((uint)Math.Max(0L, experience)));
		return array;
	}
}
