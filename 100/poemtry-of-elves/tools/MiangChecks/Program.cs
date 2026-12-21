using FreshRoot;

JadeWireChecks.Run();
MiangSpawnChecks.Run();
var cat = MiangCatalog.Current;
Console.WriteLine($"PASS miang catalog compasses={cat.CompassesByItemId.Count} floors={cat.Data.Floors.Length}");
