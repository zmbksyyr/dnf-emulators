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

	private readonly SqliteTokenCurrencyStore? tokens;

	private readonly byte[] template;

	private readonly int field;

	public byte Category => 1;

	public ushort OpCode => 63;

	public Cn115CashBalanceHandler(SqliteCashShopStore store, Cn115BootstrapOptions options)
		: this(store, options, null)
	{
	}

	public Cn115CashBalanceHandler(SqliteCashShopStore store, Cn115BootstrapOptions options, SqliteTokenCurrencyStore? tokens)
	{
		this.store = store;
		this.tokens = tokens;
		field = options.CashBalanceField;
		int num = field;
		if ((num < 1 || num > 3) ? true : false)
		{
			throw new InvalidDataException("Invalid configured cash balance field");
		}
		if (tokens is not null && field != 1)
			throw new InvalidDataException("Paid cash and token balances require cash balance field 1");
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

	public uint? ReadPaidBalance(long account)
	{
		long? balance = store.Balance(account);
		return balance.HasValue ? WireBalance(balance.Value) : null;
	}

	/// <summary>Send persisted balances after the caller's currency/mail transaction has committed.</summary>
	public Task SendAsync(GameConnectionState connection, long account, CancellationToken ct)
        => SendAsync(connection, account, ct, static () => true);

    public async Task SendAsync(GameConnectionState connection, long account, CancellationToken ct, Func<bool> canSend)
	{
        ArgumentNullException.ThrowIfNull(canSend);
        bool Current() => !ct.IsCancellationRequested && canSend();
        if (!Current()) return;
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
				uint paid = WireBalance(num.GetValueOrDefault());
				CashShopCn115.BalanceFields balanceFields;
				if (tokens is not null)
				{
					long? token = tokens.Balance(account);
					if (!token.HasValue) return;
					balanceFields = new CashShopCn115.BalanceFields(paid, WireBalance(token.Value), 0u);
				}
				else
				{
					balanceFields = field switch
					{
						1 => new CashShopCn115.BalanceFields(paid, 0u, 0u),
						2 => new CashShopCn115.BalanceFields(0u, paid, 0u),
						_ => new CashShopCn115.BalanceFields(0u, 0u, paid)
					};
				}
				byte[] array = CashShopCn115.BuildBalance(balanceFields, template);
                if (!Current()) return;
                byte[] packet = GamePacketCn115.Seal(0, 53, Cn115PacketCipher.Transform(cn115KeyMaterial, 53, array, encrypt: true));
                if (connection.Sink is IGuardedPacketSink guarded)
                    await guarded.SendGuardedAsync(packet, "CN115 persisted account currency balances", Current, ct).ConfigureAwait(false);
                else { if (!Current()) return; await connection.Sink.SendAsync(packet, "CN115 persisted account currency balances", ct).ConfigureAwait(false); }
			}
		}
	}

	private static uint WireBalance(long balance)
	{
		if (balance < 0 || balance > int.MaxValue)
			throw new InvalidDataException("Persisted currency balance exceeds the CN115 int32 range");
		return (uint)balance;
	}
}
