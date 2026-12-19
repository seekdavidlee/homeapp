---
title: HomeApp SQLite migration design
description: Storage boundaries, startup migrations, verification and recovery for saved device integrations.
---

## Storage boundary

Dashboard startup creates `devices.db` under `HOMEAPP_DATA_ROOT` before
starting the saved-device monitors. Both `/` and `/dashboard` use the same
saved ONVIF and RTSP devices. HomeApp reads camera credentials from the
device store, not from environment settings.

* `Devices` assigns a stable integer ID to each integration. Edits update
  the display name, endpoint and credentials in place. A revision check
  prevents an older editor from overwriting a newer save.
  Migration `20261219005321` adds a nullable ONVIF default stream token.
  Existing devices use automatic selection for live video. The token doesn't
  affect event recordings. Rolling back discards saved defaults.
* `DeviceLogs` references `Devices.Id`. An index on device, category and
  descending log ID supports per-device history. Each insert and its pruning
  run in one transaction. Limits are 40 connection entries, 8 motion entries
  and 100 ONVIF notifications per device. Receipt times use Unix milliseconds.
* `RecordingActions` stores Save to Blob destinations when `Sound` is null.
  Play Sound actions store a sound key and volume, not audio or credentials.
  Rolling back `20261218230521` removes sound actions and their assignments.
  `DeviceRecordingActions` links reusable actions to saved devices and stores
  their triggers, recording quiet times (default 30 seconds) and sound playback
  durations (1 to 300 seconds). Migration `20261218232549` defaults playback to
  2 seconds for existing assignments. Rolling it back discards custom durations.
  A null topic preserves an existing motion-detection trigger.
  `DeviceEventTopics` stores the distinct topics reported by each device,
  independently of the recent diagnostics. The recording queue is on disk,
  outside the database.
* `SchemaMigrations` contains one text primary key, `Version`, per applied
  migration. History records order, not script hashes.

ASP.NET Core Data Protection protects passwords and recording SAS URLs using the `keys`
directory beside the database. The database itself isn't encrypted. Names,
usernames, endpoints and diagnostics are readable. Never put secrets in
stream URLs. Restrict the directory and its backups to the service account:
anyone with the database and keys may recover credentials.

## Migration contract

HomeApp follows the Eklee Home Maintenance startup pattern: timestamped
directories, paired SQL scripts, ordered history and one immediate transaction.
It doesn't expose the reference project's developer migration controls.

1. [SchemaInitializer](../src/SchemaInitializer.cs) enumerates the packaged
   [Migrations](../src/Migrations) directories in ordinal order. Each name
   must be a valid `yyyyMMddHHmmss` timestamp. Missing scripts or an empty
   migration set stop startup.
2. An immediate SQLite transaction acquires the write lock before reading
   history. The initializer creates `SchemaMigrations` if absent and checks
   that sorted versions exactly match the beginning of the packaged list.
   Gaps, unknown versions and newer databases stop startup.
3. For each pending version, the initializer executes `push.sql` and inserts
   the directory name into history. It commits once after all scripts succeed.
   An error rolls back the whole pending batch. Normal reads and writes don't
   rerun migrations.

## Add and verify a migration

Create a new directory under `src/Migrations` with a UTC timestamp later
than every existing version. Use `Get-Date -AsUTC -Format yyyyMMddHHmmss`
in PowerShell. Don't edit, rename or reorder published migrations.

* Put forward changes in `push.sql`. Leave transaction control and history
  inserts to the initializer.
* Put the inverse changes in `rollback.sql`, ending with a delete for exactly
  that version in `SchemaMigrations`. Document any irreversible data loss.
* Test a fresh database, upgrade a copy of the prior database, then restart
  twice. Confirm saved devices and logs survive and each version occurs once.
  Test rollback on a disposable copy. Check that publish output includes both
  scripts for every version.

Run the [SQLite tests](../tests/DeviceStoreTests.cs) from the repository root:

```powershell
dotnet test ./tests/HomeApp.Tests.csproj --filter FullyQualifiedName~DeviceStoreTests
```

## Recovery and downgrade

Stop HomeApp before copying the entire data directory, including the key
ring and any SQLite sidecar files. Keep this backup before each upgrade.
On startup failure, check disk access, the packaged SQL files and the ordered
history. Don't delete history rows to force an upgrade.

Prefer restoring the pre-upgrade directory with the matching app version.
For a manual downgrade on a copy, enable foreign keys, begin an immediate
transaction and run only the latest applied `rollback.sql`. Verify that
history lost exactly that version and `PRAGMA foreign_key_check` returns
no rows before committing. Repeat one version at a time if needed. Rolling
back the quiet-time migration discards custom quiet times, not assignments. The
device-trigger rollback drops the observed-topic catalog and refuses to run if
an action has different triggers on different devices. Restore a pre-upgrade
backup rather than trying to force that downgrade. Rolling back the recording
actions migration drops actions and their assignments. The initial rollback
drops all devices and logs. Starting a newer build again reapplies its pending
migrations, not the lost data.
