using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115BoostUpTrainingHandler(ushort opcode, Cn115BoostUpTraining training, IProtocolLog log) : IGameMessageHandler
{
	public Cn115AiCompanionService? AiCompanions { get; set; }

	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		try
		{
			if (opcode == 1811 && AiCompanions != null && await AiCompanions.TryHandleTagInfoRequestAsync(c, frame, ct))
			{
				return;
			}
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
		catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "TRAINING", "Guide retained: " + ex2.Message, c.ConnectionId);
		}
	}
}

public sealed class Cn115AiCompanionTagHandler(Cn115AiCompanionService aiCompanions) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1811;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		await aiCompanions.TryHandleTagInfoRequestAsync(c, frame, ct).ConfigureAwait(false);
	}
}
