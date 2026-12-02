using CIPHER.Core;
using Xunit;

namespace CIPHER.Tests;

public sealed class DeterministicCommandParserTests
{
    private readonly DeterministicCommandParser _parser = new();
    private readonly CommandContext _context = new(
        "C:\\Users\\Public",
        "TestUser",
        "TEST-PC",
        new DateTimeOffset(2026, 11, 8, 10, 30, 0, TimeSpan.Zero));

    [Fact]
    public void Parse_RemovesWakePhrase_AndRecognizesOpenApplication()
    {
        var command = _parser.Parse("Hey CIPHER, open Notepad", _context);

        Assert.Equal(IntentKind.OpenApplication, command.Intent);
        Assert.Equal("Notepad", command.Target);
        Assert.True(command.Confidence >= 0.9);
    }

    [Fact]
    public void Parse_TypePreservesText()
    {
        var command = _parser.Parse("type Hello, CIPHER! This is a test.", _context);

        Assert.Equal(IntentKind.TypeText, command.Intent);
        Assert.Equal("Hello, CIPHER! This is a test.", command.Argument);
    }

    [Fact]
    public void Parse_PressKeys()
    {
        var command = _parser.Parse("press Ctrl+S", _context);

        Assert.Equal(IntentKind.PressKeys, command.Intent);
        Assert.Equal("Ctrl+S", command.Argument);
    }

    [Fact]
    public void Parse_ReadWindowText()
    {
        var command = _parser.Parse("read text in Notepad", _context);

        Assert.Equal(IntentKind.ReadWindowText, command.Intent);
        Assert.Equal("Notepad", command.Target);
    }

    [Fact]
    public void Parse_VerifyWindowText()
    {
        var command = _parser.Parse("verify Notepad contains CIPHER milestone test", _context);

        Assert.Equal(IntentKind.VerifyWindowText, command.Intent);
        Assert.Equal("Notepad", command.Target);
        Assert.Equal("CIPHER milestone test", command.Argument);
    }

    [Fact]
    public void Parse_VerifyWindowText_WithIfPhrasing()
    {
        var command = _parser.Parse("check if Notepad still contains hello world", _context);

        Assert.Equal(IntentKind.VerifyWindowText, command.Intent);
        Assert.Equal("Notepad", command.Target);
        Assert.Equal("hello world", command.Argument);
    }

    [Fact]
    public void Parse_ClickElementInWindow()
    {
        var command = _parser.Parse("click Save button in Notepad", _context);

        Assert.Equal(IntentKind.ClickUiElement, command.Intent);
        Assert.Equal("Save button", command.Target);
        Assert.Equal("Notepad", command.SecondaryTarget);
    }

    [Fact]
    public void Parse_ClickElementWithoutWindow()
    {
        var command = _parser.Parse("click the OK button", _context);

        Assert.Equal(IntentKind.ClickUiElement, command.Intent);
        Assert.Equal("OK button", command.Target);
        Assert.Null(command.SecondaryTarget);
    }

    [Fact]
    public void Parse_ClickElementNameContainingIn()
    {
        var command = _parser.Parse("click Sign in button in Calculator", _context);

        Assert.Equal(IntentKind.ClickUiElement, command.Intent);
        Assert.Equal("Sign in button", command.Target);
        Assert.Equal("Calculator", command.SecondaryTarget);
    }

    [Fact]
    public void Parse_TypeIntoFieldInWindow()
    {
        var command = _parser.Parse("type hello world into Search field in Notepad", _context);

        Assert.Equal(IntentKind.TypeIntoUiElement, command.Intent);
        Assert.Equal("Search field", command.Target);
        Assert.Equal("hello world", command.Argument);
        Assert.Equal("Notepad", command.SecondaryTarget);
    }

    [Fact]
    public void Parse_TypeIntoFieldWithoutWindow()
    {
        var command = _parser.Parse("enter CIPHER test into command input", _context);

        Assert.Equal(IntentKind.TypeIntoUiElement, command.Intent);
        Assert.Equal("command input", command.Target);
        Assert.Equal("CIPHER test", command.Argument);
        Assert.Null(command.SecondaryTarget);
    }

    [Fact]
    public void Parse_OpenWebsiteWithScheme()
    {
        var command = _parser.Parse("open website https://example.com/docs", _context);

        Assert.Equal(IntentKind.OpenWebsite, command.Intent);
        Assert.Equal("https://example.com/docs", command.Target);
    }

    [Fact]
    public void Parse_OpenBareDomainIsWebsite()
    {
        var command = _parser.Parse("open learn.microsoft.com", _context);

        Assert.Equal(IntentKind.OpenWebsite, command.Intent);
        Assert.Equal("learn.microsoft.com", command.Target);
    }

    [Fact]
    public void Parse_OpenTextFileIsNotWebsite()
    {
        var command = _parser.Parse("open notes.txt", _context);

        Assert.NotEqual(IntentKind.OpenWebsite, command.Intent);
    }

    [Fact]
    public void Parse_BrowserFill()
    {
        var command = _parser.Parse("browser fill Email with ada@example.com", _context);

        Assert.Equal(IntentKind.BrowserFillField, command.Intent);
        Assert.Equal("Email", command.Target);
        Assert.Equal("ada@example.com", command.Argument);
    }

    [Fact]
    public void Parse_BrowserClickAndDownload()
    {
        var click = _parser.Parse("browser click Submit registration", _context);
        var download = _parser.Parse("browser download Download hello.txt", _context);

        Assert.Equal(IntentKind.BrowserClickElement, click.Intent);
        Assert.Equal("Submit registration", click.Target);
        Assert.Equal(IntentKind.BrowserDownload, download.Intent);
        Assert.Equal("Download hello.txt", download.Target);
    }

    [Fact]
    public void Parse_ReadPageText()
    {
        var command = _parser.Parse("read page text", _context);

        Assert.Equal(IntentKind.ReadWebPage, command.Intent);
        Assert.Equal("text", command.Argument);
    }

    [Theory]
    [InlineData("what time is it", IntentKind.GetTime)]
    [InlineData("what is the date", IntentKind.GetDate)]
    [InlineData("system info", IntentKind.GetSystemInfo)]
    [InlineData("help", IntentKind.Help)]
    public void Parse_InformationalCommands(string input, IntentKind expected)
    {
        var command = _parser.Parse(input, _context);
        Assert.Equal(expected, command.Intent);
    }

    [Fact]
    public void Parse_CreateFolderInLocationWithName()
    {
        var command = _parser.Parse("create folder in C:\\Temp called CIPHER-Test", _context);

        Assert.Equal(IntentKind.CreateFolder, command.Intent);
        Assert.Equal("C:\\Temp", command.Target);
        Assert.Equal("CIPHER-Test", command.Argument);
    }

    [Fact]
    public void Parse_MoveCommand()
    {
        var command = _parser.Parse("move C:\\Temp\\a.txt to C:\\Temp\\b.txt", _context);

        Assert.Equal(IntentKind.MovePath, command.Intent);
        Assert.Equal("C:\\Temp\\a.txt", command.Target);
        Assert.Equal("C:\\Temp\\b.txt", command.SecondaryTarget);
        Assert.Equal(RiskLevel.High, command.Risk);
    }

    [Fact]
    public void Parse_UnknownCommandReturnsSuggestions()
    {
        var command = _parser.Parse("make me a sandwich", _context);

        Assert.Equal(IntentKind.Unknown, command.Intent);
        Assert.NotEmpty(command.Suggestions);
    }

    [Fact]
    public void Parse_GoToDisambiguatesWebsitesFromWindows()
    {
        var site = _parser.Parse("go to example.com", _context);
        var httpsSite = _parser.Parse("go to https://learn.microsoft.com/dotnet", _context);
        var blockedScheme = _parser.Parse("go to javascript:alert(1)", _context);
        var window = _parser.Parse("go to Notepad", _context);

        Assert.Equal(IntentKind.OpenWebsite, site.Intent);
        Assert.Equal("example.com", site.Target);
        Assert.Equal(IntentKind.OpenWebsite, httpsSite.Intent);
        Assert.Equal("https://learn.microsoft.com/dotnet", httpsSite.Target);
        Assert.Equal(IntentKind.OpenWebsite, blockedScheme.Intent);
        Assert.Equal(IntentKind.SwitchWindow, window.Intent);
        Assert.Equal("Notepad", window.Target);
    }

    [Fact]
    public void Parse_BrowserMultiTabCommands()
    {
        var list = _parser.Parse("browser list tabs", _context);
        var listShort = _parser.Parse("list tabs", _context);
        var blankNew = _parser.Parse("browser new tab", _context);
        var urlNew = _parser.Parse("open new tab https://example.com/docs", _context);
        var switchTab = _parser.Parse("switch to tab 2", _context);
        var closeCurrent = _parser.Parse("close tab", _context);
        var closeIndexed = _parser.Parse("browser close tab 3", _context);

        Assert.Equal(IntentKind.BrowserListTabs, list.Intent);
        Assert.Equal(IntentKind.BrowserListTabs, listShort.Intent);
        Assert.Equal(IntentKind.BrowserNewTab, blankNew.Intent);
        Assert.Null(blankNew.Target);
        Assert.Equal(IntentKind.BrowserNewTab, urlNew.Intent);
        Assert.Equal("https://example.com/docs", urlNew.Target);
        Assert.Equal(IntentKind.BrowserSwitchTab, switchTab.Intent);
        Assert.Equal("2", switchTab.Target);
        Assert.Equal(IntentKind.BrowserCloseTab, closeCurrent.Intent);
        Assert.Null(closeCurrent.Target);
        Assert.Equal(IntentKind.BrowserCloseTab, closeIndexed.Intent);
        Assert.Equal("3", closeIndexed.Target);
    }

    [Fact]
    public void Parse_OfflineOcrAndBrowserUploadCommands()
    {
        var ocrFile = _parser.Parse("ocr \"C:\\Users\\Public\\invoice.png\"", _context);
        var readImage = _parser.Parse("read text from image C:\\Temp\\banner.png", _context);
        var ocrWin = _parser.Parse("ocr window Calculator", _context);
        var readWin = _parser.Parse("read window Calculator", _context);
        var upload = _parser.Parse("browser upload \"C:\\Users\\Public\\resume.pdf\" to Resume upload", _context);

        Assert.Equal(IntentKind.ReadImageText, ocrFile.Intent);
        Assert.Equal("C:\\Users\\Public\\invoice.png", ocrFile.Target);
        Assert.Equal(IntentKind.ReadImageText, readImage.Intent);
        Assert.Equal("C:\\Temp\\banner.png", readImage.Target);
        Assert.Equal(IntentKind.OcrWindowText, ocrWin.Intent);
        Assert.Equal("Calculator", ocrWin.Target);
        Assert.Equal(IntentKind.ReadWindowText, readWin.Intent);
        Assert.Equal("Calculator", readWin.Target);
        Assert.Equal(IntentKind.BrowserUploadFile, upload.Intent);
        Assert.Equal("Resume upload", upload.Target);
        Assert.Equal("C:\\Users\\Public\\resume.pdf", upload.Argument);
    }
}
