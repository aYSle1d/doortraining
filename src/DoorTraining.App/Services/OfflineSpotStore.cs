using System.IO;
using System.Text;
using System.Text.Json;
using DoorTraining.App.Models;

namespace DoorTraining.App.Services;

public static class OfflineSpotStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string GetSpotsFilePath(string deadlockDir) =>
        string.IsNullOrWhiteSpace(deadlockDir)
            ? ""
            : Path.Combine(deadlockDir, "game", "bin", "win64", "DoorTraining.spots.json");

    public static List<SpotDto> LoadAll(string deadlockDir)
    {
        var path = GetSpotsFilePath(deadlockDir);
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new List<SpotDto>();

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            var list = JsonSerializer.Deserialize<List<SpotDto>>(json, JsonOptions) ?? new List<SpotDto>();
            return list
                .OrderBy(s => SpotDto.GetCategoryOrder(s.Category))
                .ThenBy(s => s.Team)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return new List<SpotDto>();
        }
    }

    public static bool DeleteCustomSpot(string deadlockDir, string spotName)
    {
        var path = GetSpotsFilePath(deadlockDir);
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;

        try
        {
            var list = LoadAll(deadlockDir);
            int removed = list.RemoveAll(s =>
                s.IsCustom && string.Equals(s.Name, spotName, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return false;

            File.WriteAllText(path, JsonSerializer.Serialize(list, JsonOptions), new UTF8Encoding(false));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static int ExportCustomSpots(IEnumerable<SpotDto> spots, string targetFile)
    {
        var custom = spots.Where(s => s.IsCustom).ToList();
        if (custom.Count == 0) return 0;

        File.WriteAllText(targetFile, JsonSerializer.Serialize(custom, JsonOptions), new UTF8Encoding(false));
        return custom.Count;
    }

    public static List<SpotDto> ReadSpotsFromFile(string sourceFile)
    {
        var json = File.ReadAllText(sourceFile, Encoding.UTF8);
        var trimmed = json.TrimStart();
        if (trimmed.StartsWith('['))
        {
            return JsonSerializer.Deserialize<List<SpotDto>>(json, JsonOptions) ?? new List<SpotDto>();
        }
        var single = JsonSerializer.Deserialize<SpotDto>(json, JsonOptions);
        return single != null && !string.IsNullOrWhiteSpace(single.Name)
            ? new List<SpotDto> { single }
            : new List<SpotDto>();
    }

    public static int SaveImportedOffline(string deadlockDir, IEnumerable<SpotDto> imported)
    {
        var path = GetSpotsFilePath(deadlockDir);
        if (string.IsNullOrEmpty(path)) return 0;

        var existing = LoadAll(deadlockDir);
        var map = new Dictionary<string, SpotDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in existing) map[s.Name] = s;

        int count = 0;
        foreach (var s in imported)
        {
            if (string.IsNullOrWhiteSpace(s.Name)) continue;
            s.Category = "custom";
            map[s.Name] = s;
            count++;
        }

        if (count > 0)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(map.Values.ToList(), JsonOptions), new UTF8Encoding(false));
        }

        return count;
    }
}
