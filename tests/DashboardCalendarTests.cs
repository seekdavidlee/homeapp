using System.Net;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Ical.Net;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class DashboardCalendarTests
{
    private const string Address = "https://calendar.google.com/calendar/ical/example%40example.test/private-fake-token/basic.ics";
    private const string Replacement = "https://calendar.google.com/calendar/ical/other%40example.test/private-other-token/basic.ics";
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("HomeAppCalendarTests-");

    [TestCleanup]
    public void Cleanup() => root.Delete(recursive: true);

    [TestMethod]
    [DataRow(Address, true)]
    [DataRow("http://calendar.google.com/calendar/ical/example/private-fake/basic.ics", false)]
    [DataRow("https://calendar.google.com.example.test/calendar/ical/example/private-fake/basic.ics", false)]
    [DataRow("https://calendar.google.com/calendar/ical/example/public/basic.ics", false)]
    [DataRow("https://calendar.google.com/calendar/ical/example%2Ffoo/private-fake/basic.ics", false)]
    [DataRow("https://calendar.google.com/calendar/ical/example/private-fake/basic.ics?extra=1", false)]
    [DataRow("https://user@calendar.google.com/calendar/ical/example/private-fake/basic.ics", false)]
    public void OnlyAcceptsPrivateGoogleCalendarUrls(string url, bool accepted) =>
        Assert.AreEqual(accepted, DashboardCalendarFeed.ValidateAddress(url) is not null);

    [TestMethod]
    public void AgendaHandlesRecurrencesChangesCancellationAndDstWithoutRepeatingSpanningEvents()
    {
        var calendar = Calendar.Load(Ical("""
            BEGIN:VEVENT
            UID:series
            DTSTART;TZID=America/New_York:20260306T090000
            DURATION:PT1H
            RRULE:FREQ=DAILY;COUNT=6
            EXDATE;TZID=America/New_York:20260309T090000
            SUMMARY:Daily
            END:VEVENT
            BEGIN:VEVENT
            UID:series
            RECURRENCE-ID:20260308T130000Z
            DTSTART;TZID=America/New_York:20260308T150000
            DURATION:PT30M
            SUMMARY:Moved
            END:VEVENT
            BEGIN:VEVENT
            UID:series
            RECURRENCE-ID;TZID=America/New_York:20260310T090000
            STATUS:CANCELLED
            END:VEVENT
            BEGIN:VEVENT
            UID:overnight
            DTSTART:20260307T060000Z
            DTEND:20260309T060000Z
            SUMMARY:Overnight
            END:VEVENT
            BEGIN:VEVENT
            UID:days
            DTSTART;VALUE=DATE:20260307
            DTEND;VALUE=DATE:20260309
            SUMMARY:All day
            END:VEVENT
            BEGIN:VEVENT
            UID:floating
            DTSTART:20260308T081500
            SUMMARY:Floating
            END:VEVENT
            BEGIN:VEVENT
            UID:day7
            DTSTART;VALUE=DATE:20260314
            SUMMARY:Day seven
            END:VEVENT
            BEGIN:VEVENT
            UID:day8
            DTSTART;VALUE=DATE:20260315
            SUMMARY:Day eight
            END:VEVENT
            """))!;
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var agenda = CalendarAgenda.Build(calendar, new DateTimeOffset(2026, 3, 7, 18, 0, 0, TimeSpan.Zero), zone);

        CollectionAssert.AreEqual(new[] { "Overnight", "All day", "Daily", "Floating", "Moved", "Daily", "Day seven" },
            agenda.Events.Select(item => item.Title).ToArray());
        var moved = agenda.Events.Single(item => item.Title == "Moved");
        Assert.AreEqual(new DateTimeOffset(2026, 3, 8, 14, 0, 0, TimeSpan.FromHours(-5)), moved.Start);
        Assert.AreEqual(8, agenda.Events.Single(item => item.Title == "Floating").Start.Hour);
        Assert.IsTrue(agenda.Events.Single(item => item.Title == "All day").AllDay);

        var afterMidnight = CalendarAgenda.Build(calendar, agenda.NextMidnight, zone);
        Assert.AreEqual(new DateOnly(2026, 3, 8), afterMidnight.Today);
        Assert.AreEqual(TimeSpan.FromHours(23), afterMidnight.NextMidnight - agenda.NextMidnight);
        Assert.AreEqual(afterMidnight.Today, afterMidnight.Events.Single(item => item.Title == "Overnight").Day);
        Assert.AreEqual("Day eight", afterMidnight.Events[^1].Title);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("BEGIN:VEVENT\r\nBROKEN\r\nEND:VEVENT")]
    [DataRow("BEGIN:VEVENT\r\nEND:VTODO")]
    public async Task OptInRefreshesAtMidnightAndEveryFifteenMinutesAndKeepsLastSuccessOnFailure(string? malformedEvents)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new ScheduledClock(new(2026, 12, 21, 23, 55, 0, TimeSpan.Zero));
        using var handler = new FeedHandler(malformedEvents);
        using var client = new HttpClient(handler);
        var store = Open();
        using var feed = new DashboardCalendarFeed(store, client, clock, NullLogger<DashboardCalendarFeed>.Instance);
        var updates = Observe(feed);
        await feed.StartAsync(limit.Token);
        try
        {
            await WaitFor(updates, status => !status.Visible, limit.Token);
            Assert.AreEqual(0, handler.Requests);
            store.SaveDashboardCalendarPreferences(true, Address);
            var fresh = await WaitFor(updates, status => status.Updated is not null, limit.Token);
            Assert.AreEqual((true, true), Open().GetDashboardCalendarPreferences());
            Assert.AreEqual(1, handler.Requests);
            Assert.AreEqual(new DateOnly(2026, 12, 21), fresh.Agenda!.Today);
            var html = await RenderAgenda(feed);
            StringAssert.DoesNotMatch(html, new Regex("Finished|fake-token|Last updated"));
            var nextStart = new DateTimeOffset(2026, 12, 22, 2, 0, 0, TimeSpan.Zero);
            var weekday = HtmlEncoder.Default.Encode(nextStart.ToString("ddd"));
            var time = HtmlEncoder.Default.Encode(nextStart.ToString("t"));
            var compactHtml = Regex.Replace(html, @"\s+", " ");
            StringAssert.Matches(compactHtml, new Regex("""<h3>Today</h3><ul class="calendar-today"><li><div><time\b[^>]*>[^<]+</time><span>– <time\b[^>]*>[^<]+</time></span></div> ?<div class="calendar-today-title"><strong title="Ongoing">Ongoing</strong></div></li>"""));
            StringAssert.Contains(compactHtml, """<h3>Upcoming</h3><ul class="calendar-upcoming">""");
            StringAssert.Contains(compactHtml, $"""<li class="calendar-next"><span>{weekday}</span> <time datetime="{HtmlEncoder.Default.Encode(nextStart.ToString("O"))}">{time}</time> <strong title="Next event">Next event</strong></li>""");
            StringAssert.Contains(compactHtml, $"""<li><span>{weekday}</span> <span>All day</span> <strong title="Holiday">Holiday</strong></li>""");
            StringAssert.DoesNotMatch(html, new Regex("<h4>"));

            await clock.Tick(TimeSpan.FromMinutes(5), limit.Token);
            var midnight = await WaitFor(updates, status => status.Agenda?.Today.Day == 22, limit.Token);
            Assert.AreEqual(1, handler.Requests);
            Assert.AreEqual(fresh.Updated, midnight.Updated);
            Assert.AreEqual("New day seven", midnight.Agenda!.Events[^1].Title);
            var midnightHtml = await RenderAgenda(feed);
            StringAssert.Contains(midnightHtml, """<div class="calendar-today-title"><span class="calendar-next-label">Next</span><strong title="Next event">Next event</strong></div>""");
            var ongoingStart = new DateTimeOffset(2026, 12, 21, 23, 0, 0, TimeSpan.Zero);
            var ongoingEnd = ongoingStart.AddHours(2);
            StringAssert.Contains(midnightHtml,
                $""">{HtmlEncoder.Default.Encode($"{ongoingStart:MMM d}, {ongoingStart:t}")}</time><span>– <time""");
            StringAssert.Contains(midnightHtml,
                $""">{HtmlEncoder.Default.Encode($"{ongoingEnd:MMM d}, {ongoingEnd:t}")}</time></span>""");

            await clock.Tick(TimeSpan.FromMinutes(10), limit.Token);
            var stale = await WaitFor(updates, status => status.Error is not null, limit.Token);
            Assert.AreEqual(2, handler.Requests);
            Assert.AreEqual(fresh.Updated, stale.Updated);
            Assert.AreSame(midnight.Agenda, stale.Agenda);
            StringAssert.Contains(await RenderAgenda(feed), "Calendar may be out of date.");

            store.SaveDashboardCalendarPreferences(true, Replacement);
            var replacementFailure = await WaitFor(updates, status => status.Error is not null, limit.Token);
            Assert.AreEqual(3, handler.Requests);
            Assert.IsNull(replacementFailure.Agenda);
            Assert.IsNull(replacementFailure.Updated);

            store.SaveDashboardCalendarPreferences(true, removeFeed: true);
            await WaitFor(updates, status => status.Error == DashboardCalendarFeed.SetupError, limit.Token);
            Assert.IsNull(feed.Status.Agenda);
            Assert.AreEqual(3, handler.Requests);

            store.SaveDashboardCalendarPreferences(false);
            await WaitFor(updates, status => !status.Visible, limit.Token);
            Assert.IsNull(feed.Status.Agenda);
            Assert.AreEqual("", await RenderAgenda(feed));
            Assert.AreEqual(3, handler.Requests);
        }
        finally { await feed.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public async Task EnabledWithoutAFeedShowsSetupErrorWithoutMakingARequest()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var handler = new FeedHandler();
        var store = Open();
        store.SaveDashboardCalendarPreferences(true);
        using var feed = new DashboardCalendarFeed(store, new HttpClient(handler), TimeProvider.System,
            NullLogger<DashboardCalendarFeed>.Instance);
        var updates = Observe(feed);
        await feed.StartAsync(limit.Token);
        try
        {
            await WaitFor(updates, status => status.Error == DashboardCalendarFeed.SetupError, limit.Token);
            StringAssert.Contains(await RenderAgenda(feed), DashboardCalendarFeed.SetupError);
            Assert.AreEqual(0, handler.Requests);
        }
        finally { await feed.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task FirstSaveEnablesCalendarUnlessSwitchedOffAndLaterSavesRespectTheSwitch(bool useDefault)
    {
        var store = Open();
        await using var services = new ServiceCollection().AddLogging().AddSingleton(store).BuildServiceProvider();
        await using var renderer = new DashboardWeatherTests.InteractiveRenderer(services);
        var page = await renderer.StartAsync<DashboardCalendarPreferences>();
        await renderer.InputAsync(page, "oninput", "type", "password", Address);
        if (!useDefault) await renderer.InputAsync(page, "onchange", "role", "switch", false);
        await renderer.SubmitAsync(page);
        Assert.AreEqual((useDefault, true), store.GetDashboardCalendarPreferences());

        var reopened = await renderer.StartAsync<DashboardCalendarPreferences>();
        await renderer.InputAsync(reopened, "onchange", "role", "switch", false);
        await renderer.SubmitAsync(reopened);
        Assert.AreEqual((false, true), store.GetDashboardCalendarPreferences());
        var replacementPage = await renderer.StartAsync<DashboardCalendarPreferences>();
        await renderer.InputAsync(replacementPage, "oninput", "type", "password", Replacement);
        await renderer.SubmitAsync(replacementPage);
        Assert.AreEqual((false, true), store.GetDashboardCalendarPreferences());
    }

    [TestMethod]
    public async Task SavedAddressIsProtectedAndNeverRenderedOnTheCalendarPage()
    {
        var store = Open();
        store.SaveDashboardCalendarPreferences(false, Address);
        store.SaveDashboardCalendarPreferences(true);
        Assert.AreEqual(Address, Open().GetDashboardCalendarSource().Feed?.AbsoluteUri);
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.SaveDashboardCalendarPreferences(true, "https://example.test/invalid"));
        Assert.AreEqual(Address, store.GetDashboardCalendarSource().Feed?.AbsoluteUri);

        using var connection = new SqliteConnection($"Data Source={Path.Combine(root.FullName, "devices.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ProtectedFeed FROM DashboardCalendarPreferences";
        var saved = command.ExecuteScalar() as string;
        Assert.IsNotNull(saved);
        Assert.IsFalse(saved.Contains("fake-token", StringComparison.Ordinal));

        await using var services = new ServiceCollection().AddLogging().AddSingleton(store).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<DashboardCalendarPreferences>()).ToHtmlString());
        StringAssert.Contains(html, "type=\"password\"");
        StringAssert.Contains(html, "An address is saved.");
        Assert.IsFalse(html.Contains("fake-token", StringComparison.Ordinal));
    }

    private DeviceStore Open()
    {
        var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"),
            DataProtectionProvider.Create(root).CreateProtector("CalendarTests"));
        store.Initialize();
        return store;
    }

    private static ChannelReader<CalendarStatus> Observe(DashboardCalendarFeed feed)
    {
        var channel = Channel.CreateUnbounded<CalendarStatus>();
        feed.Changed += () => channel.Writer.TryWrite(feed.Status);
        return channel.Reader;
    }

    private static async Task<CalendarStatus> WaitFor(ChannelReader<CalendarStatus> updates,
        Func<CalendarStatus, bool> predicate, CancellationToken token)
    {
        while (true)
        {
            var status = await updates.ReadAsync(token);
            if (predicate(status)) return status;
        }
    }

    private static async Task<string> RenderAgenda(DashboardCalendarFeed feed)
    {
        await using var services = new ServiceCollection().AddLogging().AddSingleton(feed).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<DashboardCalendar>()).ToHtmlString());
    }

    private static string Ical(string events) => $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//HomeApp Tests//EN\r\n" +
        $"{events.ReplaceLineEndings("\r\n")}\r\nEND:VCALENDAR\r\n";

    private sealed class FeedHandler(string? malformedEvents = null) : HttpMessageHandler
    {
        internal int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.AreEqual(Requests < 2 ? Address : Replacement, request.RequestUri?.AbsoluteUri);
            if (++Requests == 2 && malformedEvents is not null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Ical(malformedEvents))
                });
            if (Requests > 1) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Ical("""
                    BEGIN:VEVENT
                    UID:finished
                    DTSTART:20261221T210000Z
                    DTEND:20261221T220000Z
                    SUMMARY:Finished
                    END:VEVENT
                    BEGIN:VEVENT
                    UID:ongoing
                    DTSTART:20261221T230000Z
                    DTEND:20261222T010000Z
                    SUMMARY:Ongoing
                    END:VEVENT
                    BEGIN:VEVENT
                    UID:next
                    DTSTART:20261222T020000Z
                    SUMMARY:Next event
                    END:VEVENT
                    BEGIN:VEVENT
                    UID:holiday
                    DTSTART;VALUE=DATE:20261222
                    SUMMARY:Holiday
                    END:VEVENT
                    BEGIN:VEVENT
                    UID:new-day-seven
                    DTSTART;VALUE=DATE:20261229
                    SUMMARY:New day seven
                    END:VEVENT
                    """))
            });
        }
    }

    private sealed class ScheduledClock(DateTimeOffset start) : TimeProvider
    {
        private readonly Channel<ScheduledTimer> timers = Channel.CreateUnbounded<ScheduledTimer>();
        private long elapsed;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => start.AddTicks(Interlocked.Read(ref elapsed));

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.AreEqual(Timeout.InfiniteTimeSpan, period);
            var timer = new ScheduledTimer(callback, state, dueTime);
            timers.Writer.TryWrite(timer);
            return timer;
        }

        internal async Task Tick(TimeSpan expected, CancellationToken token)
        {
            var timer = await timers.Reader.ReadAsync(token);
            Assert.AreEqual(expected, timer.Delay);
            Interlocked.Add(ref elapsed, expected.Ticks);
            timer.Fire();
        }

        private sealed class ScheduledTimer(TimerCallback callback, object? state, TimeSpan delay) : ITimer
        {
            internal TimeSpan Delay => delay;
            internal void Fire() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
