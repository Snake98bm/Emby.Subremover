# SubTools 1.4.2-beta.3

Includes everything in 1.4.2-beta.2.

## The SubTools run waits its turn instead of skipping the day

Only one SubTools task changes files at a time. Until now, when the scheduled **SubTools run** started while another SubTools task was still going (for example the ad task started at 2 AM and still checking files at 3 AM), the run gave up at once with "another SubRemover task is running", and nothing ran that day: no Find subtitles, no track removal, no OCR.

Now the scheduled run waits for the other task to finish and then starts. While it waits, the status line says what it is waiting for (for example *Waiting for the subtitle ads task to finish*), and the run log notes how long it waited.

- It waits at most 6 hours. If the other task is still going after that, the run is skipped for the day and the log says so.
- **Stop** in Emby ends the wait as usual.
- Runs started for newly added videos don't wait: they hand their list back and run again once the gate is free, as before.
- The ad, timing and restore tasks still don't wait for the run. If you schedule them, put them after the SubTools run or well before it.
