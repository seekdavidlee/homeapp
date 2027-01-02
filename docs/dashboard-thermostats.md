---
title: Dashboard thermostats
description: Connect Home Energy to show read-only thermostat readings on the camera wall.
---

## Set up dashboard thermostats

1. Set up thermostat collection in Home Energy. In Home Energy, open
   **Settings > Integrations** and create a named integration key for HomeApp.
2. On the HomeApp host (for example, `http://localhost:5180`), open
   **Integrations > Home Energy**. Enter the Home Energy **HTTPS base URL** and
   paste the integration key.
3. Choose an interval from 1 to 120 minutes (default: 1), then select
   **Test Connection**. If it succeeds, HomeApp saves the settings and starts
   polling immediately. A failed test leaves saved settings unchanged.
   If another session changes settings during the test, reload them and retest.
   The HomeApp server polls `GET /api/dashboard` using
   `Authorization: IntegrationKey` and must trust the Home Energy certificate.

The saved key is protected in the device database and never displayed. Leave
the field blank to reuse the saved key at the same URL. Changing the URL
requires a new key or explicit removal of the old one. Turn polling off and
select **Save settings** to pause it without deleting the key, or select
**Remove saved key and disable polling** and save. Changes apply without a
restart. Changing the URL or key, or
disabling polling, clears the cached dashboard response. **Open Home Energy**
links to the configured service.

## Read the thermostat tile

On `/dashboard`, **Thermostats** appears between the weather forecast and
Google Calendar when Home Energy polling is enabled. It shows measured
indoor temperature in the reported unit, humidity, mode, and whether equipment
was heating, cooling, or neither. A dash or question mark indicates a missing
optional value. A reading is **Stale** if Home Energy marks it stale, if the
observation is over five minutes and 30 seconds old, or if a later refresh fails.
Missing readings and disabled collection are shown separately. A failed refresh
shows a warning and retains the last successful response in memory until the next
success; if none was received there is nothing to display. Other dashboard
tiles do not depend on this feed.

HomeApp no longer connects to Honeywell TCC, stores TCC credentials, or
collects new samples. Home Energy owns provider credentials and collection.
View HVAC runtime and historical charts in Home Energy. HomeApp no longer
shows them, but [preserves previously stored HVAC readings](./database-migrations.md).
