using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace DoorTraining.Services;

public sealed class DevHttpBridge : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _prefix;
    private readonly Func<HttpListenerRequest, string, object?> _mainThreadHandler;
    private readonly ConcurrentQueue<PendingRequest> _queue = new();
    private readonly CancellationTokenSource _cts = new();
    private HttpListener? _listener;
    private Task? _listenTask;

    private sealed class PendingRequest
    {
        public required HttpListenerRequest Request { get; init; }
        public required string Body { get; init; }
        public required TaskCompletionSource<object?> Tcs { get; init; }
    }

    public DevHttpBridge(string prefix, Func<HttpListenerRequest, string, object?> mainThreadHandler)
    {
        _prefix = prefix;
        _mainThreadHandler = mainThreadHandler;
    }

    public void Start()
    {
        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add(_prefix);
            _listener.Start();
            _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
            Console.WriteLine($"[DoorTraining] DevHttpBridge listening on {_prefix}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DoorTraining] DevHttpBridge failed to start on {_prefix}: {ex.Message}");
        }
    }

    /// <summary>
    /// Must be called from the Deadworks main thread (e.g. OnGameFrame).
    /// </summary>
    public void PumpMainThread()
    {
        int processed = 0;
        while (processed < 16 && _queue.TryDequeue(out var pending))
        {
            processed++;
            try
            {
                var result = _mainThreadHandler(pending.Request, pending.Body);
                pending.Tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                pending.Tcs.TrySetException(ex);
            }
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is { IsListening: true })
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DoorTraining] DevHttpBridge accept error: {ex.Message}");
                continue;
            }

            _ = Task.Run(() => HandleContextAsync(ctx, ct), ct);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            string body = "";
            if (ctx.Request.HasEntityBody)
            {
                using var reader = new StreamReader(ctx.Request.InputStream, ctx.Request.ContentEncoding ?? Encoding.UTF8);
                body = await reader.ReadToEndAsync(ct);
            }

            var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Enqueue(new PendingRequest
            {
                Request = ctx.Request,
                Body = body,
                Tcs = tcs
            });

            object? payload;
            try
            {
                payload = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                await WriteJsonAsync(ctx.Response, 200, payload);
            }
            catch (TimeoutException)
            {
                await WriteJsonAsync(ctx.Response, 504, new { ok = false, error = "Main thread timeout (is server paused/hibernating?)" });
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx.Response, 500, new { ok = false, error = ex.Message, type = ex.GetType().Name });
            }
        }
        catch
        {
            // Ignore response write errors on client disconnect
        }
        finally
        {
            try { ctx.Response.Close(); } catch { }
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse response, int statusCode, object? payload)
    {
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json);
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
        try { _listenTask?.Wait(500); } catch { }
        _cts.Dispose();
    }
}
