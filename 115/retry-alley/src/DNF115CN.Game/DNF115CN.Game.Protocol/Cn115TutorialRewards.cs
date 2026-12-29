using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 主 PVF <c>etc/(r)serverparameter.etc</c> 的 <c>[escalade tutorial reward]</c> 表。
/// 依据（全部为本机产物）：
///   1) 我们的 PVF 该节内容为 <c>38 8474 1</c>（引导旗标 38 → 道具 8474 × 1）；
///   2) 我们的客户端 11-23 真机日志在序章发过 <c>C143 guide=38 reward=1</c>；
///   3) 8474 在我们的 PVF 里是 stackable。
/// 本表只做「旗标 → 道具」映射，不引入任何外部来源。
/// </summary>
public sealed class Cn115TutorialRewards
{
	private static readonly (uint Item, uint Count)[] Empty = Array.Empty<(uint, uint)>();

	private readonly Dictionary<byte, (uint Item, uint Count)[]> _byFlag;

	public Cn115TutorialRewards(IReadOnlyList<PvfToken> tokens)
	{
		Dictionary<byte, List<(uint Item, uint Count)>> dictionary = new Dictionary<byte, List<(uint, uint)>>();
		PvfSection? pvfSection = PvfTokens.Sections(tokens, quotedLabels: false).FirstOrDefault((PvfSection s) => s.Name == "escalade tutorial reward");
		if (pvfSection != null)
		{
			IReadOnlyList<PvfToken> values = pvfSection.Values;
			for (int i = 0; i + 2 < values.Count; i += 3)
			{
				PvfToken flagToken = values[i];
				PvfToken itemToken = values[i + 1];
				PvfToken countToken = values[i + 2];
				if (flagToken.IsInteger && itemToken.IsInteger && countToken.IsInteger && flagToken.Bits >= 0 && flagToken.Bits <= 255 && itemToken.Bits > 0 && countToken.Bits > 0)
				{
					byte key = (byte)flagToken.Bits;
					if (!dictionary.TryGetValue(key, out List<(uint, uint)>? list))
					{
						list = new List<(uint, uint)>();
						dictionary[key] = list;
					}
					list.Add(((uint)itemToken.Bits, (uint)countToken.Bits));
				}
			}
		}
		_byFlag = dictionary.ToDictionary((KeyValuePair<byte, List<(uint, uint)>> pair) => pair.Key, (KeyValuePair<byte, List<(uint, uint)>> pair) => pair.Value.ToArray());
	}

	public int Count => _byFlag.Count;

	public IReadOnlyList<(uint Item, uint Count)> For(byte flag)
	{
		if (!_byFlag.TryGetValue(flag, out (uint, uint)[]? value))
		{
			return Empty;
		}
		return value;
	}
}
