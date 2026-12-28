---
title: HVAC runtime history
description: Review and compare estimated heating and cooling runtime from saved thermostat readings.
---

## Review HVAC runtime history

The home page (`/`) charts heating and cooling runtime instead of showing live
cameras. After you [save a Honeywell TCC account](./dashboard-thermostats.md),
HomeApp saves thermostat readings in SQLite every five minutes even when no
browser is open, using the same poll as the wall display. It records indoor
temperature and units, available humidity, system mode and equipment activity.
If dashboard weather is enabled, it also records available outdoor temperature
from the shared forecast. History survives restarts and changing or removing the
account does not erase it.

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
