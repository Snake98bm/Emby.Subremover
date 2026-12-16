# SubTools 1.4.1-beta.1

Includes everything in 1.4.0.

## A notification when a run has errors

Asked for on the forum: until now you only found out about failures by looking at the Errors tab.

- At the end of a run where videos failed (for example a damaged file whose subtitles can't be extracted), or were left alone because the disk was too full, SubTools sends **one** message through **Emby's own notifications**. The title says how many; the message lists the first 10 videos with why each failed, and points to the Errors tab and the run log.
- Where it goes is set in Emby: **Settings → Notifications → Add**, choose email, Pushover, Telegram, the dashboard or any other notifier you have, and tick **SubTools run had errors** (under *Plugins*). Nothing is sent until an Emby notification has that event ticked.
- Nothing is sent in Test mode.
- On by default; turn it off with **Send a notification when a run has errors** on the Errors tab.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Updates tab.
