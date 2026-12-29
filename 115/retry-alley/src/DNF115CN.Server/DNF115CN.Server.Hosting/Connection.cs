using System;
using System.Net;
using System.Net.Sockets;

namespace DNF115CN.Server.Hosting;

public sealed class Connection
{
	public required long Id { get; init; }

	public required ListenerRole Role { get; init; }

	public required int LocalPort { get; init; }

	public required EndPoint? Remote { get; init; }

	public required Socket Socket { get; init; }

	public DateTimeOffset AcceptedAt { get; } = DateTimeOffset.Now;

	public long BytesReceived { get; set; }

	public long BytesSent { get; set; }

	public int Reads { get; set; }

	public bool CloseRequested { get; set; }

	public string Protocol
	{
		get
		{
			if (Role != ListenerRole.Channel)
			{
				return "game";
			}
			return "channel";
		}
	}

	public object? State { get; set; }

	public string RemoteAddress
	{
		get
		{
			object obj;
			if (!(Remote is IPEndPoint iPEndPoint))
			{
				obj = Remote?.ToString();
				if (obj == null)
				{
					return "unknown";
				}
			}
			else
			{
				obj = iPEndPoint.Address.ToString();
			}
			return (string)obj;
		}
	}
}
