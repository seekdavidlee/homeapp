---
title: Dashboard weather
description: Configure the weather tile, forecast range, and dashboard refresh interval.
---

## Set up dashboard weather

In the sidebar, go to **Settings → Weather** and enter a five-digit US ZIP code,
select **Look up ZIP code**, then confirm the city and state. Choose units and
a forecast range (24 hours, 48 hours, or 7 days), turn on **Show weather on the
dashboard**, and save. The full-width dashboard at `/dashboard` loads current
conditions and the saved forecast range when opened, even if no cameras are
configured. Dashboards on the same server share an in-memory forecast when the
location, time zone, and units match. Open dashboards refresh when that forecast
expires (30 minutes after it was requested by default). Set
[`HOMEAPP_WEATHER_CACHE_MINUTES`](./dashboard-configuration.md) to change the cache
duration. When enabled, the city and current conditions appear beside the cameras
on wide screens and below them on narrower screens when both camera tiles are
present. The **Now** card highlights the current temperature. The **Next hour**
card below it shows a smaller temperature, a forecast conditions icon, and an
umbrella next to the precipitation percentage in every forecast range.
The chart at the bottom of the dashboard shows temperature and precipitation
chance for the whole range at once: hourly for 24 hours, every two hours for
48 hours, or daily highs, lows, and precipitation chance for 7 days. Choose the
range in **Settings → Weather**.

HomeApp saves these preferences in local SQLite storage. It sends the entered
ZIP and US country filter to [Open-Meteo](https://open-meteo.com/) for lookup,
and uses the confirmed ZIP location's representative coordinates and time zone
for forecasts. Advanced coordinate overrides are not sent to Open-Meteo and
are reserved for official NWS alerts, which are not displayed yet.
