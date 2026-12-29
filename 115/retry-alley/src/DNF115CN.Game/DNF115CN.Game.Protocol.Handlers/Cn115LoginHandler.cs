using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Accounts;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence.Model;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115LoginHandler(AccountService accounts, byte[] secret, IProtocolLog log, TimeProvider? clock = null, Cn115BootstrapFlow? bootstrap = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length <= 13 || (frame.Length - 13) % 8 != 0)
		{
			return;
		}
        if (connection.NativeLogin != null)
        {
            var native = connection.NativeLogin();
            if (native == null) { log.Write(ProtocolLogLevel.Warn, "LOGIN", "Native process authentication rejected", connection.ConnectionId); return; }
            connection.Session.Authenticate(native.AccountId, native.AccountName, native.Token);
            log.Write(ProtocolLogLevel.Info, "LOGIN", "Native local process authenticated", connection.ConnectionId);
            if (bootstrap != null) await bootstrap.SendAsync(connection, ct).ConfigureAwait(false);
            return;
        }
		int num = secret.Length;
		if ((num < 32 || num > 64) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "LOGIN", "Local JWT verifier is not configured; no account accepted", connection.ConnectionId);
			return;
		}
		try
		{
			LoginRequestCn115.Prefix prefix = LoginRequestCn115.Parse(Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false));
			if (!LocalLoginJwt.TryRead(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(prefix.PlatformData), secret, (clock ?? TimeProvider.System).GetUtcNow(), out LocalLoginJwt.Credentials credentials))
			{
				log.Write(ProtocolLogLevel.Warn, "LOGIN", "Local JWT validation failed; no account accepted", connection.ConnectionId);
				return;
			}
			LoginAttempt loginAttempt = accounts.Login(credentials.Account, credentials.Password);
			LoginSessionRecord session = loginAttempt.Session;
			if ((object)session == null)
			{
				log.Write(ProtocolLogLevel.Warn, "LOGIN", $"Local account verification failed: {loginAttempt.Outcome}", connection.ConnectionId);
				return;
			}
			connection.Session.Authenticate(session.AccountId, session.AccountName, session.Token);
			log.Write(ProtocolLogLevel.Info, "LOGIN", "Local account authenticated", connection.ConnectionId);
			if (bootstrap != null)
			{
				await bootstrap.SendAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is DecoderFallbackException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "LOGIN", "Malformed local login request; no account accepted", connection.ConnectionId);
		}
	}
}
