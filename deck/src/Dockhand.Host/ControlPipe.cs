using System.IO.Pipes;
using System.Text.Json;
using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Core.Runtime;
using Dockhand.Device;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dockhand.Host;

/// <summary>
/// Local control endpoint for "Dockhand ctl …" and the editor. A named pipe only your user can
/// open (<see cref="DeckPipe"/>); no network port. See <see cref="DeckProtocol"/>.
/// </summary>
public sealed class ControlPipe(DeckRuntime runtime, ProfileStore profiles, Dockhand.Core.Connect.ConnectHub connect, Dockhand.Core.Popups.IDeckOverlay overlay, IHostApplicationLifetime lifetime, ILogger<ControlPipe> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = DeckPipe.CreateServer(DeckProtocol.PipeName);
                await pipe.WaitForConnectionAsync(stoppingToken);
                var connected = pipe;
                pipe = null;
                _ = Task.Run(() => ServeAsync(connected, stoppingToken), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Control pipe error");
                await Task.Delay(500, stoppingToken);
            }
            finally
            {
                if (pipe is not null)
                    await pipe.DisposeAsync();
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe;
        try
        {
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!line.TrimStart().StartsWith('{'))
                {
                    await writer.WriteAsync(Handle(line)); // ctl: one command per connection
                    return;
                }
                await writer.WriteLineAsync(HandleJson(line));
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    internal string HandleJson(string line)
    {
        DeckReply reply;
        try
        {
            var request = JsonSerializer.Deserialize<DeckRequest>(line, DeckProtocol.Json) ?? throw new JsonException("Empty request");
            reply = Execute(request);
        }
        catch (Exception ex)
        {
            reply = new DeckReply(false, ex.Message);
        }
        return JsonSerializer.Serialize(reply, DeckProtocol.Json);
    }

    private DeckReply Execute(DeckRequest r)
    {
        switch (r.Cmd)
        {
            case "snapshot":
                return new DeckReply(true, Snapshot: runtime.Snapshot(r.Since ?? -1));
            case "input":
                var type = r.Control switch
                {
                    "key" => ControlType.Key,
                    "button" => ControlType.Button,
                    "knob" => ControlType.Knob,
                    _ => throw new ArgumentException($"Unknown control '{r.Control}'"),
                };
                var control = new Control(type, r.Index ?? 0);
                switch (r.Kind)
                {
                    case "press":
                        runtime.Simulate(new InputEvent(control, InputKind.Down));
                        runtime.Simulate(new InputEvent(control, InputKind.Up));
                        break;
                    case "down":
                        runtime.Simulate(new InputEvent(control, InputKind.Down));
                        break;
                    case "up":
                        runtime.Simulate(new InputEvent(control, InputKind.Up));
                        break;
                    case "turn":
                        runtime.Simulate(new InputEvent(control, InputKind.Turn, r.Delta ?? 1));
                        break;
                    default:
                        throw new ArgumentException($"Unknown input kind '{r.Kind}'");
                }
                return new DeckReply(true);
            case "page":
                runtime.GoToPage(r.Name ?? "");
                return new DeckReply(true);
            case "screensaver":
                if (r.Value == 0)
                    runtime.StopScreensaver();
                else
                    runtime.StartScreensaver();
                return new DeckReply(true);
            case "speed": // takes a few seconds; each connection has its own thread
                return runtime.MeasureSpeedAsync().GetAwaiter().GetResult() is { } speed ? new DeckReply(true, Speed: speed) : new DeckReply(false, "No deck connected");
            case "test":
                return runtime.LightTest() ? new DeckReply(true) : new DeckReply(false, "No deck connected");
            case "reconnect":
                runtime.ReconnectDeck();
                return new DeckReply(true);
            case "connect.list":
                return new DeckReply(true, Apps: connect.Connected());
            case "connect.revoke":
                return new DeckReply(connect.Revoke(r.Name ?? ""), "No such app");
            case "brightness":
                runtime.SetBrightness(r.Value ?? runtime.Brightness);
                return new DeckReply(true);
            default:
                throw new ArgumentException($"Unknown command '{r.Cmd}'");
        }
    }

    private string Handle(string line)
    {
        var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var arg = parts.Length > 1 ? parts[1] : "";
        switch (parts.FirstOrDefault()?.ToLowerInvariant())
        {
            case "status":
                return runtime.Describe() + (OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess
                    ? "Note: running as administrator, and so is everything your keys start. Quit and start it from a normal terminal.\n" : "");
            case "page":
                runtime.GoToPage(arg);
                return $"Page: {runtime.CurrentPage}\n";
            case "next":
                runtime.NextPage();
                return $"Page: {runtime.CurrentPage}\n";
            case "prev":
                runtime.PreviousPage();
                return $"Page: {runtime.CurrentPage}\n";
            case "brightness" when int.TryParse(arg, out var b):
                runtime.SetBrightness(b);
                return $"Brightness: {runtime.Brightness}%\n";
            case "sleep":
                runtime.Sleep();
                return "Asleep\n";
            case "screensaver":
                runtime.StartScreensaver();
                return "Screensaver on\n";
            case "wake":
                runtime.StopScreensaver();
                runtime.Wake();
                return "Awake\n";
            case "popup":
                overlay.Toggle();
                return "On-screen deck toggled\n";
            case "reconnect":
                runtime.ReconnectDeck();
                return "Reconnected\n";
            case "quit":
                lifetime.StopApplication();
                return "Stopping\n";
            case "connect":
                return ConnectCommand(arg);
            case "reload":
                profiles.Reload();
                return "Profile reloaded\n";
            default:
                return "Commands: status | page <name> | next | prev | brightness <0-100> | sleep | screensaver | wake | reconnect | reload | connect [list|revoke <app>] | quit\n";
        }
    }

    private string ConnectCommand(string arg)
    {
        var parts = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        switch (parts.FirstOrDefault()?.ToLowerInvariant())
        {
            case "revoke" when parts.Length == 2:
                return connect.Revoke(parts[1]) ? $"{parts[1]} may no longer connect.\n" : $"{parts[1]} is not connected.\n";
            case null:
            case "list":
                var apps = connect.Connected();
                return apps.Count == 0
                    ? "No app is allowed to connect.\n"
                    : string.Concat(apps.Select(a => $"{a.App,-20} {(a.Online ? "online " : "offline")} {a.Actions} actions, {a.Keys} keys shown  {a.Name}\n"));
            default:
                return "Usage: connect [list | revoke <app>]\n";
        }
    }

    public static async Task<int> SendAsync(string command)
    {
        NamedPipeClientStream connected;
        try
        {
            connected = await DeckPipe.ConnectAsync(DeckProtocol.PipeName, 2000);
        }
        catch (TimeoutException)
        {
            Console.Error.WriteLine("Dockhand is not running.");
            return 1;
        }
        await using var pipe = connected;
        using var reader = new StreamReader(pipe);
        await using var writer = new StreamWriter(pipe) { AutoFlush = true };
        await writer.WriteLineAsync(command);
        Console.Write(await reader.ReadToEndAsync());
        return 0;
    }
}
