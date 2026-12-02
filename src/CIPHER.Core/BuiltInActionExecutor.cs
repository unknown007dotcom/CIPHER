namespace CIPHER.Core;

/// <summary>Executes offline informational commands that do not touch the desktop.</summary>
public sealed class BuiltInActionExecutor : IActionExecutor
{
    public bool CanExecute(ParsedCommand command)
    {
        return command.Intent is
            IntentKind.Help or
            IntentKind.GetTime or
            IntentKind.GetDate or
            IntentKind.GetSystemInfo or
            IntentKind.VerifyAuditLog;
    }

    public Task<ActionResult> ExecuteAsync(
        ParsedCommand command,
        CommandContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = command.Intent switch
        {
            IntentKind.Help => ActionResult.Ok(
                "Supported commands: open <any installed app>, list installed apps [filter], close <app>, " +
                "close unresponsive <app>, switch to <window>, list open windows, what is on my screen, " +
                "start/stop screen tracking, minimize/maximize <window>, restore window <window>, " +
                "snap <window> left/right, minimize all windows, take screenshot [to <path>], " +
                "set volume to <0-100>, volume up/down, mute/unmute, open <wifi/bluetooth/sound/display/battery/storage/update> settings, " +
                "lock pc, sleep pc, read clipboard, copy text <text> to clipboard, " +
                "check system health, list top processes, find file <query> [in <folder>], find and open <query>, read file <path>, " +
                "type <text>, press <keys>, read text in <window>, ocr window <window>, ocr <image-path>, verify <window> contains <text>, " +
                "click <name> button in <window>, type <text> into <field> in <window>, " +
                "open website <url>, read page text, browser click <name>, browser fill <field> with <text>, " +
                "browser upload <file> to <field>, browser download <link>, " +
                "browser list tabs, browser new tab [url], switch to tab <n>, browser close tab [n], " +
                "workflow: <cmd1> ; <cmd2>, " +
                "ask ai <question> (external AI delegation, only when enabled in Settings), " +
                "alias <name> = <command>, list aliases, forget alias <name>, " +
                "remember app <name> at <path>, list apps, list history, " +
                "list quarantine, restore <name>, verify audit log, " +
                "create folder <path>, create file <path>, list files in <path>, " +
                "copy <source> to <destination>, move <source> to <destination>, " +
                "rename <source> to <destination>, delete <path>, time, date, and system info.",
                verified: true,
                data: new Dictionary<string, string>
                {
                    ["commands"] = "open, close, switch, type, press, create, list, copy, move, rename, delete, time, date, system info"
                }),
            IntentKind.GetTime => ActionResult.Ok(
                $"The current time is {context.Timestamp:hh:mm:ss tt}.",
                verified: true,
                data: new Dictionary<string, string> { ["time"] = context.Timestamp.ToString("O") }),
            IntentKind.GetDate => ActionResult.Ok(
                $"Today is {context.Timestamp:dddd, MMMM dd, yyyy}.",
                verified: true,
                data: new Dictionary<string, string> { ["date"] = context.Timestamp.ToString("yyyy-MM-dd") }),
            IntentKind.GetSystemInfo => ActionResult.Ok(
                $"{context.MachineName} is running {Environment.OSVersion}; " +
                $"{Environment.ProcessorCount} logical processor(s) are available.",
                verified: true,
                data: new Dictionary<string, string>
                {
                    ["machineName"] = context.MachineName,
                    ["userName"] = context.UserName,
                    ["operatingSystem"] = Environment.OSVersion.ToString(),
                    ["processorCount"] = Environment.ProcessorCount.ToString(),
                    ["dotnetVersion"] = Environment.Version.ToString(),
                    ["workingDirectory"] = context.WorkingDirectory
                }),
            IntentKind.VerifyAuditLog => VerifyAuditLog(),
            _ => ActionResult.Fail($"The built-in executor does not handle '{command.Intent}'.", "UNSUPPORTED_INTENT")
        };

        return Task.FromResult(result);
    }

    private static ActionResult VerifyAuditLog()
    {
        var path = AuditLog.CreateDefaultPath();
        var verification = AuditLog.Verify(path);
        return verification.IsValid
            ? ActionResult.Ok(
                $"{verification.Message} Log file: {path}",
                verified: true,
                data: new Dictionary<string, string>
                {
                    ["entries"] = verification.EntryCount.ToString(),
                    ["path"] = path
                })
            : ActionResult.Fail(
                $"Audit log integrity check FAILED at line {verification.FirstInvalidLine}: {verification.Message} Log file: {path}",
                "AUDIT_CHAIN_INVALID");
    }
}
