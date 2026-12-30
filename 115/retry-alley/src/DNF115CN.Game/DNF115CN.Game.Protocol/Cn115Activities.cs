#nullable enable annotations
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

	private readonly HashSet<ushort> channelOpenEvents;

	private readonly Func<DateTimeOffset> clock;

	private readonly Func<int, bool>? ready;

	private readonly uint color;

	private readonly object gate = new object();

	private readonly ConditionalWeakTable<GameConnectionState, Delivery> deliveries = new ConditionalWeakTable<GameConnectionState, Delivery>();

	private ActivityState current;

	private Snapshot? cached;

	public IReadOnlyList<ushort> Defaults => defaults;

	public PvfActivityCatalog? Catalog => catalog();

    // Preserve the authored catalog for inspection. All decisions read the same projection.
    private readonly Cn115LocalActivityCalendar? calendar;
    private readonly Func<PvfPassEvents?>? originalSeasons;
    public Cn115LocalActivityCalendar.Projection? EffectiveWindow(int id)
        => Window(catalog()?.FindCn(id));

    public Cn115LocalActivityCalendar.Projection? EffectiveArcadeSeason(int id)
    {
        var currentCatalog=catalog();
        return ArcadeSeason(currentCatalog,currentCatalog?.FindCn(id));
    }

    private Cn115LocalActivityCalendar.Projection? ArcadeSeason(PvfActivityCatalog? currentCatalog,PvfActivityCatalog.Activity? row)
        => string.Equals(currentCatalog?.Fingerprint,Cn115LocalActivityCalendar.Baseline,StringComparison.OrdinalIgnoreCase)
            ? calendar?.ResolveArcadeSeason(row) : null;

    private Cn115LocalActivityCalendar.Projection? Window(PvfActivityCatalog.Activity? row)
    {
        if (calendar==null || row==null || !PvfActivityCatalog.IsCnRuntimeRegion(row.Region)) return null;
        if (Cn115LocalActivityCalendar.IsSeason(row.Id))
        {
            var season=originalSeasons?.Invoke()?.Find(row.Id);
            return season==null ? null : calendar.Resolve(season.SeasonStart.ToUnixTimeSeconds(),season.SeasonEnd.ToUnixTimeSeconds(),false);
        }
        if (!Cn115LocalActivityCalendar.Supported(row.Id) ||
            row.PeriodStartsAt is not long start || row.PeriodEndsAt is not long end || end<=start) return null;
        if(Cn115LocalActivityCalendar.RegistryWindow(row.Id))return calendar.ResolveRegistry(row.Id,start,end);
        return calendar.Resolve(start,end,Cn115LocalActivityCalendar.Inclusive(row.Id));
    }

	public Cn115Activities(string databasePath, IEnumerable<ushort> defaults, Func<PvfActivityCatalog?> catalog, Func<DateTimeOffset>? clock = null, uint color = 0u, IEnumerable<ushort>? channelOpenEvents = null, Func<int, bool>? ready = null, Cn115LocalActivityCalendar? calendar = null, Func<PvfPassEvents?>? originalSeasons = null)
	{
		this.defaults = defaults.Distinct().Order().ToArray();
		this.channelOpenEvents = new HashSet<ushort>(channelOpenEvents ?? Array.Empty<ushort>());
		this.ready = ready;
        this.calendar = calendar;
        this.originalSeasons=originalSeasons;
		this.color = color;
		this.catalog = catalog;
		this.clock = clock ?? ((Func<DateTimeOffset>)(() => DateTimeOffset.UtcNow));
		file = new AtomicJsonSettings<ActivityState>(databasePath + ".activities.json", () => new ActivityState(Guid.Empty, Array.Empty<ActivitySetting>()), (ActivityState s) => s.Revision, (ActivityState s, Guid revision) => s with
		{
			Revision = revision
		}, delegate(ActivityState s)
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

	// Reward decisions cannot use the advertisement fallback: a missing authored row is not an admin disable.
	public bool? InaeBoostUpEnabledAt(DateTimeOffset at)
	{
		const ushort id = Cn115PassActivities.BoostUpPass;
		ActivityState state = Volatile.Read(in current);
		ActivitySetting? setting = state.Activities.FirstOrDefault(activity => activity.Id == id);
		long now = at.ToUnixTimeSeconds();
		if (setting?.Mode == "off" || ((setting?.Mode ?? "default") == "default" && !defaults.Contains(id))
			|| (setting is { Mode: "scheduled", StartsAt: long begins, EndsAt: long ends } && (now < begins || now >= ends)))
		{
			return false;
		}
		if (ready?.Invoke(id) == false || catalog()?.FindCn(id) is not { PeriodStartsAt: long start, PeriodEndsAt: long end } row
			|| string.IsNullOrWhiteSpace(row.Path) || end < start)
		{
			return null;
		}
		return Window(row)?.Contains(now) ?? (now >= start && now <= end);
	}

	private Snapshot Build(ActivityState state, long now)
	{
		Dictionary<int, ActivitySetting> dictionary = state.Activities.ToDictionary((ActivitySetting a) => a.Id);
		PvfActivityCatalog pvfActivityCatalog = null;
		List<ActiveEventCn115> list = new List<ActiveEventCn115>();
        var localBoundaries = new List<long>();
		foreach (int item in ((IEnumerable<ushort>)defaults).Select((Func<ushort, int>)((ushort d) => d)).Concat(dictionary.Keys).Distinct()
			.Order())
		{
			if (!HasCnRuntimeSource(item, ref pvfActivityCatalog))
			{
				continue;
			}
			if (ready != null && !ready(item))
			{
				continue;
			}
			dictionary.TryGetValue(item, out var value);
            var window = Window(pvfActivityCatalog?.FindCn(item));
            if (calendar!=null && Cn115LocalActivityCalendar.IsSeason(item) && window==null) continue;
            if (window != null)
            {
                localBoundaries.Add(window.Start);
                localBoundaries.Add(window.ExpiresAt);
                if (!window.Contains(now)) continue;
            }
			switch (value?.Mode ?? "default")
			{
			case "default":
				if (defaults.Contains((ushort)item) && (PassWindowEvents.Contains(item) ? Advertised(item, ref pvfActivityCatalog, now) : channelOpenEvents.Contains((ushort)item) || Advertised(item, ref pvfActivityCatalog, now)))
				{
					list.Add(new ActiveEventCn115((ushort)item, color, Array.Empty<byte>(), Array.Empty<byte>()));
				}
				break;
			case "on":
				if ((object)pvfActivityCatalog == null)
				{
					pvfActivityCatalog = catalog();
				}
				if (PassWindowEvents.Contains(item) && !Advertised(item, ref pvfActivityCatalog, now))
				{
					break;
				}
				list.Add(new ActiveEventCn115((ushort)item, color, Array.Empty<byte>(), Array.Empty<byte>(), Details(pvfActivityCatalog?.Find(item), value, window?.Start ?? value.StartsAt.Value, window?.End ?? 2019592799L)));
				break;
			case "scheduled":
				if (value.StartsAt <= now && now < value.EndsAt && (!PassWindowEvents.Contains(item) || Advertised(item, ref pvfActivityCatalog, now)))
				{
					if ((object)pvfActivityCatalog == null)
					{
						pvfActivityCatalog = catalog();
					}
					list.Add(new ActiveEventCn115((ushort)item, color, Array.Empty<byte>(), Array.Empty<byte>(), Details(pvfActivityCatalog?.Find(item), value, Math.Max(value.StartsAt.Value,window?.Start ?? long.MinValue), Math.Min(value.EndsAt.Value,window?.End ?? long.MaxValue))));
				}
				break;
			}
		}
		List<long> boundaries = state.Activities.Where((ActivitySetting a) => a.Mode == "scheduled").SelectMany((ActivitySetting a) => new long[2]
		{
			a.StartsAt.Value,
			a.EndsAt.Value
		}).ToList();
		if ((object)pvfActivityCatalog == null && (defaults.Any(id => PassWindowEvents.Contains(id)) || dictionary.Keys.Any(id => PassWindowEvents.Contains(id))))
		{
			pvfActivityCatalog = catalog();
		}
		boundaries.AddRange(localBoundaries);
		foreach (int id in defaults.Select(id => (int)id).Concat(dictionary.Keys).Distinct().Where(id => PassWindowEvents.Contains(id)))
		{
			PvfActivityCatalog.Activity? activity = pvfActivityCatalog?.Find(id);
			if (Window(activity)==null && activity?.PeriodStartsAt is long start && activity.PeriodEndsAt is long end)
			{
				boundaries.Add(start);
				boundaries.Add(end == long.MaxValue ? end : end + 1);
			}
		}
		long validFrom = boundaries.Where((long b) => b <= now).DefaultIfEmpty(long.MinValue).Max();
		long validUntil = boundaries.Where((long b) => b > now).DefaultIfEmpty(long.MaxValue).Min();
		byte[] array = ActiveEventsCn115.BuildDetailed(list);
		return new Snapshot(state.Revision, list.Select((ActiveEventCn115 e) => e.Id).ToArray(), list.ToArray(), array, Convert.ToHexString(SHA256.HashData(array)), validFrom, validUntil);
	}

	/// <summary>
	/// bootstrap 默认项里有一批 id 在当前 PVF 没有注册（list/event.lst 229 条里查不到）：
	/// 既没有 [ui file]/窗口，也没有任何脚本段，客户端只能渲染成一个空面板
	/// （这就是「活动列表里点开是空格子」的来源）。
	/// 这里只放行两类：①目录里有该 id 的 PVF 行；②三个**固定路径旧版脚本**（313/331/387）——
	/// 它们的 .evt 路径写死在 PvfActivityEventScripts 里，不依赖 list/event.lst。
	/// 目录不可用（catalogReady=false）时一律放行：宁可多一条，也不能在 PVF 装载失败时把活动列表清空。
	/// </summary>
	private static readonly int[] LegacyScriptDefaults = new int[2] { 313, 387 };

	private static readonly HashSet<int> PassWindowEvents = new HashSet<int>
	{
		Cn115PassActivities.Breaker,
		Cn115PassActivities.AtInfighter,
		Cn115PassActivities.BoostUpPass,
		Cn115PassActivities.SnowMageSurfer
	};

	private bool Advertised(int id, ref PvfActivityCatalog catalog, long now)
	{
		if (Array.IndexOf(LegacyScriptDefaults, id) >= 0)
		{
			return true;
		}
		PvfActivityCatalog pvfActivityCatalog = catalog ?? (catalog = this.catalog());
		if (pvfActivityCatalog == null)
		{
			return false;
		}
		PvfActivityCatalog.Activity? activity = pvfActivityCatalog.FindCn(id);
		if (activity == null)
		{
			return false;
		}
		if (Window(activity) is { } window) return window.Contains(now);
		if (PassWindowEvents.Contains(id) && activity.PeriodStartsAt.HasValue && activity.PeriodEndsAt.HasValue)
		{
			if (now < activity.PeriodStartsAt.Value || now > activity.PeriodEndsAt.Value)
			{
				return false;
			}
		}
		return true;
	}

	private bool HasCnRuntimeSource(int id, ref PvfActivityCatalog? resolvedCatalog)
	{
		PvfActivityCatalog? available = resolvedCatalog ?? (resolvedCatalog = catalog());
		PvfActivityCatalog.Activity? activity = available?.Find(id);
		if (activity is not null)
		{
			return PvfActivityCatalog.IsCnRuntimeRegion(activity.Region);
		}
		return LegacyScriptDefaults.Contains(id) || channelOpenEvents.Contains((ushort)id);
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
		var instant = clock();
		Snapshot snapshot = Current(instant);
		Dictionary<int, ActivitySetting> settings = activityState.Activities.ToDictionary((ActivitySetting a) => a.Id);
		Dictionary<int, ActiveEventCn115> sent = ((IEnumerable<ActiveEventCn115>)snapshot.Entries).ToDictionary((Func<ActiveEventCn115, int>)((ActiveEventCn115 e) => e.Id));
		ActivityView[] array = (pvfActivityCatalog?.Activities ?? Array.Empty<PvfActivityCatalog.Activity>()).Select(delegate(PvfActivityCatalog.Activity a)
		{
			settings.TryGetValue(a.Id, out var value);
			sent.TryGetValue(a.Id, out var value2);
			string displayName = ((a.NameSource == "代号" && value != null && !string.IsNullOrWhiteSpace(value.Title)) ? value.Title : a.Name);
			var season=ArcadeSeason(pvfActivityCatalog,a);
			return new ActivityView(a.Id, displayName, a.NameSource, a.Hint, a.Code, a.Region, a.Path, a.Form, a.Category, a.Window, a.WindowSource, a.PeriodStartsAt, a.PeriodEndsAt, defaults.Contains((ushort)a.Id), value?.Mode ?? "default", value?.StartsAt, value?.EndsAt, value?.Title, value?.Calendar ?? true, value?.Revision ?? 0, value?.UpdatedAt, (object)value2 != null, (object)value2?.Details != null) { LocalWindow=Window(a), LocalSeason=season, InLocalSeason=season?.Contains(instant.ToUnixTimeSeconds()) };
		}).ToArray();
		HashSet<int> known = array.Select((ActivityView r) => r.Id).ToHashSet();
		return new ActivitiesView(activityState.Revision, instant.ToUnixTimeSeconds(), pvfActivityCatalog?.Fingerprint, (object)pvfActivityCatalog != null, 2019592799u, defaults.Where((ushort d) => !known.Contains(d)).ToArray(), snapshot.Ids, array);
	}

	public ActivityState Apply(ActivityChangeRequest request)
	{
		ActivityChange[] changes = request.Changes;
		if (changes != null)
		{
			int num = changes.Length;
			if (num >= 1 && num <= 300 && request.Changes.Select((ActivityChange c) => c.Id).Distinct().Count() == request.Changes.Length)
			{
				PvfActivityCatalog? pvfActivityCatalog = catalog();
				long num2 = clock().ToUnixTimeSeconds();
				lock (gate)
				{
					ActivityState activityState = file.Read();
					Dictionary<int, ActivitySetting> dictionary = activityState.Activities.ToDictionary((ActivitySetting a) => a.Id);
					changes = request.Changes;
					foreach (ActivityChange activityChange in changes)
					{
						PvfActivityCatalog.Activity? sourceActivity = pvfActivityCatalog?.Find(activityChange.Id);
						bool channelEntry = channelOpenEvents.Contains((ushort)activityChange.Id);
						if (activityChange.Id <= 0 || activityChange.Id > 10999
							|| (sourceActivity == null
								&& !channelOpenEvents.Contains((ushort)activityChange.Id)
								&& !LegacyScriptDefaults.Contains(activityChange.Id)))
						{
							throw new ArgumentException($"活动 {activityChange.Id} 未在当前 PVF 目录或已验证入口中注册。");
						}
						if (activityChange.Action is "on" or "schedule"
							&& !(sourceActivity is not null
								? PvfActivityCatalog.IsCnRuntimeRegion(sourceActivity.Region)
								: channelEntry || LegacyScriptDefaults.Contains(activityChange.Id)))
						{
							throw new ArgumentException($"活动 {activityChange.Id} 不是已确认的 CN PVF 活动，不能启用。");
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
