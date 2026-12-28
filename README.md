---
title: HomeApp
description: Run a local dashboard for ONVIF and RTSP cameras, household schedules, weather, and thermostat readings.
---

HomeApp is a local dashboard for live cameras and household information.

## Run locally with .NET

Install the .NET 10 SDK and run this command from the project root:

```shell
dotnet run --project src/HomeApp.csproj
```

Open <http://localhost:5180> on the same computer. No `.env` file or camera
is required to start. Open **Device integrations** to
[save your first camera](./docs/device-integrations.md). Live video requires
an H.264 RTSP stream reachable from the HomeApp host.

To listen on a different port, pass `--port` after the `dotnet run` separator
or set `PORT`:

```shell
dotnet run --project src/HomeApp.csproj -- --port 8080
PORT=8080 dotnet run --project src/HomeApp.csproj
```

Open <http://localhost:8080> for either example. `--port` takes precedence
over `PORT`, and the default is `5180`.

## Features

### Cameras and event actions

* [ONVIF and RTSP device integrations and snapshots](./docs/device-integrations.md)
* [Live camera wall and rotation](./docs/camera-wall.md)
* [HomeApp Vision person detection](./docs/vision.md)
* [Browser sound alerts](./docs/camera-sound-alerts.md)
* [Show a camera when an event fires](./docs/camera-event-display.md)
* [Event recordings, thumbnails, and playback](./docs/event-recordings.md)

### Household dashboard

* [Recurring reminders](./docs/dashboard-reminders.md)
* [Weather and forecasts](./docs/dashboard-weather.md)
* [Google Calendar and privacy timer](./docs/dashboard-calendar.md)
* [Honeywell TCC thermostat readings](./docs/dashboard-thermostats.md)
* [HVAC runtime history](./docs/hvac-runtime-history.md)

### Configuration and maintenance

* [Dashboard storage and network access](./docs/dashboard-configuration.md)
* [PIN sign-in](./docs/pin-sign-in.md)
* [Load settings from Azure Blob Storage](./docs/azure-blob-configuration.md)
* [Database backup and restore](./docs/database-backups.md)

## Run with Docker

Build the Linux container image from the project root using Docker in Linux
container mode:

```powershell
docker build -t homeapp .
```

For a fresh installation, use a new named volume or an empty folder.
Docker creates the `homeapp-data` volume if it doesn't exist.

```powershell
docker run --rm -p 127.0.0.1:5180:5180 -v homeapp-data:/data homeapp
```

To store data in a Windows folder instead of the named volume, use this
PowerShell command:

```powershell
docker run --rm -p 127.0.0.1:5180:5180 -v "C:\HomeApp\Data:/data" homeapp
```

To supply optional settings, add `--env-file .env` after `docker run`
and use unquoted `KEY=value` entries. The mount keeps the database, keys
and staged recordings under `/data/integrations` after the container exits.

The container starts the dashboard by default. Open <http://localhost:5180>
on the Docker host. Keep the port published to `127.0.0.1` unless you need
LAN access. The container needs network access to the cameras' ONVIF
and RTSP services.

To change only the host port, use `-p 127.0.0.1:8080:5180` without setting
`PORT`. Docker does not reserve `PORT`; if you pass `--env PORT=8080` or
append `--port 8080` to the image name, HomeApp listens on `8080` inside the
container, so the right-hand port in `-p` must also be `8080`.

For LAN access, publish the port on the Docker host's LAN IP and set
`HOMEAPP_DASHBOARD_HOST` to the hostname or IPv4 address you will use in
your browser, without a scheme or port. Replace `192.0.2.10` with the Docker
host's LAN IP, not the camera's IP:

```bash
docker run --rm --env-file .env --env HOMEAPP_DASHBOARD_HOST=192.0.2.10 \
  -p 192.0.2.10:5180:5180 -v homeapp-data:/data homeapp
```

Open `http://<docker-host-ip>:5180/dashboard` for the public wall display.
Open `http://<docker-host-ip>:5180/` for the main app and sign in if you
[set a PIN](./docs/pin-sign-in.md).
For HTTP on the LAN, use a browser that supports H.264 playback through
Media Source Extensions. Playback may start a few seconds behind live
while the browser buffers video. `/dashboard` has no login and HTTP is unencrypted. Only expose
the port to trusted clients, and do not forward it from the internet.

## Development and contributing

See the [development guide](./docs/development.md) for the source layout,
Blazor conventions, tests, and contributor and release workflows.
