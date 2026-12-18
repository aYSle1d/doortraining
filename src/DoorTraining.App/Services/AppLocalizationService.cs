using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using DoorTraining.App.Models;

namespace DoorTraining.App.Services;

public sealed class AppLocalizationService : INotifyPropertyChanged
{
    private sealed class Bundle
    {
        public LocaleMetaDto Meta { get; set; } = new();
        public Dictionary<string, string> Strings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static AppLocalizationService Instance { get; } = new();

    private readonly Dictionary<string, Bundle> _locales = new(StringComparer.OrdinalIgnoreCase);
    private string _currentLanguage = "en";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string CurrentLanguage => _currentLanguage;

    public IReadOnlyList<LocaleMetaDto> AvailableLocales => _locales.Values
        .Select(b => b.Meta)
        .OrderBy(m => m.Code.Equals("en", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
        .ThenBy(m => m.Code, StringComparer.OrdinalIgnoreCase)
        .ToList();

    private AppLocalizationService()
    {
        LoadEmbedded();
        LoadExternal(Path.Combine(AppContext.BaseDirectory, "app_locales"));
        _currentLanguage = DetectSystemLanguage();
    }

    public string this[string key] => Get(key);

    public string Get(string key, params (string Name, object? Value)[] args)
    {
        string template = Resolve(_currentLanguage, key);
        if (args.Length == 0) return template;

        string res = template;
        foreach (var (name, value) in args)
        {
            string s = value switch
            {
                null => "",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString() ?? ""
            };
            res = res.Replace("{" + name + "}", s, StringComparison.Ordinal);
        }
        return res;
    }

    public bool SetLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        string norm = code.Trim().Replace('_', '-').ToLowerInvariant();
        if (!_locales.ContainsKey(norm)) return false;

        if (!string.Equals(_currentLanguage, norm, StringComparison.OrdinalIgnoreCase))
        {
            _currentLanguage = norm;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        }
        return true;
    }

    public string DetectSystemLanguage()
    {
        foreach (var culture in new[] { CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture })
        {
            var full = culture.Name.Replace('_', '-').ToLowerInvariant();
            if (_locales.ContainsKey(full)) return full;
            var two = culture.TwoLetterISOLanguageName.ToLowerInvariant();
            if (_locales.ContainsKey(two)) return two;
        }
        return "en";
    }

    private string Resolve(string lang, string key)
    {
        if (_locales.TryGetValue(lang, out var b) && b.Strings.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val))
            return val;
        if (_locales.TryGetValue("en", out var fb) && fb.Strings.TryGetValue(key, out var fbVal) && !string.IsNullOrEmpty(fbVal))
            return fbVal;
        return key;
    }

    private void LoadEmbedded()
    {
        var asm = Assembly.GetExecutingAssembly();
        foreach (var name in asm.GetManifestResourceNames())
        {
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                !name.Contains(".Locales.", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                using var stream = asm.GetManifestResourceStream(name);
                if (stream == null) continue;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                Merge(reader.ReadToEnd(), Path.GetFileNameWithoutExtension(name));
            }
            catch { }
        }
    }

    private void LoadExternal(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.GetFiles(dir, "*.json"))
        {
            try
            {
                Merge(File.ReadAllText(file, Encoding.UTF8), Path.GetFileNameWithoutExtension(file));
            }
            catch { }
        }
    }

    private void Merge(string json, string fallbackCode)
    {
        var parsed = JsonSerializer.Deserialize<Bundle>(json, JsonOptions);
        if (parsed == null) return;

        string code = (string.IsNullOrWhiteSpace(parsed.Meta?.Code) ? fallbackCode : parsed.Meta.Code)
            .Trim().Replace('_', '-').ToLowerInvariant();
        if (string.IsNullOrEmpty(code)) return;

        parsed.Meta ??= new LocaleMetaDto();
        parsed.Meta.Code = code;
        if (string.IsNullOrWhiteSpace(parsed.Meta.Name)) parsed.Meta.Name = code.ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(parsed.Meta.ShortName)) parsed.Meta.ShortName = code.ToUpperInvariant();

        if (_locales.TryGetValue(code, out var existing))
        {
            existing.Meta = parsed.Meta;
            foreach (var kv in parsed.Strings) existing.Strings[kv.Key] = kv.Value;
        }
        else
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in parsed.Strings) dict[kv.Key] = kv.Value;
            parsed.Strings = dict;
            _locales[code] = parsed;
        }
    }
}
