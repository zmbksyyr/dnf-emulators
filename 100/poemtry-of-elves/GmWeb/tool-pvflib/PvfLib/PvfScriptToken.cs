namespace PvfLib;

public sealed class PvfScriptToken
{
	public int ByteOffset { get; }

	public byte Type { get; }

	public int Value { get; }

	public string StringValue { get; }

	internal PvfScriptToken(int byteOffset, byte type, int value, string stringValue)
	{
		ByteOffset = byteOffset;
		Type = type;
		Value = value;
		StringValue = stringValue;
	}
}
