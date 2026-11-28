namespace Pitwall.Console;

/// <summary>
/// On the download screen, ► goes into the next column and Enter does too, or on a session
/// downloads it or replays it once it's saved.
/// </summary>
public sealed class DownloadSessionInputHandler(DownloadBrowser browser) : IInputHandler
{
    public bool IsEnabled => true;

    public Screen[] ApplicableScreens => [Screen.DownloadSession];

    public ConsoleKey[] Keys => [ConsoleKey.Enter, ConsoleKey.RightArrow, ConsoleKey.L];

    public ConsoleKey[] DisplayKeys =>
        browser.LoggedIn && browser.Active != DownloadBrowser.Column.Session
            ? [ConsoleKey.RightArrow]
            : [ConsoleKey.Enter];

    public string Description =>
        !browser.LoggedIn ? "Log in"
        : browser.Active == DownloadBrowser.Column.Session ? "Download or replay"
        : "Choose";

    public int Sort => 40;

    public Task ExecuteAsync(
        ConsoleKeyInfo consoleKeyInfo,
        CancellationToken cancellationToken = default
    ) => browser.ChooseAsync(consoleKeyInfo.Key == ConsoleKey.Enter, DateTimeOffset.UtcNow);
}

/// <summary>On the download screen, ◄ goes back to the column on the left.</summary>
public sealed class DownloadSessionBackInputHandler(DownloadBrowser browser) : IInputHandler
{
    public bool IsEnabled => browser.LoggedIn && browser.Active != DownloadBrowser.Column.Season;

    public Screen[] ApplicableScreens => [Screen.DownloadSession];

    public ConsoleKey[] Keys => [ConsoleKey.LeftArrow, ConsoleKey.H];

    public ConsoleKey[] DisplayKeys => [ConsoleKey.LeftArrow];

    public string Description => "Back a column";

    public int Sort => 41;

    public Task ExecuteAsync(
        ConsoleKeyInfo consoleKeyInfo,
        CancellationToken cancellationToken = default
    )
    {
        browser.Back(DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }
}
