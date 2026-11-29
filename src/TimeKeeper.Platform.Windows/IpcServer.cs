using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Contracts;
using Microsoft.Extensions.Logging;

namespace TimeKeeper.Platform.Windows;

// F1/F4/F5 + AD-7 + AD-17. Named Pipe server unique, surface IPC close.
// Protocole wire : chaque frame = JSON UTF-8 + NUL byte (0x00) comme délimiteur.
// Un client ouvre le pipe, écrit une IpcEnvelope, lit une IpcResponse, peut en
// envoyer d'autres sur la même connexion.
//
// Sécurité (issues #1/#2/#3):
//  - DACL : SYSTEM + Administrators FullControl, AuthenticatedUsers ReadWrite.
//  - Identité : résolue via RunAsClient sur le token du pipe client. Le champ
//    "sender" dans l'enveloppe JSON est logué si incohérent mais JAMAIS utilisé.
//  - AuthContext propagé au dispatcher pour le gatekeeping ParentOnly.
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
    private readonly string _pipeName;

    public IpcServer(ILogger<IpcServer> logger, IpcDispatcher dispatcher, string? pipeNameOverride = null)
    {
        _logger = logger;
        _dispatcher = dispatcher;
        _pipeName = string.IsNullOrEmpty(pipeNameOverride) ? PipeName : pipeNameOverride;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _logger.LogInformation("IPC server starting on pipe {Pipe} (DACL: SYSTEM+Admins=FullControl, AuthenticatedUsers=RW)", _pipeName);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var pipe = CreateSecuredServerStream();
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

    private NamedPipeServerStream CreateSecuredServerStream()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize,
            AccessControlType.Allow));
        // Le process serveur a besoin de CreateNewInstance pour toutes les
        // instances au-delà de la première. En prod le service tourne en SYSTEM
        // (déjà FullControl), mais en dev le process tourne sous un compte
        // utilisateur qui n'est pas forcément admin.
        using var currentIdentity = WindowsIdentity.GetCurrent();
        if (currentIdentity.User is not null)
        {
            security.AddAccessRule(new PipeAccessRule(
                currentIdentity.User,
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
        }

        return NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 0,
            outBufferSize: 0,
            pipeSecurity: security);
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var _ = pipe;

        // Résolution différée (issue #10 cause 2): ImpersonateNamedPipeClient
        // exige qu'au moins une frame ait été lue, sinon RunAsClient échoue
        // systématiquement et on retombe sur le fallback OpenProcessToken.
        PipeClientIdentity.ResolvedClient? resolved = null;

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

                        if (resolved is null)
                        {
                            resolved = PipeClientIdentity.TryResolve(pipe);
                            if (resolved is null)
                            {
                                _logger.LogWarning("IPC: could not resolve client identity after first frame, closing connection");
                                return;
                            }
                            _logger.LogDebug("IPC: client resolved sid={Sid} name={Name} session={Session} admin={Admin}",
                                resolved.UserSid, resolved.UserName, resolved.SessionId, resolved.IsAdministrator);
                        }

                        var response = await ProcessFrameAsync(frame, resolved).ConfigureAwait(false);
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

    private async Task<IpcResponse> ProcessFrameAsync(byte[] frame, PipeClientIdentity.ResolvedClient resolved)
    {
        try
        {
            using var doc = JsonDocument.Parse(frame);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString() ?? string.Empty;

            // Audit: si le client prétend un sender différent de l'identité OS,
            // on log — c'est soit un client ancien, soit une tentative de forge.
            if (root.TryGetProperty("sender", out var senderEl)
                && senderEl.ValueKind == JsonValueKind.Object
                && senderEl.TryGetProperty("userSid", out var sidEl)
                && sidEl.ValueKind == JsonValueKind.String)
            {
                var claimedSid = sidEl.GetString();
                if (!string.IsNullOrEmpty(claimedSid)
                    && !string.Equals(claimedSid, resolved.UserSid, StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning(
                        "IPC: envelope sender SID {Claimed} differs from OS-resolved {Resolved} on {Type} — using OS identity",
                        claimedSid, resolved.UserSid, type);
                }
            }

            string? authToken = null;
            if (root.TryGetProperty("authToken", out var tokenEl) && tokenEl.ValueKind == JsonValueKind.String)
            {
                authToken = tokenEl.GetString();
            }

            var auth = new AuthContext(
                resolved.UserSid,
                resolved.UserName,
                resolved.SessionId,
                resolved.IsAdministrator,
                authToken);

            var resolvedSender = new IpcSender(resolved.SessionId, resolved.UserSid);
            var payload = root.TryGetProperty("payload", out var p) ? (JsonElement?)p : null;
            return await _dispatcher.DispatchAsync(type, resolvedSender, payload, auth).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            return new IpcResponse(false, ResultCode.InternalError, "Invalid JSON: " + ex.Message, null);
        }
    }
}
