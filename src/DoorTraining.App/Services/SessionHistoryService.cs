using System.IO;
using System.Text;
using System.Text.Json;
using DoorTraining.App.Models;

namespace DoorTraining.App.Services;

public sealed class SessionHistoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _historyPath;
    private readonly List<SessionRecord> _records = new();

    // Active session tracker to auto-log completed sessions when reset/stopped
    private TrainingStateDto? _lastActiveSnapshot;
    private string _lastSavedSignature = "";

    public IReadOnlyList<SessionRecord> Records => _records;

    public SessionHistoryService(string dataDirectory)
    {
        _historyPath = Path.Combine(dataDirectory, "session_history.json");
        Load();
    }

    /// <summary>
    /// Feeds live server state. Automatically records a session when attempts reset (new spot/session)
    /// or training stops after >= 1 attempt.
    /// </summary>
    public bool ObserveLiveState(TrainingStateDto? current)
    {
        bool added = false;

        if (_lastActiveSnapshot != null && _lastActiveSnapshot.Attempts > 0)
        {
            bool sessionEnded = current == null
                || current.Attempts < _lastActiveSnapshot.Attempts
                || (!current.Active && _lastActiveSnapshot.Active && current.Attempts == _lastActiveSnapshot.Attempts);

            if (sessionEnded)
            {
                added = CommitSnapshot(_lastActiveSnapshot);
                _lastActiveSnapshot = null;
            }
        }

        if (current != null && current.Attempts > 0)
        {
            _lastActiveSnapshot = current;
        }

        return added;
    }

    public bool SaveCurrentSnapshot(TrainingStateDto? current)
    {
        if (current == null || current.Attempts <= 0) return false;
        return CommitSnapshot(current);
    }

    public bool FlushPending()
    {
        if (_lastActiveSnapshot == null || _lastActiveSnapshot.Attempts <= 0) return false;
        bool ok = CommitSnapshot(_lastActiveSnapshot);
        _lastActiveSnapshot = null;
        return ok;
    }

    public void Clear()
    {
        _records.Clear();
        _lastSavedSignature = "";
        Persist();
    }

    public (int Sessions, int TotalAttempts, int TotalSuccesses, float OverallRate, int AllTimeBestStreak) GetLifetimeTotals()
    {
        int sessions = _records.Count;
        int attempts = _records.Sum(r => r.Attempts);
        int successes = _records.Sum(r => r.Successes);
        float rate = attempts > 0 ? (successes * 100f / attempts) : 0f;
        int bestStreak = _records.Count > 0 ? _records.Max(r => r.BestStreak) : 0;
        return (sessions, attempts, successes, rate, bestStreak);
    }

    private bool CommitSnapshot(TrainingStateDto snap)
    {
        string sig = $"{snap.Spot}|{snap.Attempts}|{snap.Successes}|{snap.BestStreak}|{snap.AvgTime:F2}";
        if (sig == _lastSavedSignature) return false;
        _lastSavedSignature = sig;

        var rec = new SessionRecord
        {
            TimestampUtc = DateTime.UtcNow,
            SpotName = string.IsNullOrWhiteSpace(snap.Spot) ? "session" : snap.Spot,
            Mode = string.IsNullOrWhiteSpace(snap.Mode) ? "Static" : snap.Mode,
            Attempts = snap.Attempts,
            Successes = snap.Successes,
            BestStreak = snap.BestStreak,
            AvgTime = snap.AvgTime,
            Rank = string.IsNullOrWhiteSpace(snap.Rank) ? "-" : snap.Rank
        };

        _records.Insert(0, rec);
        if (_records.Count > 200) _records.RemoveRange(200, _records.Count - 200);
        Persist();
        return true;
    }

    private void Load()
    {
        _records.Clear();
        if (!File.Exists(_historyPath)) return;
        try
        {
            var json = File.ReadAllText(_historyPath, Encoding.UTF8);
            var list = JsonSerializer.Deserialize<List<SessionRecord>>(json, JsonOptions);
            if (list != null) _records.AddRange(list);
        }
        catch { }
    }

    private void Persist()
    {
        try
        {
            var dir = Path.GetDirectoryName(_historyPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_historyPath, JsonSerializer.Serialize(_records, JsonOptions), new UTF8Encoding(false));
        }
        catch { }
    }
}
