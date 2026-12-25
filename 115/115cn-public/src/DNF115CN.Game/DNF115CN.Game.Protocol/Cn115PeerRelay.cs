using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

// Party members talk to each other over UDP. Peers behind NAT cannot reach one another, so N11 hands each
// client a port here instead of the other client's address, and datagrams are forwarded between the two
// legs. A leg learns its client's address from the first datagram that client sends.
public sealed class Cn115PeerRelay(IPAddress bind, int firstPort, int portCount, IProtocolLog log) : IDisposable
{
	private sealed class Leg(Socket socket, int port)
	{
		public Socket Socket { get; } = socket;

		public int Port { get; } = port;

		public Leg? Other { get; set; }

		public EndPoint? Client { get; set; }
	}

	private sealed class Link
	{
		public required (long First, long Second) Pair { get; init; }

		public required Leg First { get; init; }

		public required Leg Second { get; init; }

		// N11's key descrambles what the peer sends. Real clients send in the clear, so it stays zero.
		public required byte[] Key { get; init; }
	}

	private readonly Lock gate = new Lock();

	private readonly Dictionary<ushort, List<Link>> parties = new Dictionary<ushort, List<Link>>();

	private readonly HashSet<int> used = new HashSet<int>();

	// The port a client must send to in order to reach peer, and the key shared by the pair. Null when out of ports.
	public (int Port, byte[] Key)? Endpoint(ushort party, long self, long peer)
	{
		using (gate.EnterScope())
		{
			if (!parties.TryGetValue(party, out List<Link> value))
			{
				value = new List<Link>();
				parties.Add(party, value);
			}
			(long, long) pair = (Math.Min(self, peer), Math.Max(self, peer));
			Link link = value.SingleOrDefault((Link l) => l.Pair == pair) ?? Open(pair, value);
			if (link == null)
			{
				return null;
			}
			return ((self == pair.Item1) ? link.First.Port : link.Second.Port, link.Key);
		}
	}

	// Drops every link in the party that a member of keep no longer belongs to.
	public void Retain(ushort party, IReadOnlySet<long> keep)
	{
		using (gate.EnterScope())
		{
			if (!parties.TryGetValue(party, out List<Link> value))
			{
				return;
			}
			foreach (Link item in value.Where((Link l) => !keep.Contains(l.Pair.First) || !keep.Contains(l.Pair.Second)).ToArray())
			{
				value.Remove(item);
				Close(item);
			}
			if (value.Count == 0)
			{
				parties.Remove(party);
			}
		}
	}

	private Link? Open((long First, long Second) pair, List<Link> links)
	{
		Leg first = Bind();
		Leg second = (first == null) ? null : Bind();
		if (first == null || second == null)
		{
			log.Write(ProtocolLogLevel.Warn, "PEER-RELAY", "No free relay port");
			if (first != null)
			{
				Release(first);
			}
			return null;
		}
		first.Other = second;
		second.Other = first;
		Link link = new Link
		{
			Pair = pair,
			First = first,
			Second = second,
			Key = new byte[8]
		};
		links.Add(link);
		Pump(first);
		Pump(second);
		return link;
	}

	private Leg? Bind()
	{
		for (int i = 0; i < portCount; i++)
		{
			int num = firstPort + i;
			if (!used.Contains(num))
			{
				Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
				try
				{
					socket.Bind(new IPEndPoint(bind, num));
				}
				catch (SocketException ex)
				{
					socket.Dispose();
					log.Write(ProtocolLogLevel.Warn, "PEER-RELAY", $"Port {num} unavailable: {ex.SocketErrorCode}");
					continue;
				}
				used.Add(num);
				return new Leg(socket, num);
			}
		}
		return null;
	}

	private void Pump(Leg leg)
	{
		_ = Task.Run(async () =>
		{
			byte[] buffer = new byte[2048];
			EndPoint any = new IPEndPoint(IPAddress.Any, 0);
			try
			{
				while (true)
				{
					SocketReceiveFromResult result = await leg.Socket.ReceiveFromAsync(buffer, SocketFlags.None, any).ConfigureAwait(continueOnCapturedContext: false);
					if (!result.RemoteEndPoint.Equals(leg.Client))
					{
						leg.Client = result.RemoteEndPoint;
						log.Write(ProtocolLogLevel.Info, "PEER-RELAY", $"Port {leg.Port} client {result.RemoteEndPoint}");
					}
					Leg other = leg.Other;
					EndPoint client = other?.Client;
					if (client != null)
					{
						await other.Socket.SendToAsync(buffer.AsMemory(0, result.ReceivedBytes), SocketFlags.None, client).ConfigureAwait(continueOnCapturedContext: false);
					}
				}
			}
			catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
			{
				Pump(leg);
			}
			catch (Exception ex2) when ((ex2 is SocketException || ex2 is ObjectDisposedException) ? true : false)
			{
			}
		});
	}

	private void Close(Link link)
	{
		Release(link.First);
		Release(link.Second);
	}

	private void Release(Leg leg)
	{
		used.Remove(leg.Port);
		leg.Socket.Dispose();
	}

	public void Dispose()
	{
		using (gate.EnterScope())
		{
			foreach (Link item in parties.Values.SelectMany((List<Link> l) => l))
			{
				Close(item);
			}
			parties.Clear();
		}
	}
}
