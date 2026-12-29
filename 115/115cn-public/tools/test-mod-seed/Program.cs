using DNF115CN.Game.Accounts;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

// One synthetic character only. Never write a pre-existing roster or print account data.
if (args is not ["--test-db", _, "--client", _, "--new-account"] and
    not ["--test-db", _, "--client", _, "--account-id", _])
    throw new ArgumentException("--test-db TEST.db --client CLIENT (--account-id ID | --new-account)");
var target = Path.GetFullPath(args[1]);
var dir = new DirectoryInfo(Path.GetDirectoryName(target)!);
while (dir != null && dir.Name != "mod-live-1230")
{
    if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
        throw new InvalidOperationException("Refusing linked directory");
    dir = dir.Parent;
}
bool create = args[4] == "--new-account";
if (dir == null || dir.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
    File.Exists(target) == create || !create && File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))
    throw new InvalidOperationException("Expected a local isolated mod-live-1230 test database");

using var source = await PvfContentSource.OpenAsync(Path.GetFullPath(args[3]), Path.Combine(AppContext.BaseDirectory, "pvf-cache"));
using var content = new PvfGameContent(source);
var catalog = new PvfSkillCatalog(content.Skills);
var job = catalog.For(0);
ushort[] quick = [452, 46, 20]; // native chain, upper slash, normal wave
const byte level = 30, growth = 0;
if (job.Name != "swordman" || quick.Any(id => !job.ById.TryGetValue(id, out var rule) || rule.Passive ||
        rule.Limit(growth, 0, level, 0) < 1))
    throw new InvalidOperationException("Base skill not available in the supplied PVF");
Console.WriteLine($"PVF: extra slots={Enumerable.Range(453,8).Count(id => job.ById.ContainsKey((ushort)id))}");
var db = new SqliteConnectionFactory(target);
try
{
    var accounts = new SqliteAccountStore(db);
    long account;
    if (create)
    {
        new SqliteBootstrapStore(db).Migrate();
        var registration = new AccountService(accounts, new AccountOptions(false, TokenMode.Session, "", 10));
        string name = Guid.NewGuid().ToString("N");
        if (registration.Register(name, Guid.NewGuid().ToString("N")) != LoginOutcome.Registered)
            throw new InvalidOperationException("Test registration failed");
        account = accounts.FindAccount(name)!.AccountId;
    }
    else account = long.Parse(args[5]);

    using (var connection = db.Open())
    using (var cmd = connection.CreateCommand())
    {
        cmd.CommandText = """
            SELECT count(*) FROM account WHERE account_id=$account AND disabled=0
            AND NOT EXISTS (SELECT 1 FROM character)
            """;
        cmd.Parameters.AddWithValue("$account", account);
        if (accounts.CountAccounts() != 1 || Convert.ToInt32(cmd.ExecuteScalar()) != 1)
            throw new InvalidOperationException("Expected one enabled test account and no characters");
    }
    var characters = new SqliteCharacterStore(db);
    var hero = characters.Create(account, "ModTest", "ModTest"u8.ToArray(), 0, growth, 24).Character
        ?? throw new InvalidOperationException("Character creation failed");
    if (characters.CompleteTutorial(account, hero.Id, 0) is not { TutorialCompleted: true })
        throw new InvalidOperationException("Tutorial completion failed");
    hero = characters.SetProgress(account, hero.Id, level, 0)!;
    if (hero.TownId != 38 && !characters.SaveLocation(account, hero.Id, new CharacterLocation(38, 0, 1677, 222, 5)))
        throw new InvalidOperationException("Town selection failed");
    var store = new SqliteSkillStore(db);
    var learning = new Cn115Skills(store, catalog, characters, new Cn115BootstrapOptions());
    var pages = learning.ReadReadOnly(hero).Select(p =>
    {
        var skills = quick.Select((id, i) => new LearnedSkillRecord((byte)i, id,
            p.Skills.FirstOrDefault(s => s.Id == id)?.Level ?? 1)).ToList();
        foreach (var skill in p.Skills.Where(s => !quick.Contains(s.Id)))
            skills.Add(skill with { Slot = (byte)skills.Count });
        return p with { Skills = skills.ToArray() };
    }).ToArray();
    bool Valid(SkillPageRecord[] both) => both.Length == 2 && both.All(p =>
        quick.Select((id, i) => p.Skills.Any(s => s.Slot == i && s.Id == id)).All(found => found));
    if (!Valid(learning.Preview(hero, pages))) throw new InvalidOperationException("PVF rejects test skill selection");
    store.Change(account, hero.Id, _ => pages, _ => pages);
    if (!Valid(learning.Read(hero))) throw new InvalidOperationException("Skill readback failed");
    Console.WriteLine("PASS Character, tutorial, town, two native skill pages and quick slots 0..2 verified.");
}
finally { db.ClearPool(); }
