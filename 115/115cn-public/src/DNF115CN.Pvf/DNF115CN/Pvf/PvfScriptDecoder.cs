using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace DNF115CN.Pvf;

public static class PvfScriptDecoder
{
	public const int TokenSize = 5;

	public static string Decode(ReadOnlySpan<byte> payload, PvfStringPool strings)
	{
		ArgumentNullException.ThrowIfNull(strings, "strings");
		int num = payload.Length / 5;
		if (num == 0)
		{
			return string.Empty;
		}
		StringBuilder stringBuilder = new StringBuilder(payload.Length * 2);
		for (int i = 0; i < num; i++)
		{
			int num2 = i * 5;
			PvfTokenType pvfTokenType = (PvfTokenType)payload[num2];
			int num3 = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(num2 + 1, 4));
			switch (pvfTokenType)
			{
			case PvfTokenType.Integer:
				stringBuilder.Append(num3.ToString(CultureInfo.InvariantCulture)).Append(' ');
				break;
			case PvfTokenType.Single:
				stringBuilder.Append(BitConverter.Int32BitsToSingle(num3).ToString("F2", CultureInfo.InvariantCulture)).Append(' ');
				break;
			case PvfTokenType.Label:
				stringBuilder.Append('\n').Append(strings.Resolve(num3)).Append('\n');
				break;
			case PvfTokenType.EmptyLabel:
				stringBuilder.Append("\n{5=``}");
				break;
			case PvfTokenType.QuotedString:
				stringBuilder.Append('`').Append(strings.Resolve(num3)).Append("` ");
				break;
			case PvfTokenType.EmptyValue:
				stringBuilder.Append("\n{7=``}");
				break;
			case PvfTokenType.PoolReference8:
			case PvfTokenType.PoolReference10:
				stringBuilder.Append('{').Append((int)pvfTokenType).Append("=`")
					.Append(strings.Resolve(num3))
					.Append("`} ");
				break;
			}
		}
		return stringBuilder.ToString();
	}
}
