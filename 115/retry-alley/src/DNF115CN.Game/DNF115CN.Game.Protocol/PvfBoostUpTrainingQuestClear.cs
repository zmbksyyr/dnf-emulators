using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record PvfBoostUpTrainingQuestClear(string Fingerprint, string Identity, IReadOnlySet<ushort> Excluded, IReadOnlySet<ushort> Overrides)
{
	public static PvfBoostUpTrainingQuestClear Build(string fingerprint, IReadOnlyList<PvfToken> eventTokens, Func<string, IReadOnlyList<PvfToken>> read)
	{
		int num = Enumerable.Range(0, eventTokens.Count).Single((int i) => eventTokens[i].Text == "[not clear quest list]");
		PvfToken[] array = eventTokens.Skip(num + 1).TakeWhile((PvfToken t) => t.Kind != 3).ToArray();
		if (array.Length != 2 || array.Any((PvfToken t) => t.Kind != 6 || string.IsNullOrWhiteSpace(t.Text)))
		{
			throw new InvalidDataException("Unverified training quest-clear list extent");
		}
		HashSet<ushort> hashSet = Ids(array[0].Text);
		HashSet<ushort> hashSet2 = Ids(array[1].Text);
		hashSet.ExceptWith(hashSet2);
		string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"training-story-v1:{fingerprint}:{string.Join(',', hashSet.Order())}:{string.Join(',', hashSet2.Order())}"))).ToLowerInvariant();
		return new PvfBoostUpTrainingQuestClear(fingerprint, identity, hashSet, hashSet2);
		HashSet<ushort> Ids(string path)
		{
			IReadOnlyList<PvfToken> readOnlyList = read(path.Replace('\\', '/').ToLowerInvariant());
			if (readOnlyList.Count == 0 || readOnlyList.Any(delegate(PvfToken t)
			{
				bool flag = !t.IsInteger;
				if (!flag)
				{
					int bits = t.Bits;
					bool flag2 = ((bits <= 0 || bits >= 65535) ? true : false);
					flag = flag2;
				}
				return flag;
			}))
			{
				throw new InvalidDataException("Invalid training quest-clear identities");
			}
			return readOnlyList.Select((PvfToken t) => checked((ushort)t.Bits)).ToHashSet();
		}
	}
}
