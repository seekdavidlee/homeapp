---
title: Dashboard thermostats
description: Connect a Honeywell TCC account to show thermostat readings on the dashboard.
---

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

## Read the thermostat tile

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
