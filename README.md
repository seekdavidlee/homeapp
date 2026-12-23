---
title: HomeApp
description: Monitor ONVIF and RTSP cameras on a local dashboard and configure ONVIF event recordings and browser alerts.
---

HomeApp shows live video from saved ONVIF and RTSP cameras on your local
network. Open a camera's details to save snapshots. For ONVIF cameras, you
can also assign events to record video to Azure Blob Storage or play a
sound in your browser.

## Run locally with .NET

Install the .NET 10 SDK and run this command from the project root:

```shell
dotnet run --project src/HomeApp.csproj
```

Open <http://localhost:5180> on the same computer. No `.env` file or camera
is required to start. Open **Device integrations** to [save your first camera](#manage-device-integrations).
Live video requires an H.264 RTSP stream reachable from the HomeApp host.

To listen on a different port, pass `--port` after the `dotnet run` separator
or set `PORT`:

```shell
dotnet run --project src/HomeApp.csproj -- --port 8080
PORT=8080 dotnet run --project src/HomeApp.csproj
```

Open <http://localhost:8080> for either example. `--port` takes precedence
over `PORT`, and the default is `5180`.

The camera wall keeps the main camera visible and cycles through the other
cameras by display name in a second tile. Choose **Set as main camera** on
a saved camera's **Devices** page. Until you choose one, or if the chosen
camera is deleted, the first camera by display name is used. With only one
camera, the second tile is hidden. With two cameras, both stay visible.
When the second tile rotates, its header shows which camera is next and a
progress ring fills until the switch. Both the countdown and rotation pause
while focus is inside the rotating tile and resume when focus leaves.
The next feed starts connecting five seconds before the switch. The current
feed stays visible until the next feed has video; if it is still not ready
five seconds after the countdown ends, rotation skips it. If focus enters
the tile after the countdown ends, the cutoff still applies, but the
dashboard waits for focus to leave before switching or skipping.
In **Settings**, set the rotation interval to **10–60 seconds** (default **30**).
Both settings are shared across dashboard sessions. Narrow screens stack the tiles.

For a full-width, read-only view without buttons, the sidebar, or the heading, open
<http://localhost:5180/dashboard>, or select **Camera wall** in the home sidebar.
Tab to the rotating camera tile to pause it, and move focus away to resume.
Open a camera's details from **Device integrations** for camera controls.

The build automatically disables SourceLink in SHA-256 Git checkouts because
the SDK's GitHub SourceLink provider rejects 64-character commit IDs.

## Start the optional HomeApp Vision service on Ubuntu

This Python service checks that the vision libraries load. It doesn't analyze
streams or raise events yet. HomeApp runs independently.

Use a local Docker Engine with Docker Compose v2.20 or newer, permission to
run Docker, and a free port 8000. From the repository root, run:

```bash
bash vision/setup.sh
curl -fsS http://127.0.0.1:8000/health
```

The script builds the image, starts the service and waits for a healthy
response. Check the library versions and ONNX Runtime providers in the JSON.
Only the host loopback interface publishes port 8000.

To connect a running HomeApp container on the same Docker host, use its name
from `docker ps` in place of `homeapp`:

```bash
bash vision/setup.sh homeapp
docker run --rm --network homeapp-network curlimages/curl -fsS http://homeapp-vision:8000/health
```

You can rerun setup after updates. It reuses `homeapp-network` and doesn't
change HomeApp's published ports. If you recreate HomeApp, pass
`--network homeapp-network` to `docker run` or rerun setup with its name.
Use `docker logs homeapp-vision` to troubleshoot startup. To remove the
Compose-managed container without removing the shared network, run
`docker compose -f vision/compose.yaml down`.

### Run Vision without Docker Compose

If you already have a Docker network, pass its name to run Vision by itself.
From the repository root:

```bash
bash vision/setup.sh --network homeapp-network
curl -fsS --retry 12 --retry-connrefused http://127.0.0.1:8000/health
```

This mode uses plain Docker and does not create the network, start HomeApp,
or wait for Vision to become healthy. Other containers on the same
user-defined network can use `http://homeapp-vision:8000/health`.
To remove or rebuild the standalone container, first run
`docker stop homeapp-vision && docker rm homeapp-vision`.

For development from another machine or VM, recreate the standalone container
with `--bind` set to the Docker host's LAN IPv4 address (replace `192.168.1.50`):

```bash
bash vision/setup.sh --network homeapp-network --bind 192.168.1.50
```

From the other machine, check `http://192.168.1.50:8000/health`. If needed,
allow inbound TCP port 8000 from that machine in the Docker host's firewall.
Vision does not authenticate requests; use a trusted network and do not forward
the port to the internet.

### Test object detection on a saved snapshot

With `homeapp-vision` running on an AMD64 Docker host, run from the repository
root as a user with Docker access:

```bash
bash vision/test-snapshot.sh "$HOME/camera-test.jpg"
```

If Docker requires sudo, run `sudo bash vision/test-snapshot.sh "$HOME/camera-test.jpg"`
so the shell expands your home directory before switching users.
The input defaults to `~/camera-test.jpg` on the Docker host. The first run
uses a temporary Ultralytics CPU container to export pretrained YOLO11n
(AGPL-3.0) to ONNX. This needs internet access and several GB of free disk.
The model stays in the Vision container until it is recreated. Only Vision
receives the snapshot; the exporter never sees it. No rebuild or restart is needed.

The script prints CPU inference time, labels and confidence scores, and replaces
`camera-detected.jpg` beside the input with the annotated JPEG. Zero detections
means no boxes met the 25% threshold. When using SSH, retrieve the result
from a local terminal with `scp user@host:camera-detected.jpg .`.

## Schedule dashboard reminders

Select **Reminders** in the main sidebar to add, edit, or remove a reminder. Choose a
weekly weekday (such as every Monday) or a monthly weekday occurrence (such as
the first Saturday). A fifth-weekday reminder skips months without that
occurrence.

The reminders tile appears only on `/dashboard`, in the fourth column on wide
screens and below the other tiles on narrower screens. It shows reminders due
today or tomorrow using the HomeApp server's local date. If none are due, it
shows upcoming reminders instead. It shows at most three at a time, earliest first.

## Set up dashboard weather

In the sidebar, go to **Settings → Weather** and enter a five-digit US ZIP code,
select **Look up ZIP code**, then confirm the city and state. Choose units and
a forecast range (24 hours, 48 hours, or 7 days), turn on **Show weather on the
dashboard**, and save. The full-width dashboard at `/dashboard` loads current
conditions and the saved forecast range when opened, even if no cameras are
configured. Dashboards on the same server share an in-memory forecast when the
location, time zone, and units match. Open dashboards refresh when that forecast
expires (30 minutes after it was requested by default). Set
`HOMEAPP_WEATHER_CACHE_MINUTES` to change the cache duration. When enabled,
the city and current conditions appear beside the cameras on wide screens and below them
on narrower screens when both camera tiles are present. The **Now** card
highlights the current temperature. The **Next hour** card below it shows a
smaller temperature, a forecast conditions icon, and an umbrella next to the
precipitation percentage in every forecast range.
The chart at the bottom of the dashboard shows temperature and precipitation
chance for the whole range at once: hourly for 24 hours, every two hours for
48 hours, or daily highs, lows, and precipitation chance for 7 days. Choose the
range in **Settings → Weather**.

HomeApp saves these preferences in local SQLite storage. It sends the entered
ZIP and US country filter to [Open-Meteo](https://open-meteo.com/) for lookup,
and uses the confirmed ZIP location's representative coordinates and time zone
for forecasts. Advanced coordinate overrides are not sent to Open-Meteo and
are reserved for official NWS alerts, which are not displayed yet.

## Review HVAC runtime history

The home page (`/`) charts heating and cooling runtime instead of showing live
cameras. After you [save a Honeywell TCC account](#set-up-dashboard-thermostats),
HomeApp saves thermostat readings in SQLite every five minutes even when no
browser is open, using the same poll as the wall display. It records indoor
temperature and units, available humidity, system mode and equipment activity.
If dashboard weather is enabled, it also records available outdoor temperature
from the shared forecast. History survives restarts and changing or removing the
account does not erase it.

Choose **Daily**, **Weekly** (starting Monday), or **Monthly**. The history date
starts at today and selects the day, week, or month containing that date.
Intervals use the HomeApp server's time zone. Select thermostats
to compare their heating and cooling runtime on the same scale, and see outdoor
temperature for the same intervals when available. Totals cover only intervals
bounded by consecutive valid activity readings. No interval is inferred after
the last reading or across a missed poll, an offline reading, or a restart.
Hatching indicates missing or partial runtime coverage, not zero usage.

Runtime estimates are based on thermostat readings. Five-minute sampling can
miss short cycles.

## Set up the dashboard calendar

The read-only calendar is off by default. In Google Calendar on a computer,
open **Settings → Settings for my calendars → [your calendar] → Integrate calendar**.
Copy the **Secret address in iCal format** (not the public address), and leave
the calendar private. Some Google Workspace administrators disable this option.

Open **Calendar** in the main sidebar (outside Settings). Paste the secret
address into the password field and select **Save calendar**. Entering the first
address turns on **Show calendar on the dashboard** by default. Switch it off
before saving to keep the address without showing the tile. Use localhost or a trusted HTTPS connection to
enter the address. Treat it like a password: never commit or share it. If it is
exposed, reset it in Google Calendar and replace the saved address in HomeApp.

The address is protected in the database and is never displayed after saving.
Leave the input blank to keep it, enter a new address to replace it, or select
**Remove saved address** and save. Changes apply immediately without restarting.
HomeApp fetches the feed server-side on enable or replacement, and then every
15 minutes while enabled. If a refresh fails, the dashboard warns that the
agenda may be out of date. Events are held in memory only, and changing or
removing the address discards the previous agenda.

When visitors are over, use **Calendar privacy timer** on the Calendar page.
Enter how many minutes to hide the dashboard calendar and choose **Hide now**,
or pick a one-time start date and time in the displayed server time zone and
choose **Schedule hide**. The timer survives a HomeApp restart. The calendar
returns automatically if it is enabled in settings. Choose **Cancel schedule**
before the start or **Show calendar now** to end a hide early. The timer does
not change the saved calendar address or stop server-side feed updates.

On `/dashboard`, **Today** includes ongoing and all-day events, with the time
on the left and the title on the right. **Upcoming** shows events over the next
seven days in the server's local time, one per row with the weekday, start time
(or **All day**), and title. Long titles end in
an ellipsis when space is tight; hover over a title to read it in full. Anyone
who can access the dashboard can read event titles without signing into Google.
On wide screens the forecast chart spans the left half of the bottom row and the
calendar takes the rightmost quarter. On narrower screens they stack.

## Set up dashboard thermostats

Open **Device integrations → Add device**, choose **Honeywell TCC (US)**,
and save your TCC username and password. One account discovers all its
thermostats. Enter credentials on the HomeApp host using localhost
(for example, `http://localhost:5180`). HomeApp does not support HTTPS browser
origins. HomeApp protects both fields in its device database and never
displays the saved values. It does not read TCC credentials from environment
variables.

To replace or remove the account, select **Honeywell TCC** in the saved device
list. Changes apply immediately without restarting HomeApp. Replacing or
removing credentials discards the previous account's cached readings.

On `/dashboard`, **Thermostats** appears between the weather forecast and
Google Calendar. HomeApp polls the US TCC portal every five minutes and shares
the results across all dashboard sessions. It shows each thermostat's measured
indoor temperature in the unit reported by TCC, a droplet with the indoor
humidity percentage, a square icon for the selected mode, and a round icon
for whether the equipment was heating, cooling, or neither when polled.
A dash for humidity or a question mark for mode or activity indicates an
unavailable value. For temporary failures, HomeApp retries within the poll
up to three times, waiting 1, 2, and 4 seconds between attempts. A thermostat
read that returns HTTP 429 waits 10 seconds before retrying; HomeApp still
checks the other thermostats before that wait.
If a refresh still fails, the last reading is marked
**Stale**, or **Unavailable** is shown if HomeApp has not received a reading.
The cache is in memory only. If no account is saved, the dashboard is
unchanged. HomeApp never sends thermostat control commands.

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

For direct LAN access with .NET, set both network options and use the
configured hostname or IP address in your browser. Allow access only from
trusted clients.

## Require a PIN on the trusted LAN

Set these in `.env`, or pass that file to Docker using `--env-file .env`
as shown below:

```dotenv
HOMEAPP_AUTH_PIN=
HOMEAPP_AUTH_SESSION_HOURS=24
```

Replace the empty PIN with 4–6 digits. Leading zeros count. An empty or
omitted PIN leaves authentication disabled; the optional session lifetime is
in whole positive hours and defaults to 24 when omitted. Sign in again after
the session expires, after signing out, or after restarting HomeApp. The
session does not extend with activity. To end it early, open **Settings** and
select **Sign out** at the top.

`/dashboard` remains public, including its live camera feeds, sound, and
calendar. A live wall display keeps running when a PIN session expires or
signs out in another tab. Anyone who can reach it can see its contents. All
other HomeApp pages (including `/`), settings, and recording media require
sign-in when a PIN is configured. The sign-in flow and resources needed for
the wall display remain accessible.

HTTP exposes both the PIN and session cookie to interception. Publish
HomeApp only on a trusted LAN; do not forward its port or expose it to the
internet. Keep the PIN and `.env` out of version control.

## Load settings from Azure Blob Storage

Instead of listing application settings in `.env`, you can put them in a
private Azure blob as a `.env` file. Use the same `KEY=value` syntax:

```dotenv
HOMEAPP_DASHBOARD_HOST=homeapp.test
```

Generate a read-only SAS URL for that blob and set `CONFIG_FILE` in `.env`
to the full HTTPS URL, including its query string. Run HomeApp locally with
`dotnet run` as usual, or pass `--env-file .env` to Docker. Do not commit the
URL or the configuration file.

For each setting, the process environment takes precedence over `.env`, and
`.env` takes precedence over the blob. Docker image defaults, including the
dashboard bind setting and data path, are process environment values.
HomeApp fetches the file once at startup and stops if the download or `.env`
validation fails. The file can be up to 64 KiB.

## Manage device integrations

Choose **Device integrations** on the dashboard or open
<http://localhost:5180/integrations>.

1. Choose ONVIF or RTSP and enter a display name.
2. For ONVIF, enter a private LAN IP address or a full HTTP or HTTPS device
   service URL. The default path is `/onvif/device_service`. For RTSP, enter
   the full stream URL, such as `rtsp://192.168.1.20:554/live`.
3. ONVIF requires a username and password or verification code. For RTSP,
   enter credentials only if the stream requires them. To remove saved RTSP
   credentials, edit the device and clear both fields.
4. Select **Save device**. Use the left navigation to reopen a device for
   H.264 live video, snapshots, logs or **Edit device**.
5. On a saved ONVIF device, choose **Default stream** below the live video.
   The choice saves immediately and applies to live video in both dashboard
   views and device details. **Automatic**
   prefers `subStream` when available, then the first H.264 stream. The tile also
   uses automatic selection if the saved stream is no longer available.
6. To remove an integration, open the saved device and choose **Delete device**,
   then **Confirm delete**. HomeApp removes its credentials, logs, observed
   event topics, and action assignments from the live database. Shared actions,
   saved recordings, and existing backups are kept. If the device or its default
   stream changed in another session, reload the page before confirming again.

HomeApp monitors saved ONVIF cameras even when no browser is open. Direct RTSP
connections run only while viewing video. Recent logs survive restarts.
Clearing a log removes that category for the selected device for all viewers.
If SQLite is temporarily locked, existing monitors keep running and HomeApp
retries the configuration refresh automatically.

The default Windows location is `%LOCALAPPDATA%\HomeApp`. Docker stores the
database and keys under `/data/integrations` in the mounted volume. Restrict
access to both and back them up together. Anyone with dashboard access can
change devices. HTTP does not protect passwords in transit. Keep the dashboard
on localhost or a trusted network. See the [SQLite migration design](docs/database-migrations.md).

## Play a sound and record the same ONVIF event

1. Open [Actions](http://localhost:5180/actions), select **Add Play Sound action**,
   name it, choose a chime and volume, then **Test sound** and **Save action**.
2. In **Device integrations**, open the saved ONVIF device. Under **Event actions**,
   select its motion topic and the sound action. Set **Playback duration (seconds)**
   from 1 to 300 (default 2) and select **Save event action**. Repeat with the
   same topic and a **Save to Blob** action to record video too. Recording
   quiet time is independent of sound duration.
3. Keep HomeApp open and connected on your laptop. Sound is on by default.
   If the browser blocks autoplay, click anywhere or press a key in HomeApp
   to allow future alerts. [Settings](http://localhost:5180/settings) remembers
   your choice across tabs and browser restarts for this site. Each open tab
   can play alerts, so keep one open to avoid duplicates. Recording continues
   without a browser.

The browser loops or cuts the sound to the selected duration. Motion updates
don't extend it. A motion-end notification rearms the next alert without
stopping playback. A new motion event restarts that sound rather than
overlapping it. Until the camera reports its first motion end, a 30-second
gap between motion notifications also rearms the alert. If the camera reports
that motion is idle on reconnect, the next motion can play an alert again.
Initialization and deletion notifications don't play a sound. Linux Docker
needs no audio device. The classic chime uses HomeApp's generated WAV. The bundled
[Doorbell by frosty ham](https://opengameart.org/content/doorbell) is
[CC0](https://creativecommons.org/publicdomain/zero/1.0/). Both work offline.

## Show a camera on the dashboard when an ONVIF event fires

1. Open [Actions](http://localhost:5180/actions), select **Add Show Camera on
   Dashboard action**, and set a **Display duration** from 5 to 60 seconds.
2. In **Device integrations**, open a saved ONVIF device. Under **Event actions**,
   select one of its reported events and the saved action.
3. Keep the full-width [`/dashboard`](http://localhost:5180/dashboard) open.
   The event's live camera appears in a centered dialog over the dashboard.
   The countdown shows when camera rotation will resume. Press **Escape** to
   dismiss the dialog sooner. A newer matching event takes
   over and starts its own countdown. Repeated updates from the same motion
   event don't restart the countdown.
   If the camera already has a player on the dashboard, the dialog reuses it
   instead of opening a second connection.

## Save ONVIF event recordings to Azure Blob Storage

1. Open [Actions](http://localhost:5180/actions) and select **Add Save to Blob action**.
   Enter a name, a private Azure Blob container SAS URL with **Create** and
   **Write** permissions, and an optional folder prefix such as `cameras/front-door`.
2. Open the saved ONVIF device under **Device integrations**. Under **Event
   actions**, choose an **Event trigger**, then pick an existing **Action to run**
   and set **Quiet time (seconds)** before selecting **Save event action**.
   If no events are listed, make the device generate an event first.
   Each case-sensitive ONVIF topic is listed once.
   Initialization and deletion notifications don't trigger recordings.
3. Repeat to assign more actions, or select **Remove** next to a saved event
   action to unassign it. Saving an action for another event replaces its trigger
   on this device only. A device's selected actions share one H.264 recording
   stream. Recording prefers `mainStream`, then the first available H.264
   profile, regardless of the live **Default stream**. Clearing diagnostics
   doesn't remove known event types.

HomeApp records video-only MP4s. The quiet time defaults to 30 seconds and can
be set from 1 to 3,600 seconds per assignment. Each matching event resets the
countdown, so this is not a fixed clip length. To change it later, select the
same event and action again. The recorder starts a new MP4 at the first keyframe
at or after five minutes of continuous recording, or splits sooner if the recording buffer reaches its
size limit. This does not reset the quiet-time countdown.
Finalized clips are staged under `HOMEAPP_DATA_ROOT/action-recordings`
until Azure confirms the upload. Failed uploads are retried, even after restart
or after the action is unassigned. Watch disk space during outages. To rotate
a SAS, edit its action. Pending clips use the saved destination on retry.
SAS URLs are protected using the HomeApp keys. Use localhost or a secure
connection when entering them.

Open [Recordings](http://localhost:5180/recordings) to browse the newest six
triggered Save to Blob sessions at a time, or choose **View recordings** on an
action to see its own history. Select a tile to see the camera, event, time,
and all video parts in order. Recording times use the server's local time,
for example `2026-12-20 2:17 PM`. Repeated triggers within the quiet time extend
the same session. Use **Refresh** to check for new sessions or pending uploads.
History starts with new events after upgrading; existing blobs are not imported.
HomeApp stages recording metadata on disk and writes history in the background,
so SQLite locks don't block capture. Queued media keeps its metadata until
upload and a successful history update, allowing retries to rebuild missing
history after a database restore.

When an event starts a recording, HomeApp stages its first decodable frame
(which can come from the buffered video just before the event) and uploads one
JPEG per session without waiting for the video to finish. The JPEG uses the
same Azure Blob container and folder prefix as the clips, and SQLite keeps
only its location.
The Linux Docker image includes FFmpeg; for a direct installation, install
`ffmpeg` on the application's `PATH` to generate stills. Without it, video
uploads and playback still work. HomeApp keeps staged frames and retries
thumbnail generation and upload; watch disk space if failures persist.
To view uploaded stills or play video, add **Read**
to the action's container SAS while keeping **Create** and **Write**. Existing
upload-only SAS URLs can still upload. HomeApp serves both without exposing
the private SAS to the browser. If the blob is deleted in Azure, or the action
or its original container is no longer available, that media cannot be viewed.

## Back up and restore the database

Open [Database](http://localhost:5180/database) on the trusted dashboard.
Anyone with dashboard access can change the backup destination or replace
the database. Use a secure connection or localhost when entering secrets.
Paste a separate HTTPS Azure Blob container SAS URL with read, write, list and
delete permissions. Use a private container dedicated to this HomeApp instance.
HomeApp protects the SAS under `HOMEAPP_DATA_ROOT`. Leave the
field blank to keep it when changing the schedule. Optionally enter a **Blob
prefix** such as `homeapp/backups`. Upload, restore listing, and retention use
that folder only. Leave it blank for the container root. Changing the prefix
doesn't move existing backups; switch back to the previous prefix to see them.

Choose hourly on the hour or daily at a server-local time. Check the displayed
zone, especially in Docker. The dashboard's .NET background service runs only
while the dashboard is running. Missed times aren't replayed. Use **Back up now**
to test the saved destination. Backups use `yyyy/MM/dd/devices-HHmmss-<id>.db.protected`
under the selected prefix and contain saved devices, stream preferences, logs,
event topics, actions and their assignments, and recording history with thumbnail
references. They don't include Azure media files, browser sound preferences,
backup settings or keys.
Protected snapshots are limited to 64 MiB. **Keep backups for (days)** defaults to
60 when blank and accepts 1–90 days. The background service checks hourly while
HomeApp is running and deletes matching backup blobs only when their Azure last
modified time is older than the retention window. Update existing SAS URLs to
include delete permission. This does not affect the live SQLite database.

Keep a separate secure copy of the full `keys` directory. Without those keys,
HomeApp can't decrypt backups. To recover on another installation, restore
the keys before startup and configure the same container and prefix. In **Restore**,
select the backup and confirm. HomeApp verifies it before replacing the live
database and refreshing monitors. Back up current data first to keep a way back.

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
Open `http://<docker-host-ip>:5180/` for the main app and sign in if you set a
PIN. Select a camera name to open its details and use **Save snapshot**.
For HTTP on the LAN, use a browser that supports H.264 playback through
Media Source Extensions. Playback may start a few seconds behind live
while the browser buffers video. Snapshots download as JPEGs to the viewing
device. `/dashboard` has no login and HTTP is unencrypted. Only expose
the port to trusted clients, and do not forward it from the internet.

## Run automated tests

Put new external services behind interfaces and inject them into the
code that owns the business rules. Test those rules with fake
implementations. The recording upload tests do not need Azure credentials
or a network connection.

```shell
dotnet test tests/HomeApp.Tests.csproj
```

With Node.js, run the JavaScript camera rotation tests:

```shell
node --test tests/CameraRotation.test.cjs
```

GitHub Actions runs the unit tests on every branch push. Release Promotion
runs the same tests against the merged commit and requires them to pass
before tagging the release or building its container image.

## Create an issue branch, commit changes, and open a pull request

These skills run PowerShell 7.4+ scripts. Issue branches and pull requests
also require authenticated GitHub CLI (`gh`).

Run `/create-issue-branch 17 feature dashboard-camera-rotation` to create a
local branch from the selected release tip. Issue branches use
`<type>/<issue-number>-<slug>` with a lowercase hyphenated slug and a
49-character limit for the full name. The allowed types are `feature`, `fix`,
`doc`, and `refactor`. The skill asks you to choose a release base when there
isn't exactly one active release.

In Copilot, run `/commit-and-push` to review selected task files, preview the
commit and destination, and commit and push after approval. Unrelated changes
stay local.

Run `/create-pull-request` to preview and open a PR from the published branch,
or reuse its existing PR. Feature work targets the active release branch;
if the base is ambiguous, the skill asks you to choose. Release branches
target `main`. PR creation requires separate approval and does not merge.

## Publish a release

In Copilot, run `/create-release 1.2.3` to preview and prepare a release
branch, or `/create-release patch` to bump the latest stable tag. After
confirmation, the skill commits the version to `VERSION.txt` and pushes the
branch without opening a pull request.

Run `/create-pull-request` to open a pull request from a branch in this
repository named `release/MAJOR.MINOR.PATCH`, such as `release/1.2.3`, into `main`. Merging
it runs Release Promotion. The workflow builds the Docker image from the merged
commit and smoke-tests its `/dashboard` page before publishing the image to
GitHub Container Registry as `ghcr.io/<owner>/<repository>:1.2.3` and creating the
GitHub Release `1.2.3`.
The release includes a `deployment-manifest.json` with the exact image digest.

The workflow uses the built-in `GITHUB_TOKEN` to publish the release and
container package. No camera credentials are needed in GitHub Actions.
When running a published image, pass the same runtime variables as for a
local image.
