using System.IO.Compression;

namespace Pitwall.Console.Tests;

/// <summary>The recorded sessions in the repository's <c>Sample Data</c> folder.</summary>
internal static class SampleData
{
    private static readonly Lock UnpackLock = new();

    /// <summary>
    /// The folder of a recording, ready to replay. One kept gzipped (<c>live.jsonl.gz</c>) is
    /// unpacked next to the test assembly the first time, and again when the recording changes.
    /// </summary>
    public static string Folder(string name)
    {
        var source = Find(name);
        var packed = Path.Join(source, "live.jsonl.gz");
        if (!File.Exists(packed))
            return source;

        var directory = Path.Join(AppContext.BaseDirectory, "samples", name);
        var live = Path.Join(directory, "live.jsonl");
        lock (UnpackLock)
        {
            if (
                File.Exists(live)
                && File.GetLastWriteTimeUtc(live) >= File.GetLastWriteTimeUtc(packed)
            )
                return directory;

            Directory.CreateDirectory(directory);
            File.Copy(
                Path.Join(source, "subscribe.json"),
                Path.Join(directory, "subscribe.json"),
                overwrite: true
            );
            // Under a temporary name first, so an interrupted unpack isn't taken for a whole one
            using (var input = new GZipStream(File.OpenRead(packed), CompressionMode.Decompress))
            using (var output = File.Create(live + ".partial"))
                input.CopyTo(output);
            File.Move(live + ".partial", live, overwrite: true);
        }
        return directory;
    }

    private static string Find(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Join(directory.FullName, "Sample Data", name);
            if (Directory.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException($"Couldn't find Sample Data/{name}");
    }
}
