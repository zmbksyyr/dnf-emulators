using System;

namespace DNF115CN.Pvf;

public sealed record PvfToken(byte Kind, int Bits, string? Text = null)
{
	public bool IsInteger => Kind == 0;

	public float Single => BitConverter.Int32BitsToSingle(Bits);

	public string? Label
	{
		get
		{
			byte kind = Kind;
			if ((kind == 3 || kind == 6) ? true : false)
			{
				string text = Text?.Trim();
				if (text != null && text.StartsWith('[') && text.EndsWith(']'))
				{
					string text2 = text;
					return text2.Substring(1, text2.Length - 1 - 1).Trim().ToLowerInvariant();
				}
			}
			return null;
		}
	}
}
