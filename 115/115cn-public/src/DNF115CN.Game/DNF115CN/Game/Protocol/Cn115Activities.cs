using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Activities
{
	public sealed record Snapshot(Guid Revision, ushort[] Ids, ActiveEventCn115[] Entries, byte[] Body, string Signature, long ValidFrom, long ValidUntil);

	private sealed class Delivery
	{
		public string? Signature;

		public ushort[] Ids = Array.Empty<ushort>();
	}

	public const uint PermanentEndsAt = 2019592799u;

	private const byte VisibleKind = 2;

	private const byte DefaultCategory = 3;

	private const int MaximumTitleLength = 32;

	private static readonly Encoding ClientText = CodePagesEncodingProvider.Instance.GetEncoding(936, new EncoderReplacementFallback("?"), DecoderFallback.ReplacementFallback);

	private static readonly Encoding StrictText = CodePagesEncodingProvider.Instance.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

	private readonly AtomicJsonSettings<ActivityState> file;

	private readonly Func<PvfActivityCatalog?> catalog;

	private readonly ushort[] defaults;

	private readonly Func<DateTimeOffset> clock;

	private readonly uint color;

	private readonly bool localPermanentItems;

	private readonly object gate = new object();

	private readonly ConditionalWeakTable<GameConnectionState, Delivery> deliveries = new ConditionalWeakTable<GameConnectionState, Delivery>();

	private ActivityState current;

	private Snapshot? cached;

	public IReadOnlyList<ushort> Defaults => defaults;

	public PvfActivityCatalog? Catalog => catalog();

	public Cn115Activities(string databasePath, IEnumerable<ushort> defaults, Func<PvfActivityCatalog?> catalog, Func<DateTimeOffset>? clock = null, uint color = 0u, bool localPermanentItems = false)
	{
		var enabled = defaults.ToHashSet();
		// The band board uses authored missions from Honey Time and the growth simulator.
		if (enabled.Contains(388) && enabled.Contains(2833))
		{
			var entries = catalog();
			foreach (ushort source in new ushort[] { 313, 2662 })
				if (entries?.Find(source) != null) enabled.Add(source);
		}
		this.defaults = enabled.Order().ToArray();
		this.color = color;
		this.localPermanentItems = localPermanentItems;
		this.catalog = catalog;
		this.clock = clock ?? ((Func<DateTimeOffset>)(() => DateTimeOffset.UtcNow));
		file = new AtomicJsonSettings<ActivityState>(databasePath + ".activities.json", () => new ActivityState(Guid.Empty, Array.Empty<ActivitySetting>()), (ActivityState s) => s.Revision, (ActivityState s, Guid revision) => s with
		{
			Revision = revision
		}, (ActivityState s) =>
		{
			s.Validate();
		});
		current = file.Read();
	}

	public static void ValidateTitle(string? title)
	{
		if (string.IsNullOrEmpty(title))
		{
			return;
		}
		if (title.Length > 32 || title.Any(char.IsControl) || title.Trim() != title)
		{
			throw new InvalidDataException($"日历名称需为 1–{32} 个字符，且不含换行或首尾空格。");
		}
		try
		{
			StrictText.GetBytes(title);
		}
		catch (EncoderFallbackException)
		{
			throw new InvalidDataException("日历名称含有客户端无法显示的字符。");
		}
	}

	public IReadOnlyList<ushort> ActiveIds()
	{
		return Current(clock()).Ids;
	}

	public Snapshot Current(DateTimeOffset now)
	{
		ActivityState activityState = Volatile.Read(in current);
		long num = now.ToUnixTimeSeconds();
		Snapshot snapshot = Volatile.Read(in cached);
		if ((object)snapshot != null && snapshot.Revision == activityState.Revision && num >= snapshot.ValidFrom && num < snapshot.ValidUntil)
		{
			return snapshot;
		}
		snapshot = Build(activityState, num);
		Volatile.Write(ref cached, snapshot);
		return snapshot;
	}

	private Snapshot Build(ActivityState state, long now)
	{
		Dictionary<int, ActivitySetting> dictionary = state.Activities.ToDictionary((ActivitySetting a) => a.Id);
		PvfActivityCatalog pvfActivityCatalog = null;
		List<ActiveEventCn115> list = new List<ActiveEventCn115>();
		List<long> authoredBoundaries = new List<long>();
		foreach (int item in ((IEnumerable<ushort>)defaults).Select((Func<ushort, int>)((ushort d) => d)).Concat(dictionary.Keys).Distinct()
			.Order())
		{
			// RedHorseDefence installs a shop-slot lock at login, even after a character switch.
			// Keep legacy GM settings intact, but never send this event in N108.
			if (item == 877) continue;
			dictionary.TryGetValue(item, out var value);
			switch (value?.Mode ?? "default")
			{
			case "default":
				if (defaults.Contains((ushort)item))
				{
					pvfActivityCatalog ??= catalog();
					PvfActivityCatalog.Activity? authored = pvfActivityCatalog?.Find(item);
					Cn110ActivityDefaultWindowR58 window = Cn110ActivityCalendarR58.Resolve(authored, now);
					bool permanentTraining = ((item == 662 && authored?.Window == Cn110ItemBulk.CalendarWindow(item)) || item is 331 or 388 or 510 or 2762 or 2763 or 2966) && localPermanentItems && window.Authored && (window.StartsAt == 0 || now >= window.StartsAt) && now < PermanentEndsAt;
					ActiveEventDetailsCn115? details = null;
					if (window.Authored)
					{
						long endsAt = permanentTraining ? Math.Max(window.EndsAt, (long)PermanentEndsAt) : window.EndsAt;
						if (window.StartsAt > 0) authoredBoundaries.Add(window.StartsAt);
						if (endsAt > 0) authoredBoundaries.Add(endsAt);
						if (!window.Active && !permanentTraining) break;
						var setting = new ActivitySetting(item, "default", null, null, null, true, 0, 0);
						details = Details(authored, setting, window.StartsAt, endsAt);
					}
					// Training remains fail-closed unless its exact native window and
					// complete authored period are present.
					if (item == 662 && (!window.Authored ||
						authored?.Window != Cn110ItemBulk.CalendarWindow(item))) break;
					list.Add(new ActiveEventCn115((ushort)item, color, Array.Empty<byte>(), Array.Empty<byte>(), details));
				}
				break;
			case "on":
				if ((object)pvfActivityCatalog == null)
				{
					pvfActivityCatalog = catalog();
				}
				list.Add(new ActiveEventCn115((ushort)item, color, Array.Empty<byte>(), Array.Empty<byte>(), Details(pvfActivityCatalog?.Find(item), value, value.StartsAt.Value, 2019592799L)));
				break;
			case "scheduled":
				if (value.StartsAt <= now && now < value.EndsAt)
				{
					if ((object)pvfActivityCatalog == null)
					{
						pvfActivityCatalog = catalog();
					}
					list.Add(new ActiveEventCn115((ushort)item, color, Array.Empty<byte>(), Array.Empty<byte>(), Details(pvfActivityCatalog?.Find(item), value, value.StartsAt.Value, value.EndsAt.Value)));
				}
				break;
			}
		}
		long[] source = state.Activities.Where((ActivitySetting a) => a.Mode == "scheduled").SelectMany((ActivitySetting a) => new long[2]
		{
			a.StartsAt.Value,
			a.EndsAt.Value
		}).Concat(authoredBoundaries).ToArray();
		long validFrom = source.Where((long b) => b <= now).DefaultIfEmpty(long.MinValue).Max();
		long validUntil = source.Where((long b) => b > now).DefaultIfEmpty(long.MaxValue).Min();
		byte[] array = ActiveEventsCn115.BuildDetailed(list);
		return new Snapshot(state.Revision, list.Select((ActiveEventCn115 e) => e.Id).ToArray(), list.ToArray(), array, Convert.ToHexString(SHA256.HashData(array)), validFrom, validUntil);
	}

	private static ActiveEventDetailsCn115 Details(PvfActivityCatalog.Activity? activity, ActivitySetting setting, long start, long end)
	{
		string title = setting.Title;
		object obj;
		if (title == null || title.Length <= 0)
		{
			string text = activity?.Name;
			obj = ((text != null && text.Length > 0) ? text : ("活动" + setting.Id));
		}
		else
		{
			obj = title;
		}
		string s = (string)obj;
		return checked(new ActiveEventDetailsCn115(2, activity?.Category ?? 3, ClientText.GetBytes(s), Array.Empty<byte>(), Array.Empty<byte>(), (uint)start, (uint)end, ClientText.GetBytes(activity?.Window ?? ""), Array.Empty<byte>(), setting.Calendar ? ((byte)1) : ((byte)0)));
	}

	public Task SendAsync(GameConnectionState connection, CancellationToken ct)
	{
		return DeliverAsync(connection, selection: true, ct);
	}

	public Task ReconcileAsync(GameConnectionState connection, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || connection.QuestAdventure != null || connection.Disconnected.IsCancellationRequested)
		{
			return Task.CompletedTask;
		}
		if (!deliveries.TryGetValue(connection, out Delivery value) || value.Signature == null)
		{
			return Task.CompletedTask;
		}
		if (!(Current(clock()).Signature == value.Signature))
		{
			return DeliverAsync(connection, selection: false, ct);
		}
		return Task.CompletedTask;
	}

	private async Task DeliverAsync(GameConnectionState connection, bool selection, CancellationToken ct)
	{
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		Delivery delivery = deliveries.GetOrCreateValue(connection);
		Snapshot snapshot = Current(clock());
		if (selection && snapshot.Ids.Length == 0 && delivery.Ids.Length == 0)
		{
			delivery.Signature = snapshot.Signature;
			return;
		}
		if (snapshot.Ids.Length == 1 && delivery.Ids.Any((ushort id) => id != snapshot.Ids[0]))
		{
			await Send(connection, keys, ActiveEventsCn115.BuildDetailed(Array.Empty<ActiveEventCn115>()), "CN115 activities N108 reset before single entry", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		await Send(connection, keys, snapshot.Body, $"CN115 activities N108 count={snapshot.Ids.Length} detailed={snapshot.Entries.Count((ActiveEventCn115 e) => (object)e.Details != null)}{(selection ? "" : " refresh")}", ct).ConfigureAwait(continueOnCapturedContext: false);
		delivery.Signature = snapshot.Signature;
		delivery.Ids = snapshot.Ids;
	}

	private static Task Send(GameConnectionState connection, byte[] keys, byte[] body, string description, CancellationToken ct)
	{
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 108, Cn115PacketCipher.Transform(keys, 108, body, encrypt: true)), description, ct);
	}

	public ActivityState Read()
	{
		ActivityState activityState = file.Read();
		Volatile.Write(ref current, activityState);
		return activityState;
	}

	public ActivitiesView View()
	{
		ActivityState activityState = Read();
		PvfActivityCatalog pvfActivityCatalog = catalog();
		Snapshot snapshot = Current(clock());
		Dictionary<int, ActivitySetting> settings = activityState.Activities.ToDictionary((ActivitySetting a) => a.Id);
		Dictionary<int, ActiveEventCn115> sent = ((IEnumerable<ActiveEventCn115>)snapshot.Entries).ToDictionary((Func<ActiveEventCn115, int>)((ActiveEventCn115 e) => e.Id));
		ActivityView[] array = (pvfActivityCatalog?.Activities ?? Array.Empty<PvfActivityCatalog.Activity>()).Select((PvfActivityCatalog.Activity a) =>
		{
			settings.TryGetValue(a.Id, out var value);
			sent.TryGetValue(a.Id, out var value2);
			return new ActivityView(a.Id, a.Name, a.NameSource, a.Hint, a.Code, a.Region, a.Path, a.Form, a.Category, a.Window, a.WindowSource, a.PeriodStartsAt, a.PeriodEndsAt, defaults.Contains((ushort)a.Id), value?.Mode ?? "default", value?.StartsAt, value?.EndsAt, value?.Title, value?.Calendar ?? true, value?.Revision ?? 0, value?.UpdatedAt, (object)value2 != null, (object)value2?.Details != null);
		}).ToArray();
		HashSet<int> known = array.Select((ActivityView r) => r.Id).ToHashSet();
		return new ActivitiesView(activityState.Revision, clock().ToUnixTimeSeconds(), pvfActivityCatalog?.Fingerprint, (object)pvfActivityCatalog != null, 2019592799u, defaults.Where((ushort d) => !known.Contains(d)).ToArray(), snapshot.Ids, array);
	}

	public ActivityState Apply(ActivityChangeRequest request)
	{
		ActivityChange[] changes = request.Changes;
		if (changes != null)
		{
			int num = changes.Length;
			if (num >= 1 && num <= 300 && request.Changes.Select((ActivityChange c) => c.Id).Distinct().Count() == request.Changes.Length)
			{
				PvfActivityCatalog pvfActivityCatalog = catalog() ?? throw new InvalidOperationException("当前 PVF 活动目录不可用，无法修改活动。");
				long num2 = clock().ToUnixTimeSeconds();
				lock (gate)
				{
					ActivityState activityState = file.Read();
					Dictionary<int, ActivitySetting> dictionary = activityState.Activities.ToDictionary((ActivitySetting a) => a.Id);
					changes = request.Changes;
					foreach (ActivityChange activityChange in changes)
					{
						if (activityChange.Id == 877 && activityChange.Action is "on" or "schedule")
							throw new ArgumentException("活动 877 会导致 NPC 商店图标空白，已禁止开启。");
						if ((object)pvfActivityCatalog.Find(activityChange.Id) == null)
						{
							throw new ArgumentException($"活动 {activityChange.Id} 不在当前 PVF 活动表。");
						}
						dictionary.TryGetValue(activityChange.Id, out var value);
						if ((value?.Revision ?? 0) != activityChange.ExpectedRevision)
						{
							throw new InvalidOperationException($"活动 {activityChange.Id} 已被修改，请重新读取后再操作。");
						}
						ActivitySetting activitySetting = value ?? new ActivitySetting(activityChange.Id, "default", null, null, null, Calendar: true, 0, num2);
						ActivitySetting activitySetting2 = activityChange.Action switch
						{
							"on" => activitySetting with
							{
								Mode = "on",
								StartsAt = num2,
								EndsAt = null
							}, 
							"off" => activitySetting with
							{
								Mode = "off",
								StartsAt = null,
								EndsAt = null
							}, 
							"schedule" => Schedule(activitySetting, activityChange, num2), 
							"display" => activitySetting with
							{
								Title = (string.IsNullOrEmpty(activityChange.Title) ? null : activityChange.Title),
								Calendar = (activityChange.Calendar ?? activitySetting.Calendar)
							}, 
							"reset" => null, 
							_ => throw new ArgumentException("未知的活动操作。"), 
						};
						if ((object)activitySetting2 == null)
						{
							dictionary.Remove(activityChange.Id);
							continue;
						}
						ValidateTitle(activitySetting2.Title);
						dictionary[activityChange.Id] = activitySetting2 with
						{
							Revision = activitySetting.Revision + 1,
							UpdatedAt = num2
						};
					}
					ActivityState activityState2 = file.Save(activityState with
					{
						Activities = dictionary.Values.OrderBy((ActivitySetting a) => a.Id).ToArray()
					});
					Volatile.Write(ref current, activityState2);
					return activityState2;
				}
			}
		}
		throw new ArgumentException("每次修改 1–300 个不重复的活动。");
	}

	private static ActivitySetting Schedule(ActivitySetting basis, ActivityChange change, long now)
	{
		long? startsAt = change.StartsAt;
		if (startsAt.HasValue)
		{
			long valueOrDefault = startsAt.GetValueOrDefault();
			startsAt = change.EndsAt;
			if (startsAt.HasValue)
			{
				long valueOrDefault2 = startsAt.GetValueOrDefault();
				if (valueOrDefault >= 0 && valueOrDefault2 > valueOrDefault && valueOrDefault2 <= uint.MaxValue)
				{
					if (valueOrDefault2 <= now)
					{
						throw new ArgumentException("结束时间已过，定时不会生效。");
					}
					return basis with
					{
						Mode = "scheduled",
						StartsAt = valueOrDefault,
						EndsAt = valueOrDefault2
					};
				}
			}
		}
		throw new ArgumentException("请填写有效的开始和结束时间，结束需晚于开始。");
	}
}
