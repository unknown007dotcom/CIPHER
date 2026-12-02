using CIPHER.Core;
using Xunit;

namespace CIPHER.Tests;

public sealed class WorkflowRunnerTests
{
    private readonly CommandContext _context = new(
        Path.GetTempPath(),
        "TestUser",
        "TEST-PC",
        new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void WorkflowSyntax_DoesNotSplitOrdinarySingleCommandsWithSemicolons()
    {
        Assert.False(WorkflowSyntax.TryParseSteps("type first; second; third", out _));
        Assert.False(WorkflowSyntax.TryParseSteps("open Notepad", out _));
    }

    [Fact]
    public void WorkflowSyntax_PreservesSemicolonsInsideQuotedArguments()
    {
        var parsed = WorkflowSyntax.TryParseSteps(
            "workflow: what time is it ; type \"hello; world\" ; what is the date",
            out var steps);

        Assert.True(parsed);
        Assert.Equal(
            new[] { "what time is it", "type \"hello; world\"", "what is the date" },
            steps);
    }

    [Fact]
    public async Task ExecuteAsync_RunsAllSafeStepsAndVerifies()
    {
        var engine = new TaskEngine(
            new DeterministicCommandParser(),
            new DefaultActionPolicy(),
            new IActionExecutor[] { new BuiltInActionExecutor() });
        var runner = new WorkflowRunner(engine);

        Assert.True(WorkflowSyntax.TryParseSteps("workflow: what time is it ; what is the date ; help", out var steps));
        var result = await runner.ExecuteAsync(steps, _context);

        Assert.Equal(CipherTaskStatus.Succeeded, result.Status);
        Assert.Equal(3, result.CompletedSteps.Count);
        Assert.All(result.CompletedSteps, step => Assert.Equal(CipherTaskStatus.Succeeded, step.Result.Status));
    }

    [Fact]
    public async Task ExecuteAsync_StopsImmediatelyAtBlockedStep_WithoutRunningLaterSteps()
    {
        var executedCommands = new List<string>();
        var recordingExecutor = new RecordingExecutor(executedCommands);
        var engine = new TaskEngine(
            new DeterministicCommandParser(),
            new DefaultActionPolicy(),
            new IActionExecutor[] { recordingExecutor });
        var runner = new WorkflowRunner(engine);

        var steps = new[]
        {
            "what time is it",
            "run command format C:",
            "what is the date"
        };

        var result = await runner.ExecuteAsync(steps, _context);

        Assert.Equal(CipherTaskStatus.Blocked, result.Status);
        Assert.Equal(2, result.CompletedSteps.Count);
        Assert.Equal(new[] { "what time is it" }, executedCommands);
        Assert.Contains("1 remaining step(s) were not executed", result.SummaryMessage);
    }

    [Fact]
    public async Task ExecuteAsync_StopsWhenConfirmationDenied_OnDestructiveStep()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"cipher-wf-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(tempFile, "keep me");
        try
        {
            var engine = new TaskEngine(
                new DeterministicCommandParser(),
                new DefaultActionPolicy(),
                new IActionExecutor[] { new BuiltInActionExecutor() },
                new FixedConfirmationService(approve: false));
            var runner = new WorkflowRunner(engine);

            var steps = new[]
            {
                "what time is it",
                $"delete \"{tempFile}\"",
                "what is the date"
            };

            var result = await runner.ExecuteAsync(steps, _context);

            Assert.Equal(CipherTaskStatus.Cancelled, result.Status);
            Assert.Equal(2, result.CompletedSteps.Count);
            Assert.True(File.Exists(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_RejectsWorkflowsExceedingMaxSteps()
    {
        var engine = new TaskEngine(
            new DeterministicCommandParser(),
            new DefaultActionPolicy(),
            new IActionExecutor[] { new BuiltInActionExecutor() });
        var runner = new WorkflowRunner(engine);

        var steps = Enumerable.Repeat("what time is it", WorkflowRunner.MaxSteps + 1).ToArray();
        var result = await runner.ExecuteAsync(steps, _context);

        Assert.Equal(CipherTaskStatus.Blocked, result.Status);
        Assert.Empty(result.CompletedSteps);
    }

    private sealed class RecordingExecutor : IActionExecutor
    {
        private readonly List<string> _executed;

        public RecordingExecutor(List<string> executed) => _executed = executed;

        public bool CanExecute(ParsedCommand command) => true;

        public Task<ActionResult> ExecuteAsync(
            ParsedCommand command,
            CommandContext context,
            CancellationToken cancellationToken = default)
        {
            _executed.Add(command.OriginalText);
            return Task.FromResult(ActionResult.Ok("Executed.", verified: true));
        }
    }

    private sealed class FixedConfirmationService : IConfirmationService
    {
        private readonly bool _approve;

        public FixedConfirmationService(bool approve) => _approve = approve;

        public Task<bool> ConfirmAsync(
            ParsedCommand command,
            PolicyDecision decision,
            CancellationToken cancellationToken = default) => Task.FromResult(_approve);
    }
}
