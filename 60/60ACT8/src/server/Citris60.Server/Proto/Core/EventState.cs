namespace Citris60.Server;

/// <summary>
/// 活动状态条目（对应 C++ event_state.h EventState）。
/// </summary>
public struct EventState
{
    public ushort Id = 0;
    public int Parameter1 = -1;
    public ushort Parameter2 = 0;

    public EventState()
    {
    }

    public EventState(ushort id, int parameter1 = -1, ushort parameter2 = 0)
    {
        Id = id;
        Parameter1 = parameter1;
        Parameter2 = parameter2;
    }
}

/// <summary>
/// 活动状态包查询与构建辅助函数（对应 C++ event_state.h）。
/// </summary>
public static class EventStateHelpers
{
    public static bool EventStateContains(byte[] body, ushort id) =>
        body is not null && EventStateContains(body.AsSpan(), id);

    public static bool EventStateContains(ReadOnlySpan<byte> body, ushort id)
    {
        if (body.Length < 3)
            return false;

        int count = BinaryHelpers.RdU16(body);
        if (count > (body.Length - 3) / 2)
            return false;

        for (int i = 0; i < count; i++)
        {
            if (BinaryHelpers.RdU16(body.Slice(2 + i * 2, 2)) == id)
                return true;
        }

        return false;
    }

    public static bool HasPartyEventExperienceField(byte[] body) =>
        body is not null && HasPartyEventExperienceField(body.AsSpan());

    public static bool HasPartyEventExperienceField(ReadOnlySpan<byte> body) =>
        EventStateContains(body, 52) ||
        EventStateContains(body, 53) ||
        EventStateContains(body, 54) ||
        EventStateContains(body, 75);

    public static bool BuildEventState(IReadOnlyList<EventState> events, out byte[] result)
    {
        result = [];
        if (events is null || events.Count > ushort.MaxValue)
            return false;

        var body = new ByteBuffer(3 + events.Count * 8);
        body.U16((ushort)events.Count);

        uint extra = 0;
        ushort previous = 0;
        for (int i = 0; i < events.Count; i++)
        {
            EventState ev = events[i];
            if (ev.Id == 0 || ev.Id <= previous || ev.Id == 9 || ev.Parameter1 < -1 || ev.Parameter1 > ushort.MaxValue)
                return false;

            previous = ev.Id;
            body.U16(ev.Id);
            if (ev.Parameter1 >= 0)
                extra++;
        }

        if (extra > byte.MaxValue)
            return false;

        body.U8((byte)extra);
        for (int i = 0; i < events.Count; i++)
        {
            EventState ev = events[i];
            if (ev.Parameter1 >= 0)
            {
                body.U16(ev.Id);
                body.U16((ushort)ev.Parameter1);
                body.U16(ev.Parameter2);
            }
        }

        result = body.Raw();
        return true;
    }
}
