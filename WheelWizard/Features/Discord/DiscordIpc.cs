using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace WheelWizard.Discord;

/// <summary>Talks to the Discord client running on this PC, over the named pipe it listens on. Nothing goes over the network.</summary>
internal sealed class DiscordIpc : IDisposable
{
    private const int Handshake = 0;
    private const int Frame = 1;
    private const int Close = 2;
    private const int Ping = 3;
    private const int Pong = 4;

    // Discord takes the first free one, so another client may hold the lower numbers.
    private const int Pipes = 10;
    private const int LargestReply = 1 << 20;

    private readonly SemaphoreSlim _writing = new(1, 1);
    private NamedPipeClientStream? _pipe;

    public bool IsConnected => _pipe is { IsConnected: true };

    /// <summary>Someone's invite was accepted here. Gives the secret that came with it, on a background thread.</summary>
    public event Action<string>? Joined;

    /// <summary>False when Discord is not running.</summary>
    public async Task<bool> ConnectAsync(string applicationId, CancellationToken token)
    {
        Dispose();
        for (var number = 0; number < Pipes; number++)
        {
            var pipe = new NamedPipeClientStream(".", $"discord-ipc-{number}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(100, token);
                _pipe = pipe;
                await SendAsync(pipe, Handshake, JsonSerializer.Serialize(new { v = 1, client_id = applicationId }), token);
                // Discord says it is ready before it takes anything else.
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    limit.CancelAfter(TimeSpan.FromSeconds(5));
                    if ((await ReadAsync(pipe, limit.Token)).Opcode == Close)
                        throw new IOException("Discord closed the connection.");
                }
                _ = ListenAsync(pipe, token);
                await SendAsync(
                    pipe,
                    Frame,
                    JsonSerializer.Serialize(
                        new
                        {
                            cmd = "SUBSCRIBE",
                            evt = "ACTIVITY_JOIN",
                            nonce = Guid.NewGuid().ToString(),
                        }
                    ),
                    token
                );
                return true;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                pipe.Dispose();
                _pipe = null;
            }
        }
        return false;
    }

    /// <param name="activity">What to show, or null to show nothing.</param>
    public Task SetActivityAsync(object? activity, CancellationToken token) =>
        SendAsync(
            _pipe ?? throw new IOException("Not connected to Discord."),
            Frame,
            JsonSerializer.Serialize(
                new
                {
                    cmd = "SET_ACTIVITY",
                    args = new { pid = Environment.ProcessId, activity },
                    nonce = Guid.NewGuid().ToString(),
                }
            ),
            token
        );

    // Reads all the time: answers have to be taken or the pipe fills up, and an accepted invite comes on its own.
    private async Task ListenAsync(NamedPipeClientStream pipe, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var (opcode, body) = await ReadAsync(pipe, token);
                if (opcode == Close)
                    break;
                if (opcode == Ping)
                    await SendAsync(pipe, Pong, Encoding.UTF8.GetString(body), token);
                else if (opcode == Frame && JoinSecretOf(body) is { } secret)
                    Joined?.Invoke(secret);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or JsonException) { }
        // Gone, so the next round connects again.
        pipe.Dispose();
    }

    private static string? JoinSecretOf(byte[] body)
    {
        using var message = JsonDocument.Parse(body);
        var root = message.RootElement;
        return
            root.TryGetProperty("evt", out var evt)
            && evt.ValueKind == JsonValueKind.String
            && evt.GetString() == "ACTIVITY_JOIN"
            && root.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("secret", out var secret)
            && secret.ValueKind == JsonValueKind.String
            ? secret.GetString()
            : null;
    }

    private async Task SendAsync(NamedPipeClientStream pipe, int opcode, string json, CancellationToken token)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var message = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(message, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(4), body.Length);
        body.CopyTo(message, 8);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        await _writing.WaitAsync(limit.Token);
        try
        {
            await pipe.WriteAsync(message, limit.Token);
        }
        finally
        {
            _writing.Release();
        }
    }

    private static async Task<(int Opcode, byte[] Body)> ReadAsync(NamedPipeClientStream pipe, CancellationToken token)
    {
        var header = new byte[8];
        await pipe.ReadExactlyAsync(header, token);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (length is < 0 or > LargestReply)
            throw new IOException("Discord answered something else than expected.");
        var body = new byte[length];
        await pipe.ReadExactlyAsync(body, token);
        return (BinaryPrimitives.ReadInt32LittleEndian(header), body);
    }

    public void Dispose()
    {
        _pipe?.Dispose();
        _pipe = null;
    }
}
