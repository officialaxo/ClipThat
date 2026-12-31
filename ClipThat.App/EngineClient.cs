using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using ClipThat.Core;

namespace ClipThat.App;

/// <summary>Keeps the app connected to the engine, starting it when needed. Events arrive on the thread that called Start.</summary>
public sealed class EngineClient
{
    private StreamWriter? _writer;
    private bool _replaced, _handingOver;
    private NamedPipeClientStream? _pipe;

    public EngineState? State { get; private set; }
    public event Action? StateChanged;
    public event Action? QuitRequested;
    public event Action? Unavailable;

    public async void Start()
    {
        var failures = 0;
        while (failures < 3)
        {
            try
            {
                if (await RunAsync(() => failures = 0)) { QuitRequested?.Invoke(); return; }
            }
            catch (Exception e) when (e is IOException or TimeoutException or JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            _writer = null;
            failures++;
            await Task.Delay(500);
        }
        Unavailable?.Invoke();
    }

    public async void Send(CommandKind kind, string? target = null, bool value = false, RecordingSettings? recording = null, GameSettings? game = null)
    {
        if (_writer is not { } writer) return;
        try { await writer.WriteLineAsync(JsonSerializer.Serialize(new EngineCommand(kind, target, value, recording, game), WireJson.Default.EngineCommand)); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>Returns true when the user quit from the tray, false when the connection was lost.</summary>
    private async Task<bool> RunAsync(Action connected)
    {
        await using var pipe = new NamedPipeClientStream(".", AppPaths.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        if (!EngineRunning()) Process.Start(new ProcessStartInfo(AppPaths.EngineExe) { UseShellExecute = false })?.Dispose();
        await pipe.ConnectAsync(10000);
        if (!AppPipe.IsOurs(pipe)) throw new UnauthorizedAccessException();
        _pipe = pipe;
        _writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, leaveOpen: true);
        while (await reader.ReadLineAsync() is { } line)
        {
            var message = JsonSerializer.Deserialize(line, WireJson.Default.EngineMessage);
            if (message is { Quit: true }) return !_handingOver;
            if (message?.State is null) continue;
            if (message.State.Build != AppPaths.Build && !_replaced)
            {
                _replaced = true; // once only, so two versions can never keep replacing each other
                await OldVersion.CloseEngine(pipe);
                return false;
            }
            connected();
            State = message.State;
            StateChanged?.Invoke();
        }
        return false;
    }

    /// <summary>Asks Windows to run the engine as administrator, and lets it take over from the one running now. Nothing changes if the user says no.</summary>
    public async Task RestartAsAdministrator()
    {
        if (_handingOver || _pipe is not { } pipe) return;
        _handingOver = true;
        try
        {
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            var arguments = $"--replace {me.User!.Value}";
            if (Environment.GetEnvironmentVariable("CLIPTHAT_DATA") is { Length: > 0 }) arguments += $" --data \"{AppPaths.DataFolder}\"";
            await Task.Run(() => Process.Start(new ProcessStartInfo(AppPaths.EngineExe, arguments) { UseShellExecute = true, Verb = "runas" })?.Dispose());
            await OldVersion.CloseEngine(pipe);
            await Task.Delay(3000); // until the new one has answered
        }
        catch (System.ComponentModel.Win32Exception) { } // the user said no
        finally { _handingOver = false; }
    }

    private static bool EngineRunning()
    {
        try
        {
            if (!Mutex.TryOpenExisting(AppPaths.EngineMutex, out var mutex)) return false;
            mutex.Dispose();
        }
        catch (UnauthorizedAccessException) { } // it is there, running as administrator
        return true;
    }
}
