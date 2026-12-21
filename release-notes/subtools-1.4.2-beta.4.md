# SubTools 1.4.2-beta.4

Includes everything in 1.4.2-beta.3.

## Damaged files get their own list

Removing subtitle tracks writes a new copy of the video and checks it before it replaces the original. One check is the length: a copy that came out shorter is refused, and the original stays as it was. Some videos fail that check because the original itself is damaged. Ghostbusters II is an example: its file gives 1:48 but its last 41% is blank, so the picture and sound stop at 58 minutes. Such a video failed every run until it was skipped, and it sat on the Errors list with the other failures.

Now:

- **More than a minute short:** the video goes on a new **Damaged files: replace these** list on the Errors tab, after one run, and runs skip it. Put a new copy in place under the same name and the next run tries it by itself.
- **A minute or less short, with nothing lost:** some files give a few seconds more than they hold (A Knight's Tale gives 30 s more than its picture and sound). If the original's picture and sound really end where the new copy ends, the new copy is accepted. If that can't be shown, it is refused as before ("duration changed").
- Videos that failed this way before this version move to the Damaged files list by themselves when the gap was more than a minute.
- **Retry now** and **Clear try count** work on the Damaged files list too.
