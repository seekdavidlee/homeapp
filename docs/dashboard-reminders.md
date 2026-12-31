---
title: Dashboard reminders
description: Schedule recurring reminders and see when they are due on the dashboard.
---

## Schedule dashboard reminders

Select **Reminders** in the main sidebar to add, edit, or remove a reminder. Choose a
weekly weekday (such as every Monday) or a monthly weekday occurrence (such as
the first Saturday). A fifth-weekday reminder skips months without that
occurrence.

The reminders tile appears only on `/dashboard`, in the fourth column on wide
screens and below the other tiles on narrower screens. It shows reminders due
today or tomorrow using the HomeApp server's local date. If none are due, it
shows upcoming reminders instead. It shows at most three at a time, earliest first.

## Home Maintenance events

The Reminders tile can also show the next three active Home Maintenance
activities, earliest due first. It includes activities due today or later
according to the HomeApp server's local date. These events do not change the
selection or ordering of your regular reminders.

In Home Maintenance, create an integration key with **Activities** read access
only. In HomeApp, open **Integrations** > **Home Maint** and enter:

1. The Home Maintenance HTTPS base URL.
1. The integration key. HomeApp protects it in its database and never shows
   the saved value. Leave the field blank to keep that key when editing the
   polling interval. Enter a key when changing the base URL.
1. A polling interval of 1 to 120 whole minutes. The default is 15 minutes.

When configuring HomeApp remotely, use HTTPS to open HomeApp before entering
the integration key.

Select **Test Connection** to check the URL and key without saving. HomeApp
validates the first Activities response page and shows how many records it
checked and the total reported by the API. An empty valid response passes.

Select **Save settings** to apply the change without restarting. To stop
polling, select **Remove key and disable Home Maintenance reminders** and save.

### Optional deployment defaults

Set these server-side variables before starting HomeApp to provide defaults:

* `HOMEAPP_MAINTENANCE_BASE_URL`: the HTTPS base URL of the Home Maintenance
  API, for example `https://maintenance.internal.example:8443`
* `HOMEAPP_MAINTENANCE_INTEGRATION_KEY`: the one-time key from Home Maintenance.
  Supply it through the deployment's secret configuration or a protected,
  untracked environment file. Do not put it in a browser URL or command line.
* `HOMEAPP_MAINTENANCE_POLL_MINUTES`: a whole number from `1` to `120`.
  The default is `15`.

Settings saved in the UI override these defaults, including when you remove
the key. The integration is off if either the URL or key is missing. HomeApp
fetches at startup, after settings change, and at the configured interval.
If a refresh fails, the tile keeps the previous results for the same source
and marks them as potentially stale. A successful refresh clears that warning
and replaces the previous results, even if the new list is empty.

### Deploy and verify HTTPS

Confirm the running Home Maintenance image includes the scoped Activities API
from [seekdavidlee/eklee-home-maintenance#38](https://github.com/seekdavidlee/eklee-home-maintenance/pull/38).
Do not assume the `0.6.0` tag contains the change. Verify the image against its
build revision or deployment provenance.

On the shared deployment network, connect HomeApp directly to a Kestrel HTTPS
listener in Home Maintenance. For the standard Home Maintenance container:

1. Keep the existing loopback HTTP listener for its bundled web proxy, and add
   an HTTPS listener by setting
   `ASPNETCORE_URLS=http://127.0.0.1:8081;https://0.0.0.0:8443`.
1. Mount a PFX certificate readable by the Home Maintenance container user and
   set `ASPNETCORE_Kestrel__Certificates__Default__Path` to its container path.
   Supply the PFX password, if needed, through
   `ASPNETCORE_Kestrel__Certificates__Default__Password` in secret configuration.
1. Give the Home Maintenance container a network DNS name that matches the
   certificate, and use that name and port `8443` in HomeApp. If Home Maintenance
   restricts `AllowedHosts`, add the DNS name without the port to its allowlist
   and preserve the existing hosts. The certificate chain must be trusted
   inside the HomeApp container. For a private CA,
   install its public root certificate into the HomeApp image's OS trust
   store. Keep the API port on the shared network; it need not be published.
1. Start the HomeApp container, configure **Home Maint** if needed, and open
   `/dashboard`. Confirm the Home Maintenance section displays a known upcoming activity or the
   explicit empty state. A load error is not successful verification.
   Check container DNS, certificate trust, the running API revision, and
   the key's Activities permission if the fetch fails.

Do not disable certificate validation. TLS termination at a proxy that sends
plain HTTP to Home Maintenance does not work for integration-key authentication.
