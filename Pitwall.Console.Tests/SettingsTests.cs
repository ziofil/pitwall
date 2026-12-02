using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Pitwall.Data;

namespace Pitwall.Console.Tests;

/// <summary>The settings screen's logic, against a temporary config file.</summary>
public sealed class SettingsTests : IDisposable
{
    private readonly string _directory = Path.Join(
        Path.GetTempPath(),
        $"pitwall-settings-{Guid.NewGuid():N}"
    );
    private readonly string _previousPath = ConfigFile.FilePath;
    private readonly ConsoleOptions _console = new();
    private readonly LiveTimingOptions _liveTiming = new();
    private readonly FakeModel _model = new();
    private readonly SettingsStore _store;

    /// <summary>A transcription model whose download finishes, or fails, when the test says.</summary>
    private sealed class FakeModel : ITranscriptionProvider
    {
        public TaskCompletionSource Download { get; set; } = new();

        public string ModelPath => "model.bin";

        public bool IsModelDownloaded { get; private set; }

        public double DownloadProgress => 0.42;

        public async Task EnsureModelDownloaded()
        {
            await Download.Task;
            IsModelDownloaded = true;
        }

        public Task<string> TranscribeFromFileAsync(
            string filePath,
            CancellationToken cancellationToken = default
        ) => Task.FromResult("");
    }

    public SettingsTests()
    {
        Directory.CreateDirectory(_directory);
        ConfigFile.FilePath = Path.Join(_directory, "config.json");
        _store = new SettingsStore(
            Options.Create(_console),
            Options.Create(_liveTiming),
            _model,
            NullLogger<SettingsStore>.Instance
        );
    }

    public void Dispose()
    {
        ConfigFile.FilePath = _previousPath;
        Directory.Delete(_directory, recursive: true);
    }

    private Setting Find(string path) => _store.Settings.Single(x => x.Path == path);

    private JsonObject File() =>
        JsonNode.Parse(System.IO.File.ReadAllText(ConfigFile.FilePath))!.AsObject();

    [Fact]
    public async Task TheFrameRateSavesAsANumberAndAppliesNow()
    {
        var frameRate = Find("FrameRate");
        Assert.Equal("30", _store.Value(frameRate));
        Assert.Equal("60", _store.Next(frameRate));

        Assert.Null(await _store.SaveAsync(frameRate, "60"));

        Assert.Equal(60, _console.FrameRate);
        Assert.Equal(TimeSpan.FromSeconds(1.0 / 60), _console.LiveFrameInterval());
        Assert.Equal(60, File()["FrameRate"]!.GetValue<int>());
        Assert.Null(_store.Pending(frameRate));
    }

    [Fact]
    public async Task TogglingANotificationSavesItAndAppliesItNow()
    {
        var notify = Find("Notify");
        Assert.Equal("On", _store.Value(notify));

        Assert.Null(await _store.SaveAsync(notify, _store.Next(notify)));

        Assert.Equal("Off", _store.Value(notify));
        Assert.False(_liveTiming.Notify);
        Assert.False(File()["Notify"]!.GetValue<bool>());
    }

    [Fact]
    public async Task RestartSettingsShowTheSavedValueAsPending()
    {
        var sleep = Find("PreventDisplaySleep");

        await _store.SaveAsync(sleep, _store.Next(sleep));

        Assert.Equal("Off", _store.Value(sleep));
        Assert.Equal("On", _store.Pending(sleep));
        Assert.True(File()["PreventDisplaySleep"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ExistingSettingsAreKeptAndMatchedIgnoringCase()
    {
        System.IO.File.WriteAllText(
            ConfigFile.FilePath,
            """{ "notify": true, "formula1AccessToken": "abc" }"""
        );

        await _store.SaveAsync(Find("Notify"), "Off");

        var file = File();
        Assert.False(file["notify"]!.GetValue<bool>());
        Assert.Equal(2, file.Count);
        Assert.Equal("abc", file["formula1AccessToken"]!.GetValue<string>());
    }

    [Fact]
    public async Task FoldersAreCreatedAndNestedSettingsWritten()
    {
        var folder = Path.Join(_directory, "data");
        Assert.Null(await _store.SaveAsync(Find("DataDirectory"), folder));
        Assert.True(Directory.Exists(folder));

        // Nested settings are written as nested objects
        await ConfigFile.SetAsync("Section:Value", "x");
        Assert.Equal("x", File()["Section"]!["Value"]!.GetValue<string>());
    }

    [Fact]
    public async Task ChoicesCycleAndAutomaticRemovesTheSetting()
    {
        var protocol = Find("ForceGraphicsProtocol");
        Assert.Equal("Automatic", _store.Value(protocol));

        await _store.SaveAsync(protocol, _store.Next(protocol));
        Assert.Equal("iTerm", File()["ForceGraphicsProtocol"]!.GetValue<string>());

        await _store.SaveAsync(protocol, "Automatic");
        Assert.Null(File()["ForceGraphicsProtocol"]);
    }

    [Fact]
    public void TheTranscriptionModelDownloadsFromSettings()
    {
        var model = Find("TranscriptionModel");
        Assert.Equal("Off · Enter downloads the model, 550 MB", _store.Value(model));
        Assert.True(_store.CanDownload(model));

        _store.StartDownload(model);
        Assert.Equal("Downloading the model… 42%", _store.Value(model));
        Assert.False(_store.CanDownload(model));

        _model.Download.SetResult();
        Assert.True(
            SpinWait.SpinUntil(() => _store.Value(model) == "On · the model is downloaded", 5000)
        );
        Assert.False(_store.CanDownload(model));
        // Nothing is written to the config file
        Assert.False(System.IO.File.Exists(ConfigFile.FilePath));
    }

    [Fact]
    public void AFailedDownloadSaysWhyAndCanBeTriedAgain()
    {
        var model = Find("TranscriptionModel");
        _model.Download.SetException(new HttpRequestException("No route to host"));

        _store.StartDownload(model);

        Assert.True(SpinWait.SpinUntil(() => _store.CanDownload(model), 5000));
        Assert.Equal("Download failed: No route to host · Enter tries again", _store.Value(model));
    }
}
