using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DoorTraining.App.Models;

namespace DoorTraining.App.Services;

public sealed class BridgeClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;

    public BridgeClient(string baseUrl = "http://127.0.0.1:27099/")
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl),
            Timeout = TimeSpan.FromSeconds(2.5)
        };
    }

    public async Task<HealthResponse?> GetHealthAsync(CancellationToken ct = default) =>
        await GetJsonAsync<HealthResponse>("health", ct);

    public async Task<StateResponse?> GetStateAsync(CancellationToken ct = default) =>
        await GetJsonAsync<StateResponse>("state", ct);

    public async Task<SpotsResponse?> GetSpotsAsync(CancellationToken ct = default) =>
        await GetJsonAsync<SpotsResponse>("spots", ct);

    public async Task<LogsResponse?> GetLogsAsync(CancellationToken ct = default) =>
        await GetJsonAsync<LogsResponse>("logs", ct);

    public Task<bool> ToggleMenuAsync(CancellationToken ct = default) =>
        PostEmptyAsync("menu", ct);

    public Task<bool> RestartRoundAsync(CancellationToken ct = default) =>
        PostEmptyAsync("restart", ct);

    public Task<bool> StopTrainingAsync(CancellationToken ct = default) =>
        PostEmptyAsync("stop", ct);

    public Task<bool> StartSpotAsync(string spotName, CancellationToken ct = default) =>
        PostEmptyAsync($"start?spot={Uri.EscapeDataString(spotName)}", ct);

    public Task<bool> DeleteSpotAsync(string spotName, CancellationToken ct = default) =>
        PostEmptyAsync($"spot/delete?name={Uri.EscapeDataString(spotName)}", ct);

    public async Task<bool> SaveSpotAsync(SpotDto spot, CancellationToken ct = default)
    {
        try
        {
            var json = JsonSerializer.Serialize(spot, JsonOptions);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync("spot", content, ct);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public Task<bool> SetBindsAsync(string menuKey, string restartKey, CancellationToken ct = default) =>
        PostEmptyAsync($"binds?menu={Uri.EscapeDataString(menuKey)}&restart={Uri.EscapeDataString(restartKey)}", ct);

    public Task<bool> SetLanguageAsync(string langCode, CancellationToken ct = default) =>
        PostEmptyAsync($"lang?value={Uri.EscapeDataString(langCode)}", ct);

    public async Task<CmdResponse?> SendCommandAsync(string command, CancellationToken ct = default)
    {
        try
        {
            var json = JsonSerializer.Serialize(new { command });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync("cmd", content, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<CmdResponse>(JsonOptions, ct);
        }
        catch { return null; }
    }

    private async Task<T?> GetJsonAsync<T>(string relativeUrl, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(relativeUrl, ct);
            if (!resp.IsSuccessStatusCode) return default;
            return await resp.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
        }
        catch
        {
            return default;
        }
    }

    private async Task<bool> PostEmptyAsync(string relativeUrl, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.PostAsync(relativeUrl, null, ct);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose() => _http.Dispose();
}
