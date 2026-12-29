using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace DNF115CN.Server.Diagnostics;

public static class BuildProvenance
{
    private const string ManifestName = "build-info.json";
    private const string GameAssemblyName = "DNF115CN.Game.dll";
    private sealed record AssemblyEntry(string Path, string Sha256);
    private sealed record ManifestData(string SourcePath, string SourceHash, string BuildId,
        string BuildUtc, string AssemblyVersion, IReadOnlyList<AssemblyEntry> Assemblies);

    private static bool IsDataError(Exception ex) => ex is IOException
        || ex is InvalidDataException || ex is JsonException || ex is UnauthorizedAccessException;

    private static void RequireObject(JsonElement value, string location)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(location + " must be an object");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
            if (!names.Add(property.Name))
                throw new InvalidDataException(location + " has duplicate property: " + property.Name);
    }

    private static string RequiredString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException(name + " must be a string");
        return value.GetString()!;
    }

    private static string NormalizeAssemblyPath(string relative)
    {
        relative = relative.Replace((char)92, '/');
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)
            || relative.Contains("..", StringComparison.Ordinal))
            throw new InvalidDataException("Invalid assembly path: " + relative);
        foreach (char c in relative)
            if (char.IsControl(c) || c == '<' || c == '>' || c == ':' || c == (char)34 || c == '|' || c == '?' || c == '*')
                throw new InvalidDataException("Invalid assembly path character");
        string normalized = string.Join("/", Array.FindAll(
            relative.Split('/', StringSplitOptions.RemoveEmptyEntries), p => p != "."));
        if (normalized.Length == 0) throw new InvalidDataException("Empty assembly path");
        return normalized;
    }

    private static void ValidateGameEntry(IReadOnlyList<AssemblyEntry> assemblies)
    {
        int gameEntries = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (AssemblyEntry entry in assemblies)
        {
            if (!seen.Add(entry.Path)) throw new InvalidDataException("Duplicate assembly path: " + entry.Path);
            if (string.Equals(entry.Path, GameAssemblyName, StringComparison.OrdinalIgnoreCase)) gameEntries++;
        }
        if (gameEntries != 1)
            throw new InvalidDataException("Exactly one root DNF115CN.Game.dll entry is required");
    }

    private static ManifestData ReadSchema(JsonElement root)
    {
        RequireObject(root, "manifest");
        string sourcePath = RequiredString(root, "sourceTreePath");
        string sourceHash = RequiredString(root, "sourceTreeSha256");
        string buildId = RequiredString(root, "buildId");
        string buildUtc = RequiredString(root, "buildUtc");
        string assemblyVersion = RequiredString(root, "assemblyVersion");
        if (!root.TryGetProperty("assemblies", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("assemblies must be an array");
        var assemblies = new List<AssemblyEntry>();
        foreach (JsonElement item in items.EnumerateArray())
        {
            RequireObject(item, "assemblies[]");
            string path = NormalizeAssemblyPath(RequiredString(item, "path"));
            string hash = RequiredString(item, "sha256");
            if (hash.Length != 64 || !Array.TrueForAll(hash.ToCharArray(), Uri.IsHexDigit))
                throw new InvalidDataException("Assembly sha256 must contain 64 hex digits: " + path);
            assemblies.Add(new AssemblyEntry(path, hash));
        }
        ValidateGameEntry(assemblies);
        return new ManifestData(sourcePath, sourceHash, buildId, buildUtc, assemblyVersion, assemblies);
    }

    public static bool TryValidate(out string stamp, out string error)
    {
        stamp = "[BUILD] legacy build; build-info.json is absent";
        error = string.Empty;
        string manifestPath = Path.Combine(AppContext.BaseDirectory, ManifestName);
        if (!File.Exists(manifestPath)) return true; // Preserve the existing legacy policy.
        try
        {
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            ManifestData data = ReadSchema(manifest.RootElement);
            string basePath = Path.GetFullPath(AppContext.BaseDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (AssemblyEntry entry in data.Assemblies)
            {
                string path = Path.GetFullPath(Path.Combine(basePath, entry.Path));
                if (!path.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                    throw new FileNotFoundException("Build assembly is missing or outside the runtime directory", path);
                using FileStream stream = File.OpenRead(path);
                string actual = Convert.ToHexString(SHA256.HashData(stream));
                if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Build assembly SHA256 mismatch: {entry.Path}; expected={entry.Sha256}; actual={actual}");
            }
            stamp = FormatStamp(data);
            return true;
        }
        catch (Exception ex) when (IsDataError(ex))
        {
            error = "[BUILD] provenance validation failed: " + ex.Message;
            return false;
        }
    }

    public static string GetStampForLog()
    {
        string path = Path.Combine(AppContext.BaseDirectory, ManifestName);
        if (!File.Exists(path)) return "legacy build; build-info.json is absent";
        try
        {
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(path));
            return FormatStamp(ReadSchema(manifest.RootElement));
        }
        catch (Exception ex) when (IsDataError(ex)) { return "invalid build-info.json: " + ex.Message; }
    }

    private static string FormatStamp(ManifestData data) =>
        $"sourceTree={data.SourcePath} buildUtc={data.BuildUtc} assemblyVersion={data.AssemblyVersion} buildId={data.BuildId} sourceSha256={data.SourceHash}";
}
