using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Contracts;


namespace UserAgent.App;

// Client Named Pipe. Une connexion persistante avec frame-delimiter 0x00.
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
    private readonly string _userSid;
    private readonly int _sessionId;

    public IpcClient()
    {
        _userSid = WindowsIdentity.GetCurrent().User?.Value ?? "unknown";
        _sessionId = System.Diagnostics.Process.GetCurrentProcess().SessionId;
    }

    public string UserSid => _userSid;
    public int SessionId => _sessionId;

    public async Task<IpcResponse> SendAsync(string type, object? payload, CancellationToken ct)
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

            var envelope = new IpcEnvelope(type, new IpcSender(_sessionId, _userSid), DateTimeOffset.UtcNow, payload);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, Json);
            await _pipe.WriteAsync(bytes, ct).ConfigureAwait(false);
            await _pipe.WriteAsync(new[] { FrameDelimiter }, ct).ConfigureAwait(false);
            await _pipe.FlushAsync(ct).ConfigureAwait(false);

            var response = await ReadFrameAsync(_pipe, ct).ConfigureAwait(false);
            return response;
        }
        catch (Exception)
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
