using CIPHER.Core;
using Xunit;

namespace CIPHER.Tests;

public sealed class DefaultActionPolicyTests
{
    private readonly DefaultActionPolicy _policy = new();
    private readonly CommandContext _context = new(
        "C:\\Users\\Public",
        "TestUser",
        "TEST-PC",
        DateTimeOffset.Now);

    [Fact]
    public void Delete_RequiresConfirmation()
    {
        var command = new ParsedCommand(
            "delete file",
            "delete file",
            IntentKind.DeletePath,
            Target: "C:\\Users\\Public\\delete-me.txt",
            Risk: RiskLevel.Critical);

        var decision = _policy.Evaluate(command, _context);

        Assert.True(decision.IsAllowed);
        Assert.True(decision.RequiresConfirmation);
        Assert.Equal(RiskLevel.Critical, decision.Risk);
    }

    [Fact]
    public void Delete_WindowsDirectory_IsBlocked()
    {
        var windowsPath = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var command = new ParsedCommand(
            "delete windows",
            "delete windows",
            IntentKind.DeletePath,
            Target: windowsPath,
            Risk: RiskLevel.Critical);

        var decision = _policy.Evaluate(command, _context);

        Assert.False(decision.IsAllowed);
        Assert.Equal(RiskLevel.Critical, decision.Risk);
    }

    [Fact]
    public void ArbitraryShellCommand_IsBlocked()
    {
        var command = new ParsedCommand(
            "run command",
            "run command",
            IntentKind.RunCommand,
            Target: "format C:",
            Risk: RiskLevel.Critical);

        var decision = _policy.Evaluate(command, _context);

        Assert.False(decision.IsAllowed);
        Assert.False(decision.RequiresConfirmation);
    }

    [Fact]
    public void OpeningSensitiveApplication_RequiresConfirmation()
    {
        var command = new ParsedCommand(
            "open PowerShell",
            "open PowerShell",
            IntentKind.OpenApplication,
            Target: "PowerShell");

        var decision = _policy.Evaluate(command, _context);

        Assert.True(decision.IsAllowed);
        Assert.True(decision.RequiresConfirmation);
        Assert.Equal(RiskLevel.High, decision.Risk);
    }

    [Theory]
    [InlineData(IntentKind.ReadWindowText)]
    [InlineData(IntentKind.VerifyWindowText)]
    public void ReadingWindowText_IsLowRiskAndDoesNotRequireConfirmation(IntentKind intent)
    {
        var command = new ParsedCommand(
            "read window text",
            "read window text",
            intent,
            Target: "Notepad",
            Argument: "expected text");

        var decision = _policy.Evaluate(command, _context);

        Assert.True(decision.IsAllowed);
        Assert.False(decision.RequiresConfirmation);
        Assert.Equal(RiskLevel.Low, decision.Risk);
    }

    [Fact]
    public void ClickingDangerousElement_RequiresConfirmation()
    {
        var command = new ParsedCommand(
            "click Delete button",
            "click Delete button",
            IntentKind.ClickUiElement,
            Target: "Delete button",
            SecondaryTarget: "Notepad");

        var decision = _policy.Evaluate(command, _context);

        Assert.True(decision.IsAllowed);
        Assert.True(decision.RequiresConfirmation);
        Assert.Equal(RiskLevel.High, decision.Risk);
    }

    [Fact]
    public void ClickingOrdinaryElement_DoesNotRequireConfirmation()
    {
        var command = new ParsedCommand(
            "click Save button",
            "click Save button",
            IntentKind.ClickUiElement,
            Target: "Save button",
            SecondaryTarget: "Notepad");

        var decision = _policy.Evaluate(command, _context);

        Assert.True(decision.IsAllowed);
        Assert.False(decision.RequiresConfirmation);
        Assert.Equal(RiskLevel.Medium, decision.Risk);
    }

    [Fact]
    public void TypingIntoCredentialField_IsBlocked()
    {
        var command = new ParsedCommand(
            "type into password field",
            "type into password field",
            IntentKind.TypeIntoUiElement,
            Target: "Password field",
            Argument: "hunter2");

        var decision = _policy.Evaluate(command, _context);

        Assert.False(decision.IsAllowed);
        Assert.Equal(RiskLevel.Critical, decision.Risk);
    }

    [Fact]
    public void OpeningFtpWebsite_IsBlocked()
    {
        var command = new ParsedCommand(
            "open website ftp://example.com",
            "open website ftp://example.com",
            IntentKind.OpenWebsite,
            Target: "ftp://example.com");

        var decision = _policy.Evaluate(command, _context);

        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public void OpeningWebsiteWithEmbeddedCredentials_IsBlocked()
    {
        var command = new ParsedCommand(
            "open website",
            "open website",
            IntentKind.OpenWebsite,
            Target: "https://user:secret@example.com");

        var decision = _policy.Evaluate(command, _context);

        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public void FillingBrowserPasswordField_IsBlocked()
    {
        var command = new ParsedCommand(
            "browser fill Password",
            "browser fill Password",
            IntentKind.BrowserFillField,
            Target: "Password",
            Argument: "hunter2");

        var decision = _policy.Evaluate(command, _context);

        Assert.False(decision.IsAllowed);
        Assert.Equal(RiskLevel.Critical, decision.Risk);
    }

    [Fact]
    public void ClickingDangerousBrowserElement_RequiresConfirmation()
    {
        var command = new ParsedCommand(
            "browser click Pay now",
            "browser click Pay now",
            IntentKind.BrowserClickElement,
            Target: "Pay now");

        var decision = _policy.Evaluate(command, _context);

        Assert.True(decision.IsAllowed);
        Assert.True(decision.RequiresConfirmation);
    }

    [Fact]
    public void OpeningOrdinaryApplication_DoesNotRequireConfirmation()
    {
        var command = new ParsedCommand(
            "open Notepad",
            "open Notepad",
            IntentKind.OpenApplication,
            Target: "Notepad");

        var decision = _policy.Evaluate(command, _context);

        Assert.True(decision.IsAllowed);
        Assert.False(decision.RequiresConfirmation);
    }

    [Fact]
    public void OpeningUnknownApplication_RequiresConfirmation()
    {
        var command = new ParsedCommand(
            "open some unlisted tool",
            "open some unlisted tool",
            IntentKind.OpenApplication,
            Target: "Some Unlisted Tool");

        var decision = _policy.Evaluate(command, _context);

        Assert.True(decision.IsAllowed);
        Assert.True(decision.RequiresConfirmation);
    }

    [Fact]
    public void CreateFolder_CombinedArgumentIntoProtectedPath_IsBlocked()
    {
        var windowsPath = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var command = new ParsedCommand(
            "create folder",
            "create folder",
            IntentKind.CreateFolder,
            Target: "C:\\Temp",
            Argument: Path.Combine(windowsPath, "CipherProbe"));

        var decision = _policy.Evaluate(command, _context);

        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public void CopyPath_FromProtectedDirectoryToBareFilename_IsBlocked()
    {
        var windowsPath = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var command = new ParsedCommand(
            "copy win.ini",
            "copy win.ini",
            IntentKind.CopyPath,
            Target: Path.Combine(windowsPath, "win.ini"),
            SecondaryTarget: "copy-in-windows.ini");

        var decision = _policy.Evaluate(command, _context);

        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public void CopyPath_FromProtectedDirectoryToSafeExplicitPath_IsAllowed()
    {
        var windowsPath = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var safeTarget = Path.Combine(Path.GetTempPath(), "cipher-safe-copy.ini");
        var command = new ParsedCommand(
            "copy win.ini",
            "copy win.ini",
            IntentKind.CopyPath,
            Target: Path.Combine(windowsPath, "win.ini"),
            SecondaryTarget: safeTarget);

        var decision = _policy.Evaluate(command, _context);

        Assert.True(decision.IsAllowed);
        Assert.False(decision.RequiresConfirmation);
    }

    [Fact]
    public void CopyOrMove_IntoOwnSubdirectory_IsBlocked()
    {
        var root = Path.Combine(Path.GetTempPath(), "cipher-folder");
        var child = Path.Combine(root, "nested", "backup");

        var copyDecision = _policy.Evaluate(
            new ParsedCommand("copy", "copy", IntentKind.CopyPath, Target: root, SecondaryTarget: child),
            _context);
        var moveDecision = _policy.Evaluate(
            new ParsedCommand("move", "move", IntentKind.MovePath, Target: root, SecondaryTarget: child),
            _context);

        Assert.False(copyDecision.IsAllowed);
        Assert.False(moveDecision.IsAllowed);
    }

    [Fact]
    public void CipherInternalPathsAndInstallFolder_AreProtected()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return;
        }

        var protectedTargets = new[]
        {
            Path.Combine(localAppData, "CIPHERProgram", "CIPHER.exe"),
            Path.Combine(localAppData, "CIPHER", "logs", "cipher-audit.log"),
            Path.Combine(localAppData, "CIPHER", "secrets", "ai-api-key.bin"),
            Path.Combine(localAppData, "CIPHER", "Quarantine", "item.txt"),
            Path.Combine(localAppData, "CIPHER", "cipher-memory.db"),
            Path.Combine(localAppData, "CIPHER", "settings.json")
        };

        foreach (var target in protectedTargets)
        {
            var decision = _policy.Evaluate(
                new ParsedCommand("delete", "delete", IntentKind.DeletePath, Target: target, Risk: RiskLevel.Critical),
                _context);
            Assert.False(decision.IsAllowed, $"Expected '{target}' to be protected.");
        }

        var userArtifact = Path.Combine(localAppData, "CIPHER", "Results", "ai-reply.txt");
        var allowedDecision = _policy.Evaluate(
            new ParsedCommand("delete", "delete", IntentKind.DeletePath, Target: userArtifact, Risk: RiskLevel.Critical),
            _context);
        Assert.True(allowedDecision.IsAllowed);
        Assert.True(allowedDecision.RequiresConfirmation);
    }

    [Theory]
    [InlineData("Shipping address")]
    [InlineData("Recipient name")]
    [InlineData("Shopping notes")]
    [InlineData("Opinion summary")]
    [InlineData("Secretary office")]
    public void InnocentFieldNamesContainingCredentialSubstrings_AreAllowed(string fieldName)
    {
        var uiDecision = _policy.Evaluate(
            new ParsedCommand("type", "type", IntentKind.TypeIntoUiElement, Target: fieldName, Argument: "123 Main St"),
            _context);
        var browserDecision = _policy.Evaluate(
            new ParsedCommand("fill", "fill", IntentKind.BrowserFillField, Target: fieldName, Argument: "123 Main St"),
            _context);

        Assert.True(uiDecision.IsAllowed, $"UI field '{fieldName}' was unexpectedly blocked.");
        Assert.True(browserDecision.IsAllowed, $"Browser field '{fieldName}' was unexpectedly blocked.");
    }

    [Theory]
    [InlineData("PIN")]
    [InlineData("userPin")]
    [InlineData("pin_code")]
    [InlineData("PIN2")]
    [InlineData("userPassword")]
    [InlineData("oneTimeCode")]
    [InlineData("cardCvv")]
    [InlineData("clientSecret")]
    public void CredentialIdentifierVariants_AreBlocked(string fieldName)
    {
        var decision = _policy.Evaluate(
            new ParsedCommand("fill", "fill", IntentKind.BrowserFillField, Target: fieldName, Argument: "value"),
            _context);

        Assert.False(decision.IsAllowed, $"Credential field '{fieldName}' should be blocked.");
        Assert.Equal(RiskLevel.Critical, decision.Risk);
    }

    [Fact]
    public void BrowserTabCommands_FollowExpectedPolicyRules()
    {
        var blankTab = _policy.Evaluate(
            new ParsedCommand("browser new tab", "browser new tab", IntentKind.BrowserNewTab),
            _context);
        var httpsTab = _policy.Evaluate(
            new ParsedCommand("browser new tab", "browser new tab", IntentKind.BrowserNewTab, Target: "https://example.com"),
            _context);
        var ftpTab = _policy.Evaluate(
            new ParsedCommand("browser new tab", "browser new tab", IntentKind.BrowserNewTab, Target: "ftp://example.com"),
            _context);
        var credTab = _policy.Evaluate(
            new ParsedCommand("browser new tab", "browser new tab", IntentKind.BrowserNewTab, Target: "https://u:p@example.com"),
            _context);
        var listTabs = _policy.Evaluate(
            new ParsedCommand("list tabs", "list tabs", IntentKind.BrowserListTabs),
            _context);
        var switchTab = _policy.Evaluate(
            new ParsedCommand("switch to tab 2", "switch to tab 2", IntentKind.BrowserSwitchTab, Target: "2"),
            _context);
        var closeTab = _policy.Evaluate(
            new ParsedCommand("close tab", "close tab", IntentKind.BrowserCloseTab),
            _context);

        Assert.True(blankTab.IsAllowed && !blankTab.RequiresConfirmation);
        Assert.True(httpsTab.IsAllowed && !httpsTab.RequiresConfirmation);
        Assert.False(ftpTab.IsAllowed);
        Assert.False(credTab.IsAllowed);
        Assert.True(listTabs.IsAllowed && listTabs.Risk == RiskLevel.Low);
        Assert.True(switchTab.IsAllowed && switchTab.Risk == RiskLevel.Low);
        Assert.True(closeTab.IsAllowed && !closeTab.RequiresConfirmation);
    }

    [Fact]
    public void BrowserUploadFile_AlwaysRequiresConfirmation_AndBlocksSystemOrSecretFiles()
    {
        var ordinaryUpload = _policy.Evaluate(
            new ParsedCommand(
                "browser upload",
                "browser upload",
                IntentKind.BrowserUploadFile,
                Target: "Resume file",
                Argument: "C:\\Users\\Public\\resume.pdf"),
            _context);
        Assert.True(ordinaryUpload.IsAllowed);
        Assert.True(ordinaryUpload.RequiresConfirmation);
        Assert.Equal(RiskLevel.High, ordinaryUpload.Risk);

        var windowsFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32\\drivers\\etc\\hosts");
        var systemUpload = _policy.Evaluate(
            new ParsedCommand(
                "browser upload",
                "browser upload",
                IntentKind.BrowserUploadFile,
                Target: "Attachment",
                Argument: windowsFile),
            _context);
        Assert.False(systemUpload.IsAllowed);

        var cipherSecret = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CIPHER",
            "ai-api-key.dpapi");
        var secretUpload = _policy.Evaluate(
            new ParsedCommand(
                "browser upload",
                "browser upload",
                IntentKind.BrowserUploadFile,
                Target: "Attachment",
                Argument: cipherSecret),
            _context);
        Assert.False(secretUpload.IsAllowed);

        var credentialTargetUpload = _policy.Evaluate(
            new ParsedCommand(
                "browser upload",
                "browser upload",
                IntentKind.BrowserUploadFile,
                Target: "Password file",
                Argument: "C:\\Users\\Public\\doc.txt"),
            _context);
        Assert.False(credentialTargetUpload.IsAllowed);
    }

    [Fact]
    public void OfflineOcrIntents_AllowOrdinaryTargets_AndBlockSecretAuditFiles()
    {
        var imageOcr = _policy.Evaluate(
            new ParsedCommand("ocr", "ocr", IntentKind.ReadImageText, Target: "C:\\Users\\Public\\slide.png"),
            _context);
        Assert.True(imageOcr.IsAllowed);
        Assert.False(imageOcr.RequiresConfirmation);
        Assert.Equal(RiskLevel.Low, imageOcr.Risk);

        var windowOcr = _policy.Evaluate(
            new ParsedCommand("ocr window", "ocr window", IntentKind.OcrWindowText, Target: "Calculator"),
            _context);
        Assert.True(windowOcr.IsAllowed);
        Assert.False(windowOcr.RequiresConfirmation);

        var auditLogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CIPHER",
            "audit.log");
        var blockedOcr = _policy.Evaluate(
            new ParsedCommand("ocr", "ocr", IntentKind.ReadImageText, Target: auditLogPath),
            _context);
        Assert.False(blockedOcr.IsAllowed);
    }
}
