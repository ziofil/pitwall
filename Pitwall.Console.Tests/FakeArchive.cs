using Microsoft.Extensions.Options;
using Pitwall.Data;
using Session = Pitwall.Data.ListMeetingsApiResponse.Meeting.Session;

namespace Pitwall.Console.Tests;

/// <summary>
/// F1's schedule and archive half an hour into qualifying at the Qatar Grand Prix: practice and
/// the sprint are over, the race is tomorrow, and the Las Vegas Grand Prix a week ago is all in
/// the archive. Every season has the same events. Downloads write an empty recording.
/// </summary>
internal sealed class FakeArchive(IOptions<LiveTimingOptions> options) : IDataImporter
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly TimeSpan Qatar = TimeSpan.FromHours(3);
    private static readonly TimeSpan LasVegas = TimeSpan.FromHours(-8);

    private static readonly ListMeetingsApiResponse.Meeting Lusail = new()
    {
        Key = 2,
        Name = "Qatar Grand Prix",
        Location = "Lusail",
        Sessions =
        [
            Session(21, "Practice 1", Now - TimeSpan.FromHours(26), Qatar),
            Session(22, "Sprint Qualifying", Now - TimeSpan.FromHours(22), Qatar),
            Session(23, "Sprint", Now - TimeSpan.FromHours(5), Qatar),
            Session(24, "Qualifying", Now - TimeSpan.FromMinutes(30), Qatar),
            Session(25, "Race", Now + TimeSpan.FromHours(24), Qatar),
        ],
    };

    private static readonly ListMeetingsApiResponse.Meeting Vegas = new()
    {
        Key = 1,
        Name = "Las Vegas Grand Prix",
        Location = "Las Vegas",
        Sessions =
        [
            Session(11, "Practice 1", Now - TimeSpan.FromDays(8), LasVegas),
            Session(12, "Qualifying", Now - TimeSpan.FromDays(7), LasVegas),
            Session(13, "Race", Now - TimeSpan.FromDays(6), LasVegas),
        ],
    };

    /// <summary>The sessions downloaded, by key.</summary>
    public List<int> Imported { get; } = [];

    public Task<ListMeetingsApiResponse> GetMeetingsAsync(int year) =>
        Task.FromResult(new ListMeetingsApiResponse { Year = year, Meetings = [Vegas, Lusail] });

    public Task<CurrentSessionResponse> GetCurrentSessionAsync()
    {
        var qualifying = Lusail.Sessions[3];
        return Task.FromResult(
            new CurrentSessionResponse
            {
                Key = qualifying.Key,
                Name = qualifying.Name,
                Type = qualifying.Type,
                StartDate = qualifying.StartDate,
                EndDate = qualifying.EndDate,
                GmtOffset = qualifying.GmtOffset,
                Path = qualifying.Path,
                Meeting = new()
                {
                    Key = Lusail.Key,
                    Name = Lusail.Name,
                    Location = Lusail.Location,
                },
            }
        );
    }

    public Task ImportSessionAsync(int year, int meetingKey, int sessionKey) =>
        ImportSessionAsync(year, meetingKey == Vegas.Key ? Vegas : Lusail, sessionKey);

    public async Task ImportSessionAsync(
        int year,
        ListMeetingsApiResponse.Meeting meeting,
        int sessionKey
    )
    {
        var session = meeting.Sessions.Single(x => x.Key == sessionKey);
        var directory = Path.Join(
            options.Value.DataDirectory,
            DataImporter.SessionFolderName(year, meeting.Location, session.Name)
        );
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Join(directory, "subscribe.json"), "{}");
        await File.WriteAllTextAsync(Path.Join(directory, "live.jsonl"), "");
        lock (Imported)
            Imported.Add(sessionKey);
    }

    /// <summary>An hour-long session, with its times local to the track as F1 gives them.</summary>
    private static Session Session(int key, string name, DateTimeOffset start, TimeSpan offset) =>
        new()
        {
            Key = key,
            Name = name,
            Type = name,
            StartDate = start.ToOffset(offset).DateTime,
            EndDate = start.ToOffset(offset).DateTime.AddHours(1),
            GmtOffset = offset,
            Path = $"{start.Year}/{name.Replace(' ', '_')}/",
        };
}
