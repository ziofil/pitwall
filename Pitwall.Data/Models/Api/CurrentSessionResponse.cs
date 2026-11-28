namespace Pitwall.Data;

/// <summary>
/// F1's <c>SessionInfo.json</c>: the session live timing is set up for. That's the one on now,
/// or between sessions the last one or the next. Unlike the season's index, anyone can read it
/// without an F1 TV login.
/// </summary>
public sealed record CurrentSessionResponse : ListMeetingsApiResponse.Meeting.Session
{
    public required MeetingDetail Meeting { get; set; }

    public sealed record MeetingDetail
    {
        public required int Key { get; set; }
        public required string Name { get; set; }
        public required string Location { get; set; }
    }
}
