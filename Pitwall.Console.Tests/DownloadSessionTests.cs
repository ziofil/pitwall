using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Pitwall.Data;

namespace Pitwall.Console.Tests;

/// <summary>Downloading past sessions from F1's archive, logged in to F1 TV.</summary>
public class DownloadSessionTests(LiveSessionFixture fixture) : IClassFixture<LiveSessionFixture>
{
    private T Get<T>()
        where T : notnull => fixture.Services.GetRequiredService<T>();

    [Fact]
    public async Task DownloadsAPastSessionThenReplaysIt()
    {
        Get<Formula1Account>().Refresh(FakeToken());
        var browser = Get<DownloadBrowser>();
        var display = Get<DownloadSessionDisplay>();
        var downloads = Get<SessionDownloads>();
        var archive = (FakeArchive)Get<IDataImporter>();
        var state = Get<State>();
        var now = DateTimeOffset.UtcNow;

        state.CurrentScreen = Screen.DownloadSession;
        browser.Open(now);
        await downloads.Season(now.Year);

        // It opens on this weekend's event, last week's below it, and this weekend's sessions
        var text = await fixture.RenderAsync(display, 120, 35);
        Assert.Contains("Qatar Grand Prix", text);
        Assert.Contains("Las Vegas Grand Prix", text);
        Assert.Contains("● on now", text);

        // Into the sessions: practice is over, so Enter downloads it
        await browser.ChooseAsync(enter: false, now);
        Assert.Equal(DownloadBrowser.Column.Session, browser.Active);
        await browser.ChooseAsync(enter: true, now);
        await downloads.Download(21)!.Task;
        Assert.Equal([21], archive.Imported);
        text = await fixture.RenderAsync(display, 120, 35);
        Assert.Contains("✓ saved", text);
        Assert.Contains("Enter replays it", text);

        // Qualifying is on now, so it isn't in the archive yet
        state.CursorOffset = 3;
        browser.Sync(now);
        Assert.Equal("Qualifying", browser.Session(now)?.Name);
        await browser.ChooseAsync(enter: true, now);
        Assert.Null(downloads.Download(24));

        // Back to the events, and down to last week's
        browser.Back(now);
        state.CursorOffset = 1;
        browser.Sync(now);
        Assert.Equal("Las Vegas Grand Prix", browser.Event(now)?.Name);

        // Enter on the saved practice session replays it
        await browser.ChooseAsync(enter: false, now);
        browser.Back(now);
        state.CursorOffset = 0;
        browser.Sync(now);
        await browser.ChooseAsync(enter: false, now);
        await browser.ChooseAsync(enter: true, now);
        Assert.True(state.SessionStarted);
        Assert.Equal(Screen.PitWallTiming, state.CurrentScreen);
    }

    /// <summary>An F1 TV token with an active subscription, valid for a day.</summary>
    private static string FakeToken()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload = Convert
            .ToBase64String(
                Encoding.UTF8.GetBytes(
                    $$$"""{"SubscriptionStatus":"active","Exp":{{{now + 86400}}},"Iat":{{{now}}}}"""
                )
            )
            .TrimEnd('=');
        return """{"data":{"subscriptionToken":"header.""" + payload + """.signature"}}""";
    }
}

/// <summary>Downloading past sessions without an F1 TV login.</summary>
public class DownloadSessionLoginTests(NoSessionFixture fixture) : IClassFixture<NoSessionFixture>
{
    [Fact]
    public async Task AsksToLogIn()
    {
        var browser = fixture.Services.GetRequiredService<DownloadBrowser>();
        var state = fixture.Services.GetRequiredService<State>();
        state.CurrentScreen = Screen.DownloadSession;
        browser.Open(DateTimeOffset.UtcNow);

        var text = await fixture.RenderAsync(
            fixture.Services.GetRequiredService<DownloadSessionDisplay>(),
            100,
            30
        );
        Assert.Contains("needs an F1 TV login", text);

        await browser.ChooseAsync(enter: true, DateTimeOffset.UtcNow);
        Assert.Equal(Screen.ManageAccount, state.CurrentScreen);
    }
}
