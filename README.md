---
title: HomeApp
description: Connect to an ONVIF doorbell, inspect its device details, and monitor it from a local dashboard.
---

HomeApp is a .NET 10 app that connects to an ONVIF doorbell on your local
network. Use the command line to inspect the device or open the local
dashboard for live video, snapshots, motion-triggered recordings, and a
Windows PC chime.

## Set up the connection

Install the .NET 10 SDK and make sure your computer can reach the doorbell.
You only need a doorbell connection for the CLI report or the legacy Front door
view. To configure one, enable ONVIF on the device and set these values in a
`.env` file in the project root, replacing the examples with your own:

```dotenv
DEVICE_IP=192.0.2.10
VERIFICATION_CODE=replace-with-your-device-code
```

HomeApp uses the `admin` account and connects over HTTP at
`/onvif/device_service`. For `dotnet run`, HomeApp reads the settings below
from the root `.env` file. A process environment variable takes priority over
the `.env` entry for the same key; blank `DEVICE_IP` and `VERIFICATION_CODE`
environment variables fall back to `.env`. With Docker, pass the same file
using `--env-file .env`. Keep `.env` out of version control.

| Setting                      | Purpose                                                                        |
|------------------------------|--------------------------------------------------------------------------------|
| `DEVICE_IP`                  | Legacy doorbell IP address. Omit for a dashboard with saved devices only.     |
| `VERIFICATION_CODE`          | Doorbell verification code. Omit the entry to be prompted in a local terminal. |
| `HOMEAPP_DOORBELL_PASSWORD`  | Optional password override for `VERIFICATION_CODE`.                           |
| `HOMEAPP_BLOB_SAS_URL`        | Optional HTTPS container SAS URL for motion recordings.                       |
| `HOMEAPP_RECORDINGS_ROOT`    | Optional directory for the `HomeApp` recordings folder.                       |
| `HOMEAPP_DATA_ROOT`          | Absolute directory for the device database and password protection keys.       |
| `HOMEAPP_DASHBOARD_HOST`     | Optional hostname or IPv4 address to allow for dashboard requests.            |
| `HOMEAPP_DASHBOARD_BIND_ALL`  | Set to `true` to listen beyond localhost. Leave unset for same-PC direct use.  |

To enter the verification code at startup, leave both password settings unset
in the process environment and omit them from `.env`. Do not add a blank
`VERIFICATION_CODE=` entry to `.env`; HomeApp treats it as a configuration error.
HomeApp prompts only in an interactive terminal; if input is redirected,
provide a password before starting the app with a legacy doorbell.

For direct LAN access, set `HOMEAPP_DASHBOARD_BIND_ALL=true` and set
`HOMEAPP_DASHBOARD_HOST` to the hostname or IPv4 address you use in the browser.
Only enable LAN access for trusted clients.

## Run locally with .NET

From the project root, run:

```shell
dotnet run --project src/HomeApp.csproj
```

Open <http://localhost:5180> on the same computer. No `.env` file or doorbell
is required. Without a legacy doorbell, the dashboard shows only navigation
to **Device integrations**, **Database**, **Actions** and **Settings**.

The build automatically disables SourceLink in SHA-256 Git checkouts because
the SDK's GitHub SourceLink provider rejects 64-character commit IDs.

## Load settings from Azure Blob Storage

Instead of listing application settings in `.env`, you can put them in a
private Azure blob as a `.env` file. Use the same `KEY=value` syntax:

```dotenv
DEVICE_IP=192.0.2.10
VERIFICATION_CODE=replace-with-your-code
```

Generate a read-only SAS URL for that blob and set `CONFIG_FILE` in `.env`
to the full HTTPS URL, including its query string. Run HomeApp locally with
`dotnet run` as usual, or pass `--env-file .env` to Docker. Do not commit the
URL or the configuration file.

For each setting, the process environment takes precedence over `.env`, and
`.env` takes precedence over the blob. Docker image defaults, including the
dashboard bind setting and recordings path, are process environment values.
HomeApp fetches the file once at startup and stops if the download or `.env`
validation fails. The file can be up to 64 KiB.

## Identify the connected device

From the project root, run:

```shell
dotnet run --project src/HomeApp.csproj -- --report
```

Look for `Device:` (manufacturer and model) and `Firmware:` in the output.
HomeApp reads these values from the connected doorbell using ONVIF
`GetDeviceInformation`; it does not hard-code a manufacturer or model.
The report also queries service capabilities, media profiles, event topics,
stream and snapshot addresses, and imaging and encoder settings.

## View the legacy doorbell

With a legacy doorbell configured, the dashboard's **Camera** panel
shows the model, firmware, and selected video profile details. Live video
requires an H.264 RTSP profile. Motion recording also requires ONVIF motion
events and saves video-only MP4 files to the `HomeApp` folder inside your
Windows Videos folder.

## Manage device integrations

Choose **Device integrations** on the dashboard or open
<http://localhost:5180/integrations>. You can use Device integrations and
Database without setting `DEVICE_IP` or a verification code. Saved devices
don't replace the legacy doorbell or trigger its PC chime or motion recordings.

1. Choose ONVIF or RTSP and enter a display name.
2. For ONVIF, enter a private LAN IP address or a full HTTP or HTTPS device
   service URL. The default path is `/onvif/device_service`. For RTSP, enter
   the full stream URL, such as `rtsp://192.168.1.20:554/live`.
3. ONVIF requires a username and password or verification code. For RTSP,
   enter credentials only if the stream requires them. To remove saved RTSP
   credentials, edit the device and clear both fields.
4. Select **Save device**. Use the left navigation to reopen a device for
   H.264 live video, snapshots, logs or **Edit device**.

HomeApp monitors saved ONVIF cameras even when no browser is open. Direct RTSP
connections run only while viewing video. Recent logs survive restarts.
Clearing a log removes that category for the selected device for all viewers.

The default Windows location is `%LOCALAPPDATA%\HomeApp`. Docker stores the
database and keys under `/data/integrations` in the existing volume. Restrict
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
gap between motion notifications also rearms the alert. Initialization and
deletion notifications don't play a sound. Linux Docker needs no audio
device. The classic chime uses HomeApp's generated WAV. The bundled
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
   stream. Clearing diagnostics doesn't remove known event types.

HomeApp records video-only MP4s. The quiet time defaults to 30 seconds and can
be set from 1 to 3,600 seconds per assignment. Each matching event resets the
countdown, so this is not a fixed clip length. To change it later, select the
same event and action again. The original dashboard still uses 30 quiet seconds.
Both recorders start a new MP4 at the first keyframe at or after five minutes
of continuous recording, or split sooner if the recording buffer reaches its
size limit. This does not reset the quiet-time countdown.
Finalized clips are staged under `HOMEAPP_DATA_ROOT/action-recordings`
until Azure confirms the upload. Failed uploads are retried, even after restart
or after the action is unassigned. Watch disk space during outages. To rotate
a SAS, edit its action. Pending clips use the saved destination on retry.
SAS URLs are protected using the HomeApp keys. Use localhost or a secure
connection when entering them. This is separate from the legacy front-door
recording and `HOMEAPP_BLOB_SAS_URL` setting.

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
under the selected prefix and contain SQLite devices, logs, recording actions
and their device assignments, not MP4 recordings, backup settings or keys.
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

If you use the legacy doorbell, pass `DEVICE_IP` and `VERIFICATION_CODE` (or
`CONFIG_FILE`) when creating the container, not when building the image. For a
saved-device-only setup with no `.env` file, omit `--env-file .env` from the
commands below. `--env-file .env` passes the values as environment
variables without copying the file into the image. For Docker, use unquoted
`KEY=value` entries. You can also use `--env DEVICE_IP --env VERIFICATION_CODE`
to pass variables already set in your shell. `HOMEAPP_DOORBELL_PASSWORD`, if
passed, takes priority over `VERIFICATION_CODE`.

```powershell
docker run --rm --env-file .env -p 127.0.0.1:5180:5180 -v homeapp-recordings:/data homeapp
```

To store data in a Windows folder instead of the named volume, use this
PowerShell command:

```powershell
docker run --rm --env-file .env -p 127.0.0.1:5180:5180 -v "C:\HomeApp\Data:/data" homeapp
```

Reuse the same volume or folder whenever you recreate the container. Mounting
`/data` keeps the SQLite database and password keys in `/data/integrations`
alongside recordings in `/data/HomeApp`. Without an explicit mount, Docker
creates an anonymous volume that `--rm` deletes when the container exits.
Switching to an empty folder doesn't copy data from an existing volume.

The container starts the dashboard by default. Open <http://localhost:5180>
on the Docker host. Keep the port published to `127.0.0.1` unless you need
LAN access. The container needs network access to the doorbell's ONVIF
and RTSP services. The Windows PC chime is not available in the Linux container.

For LAN access, publish the port on the Docker host's LAN IP and set
`HOMEAPP_DASHBOARD_HOST` to the hostname or IPv4 address you will use in
your browser, without a scheme or port. Replace `192.0.2.10` with the Docker
host's LAN IP, not the doorbell's `DEVICE_IP`:

```bash
docker run --rm --env-file .env --env HOMEAPP_DASHBOARD_HOST=192.0.2.10 \
  -p 192.0.2.10:5180:5180 -v homeapp-recordings:/data homeapp
```

Open `http://<docker-host-ip>:5180/` for live video and **Save snapshot**.
For HTTP on the LAN, use a browser that supports H.264 playback through
Media Source Extensions. Playback may start a few seconds behind live
while the browser buffers video. Snapshots download as JPEGs to the viewing
device. The dashboard has no login and HTTP is unencrypted. Only expose
the port to trusted clients, and do not forward it from the internet.

To print the device report instead of starting the dashboard, run:

```powershell
docker run --rm --env-file .env homeapp --report
```

## Upload recordings to Azure Blob Storage

Create a private Blob container and generate a container-scoped SAS with
**Create** and **Write** permissions. HomeApp does not need List, Read, or
Delete permissions. In your protected `.env` file, set
`HOMEAPP_BLOB_SAS_URL` to the full **Blob SAS URL**, including the `?` and
query string. Do not put the SAS in Git or share it in logs. Users with
Docker access can inspect container environment variables.

Start the dashboard to enable uploads. If you use Docker, include
`--env-file .env` and the persistent `/data` volume shown above.
HomeApp sends finalized MP4s directly to Azure Blob Storage over HTTPS
(outbound TCP 443). No interactive sign-in, SMB mount, or separate uploader
is needed. Browser snapshots are not uploaded.

HomeApp deletes a local MP4 only after Azure confirms the upload. If
uploads fail, HomeApp leaves finalized files on the volume, including files
older than seven days, and retries about every 30 seconds. Keeping the same
volume lets it retry after a container restart. Watch available disk space
during outages. Replace an expired SAS in `.env`, then restart the dashboard
or recreate the Docker container with the same volume to resume uploads.

If you omit `HOMEAPP_BLOB_SAS_URL`, HomeApp keeps the original seven-day
local retention policy. That policy also applies to any backlog left on
the volume if you disable uploads. Set an Azure Blob lifecycle rule if
you want cloud copies to expire automatically.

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
container package. No doorbell credentials are needed in GitHub Actions.
When running a published image, pass the same runtime variables as for a
local image.
