using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110ExpertJobs(Cn110ExpertJobCatalog catalog, Cn110ExpertJobStore store)
{
	public Cn110ExpertJobCatalog Catalog => catalog;

	public Cn110ExpertJobState? Read(CharacterRecord character)
	{
		return store.Read(character.AccountId, character.Id);
	}

	public Cn110ExpertJobGrant? Prepare(CharacterRecord character, byte job)
	{
		Cn110ExpertJobState cn110ExpertJobState = Read(character);
		if (!(cn110ExpertJobState == null) && (job != 1 || cn110ExpertJobState.Job != job))
		{
			return null;
		}
		return catalog.Initial(job);
	}

	public byte[] ProjectTail(CharacterRecord character, byte[] tail)
	{
		Cn110ExpertJobState cn110ExpertJobState = Read(character);
		if (cn110ExpertJobState == null)
		{
			return tail;
		}
		int num = CreatureWorldCn115.VariableOffset(tail);
		if (tail[8] != 0)
		{
			throw new InvalidDataException("Unsupported expert job entity prefix");
		}
		byte[] array = (byte[])tail.Clone();
		int num2 = checked(63 + num);
		array[num2] = cn110ExpertJobState.Job;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 1), cn110ExpertJobState.Experience);
		return array;
	}

	public static byte[] Completion(ushort quest, byte type, uint experience, byte job)
	{
		bool flag = ((quest == 0 || quest == ushort.MaxValue) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = (((uint)(type - 3) <= 1u || type == 103) ? true : false);
			flag2 = !flag3;
		}
		bool flag4 = flag2;
		if (!flag4)
		{
			bool flag3 = ((job < 1 || job > 4) ? true : false);
			flag4 = flag3;
		}
		if (flag4)
		{
			throw new ArgumentException("Invalid expert job quest completion");
		}
		byte[] array = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), quest);
		array[3] = type;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), experience);
		array[8] = 20;
		array[9] = job;
		return array;
	}

	public byte[] StatePayload(CharacterRecord character, Cn110ExpertJobState state)
	{
		var (array, array2) = catalog.Project(state, character.Level);
		if (array.Length > 255 || array2.Length > 255)
		{
			throw new InvalidDataException("Expert job projection exceeds wire limits");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(state.Job);
		byte job = state.Job;
		if (((uint)(job - 1) <= 1u || job == 4) ? true : false)
		{
			binaryWriter.Write(checked((byte)array.Length));
			uint[] array3 = array;
			foreach (uint value in array3)
			{
				binaryWriter.Write(value);
			}
		}
		if (state.Job == 1)
		{
			binaryWriter.Write(checked((byte)array2.Length));
			binaryWriter.Write(array2);
		}
		job = state.Job;
		if ((job == 1 || job == 3) ? true : false)
		{
			binaryWriter.Write(state.MachineLevel);
			binaryWriter.Write(state.Endurance);
		}
		return memoryStream.ToArray();
	}

	public Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		Cn110ExpertJobState cn110ExpertJobState = Read(character);
		if (!(cn110ExpertJobState == null))
		{
			byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				byte[] array = SkillLearningCn115.Pad(StatePayload(character, cn110ExpertJobState), 8);
				return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 205, Cn115PacketCipher.Transform(cn115KeyMaterial, 205, array, encrypt: true)), "CN115 expert job state", ct);
			}
		}
		return Task.CompletedTask;
	}
}
