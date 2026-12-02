using System.Text;

namespace CIPHER.Core;

/// <summary>Outcome of one step inside a multi-step workflow.</summary>
public sealed record WorkflowStepOutcome(
    int StepNumber,
    string StepCommand,
    TaskExecutionResult Result);

/// <summary>Aggregate outcome of a multi-step workflow run.</summary>
public sealed record WorkflowExecutionResult(
    IReadOnlyList<string> PlannedSteps,
    IReadOnlyList<WorkflowStepOutcome> CompletedSteps,
    CipherTaskStatus Status,
    string SummaryMessage);

/// <summary>
/// Deterministic parser for explicit multi-step workflow sequences (<c>workflow: cmd1 ; cmd2</c>).
/// Ordinary single commands (such as <c>type hello; world</c>) are never split unless the
/// input explicitly uses the <c>workflow:</c> / <c>steps:</c> prefix.
/// </summary>
public static class WorkflowSyntax
{
    private static readonly string[] Prefixes =
    {
        "run workflow:",
        "workflow:",
        "run steps:",
        "steps:"
    };

    public static bool TryParseSteps(string? input, out IReadOnlyList<string> steps)
    {
        steps = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var trimmed = input.Trim();
        string? body = null;
        foreach (var prefix in Prefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                body = trimmed[prefix.Length..].Trim();
                break;
            }
        }

        if (body is null)
        {
            return false;
        }

        var parsed = SplitTopLevelSteps(body);
        if (parsed.Count == 0)
        {
            return false;
        }

        steps = parsed;
        return true;
    }

    public static string FormatWorkflowCommand(IEnumerable<string> steps)
    {
        var cleaned = steps
            .Select(step => step.Trim())
            .Where(step => step.Length > 0)
            .ToList();
        return cleaned.Count == 0
            ? string.Empty
            : "workflow: " + string.Join(" ; ", cleaned);
    }

    private static List<string> SplitTopLevelSteps(string body)
    {
        var steps = new List<string>();
        var current = new StringBuilder();
        char? activeQuote = null;

        for (var i = 0; i < body.Length; i++)
        {
            var ch = body[i];
            if (activeQuote is not null)
            {
                current.Append(ch);
                if (ch == activeQuote.Value)
                {
                    activeQuote = null;
                }

                continue;
            }

            if (ch is '"' or '\'')
            {
                activeQuote = ch;
                current.Append(ch);
                continue;
            }

            if (ch is ';' or '\n' or '\r')
            {
                AddNormalizedStep(steps, current);
                continue;
            }

            current.Append(ch);
        }

        AddNormalizedStep(steps, current);
        return steps;
    }

    private static void AddNormalizedStep(List<string> steps, StringBuilder current)
    {
        if (current.Length == 0)
        {
            return;
        }

        var step = current.ToString().Trim();
        current.Clear();

        if (step.StartsWith("COMMAND:", StringComparison.OrdinalIgnoreCase))
        {
            step = step["COMMAND:".Length..].Trim();
        }

        if (step.Length > 0)
        {
            steps.Add(step);
        }
    }
}

/// <summary>
/// Executes an explicit multi-step workflow sequentially through <see cref="TaskEngine"/>.
/// Every step undergoes full deterministic parsing, fail-closed policy evaluation,
/// per-step confirmation when required, and independent verification. Execution stops
/// immediately at the first blocked, cancelled, or failed step.
/// </summary>
public sealed class WorkflowRunner
{
    public const int MaxSteps = 10;

    private readonly TaskEngine _engine;

    public WorkflowRunner(TaskEngine engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    public async Task<WorkflowExecutionResult> ExecuteAsync(
        IReadOnlyList<string> steps,
        CommandContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(steps);

        if (steps.Count == 0)
        {
            return new WorkflowExecutionResult(
                steps,
                Array.Empty<WorkflowStepOutcome>(),
                CipherTaskStatus.Failed,
                "No workflow steps were provided.");
        }

        if (steps.Count > MaxSteps)
        {
            return new WorkflowExecutionResult(
                steps,
                Array.Empty<WorkflowStepOutcome>(),
                CipherTaskStatus.Blocked,
                $"Workflows are capped at {MaxSteps} steps for safety ({steps.Count} steps were supplied). Split the workflow into smaller runs.");
        }

        var effectiveContext = context ?? CommandContext.Current;
        var completed = new List<WorkflowStepOutcome>(steps.Count);
        var allVerified = true;

        for (var index = 0; index < steps.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stepText = steps[index];
            var stepNumber = index + 1;

            var result = await _engine
                .ExecuteTextAsync(stepText, effectiveContext, cancellationToken)
                .ConfigureAwait(false);
            completed.Add(new WorkflowStepOutcome(stepNumber, stepText, result));

            if (result.Status is not (CipherTaskStatus.Succeeded or CipherTaskStatus.SucceededUnverified))
            {
                var stopReason = result.ActionResult?.Message ?? result.Policy.Reason;
                var summary = BuildSummary(
                    steps.Count,
                    completed,
                    stoppedEarly: true,
                    headline: $"Workflow stopped at step {stepNumber}/{steps.Count} ({result.Status}): {stopReason}");
                return new WorkflowExecutionResult(steps, completed, result.Status, summary);
            }

            if (result.Status == CipherTaskStatus.SucceededUnverified)
            {
                allVerified = false;
            }
        }

        var finalStatus = allVerified ? CipherTaskStatus.Succeeded : CipherTaskStatus.SucceededUnverified;
        var okSummary = BuildSummary(
            steps.Count,
            completed,
            stoppedEarly: false,
            headline: allVerified
                ? $"Workflow completed: all {steps.Count} step(s) succeeded and were verified."
                : $"Workflow completed: all {steps.Count} step(s) ran ({completed.Count(s => s.Result.Status == CipherTaskStatus.Succeeded)}/{steps.Count} independently verified).");
        return new WorkflowExecutionResult(steps, completed, finalStatus, okSummary);
    }

    private static string BuildSummary(
        int totalSteps,
        IReadOnlyList<WorkflowStepOutcome> completed,
        bool stoppedEarly,
        string headline)
    {
        var sb = new StringBuilder();
        sb.AppendLine(headline);
        foreach (var step in completed)
        {
            var detail = step.Result.ActionResult?.Message ?? step.Result.Policy.Reason;
            sb.AppendLine($"  [{step.StepNumber}/{totalSteps} {step.Result.Status}] {step.StepCommand} -> {detail}");
        }

        if (stoppedEarly && completed.Count < totalSteps)
        {
            sb.Append($"  ({totalSteps - completed.Count} remaining step(s) were not executed.)");
        }

        return sb.ToString().TrimEnd();
    }
}
