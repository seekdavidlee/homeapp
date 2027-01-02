---
title: HVAC runtime history
description: Review and compare estimated heating and cooling runtime from saved thermostat readings.
---

## Review HVAC runtime history

The home page (`/`) shows estimated heating, cooling, and idle minutes for
the current day in the Home Energy time zone when you
[connect Home Energy](./dashboard-thermostats.md). If there are no covered
intervals, the total is unavailable, not zero. A failed refresh marks the last
successful totals stale. If the Home Energy date rolls over between polls, the
summary identifies the previous day's totals until today's data arrives. The
read-only feed does not provide chart buckets,
past dates, or weekly or monthly totals. Open Home Energy for newer history and
charts.

The **HVAC runtime chart** below the summary is a read-only archive of
measurements HomeApp collected before switching to Home Energy. The cutover
does not remove the local data or append new readings to it.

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
