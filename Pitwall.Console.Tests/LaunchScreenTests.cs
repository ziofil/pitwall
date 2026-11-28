using Microsoft.Extensions.DependencyInjection;
using Pitwall.Data;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Pitwall.Console.Tests;

/// <summary>The launch screen before any session has started, with nothing on.</summary>
public class LaunchScreenTests(NoSessionFixture fixture) : IClassFixture<NoSessionFixture>
{
    [Theory]
    [InlineData(80, 24)]
    [InlineData(120, 35)]
    [InlineData(160, 45)]
    public async Task OffersTheWaysToStartASession(int width, int height)
    {
        await fixture.Services.GetRequiredService<SessionSchedule>().RefreshAsync();
        var display = fixture.Services.GetRequiredService<MainDisplay>();
        var text = await fixture.RenderAsync(display, width, height);

        // Nothing to watch live between sessions, but the next one is shown
        Assert.DoesNotContain("Watch", text);
        Assert.Contains("Nothing on right now. Next:", text);
        Assert.Contains("Replay a session", text);
        Assert.Contains("Download a past session", text);
        Assert.DoesNotContain("Open the pit wall", text);
    }
}

/// <summary>The launch screen while a session is on: qualifying at the Qatar Grand Prix.</summary>
public class LiveLaunchScreenTests(LiveSessionFixture fixture) : IClassFixture<LiveSessionFixture>
{
    [Theory]
    [InlineData(80, 24)]
    [InlineData(120, 35)]
    [InlineData(160, 45)]
    public async Task ShowsTheSessionOnNow(int width, int height)
    {
        await fixture.Services.GetRequiredService<SessionSchedule>().RefreshAsync();
        var display = fixture.Services.GetRequiredService<MainDisplay>();
        var text = await fixture.RenderAsync(new InTerminal(display, height), width, height);

        Assert.Contains("LIVE NOW", text);
        Assert.Contains("Qatar Grand Prix", text);
        Assert.Contains("Watch Qatar GP Qualifying live", text);
        Assert.Contains("Download a past session", text);
        // Everything fits, down to the last menu entry
        Assert.Contains("Quit", text);
        if (height >= 35)
            Assert.Contains("This weekend", text);
    }

    /// <summary>
    /// A display drawn as the console loop draws it: in the terminal's height, less the line of
    /// keys along the bottom.
    /// </summary>
    private sealed class InTerminal(IDisplay display, int height) : IDisplay
    {
        public Screen Screen => display.Screen;

        public async Task<IRenderable> GetContentAsync() =>
            new Layout("Root").SplitRows(
                new Layout("Content", await display.GetContentAsync()).Size(height - 1)
            );
    }
}
