---
title: Azure Blob configuration
description: Load HomeApp application settings from a private Azure blob.
---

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
