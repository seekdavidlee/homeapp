using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;

namespace HomeApp;

internal sealed record AgendaEvent(string Title, DateOnly Day, DateTimeOffset Start, DateTimeOffset End, bool AllDay);

internal sealed record CalendarAgenda(DateOnly Today, DateTimeOffset NextMidnight, AgendaEvent[] Events)
{
    internal static CalendarAgenda Build(Calendar calendar, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var start = today.ToDateTime(TimeOnly.MinValue);
        var end = start.AddDays(8);
        DateTimeOffset LocalMidnight(DateTime day) => new CalDateTime(day, zone.Id).AsUtc;
        DateTimeOffset Instant(CalDateTime date) => date.IsFloating
            ? new CalDateTime(date.Value, zone.Id).AsUtc
            : date.AsUtc;
        DateTime OccurrenceKey(CalDateTime date) => date.HasTime ? Instant(date).UtcDateTime : date.Value;

        List<AgendaEvent> events = [];
        var options = new EvaluationOptions { MaxUnmatchedIncrementsLimit = 1000 };
        foreach (var series in calendar.Events.GroupBy(item => item.Uid))
        {
            var changes = series.Where(item => item.RecurrenceIdentifier is not null)
                .GroupBy(item => OccurrenceKey(item.RecurrenceIdentifier!.StartTime))
                .ToDictionary(group => group.Key, group => group.MaxBy(item => (item.Sequence, item.LastModified?.Value))!);
            var master = series.Where(item => item.RecurrenceIdentifier is null)
                .MaxBy(item => (item.Sequence, item.LastModified?.Value));
            if (master is { IsActive: false }) continue;
            foreach (var component in changes.Values.Concat(master is null ? [] : [master]))
            {
                if (!component.IsActive) continue;
                var first = component.DtStart ?? throw new InvalidDataException("Calendar event is missing its start.");
                var from = Bound(start);
                var until = Bound(end);
                CalDateTime Bound(DateTime date) => !first.HasTime ? new CalDateTime(date, hasTime: false)
                    : first.IsFloating ? new CalDateTime(date)
                    : new CalDateTime(LocalMidnight(date).UtcDateTime).ToTimeZone(first.TzId);

                foreach (var occurrence in component.GetOccurrences(from, options)
                             .TakeWhile(item => item.Period.StartTime < until))
                {
                    var occurrenceStart = occurrence.Period.StartTime;
                    if (component.RecurrenceIdentifier is null && changes.ContainsKey(OccurrenceKey(occurrenceStart))) continue;
                    if (events.Count >= 5000) throw new InvalidDataException("Calendar has too many upcoming events.");
                    var occurrenceEnd = occurrence.Period.EffectiveEndTime ?? occurrenceStart;
                    var allDay = !occurrenceStart.HasTime;
                    var startsAt = allDay ? LocalMidnight(occurrenceStart.Value) : Instant(occurrenceStart);
                    var endsAt = allDay ? LocalMidnight(occurrenceEnd.Value) : Instant(occurrenceEnd);
                    var localStart = TimeZoneInfo.ConvertTime(startsAt, zone);
                    var day = allDay ? DateOnly.FromDateTime(occurrenceStart.Value) : DateOnly.FromDateTime(localStart.DateTime);
                    // Give a spanning event one row, under Today if it started before this window.
                    events.Add(new(string.IsNullOrWhiteSpace(component.Summary) ? "(Untitled event)" : component.Summary,
                        day < today ? today : day, localStart, TimeZoneInfo.ConvertTime(endsAt, zone), allDay));
                }
            }
        }

        return new(today, LocalMidnight(start.AddDays(1)),
            events.OrderBy(item => item.Day).ThenBy(item => item.Start).ToArray());
    }
}
