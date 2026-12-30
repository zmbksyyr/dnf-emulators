using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115BoostUpTrainingHandler(ushort opcode, Cn115BoostUpTraining training, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		try
		{
			ushort num = opcode;
			if ((num == 1811 || num == 2334) ? true : false)
			{
				await training.HandleSupportApcAsync(c, opcode, frame, ct);
			}
			else if (opcode == 2300)
			{
				await training.HandleCapsuleAsync(c, frame, ct);
			}
			else
			{
				await training.HandleGuideAsync(c, opcode, frame, ct);
			}
		}
		catch (TrainingGuideCapacityException)
		{
			await training.RejectCapacityAsync(c, ct);
			log.Write(ProtocolLogLevel.Warn, "TRAINING", "Guide retained: inventory space insufficient", c.ConnectionId);
		}
		catch (Exception ex2) when (((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "TRAINING", $"{(opcode == 2300 ? "Capsule" : "Guide")} retained (event 662): " + ex2.Message, c.ConnectionId);
			// sa-1：胶囊领取（activity 662 的 op2300）失败时必须回结构化拒绝，否则客户端一直等。
			if (opcode == 2300 && c.Cn115KeyMaterial is { Length: 334 })
			{
				byte[] body = BoostUpCapsuleCn115.BuildReply(false);
				await c.Sink.SendAsync(GamePacketCn115.Seal(1, 2300, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 2300, body, encrypt: true)), "CN115 capsule reply (rejected, event 662)", ct);
			}
		}
	}
}
