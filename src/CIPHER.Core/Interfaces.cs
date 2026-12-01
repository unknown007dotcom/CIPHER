namespace CIPHER.Core;

/// <summary>Converts natural-language or structured text into a deterministic command.</summary>
public interface ICommandParser
{
    ParsedCommand Parse(string input, CommandContext? context = null);
}

/// <summary>Executes one or more related command intents.</summary>
public interface IActionExecutor
{
    bool CanExecute(ParsedCommand command);

    Task<ActionResult> ExecuteAsync(
        ParsedCommand command,
        CommandContext context,
        CancellationToken cancellationToken);
}

/// <summary>Evaluates whether a parsed command may run and whether approval is required.</summary>
public interface IActionPolicy
{
    PolicyDecision Evaluate(ParsedCommand command, CommandContext context);
}

/// <summary>Requests explicit user approval for a policy-controlled action.</summary>
public interface IConfirmationService
{
    Task<bool> ConfirmAsync(
        ParsedCommand command,
        PolicyDecision decision,
        CancellationToken cancellationToken);
}

/// <summary>
/// Lazy, offline screen/image OCR fallback used only when UI Automation cannot read a
/// custom-rendered window or when the user explicitly requests image/window OCR.
/// </summary>
public interface IVisionCaptureService
{
    bool IsAvailable { get; }

    string UnavailableReason { get; }

    Task<string?> ReadWindowTextAsync(IntPtr windowHandle, CancellationToken cancellationToken = default);

    Task<string?> ReadImageFileTextAsync(string imagePath, CancellationToken cancellationToken = default);
}

/// <summary>Metadata for an application discovered on the local Windows installation.</summary>
public sealed record DiscoveredApplication(
    string DisplayName,
    string LaunchTarget,
    string Source,
    bool IsSensitive = false,
    string? ProcessHint = null);

/// <summary>Discovers installed Start Menu, Registry App Paths, and Store applications.</summary>
public interface IInstalledAppCatalog
{
    DiscoveredApplication? Resolve(string? query);

    IReadOnlyList<DiscoveredApplication> Search(string? filter = null, int maxResults = 50);
}

/// <summary>Outcome kind produced by CIPHER's local offline AI brain.</summary>
public enum BrainResolutionKind
{
    None,
    SingleCommand,
    Workflow,
    DirectAnswer
}

/// <summary>Live desktop context passed into the local brain for deictic ("it"/"this window") resolution.</summary>
public sealed record BrainContext(
    string? ActiveWindowTitle = null,
    string? ActiveProcessName = null,
    string? LastMatchedFilePath = null,
    string? SystemStatusBrief = null);

/// <summary>Result produced by <see cref="ILocalBrain"/> for free-form natural input.</summary>
public sealed record BrainResolution(
    BrainResolutionKind Kind,
    string? ResolvedCommandText = null,
    IReadOnlyList<string>? WorkflowSteps = null,
    string? DirectResponse = null,
    string EngineName = "EmbeddedNLU",
    double Confidence = 0.0);

/// <summary>
/// Lightweight local AI brain (embedded neural/statistical NLU + optional loopback GGUF/SLM).
/// Never sends data off <c>127.0.0.1</c>, and every command it proposes still runs through
/// <see cref="ICommandParser"/>, <see cref="IActionPolicy"/>, and <see cref="IConfirmationService"/>.
/// </summary>
public interface ILocalBrain
{
    string ActiveBackendName { get; }

    Task<BrainResolution> ResolveAsync(
        string naturalInput,
        CommandContext commandContext,
        BrainContext brainContext,
        CancellationToken cancellationToken = default);
}
