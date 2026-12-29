using System;
using System.Net;
using System.Net.Sockets;

namespace DNF115CN.Server.Hosting;

public sealed class Connection
{
	public required long Id { get; set; }

	public required ListenerRole Role { get; set; }

	public required int LocalPort { get; set; }

	public required EndPoint? Remote { get; set; }

	public required Socket Socket { get; set; }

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
			string text;
			if (!(Remote is IPEndPoint iPEndPoint))
			{
				text = Remote?.ToString();
				if (text == null)
				{
					return "unknown";
				}
			}
			else
			{
				text = iPEndPoint.Address.ToString();
			}
			return text;
		}
	}
}
