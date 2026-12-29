using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static partial class Cn115LegionState
{
	public static ushort NativeContent(string content)
	{
		int num = LegionPartyCn115.Find(Mode(content))?.CommandContent ?? throw new InvalidDataException("Unknown legion content id");
		return checked((ushort)num);
	}

	public static string? Content(byte mode)
	{
		return mode switch
		{
			11 => "Ispins", 
			13 => "Dimension Cloister", 
			16 => "DuskyIsland", 
			24 => "ForestOfAwakeningNormal", 
			25 => "ForestOfAwakeningHard", 
			34 => "Venus Legion", 
			38 => "Apocalypse", 
			_ => null, 
		};
	}

	public static byte Mode(string content)
	{
		return content switch
		{
			"Ispins" => (byte)11, 
			"Dimension Cloister" => (byte)13, 
			"DuskyIsland" => (byte)16, 
			"ForestOfAwakeningNormal" => (byte)24, 
			"ForestOfAwakeningHard" => (byte)25, 
			"Venus Legion" => (byte)34, 
			"Apocalypse" => (byte)38, 
			_ => throw new InvalidDataException("Unknown legion dialect"), 
		};
	}

	public static ushort Notification(LegionRun run)
	{
		return Notification(run.Content);
	}

	public static ushort Notification(string content)
	{
		return content switch
		{
			"Ispins" => (ushort)2255, 
			"Dimension Cloister" => (ushort)2314, 
			"DuskyIsland" => (ushort)2467, 
			"ForestOfAwakeningNormal" => (ushort)2563, 
			"ForestOfAwakeningHard" => (ushort)2565, 
			"Venus Legion" => (ushort)2655, 
			"Apocalypse" => (ushort)2864, 
			_ => throw new InvalidDataException("Unknown legion state dialect"), 
		};
	}

	public static byte[] Closed(string content)
	{
		if (content == "Ispins")
		{
			return IspinsStateCn115.Encode(new IspinsStateCn115.State(ushort.MaxValue, byte.MaxValue, 0, 4, -1, -1, Enumerable.Repeat(new IspinsStateCn115.Stage(-1, -1), 4).ToArray(), Enumerable.Repeat(new IspinsStateCn115.Operation(0, 0, 0, 0, 0), 3).ToArray(), 0, 0, 0));
		}
		ModernLegionStateCn115.Header header = new ModernLegionStateCn115.Header(ushort.MaxValue, byte.MaxValue, 0, 4, -1, -1, -1);
		ModernLegionStateCn115.Operation element = new ModernLegionStateCn115.Operation(0, 0, 0, 0, 0, 0);
		ModernLegionStateCn115.Tail tail = new ModernLegionStateCn115.Tail(0, 0, 0);
		return content switch
		{
			"Dimension Cloister" => ModernLegionStateCn115.Cloister(header, Enumerable.Repeat(new ModernLegionStateCn115.Stage(-1, -1), 5).ToArray(), Enumerable.Repeat(element, 4).ToArray(), tail), 
			"DuskyIsland" => ModernLegionStateCn115.Dusky(header, Enumerable.Repeat(new ModernLegionStateCn115.DuskyStage(byte.MaxValue, 0, 0, 0, -1, -1), 3).ToArray(), Enumerable.Repeat(element, 3).ToArray(), Enumerable.Repeat(element, 4).ToArray(), tail), 
			"ForestOfAwakeningNormal" => LateLegionStateCn115.Forest(new LateLegionStateCn115.Header(ushort.MaxValue, byte.MaxValue, 14, 4, -1, -1), Enumerable.Repeat(new LateLegionStateCn115.Stage(byte.MaxValue, -1, -1), 3).ToArray(), Enumerable.Repeat(element, 3).ToArray(), Enumerable.Repeat(element, 3).ToArray(), new LateLegionStateCn115.ForestTail(0, 0, 0, 0)), 
			"ForestOfAwakeningHard" => LateLegionStateCn115.ForestHard(new LateLegionStateCn115.Header(ushort.MaxValue, byte.MaxValue, 14, 4, -1, -1), Enumerable.Repeat(new LateLegionStateCn115.Stage(byte.MaxValue, -1, -1), 3).ToArray()), 
			"Venus Legion" => LateLegionStateCn115.Venus(new LateLegionStateCn115.Header(ushort.MaxValue, byte.MaxValue, 14, 4, -1, -1), -1, Enumerable.Repeat(new LateLegionStateCn115.Stage(byte.MaxValue, -1, -1), 4).ToArray()), 
			"Apocalypse" => LegionInfoCn115.Empty(NativeContent(content)), 
			_ => throw new InvalidDataException("Unknown legion state dialect"), 
		};
	}

	public static ushort Selection(string content)
	{
		switch (content)
		{
		case "Ispins":
			return 2047;
		case "Dimension Cloister":
			return 2080;
		case "DuskyIsland":
			return 2143;
		case "ForestOfAwakeningNormal":
		case "ForestOfAwakeningHard":
			return 2227;
		case "Venus Legion":
			return 2291;
		case "Apocalypse":
			return 2355;
		default:
			throw new InvalidDataException("Unknown legion selection dialect");
		}
	}

	public static byte[] Build(LegionRun run, bool finalMovie = false, bool phaseClear = false)
	{
		bool flag = phaseClear;
		if (flag)
		{
			bool flag2 = finalMovie;
			if (!flag2)
			{
				LegionRun.RunState state = run.State;
				bool flag3 = ((state == LegionRun.RunState.Result || state == LegionRun.RunState.PhaseComplete) ? true : false);
				flag2 = !flag3;
			}
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Phase clear requires a committed stage");
		}
		if (run.Content == "Ispins")
		{
			return Cn115IspinsState.Build(run, finalMovie, phaseClear);
		}
		if (run.Content == "DuskyIsland")
		{
			return Dusky(run, finalMovie, phaseClear);
		}
		switch (run.Content)
		{
		case "ForestOfAwakeningNormal":
		case "ForestOfAwakeningHard":
		case "Venus Legion":
		case "Apocalypse":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			return DirectMove(run, finalMovie, phaseClear);
		}
		if (run.Content != "Dimension Cloister")
		{
			throw new InvalidDataException("This legion state projection is not implemented");
		}
		LegionRun.Checkpoint saved = run.Capture();
		if (saved.Order.Length != 3 || run.Offers.Count != ((run.Phase == 2) ? 4 : 3) || (finalMovie && (run.State != LegionRun.RunState.Result || run.Phase != saved.Order.Length - 1)))
		{
			throw new InvalidDataException("Invalid Cloister progression projection");
		}
		bool flag4 = run.State == LegionRun.RunState.Countdown;
		int num;
		int num2;
		if (phaseClear)
		{
			num = 2;
		}
		else
		{
			if (finalMovie)
			{
				num2 = 3;
			}
			else
			{
				int num3;
				switch (run.State)
				{
				case LegionRun.RunState.Countdown:
					num3 = 1;
					break;
				case LegionRun.RunState.Waiting:
				case LegionRun.RunState.Selecting:
					num3 = 6;
					break;
				case LegionRun.RunState.Abandoned:
					num3 = 0;
					break;
				case LegionRun.RunState.Result:
				case LegionRun.RunState.Complete:
					num3 = 5;
					break;
				default:
					num3 = 2;
					break;
				}
				num2 = num3;
			}
			num = num2;
		}
		int num4 = num;
		flag = run.SelectedId < 0;
		if (!flag)
		{
			LegionRun.RunState state = run.State;
			bool flag2 = (uint)(state - 7) <= 1u;
			flag = flag2;
		}
		byte b = (flag ? byte.MaxValue : checked((byte)Array.FindIndex(saved.Offers, (LegionRun.Offer o) => o.Id == run.SelectedId)));
		ModernLegionStateCn115.Stage[] array = Enumerable.Repeat(new ModernLegionStateCn115.Stage(-1, -1), 5).ToArray();
		if (!flag4)
		{
			int i;
			for (i = 0; i < saved.Order.Length; i++)
			{
				array[i] = new ModernLegionStateCn115.Stage(saved.Order[i], run.Clears.Any((LegionRun.ClearedStage c) => c.Index == saved.Order[i]) ? 1 : ((i != run.Phase) ? 2 : 0));
			}
		}
		ModernLegionStateCn115.Operation[] array2 = (flag4 ? Enumerable.Repeat(new ModernLegionStateCn115.Operation(0, 0, 0, 0, 0, 0), 4).ToArray() : run.Offers.Select((LegionRun.Offer o) =>
		{
			bool flag5 = o.Value != Math.Truncate(o.Value);
			if (!flag5)
			{
				int pool = o.Pool;
				bool flag6 = ((pool < 0 || pool > 3) ? true : false);
				flag5 = flag6;
			}
			if (flag5)
			{
				throw new InvalidDataException("Cloister operation cannot fit its native record");
			}
			return checked(new ModernLegionStateCn115.Operation((short)o.Id, (short)o.FixedValue, (short)o.Value, (short)(o.Pool + 1), 0, 0));
		}).ToArray());
		if (array2.Length == 3)
		{
			ModernLegionStateCn115.Operation[] array3 = array2;
			num = 0;
			ModernLegionStateCn115.Operation[] array4 = new ModernLegionStateCn115.Operation[1 + array3.Length];
			ReadOnlySpan<ModernLegionStateCn115.Operation> readOnlySpan = new ReadOnlySpan<ModernLegionStateCn115.Operation>(array3);
			readOnlySpan.CopyTo(new Span<ModernLegionStateCn115.Operation>(array4).Slice(num, readOnlySpan.Length));
			num += readOnlySpan.Length;
			array4[num] = new ModernLegionStateCn115.Operation(0, 0, 0, 0, 0, 0);
			array2 = array4;
		}
		byte selectedSlot = b;
		num = num4;
		if (phaseClear)
		{
			num2 = 3;
		}
		else
		{
			flag = finalMovie;
			if (!flag)
			{
				LegionRun.RunState state = run.State;
				bool flag2 = (uint)(state - 7) <= 1u;
				flag = flag2;
			}
			num2 = (flag ? 1 : 0);
		}
		return ModernLegionStateCn115.Cloister(new ModernLegionStateCn115.Header(ushort.MaxValue, selectedSlot, num, num2, flag4 ? (-1) : run.Phase, 1, -1), array, array2, new ModernLegionStateCn115.Tail(0, 0, checked((ushort)run.Reselections)));
	}

	public static byte[] PhaseClear(LegionRun run)
	{
		LegionRun.RunState state = run.State;
		if ((state != LegionRun.RunState.Result && state != LegionRun.RunState.PhaseComplete) || 1 == 0)
		{
			throw new InvalidDataException("Missing committed direct legion phase");
		}
		return Build(run, finalMovie: false, phaseClear: true);
	}

	private static byte[] DirectMove(LegionRun run, bool finalMovie, bool phaseClear = false)
	{
		LegionRun.Checkpoint checkpoint = run.Capture();
		bool countdown = run.State == LegionRun.RunState.Countdown;
		int num;
		if (phaseClear)
		{
			num = 2;
		}
		else
		{
			int num2;
			if (finalMovie)
			{
				num2 = 3;
			}
			else
			{
				int num3;
				switch (run.State)
				{
				case LegionRun.RunState.Countdown:
					num3 = 1;
					break;
				case LegionRun.RunState.Waiting:
					num3 = 6;
					break;
				case LegionRun.RunState.Result:
				case LegionRun.RunState.Complete:
					num3 = 5;
					break;
				case LegionRun.RunState.Abandoned:
					num3 = 14;
					break;
				default:
					num3 = 2;
					break;
				}
				num2 = num3;
			}
			num = num2;
		}
		int num4 = num;
		bool flag;
		if (phaseClear)
		{
			num = 3;
		}
		else
		{
			flag = finalMovie;
			if (!flag)
			{
				LegionRun.RunState state = run.State;
				bool flag2 = (uint)(state - 7) <= 1u;
				flag = flag2;
			}
			int num2;
			if (flag)
			{
				num2 = 1;
			}
			else
			{
				LegionRun.RunState state = run.State;
				bool flag2 = (((uint)(state - 5) <= 1u || state == LegionRun.RunState.PhaseComplete) ? true : false);
				num2 = ((flag2 && !run.ApocalypseAwaitingGate) ? 3 : ((run.State == LegionRun.RunState.Abandoned) ? 4 : 0));
			}
			num = num2;
		}
		int num5 = num;
		byte b;
		if (run.IsFixedRoute)
		{
			b = run.Difficulty switch
			{
				"normal" => (byte)0, 
				"expert" => (byte)1, 
				"master" => (byte)2, 
				_ => byte.MaxValue, 
			};
		}
		else
		{
			b = ((run.SelectedId < 0) ? byte.MaxValue : checked((byte)Array.FindIndex(checkpoint.Offers, (LegionRun.Offer o) => o.Id == run.SelectedId)));
		}
		byte b2 = b;
		if ((object)run.Venus != null)
		{
			b2 = run.VenusNativeChoice;
		}
		if ((object)run.Apocalypse != null)
		{
			b2 = run.Apocalypse.Choice;
		}
		flag = countdown;
		if (!flag)
		{
			LegionRun.RunState state = run.State;
			bool flag2 = (uint)(state - 1) <= 1u;
			flag = flag2;
		}
		if (flag)
		{
			b2 = byte.MaxValue;
		}
		flag = run.Content.StartsWith("ForestOfAwakening", StringComparison.Ordinal);
		if (flag)
		{
			LegionRun.RunState state = run.State;
			bool flag2 = (uint)(state - 5) <= 3u;
			flag = flag2;
		}
		if (flag)
		{
			b2 = byte.MaxValue;
		}
		LateLegionStateCn115.Stage[] array = checkpoint.Order.Select((int index, int num6) => new LateLegionStateCn115.Stage(countdown ? byte.MaxValue : checked((byte)index), countdown ? (-1) : (run.Clears.Any((LegionRun.ClearedStage c) => c.Index == index) ? 1 : ((num6 != run.Phase) ? 2 : 0)), countdown ? (-1) : run.StageAt(num6).Dungeon)).ToArray();
		byte choice = b2;
		int status = num4;
		int outcome = num5;
		int phase;
		if (countdown)
		{
			phase = -1;
		}
		else
		{
			phase = (((object)run.Venus != null && run.IsTerminalStage) ? run.RewardPhase : run.Phase);
		}
		LateLegionStateCn115.Header header = new LateLegionStateCn115.Header(ushort.MaxValue, choice, status, outcome, phase, run.Content.StartsWith("ForestOfAwakening", StringComparison.Ordinal) ? 1 : 0);
		if (run.Content == "ForestOfAwakeningHard")
		{
			return LateLegionStateCn115.ForestHard(header, array);
		}
		if (run.Content == "Venus Legion")
		{
			LegionRun.VenusProgress venusProgress = run.Venus ?? throw new InvalidDataException("Missing Venus progress");
			return LateLegionStateCn115.Venus(header, -1, array, new LateLegionStateCn115.VenusTail(venusProgress.RelicMask, venusProgress.Submode, 0, (byte)((phaseClear && venusProgress.TerminalPhase == 2 && run.Phase == 3) ? 1 : 0)));
		}
		if (run.Content == "Apocalypse")
		{
			LegionRun.ApocalypseProgress apocalypseProgress = run.Apocalypse ?? throw new InvalidDataException("Missing Apocalypse preparation");
			uint[] array2 = run.ApocalypseMemberRoles();
			return LegionInfoCn115.Encode(107, new LegionInfoCn115.State(b2, num4, num5, header.Phase, 0)
			{
				MemberRoles = array2,
                ReentryGeneration = apocalypseProgress.ReentryGeneration,
                FirstBossEnteredAt = apocalypseProgress.FirstBossEnteredAt,
				ShortcutOpen = apocalypseProgress.ShortcutOpen,
				PhaseMarks = apocalypseProgress.PhaseMarks,
				PhaseClearMilliseconds = run.ApocalypsePhaseClearMilliseconds
			}, array.Select((LateLegionStateCn115.Stage s) => (Index: s.Index, Status: s.Status, Dungeon: s.Dungeon)).ToArray());
		}
		ModernLegionStateCn115.Operation element = new ModernLegionStateCn115.Operation(0, 0, 0, 0, 0, 0);
		ModernLegionStateCn115.Operation[] array3 = Enumerable.Repeat(element, 3).ToArray();
		foreach (LegionRun.ClearedStage clear in run.Clears)
		{
			LegionRun.Offer selectedOffer = clear.SelectedOffer;
			if ((object)selectedOffer != null)
			{
				array3[Array.IndexOf(checkpoint.Order, clear.Index)] = ForestOperation(selectedOffer);
			}
		}
		if (!run.IsFixedRoute && run.SelectedId >= 0)
		{
			array3[run.Phase] = ForestOperation(run.Offers.Single((LegionRun.Offer o) => o.Id == run.SelectedId));
		}
		ModernLegionStateCn115.Operation[] offers = ((countdown || run.IsFixedRoute) ? Enumerable.Repeat(element, 3).ToArray() : run.Offers.Select(ForestOperation).ToArray());
		return LateLegionStateCn115.Forest(header, array, array3, offers, new LateLegionStateCn115.ForestTail(0, checked((ushort)run.Reselections), 0, 0));
	}

	private static ModernLegionStateCn115.Operation ForestOperation(LegionRun.Offer offer)
	{
		bool flag = offer.Value != Math.Truncate(offer.Value);
		if (!flag)
		{
			int pool = offer.Pool;
			bool flag2 = ((pool < 0 || pool > 2) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Forest operation cannot fit its native record");
		}
		return checked(new ModernLegionStateCn115.Operation((short)offer.Id, (short)offer.FixedValue, (short)offer.Value, (short)(offer.Pool + 1), 0, 0));
	}

	private static byte[] Dusky(LegionRun run, bool finalMovie, bool phaseClear)
	{
		LegionRun.Checkpoint checkpoint = run.Capture();
		if (run.Difficulty != "normal" || checkpoint.Order.Length != 3 || run.Offers.Count != 4 || (finalMovie && (run.State != LegionRun.RunState.Result || run.Phase != 2)))
		{
			throw new InvalidDataException("Invalid Dusky progression projection");
		}
		bool countdown = run.State == LegionRun.RunState.Countdown;
		int num;
		if (phaseClear)
		{
			num = 2;
		}
		else
		{
			int num2;
			if (finalMovie)
			{
				num2 = 3;
			}
			else
			{
				int num3;
				switch (run.State)
				{
				case LegionRun.RunState.Countdown:
					num3 = 1;
					break;
				case LegionRun.RunState.Waiting:
				case LegionRun.RunState.Selecting:
					num3 = 6;
					break;
				case LegionRun.RunState.Abandoned:
					num3 = 0;
					break;
				case LegionRun.RunState.Result:
				case LegionRun.RunState.Complete:
					num3 = 5;
					break;
				default:
					num3 = 2;
					break;
				}
				num2 = num3;
			}
			num = num2;
		}
		int num4 = num;
		bool flag = run.SelectedId < 0;
		if (!flag)
		{
			LegionRun.RunState state = run.State;
			bool flag2 = (uint)(state - 7) <= 1u;
			flag = flag2;
		}
		checked
		{
			byte b = (flag ? byte.MaxValue : ((byte)Array.FindIndex(checkpoint.Offers, (LegionRun.Offer o) => o.Id == run.SelectedId)));
			ModernLegionStateCn115.Operation element = new ModernLegionStateCn115.Operation(0, 0, 0, 0, 0, 0);
			ModernLegionStateCn115.Operation[] array = Enumerable.Repeat(element, 3).ToArray();
			foreach (LegionRun.ClearedStage clear in run.Clears)
			{
				LegionRun.Offer offer = clear.SelectedOffer ?? throw new InvalidDataException("Dusky history lacks its frozen selected magnitude");
				int num5 = Array.IndexOf(checkpoint.Order, clear.Index);
				array[num5] = DuskyOperation(offer, num5);
			}
			if (run.SelectedId >= 0)
			{
				array[run.Phase] = DuskyOperation(run.Offers.Single((LegionRun.Offer o) => o.Id == run.SelectedId), run.Phase);
			}
			ModernLegionStateCn115.DuskyStage[] stages = checkpoint.Order.Select((int i, int phase) => new ModernLegionStateCn115.DuskyStage(countdown ? byte.MaxValue : ((byte)i), 0, 0, 0, countdown ? (-1) : (run.Clears.Any((LegionRun.ClearedStage c) => c.Index == i) ? 1 : ((phase != run.Phase) ? 2 : 0)), -1)).ToArray();
			ModernLegionStateCn115.Operation[] offers = (countdown ? Enumerable.Repeat(element, 4).ToArray() : run.Offers.Select((LegionRun.Offer o) => DuskyOperation(o, run.Phase)).ToArray());
			byte selectedSlot = b;
			num = num4;
			int num2;
			if (phaseClear)
			{
				num2 = 3;
			}
			else
			{
				flag = finalMovie;
				if (!flag)
				{
					LegionRun.RunState state = run.State;
					bool flag2 = unchecked((uint)(state - 7)) <= 1u;
					flag = flag2;
				}
				num2 = (flag ? 1 : 0);
			}
			return ModernLegionStateCn115.Dusky(new ModernLegionStateCn115.Header(ushort.MaxValue, selectedSlot, num, num2, countdown ? (-1) : run.Phase, 1, -1), stages, array, offers, new ModernLegionStateCn115.Tail(0, 0, (ushort)run.Reselections));
		}
	}

	private static ModernLegionStateCn115.Operation DuskyOperation(LegionRun.Offer offer, int phase)
	{
		bool flag = offer.Value != Math.Truncate(offer.Value);
		if (!flag)
		{
			int pool = offer.Pool;
			bool flag2 = ((pool < 0 || pool > 6 || pool == 3) ? true : false);
			flag = flag2;
		}
		if (flag || (offer.Pool >= 4 && offer.Pool != 4 + phase))
		{
			throw new InvalidDataException("Dusky normal operation cannot fit its phase record");
		}
		int num;
		if (offer.Pool < 4)
		{
			num = offer.Pool + 1;
		}
		else
		{
			num = ((phase == 2) ? 4 : 3);
		}
		return checked(new ModernLegionStateCn115.Operation((short)offer.Id, (short)offer.FixedValue, (short)offer.Value, (short)num, 0, 0));
	}
}
