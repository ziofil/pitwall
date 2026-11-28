using System.Text;
using System.Text.Json;

namespace Pitwall.Data.Tests;

public class CurrentSessionResponseTests
{
    // F1's SessionInfo.json during qualifying at the 2026 Qatar Grand Prix, byte order mark and all
    private const string SessionInfo = """
        {"Meeting":{"Key":1301,"Name":"Qatar Grand Prix","OfficialName":"FORMULA 1 QATAR AIRWAYS QATAR GRAND PRIX 2026","Location":"Lusail","Number":22,"Country":{"Key":149,"Code":"QAT","Name":"Qatar"},"Circuit":{"Key":150,"ShortName":"Lusail"}},"SessionStatus":"Inactive","ArchiveStatus":{"Status":"Generating"},"Key":11424,"Type":"Qualifying","Name":"Qualifying","StartDate":"2026-11-28T21:00:00","EndDate":"2026-11-28T22:00:00","GmtOffset":"03:00:00","Path":"2026/2026-11-29_Qatar_Grand_Prix/2026-11-28_Qualifying/"}
        """;

    [Fact]
    public async Task ReadsF1sCurrentSession()
    {
        using var stream = new MemoryStream([
            .. Encoding.UTF8.GetPreamble(),
            .. Encoding.UTF8.GetBytes(SessionInfo),
        ]);
        var session = await JsonSerializer.DeserializeAsync(
            stream,
            TimingDataSerializerContext.Raw.CurrentSessionResponse
        );

        Assert.NotNull(session);
        Assert.Equal(11424, session.Key);
        Assert.Equal("Qualifying", session.Name);
        Assert.Equal("Qatar Grand Prix", session.Meeting.Name);
        Assert.Equal("Lusail", session.Meeting.Location);
        Assert.Equal(TimeSpan.FromHours(3), session.GmtOffset);
        Assert.Equal(new DateTime(2026, 11, 28, 21, 0, 0), session.StartDate);
    }
}
