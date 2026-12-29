using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

internal static class PvfLegionPhaseRecovery
{
	private sealed record Binding(string Content, int MaximumCount, string[] Actions);

	private static readonly Dictionary<int, Binding> bindings = new Dictionary<int, Binding>
	{
		[109014132] = new Binding("Ispins", 2, new string[2] { "contents/2022/stolenlandispins/monster/ashcore/action/custom_24.act", "contents/2022/stolenlandispins/monster/ashcore/action/custom_27.act" }),
		[109014134] = new Binding("Ispins", 2, new string[2] { "contents/2022/stolenlandispins/monster/itrenog/action/etc_03.act", "contents/2022/stolenlandispins/monster/itrenog/action/etc_05.act" }),
		[109014133] = new Binding("Ispins", 2, new string[2] { "contents/2022/stolenlandispins/monster/nemaug/action/etc_3.act", "contents/2022/stolenlandispins/monster/nemaug/action/etc_4.act" }),
		[109014135] = new Binding("Ispins", 2, new string[2] { "contents/2022/stolenlandispins/monster/nagor_ver2/action/e08_emotion_03.act", "contents/2022/stolenlandispins/monster/nagor_ver2/action/e10_phase_change.act" }),
		[109015480] = new Binding("Dimension Cloister", 2, new string[3] { "contents/2022/dimensioncloister/monster/boss/charon_gka/monster/action/etc/2phase_shift.act", "contents/2022/dimensioncloister/monster/boss/charon_gka/monster/action/etc/3phase_shift_inc.act", "contents/2022/dimensioncloister/monster/boss/charon_gka/monster/action/etc/time_out.act" }),
		[109014930] = new Binding("Dimension Cloister", 2, new string[2] { "contents/2022/dimensioncloister/monster/boss/abyss/action/custom_17.act", "contents/2022/dimensioncloister/monster/boss/abyss/action/malice_custom_02.act" }),
		[109014935] = new Binding("Dimension Cloister", 2, new string[3] { "contents/2022/dimensioncloister/monster/boss/theman/action/phase_1_2.act", "contents/2022/dimensioncloister/monster/boss/theman/action/phase_1_3.act", "contents/2022/dimensioncloister/monster/boss/theman/action/phase_3_4.act" }),
		[109014940] = new Binding("Dimension Cloister", 1, new string[1] { "contents/2022/dimensioncloister/monster/boss/lightwoman/action/phase_change_02.act" }),
		[109016117] = new Binding("DuskyIsland", 1, new string[1] { "contents/2023/duskyisland/monster/boss/00_betrayer/action/etc/custom_01.act" }),
		[109016118] = new Binding("DuskyIsland", 1, new string[1] { "contents/2023/duskyisland/monster/boss/01_commotion/action/custom_59.act" }),
		[109016119] = new Binding("DuskyIsland", 1, new string[3] { "contents/2023/duskyisland/monster/boss/02_treacherous/action/hard/custom_13.act", "contents/2023/duskyisland/monster/boss/02_treacherous/action/normal/custom_66.act", "contents/2023/duskyisland/monster/boss/02_treacherous/action/normal/custom_74.act" }),
		[109016759] = new Binding("ForestOfAwakeningNormal", 1, new string[1] { "contents/2024/forestofawakening/monster/normal/beahtti/action/custom/custom_1.act" }),
		[109016760] = new Binding("ForestOfAwakeningNormal", 1, new string[1] { "contents/2024/forestofawakening/monster/normal/awakenedguardian/action/custom_04.act" }),
		[109016916] = new Binding("ForestOfAwakeningNormal", 1, new string[1] { "contents/2024/forestofawakening/monster/normal/ergon/action/phaseshift.act" }),
		[109019062] = new Binding("Apocalypse", 1, new string[1] { "contents/2026/apocalypse/monster/ica/action/custom1.act" }),
		[109019066] = new Binding("Apocalypse", 1, new string[1] { "contents/2026/apocalypse/monster/socors/action/custom8.act" }),
		[109019061] = new Binding("Apocalypse", 1, new string[2] { "contents/2026/apocalypse/monster/lopes/action/custom1.act", "contents/2026/apocalypse/monster/lopes/action/custom75.act" })
	};

	public static bool SingleTag(PvfLegionCatalog.Definition definition, PvfLegionCatalog.Stage stage)
	{
		if (bindings.TryGetValue(stage.Boss, out Binding value) && value.Content == definition.Name)
		{
			return value.MaximumCount == 1;
		}
		return false;
	}

	public static PvfLegionStageProfile.PhaseRecoveryRule? Read(PvfGameContent content, PvfLegionCatalog.Definition definition, PvfLegionCatalog.Stage stage, IReadOnlyList<PvfToken> dungeon)
	{
		if (!bindings.TryGetValue(stage.Boss, out Binding value))
		{
			return null;
		}
		if (!(value.Content != definition.Name))
		{
			int? num = PvfSpecialFields.OptionalInteger(dungeon, "player revive when phase change tag max count");
			if (num.HasValue)
			{
				int valueOrDefault = num.GetValueOrDefault();
				if (valueOrDefault == value.MaximumCount)
				{
					List<string> list = new List<string>();
					string[] actions = value.Actions;
					foreach (string text in actions)
					{
						PvfToken[] array = content.Source.Read(text).ToArray();
						int[] array2 = (from p in array.Select((PvfToken t, int item) => (t: t, i: item))
							where p.t.Kind == 3 && p.t.Text == "[PLAYER REVIVE WHEN PHASE CHANGE]"
							select p.i).ToArray();
						if (array2.Length != 1 || array2[0] + 2 >= array.Length || !Thirty(array[array2[0] + 1]) || !Thirty(array[array2[0] + 2]))
						{
							throw new InvalidDataException("Legion authored phase recovery ACT changed");
						}
						list.Add(text + ":" + content.Source.ScriptSha256(text));
					}
					string sourceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", list)))).ToLowerInvariant();
					return new PvfLegionStageProfile.PhaseRecoveryRule(300, 300, valueOrDefault, sourceHash);
				}
			}
		}
		throw new InvalidDataException("Legion phase recovery allowance differs from its current DGN");
		static bool Thirty(PvfToken token)
		{
			if (token.Kind != 2 || token.Single != 30f)
			{
				if (token.IsInteger)
				{
					return token.Bits == 30;
				}
				return false;
			}
			return true;
		}
	}
}
