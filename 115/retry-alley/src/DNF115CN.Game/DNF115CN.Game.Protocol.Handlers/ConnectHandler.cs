using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence.Model;
using DNF115CN.Protocol;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class ConnectHandler(ChannelServices services) : IChannelMessageHandler
{
	public int MessageNo => 11;

	public async Task HandleAsync(ChannelConnectionState connection, ChannelFrame frame, CancellationToken ct)
	{
		VerifyToken(connection, frame.Body);
		byte[] array = services.Keys.Current().BuildSeed();
		byte[] array2 = new byte[36];
		array.CopyTo(array2, 4);
		await services.Reply.SendAsync(connection, frame, 12, array2, "CONNECT_ACK seed=" + Encoding.ASCII.GetString(array, 0, 14), ct).ConfigureAwait(continueOnCapturedContext: false);
		if (services.Options.PushScriptOnConnect && !connection.ScriptSent)
		{
			// 客户端不一定每次都会发 msg9 来要脚本；没拿到脚本就没有军团/攻坚等分组。
			// 连接一建立就把脚本先推下去，客户端随后处理 msg17 时已经有分组数据。
			await GetScriptHandler.SendAsync(services, connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private void VerifyToken(ChannelConnectionState connection, byte[] body)
	{
		if (body.Length < 32)
		{
			services.Log.Write(ProtocolLogLevel.Info, "LOGIN-VERIFY", $"CONNECT body 只有 {body.Length}B，不含 32 字节 token；本次无法按 token 关联账号", connection.ConnectionId);
			return;
		}
		string text = Encoding.ASCII.GetString(body, 0, 32);
		bool flag = text.All(Uri.IsHexDigit);
		string text2 = (flag ? text.ToLowerInvariant() : Hex.Of(body.AsSpan(0, 32)).ToLowerInvariant());
		LoginSessionRecord loginSessionRecord = services.Accounts.FindSession(text2);
		if ((object)loginSessionRecord == null)
		{
			services.Log.Write(ProtocolLogLevel.Warn, "LOGIN-VERIFY", $"token={text2} 未匹配到任何登录会话（{(flag ? "ASCII" : "二进制")}），body 其余 {body.Length - 32}B 见转储", connection.ConnectionId);
		}
		else
		{
			services.Accounts.MarkChannelSeen(text2, DateTimeOffset.Now);
			connection.Session.Authenticate(loginSessionRecord.AccountId, loginSessionRecord.AccountName, text2);
			services.Log.Write(ProtocolLogLevel.Info, "LOGIN-VERIFY", $"OK 账号={loginSessionRecord.AccountName} token 与登录会话一致（签发于 {loginSessionRecord.IssuedAt:HH:mm:ss}）", connection.ConnectionId);
		}
	}
}
