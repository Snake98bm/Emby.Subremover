# SubTools 1.4.1

Everything since 1.4.0, from the 1.4.1 betas. Same settings, history and backups: nothing to set up again.

## A notification when a run has errors

Asked for on the forum: until now you only found out about failures by looking at the Errors tab.

- At the end of a run where videos failed (for example a damaged file whose subtitles can't be extracted), or were left alone because the disk was too full, SubTools sends **one** message through **Emby's own notifications**. The title says how many; the message lists the first 10 videos with why each failed, and points to the Errors tab and the run log.
- Where it goes is set in Emby: **Settings → Notifications → Add**, choose email, Pushover, Telegram, the dashboard or any other notifier you have, and tick **SubTools run had errors** (under *Plugins*). Nothing is sent until an Emby notification has that event ticked.
- Nothing is sent in Test mode.
- On by default; turn it off with **Send a notification when a run has errors** on the Errors tab.

## Select backups to clean up by reason

On the Backups tab, the list under **Clean up old backup files…** now has a **Select by reason** box above it (shown when the list holds more than one reason).

- Pick a reason, for example **Past its time (6)** or **On no list (22)**, and only the files with that reason are ticked; the rest are unticked. The Delete button follows (for example **Delete 6 files**).
- **All** ticks every file again, **None** unticks them all.
- You can still tick or untick single files afterwards. Nothing is deleted until you confirm, as before.

## Install

Servers with automatic updates get it at their next update check, or click **Install now** on the Updates tab.
