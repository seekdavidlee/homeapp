using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class DashboardReminderTests
{
    [TestMethod]
    [DataRow(2026, 12, 21, DayOfWeek.Monday, null, 2026, 12, 21)]
    [DataRow(2026, 12, 22, DayOfWeek.Monday, null, 2026, 12, 28)]
    [DataRow(2026, 12, 31, DayOfWeek.Saturday, 1, 2027, 1, 2)]
    [DataRow(2027, 1, 2, DayOfWeek.Saturday, 1, 2027, 1, 2)]
    [DataRow(2027, 1, 3, DayOfWeek.Saturday, 1, 2027, 2, 6)]
    [DataRow(2027, 2, 1, DayOfWeek.Monday, 5, 2027, 3, 29)]
    public void NextOccurrenceIncludesTodayAndSkipsMissingMonthlyWeekdays(int year, int month, int day,
        DayOfWeek weekday, int? ordinal, int expectedYear, int expectedMonth, int expectedDay)
    {
        var reminder = new DashboardReminder(Guid.NewGuid(), "Trash day", weekday, ordinal);

        Assert.AreEqual(new DateOnly(expectedYear, expectedMonth, expectedDay),
            reminder.NextOnOrAfter(new DateOnly(year, month, day)));
    }

    [TestMethod]
    public void TilePrefersTodayAndTomorrowAndLimitsBothViewsToThree()
    {
        var monday = new DateOnly(2026, 12, 21);
        DashboardReminder[] reminders =
        [
            new(Guid.NewGuid(), "Yard waste", DayOfWeek.Saturday, null),
            new(Guid.NewGuid(), "Bins", DayOfWeek.Tuesday, null),
            new(Guid.NewGuid(), "Recycling", DayOfWeek.Monday, null),
            new(Guid.NewGuid(), "Trash", DayOfWeek.Monday, null),
            new(Guid.NewGuid(), "Pickup", DayOfWeek.Tuesday, null),
            new(Guid.NewGuid(), "First Saturday", DayOfWeek.Saturday, 1)
        ];

        CollectionAssert.AreEqual(new ReminderOccurrence[]
        {
            new("Recycling", monday), new("Trash", monday), new("Bins", monday.AddDays(1))
        }, ReminderOccurrence.ForTile(reminders, monday));
        CollectionAssert.AreEqual(new ReminderOccurrence[]
        {
            new("Bins", monday.AddDays(1)), new("Pickup", monday.AddDays(1))
        }, ReminderOccurrence.ForTile(reminders, monday.AddDays(1)));
        CollectionAssert.AreEqual(new ReminderOccurrence[]
        {
            new("Yard waste", monday.AddDays(5)), new("Recycling", monday.AddDays(7)), new("Trash", monday.AddDays(7))
        }, ReminderOccurrence.ForTile(reminders, monday.AddDays(2)));
        Assert.HasCount(0, ReminderOccurrence.ForTile([], monday));
    }
}
