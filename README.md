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
Enable ONVIF on the device if it isn't already enabled. In the project root,
set these values in `.env`, replacing the examples with your own:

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
| `DEVICE_IP`                  | Doorbell IP address.                                                           |
| `VERIFICATION_CODE`          | Doorbell verification code. Omit the entry to be prompted in a local terminal. |
| `HOMEAPP_DOORBELL_PASSWORD`  | Optional password override for `VERIFICATION_CODE`.                           |
| `HOMEAPP_BLOB_SAS_URL`        | Optional HTTPS container SAS URL for motion recordings.                       |
| `HOMEAPP_RECORDINGS_ROOT`    | Optional directory for the `HomeApp` recordings folder.                       |
| `HOMEAPP_DASHBOARD_HOST`     | Optional hostname or IPv4 address to allow for dashboard requests.            |
| `HOMEAPP_DASHBOARD_BIND_ALL`  | Set to `true` to listen beyond localhost. Leave unset for same-PC direct use.  |

To enter the verification code at startup, leave both password settings unset
in the process environment and omit them from `.env`. Do not add a blank
`VERIFICATION_CODE=` entry to `.env`; HomeApp treats it as a configuration error.
HomeApp prompts only in an interactive terminal; if input is redirected,
provide a password before starting the app.

For direct LAN access, set `HOMEAPP_DASHBOARD_BIND_ALL=true` and set
`HOMEAPP_DASHBOARD_HOST` to the hostname or IPv4 address you use in the browser.
Only enable LAN access for trusted clients.

## Run locally with .NET

The local commands below include `-p:EnableSourceLink=false` because the
GitHub SourceLink task in .NET SDK `10.0.405` rejects 64-character commit
IDs in SHA-256 Git checkouts. If you see `SourceRoot.RevisionId` reported
as an invalid commit hash, use the commands as shown. The flag only disables
SourceLink debug metadata for that build; it does not affect the app or
its `.env` settings. You can omit it if your build works without it.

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

```powershell
dotnet run --project .\src\HomeApp.csproj -p:EnableSourceLink=false
```

Look for `Device:` (manufacturer and model) and `Firmware:` in the output.
HomeApp reads these values from the connected doorbell using ONVIF
`GetDeviceInformation`; it does not hard-code a manufacturer or model.
The report also queries service capabilities, media profiles, event topics,
stream and snapshot addresses, and imaging and encoder settings.

## Open the dashboard

```powershell
dotnet run --project .\src\HomeApp.csproj -p:EnableSourceLink=false -- --dashboard
```

Open <http://localhost:5180> on the same computer. The **Camera** panel
shows the model, firmware, and selected video profile details. Live video
requires an H.264 RTSP profile. Motion recording also requires ONVIF motion
events and saves video-only MP4 files to the `HomeApp` folder inside your
Windows Videos folder.

## Run with Docker

Build the Linux container image from the project root using Docker in Linux
container mode:

```powershell
docker build -t homeapp .
```

Pass `DEVICE_IP` and `VERIFICATION_CODE` (or `CONFIG_FILE`) when creating the container, not
when building the image. `--env-file .env` passes the values as environment
variables without copying the file into the image. For Docker, use unquoted
`KEY=value` entries. You can also use `--env DEVICE_IP --env VERIFICATION_CODE`
to pass variables already set in your shell. `HOMEAPP_DOORBELL_PASSWORD`, if
passed, takes priority over `VERIFICATION_CODE`.

```powershell
docker run --rm --env-file .env -p 127.0.0.1:5180:5180 -v homeapp-recordings:/data homeapp
```

The container starts the dashboard by default. Open <http://localhost:5180>
on the Docker host. Keep the port published to `127.0.0.1` unless you need
LAN access. The container needs network access to the doorbell's ONVIF
and RTSP services. The named volume keeps recordings in `/data/HomeApp`
when the container is removed. The Windows PC chime is not available in
the Linux container.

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

```powershell
dotnet test .\tests\HomeApp.Tests.csproj -p:EnableSourceLink=false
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
