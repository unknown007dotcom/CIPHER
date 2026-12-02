using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CIPHER.Core;

namespace CIPHER.Brain;

/// <summary>
/// Loopback-only (<c>127.0.0.1</c> / <c>localhost</c> / <c>::1</c>) lightweight SLM client for
/// local <c>llama-server.exe</c> GGUF models or local Ollama. Hard-blocks any non-loopback
/// URL so the offline brain can never send a single byte off the user's machine.
/// </summary>
public sealed class LocalSlmClient
{
    private const int MaxResponseBytes = 256 * 1024;

    private static readonly string SystemPrompt =
        "You are CIPHER's local offline PC operator brain (like JARVIS). " +
        "Translate the user's request into either deterministic CIPHER commands OR a brief spoken answer.\n" +
        "Valid CIPHER commands include:\n" +
        "- open <app>\n- close <app>\n- close unresponsive <app>\n- switch to <window>\n" +
        "- list open windows\n- list installed apps [filter]\n- what is on my screen\n" +
        "- start screen tracking / stop screen tracking\n" +
        "- minimize <window> / maximize <window> / restore window <window> / snap <window> left|right / minimize all windows\n" +
        "- set volume to <0-100> / volume up / volume down / mute / unmute\n" +
        "- take screenshot\n- read clipboard / copy text <text> to clipboard\n" +
        "- open <wifi|bluetooth|sound|display|battery|storage|windows update> settings\n" +
        "- lock pc / sleep pc\n- check system health / list top processes\n" +
        "- find file <query> / find and open <query> / read file <path>\n" +
        "- type <text> / press <keys> / click <button> in <window> / read window <window> / ocr window <window>\n" +
        "- open website <url> / read page text / browser click <el> / browser fill <field> with <val>\n" +
        "Rules:\n" +
        "1. If the user wants one or more PC actions, output ONLY lines starting with 'COMMAND: <valid command>' (up to 5 lines).\n" +
        "2. Never invent shell commands ('run command ...' is forbidden).\n" +
        "3. If the user is asking a general question that needs no PC action, output 'ANSWER: <concise helpful reply>'.";

    private readonly HttpClient _httpClient;
    private DateTimeOffset _unreachableUntil = DateTimeOffset.MinValue;
    private string _unreachableEndpoint = string.Empty;

    public LocalSlmClient(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public static bool IsLoopbackEndpoint(string? baseUrl, out Uri? normalizedUri)
    {
        normalizedUri = null;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return false;
        }

        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var host = uri.DnsSafeHost;
        var isLoopback = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                         (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));
        if (!isLoopback)
        {
            return false;
        }

        normalizedUri = uri;
        return true;
    }

    public async Task<BrainResolution> TryInferAsync(
        string baseUrl,
        string model,
        string userInput,
        CommandContext commandContext,
        BrainContext brainContext,
        DeterministicCommandParser parser,
        bool skipTcpProbe = false,
        CancellationToken cancellationToken = default)
    {
        if (!IsLoopbackEndpoint(baseUrl, out var endpointUri) || endpointUri is null)
        {
            throw new InvalidOperationException(
                $"LocalBrainEndpoint '{baseUrl}' must be a loopback address (127.0.0.1, ::1, or localhost). Off-device URLs are refused by CIPHER.Brain.");
        }

        if (!skipTcpProbe)
        {
            if (string.Equals(_unreachableEndpoint, endpointUri.Authority, StringComparison.OrdinalIgnoreCase) &&
                DateTimeOffset.UtcNow < _unreachableUntil)
            {
                return new BrainResolution(BrainResolutionKind.None);
            }

            if (!await IsPortListeningAsync(endpointUri.Port, cancellationToken).ConfigureAwait(false))
            {
                _unreachableEndpoint = endpointUri.Authority;
                _unreachableUntil = DateTimeOffset.UtcNow.AddSeconds(15);
                return new BrainResolution(BrainResolutionKind.None);
            }
        }

        var completionsUrl = endpointUri.AbsoluteUri.TrimEnd('/') + "/chat/completions";
        var contextLine =
            $"[PC Context: ActiveWindow='{brainContext.ActiveWindowTitle ?? "none"}', " +
            $"LastFile='{brainContext.LastMatchedFilePath ?? "none"}', " +
            $"Status='{brainContext.SystemStatusBrief ?? "nominal"}']\n" +
            $"User request: {userInput}";

        var payload = JsonSerializer.Serialize(new
        {
            model = string.IsNullOrWhiteSpace(model) ? "local-model" : model,
            temperature = 0.1,
            max_tokens = 256,
            messages = new object[]
            {
                new { role = "system", content = SystemPrompt },
                new { role = "user", content = contextLine }
            }
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, completionsUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        using var response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return new BrainResolution(BrainResolutionKind.None);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[MaxResponseBytes];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        var json = Encoding.UTF8.GetString(buffer, 0, total);
        var content = ExtractAssistantText(json);
        if (string.IsNullOrWhiteSpace(content))
        {
            return new BrainResolution(BrainResolutionKind.None);
        }

        return ParseSlmReply(content, commandContext, parser);
    }

    private static BrainResolution ParseSlmReply(
        string reply,
        CommandContext commandContext,
        DeterministicCommandParser parser)
    {
        var validCommands = new List<string>();
        var answerLines = new List<string>();

        foreach (var rawLine in reply.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("COMMAND:", StringComparison.OrdinalIgnoreCase))
            {
                var candidate = line["COMMAND:".Length..].Trim();
                var parsed = parser.Parse(candidate, commandContext);
                if (parsed.Intent != IntentKind.Unknown && parsed.Intent != IntentKind.RunCommand)
                {
                    validCommands.Add(candidate);
                }
            }
            else if (line.StartsWith("ANSWER:", StringComparison.OrdinalIgnoreCase))
            {
                var ans = line["ANSWER:".Length..].Trim();
                if (ans.Length > 0)
                {
                    answerLines.Add(ans);
                }
            }
            else
            {
                answerLines.Add(line);
            }
        }

        if (validCommands.Count == 1)
        {
            return new BrainResolution(
                BrainResolutionKind.SingleCommand,
                ResolvedCommandText: validCommands[0],
                EngineName: "LocalSLM",
                Confidence: 0.88);
        }

        if (validCommands.Count > 1)
        {
            var capped = validCommands.Take(WorkflowRunner.MaxSteps).ToList();
            return new BrainResolution(
                BrainResolutionKind.Workflow,
                ResolvedCommandText: WorkflowSyntax.FormatWorkflowCommand(capped),
                WorkflowSteps: capped,
                EngineName: "LocalSLM",
                Confidence: 0.88);
        }

        if (answerLines.Count > 0)
        {
            return new BrainResolution(
                BrainResolutionKind.DirectAnswer,
                DirectResponse: string.Join(" ", answerLines),
                EngineName: "LocalSLM",
                Confidence: 0.8);
        }

        return new BrainResolution(BrainResolutionKind.None);
    }

    private static string? ExtractAssistantText(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content))
            {
                return content.GetString();
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static async Task<bool> IsPortListeningAsync(int port, CancellationToken cancellationToken)
    {
        if (port <= 0 || port > 65535)
        {
            return false;
        }

        try
        {
            using var tcp = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(250));
            await tcp.ConnectAsync(IPAddress.Loopback, port, timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
