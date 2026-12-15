using System.Collections.Generic;
using System.Linq;

namespace Emby.Subremover.Finder
{
    /// <summary>
    /// The Help at the bottom of each settings tab: the full explanation of each setting on that tab, in tab order. The
    /// settings themselves only carry a one-line description.
    /// </summary>
    internal static class SettingsHelp
    {
        internal static readonly (SettingsTabId Tab, string Setting, string Text)[] Entries =
        {
            (SettingsTabId.Settings, "Running",
                "Finding subtitles is the first step of SubTools' run, which starts and stops on the Run tab. To find subtitles and " +
                "do nothing else, click \"Find subtitles now\" at the top of this tab (or \"Find subtitles only\" on the Run tab): " +
                "it saves your settings and goes straight to the videos Emby lists without a subtitle in your languages (and those " +
                "marked for a better one or on the Not found tab), without opening the folder of every other video on the share, " +
                "and stops when today's downloads run out. \"Rescan media\" only updates \"Still need a subtitle\": it looks in every " +
                "video's folder for the subtitles it has (which takes a while on a network share) and searches or downloads nothing; " +
                "the next \"Find subtitles now\" also does the videos it found. Stop " +
                "ends it early. Every run keeps to the daily budget: it downloads only what's left of today's limit, shown under " +
                "the buttons for each account. Its log is on the Logs tab under \"Find subtitles\"."),
            (SettingsTabId.Settings, "Which videos",
                "Find subtitles looks in the libraries ticked on the Run tab (\"Libraries to process\"), narrowed by \"Only process " +
                "paths containing\" there. Every step of a run uses that one list. Its logs are kept as long as the Logs tab's " +
                "\"Keep run logs for (days)\" says. Its Test mode is on the Run tab too: \"Test mode for step 1 (Find subtitles)\"."),
            (SettingsTabId.Settings, "Start by itself when no SubTools run found subtitles that day",
                "Finding subtitles is the first step of SubTools' run (Run tab), so a SubTools run that is scheduled every day does " +
                "all the finding and nothing else needs to start. This is for the days without one: OpenSubtitles gives each account " +
                "a number of downloads a day and resets the count at midnight UTC, and when no SubTools run found subtitles in the " +
                "past day, a run that only finds subtitles starts shortly before that (60 minutes, unless you change it on the " +
                "Order and quota tab), so the day's downloads aren't wasted. The time is kept in UTC, so it doesn't move when the " +
                "clocks change. If Emby was off at the start time, the run starts when Emby is back, as long as that's before the reset."),
            (SettingsTabId.Settings, "Videos to ask about per run",
                "Searching costs nothing, but providers turn away programs that ask too much. A run stops after asking about this many " +
                "videos; the next run carries on with the ones after them, because a video with nothing on offer isn't asked about " +
                "again for a while (Not found tab)."),
            (SettingsTabId.Settings, "Downloads per run",
                "A run stops after this many downloads from all sources together, even when the sources have more left for the day. " +
                "Every download is checked against the video's speech, which means reading its audio (a minute or two a video), so " +
                "with accounts that allow hundreds a day this keeps one run from taking all afternoon. What a run doesn't use stays for " +
                "the next run that day (and for the run that starts by itself shortly before the reset). Retry now on the Not found tab " +
                "isn't held to it. 0 = no limit: the run goes on until every source's daily allowance or the list of videos runs out."),

            (SettingsTabId.Account, "Order the sources are tried in",
                "There are four places subtitles can come from, each with a daily allowance of its own: SubFinder's own OpenSubtitles " +
                "account, SubDL, SubSource and Emby's subtitle downloaders. Each can be switched on and off below, and the arrows set " +
                "the order they're tried in. For each video the first source that is on and has downloads left is asked; when it " +
                "offers nothing usable, or every download it offers fails the checks, the next one is asked. When one runs out of " +
                "downloads the next takes over, in the middle of a run if need be. Every download goes through the same checks " +
                "(language, length, timing) whichever source it came from, and the run log says which source each one came from."),
            (SettingsTabId.Account, "How the download limits work",
                "Each source has a daily allowance, and every run works out how many downloads it may make from each before it starts: " +
                "OpenSubtitles (its own account): what OpenSubtitles says is left today. The site knows the account's type (about 20 " +
                "a day free, up to 1,000 VIP) and its reset time, so nothing needs setting; \"Downloads a day\" is only used when the " +
                "site doesn't say. " +
                "SubDL: its daily number below, less what SubFinder downloaded since midnight UTC. Free keys download without the key, " +
                "so SubDL counts those per internet address (300 a day); the key's own 50 isn't touched. " +
                "SubSource: its daily number below, less what SubFinder downloaded since midnight UTC. SubSource limits requests, not " +
                "downloads (7,200 a day); SubFinder also stops using it once fewer than 200 requests are left. " +
                "Emby's downloaders: Emby can't say what's left, so its daily limit less every OpenSubtitles download made through " +
                "Emby by SubTools today, less the number kept unused for your own searches. " +
                "On top of that, \"Downloads per run\" (Settings tab) caps a run across all sources, and \"Downloads to try per " +
                "video\" (Matching tab) caps one video. Whatever a site says wins: a source that answers \"used up\" or \"too " +
                "many\" is not asked again in that run. Example: SubDL at 100 a day, 30 used this morning, Downloads per run 100: " +
                "the afternoon run may use up to 70 from SubDL, and stops at 100 in all if the other sources fill the rest. " +
                "\"Today's downloads\" on the Settings tab shows each source's count and what's left."),
            (SettingsTabId.Account, "Use an OpenSubtitles account of its own",
                "With this on, SubFinder talks to OpenSubtitles itself, with the account below. Its downloads are used in the " +
                "place the order above gives it. The daily limit " +
                "belongs to the account, so use an account other than the one Emby signs in with; the same account on both sides would " +
                "share one limit. Check OpenSubtitles' terms about having a second account."),
            (SettingsTabId.Account, "API key, username and password",
                "The API key comes from opensubtitles.com, not the older opensubtitles.org, which has no API keys: sign in at " +
                "www.opensubtitles.com, open www.opensubtitles.com/en/consumers (your profile, API consumers) and create a new consumer " +
                "with any name. The username and password are the ones for that .com site. You type all three in here " +
                "yourself. They're saved in SubFinder.json in Emby's plugin settings folder on this server, the way Emby's own " +
                "OpenSubtitles plugin saves its login. They're never written to a log and never sent back to this page: the boxes show " +
                "'saved' instead. Leave a box empty to keep what's saved."),
            (SettingsTabId.Account, "Test sign-in",
                "Saves the settings, signs in and shows how many downloads the account has left today and when they reset. Uses no download."),
            (SettingsTabId.Account, "Use SubDL",
                "SubDL (subdl.com) is a large subtitle site with a free API. Make a free account there, open its API page and copy " +
                "the key into the box. A free key may search 2,000 times a day. Free keys download without the key, as SubDL's API " +
                "page says, and those downloads are limited per internet address (300 a day), not by the key's own 50, and SubDL " +
                "doesn't report them. So SubFinder counts its own downloads from midnight UTC and stops at the daily number you set. SubDL has no " +
                "hash matches: its subtitles are found by the video's IMDb or TMDb id and chosen by release name, and the timing " +
                "check makes sure they fit. A zip with a season's episodes gives the file named for the episode."),
            (SettingsTabId.Account, "SubDL API key",
                "Saved in SubFinder.json on this server, never written to a log and never sent back to this page. Leave the box " +
                "empty to keep what's saved; \"Forget the saved key\" clears it."),
            (SettingsTabId.Account, "SubDL downloads a day",
                "SubFinder stops using SubDL for the day after this many downloads, counted from midnight UTC (4 PM in California). " +
                "The default 100 is a third of SubDL's 300 a day per internet address, which leaves room for anything else in the house " +
                "that uses SubDL. 0 means no limit of SubFinder's own; SubDL's refusal then ends its part of the run."),
            (SettingsTabId.Account, "Use SubSource",
                "SubSource (subsource.net) is another large subtitle site with a free API. Make a free account there, open " +
                "Dashboard, API and copy the key into the box. A free key may make 60 requests a minute, 1,800 an hour and 7,200 a " +
                "day; a video takes two to four to search and one to download, and SubFinder keeps a second between them. Its " +
                "subtitles are found by IMDb id (a show's, with the season) and chosen by release name, then checked like any other."),
            (SettingsTabId.Account, "SubSource API key",
                "Saved in SubFinder.json on this server, never written to a log and never sent back to this page. Leave the box " +
                "empty to keep what's saved; \"Forget the saved key\" clears it."),
            (SettingsTabId.Account, "SubSource downloads a day",
                "SubFinder stops using SubSource for the day after this many downloads, counted from midnight UTC. SubSource has no " +
                "download limit, only requests (7,200 a day on a free key; a video takes about five with its download), so the default " +
                "300 keeps well inside them and leaves the site alone. SubFinder also stops using it for the day once fewer than 200 " +
                "requests are left, whatever this says. 0 means no limit of SubFinder's own."),
            (SettingsTabId.Account, "Test key",
                "Saves the settings and makes one search with the key (Fight Club, by its IMDb id) to show that it works. It uses " +
                "one of the day's requests and no download. For SubSource it also shows the request limits the site sends back."),
            (SettingsTabId.Account, "Use Emby's subtitle downloaders",
                "Emby's subtitle search uses the downloaders installed in Emby (Open Subtitles and any others) with the logins Emby has. " +
                "Emby doesn't say how many downloads are left, so SubFinder counts its own OpenSubtitles downloads, adds SubRemover's " +
                "and AudioRemover's hash downloads, and stops at the provider's first refusal. Downloads from Emby's other downloaders " +
                "don't count against that limit. While SubDL or SubSource is on here, an Emby downloader for the same site is left " +
                "out, so the same subtitle isn't offered twice."),

            (SettingsTabId.Matching, "Languages to find",
                "A video gets a search when it has no text subtitle, inside the video or as a file next to it, in a ticked language. " +
                "A forced subtitle (only the foreign parts) doesn't count as having one."),
            (SettingsTabId.Matching, "How a subtitle is chosen",
                "Searching is free and only a download uses the limit, so everything on offer is put in order first. A hash match (made " +
                "for this exact file) always goes first. Then the subtitle whose release name is closest to the video's file name: the " +
                "same release group, the same source (Blu-ray, WEB, HDTV) and the same cut (extended, director's, unrated) count for a " +
                "lot, another source or cut counts against (a file name that is just the title doesn't say which cut it is, so the cut " +
                "doesn't count either way). When the uploader's notes give the running time of their copy, the same running time as the " +
                "video counts for a lot and a quite different one counts against. Then how often it was downloaded and how it was rated. Subtitles named for " +
                "another title, year or episode are left out, and so are forced ones. The run log gives each choice's score and what it's made of."),
            (SettingsTabId.Matching, "Checks on each download",
                "Every download is checked before it stays, the way SubRemover checks subtitle files. Language: the text must read as " +
                "the language asked for, and an English one mustn't be garbled machine translation. Length: its last line mustn't come " +
                "well after the end of the video, or stop before half of it. Timing: the lines must fall on the speech in the video's " +
                "audio. A subtitle that is off by the same amount all the way through is moved and kept. One whose start, middle and end " +
                "are off by different amounts was made for another cut or frame rate and is rejected."),
            (SettingsTabId.Matching, "Rejected downloads are never downloaded again",
                "Every download is written to SubFinder.downloads.json with its result. A subtitle rejected for a video (or removed on " +
                "the Found tab) is left out of every later search for that video, under the same number or the same release name. " +
                "If the same file turns up again under another name, it's recognised by its text after one download and blocked too."),
            (SettingsTabId.Matching, "When the timing can't be measured",
                "A video with little speech, loud music or very few subtitle lines gives no clear answer. A hash match was made for " +
                "this file, so it's safe to keep; anything else is a guess. Recommended keeps hash matches and rejects the rest."),

            (SettingsTabId.Order, "Processing order",
                "The run goes through the videos in this order and stops when the day's downloads are used up, so with about 20 " +
                "downloads a day the order decides which videos get a subtitle this month. 'Which first' puts movies or TV first, or " +
                "goes library by library in the order the libraries are listed on the Settings tab. 'In this order' sorts inside each of " +
                "those. Videos already looked at with nothing to show for it are skipped for a while, so each run gets further down the list."),
            (SettingsTabId.Order, "Next episodes of shows being watched go first",
                "Looks at the episodes anybody watched in the past 30 days and puts the next 3 episodes of each of those shows at the " +
                "front, before everything else."),
            (SettingsTabId.Order, "Daily quota",
                "Each account has its own limit and is tracked on its own. The own account is asked what it has left before each run " +
                "and after each download. Emby's account is counted: its daily limit, less what SubFinder, SubRemover and AudioRemover " +
                "downloaded since midnight UTC, less the downloads to leave unused. Downloads Emby makes by itself aren't counted " +
                "anywhere, so the provider's first refusal ends that account's part of the run and the videos left wait for the next day."),

            (SettingsTabId.Successes, "Found",
                "Every subtitle SubFinder kept: the video, the language, how it was matched (hash, ID or name), which account " +
                "downloaded it, what the timing check found and whether it was moved to fit. 'Remove and try another' deletes the " +
                "ticked subtitle files and marks them as bad, so the next run downloads a different one for those videos."),

            (SettingsTabId.Errors, "Not found",
                "Videos that still have no subtitle after SubFinder tried. 'Downloads failed the checks': every download for it was " +
                "rejected; after the number of runs you set, it's skipped until you retry it or its file changes. 'Couldn't be saved': " +
                "a subtitle can't be written next to the video, because the folder is read-only or full. SubFinder finds that out " +
                "before it downloads, so no download is used, and it carries on by itself once a file can be saved there. " +
                "'Nothing on offer': no source had a usable subtitle; it's asked about again after the number of days you set. " +
                "'Try skipped videos again when no other video needs a download': once a run has been through every video and " +
                "still has downloads left, the videos skipped for failing the checks get that many more downloads each. A subtitle " +
                "rejected for a video before is never downloaded for it again, so each try is a new one. " +
                "'Try every video on this list again after SubTools updates' (on by default): the first run on a new version " +
                "forgets the whole list, the way Clear try count does, so a better way of choosing or checking gets a go at them. " +
                "Retry now runs just the ticked videos, within today's budget. Clear try count only forgets their failed runs, so the next run tries them again.")
        };

        internal static IEnumerable<(string Setting, string Text)> For(SettingsTabId tab) =>
            Entries.Where(e => e.Tab == tab).Select(e => (e.Setting, e.Text));
    }
}
