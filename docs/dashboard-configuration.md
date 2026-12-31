---
title: Dashboard storage and network access
description: Configure the local data directory, dashboard address and port, and weather cache.
---

## Configure dashboard storage and network access

For `dotnet run`, put optional settings in `.env` in the project root.
With Docker, pass the file using `--env-file .env`. Keep it out of version control.

* `HOMEAPP_DATA_ROOT` sets the absolute directory for the database, protection
  keys, backup settings and staged recordings.
* `HOMEAPP_DASHBOARD_BIND_ALL=true` listens beyond localhost. Leave it unset
  for same-PC use with .NET. The Docker image sets it to `true` internally.
* `HOMEAPP_DASHBOARD_HOST` allows one additional hostname or IPv4 address
  in dashboard requests. Omit the scheme, port and path.
* `PORT` sets the dashboard listen port (`1`–`65535`). Some hosting platforms
  already set `PORT`, so check its value if HomeApp listens on an unexpected port.
* `HOMEAPP_WEATHER_CACHE_MINUTES` sets the weather cache and dashboard refresh
  interval in whole minutes (`1`–`71582`, default `30`).
* See [Home Maintenance events](dashboard-reminders.md#home-maintenance-events)
  for the optional Reminders integration settings.

For direct LAN access with .NET, set both network options and use the
configured hostname or IP address in your browser. Allow access only from
trusted clients. For containers, see [Run with Docker](../README.md#run-with-docker).
