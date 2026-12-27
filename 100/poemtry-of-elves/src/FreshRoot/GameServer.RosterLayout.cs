using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
	// C2S op295 ROSTER_LAYOUT_UPDATE：mode0 12B [0][dir][srcArea][U32 src][dstArea][U32 dst]；mode1 11B [1][srcArea][U32 src][dstArea][U32 dst]。
	// ACK 成功 [1]，失败 [0,0,0]。更新后不回发 N2，保持客户端当前 N2 行索引映射。
	private async Task HandleRosterLayoutAsync(Stream stream, GameSession s, byte[] body)
	{
		string hex = Convert.ToHexString(body), error = "";
		bool ok = false;
		try
		{
			if (!s.Authed || s.Account == null || s.Selected != null) throw new InvalidOperationException("not-in-character-list");
			if (s.Roster.Count == 0) s.Roster = CharStore.OrderRoster(_store.ListCharacters(s.Account));
			if (body.Length == 0 || body[0] > 1 || body.Length != (body[0] == 0 ? 12 : 11)) throw new InvalidDataException("bad-shape");
			int at = 1;
			byte mode = body[0], direction = 0;
			if (mode == 0) direction = body[at++];
			byte sourceArea = body[at++];
			uint sourceIndex = BitConverter.ToUInt32(body, at);
			at += 4;
			byte destinationArea = body[at++];
			uint destinationIndex = BitConverter.ToUInt32(body, at);
			if (direction > 1 || sourceArea > 1 || destinationArea > 1
				|| (sourceArea == 0 ? sourceIndex >= 100 : sourceIndex is 0 or > 255)
				|| (destinationArea == 0 ? destinationIndex >= 100 : destinationIndex is 0 or > 255))
				throw new InvalidDataException("field-range");
			var result = _store.ApplyRosterLayout(s.Roster, mode, direction, sourceArea, sourceIndex, destinationArea, destinationIndex);
			if (result.Rows == null) throw new InvalidDataException(result.Error);
			for (int i = 0; i < s.Roster.Count; i++) s.Roster[i] = result.Rows[i];
			ok = true;
			var ordered = CharStore.OrderRoster(s.Roster);
			_log.Write($"DIAG roster-layout-ok account={s.Account} mode={mode} dir={direction} src={sourceArea}:{sourceIndex} dst={destinationArea}:{destinationIndex} order=[{string.Join(",", ordered.Select(r => r.Id))}] showcase=[{string.Join(",", ordered.Select(r => CharStore.GetRosterShowcase(r)))}] body={hex}");
		}
		catch (Exception ex)
		{
			error = ex.Message;
		}
		await SendAsync(stream, s, 1, 295, ok ? new byte[] { 1 } : new byte[] { 0, 0, 0 }, ok ? "roster-layout-ack295" : "roster-layout-reject295");
		if (!ok) _log.Write($"DIAG roster-layout-reject account={s.Account} body={hex} reason={error}");
	}
}
