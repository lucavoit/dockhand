using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace AjazzDeck.Core.Services;

/// <summary>
/// Wraps a separate program (a script, a local server, a vendor tool) as a service: starts it
/// hidden, waits until it answers on a port or health URL, restarts it when it exits and stops it
/// with the deck. If something already answers on the health check, that instance is adopted.
/// Replaces "start-hidden.cmd in the Startup folder" setups.
/// </summary>
public abstract class ProcessService : DeckService
{
    private Process? _process;

    protected abstract string FileName { get; }
    protected virtual IEnumerable<string> Arguments => [];
    protected virtual string? WorkingDirectory => null;
    protected virtual IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string>();

    /// <summary>Ready when a TCP connect to this localhost port succeeds.</summary>
    protected virtual int? HealthPort => null;

    /// <summary>Ready when a GET to this URL returns success. Wins over <see cref="HealthPort"/>.</summary>
    protected virtual Uri? HealthUrl => null;

    protected virtual TimeSpan StartTimeout => TimeSpan.FromSeconds(30);

    protected override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (await IsHealthyAsync(cancellationToken))
        {
            Log.LogInformation("{Service}: already running, adopting it", Name);
            Ready();
            return;
        }

        var info = new ProcessStartInfo(FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = WorkingDirectory ?? "",
        };
        foreach (var arg in Arguments)
            info.ArgumentList.Add(arg);
        foreach (var (key, value) in Environment)
            info.Environment[key] = value;

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) Log.LogInformation("{Service}: {Line}", Name, e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) Log.LogWarning("{Service}: {Line}", Name, e.Data); };
        process.Exited += (_, _) =>
        {
            if (ReferenceEquals(Volatile.Read(ref _process), process)) // not a kill from StopAsync
                Fail(new Exception($"{Name} exited with code {SafeExitCode(process)}"));
        };
        _process = process;
        if (!process.Start())
            throw new InvalidOperationException($"Could not start {FileName}");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        if (HealthUrl is null && HealthPort is null)
        {
            Ready();
            return;
        }

        var deadline = DateTime.UtcNow + StartTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await IsHealthyAsync(cancellationToken))
            {
                Ready();
                return;
            }
            await Task.Delay(250, cancellationToken);
        }
        throw new TimeoutException($"{Name} did not become healthy within {StartTimeout.TotalSeconds:0}s");
    }

    protected override Task StopAsync()
    {
        var process = Interlocked.Exchange(ref _process, null);
        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            process.Dispose();
        }
        return Task.CompletedTask;
    }

    private async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        try
        {
            if (HealthUrl is { } url)
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
                using var response = await http.GetAsync(url, ct);
                return response.IsSuccessStatusCode;
            }
            if (HealthPort is { } port)
            {
                using var tcp = new TcpClient();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(1));
                await tcp.ConnectAsync("127.0.0.1", port, timeout.Token);
                return true;
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
        }
        return false;
    }

    private static string SafeExitCode(Process p)
    {
        try { return p.ExitCode.ToString(); } catch { return "?"; }
    }
}
