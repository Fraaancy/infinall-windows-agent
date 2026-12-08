using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Infinall.WindowsAgent;

/// <summary>
/// Ponte verso il client MCP (per esempio Infinall): conserva le capability dichiarate
/// durante l'initialize e permette al server di inviare richieste al client,
/// come sampling/createMessage. Serve a verificare se il client puo' generare
/// risposte su richiesta del server.
/// </summary>
public sealed class ClientBridge
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly ConcurrentDictionary<Guid, Channel<string>> _streams = new();
    private long _counter;

    public string? ClientName { get; private set; }
    public string? ClientVersion { get; private set; }
    public string? ProtocolVersion { get; private set; }
    public string? RawCapabilities { get; private set; }
    public bool SupportsSampling { get; private set; }
    public bool SupportsRoots { get; private set; }
    public bool SupportsElicitation { get; private set; }
    public DateTimeOffset? InitializedAt { get; private set; }

    public bool HasStream => !_streams.IsEmpty;
    public int StreamCount => _streams.Count;

    /// <summary>Legge e conserva quello che il client dichiara di saper fare.</summary>
    public void CaptureInitialize(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object) return;
        InitializedAt = DateTimeOffset.Now;

        if (parameters.TryGetProperty("protocolVersion", out var protocol) && protocol.ValueKind == JsonValueKind.String)
            ProtocolVersion = protocol.GetString();

        if (parameters.TryGetProperty("clientInfo", out var info) && info.ValueKind == JsonValueKind.Object)
        {
            ClientName = info.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
            ClientVersion = info.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String ? version.GetString() : null;
        }

        if (parameters.TryGetProperty("capabilities", out var capabilities) && capabilities.ValueKind == JsonValueKind.Object)
        {
            RawCapabilities = capabilities.GetRawText();
            SupportsSampling = capabilities.TryGetProperty("sampling", out var sampling) && sampling.ValueKind is not JsonValueKind.Null;
            SupportsRoots = capabilities.TryGetProperty("roots", out var roots) && roots.ValueKind is not JsonValueKind.Null;
            SupportsElicitation = capabilities.TryGetProperty("elicitation", out var elicitation) && elicitation.ValueKind is not JsonValueKind.Null;
        }
        else
        {
            RawCapabilities = "{}";
            SupportsSampling = false;
            SupportsRoots = false;
            SupportsElicitation = false;
        }
    }

    public Guid AddStream(Channel<string> channel)
    {
        var id = Guid.NewGuid();
        _streams[id] = channel;
        return id;
    }

    public void RemoveStream(Guid id) => _streams.TryRemove(id, out _);

    /// <summary>Invia una richiesta JSON-RPC al client e attende la sua risposta.</summary>
    public async Task<JsonNode?> SendRequestAsync(string method, object parameters, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!HasStream)
            throw new InvalidOperationException(
                "Nessun canale aperto verso il client MCP: il client non ha aperto uno stream SSE, " +
                "quindi il server non puo' inviargli richieste. Il client deve chiamare GET /mcp con " +
                "Accept: text/event-stream, oppure accettare SSE nella risposta della chiamata al tool.");

        var id = $"srv-{Interlocked.Increment(ref _counter)}";
        var completion = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;

        var payload = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
        var delivered = false;
        foreach (var stream in _streams.Values)
            delivered |= stream.Writer.TryWrite(payload);

        if (!delivered)
        {
            _pending.TryRemove(id, out _);
            throw new InvalidOperationException("Impossibile scrivere sul canale verso il client MCP.");
        }

        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waiting.CancelAfter(timeout);

        try
        {
            return await completion.Task.WaitAsync(waiting.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            throw new TimeoutException($"Il client MCP non ha risposto a {method} entro {timeout.TotalSeconds:0} secondi.");
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Collega una risposta JSON-RPC in arrivo alla richiesta che la stava aspettando.</summary>
    public bool TryResolveResponse(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object) return false;
        if (message.TryGetProperty("method", out _)) return false;
        if (!message.TryGetProperty("id", out var idElement)) return false;

        var id = idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : idElement.GetRawText();
        if (string.IsNullOrEmpty(id) || !_pending.TryRemove(id, out var completion)) return false;

        if (message.TryGetProperty("error", out var error))
        {
            completion.TrySetException(new InvalidOperationException($"Il client MCP ha risposto con un errore: {error.GetRawText()}"));
            return true;
        }

        completion.TrySetResult(message.TryGetProperty("result", out var result) ? JsonNode.Parse(result.GetRawText()) : null);
        return true;
    }

    public object Summary() => new
    {
        name = ClientName,
        version = ClientVersion,
        protocolVersion = ProtocolVersion,
        declaredCapabilities = RawCapabilities,
        sampling = SupportsSampling,
        roots = SupportsRoots,
        elicitation = SupportsElicitation,
        openStreams = StreamCount,
        canReceiveServerRequests = HasStream,
        initializedAt = InitializedAt
    };
}
