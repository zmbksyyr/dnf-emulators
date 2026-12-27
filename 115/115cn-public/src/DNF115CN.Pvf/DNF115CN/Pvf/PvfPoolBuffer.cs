#nullable enable
using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("DNF115CN.Pvf.Tests")]

namespace DNF115CN.Pvf;

/// <summary>
/// 大块只读字节缓冲。小数据留在托管数组里；超过阈值的（例如 115 客户端的 500MB 字符串池）
/// 落到临时文件的只读映射上，进程私有提交不再随池大小膨胀，页面由系统按需换入换出。
/// </summary>
public sealed unsafe class PvfPoolBuffer : IDisposable
{
	public const int MappedThreshold = 16777216;

	private readonly byte[]? _array;

	private byte* _pointer;

	private readonly int _length;

	private MemoryMappedFile? _map;

	private MemoryMappedViewAccessor? _accessor;

	private FileStream? _file;

	public static readonly PvfPoolBuffer Empty = new PvfPoolBuffer(Array.Empty<byte>());

	public int Length => _length;

	public bool IsMapped => _map != null;

	internal byte* Pointer => _pointer;

	public ReadOnlySpan<byte> Span => (_array != null) ? _array.AsSpan() : new ReadOnlySpan<byte>(_pointer, _length);

	private PvfPoolBuffer(byte[]? array)
	{
		_array = array ?? Array.Empty<byte>();
		_length = _array.Length;
	}

	private PvfPoolBuffer(byte* pointer, int length, MemoryMappedFile map, MemoryMappedViewAccessor accessor, FileStream file)
	{
		_pointer = pointer;
		_length = length;
		_map = map;
		_accessor = accessor;
		_file = file;
	}

	public static PvfPoolBuffer FromArray(byte[]? array)
	{
		if (array == null || array.Length == 0)
		{
			return Empty;
		}
		return new PvfPoolBuffer(array);
	}

	/// <summary>
	/// 建一块可写的映射缓冲，调用方通过 <see cref="Pointer"/> 填充；
	/// 低于 <see cref="MappedThreshold"/> 或临时目录不可用时返回 null，由调用方留在托管数组里。
	/// </summary>
	public static PvfPoolBuffer? CreateMapped(int length, string label)
	{
		if (length <= 0)
		{
			return Empty;
		}
		if (length < MappedThreshold)
		{
			return null;
		}
		return CreateMappedCore(length, label, Path.Combine(Path.GetTempPath(), "dnf115cn-pool"));
	}

	internal static PvfPoolBuffer? CreateMappedInDirectory(int length, string label, string directory)
	{
		if (length <= 0)
		{
			return Empty;
		}
		return CreateMappedCore(length, label, directory);
	}

	private static PvfPoolBuffer? CreateMappedCore(int length, string label, string directory)
	{
		FileStream? fileStream = null;
		MemoryMappedFile? memoryMappedFile = null;
		MemoryMappedViewAccessor? memoryMappedViewAccessor = null;
		byte* pointer = null;
		bool committed = false;
		try
		{
			try
			{
				Directory.CreateDirectory(directory);
				string safeLabel = string.IsNullOrWhiteSpace(label) ? "pool" : label;
				fileStream = new FileStream(
					Path.Combine(directory, safeLabel + "-" + Guid.NewGuid().ToString("N") + ".bin"),
					FileMode.CreateNew,
					FileAccess.ReadWrite,
					FileShare.Read,
					65536,
					FileOptions.DeleteOnClose);
				fileStream.SetLength(length);
				memoryMappedFile = MemoryMappedFile.CreateFromFile(
					fileStream,
					null,
					length,
					MemoryMappedFileAccess.ReadWrite,
					HandleInheritability.None,
					leaveOpen: true);
				memoryMappedViewAccessor = memoryMappedFile.CreateViewAccessor(0L, length, MemoryMappedFileAccess.ReadWrite);
				memoryMappedViewAccessor.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
				committed = true;
				return new PvfPoolBuffer(pointer, length, memoryMappedFile, memoryMappedViewAccessor, fileStream);
			}
			catch (IOException)
			{
				// 临时目录不可写或空间不足（只读盘/组策略/受限 tmpfs）时返回 null，由调用方退回托管数组。
				return null;
			}
			catch (UnauthorizedAccessException)
			{
				return null;
			}
		}
		finally
		{
			if (!committed)
			{
				if (pointer != null && memoryMappedViewAccessor != null)
				{
					memoryMappedViewAccessor.SafeMemoryMappedViewHandle.ReleasePointer();
				}
				memoryMappedViewAccessor?.Dispose();
				memoryMappedFile?.Dispose();
				fileStream?.Dispose();
			}
		}
	}

	public void Dispose()
	{
		if (_map != null)
		{
			_accessor?.SafeMemoryMappedViewHandle.ReleasePointer();
			_accessor?.Dispose();
			_accessor = null;
			_map.Dispose();
			_map = null;
			_file?.Dispose();
			_file = null;
			_pointer = null;
		}
	}
}
