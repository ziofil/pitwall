using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Pitwall.Data;
using SharpWebview;
using SharpWebview.Content;

namespace Pitwall.Console;

public sealed class AccountLogin(Formula1Account accountService, ILogger<AccountLogin> logger)
{
    /// <summary>
    /// Whether the login window has already been opened in this run. It can only be opened once:
    /// opening a second one crashes the app on macOS, so a restart is needed to log in again.
    /// </summary>
    public bool WindowUsed { get; private set; }

    private bool? _windowAvailable;

    /// <summary>
    /// Whether the login window can open on this system: the native webview library it's drawn
    /// with has to load, and on Linux WebKitGTK with it. SharpWebview ships no build of the library
    /// for ARM Linux, so there it never can. Checked the first time it's asked, as loading the
    /// library loads WebKitGTK too. Tests set it.
    /// </summary>
    public bool WindowAvailable
    {
        get => _windowAvailable ??= CanLoadWebview();
        internal set => _windowAvailable = value;
    }

    /// <summary>What to do where <see cref="WindowAvailable"/> is false, as console markup.</summary>
    public const string WindowUnavailableMarkup = """
        [yellow]The login window can't open on this system.[/] On Linux it needs WebKitGTK installed, and Pitwall has no login window for ARM Linux yet.
        Log in with your own browser and copy the token into the config file instead: see https://github.com/ziofil/pitwall#f1-tv-account
        """;

    public async Task<Formula1Account.TokenPayload?> LoginAsync(Action<LoginStatus> onStatusUpdate)
    {
        // Don't even create the window without its library: the constructor throws, and then the
        // half-built window's finalizer calls into the library again and throws on the finalizer
        // thread, which ends the process a moment later
        if (!WindowAvailable)
        {
            onStatusUpdate(LoginStatus.Failed);
            return null;
        }

        WindowUsed = true;
        await MainThreadDispatch.Execute(async () => await LoginCoreAsync(onStatusUpdate));
        return accountService.Payload;
    }

    public async Task LogoutAsync()
    {
        await ConfigFile.SetAsync(nameof(ConsoleOptions.Formula1AccessToken), null);

        // Stop using the token in this run too, not just from the next start
        accountService.Refresh(null);
    }

    private async Task LoginCoreAsync(Action<LoginStatus> onStatusUpdate)
    {
        var token = LoginWithWebView(onStatusUpdate);

        if (token is null)
            return;

        // Read in the existing config file, then write out the file including the access token
        // We read the file rather than just save the config to try and avoid changing other contents in the file
        // e.g. we might have config set by environment variables that shouldn't end up in the file
        // or the file might have keys in it that we don't read in to config, but we shouldn't remove from the file.
        await ConfigFile.SetAsync(nameof(ConsoleOptions.Formula1AccessToken), token);

        accountService.Refresh(token);

        if (accountService.IsAuthenticated != Formula1Account.AuthenticationResult.Success)
        {
            onStatusUpdate(LoginStatus.Failed);
        }
    }

    private string? LoginWithWebView(Action<LoginStatus> onStatusUpdate)
    {
        if (OperatingSystem.IsLinux())
        {
            // Workaround for Nvidia driver issues and Wayland
            // See https://github.com/JustAman62/undercut-f1/issues/144
            Environment.SetEnvironmentVariable("WEBKIT_DISABLE_DMABUF_RENDERER", "1");
        }

        using var webView = new Webview(debug: false, interceptExternalLinks: false);

        var cookie = default(string);

        webView
            .SetTitle("Login to Formula 1")
            .SetSize(1024, 768, WebviewHint.None)
            .SetSize(400, 400, WebviewHint.Min)
            .Bind(
                "sendLoginCookie",
                (id, req) =>
                {
                    // The params are sent as an array of strings
                    // We know theres only one element, so strip the array start and end chars to get the element.
                    cookie = req[2..^2];

                    logger.LogDebug("F1 account cookie received from WebView binding");
                    onStatusUpdate(LoginStatus.TokenReceived);

                    webView.Terminate();
                }
            )
            .InitScript(GetInitScript())
            .Navigate(new UrlContent("https://account.formula1.com/#/en/login"))
            // Run() blocks until the WebView is closed.
            .Run();

        if (cookie is null)
        {
            logger.LogDebug("No cookie set when WebView closed");
            onStatusUpdate(LoginStatus.Failed);
            return null;
        }

        onStatusUpdate(LoginStatus.Complete);

        return cookie;
    }

    /// <summary>Loads the webview library the way <see cref="Webview"/>'s native calls will.</summary>
    private bool CanLoadWebview()
    {
        try
        {
            NativeLibrary.Load("webview", typeof(Webview).Assembly, null);
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException)
        {
            logger.LogWarning(e, "The login window can't open: its webview library didn't load");
            return false;
        }
    }

    private static string GetInitScript()
    {
        var cookieHandling = """
            function getCookie(name) {
                return (name = (document.cookie + ';').match(new RegExp(name + '=.*;'))) && name[0].split(/=|;/)[1];
            }

            var previousCookie = "";
            setInterval(() => {
                let cookie = getCookie('login-session');
                if (cookie && previousCookie !== cookie) {
                    sendLoginCookie(cookie);
                    previousCookie = cookie;
                    document.body.insertAdjacentText('afterbegin', 'Login Complete, you may now close the browser');
                }
            }, 1000);
            """;

        if (OperatingSystem.IsMacOS())
        {
            // WebView on Mac doesn't handle keyboard shortcuts properly, so add handling manually
            // See https://github.com/webview/webview/issues/403#issuecomment-787569812
            // And https://github.com/facebook/sapling/commit/3c9d72bc43b17abe4a89cef63f22eee8a60269c2
            return $$"""
                {{cookieHandling}}

                window.addEventListener('keypress', (event) => {
                    if (!event.metaKey) { return; }
                    switch (event.key) {
                        case 'c':
                            document.execCommand('copy');
                            event.preventDefault();
                            return;
                        case 'x':
                            document.execCommand('cut');
                            event.preventDefault();
                            return;
                        case 'v':
                            document.execCommand('paste');
                            event.preventDefault();
                            return;
                        case 'a':
                            document.execCommand('selectAll');
                            event.preventDefault();
                            return;
                        case 'z':
                            document.execCommand('undo');
                            event.preventDefault();
                            return;
                    }
                });
                """;
        }
        else
        {
            return cookieHandling;
        }
    }

    public enum LoginStatus
    {
        TokenReceived,
        Failed,
        Complete,
    }
}
