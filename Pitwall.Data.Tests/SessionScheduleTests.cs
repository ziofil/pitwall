using System.Net;
using Microsoft.Extensions.Logging.Abstractions;

namespace Pitwall.Data.Tests;

public class SessionScheduleTests
{
    /// <summary>
    /// F1's schedule for a São Paulo weekend this year. Without a login the season's index is
    /// refused, as F1 does, and only the session live timing is set up for is known.
    /// </summary>
    private sealed class FakeImporter(bool loggedIn = true) : IDataImporter
    {
        public Task<ListMeetingsApiResponse> GetMeetingsAsync(int year) =>
            loggedIn
                ? Task.FromResult(
                    new ListMeetingsApiResponse
                    {
                        Year = year,
                        Meetings =
                        [
                            new()
                            {
                                Key = 1,
                                Name = "São Paulo Grand Prix",
                                Location = "São Paulo",
                                Sessions = [Session("Race", 8, 14), Session("Qualifying", 7, 15)],
                            },
                        ],
                    }
                )
                : Task.FromException<ListMeetingsApiResponse>(
                    new HttpRequestException(null, null, HttpStatusCode.Unauthorized)
                );

        public Task<CurrentSessionResponse> GetCurrentSessionAsync() =>
            Task.FromResult(
                new CurrentSessionResponse
                {
                    Key = 7,
                    Name = "Qualifying",
                    Type = "Qualifying",
                    StartDate = new DateTime(DateTime.UtcNow.Year, 11, 7, 15, 0, 0),
                    EndDate = new DateTime(DateTime.UtcNow.Year, 11, 7, 16, 0, 0),
                    GmtOffset = TimeSpan.FromHours(-3),
                    Meeting = new()
                    {
                        Key = 1,
                        Name = "São Paulo Grand Prix",
                        Location = "São Paulo",
                    },
                }
            );

        // Local times at Interlagos, three hours behind UTC
        private static ListMeetingsApiResponse.Meeting.Session Session(
            string name,
            int day,
            int hour
        ) =>
            new()
            {
                Key = day,
                Name = name,
                Type = name,
                StartDate = new DateTime(DateTime.UtcNow.Year, 11, day, hour, 0, 0),
                EndDate = new DateTime(DateTime.UtcNow.Year, 11, day, hour + 1, 0, 0),
                GmtOffset = TimeSpan.FromHours(-3),
            };

        public Task ImportSessionAsync(int year, int meetingKey, int sessionKey) =>
            Task.CompletedTask;

        public Task ImportSessionAsync(
            int year,
            ListMeetingsApiResponse.Meeting meeting,
            int sessionKey
        ) => Task.CompletedTask;
    }

    private static DateTimeOffset Utc(int day, int hour, int minute = 0) =>
        new(DateTime.UtcNow.Year, 11, day, hour, minute, 0, TimeSpan.Zero);

    private static SessionSchedule Schedule(bool loggedIn = true) =>
        new(new FakeImporter(loggedIn), NullLogger<SessionSchedule>.Instance);

    [Fact]
    public void FindsTheSessionOnNowAndTheNextOne()
    {
        var schedule = Schedule();

        // Qualifying runs 18:00-19:00 UTC, and counts as on a little either side
        Assert.Equal("Qualifying", schedule.Current(Utc(7, 18, 30))?.Name);
        Assert.Equal("Qualifying", schedule.Current(Utc(7, 17, 50))?.Name);
        Assert.Equal("Qualifying", schedule.Current(Utc(7, 19, 20))?.Name);
        Assert.Null(schedule.Current(Utc(7, 21)));
        Assert.Equal("Race", schedule.Next(Utc(7, 21))?.Name);
        Assert.Equal("Qualifying", schedule.Last(Utc(7, 21))?.Name);
    }

    [Fact]
    public void KnowsTheSessionOnNowWithoutALogin()
    {
        var schedule = Schedule(loggedIn: false);

        var live = schedule.Current(Utc(7, 18, 30));
        Assert.Equal("Qualifying", live?.Name);
        Assert.Equal("São Paulo Grand Prix", live?.Meeting);
        Assert.Null(schedule.Next(Utc(7, 21)));
    }

    [Fact]
    public void GivesTheWeekendsTimetableInOrder()
    {
        var schedule = Schedule();

        Assert.Equal(["Qualifying", "Race"], schedule.Weekend(Utc(7, 18, 30)).Select(x => x.Name));
        // Between sessions, the weekend of the next one
        Assert.Equal(2, schedule.Weekend(Utc(7, 21)).Count);
        Assert.Empty(schedule.Weekend(Utc(9, 12)));
    }
}
