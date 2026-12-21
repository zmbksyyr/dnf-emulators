using System;
using System.IO;

namespace FreshRoot;

public sealed class FileLog
{
	private readonly string _path;

	private readonly object _gate = new object();

	public string Path => _path;

	public FileLog(string root)
	{
		string text = System.IO.Path.Combine(root, "log");
		Directory.CreateDirectory(text);
		_path = System.IO.Path.Combine(text, "server.log");
	}

	public void Write(string message)
	{
		string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
		lock (_gate)
		{
			try
			{
				File.AppendAllText(_path, text + "\n");
			}
			catch
			{
			}
		}
		Console.WriteLine(text);
	}

	public void LogOp(string direction, string where, ushort opcode, int bodyLen, string detail = "")
	{
		Write($"op {direction} {where} opcode={opcode} body={bodyLen} {detail}".TrimEnd());
	}
}
