using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Contracts;
using Microsoft.Extensions.Logging;

namespace TimeKeeper.Platform.Windows;

// F1/F4/F5 + AD-7 + AD-17. Named Pipe server unique, surface IPC close.
// Protocole wire : chaque frame = JSON UTF-8 + NUL byte (0x00) comme délimiteur.
// Un client ouvre le pipe, écrit une IpcEnvelope, lit une IpcResponse, peut en
// envoyer d'autres sur la même connexion.
public sealed class IpcServer
{
    public const string PipeName = "windows-child-friend-timekeeper";
    public static readonly byte FrameDelimiter = 0x00;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly ILogger<IpcServer> _logger;
    private readonly IpcDispatcher _dispatcher;

    public IpcServer(ILogger<IpcServer> logger, IpcDispatcher dispatcher)
    {
        _logger = logger;
        _dispatcher = dispatcher;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _logger.LogInformation("IPC server starting on pipe {Pipe}", PipeName);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => HandleConnectionAsync(pipe, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "IPC listener error");
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var _ = pipe;
        var buffer = new MemoryStream();
        var tmp = new byte[4096];

        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                var read = await pipe.ReadAsync(tmp.AsMemory(0, tmp.Length), ct).ConfigureAwait(false);
                if (read == 0) break;
                for (var i = 0; i < read; i++)
                {
                    if (tmp[i] == FrameDelimiter)
                    {
                        var frame = buffer.ToArray();
                        buffer.SetLength(0);
                        var response = await ProcessFrameAsync(frame).ConfigureAwait(false);
                        var payload = JsonSerializer.SerializeToUtf8Bytes(response, Json);
                        await pipe.WriteAsync(payload, ct).ConfigureAwait(false);
                        await pipe.WriteAsync(new[] { FrameDelimiter }, ct).ConfigureAwait(false);
                        await pipe.FlushAsync(ct).ConfigureAwait(false);
                    }
                    else
                    {
                        buffer.WriteByte(tmp[i]);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "IPC connection terminated unexpectedly");
        }
    }

    private async Task<IpcResponse> ProcessFrameAsync(byte[] frame)
    {
        try
        {
            using var doc = JsonDocument.Parse(frame);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString() ?? string.Empty;
            var senderEl = root.GetProperty("sender");
            var sender = new IpcSender(
                senderEl.GetProperty("sessionId").GetInt32(),
                senderEl.GetProperty("userSid").GetString() ?? string.Empty);
            var payload = root.TryGetProperty("payload", out var p) ? (JsonElement?)p : null;
            return await _dispatcher.DispatchAsync(type, sender, payload).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            return new IpcResponse(false, ResultCode.InternalError, "Invalid JSON: " + ex.Message, null);
        }
    }
}
