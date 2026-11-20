// DnfServer.Host entry point.
// Starts the channel selector (7001) and the game server (channel ports).
// Accounts live in SQLite; one Mid = one account, created on first sight.

using System.Net;
using System.Text;
using DnfServer.Game;
using DnfServer.Game.Dungeon;
using DnfServer.Host;
using DnfServer.Infrastructure;
using DnfServer.Protocol;

// GBK (code page 936) is not in .NET's default encoding set.
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

string gameIp = "127.0.0.1";
int selectorPort = 7001;
uint groupId = 1;
string dbPath = Path.Combine("Data", "dnf.db");
// Protocol branch: "378" (default, DNF100 37.8 client) or "s4"
// (DNF.exe V34.1.6.0). The branches share accounts/characters/town
// rooms; only the opcode set, cipher and town-entry sequence differ.
string protocol = "378";
// S4 only: --s4-encrypt-replies encrypts every S2C reply body
// (S4Cipher.Encrypt, zero-padded to the block multiple) before
// framing. Default off = plaintext S2C. Whether the real S4 client
// requires encrypted S2C is UNVERIFIED -- turn this on only if the
// real client rejects plaintext replies.
bool s4EncryptReplies = false;

for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--game-ip" && i + 1 < args.Length)
        gameIp = args[++i];
    else if (args[i] == "--port" && i + 1 < args.Length)
        selectorPort = int.Parse(args[++i]);
    else if (args[i] == "--group" && i + 1 < args.Length)
        groupId = uint.Parse(args[++i]);
    else if (args[i] == "--db" && i + 1 < args.Length)
        dbPath = args[++i];
    else if (args[i] == "--protocol" && i + 1 < args.Length)
        protocol = args[++i];
    else if (args[i] == "--s4-encrypt-replies")
        s4EncryptReplies = true;
}
if (protocol != "378" && protocol != "s4")
    throw new ArgumentException("--protocol must be 378 or s4.", nameof(args));

Console.WriteLine($"DnfServer (clean-room rewrite) starting. protocol={protocol} gameIp={gameIp} selectorPort={selectorPort} group={groupId} db={dbPath} s4EncryptReplies={s4EncryptReplies}");

// S4 abyss: override the placeholder epic-drop chance from the
// DNF_ABYSS_EPIC_CHANCE env var (0..1) for tests/calibration.
// Default is AbyssDungeon.EpicDropChanceDefault (0.10).
string? abyssChance = Environment.GetEnvironmentVariable("DNF_ABYSS_EPIC_CHANCE");
if (abyssChance != null && double.TryParse(abyssChance, out double chance) && chance >= 0 && chance <= 1)
{
    AbyssDungeon.EpicDropChance = chance;
    Console.WriteLine($"Abyss epic drop chance overridden to {chance} (DNF_ABYSS_EPIC_CHANCE).");
}

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dbPath))!);
var accounts = new AccountStore(dbPath);
var characters = new CharacterStore(dbPath);
var quests = new QuestStore(dbPath);
var skills = new SkillStore(dbPath);
var subProfs = new SubProfessionStore(dbPath);
var shop = new CashShopStore(dbPath);
var guilds = new GuildStore(dbPath);
var rooms = new TownRoomRegistry();

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var selector = new ChannelSelectorServer(IPAddress.Any, selectorPort, groupId, gameIp);
var gamePorts = ChannelCatalog.Channels.Select(c => c.Port).ToArray();
var game = new GameServer(gamePorts, accounts, characters, quests, skills, subProfs, rooms, shop, guilds, gameIp, s4Mode: protocol == "s4", s4EncryptReplies: s4EncryptReplies);

var selectorTask = selector.RunAsync(cts.Token);
var gameTask = game.RunAsync(cts.Token);
await Task.WhenAll(selectorTask, gameTask);
Console.WriteLine("DnfServer stopped.");
