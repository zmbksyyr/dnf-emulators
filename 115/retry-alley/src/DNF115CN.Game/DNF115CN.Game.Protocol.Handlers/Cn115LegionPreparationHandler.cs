using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115LegionPreparationHandler(ushort opcode, Cn115LegionPreparation preparation, Cn115TotalWarPreparation? totalWar = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (opcode == 1646)
		{
			bool flag = totalWar != null;
			if (flag)
			{
				flag = await totalWar.HandleMovieAsync(connection, frame, ct);
			}
			if (!flag)
			{
				await preparation.HandleMovieAsync(connection, frame, ct);
			}
		}
		else
		{
			await preparation.HandleAsync(connection, opcode, frame, ct);
		}
	}
}
