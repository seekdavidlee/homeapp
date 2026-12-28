using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class Recordings
{
    [Parameter] public Guid? ActionId { get; set; }
    [Parameter] public int Page { get; set; }
    [Parameter] public string? SessionId { get; set; }
    [Parameter] public int? PartNumber { get; set; }
    private List<RecordingSession> sessions = [];
    private List<RecordingPart> parts = [];
    private RecordingSession? selected;
    private RecordingPart? playing;
    private bool hasOlder;
    private string? error, playbackProblem;

    private static string DisplayTime(RecordingSession session) =>
        session.Triggered.ToLocalTime().ToString("yyyy-MM-dd h:mm tt", CultureInfo.InvariantCulture);

    private string HistoryLink(int page, string? session = null, int? part = null, bool jumpToPlayer = true)
    {
        var path = ActionId is { } action ? $"/recordings/action/{action}" : "/recordings";
        var query = new Dictionary<string, string?>();
        if (page > 0) query["page"] = (page + 1).ToString(CultureInfo.InvariantCulture);
        if (session != null) query["session"] = session;
        if (part != null) query["part"] = part.Value.ToString(CultureInfo.InvariantCulture);
        return QueryHelpers.AddQueryString(path, query) + (session != null && jumpToPlayer ? "#recording-player" : "");
    }

    protected override void OnInitialized()
    {
        try
        {
            var history = Store.RecordingHistory(ActionId, Page);
            hasOlder = history.Count > DeviceStore.RecordingsPageSize;
            sessions = history.Take(DeviceStore.RecordingsPageSize).ToList();
            if (SessionId == null) return;
            selected = sessions.Find(session => session.Id == SessionId)
                ?? Store.RecordingHistory(ActionId, 0, SessionId).SingleOrDefault();
            if (selected == null)
            {
                error = "This recording session is unavailable.";
                return;
            }
            parts = Store.RecordingParts(selected.Id);
            playing = parts.Find(part => part.Number == PartNumber)
                ?? parts.Find(part => part.BlobName != null && !part.Unavailable) ?? parts.FirstOrDefault();
            if (playing != null) playbackProblem = Media.PlaybackProblem(playing);
        }
        catch (SqliteException ex)
        {
            Logger.LogError(ex, "Could not load recording history");
            error = "Could not load recording history. Check database storage and try again.";
            selected = null;
        }
    }
}
