using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Contracts;

namespace ParentConfig.App;

public sealed class IpcClient : IAsyncDisposable
{
    public const string PipeName = "windows-child-friend-timekeeper";
    public const byte FrameDelimiter = 0x00;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    private NamedPipeClientStream? _pipe;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private string? _authToken;

    // Sender conservé sur le wire pour compat; le serveur l'ignore depuis le
    // patch sécurité (issue #3) et résout l'identité via le token du pipe.
    private static readonly IpcSender PlaceholderSender = new(0, string.Empty);

    public void SetAuthToken(string? token) => _authToken = token;
    public bool HasAuthToken => !string.IsNullOrEmpty(_authToken);

    public async Task<IpcResponse> SendAsync(string type, object? payload, CancellationToken ct = default)
    {
        await _mutex.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_pipe is null || !_pipe.IsConnected)
            {
                _pipe?.Dispose();
                // TokenImpersonationLevel.Impersonation requis pour que
                // RunAsClient côté serveur puisse résoudre l'identité (issue #10).
                _pipe = new NamedPipeClientStream(
                    ".", PipeName,
                    PipeDirection.InOut,
                    PipeOptions.Asynchronous,
                    TokenImpersonationLevel.Impersonation);
                await _pipe.ConnectAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }

            var envelope = new IpcEnvelope(type, PlaceholderSender, DateTimeOffset.UtcNow, payload, _authToken);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, Json);
            await _pipe.WriteAsync(bytes, ct).ConfigureAwait(false);
            await _pipe.WriteAsync(new[] { FrameDelimiter }, ct).ConfigureAwait(false);
            await _pipe.FlushAsync(ct).ConfigureAwait(false);

            return await ReadFrameAsync(_pipe, ct).ConfigureAwait(false);
        }
        catch
        {
            _pipe?.Dispose();
            _pipe = null;
            throw;
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<T?> SendTypedAsync<T>(string type, object? payload, CancellationToken ct = default)
    {
        var resp = await SendAsync(type, payload, ct).ConfigureAwait(false);
        if (!resp.Ok || resp.Payload is null) return default;
        var json = resp.Payload switch
        {
            JsonElement el => el.GetRawText(),
            _ => JsonSerializer.Serialize(resp.Payload, Json),
        };
        return JsonSerializer.Deserialize<T>(json, Json);
    }

    private static async Task<IpcResponse> ReadFrameAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var tmp = new byte[4096];
        while (true)
        {
            var read = await pipe.ReadAsync(tmp.AsMemory(0, tmp.Length), ct).ConfigureAwait(false);
            if (read == 0) throw new IOException("pipe closed");
            for (var i = 0; i < read; i++)
            {
                if (tmp[i] == FrameDelimiter)
                {
                    var response = JsonSerializer.Deserialize<IpcResponse>(buffer.ToArray(), Json);
                    return response ?? new IpcResponse(false, ResultCode.InternalError, "empty response", null);
                }
                buffer.WriteByte(tmp[i]);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_pipe is not null)
        {
            await _pipe.DisposeAsync().ConfigureAwait(false);
            _pipe = null;
        }
    }
}
