using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115CashBalanceHandler : IGameMessageHandler
{
	private readonly SqliteCashShopStore store;

	private readonly byte[] template;

	private readonly int field;

	public byte Category => 1;

	public ushort OpCode => 63;

	public Cn115CashBalanceHandler(SqliteCashShopStore store, Cn115BootstrapOptions options)
	{
		this.store = store;
		field = options.CashBalanceField;
		int num = field;
		if ((num < 1 || num > 3) ? true : false)
		{
			throw new InvalidDataException("Invalid configured cash balance field");
		}
		template = Convert.FromHexString(options.CashBalanceTemplateHex);
		CashShopCn115.ReadBalance(template);
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length == 13 && connection.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = connection.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				await SendAsync(connection, valueOrDefault, ct);
			}
		}
	}

	public async Task SendAsync(GameConnectionState connection, long account, CancellationToken ct)
	{
		if (connection.Session.AccountId != account)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
		{
			long? num = store.Balance(account);
			if (num.HasValue)
			{
				long valueOrDefault = num.GetValueOrDefault();
				CashShopCn115.BalanceFields balanceFields = new CashShopCn115.BalanceFields(0u, 0u, 0u);
				byte[] array = CashShopCn115.BuildBalance(checked(field switch
				{
					1 => balanceFields with
					{
						First = (uint)valueOrDefault
					}, 
					2 => balanceFields with
					{
						Second = (uint)valueOrDefault
					}, 
					_ => balanceFields with
					{
						Third = (uint)valueOrDefault
					}, 
				}), template);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 53, Cn115PacketCipher.Transform(cn115KeyMaterial, 53, array, encrypt: true)), "CN115 persisted account cash balance", ct);
			}
		}
	}
}
