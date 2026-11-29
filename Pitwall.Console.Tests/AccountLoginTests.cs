using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pitwall.Data;

namespace Pitwall.Console.Tests;

/// <summary>
/// Logging in where the login window can't open, such as on ARM Linux, which SharpWebview ships
/// no webview library for.
/// </summary>
public class AccountLoginTests(NoSessionFixture fixture) : IClassFixture<NoSessionFixture>
{
    private T Get<T>()
        where T : notnull => fixture.Services.GetRequiredService<T>();

    [Fact]
    public async Task SaysHowToLogInInsteadOfOpeningTheWindow()
    {
        var account = Get<Formula1Account>();
        account.Refresh(null);
        var state = Get<State>();
        state.CurrentScreen = Screen.ManageAccount;
        var login = new AccountLogin(account, NullLogger<AccountLogin>.Instance)
        {
            WindowAvailable = false,
        };

        var text = await fixture.RenderAsync(new ManageAccountDisplay(state, account, login));
        Assert.Contains("The login window can't open on this system.", text);
        Assert.DoesNotContain("Press Enter", text);
        Assert.False(new ManageAccountInputHandler(state, login, account).IsEnabled);
    }

    [Fact]
    public async Task LoggingInFailsWithoutCreatingTheWindow()
    {
        var login = new AccountLogin(Get<Formula1Account>(), NullLogger<AccountLogin>.Instance)
        {
            WindowAvailable = false,
        };
        var statuses = new List<AccountLogin.LoginStatus>();

        // Creating the window would wait for the main thread, which no test runs, and without its
        // library its finalizer would end the process at the next collection
        var payload = await login.LoginAsync(statuses.Add).WaitAsync(TimeSpan.FromSeconds(5));
        GC.Collect();
        GC.WaitForPendingFinalizers();

        Assert.Null(payload);
        Assert.Equal([AccountLogin.LoginStatus.Failed], statuses);
        Assert.False(login.WindowUsed);
    }

    [Fact]
    public void CheckingForTheWindowNeverThrows()
    {
        var login = new AccountLogin(Get<Formula1Account>(), NullLogger<AccountLogin>.Instance);
        _ = login.WindowAvailable;
    }
}
