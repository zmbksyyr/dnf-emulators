using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// 狄瑞吉(14) 崇高牺牲（C2368 / DELEZIE_RAID_USE_NOBLE_SACRIFICE，官方 56.2.17 客户端发 13 字节空载荷帧）。
/// </summary>
public sealed class Cn115RaidDiregieWithdrawHandler(Cn115RaidPreparation preparation) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 2368;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
		preparation.HandleDiregieWithdrawAsync(connection, 2368, frame, ct);
}
