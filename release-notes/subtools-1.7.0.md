# SubTools 1.7.0

Settings, history and backups are kept. Subtitle files are checked for ads again once after this update.

## Count boxes open a list

Click any of the boxes above the tabs to see what is behind its number: file and folder, what was done or what went wrong, and when. The list has a search.

## Ads in subtitle files

- Suggested ad text stays after a restart of Emby, with a new column **Times found**.
- Suggestions also find a web address or release credit at the start or end that is in one film only.
- "Encoded by" tags at the start or end, and rippers' tags typed out letter by letter during the film, are removed.
- Removing an ad no longer takes dialogue with it in files without blank lines between the subtitles, and keeps the file's line endings and old text encodings as they were.
- "Shared by", "Created by" and the like only count as credits near the start or end.

## Backups and restore

- Restore no longer replaces a newer copy of a video with the backup of the earlier one.
- The first backup stays the true original when another program changed the video in between, also when SubTools and AudioRemover share one backup folder.
- Backups follow videos that were renamed or moved, by you or by MediaHealth, also in "Clean up old backup files".
- A backup folder inside a library is refused. A backup folder that isn't mounted is noticed before anything is written.
- The record of what was done has a second copy, and a hard stop in the middle of a swap is repaired at the next run.

## Changing videos

- A video replaced by a new copy during a run is left for the next run.
- A share that drops out is said to be the problem. A whole film is no longer listed as damaged because of it, and a cut-off copy no longer passes the check.
- Dolby Vision in MP4 files, cover pictures and chapters are kept, and more kinds of files can be changed.
- ffmpeg is stopped when it hangs, so one stuck file no longer holds the whole run.

## Finding and timing subtitles

- Titles with accented letters, or shown in another language than the release name, match again, and so do shows whose folder is spelled a little differently.
- A better subtitle no longer takes the place of the one you have before it passed its checks.
- Nothing is downloaded for a video whose sound can't be read to check the timing.
- Short videos are judged as a whole, so a subtitle that is in sync isn't called "drifts or jumps".
- Files without a clear language in their name are no longer compared with files in another language.
- Two-language subtitles (Chinese with English, for example) are recognized, and Traditional Chinese picture subtitles are read as such.
