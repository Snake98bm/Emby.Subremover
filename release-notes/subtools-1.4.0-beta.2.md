# SubTools 1.4.0-beta.2

Includes everything in 1.4.0-beta.1.

## Download limits that fit the bigger accounts

SubDL and SubSource allow far more downloads than OpenSubtitles' 20 a day, so the limits now work like this:

- **New: Downloads per run** (Find subtitles → Settings, default 100). A run stops after this many downloads from all sources together. Every download is checked against the video's speech, which takes a minute or two, so this keeps one run from taking all afternoon. What a run doesn't use is left for the next run that day. 0 = no limit.
- **OpenSubtitles (own account):** unchanged. It uses what OpenSubtitles says is left today, so a free or a VIP account needs no setting.
- **SubDL: 100 a day** (was 50). Free keys download without the key, and SubDL limits those to 300 a day per internet address, not to the key's 50. SubDL doesn't report them, so SubTools counts its own.
- **SubSource: 300 a day** (was 200). SubSource limits requests (7,200 a day), not downloads. SubTools also stops using it for the day once fewer than 200 requests are left, whatever the number says.
- **Emby's downloaders:** 5 are now kept unused for your own searches in Emby (was 0).
- Settings saved with the old defaults (50, 200, 0) get the new ones. A number you chose yourself stays.
- **Today's downloads** on the Settings tab says how many a run may use in all.
- The **Accounts** tab's Help has a new section, *How the download limits work*, with an example. The README has a table.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Updates tab.
