namespace Pitwall.Console;

/// <summary>
/// Enter on the settings screen changes the setting under the cursor: on/off settings switch,
/// choices move to the next option, folders and addresses open a text box, and downloads start.
/// </summary>
public sealed class SettingsInputHandler(State state, SettingsStore store) : IInputHandler
{
    // Not on a download that's running or done, where there's nothing to change
    public bool IsEnabled =>
        store.Settings.ElementAtOrDefault(state.CursorOffset)
            is not { Kind: SettingKind.Download } download
        || store.CanDownload(download);

    public Screen[] ApplicableScreens => [Screen.Settings];

    public ConsoleKey[] Keys => [ConsoleKey.Enter];

    public string Description =>
        store.Settings.ElementAtOrDefault(state.CursorOffset)?.Kind switch
        {
            SettingKind.Folder or SettingKind.Text => "Edit",
            SettingKind.Download => "Download",
            _ => "Change",
        };

    public int Sort => 40;

    public async Task ExecuteAsync(
        ConsoleKeyInfo consoleKeyInfo,
        CancellationToken cancellationToken = default
    )
    {
        var setting = store.Settings.ElementAtOrDefault(state.CursorOffset);
        if (setting is null)
            return;

        switch (setting.Kind)
        {
            case SettingKind.Toggle or SettingKind.Choice:
                await store.SaveAsync(setting, store.Next(setting));
                break;
            case SettingKind.Download:
                store.StartDownload(setting);
                break;
            default:
                state.TextInput = new TextInput(
                    store.Pending(setting) ?? store.Value(setting),
                    text => store.SaveAsync(setting, text)
                );
                break;
        }
    }
}
