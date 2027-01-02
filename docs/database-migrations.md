---
title: HomeApp SQLite migration design
description: Storage boundaries, startup migrations, verification and recovery for saved device integrations.
---

## Storage boundary

Dashboard startup creates `devices.db` under `HOMEAPP_DATA_ROOT` before
starting the saved-device monitors. `/dashboard` uses saved ONVIF and RTSP
devices. HomeApp reads camera credentials from the device store, not from
environment settings.

SQLite stores device integrations, diagnostics, action configuration and
dashboard preferences. The recording queue lives on disk outside the database.
Rolling back the weather preferences migration discards the saved weather
location, coordinate override, and display preferences, but leaves camera
settings intact.
Rolling back only the forecast rotation migration discards the group size
and rotation interval but preserves other weather settings.
Rolling back the dashboard reminders and calendar migration discards saved
reminder schedules, the calendar tile preference, and the saved calendar address.
If a development database ran the reminders-only version of `20261221043014`,
restore a pre-migration backup before upgrading to the combined version.
Rolling back the Honeywell TCC and dashboard camera action migration
(`20261221213144`) removes the saved TCC account, dashboard camera actions, and
their device event assignments. It keeps sound and recording actions, camera
settings, and calendar preferences.
Rolling back the combined calendar privacy and HVAC history migration
(`20261223150345`) deletes the calendar privacy timer and stored thermostat
readings. It does not remove the saved TCC account or affect camera settings.
If a development database ran the calendar-only version of `20261223150345`
or the separate HVAC migration `20261223152640`, restore a backup from before
`20261223150345` before upgrading to the combined version.

Rolling back `20261223202442` removes the Vision URL, protected token and
per-camera confidence settings, and deletes only assignments for the `Vision motion`
topic on RTSP cameras. Saved actions and ONVIF assignments remain, including when
they share an action with an RTSP camera.

Rolling back `20261230165000` removes the Home Maintenance preferences saved
through **Integrations** > **Home Maint**, including the protected key.

`20270102160000` adds Home Energy preferences and removes the legacy TCC
account. It leaves `HvacThermostats` and `HvacReadings` unchanged. Rollback
removes the Home Energy preferences and recreates an empty TCC account table;
it cannot recover removed credentials.
`20270102163000` adds a revision to prevent connection tests from overwriting
newer Home Energy preferences. Rolling it back preserves the preferences.

ASP.NET Core Data Protection protects passwords, the Vision token, recording SAS URLs, the private
calendar address, and the Home Maintenance and Home Energy keys using the `keys`
directory beside the database. The database itself isn't encrypted. Names,
camera usernames, endpoints and diagnostics are readable. Never put secrets in
stream URLs. Restrict the directory and its backups to the service account:
anyone with the database and keys may recover credentials.

## Migration contract

1. [SchemaInitializer](../src/Data/SchemaInitializer.cs) enumerates the packaged
   [Migrations](../src/Migrations) directories in ordinal order. Each name
   must be a valid `yyyyMMddHHmmss` timestamp. Missing scripts or an empty
   migration set stop startup.
2. An immediate SQLite transaction acquires the write lock before reading
   history. The initializer creates `SchemaMigrations` if absent and checks
   that sorted versions exactly match the beginning of the packaged list.
   Gaps, unknown versions and newer databases stop startup. History records
   versions, not script hashes.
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
* Test a fresh database and an upgrade on a copy of a database from the previous
  release. Restart and confirm existing data is preserved as expected and each
  version is recorded once. Test rollback on a disposable copy. Check that
  publish output includes both scripts for every version.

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
no rows before committing. Review the rollback script for data loss before
running it. Reapplying a migration does not restore deleted data.

Rolling back the recording history migration (`20261220164314`) deletes
session metadata and references to video and thumbnail blobs. It does not
delete Azure blobs or staged recording files.
