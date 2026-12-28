---
title: Dashboard calendar
description: Show a private Google Calendar on the dashboard and temporarily hide it with a privacy timer.
---

## Set up the dashboard calendar

The read-only calendar is off by default. In Google Calendar on a computer,
open **Settings → Settings for my calendars → [your calendar] → Integrate calendar**.
Copy the **Secret address in iCal format** (not the public address), and leave
the calendar private. Some Google Workspace administrators disable this option.

Open **Calendar** in the main sidebar (outside Settings). Paste the secret
address into the password field and select **Save calendar**. Entering the first
address turns on **Show calendar on the dashboard** by default. Switch it off
before saving to keep the address without showing the tile. Use localhost or a trusted HTTPS connection to
enter the address. Treat it like a password: never commit or share it. If it is
exposed, reset it in Google Calendar and replace the saved address in HomeApp.

The address is protected in the database and is never displayed after saving.
Leave the input blank to keep it, enter a new address to replace it, or select
**Remove saved address** and save. Changes apply immediately without restarting.
HomeApp fetches the feed server-side on enable or replacement, and then every
15 minutes while enabled. If a refresh fails, the dashboard warns that the
agenda may be out of date. Events are held in memory only, and changing or
removing the address discards the previous agenda.

## Temporarily hide the calendar

When visitors are over, use **Calendar privacy timer** on the Calendar page.
Enter how many minutes to hide the dashboard calendar and choose **Hide now**,
or pick a one-time start date and time in the displayed server time zone and
choose **Schedule hide**. The timer survives a HomeApp restart. The calendar
returns automatically if it is enabled in settings. Choose **Cancel schedule**
before the start or **Show calendar now** to end a hide early. The timer does
not change the saved calendar address or stop server-side feed updates.

## Read the dashboard agenda

On `/dashboard`, **Today** includes ongoing and all-day events, with the time
on the left and the title on the right. **Upcoming** shows events over the next
seven days in the server's local time, one per row with the weekday, start time
(or **All day**), and title. Long titles end in
an ellipsis when space is tight; hover over a title to read it in full. Anyone
who can access the dashboard can read event titles without signing into Google.
On wide screens the forecast chart spans the left half of the bottom row and the
calendar takes the rightmost quarter. On narrower screens they stack.
