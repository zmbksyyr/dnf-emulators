using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Server.Hosting;

public sealed class BatchPacketSink(IPacketSink target, Action<ReadOnlyMemory<byte>, string> queued) : IPacketSink
{
	private const int MaximumBatchBytes = 1048576;

	private readonly List<byte[]> _frames = new List<byte[]>();

	private int _size;

	public async Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		if (_size > 0 && frame.Length > 1048576 - _size)
		{
			await FlushAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		byte[] array = frame.ToArray();
		queued(array, description);
		_frames.Add(array);
		checked
		{
			_size += array.Length;
			if (_size >= 1048576)
			{
				await FlushAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	public async Task FlushAsync(CancellationToken ct)
	{
		if (_frames.Count == 0)
		{
			return;
		}
		byte[] array = new byte[_size];
		int num = 0;
		foreach (byte[] frame in _frames)
		{
			frame.CopyTo(array, num);
			num += frame.Length;
		}
		int count = _frames.Count;
		_frames.Clear();
		_size = 0;
		await target.SendAsync(array, $"reply batch frames={count}", ct).ConfigureAwait(continueOnCapturedContext: false);
	}
}
