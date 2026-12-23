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
is required to start. Choose **Add a device** to [save your first camera](#manage-device-integrations).
Live video requires an H.264 RTSP stream reachable from the HomeApp host.

The dashboard shows cameras by display name. On desktop, the first four
streams fit in two rows without cropping the video. Scroll to see additional
cameras. Narrow screens show one camera per row.
If a connection fails, select **Reconnect** on that tile.
Select a camera name to open its details.

For a full-width view without the sidebar or heading, open
<http://localhost:5180/dashboard>. Both views use the same saved cameras
and stream preferences. The full-width view is empty until you add a camera.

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

## Configure dashboard storage and network access

For `dotnet run`, put optional settings in `.env` in the project root.
With Docker, pass the file using `--env-file .env`. Keep it out of version control.

* `HOMEAPP_DATA_ROOT` sets the absolute directory for the database, protection
  keys, backup settings and staged recordings.
* `HOMEAPP_DASHBOARD_BIND_ALL=true` listens beyond localhost. Leave it unset
  for same-PC use with .NET. The Docker image sets it to `true` internally.
* `HOMEAPP_DASHBOARD_HOST` allows one additional hostname or IPv4 address
  in dashboard requests. Omit the scheme, port and path.

For direct LAN access with .NET, set both network options and use the
configured hostname or IP address in your browser. The dashboard has no
login and uses unencrypted HTTP. Allow access only from trusted clients.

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
event topics, actions and their assignments. They don't include MP4 recordings,
browser sound preferences, backup settings or keys.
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

For LAN access, publish the port on the Docker host's LAN IP and set
`HOMEAPP_DASHBOARD_HOST` to the hostname or IPv4 address you will use in
your browser, without a scheme or port. Replace `192.0.2.10` with the Docker
host's LAN IP, not the camera's IP:

```bash
docker run --rm --env HOMEAPP_DASHBOARD_HOST=192.0.2.10 \
  -p 192.0.2.10:5180:5180 -v homeapp-data:/data homeapp
```

Open `http://<docker-host-ip>:5180/` for live video. Select a camera name to open
its details and use **Save snapshot**.
For HTTP on the LAN, use a browser that supports H.264 playback through
Media Source Extensions. Playback may start a few seconds behind live
while the browser buffers video. Snapshots download as JPEGs to the viewing
device. The dashboard has no login and HTTP is unencrypted. Only expose
the port to trusted clients, and do not forward it from the internet.

## Run automated tests

Put new external services behind interfaces and inject them into the
code that owns the business rules. Test those rules with fake
implementations. The recording upload tests do not need Azure credentials
or a network connection.

```shell
dotnet test tests/HomeApp.Tests.csproj
```

GitHub Actions runs the unit tests on every branch push. Release Promotion
runs the same tests against the merged commit and requires them to pass
before tagging the release or building its container image.

## Commit changes and open a pull request

These skills run PowerShell 7.4+ scripts. Pull requests also require
authenticated GitHub CLI (`gh`).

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
it runs Release Promotion. The workflow builds and smoke-tests the Docker
image from the merged commit, publishes it to GitHub Container Registry as
`ghcr.io/<owner>/<repository>:1.2.3`, and creates the GitHub Release `1.2.3`.
The release includes a `deployment-manifest.json` with the exact image digest.

The workflow uses the built-in `GITHUB_TOKEN` to publish the release and
container package. No camera credentials are needed in GitHub Actions.
When running a published image, pass the same runtime variables as for a
local image.
