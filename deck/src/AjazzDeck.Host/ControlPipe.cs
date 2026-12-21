using System.IO.Pipes;
using AjazzDeck.Core.Configuration;
using AjazzDeck.Core.Runtime;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AjazzDeck.Host;

/// <summary>
/// Local control endpoint for "AjazzDeck ctl …". A named pipe only your user can open
/// (PipeOptions.CurrentUserOnly); no network port.
/// </summary>
public sealed class ControlPipe(DeckRuntime runtime, ProfileStore profiles, IHostApplicationLifetime lifetime, ILogger<ControlPipe> log) : BackgroundService
{
    public const string PipeName = "AjazzDeck.Control";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stoppingToken);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(stoppingToken);
                await writer.WriteAsync(Handle(line ?? ""));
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
        }
    }

    private string Handle(string line)
    {
        var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var arg = parts.Length > 1 ? parts[1] : "";
        switch (parts.FirstOrDefault()?.ToLowerInvariant())
        {
            case "status":
                return runtime.Describe();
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
            case "wake":
                runtime.Wake();
                return "Awake\n";
            case "quit":
                lifetime.StopApplication();
                return "Stopping\n";
            case "reload":
                profiles.Reload();
                return "Profile reloaded\n";
            default:
                return "Commands: status | page <name> | next | prev | brightness <0-100> | sleep | wake | reload | quit\n";
        }
    }

    public static async Task<int> SendAsync(string command)
    {
        await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(2000);
        }
        catch (TimeoutException)
        {
            Console.Error.WriteLine("AjazzDeck is not running.");
            return 1;
        }
        using var reader = new StreamReader(pipe);
        await using var writer = new StreamWriter(pipe) { AutoFlush = true };
        await writer.WriteLineAsync(command);
        Console.Write(await reader.ReadToEndAsync());
        return 0;
    }
}
