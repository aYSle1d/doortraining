using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using DeadworksManaged.Api;

namespace DoorTraining.Services;

public sealed class LocaleMeta
{
    public string Code { get; set; } = "en";
    public string Name { get; set; } = "English";
    public string ShortName { get; set; } = "EN";
}

public sealed class LocaleBundle
{
    public LocaleMeta Meta { get; set; } = new();
    public Dictionary<string, string> Strings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class LanguagePreferences
{
    public string DefaultLanguage { get; set; } = "";
    public Dictionary<string, string> Players { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class LocalizationService
{
    private const string FallbackCode = "en";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _prefsPath;
    private readonly Dictionary<string, LocaleBundle> _locales = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _slotOverrides = new();
    private LanguagePreferences _prefs = new();

    public string DefaultLanguage { get; private set; } = FallbackCode;

    public IReadOnlyList<LocaleMeta> AvailableLocales => _locales.Values
        .Select(l => l.Meta)
        .OrderBy(m => m.Code.Equals(FallbackCode, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
        .ThenBy(m => m.Code, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public LocalizationService(string prefsPath, params string[] externalLocaleDirs)
    {
        _prefsPath = prefsPath;
        LoadEmbeddedLocales();
        foreach (var dir in externalLocaleDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            LoadExternalLocales(dir);
        }

        LoadOrDetectPreferences();
    }

    public bool HasLanguage(string? code) =>
        !string.IsNullOrWhiteSpace(code) && _locales.ContainsKey(NormalizeCode(code));

    public LocaleMeta GetMeta(string? code)
    {
        var norm = NormalizeCode(code);
        if (_locales.TryGetValue(norm, out var bundle)) return bundle.Meta;
        if (_locales.TryGetValue(FallbackCode, out var fb)) return fb.Meta;
        return new LocaleMeta { Code = FallbackCode, Name = "English", ShortName = "EN" };
    }

    public string GetAvailableCodesText() =>
        string.Join(", ", AvailableLocales.Select(m => m.Code));

    public string GetPlayerLanguage(CCitadelPlayerController? player)
    {
        if (player == null) return DefaultLanguage;

        ulong steamId = ResolveSteamId(player);
        if (steamId != 0 && _prefs.Players.TryGetValue(steamId.ToString(CultureInfo.InvariantCulture), out var saved))
        {
            var norm = NormalizeCode(saved);
            if (_locales.ContainsKey(norm)) return norm;
        }

        if (_slotOverrides.TryGetValue(player.Slot, out var slotLang) && _locales.ContainsKey(slotLang))
        {
            return slotLang;
        }

        return DefaultLanguage;
    }

    public bool SetPlayerLanguage(CCitadelPlayerController? player, string code)
    {
        var norm = NormalizeCode(code);
        if (!_locales.ContainsKey(norm)) return false;

        if (player == null)
        {
            DefaultLanguage = norm;
            _prefs.DefaultLanguage = norm;
            SavePreferences();
            return true;
        }

        _slotOverrides[player.Slot] = norm;
        ulong steamId = ResolveSteamId(player);
        if (steamId != 0)
        {
            _prefs.Players[steamId.ToString(CultureInfo.InvariantCulture)] = norm;
            // In solo local play (<= 1 known player), keep DefaultLanguage in sync too
            if (_prefs.Players.Count <= 1)
            {
                DefaultLanguage = norm;
                _prefs.DefaultLanguage = norm;
            }
        }
        else
        {
            // Offline / unauthenticated local session without SteamID64
            DefaultLanguage = norm;
            _prefs.DefaultLanguage = norm;
        }

        SavePreferences();
        return true;
    }

    public bool SetDefaultLanguage(string code)
    {
        var norm = NormalizeCode(code);
        if (!_locales.ContainsKey(norm)) return false;

        DefaultLanguage = norm;
        _prefs.DefaultLanguage = norm;
        SavePreferences();
        return true;
    }

    public string NextLanguageCode(string currentCode)
    {
        var list = AvailableLocales;
        if (list.Count == 0) return FallbackCode;
        int idx = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Code.Equals(currentCode, StringComparison.OrdinalIgnoreCase))
            {
                idx = i;
                break;
            }
        }
        return list[(idx + 1) % list.Count].Code;
    }

    public string T(CCitadelPlayerController? player, string key, params (string Name, object? Value)[] args) =>
        T(GetPlayerLanguage(player), key, args);

    public string T(string? langCode, string key, params (string Name, object? Value)[] args)
    {
        string template = ResolveTemplate(langCode, key);
        if (args.Length == 0) return template;

        string result = template;
        foreach (var (name, value) in args)
        {
            string str = value switch
            {
                null => "",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString() ?? ""
            };
            result = result.Replace("{" + name + "}", str, StringComparison.Ordinal);
        }
        return result;
    }

    private string ResolveTemplate(string? langCode, string key)
    {
        var norm = NormalizeCode(langCode);
        if (!string.IsNullOrEmpty(norm) &&
            _locales.TryGetValue(norm, out var bundle) &&
            bundle.Strings.TryGetValue(key, out var val) &&
            !string.IsNullOrEmpty(val))
        {
            return val;
        }

        if (_locales.TryGetValue(FallbackCode, out var fb) &&
            fb.Strings.TryGetValue(key, out var fbVal) &&
            !string.IsNullOrEmpty(fbVal))
        {
            return fbVal;
        }

        return key;
    }

    private void LoadEmbeddedLocales()
    {
        var asm = Assembly.GetExecutingAssembly();
        foreach (var resName in asm.GetManifestResourceNames())
        {
            if (!resName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                !resName.Contains(".Locales.", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                using var stream = asm.GetManifestResourceStream(resName);
                if (stream == null) continue;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var json = reader.ReadToEnd();
                MergeLocaleJson(json, Path.GetFileNameWithoutExtension(resName));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DoorTraining] Failed to load embedded locale '{resName}': {ex.Message}");
            }
        }
    }

    private void LoadExternalLocales(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

        foreach (var file in Directory.GetFiles(dir, "*.json"))
        {
            try
            {
                var json = File.ReadAllText(file, Encoding.UTF8);
                MergeLocaleJson(json, Path.GetFileNameWithoutExtension(file));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DoorTraining] Failed to load external locale '{file}': {ex.Message}");
            }
        }
    }

    private void MergeLocaleJson(string json, string fallbackName)
    {
        var parsed = JsonSerializer.Deserialize<LocaleBundle>(json, JsonOptions);
        if (parsed == null) return;

        string code = NormalizeCode(string.IsNullOrWhiteSpace(parsed.Meta?.Code) ? fallbackName : parsed.Meta.Code);
        if (string.IsNullOrEmpty(code)) return;

        parsed.Meta ??= new LocaleMeta();
        parsed.Meta.Code = code;
        if (string.IsNullOrWhiteSpace(parsed.Meta.Name)) parsed.Meta.Name = code.ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(parsed.Meta.ShortName)) parsed.Meta.ShortName = code.ToUpperInvariant();

        if (_locales.TryGetValue(code, out var existing))
        {
            existing.Meta.Name = parsed.Meta.Name;
            existing.Meta.ShortName = parsed.Meta.ShortName;
            foreach (var kv in parsed.Strings)
            {
                existing.Strings[kv.Key] = kv.Value;
            }
        }
        else
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in parsed.Strings)
            {
                dict[kv.Key] = kv.Value;
            }
            parsed.Strings = dict;
            _locales[code] = parsed;
        }
    }

    private void LoadOrDetectPreferences()
    {
        bool loadedFromDisk = false;
        if (File.Exists(_prefsPath))
        {
            try
            {
                var json = File.ReadAllText(_prefsPath, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<LanguagePreferences>(json, JsonOptions);
                if (loaded != null)
                {
                    _prefs = loaded;
                    _prefs.Players ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    loadedFromDisk = true;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DoorTraining] Failed to load language prefs: {ex.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(_prefs.DefaultLanguage) && _locales.ContainsKey(NormalizeCode(_prefs.DefaultLanguage)))
        {
            DefaultLanguage = NormalizeCode(_prefs.DefaultLanguage);
        }
        else
        {
            DefaultLanguage = DetectSystemLanguage();
            _prefs.DefaultLanguage = DefaultLanguage;
            if (!loadedFromDisk)
            {
                SavePreferences();
            }
        }
    }

    private string DetectSystemLanguage()
    {
        foreach (var culture in new[] { CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture, CultureInfo.InstalledUICulture })
        {
            var full = NormalizeCode(culture.Name);
            if (_locales.ContainsKey(full)) return full;

            var twoLetter = NormalizeCode(culture.TwoLetterISOLanguageName);
            if (_locales.ContainsKey(twoLetter)) return twoLetter;
        }
        return _locales.ContainsKey(FallbackCode) ? FallbackCode : (_locales.Keys.FirstOrDefault() ?? FallbackCode);
    }

    private void SavePreferences()
    {
        try
        {
            var dir = Path.GetDirectoryName(_prefsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_prefsPath, JsonSerializer.Serialize(_prefs, JsonOptions), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DoorTraining] Failed to save language prefs: {ex.Message}");
        }
    }

    private static ulong ResolveSteamId(CCitadelPlayerController player)
    {
        try
        {
            ulong sid = Permissions.GetSteamId64(player.Slot);
            if (sid != 0) return sid;
        }
        catch { }

        try
        {
            return player.PlayerSteamId;
        }
        catch
        {
            return 0;
        }
    }

    private static string NormalizeCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return raw.Trim().Replace('_', '-').ToLowerInvariant();
    }
}
