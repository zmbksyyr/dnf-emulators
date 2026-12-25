using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115TownQuestRefresh
{
	public static Task RestoreUserStateAsync(GameConnectionState connection, long character, CancellationToken ct)
	{
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 3, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 3, UserStateCn115.Town(checked((ushort)character)), encrypt: true)), "CN115 restore town user state after dungeon", ct);
	}

	public static async Task SendAsync(GameConnectionState connection, long character, byte direction, Cn115BootstrapOptions options, CancellationToken ct)
	{
		uint? questTownId = connection.QuestTownId;
		if (questTownId.HasValue)
		{
			uint valueOrDefault = questTownId.GetValueOrDefault();
			byte[] array = Convert.FromHexString(options.TutorialAreaHex);
			byte[] array2 = Convert.FromHexString(options.TutorialAreaUsersHex);
			if (array.Length < 15 || array2.Length < 17)
			{
				throw new InvalidDataException("Invalid town refresh templates");
			}
			(ushort, byte[])[] array3;
			checked
			{
				BinaryPrimitives.WriteUInt16LittleEndian(array, (ushort)character);
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), valueOrDefault);
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), connection.QuestTownArea);
				BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(10), connection.QuestTownX);
				BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(12), connection.QuestTownY);
				array[14] = direction;
				BinaryPrimitives.WriteUInt32LittleEndian(array2, valueOrDefault);
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(4), connection.QuestTownArea);
				BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(10), (ushort)character);
				BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(12), connection.QuestTownX);
				BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(14), connection.QuestTownY);
				array2[16] = direction;
				array3 = new (ushort, byte[])[2]
				{
					(23, array),
					(24, array2)
				};
			}
			for (int i = 0; i < array3.Length; i++)
			{
				(ushort, byte[]) tuple = array3[i];
				ushort item = tuple.Item1;
				byte[] item2 = tuple.Item2;
				int num = ((item == 23) ? 16 : 8);
				byte[] array4 = new byte[(item2.Length + num - 1) / num * num];
				item2.CopyTo(array4, 0);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, item, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, item, array4, encrypt: true)), "CN115 quest town gate refresh", ct);
			}
		}
	}
}
