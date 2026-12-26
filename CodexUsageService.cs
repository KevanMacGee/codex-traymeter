using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace CodexTraymeter;

internal sealed class CodexUsageService : IDisposable
{
    private static readonly TimeSpan ResetCheckInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ResetCheckDuration = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim refreshGate = new(1);
    private readonly object sync = new();
    private Connection? connection;
    private UsageState state = new();
    private (UsageState Before, DateTimeOffset Until)? postResetRefresh;
    private bool disposed;
    public event Action<UsageState>? Changed;
    public AutoReset AutoUse { get; init; } = new(Settings.ResetGuardPath);
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    public TimeSpan PollDelay
    {
        get
        {
            lock (sync)
            {
                var now = Clock.GetUtcNow();
                return postResetRefresh?.Until > now ? ResetCheckInterval : AutoUse.PollDelay(state, now);
            }
        }
    }

    public async Task RefreshAsync()
    {
        await refreshGate.WaitAsync();
        try
        {
            Connection current;
            lock (sync)
            {
                if (disposed) return;
                if (connection is { IsClosed: true }) CloseConnection();
                if (connection is null)
                {
                    connection = new Connection(FindCodex());
                    connection.Notification += HandleNotification;
                    connection.Disconnected += MarkStale;
                }
                current = connection;
            }
            if (!current.Initialized)
            {
                await current.RequestAsync("initialize", new
                {
                    clientInfo = new { name = "codex_traymeter", version = "0.1.0" },
                    capabilities = (object?)null
                });
                await current.SendAsync(new { method = "initialized" });
                current.Initialized = true;
            }
            await RefreshUsageAsync(current.RequestAsync);
        }
        catch
        {
            lock (sync)
            {
                CloseConnection();
            }
            MarkStale();
        }
        finally { refreshGate.Release(); }
    }

    internal async Task RefreshUsageAsync(Func<string, object?, Task<JsonElement>> request)
    {
        const string read = "account/rateLimits/read";
        // The read that catches up after a reset must never trigger another redemption.
        bool readOnly;
        lock (sync) readOnly = postResetRefresh?.Until >= Clock.GetUtcNow();
        var fresh = Apply(await request(read, null));
        if (readOnly || fresh is null) return;

        var result = await AutoUse.TryUseAsync(fresh, Clock.GetUtcNow(), request);
        if (result == ResetResult.NoChange) return;
        if (result == ResetResult.Applied)
        {
            // Codex can remove the credit before the new percentages are visible.
            lock (sync) postResetRefresh = (fresh, Clock.GetUtcNow() + ResetCheckDuration);
            MarkStale();
        }
        Apply(await request(read, null));
    }

    private void HandleNotification(string method, JsonElement payload)
    {
        if (method != "account/rateLimits/updated") return;
        try { Apply(payload, isNotification: true); }
        catch { MarkStale(); }
    }

    private UsageState? Apply(JsonElement payload, bool isNotification = false)
    {
        var next = UsageState.Parse(payload);
        if (next is null) return null;
        lock (sync)
        {
            if (disposed) return null;
            if (postResetRefresh is { } refresh)
            {
                // Look for a drop in each used window. New usage can arrive before the first read.
                static bool StillWaiting(double? before, double? current) =>
                    before is > 0 and <= 100 && (current is null or < 0 || current >= before);

                var now = Clock.GetUtcNow();
                bool waiting = StillWaiting(refresh.Before.FiveHourUsed, next.FiveHourUsed) ||
                               StillWaiting(refresh.Before.WeeklyUsed, next.WeeklyUsed);
                if (waiting && now <= refresh.Until) next = next with { Stale = true };
                if (now >= refresh.Until || (!isNotification && !next.Stale))
                    postResetRefresh = null;
            }
            if (next.BankedResets is null)
            {
                next = next with
                {
                    BankedResets = isNotification
                        ? state.BankedResets
                        : Array.Empty<BankedReset>()
                };
            }
            state = next;
            Changed?.Invoke(state);
            return next;
        }
    }

    private void MarkStale()
    {
        lock (sync)
        {
            if (disposed) return;
            state = state with { Stale = true };
            Changed?.Invoke(state);
        }
    }

    internal static string FindCodex()
    {
        // Prefer a native executable. For npm installs, resolve the shipped native binary
        // instead of invoking a PowerShell/cmd shim and leaving an extra process behind.
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
        foreach (var directory in directories.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct())
        {
            string root = directory.Trim('"');
            foreach (var relative in new[]
            {
                "codex.exe",
                @"node_modules\@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\bin\codex.exe",
                @"node_modules\@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\codex\codex.exe",
                @"node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\codex\codex.exe",
                @"node_modules\@openai\codex\vendor\x86_64-pc-windows-msvc\codex\codex.exe"
            })
            {
                string candidate = Path.Combine(root, relative);
                if (Path.IsPathFullyQualified(candidate) && File.Exists(candidate)) return candidate;
            }
        }
        throw new FileNotFoundException("Codex CLI not found.");
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            CloseConnection();
        }
    }

    private void CloseConnection()
    {
        if (connection is null) return;
        connection.Notification -= HandleNotification;
        connection.Disconnected -= MarkStale;
        connection.Dispose();
        connection = null;
    }

    private sealed class Connection : IDisposable
    {
        private readonly Process process;
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> pending = new();
        private readonly SemaphoreSlim writeGate = new(1);
        private int nextId;
        private int closed;
        public bool Initialized { get; set; }
        public bool IsClosed => Volatile.Read(ref closed) != 0;
        public event Action<string, JsonElement>? Notification;
        public event Action? Disconnected;

        public Connection(string executable)
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            foreach (string argument in new[] { "app-server", "--listen", "stdio://", "-c", "analytics.enabled=false", "-c", "otel.exporter=\"none\"", "-c", "otel.trace_exporter=\"none\"" })
                start.ArgumentList.Add(argument);
            process = Process.Start(start) ?? throw new IOException("App-server did not start.");
            _ = ReadAsync();
            _ = DrainErrorsAsync();
        }

        public async Task<JsonElement> RequestAsync(string method, object? parameters)
        {
            int id = Interlocked.Increment(ref nextId);
            var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[id] = completion;
            try
            {
                await SendAsync(new { id, method, @params = parameters });
                return await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
            }
            finally { pending.TryRemove(id, out _); }
        }

        public async Task SendAsync(object message)
        {
            await writeGate.WaitAsync();
            try
            {
                if (Volatile.Read(ref closed) != 0) throw new IOException("App-server closed.");
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message));
                await process.StandardInput.FlushAsync();
            }
            finally { writeGate.Release(); }
        }

        private async Task ReadAsync()
        {
            try
            {
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("id", out var id) && id.TryGetInt32(out int number) && pending.TryRemove(number, out var completion))
                    {
                        if (root.TryGetProperty("error", out _)) completion.TrySetException(new IOException("Codex request failed."));
                        else if (root.TryGetProperty("result", out var result)) completion.TrySetResult(result.Clone());
                        else completion.TrySetException(new JsonException("Missing result."));
                    }
                    else if (root.TryGetProperty("method", out var method) && root.TryGetProperty("params", out var parameters))
                        Notification?.Invoke(method.GetString()!, parameters.Clone());
                }
            }
            catch { /* Failure is surfaced as stale data and a reconnect on the next refresh. */ }
            finally
            {
                Interlocked.Exchange(ref closed, 1);
                foreach (var item in pending.Values) item.TrySetException(new IOException("App-server disconnected."));
                Disconnected?.Invoke();
            }
        }

        private async Task DrainErrorsAsync()
        {
            try { while (await process.StandardError.ReadLineAsync() is not null) { } }
            catch { }
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref closed, 1);
            foreach (var item in pending.Values) item.TrySetCanceled();
            try { process.StandardInput.Close(); } catch { }
            // Closing stdin is the normal shutdown; bound the wait and kill our tree if needed.
            try { if (!process.WaitForExit(500)) { process.Kill(entireProcessTree: true); process.WaitForExit(1000); } }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            process.Dispose();
        }
    }
}
