using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class HvacArchiveTests
{
    [TestMethod]
    public async Task HistoryButtonsGroupTheSelectedDateAndDefaultToToday()
    {
        var root = Directory.CreateTempSubdirectory("HomeAppHvacArchiveTests-");
        try
        {
            var today = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
            var clock = new ScheduledClock(today);
            var file = Path.Combine(root.FullName, "devices.db");
            var store = new DeviceStore(file, DataProtectionProvider.Create(root).CreateProtector("test-archive"));
            store.Initialize();
            HvacEnergyTests.SeedArchive(file, today.AddDays(-1));
            await using var services = new ServiceCollection().AddLogging().AddSingleton(store)
                .AddSingleton<TimeProvider>(clock).BuildServiceProvider();
            await using var renderer = new DashboardWeatherTests.InteractiveRenderer(services);
            var dashboard = await renderer.StartAsync<HvacEnergyDashboard>();

            Assert.IsTrue(await renderer.HasAttributeAsync(dashboard, "value", "2026-12-23"));
            Assert.IsFalse(await renderer.HasAttributeAsync(dashboard, "name", "Yearly"));
            Assert.IsTrue(await renderer.HasTextAsync(dashboard, "No thermostat history for this period."));

            await renderer.ClickAsync(dashboard, "Weekly");
            Assert.IsFalse(await renderer.HasTextAsync(dashboard, "No thermostat history for this period."));

            await renderer.ChangeAsync(dashboard, "input", "2026-12-23", "2026-12-01");
            Assert.IsTrue(await renderer.HasTextAsync(dashboard, "No thermostat history for this period."));

            await renderer.ClickAsync(dashboard, "Monthly");
            Assert.IsFalse(await renderer.HasTextAsync(dashboard, "No thermostat history for this period."));
        }
        finally { root.Delete(recursive: true); }
    }
}
