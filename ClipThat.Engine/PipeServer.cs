using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;
using ClipThat.Core;

namespace ClipThat.Engine;

/// <summary>Talks to the app window. Only programs run by the same Windows user can connect.</summary>
internal sealed class PipeServer(Action<EngineCommand> onCommand, Action<Action<EngineMessage>> onConnected)
{
    private readonly Lock _gate = new();
    private readonly List<Channel<EngineMessage>> _clients = [];

    public void Start() => _ = Task.Run(AcceptAsync);

    public void Broadcast(EngineMessage message)
    {
        lock (_gate) foreach (var client in _clients) client.Writer.TryWrite(message);
    }

    private async Task AcceptAsync()
    {
        while (true)
        {
            try
            {
                var pipe = AppPipe.Listen();
                await pipe.WaitForConnectionAsync();
                _ = ServeAsync(pipe);
            }
            catch (Exception e)
            {
                Log.Write($"Error: app connection failed. {e.Message}");
                await Task.Delay(1000);
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        var outgoing = Channel.CreateUnbounded<EngineMessage>();
        lock (_gate) _clients.Add(outgoing);
        try
        {
            await using (pipe)
            {
                var sending = SendAsync(pipe, outgoing.Reader);
                onConnected(message => outgoing.Writer.TryWrite(message));
                using var reader = new StreamReader(pipe, leaveOpen: true);
                while (await reader.ReadLineAsync() is { } line)
                    if (JsonSerializer.Deserialize(line, WireJson.Default.EngineCommand) is { } command) onCommand(command);
                outgoing.Writer.TryComplete();
                await sending;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or ObjectDisposedException) { }
        finally
        {
            lock (_gate) _clients.Remove(outgoing);
            outgoing.Writer.TryComplete();
        }
    }

    private static async Task SendAsync(Stream pipe, ChannelReader<EngineMessage> messages)
    {
        try
        {
            await foreach (var message in messages.ReadAllAsync())
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(message, WireJson.Default.EngineMessage);
                await pipe.WriteAsync((byte[])[.. bytes, (byte)'\n']);
                await pipe.FlushAsync();
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }
}
