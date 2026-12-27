using System;
using System.IO;
using System.Text.Json;

namespace DNF115CN.Persistence;

public sealed class RevisionConflictException(string message) : InvalidOperationException(message);

public sealed class AtomicJsonSettings<T>(string path, Func<T> create, Func<T, Guid> revision, Func<T, Guid, T> next, Action<T> validate) where T : class
{
	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
	{
		WriteIndented = true
	};

	private readonly object gate = new object();

	public T Read()
	{
		lock (gate)
		{
			T val = (File.Exists(path) ? (JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("配置文件为空。")) : create());
			validate(val);
			return val;
		}
	}

	public T Save(T request)
	{
		validate(request);
		lock (gate)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
			using (new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
			{
				T arg = Read();
				if (revision(request) != revision(arg))
				{
					throw new RevisionConflictException("配置已被修改，请重新读取后保存。");
				}
				T val = next(request, Guid.NewGuid());
				validate(val);
				string sourceFileName = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
				try
				{
					using (FileStream fileStream = new FileStream(sourceFileName, FileMode.CreateNew, FileAccess.Write, FileShare.None))
					{
						JsonSerializer.Serialize(fileStream, val, Json);
						fileStream.Flush(flushToDisk: true);
					}
					if (File.Exists(path))
					{
						File.Replace(sourceFileName, path, path + ".bak");
					}
					else
					{
						File.Move(sourceFileName, path);
					}
				}
				finally
				{
					if (File.Exists(sourceFileName))
					{
						File.Delete(sourceFileName);
					}
				}
				return Read();
			}
		}
	}
}
