using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115NameCheckHandler(ICharacterStore store, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private const ushort DuplicateNameStatus = 24;

	public byte Category => 1;

	public ushort OpCode => 684;

	internal static string DecodeName(byte[] name)
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		Encoding encoding = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
		string text = encoding.GetString(name);
		if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl) || !((ReadOnlySpan<byte>)encoding.GetBytes(text).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)name))
		{
			throw new InvalidDataException("Invalid character name encoding");
		}
		return text;
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		var stamp = connection.Session.ReadIdentity();
		if (stamp.Account == null || (stamp.State != SessionState.RosterReady &&
			(stamp.State != SessionState.CharacterSelected || stamp.Character == null || connection.QuestAdventure != null ||
			connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))))
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		connection.CheckedCharacterName = null;
		try
		{
			byte[] name = CharacterNameCn115.ParseCheck(Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false));
			bool exists = store.NameExists(DecodeName(name));
			byte[] array = new byte[16]
			{
				(!exists) ? ((byte)1) : ((byte)0),
				0,
				0,
				0,
				0,
				0,
				0,
				0,
				0,
				0,
				0,
				0,
				0,
				0,
				0,
				0
			};
			if (exists)
			{
				BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), DuplicateNameStatus);
			}
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 684, Cn115PacketCipher.Transform(cn115KeyMaterial, 684, array, encrypt: true)), "CN115 name check result", ct).ConfigureAwait(continueOnCapturedContext: false);
			if (!exists && options.CreationEnabled && stamp.State == SessionState.RosterReady && connection.Session.ReadIdentity() == stamp)
			{
				connection.CheckedCharacterName = name;
			}
		}
		catch (Exception ex) when ((ex is ArgumentException || ex is InvalidDataException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "CREATE", "Invalid name-check request; no reply", connection.ConnectionId);
		}
	}
}
