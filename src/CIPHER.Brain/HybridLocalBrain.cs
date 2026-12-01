using CIPHER.Core;

namespace CIPHER.Brain;

/// <summary>
/// Two-tier offline local AI brain:
/// <list type="number">
///   <item>Sub-millisecond <see cref="EmbeddedNeuralIntentBrain"/> (0 MB overhead, always ready)</item>
///   <item>Loopback <see cref="LocalSlmClient"/> + <see cref="LocalSlmProcessManager"/> (local GGUF <c>llama-server</c> or local Ollama on <c>127.0.0.1</c>)</item>
/// </list>
/// </summary>
public sealed class HybridLocalBrain : ILocalBrain, IAsyncDisposable
{
    private readonly EmbeddedNeuralIntentBrain _embeddedBrain;
    private readonly LocalSlmClient _slmClient;
    private readonly LocalSlmProcessManager _slmManager;
    private readonly Func<(bool Enabled, string Endpoint, string Model)> _optionsProvider;
    private readonly DeterministicCommandParser _parser;
    private readonly bool _skipSlmTcpProbe;

    public HybridLocalBrain(
        Func<(bool Enabled, string Endpoint, string Model)>? optionsProvider = null,
        LocalSlmClient? slmClient = null,
        LocalSlmProcessManager? slmManager = null,
        DeterministicCommandParser? parser = null,
        bool skipSlmTcpProbe = false)
    {
        _parser = parser ?? new DeterministicCommandParser();
        _embeddedBrain = new EmbeddedNeuralIntentBrain(_parser);
        _slmClient = slmClient ?? new LocalSlmClient();
        _slmManager = slmManager ?? new LocalSlmProcessManager();
        _optionsProvider = optionsProvider ?? (() => (true, "http://127.0.0.1:11434/v1", "qwen2.5:0.5b"));
        _skipSlmTcpProbe = skipSlmTcpProbe;
    }

    public string ActiveBackendName =>
        _slmManager.HasStagedGgufModel(out _, out var gguf, out _) && gguf is not null
            ? $"Hybrid Local Brain (EmbeddedNLU + {Path.GetFileName(gguf)})"
            : "Hybrid Local Brain (EmbeddedNLU + Loopback SLM)";

    public async Task<BrainResolution> ResolveAsync(
        string naturalInput,
        CommandContext commandContext,
        BrainContext brainContext,
        CancellationToken cancellationToken = default)
    {
        var (enabled, configuredEndpoint, configuredModel) = _optionsProvider();
        if (!enabled || string.IsNullOrWhiteSpace(naturalInput))
        {
            return new BrainResolution(BrainResolutionKind.None);
        }

        // Tier 1: Fast embedded semantic NLU & slot extractor (< 1 ms, zero RAM overhead).
        var embedded = _embeddedBrain.Resolve(naturalInput, commandContext, brainContext);
        if (embedded.Kind != BrainResolutionKind.None && embedded.Confidence >= 0.65)
        {
            return embedded;
        }

        // Tier 2: Local GGUF llama-server subprocess (if staged) or loopback Ollama/SLM server.
        try
        {
            var managedUrl = await _slmManager.EnsureStartedAndGetBaseUrlAsync(cancellationToken).ConfigureAwait(false);
            var targetUrl = managedUrl ?? configuredEndpoint;
            if (LocalSlmClient.IsLoopbackEndpoint(targetUrl, out _))
            {
                var slmResult = await _slmClient.TryInferAsync(
                    targetUrl,
                    configuredModel,
                    naturalInput,
                    commandContext,
                    brainContext,
                    _parser,
                    skipTcpProbe: _skipSlmTcpProbe || managedUrl is not null,
                    cancellationToken).ConfigureAwait(false);

                if (slmResult.Kind != BrainResolutionKind.None)
                {
                    return slmResult;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Fall back cleanly to embedded NLU when no local SLM server is running.
        }

        return embedded;
    }

    public ValueTask DisposeAsync() => _slmManager.DisposeAsync();
}
