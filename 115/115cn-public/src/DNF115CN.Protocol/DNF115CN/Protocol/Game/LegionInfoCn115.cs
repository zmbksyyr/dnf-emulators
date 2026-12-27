using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static partial class LegionInfoCn115
{
	public sealed partial record State(byte OperationChoice, int Status, int Outcome, int Stage, int Following)
	{
		public int NativeContentId { get; set; } = 107;

		public IReadOnlyList<uint>? MemberRoles { get; set; }

		public IReadOnlyList<bool>? ShortcutOpen { get; set; }

		public IReadOnlyList<uint>? PhaseMarks { get; set; }

		public IReadOnlyList<long>? PhaseClearMilliseconds { get; set; }
	}

	public const ushort InfoNotification = 2864;

	public const int BodyLength = 204;

	public static byte[] Encode(ushort content, State state, IReadOnlyList<(byte Index, int Status, int Dungeon)> stages)
	{
		if (content == 107 && stages.Count <= 6 && (state.NativeContentId == 107 || (state.NativeContentId == -1 && state.Status == 14 && stages.Count == 0)))
		{
			IReadOnlyList<uint> memberRoles = state.MemberRoles;
			if (memberRoles == null || (memberRoles.Count == 4 && !memberRoles.Any((uint role) => role > 2)))
			{
				IReadOnlyList<bool> shortcutOpen = state.ShortcutOpen;
				if (shortcutOpen == null || shortcutOpen.Count == 4)
				{
					IReadOnlyList<uint> phaseMarks = state.PhaseMarks;
					if (phaseMarks == null || phaseMarks.Count == 6)
					{
						IReadOnlyList<long> phaseClearMilliseconds = state.PhaseClearMilliseconds;
						if (phaseClearMilliseconds == null || (phaseClearMilliseconds.Count == 6 && !phaseClearMilliseconds.Any((long value) => value < 0)))
						{
							byte[] array = new byte[206];
							BinaryPrimitives.WriteUInt16LittleEndian(array, content);
							Span<byte> body = array.AsSpan(2);
							LateLegionStateCn115.WriteHeader(body, new LateLegionStateCn115.Header(state.ReentryGeneration, state.OperationChoice, state.Status, state.Outcome, state.Stage, state.Following));
							BinaryPrimitives.WriteInt32LittleEndian(body.Slice(23), state.NativeContentId);
							BinaryPrimitives.WriteInt32LittleEndian(body.Slice(99), -1);
                            BinaryPrimitives.WriteUInt32LittleEndian(body.Slice(200), state.FirstBossEnteredAt);
							for (int num = 0; num < 4; num++)
							{
								BinaryPrimitives.WriteUInt32LittleEndian(body.Slice(107 + num * 4), state.MemberRoles?[num] ?? 0);
								body[123 + num] = ((state.ShortcutOpen?[num] ?? true) ? ((byte)1) : ((byte)0));
							}
							IReadOnlyList<uint> phaseMarks2 = state.PhaseMarks;
							if (phaseMarks2 != null)
							{
								for (int num2 = 0; num2 < 6; num2++)
								{
									BinaryPrimitives.WriteUInt32LittleEndian(body.Slice(128 + num2 * 4), phaseMarks2[num2]);
								}
							}
							IReadOnlyList<long> phaseClearMilliseconds2 = state.PhaseClearMilliseconds;
							if (phaseClearMilliseconds2 != null)
							{
								for (int num3 = 0; num3 < 6; num3++)
								{
									BinaryPrimitives.WriteInt64LittleEndian(body.Slice(152 + num3 * 8), phaseClearMilliseconds2[num3]);
								}
							}
							for (int num4 = 0; num4 < 6; num4++)
							{
								LateLegionStateCn115.WriteStage(body.Slice(27 + 12 * num4), (num4 < stages.Count) ? new LateLegionStateCn115.Stage(stages[num4].Index, stages[num4].Status, stages[num4].Dungeon) : new LateLegionStateCn115.Stage(byte.MaxValue, -1, -1));
							}
							return array;
						}
					}
				}
			}
		}
		throw new ArgumentException("Invalid owned Apocalypse state projection");
	}

	public static byte[] Empty(ushort content)
	{
		return Encode(content, new State(byte.MaxValue, 14, 4, -1, -1)
		{
			NativeContentId = -1,
            ReentryGeneration = ushort.MaxValue
		}, Array.Empty<(byte, int, int)>());
	}
}
