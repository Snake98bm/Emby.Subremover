# SubTools 1.5.0

Everything since 1.4.1, from the 1.4.2 betas, plus steps that run side by side. Same settings, history and backups: nothing to set up again.

## Steps run side by side

Until now a run did its steps one after the other: find subtitles, then rewrite videos (remove tracks, OCR), then clean up subtitle files (ads, then timing). A slow step held up everything after it. Measuring a long movie's subtitle timing can take half an hour.

Now a run has **three queues that work at the same time**:

- **Find subtitles** starts at once and works through the videos that need a subtitle. Its pace is set by the sites' limits anyway.
- **Video rewrites** (remove tracks, OCR) go through the libraries as before, one rewrite at a time.
- **Subtitle files** (ads, then timing) get each video as soon as its rewrite is done.

What keeps it safe:

- **No two queues ever work on the same video at once.** Timing never reads a video while it is being rewritten, and a found subtitle is never written while the video is.
- **Heavy NAS jobs at once** (Run tab → Advanced, default **2**) caps the jobs that read or write whole videos, across all queues: rewrites, OCR, and reading audio for timing (also Find subtitles' own timing check of a download). Raise it on a fast disk; keep it low on a network share.
- **OCR is still the last resort.** A video that Find subtitles hasn't reached yet waits, and gets its OCR in the same run once Find subtitles is through.
- Every queue saves its place as it goes, and an interrupted run carries on where each one stopped.
- The status line shows every queue, for example *Find subtitles 40% · Rewrites 12/800 · Subtitle files 3/12*.

Turn **Run steps side by side** off (Run tab → Advanced) to go back to one step after the other.

## The SubTools run waits its turn instead of skipping the day

Only one SubTools task changes files at a time. When the scheduled run started while another SubTools task was still going (for example a separately scheduled ad task still running from 2 AM), it gave up at once and nothing ran that day. Now it waits for the other task to finish (at most 6 hours) and then starts. The status line says what it is waiting for. Runs for newly added videos don't wait; they run again once the other task is done, as before.

## Damaged files get their own list

A video whose picture and sound stop more than a minute before the end its file gives (cut short, or blank for its last part) can't be rewritten correctly: the new copy comes out shorter and is refused, and the original is left as it was. Such videos now go on a **Damaged files: replace these** list on the Errors tab after one run, and runs skip them until a new copy is in place under the same name. Videos that failed this way before move there by themselves.

Some files give a few seconds more than they hold. If the original's picture and sound really end where the new copy ends, a shorter copy (up to a minute) is now accepted.

## Find subtitles

- **SubDL works again.** Its download addresses carry the API key, and SubTools had thrown every SubDL result away because of it. **SubDL downloads a day** goes back to **50** (a free key's limit); a number you chose yourself stays.
- **A bad file no longer switches a source off.** A zip without an .srt or a season pack without the episode is that subtitle's fault: the next one is tried.
- **Not found means every source was asked.** A source out of downloads is still searched; if it has a subtitle, the video waits for its next downloads.
- **SubSource requests a minute and an hour** (55 and 1,700 to start with; SubSource allows 60 and 1,800). Once the hour's are used, SubSource sits out until the hour allows more and its videos wait for the next run.
- **Subtitles in RAR archives**, with safety checks (**Allow RAR files** on the Accounts tab, on by default): read in memory, nothing written or run; archives over 20 MB, split, password-protected or with more than 500 files are refused.
- **Every download must really be subtitle text**: programs, scripts, archives inside archives, binary data and files without subtitle timing lines are thrown away, from every source.
- **Shows matched to the wrong show are skipped** (**Skip shows whose folder names another show**, on by default), so a show Emby identified as another one no longer uses up the day's downloads.
- **Unusable downloads count against the day's limit**, as the sites count them.
- A **Fixed** count: how many found subtitles had their timing moved to fit.
- New installs try SubSource first; every number box shows its default.

## Install

Servers with automatic updates get it at their next update check, or click **Install now** on the Updates tab.
