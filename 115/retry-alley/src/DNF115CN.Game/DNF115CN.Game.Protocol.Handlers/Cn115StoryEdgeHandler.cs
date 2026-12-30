using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115StoryEdgeHandler(ICharacterStore characters, Cn115BootstrapOptions options) : IGameMessageHandler
{
	private readonly byte[] _trailer = ParseTrailer(options);

	public byte Category => 1;

	public ushort OpCode => 191;

	private static byte[] ParseTrailer(Cn115BootstrapOptions options)
	{
		byte[] array = Convert.FromHexString(options.StoryEchoTrailerHex);
		if (options.TutorialRoomsEnabled && array.Length != 5)
		{
			throw new ArgumentException("Invalid story echo trailer");
		}
		return array;
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		long valueOrDefault = default(long);
		long valueOrDefault2 = default(long);
		int num2;
		if (options.TutorialRoomsEnabled && connection.LoadingReplySent && frame.Length == 29 && connection.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = connection.Session.AccountId;
			if (accountId.HasValue)
			{
				valueOrDefault = accountId.GetValueOrDefault();
				accountId = connection.Session.SelectedCharacterId;
				int num;
				if (accountId.HasValue)
				{
					valueOrDefault2 = accountId.GetValueOrDefault();
					num = 1;
				}
				else
				{
					num = 0;
				}
				num2 = ((num == 0) ? 1 : 0);
				goto IL_00a0;
			}
		}
		num2 = 1;
		goto IL_00a0;
		IL_00a0:
		bool flag = (byte)num2 != 0;
		if (!flag)
		{
			bool flag2 = ((valueOrDefault2 < 0 || valueOrDefault2 > 65535) ? true : false);
			flag = flag2;
		}
		if (flag || connection.DungeonSelectionCharacterId != valueOrDefault2)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord != null && characterRecord.Level == 1)
		{
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			if (array[0] <= 1 && array[1] <= 3 && ((ReadOnlySpan<byte>)array.AsSpan(2)).IndexOfAnyExcept((byte)0) < 0)
			{
				byte[] array2 = new byte[16];
				BinaryPrimitives.WriteUInt16LittleEndian(array2, (ushort)valueOrDefault2);
				array2[2] = array[0];
				array2[3] = array[1];
				_trailer.CopyTo(array2, 4);
				byte[] array3 = new byte[16];
				Cn115PacketCipher.Transform(cn115KeyMaterial, 170, array2, encrypt: true).CopyTo(array3, 0);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 170, array3), "CN115 tutorial story edge echo", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}
}
