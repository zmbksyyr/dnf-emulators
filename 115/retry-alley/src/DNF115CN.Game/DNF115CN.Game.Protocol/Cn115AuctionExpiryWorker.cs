using System;
using System.Threading;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Process-owned periodic sweep for expired item-auction listings. The first sweep runs at startup so
/// listings that expired while the process was down are returned without waiting for another request.
/// Conditional close and deterministic mail request ids make repeated ticks safe.
/// </summary>
public sealed class Cn115AuctionExpiryWorker : IDisposable
{
	private readonly object gate = new object();
	private readonly Cn115AuctionHouse house;
	private readonly IProtocolLog log;
	private readonly Timer timer;
	private bool disposed;

	public Cn115AuctionExpiryWorker(Cn115AuctionHouse house, IProtocolLog log, TimeSpan? interval = null)
	{
		ArgumentNullException.ThrowIfNull(house);
		ArgumentNullException.ThrowIfNull(log);
		TimeSpan period = interval ?? TimeSpan.FromSeconds(5);
		if (period <= TimeSpan.Zero)
		{
			throw new ArgumentOutOfRangeException(nameof(interval));
		}
		this.house = house;
		this.log = log;
		timer = new Timer(_ => Sweep(), null, TimeSpan.Zero, period);
	}

	private void Sweep()
	{
		if (!Monitor.TryEnter(gate))
		{
			return;
		}
		try
		{
			if (disposed)
			{
				return;
			}
			int handled = house.ExpireDue();
			if (handled > 0)
			{
				log.Write(ProtocolLogLevel.Info, "AUCTION", $"到期挂单返还 {handled} 条", null);
			}
		}
		catch (Exception ex)
		{
			try
			{
				log.Write(ProtocolLogLevel.Warn, "AUCTION", "到期挂单扫描延期：" + ex.GetType().Name, null);
			}
			catch
			{
				// A diagnostic sink must never terminate the timer thread.
			}
		}
		finally
		{
			Monitor.Exit(gate);
		}
	}

	public void Dispose()
	{
		lock (gate)
		{
			if (disposed)
			{
				return;
			}
			disposed = true;
			timer.Dispose();
		}
	}
}
