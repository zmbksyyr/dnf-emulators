using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class ActiveEventsCn115
{
	public static byte[] Build(IReadOnlyList<ushort> events, uint color = 0u)
	{
		if (events.Count > 65535 || events.Any((ushort e) => (e > 10999 || e == 0) ? true : false) || events.Distinct().Count() != events.Count)
		{
			throw new ArgumentException("Invalid active event catalog");
		}
		return BuildDetailed(events.Select((ushort id) => new ActiveEventCn115(id, color, Array.Empty<byte>(), Array.Empty<byte>())).ToArray());
	}

	public static byte[] BuildDetailed(IReadOnlyList<ActiveEventCn115> events)
	{
		if (events.Count > 65535 || events.Any(delegate(ActiveEventCn115 e)
		{
			ushort id = e.Id;
			return (id > 10999 || id == 0) ? true : false;
		}))
		{
			throw new ArgumentException("Invalid active event catalog");
		}
		using MemoryStream memoryStream = new MemoryStream();
		BinaryWriter writer = new BinaryWriter(memoryStream);
		try
		{
			writer.Write((ushort)events.Count);
			foreach (ActiveEventCn115 @event in events)
			{
				writer.Write(@event.Id);
				writer.Write(@event.Color);
				WriteBytes(@event.StartMessage);
				WriteBytes(@event.EndMessage);
				writer.Write(((object)@event.Details != null) ? ((byte)1) : ((byte)0));
				ActiveEventDetailsCn115 details = @event.Details;
				if ((object)details != null)
				{
					writer.Write(details.Kind);
					writer.Write(details.Flag);
					WriteBytes(details.Title);
					WriteBytes(details.Description);
					WriteBytes(details.Url);
					writer.Write(details.StartsAt);
					writer.Write(details.EndsAt);
					WriteBytes(details.Window);
					WriteBytes(details.Parameters);
					writer.Write(details.Calendar);
				}
			}
			writer.Write((byte)0);
			while (memoryStream.Length % 4 != 0L)
			{
				writer.Write((byte)0);
			}
			return memoryStream.ToArray();
		}
		finally
		{
			if (writer != null)
			{
				((IDisposable)writer).Dispose();
			}
		}
		void WriteBytes(byte[] value)
		{
			writer.Write(checked((uint)value.Length));
			writer.Write(value);
		}
	}
}
