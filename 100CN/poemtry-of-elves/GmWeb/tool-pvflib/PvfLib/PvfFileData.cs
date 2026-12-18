using System.Runtime.CompilerServices;

namespace PvfLib;

public class PvfFileData
{
	public string Name { get; set; }

	public string Path { get; set; }

	public PvfFileItem Entry
	{
		get;
		[CompilerGenerated]
		internal set
		{
			field = value;
		}
	}

	public int Index
	{
		get;
		[CompilerGenerated]
		internal set
		{
			field = value;
		}
	}

	public PvfFileData()
	{
		Index = -1;
	}
}
