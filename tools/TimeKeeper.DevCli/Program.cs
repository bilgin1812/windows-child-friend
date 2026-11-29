using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Contracts;

namespace TimeKeeper.DevCli;

// Petit client ligne-de-commande pour exercer le pipe IPC pendant le dev.
// Scénario type: `--project tools/TimeKeeper.DevCli -- auth 1234` puis
// `-- call GrantBonus '{"userSid":"...","minutes":30}'`.
// Le token de session parent est stocké dans %TEMP%\timekeeper-devcli-token.txt
// — n'est PAS un secret long-terme, juste un token TTL 15 min lié au SID OS.
internal static class Program
{
    private const string DefaultProdPipe = "windows-child-friend-timekeeper";
    private const string DefaultDevPipe = "windows-child-friend-timekeeper-dev";
    private const byte FrameDelimiter = 0x00;
    private const string TokenFileName = "timekeeper-devcli-token.txt";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private static async Task<int> Main(string[] args)
    {
        try
        {
            var opts = Options.Parse(args);
            return opts.Command switch
            {
                "auth" => await RunAuthAsync(opts),
                "call" => await RunCallAsync(opts),
                "logout" => RunLogout(),
                "help" or "--help" or "-h" => PrintHelp(),
                _ => PrintHelp(1),
            };
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return PrintHelp(2);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"unexpected: {ex.GetType().Name}: {ex.Message}");
            return 3;
        }
    }

    private static async Task<int> RunAuthAsync(Options opts)
    {
        if (opts.Positional.Count < 2)
        {
            Console.Error.WriteLine("usage: auth <pin>");
            return 2;
        }
        var pin = opts.Positional[1];
        var resp = await SendAsync(opts.PipeName, IpcMessageTypes.CheckPin, new CheckPinPayload(pin), authToken: null);
        PrintResponse(resp);
        if (!resp.Ok || resp.Payload is not JsonElement el) return 1;

        var result = JsonSerializer.Deserialize<CheckPinResult>(el.GetRawText(), Json);
        if (result is null || string.IsNullOrEmpty(result.AuthToken))
        {
            Console.Error.WriteLine("auth: no token in CheckPin response");
            return 1;
        }
        File.WriteAllText(TokenPath(), result.AuthToken);
        Console.WriteLine($"-> token saved to {TokenPath()}  (expires at {result.ExpiresAtUtc:u})");
        return 0;
    }

    private static async Task<int> RunCallAsync(Options opts)
    {
        if (opts.Positional.Count < 2)
        {
            Console.Error.WriteLine("usage: call <messageType> [<jsonPayload>]");
            return 2;
        }
        var type = opts.Positional[1];
        object? payload = null;
        if (opts.Positional.Count >= 3)
        {
            var raw = opts.Positional[2];
            try
            {
                using var doc = JsonDocument.Parse(raw);
                payload = doc.RootElement.Clone();
            }
            catch (JsonException ex)
            {
                Console.Error.WriteLine($"call: invalid JSON payload: {ex.Message}");
                return 2;
            }
        }

        var token = LoadTokenOrNull();
        var resp = await SendAsync(opts.PipeName, type, payload, token);
        PrintResponse(resp);
        return resp.Ok ? 0 : 1;
    }

    private static int RunLogout()
    {
        var path = TokenPath();
        if (File.Exists(path)) File.Delete(path);
        Console.WriteLine($"-> cleared {path}");
        return 0;
    }

    private static async Task<IpcResponse> SendAsync(string pipeName, string type, object? payload, string? authToken)
    {
        using var pipe = new NamedPipeClientStream(
            ".", pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous,
            TokenImpersonationLevel.Impersonation);
        try
        {
            await pipe.ConnectAsync(3000);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException($"cannot connect to pipe '{pipeName}' — is the service running? (try: dotnet run --project src/TimeKeeper.Service -- --dev)");
        }

        var envelope = new IpcEnvelope(type, new IpcSender(0, string.Empty), DateTimeOffset.UtcNow, payload, authToken);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, Json);
        await pipe.WriteAsync(bytes);
        await pipe.WriteAsync(new[] { FrameDelimiter });
        await pipe.FlushAsync();

        return await ReadFrameAsync(pipe);
    }

    private static async Task<IpcResponse> ReadFrameAsync(NamedPipeClientStream pipe)
    {
        using var buffer = new MemoryStream();
        var tmp = new byte[4096];
        while (true)
        {
            var read = await pipe.ReadAsync(tmp.AsMemory(0, tmp.Length));
            if (read == 0) throw new IOException("pipe closed before frame complete");
            for (var i = 0; i < read; i++)
            {
                if (tmp[i] == FrameDelimiter)
                {
                    var resp = JsonSerializer.Deserialize<IpcResponse>(buffer.ToArray(), Json);
                    return resp ?? new IpcResponse(false, ResultCode.InternalError, "empty response", null);
                }
                buffer.WriteByte(tmp[i]);
            }
        }
    }

    private static void PrintResponse(IpcResponse resp)
    {
        Console.WriteLine($"ok={resp.Ok} code={resp.Code} message={resp.Message ?? "<none>"}");
        if (resp.Payload is not null)
        {
            var text = resp.Payload is JsonElement el
                ? JsonSerializer.Serialize(el, Json)
                : JsonSerializer.Serialize(resp.Payload, Json);
            Console.WriteLine("payload:");
            Console.WriteLine(text);
        }
    }

    private static string TokenPath() => Path.Combine(Path.GetTempPath(), TokenFileName);

    private static string? LoadTokenOrNull()
    {
        var path = TokenPath();
        if (!File.Exists(path)) return null;
        var token = File.ReadAllText(path).Trim();
        return string.IsNullOrEmpty(token) ? null : token;
    }

    private static int PrintHelp(int exitCode = 0)
    {
        Console.WriteLine("""
            timekeeper-devcli — dev/debug client for the windows-child-friend IPC pipe.

            Usage:
              timekeeper-devcli [--prod | --pipe <name>] auth <pin>
              timekeeper-devcli [--prod | --pipe <name>] call <messageType> [<jsonPayload>]
              timekeeper-devcli logout
              timekeeper-devcli help

            Options:
              --prod            Use the production pipe (windows-child-friend-timekeeper).
              --pipe <name>     Use an explicit pipe name.
              Default           windows-child-friend-timekeeper-dev (dev mode).

            Examples:
              timekeeper-devcli call GetHealth
              timekeeper-devcli call GetAuthState
              timekeeper-devcli auth 1234
              timekeeper-devcli call GetConfig
              timekeeper-devcli call GrantBonus '{"userSid":"S-1-5-21-...","minutes":30,"reason":"test"}'
              timekeeper-devcli logout

            Token (from auth) is stored at %TEMP%\timekeeper-devcli-token.txt and
            attached automatically to every `call`. It expires 15 min after last use.
            """);
        return exitCode;
    }

    private sealed class Options
    {
        public string Command { get; private set; } = "help";
        public string PipeName { get; private set; } = DefaultDevPipe;
        public List<string> Positional { get; } = new();

        public static Options Parse(string[] args)
        {
            var o = new Options();
            if (args.Length == 0) return o;

            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (a == "--prod") { o.PipeName = DefaultProdPipe; continue; }
                if (a == "--pipe")
                {
                    if (i + 1 >= args.Length) throw new ArgumentException("--pipe needs a value");
                    o.PipeName = args[++i]; continue;
                }
                o.Positional.Add(a);
            }
            if (o.Positional.Count > 0) o.Command = o.Positional[0];
            return o;
        }
    }
}
