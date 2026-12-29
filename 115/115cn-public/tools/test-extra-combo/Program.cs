using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

// Offline handler integration only. There is no game process or network listener.
var file = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"), "test.db");
var db = new SqliteConnectionFactory(file);
new SqliteBootstrapStore(db).Migrate();
Cn110SkillWireReplayR139.Configure(db);
Cn110SkillAtomicReplayR140.Configure(db);
var account = new SqliteAccountStore(db).CreateAccount("ComboTest", Guid.NewGuid().ToString("N"),
    Guid.NewGuid().ToString("N"), 100000)!.AccountId;
var characters = new SqliteCharacterStore(db);
var player = characters.Create(account, "Combo", "Combo"u8.ToArray(), 0, 1, 24).Character!;
var rules = new ushort[] { 20, 46, 97, 98, 452, 453, 460 }.Select(id => new PvfSkillCatalog.Skill(
    id, [1], 1, 1, 1, [0, 1], [], [1], [], [], id == 98, false, [])).ToArray();
var catalog = new PvfSkillCatalog(JsonSerializer.SerializeToElement(new
{
    Schema = 2, SpTotals = Enumerable.Repeat(10, 116),
    Professions = Enumerable.Range(0, 18).Select(job => new PvfSkillCatalog.Profession(
        (byte)job, "swordman", "test", [0, 1], 1, [[], [], [], [], [], []], [], job == 0 ? rules : []))
}));
var store = new SqliteSkillStore(db);
Cn115Skills Open() => new(store, catalog, characters, new Cn115BootstrapOptions());
var model = Open();
var sink = new Sink();
model.EnableNativeCombos(sink);
var session = new LogicalSession("synthetic");
session.Authenticate(account, "ComboTest", Guid.NewGuid().ToString("N"));
if (!session.TryAdvance(SessionState.RosterReady) || !session.SelectCharacter(player.Id)) throw new Exception();
var keys = RandomNumberGenerator.GetBytes(334);
var connection = new GameConnectionState(1, 0, sink, session)
{
    LocalPeer = true, PeerAddress = IPAddress.Loopback.MapToIPv6(), Cn115KeyMaterial = keys,
    SkillSlotSequence = 0, SkillSlotsReadyCharacter = player.Id
};
var chat = new Cn115ChatHandler(characters, sink) { NativeCombos = model };
var handler = new Cn115SkillPreferencesHandler(2347, characters, model, sink);
void Check(bool pass, string test)
{
    if (!pass) throw new InvalidOperationException(test);
    Console.WriteLine("PASS " + test);
}
SkillPageRecord Page() => new(new ushort[] {452, 46, 20, 98, 999}.Select((id,i) =>
    new LearnedSkillRecord((byte)i, id, 1)).ToArray(), new byte[21], new byte[40], 0);
store.Change(account, player.Id, _ => [Page(), Page()], p => p);
SkillPageRecord[] Saved() => store.Saved(account, player.Id)!;
byte[] Context(ushort a, ushort b)
{
    var context = new byte[14];
    context[0] = 3;
    context[13] = 7;
    context.AsSpan(2,8).Fill(255);
    BinaryPrimitives.WriteUInt16LittleEndian(context.AsSpan(2), a);
    BinaryPrimitives.WriteUInt16LittleEndian(context.AsSpan(4), b);
    return context;
}
ushort sequence = 0;
async Task Send(IGameMessageHandler target, byte[] plain)
{
    var frame = new byte[13 + plain.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(11), ++sequence);
    Cn115PacketCipher.Transform(keys,target.OpCode,plain,true).CopyTo(frame,13);
    if(!Cn115PacketCipher.Transform(keys,target.OpCode,frame.AsSpan(13),false).SequenceEqual(plain))
        throw new InvalidDataException("Handler fixture is not reversible");
    sink.Packets.Clear();
    await target.HandleAsync(connection, frame, default);
}
Task Save(byte[] context) => Send(handler, [0, ..context, 0]);
Task Say(string text)
{
    var raw = CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetBytes(text);
    var payload = new byte[(11+raw.Length+15)/16*16];
    payload[0] = 3;
    BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(7),raw.Length);
    raw.CopyTo(payload,11);
    return Send(chat,payload);
}
bool Restored(byte[] context) => sink.Packets.TryGetValue(2758, out var frame) &&
    Cn115PacketCipher.Transform(keys,2758,frame.AsSpan(16),false).AsSpan(0,28)
        .SequenceEqual(SkillPreferencesCn115.Presets(context,context));
var a = Context(46,20);
var b = Context(20,46);
await Say("#cs 2");
Check(Saved().All(p => p.NativeComboSlots == null), "empty context not saved");
await Save(a);
Check(Saved().All(p => p.Preset!.SequenceEqual(a)), "C2347 preserves both opaque contexts");
await Say("#存连招 2");
Check(sink.Packets.ContainsKey(17) && sink.Packets.ContainsKey(12) && !sink.Packets.ContainsKey(2758)
    && Saved().All(p => p.NativeComboSlots![2].SequenceEqual(a)), "C17 save, private reply, no switch");
await Save(b);
await Say("#CS 9");
await Say("#c 2");
Check(Restored(a), "N2758 native context restored on both pages");
db.ClearPool();
var reopened = Open();
reopened.EnableNativeCombos(sink);
sink.Packets.Clear();
await reopened.RestorePresetAsync(connection, player, default, reopened.ReadReadOnly(player));
Check(Restored(a), "reopen preserves selected context");
var plain = Open();
await plain.RestorePresetAsync(connection, player, default, plain.ReadReadOnly(player));
Check(Restored(b), "disabled bridge uses unmodified native preset");
connection.LocalPeer = false;
await reopened.RestorePresetAsync(connection, player, default, reopened.ReadReadOnly(player));
Check(Restored(b), "nonlocal connection uses unmodified native preset");
connection.LocalPeer = true;
await Say("#c 3");
Check(!sink.Packets.ContainsKey(2758) && Saved().All(p => p.NativeComboSelection == 2), "unsupported mapping refused");
await Say("/连招 1");
Check(Restored(b), "native return slot");
await Say("#c 9");
Check(Restored(b), "ninth slot");
foreach (var id in new ushort[]{ushort.MaxValue, 97, 98, 452, 453})
{
    await Save(Context(46,id));
    await Say("#cs 2");
    Check(Saved().All(p=>p.NativeComboSlots![2].SequenceEqual(a)), "invalid chain does not replace slot");
}
Check(Saved().All(p=>p.Skills.Any(s=>s.Id==999)), "dormant skill retained");
Check(sink.Trace.Any(t=>t.Contains("C2347 saved")) && sink.Trace.Any(t=>t.Contains("N2758 sent")), "safe trace markers");
db.ClearPool();

sealed class Sink : IPacketSink, IProtocolLog
{
    public Dictionary<ushort,byte[]> Packets { get; } = [];
    public List<string> Trace { get; } = [];
    public Task SendAsync(ReadOnlyMemory<byte> frame,string description,CancellationToken ct)
    {
        Packets[BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..])] = frame.ToArray();
        return Task.CompletedTask;
    }
    public void Dump(long id,string direction,string protocol,string description,ReadOnlySpan<byte> data) {}
    public void Write(ProtocolLogLevel level,string tag,string message,long? connectionId=null)
    {
        if (tag == "COMBO") Trace.Add(message);
        if (level == ProtocolLogLevel.Warn && tag == "SKILLS") Console.WriteLine(message);
    }
}
