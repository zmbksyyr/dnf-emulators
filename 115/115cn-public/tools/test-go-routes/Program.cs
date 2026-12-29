using System.Text;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
if (args.Length != 2) throw new ArgumentException("Usage: Routes <client-directory> <test-cache>");
var client = Path.GetFullPath(args[0]);
var cache = Path.GetFullPath(args[1]);
await PreferenceTests.Run();
QuestTests.Run();
LifeTests.Run(client, cache);
ArmoryTests.Run(client, cache);
MichaelaTests.Run(client, cache);
Console.WriteLine("PASS all route checks");
