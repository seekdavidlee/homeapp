---
title: Database backup and restore
description: Schedule protected database backups to Azure Blob Storage and restore them with the HomeApp keys.
---

## Configure the backup destination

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

## Schedule backups and retention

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

## Restore the database

Keep a separate secure copy of the full `keys` directory. Without those keys,
HomeApp can't decrypt backups. To recover on another installation, restore
the keys before startup and configure the same container and prefix. In **Restore**,
select the backup and confirm. HomeApp verifies it before replacing the live
database and refreshing monitors. Back up current data first to keep a way back.
