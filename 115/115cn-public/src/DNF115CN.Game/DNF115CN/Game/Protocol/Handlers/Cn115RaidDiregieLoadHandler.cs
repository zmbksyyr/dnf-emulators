using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// 狄瑞吉(14) 节点进图加载握手（C585/C1716/C38/C283）。1.1.0 抓包：C585→S102(16B)，C1716→S1716(8B)，C38/C283 只观察无应答。
/// 具体处理在 Cn115RaidPreparation.HandleDiregieLoadAsync；仅对已下发过进图批次的连接生效，其余情况静默忽略。
/// （C37 走 Cn115LoadingHandler、C897 走 Cn115DevilContracts、C166 走 Cn110DiregieCountdownHandlerR1786。）
/// </summary>
public sealed class Cn115RaidDiregieLoadHandler(Cn115RaidPreparation preparation, ushort opcode) : IGameMessageHandler
{
	private readonly Cn110LatencyEchoHandler latencyEcho = new();

	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (opcode == 166)
		{
			return;
		}
		if (!await preparation.HandleDiregieLoadAsync(connection, opcode, frame, ct) && opcode == 1716)
		{
			await latencyEcho.HandleAsync(connection, frame, ct);
		}
	}
}
