using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Emby.Subremover.Finder.Core;
using Emby.Web.GenericEdit;
using MediaBrowser.Model.Attributes;

namespace Emby.Subremover.Finder
{
    /// <summary>A setting that is never sent back to the settings page once saved (a password, an API key).</summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class SecretAttribute : Attribute
    {
    }

    /// <summary>
    /// Every setting. Each one's label, one-line description, limits and when it shows are written here once; the
    /// settings page is drawn from them (see <see cref="SettingsLayout"/>).
    /// </summary>
    public class FinderPluginOptions : EditableOptionsBase
    {
        public const string PageDescription =
            "Finds a matching .srt subtitle file for each movie and episode that has no text subtitle in the languages you pick. " +
            "It is the first step of every SubTools run and keeps within the subtitle provider's daily download limit. " +
            "Every download is checked against the video's speech before it's kept. No video file is ever changed.";

        public override string EditorTitle => "SubFinder";

        public override string EditorDescription => PageDescription;

        /// <summary>2 (1.4.0-beta.2): the download limits' new defaults (SubDL 100, SubSource 300, Emby keeps 5 unused) replace the old ones.</summary>
        /// <summary>3 (1.4.2-beta.1): SubDL's downloads now carry the key, so its default goes back to the key's 50.</summary>
        public int OptionsVersion { get; set; } = 3;

        /// <summary>
        /// Settings saved before version 2 that still have the old defaults get the new ones: SubDL 50 → 100 (its free
        /// downloads have a limit per internet address, not the key's 50), SubSource 200 → 300, Emby's account keeps 5 unused.
        /// A number someone chose stays.
        /// </summary>
        public static void Upgrade(FinderPluginOptions o)
        {
            if (o == null || o.OptionsVersion >= 3) return;
            if (o.OptionsVersion < 2)
            {
                if (o.SubSourceDailyLimit == 200) o.SubSourceDailyLimit = 300;
                if (o.EmbyLeaveUnused == 0) o.EmbyLeaveUnused = 5;
            }
            // SubDL's download addresses carry the key since Dec 2026, so the key's 50 a day is the limit again (the old
            // default 100 assumed key-less downloads limited per internet address). A number someone chose stays.
            if (o.SubDlDailyLimit == 100) o.SubDlDailyLimit = 50;
            o.OptionsVersion = 3;
        }

        // ---- Run

        /// <summary>
        /// SubTools' own "Test mode for step 1 (Find subtitles)" (Run tab) since 1.3.0-beta.3. What SubFinder.json holds is only
        /// read once, to carry it over (<see cref="SharedLists"/>).
        /// </summary>
        public bool TestMode { get; set; } = true;

        /// <summary>
        /// SubTools' own "Libraries to process" (Run tab) since 1.3.0-beta.3: one list for every step. What SubFinder.json
        /// holds is only read once, to carry a SubFinder-only server's list over (<see cref="SharedLists"/>).
        /// </summary>
        public string Libraries { get; set; } = string.Empty;

        /// <summary>SubTools' own "Only process paths containing" (Run tab), as <see cref="Libraries"/>.</summary>
        public string OnlyPathContains { get; set; } = string.Empty;

        [DisplayName("Start by itself when no SubTools run found subtitles that day")]
        [Description("SubTools' own runs find subtitles as their first step (Run tab). On a day without one, a run of its own starts shortly before the daily limit resets (see the Order and quota tab).")]
        public bool AutoStart { get; set; } = true;

        [DisplayName("Videos to ask about per run")]
        [Description("A run stops after asking the provider about this many videos, even with downloads left. 0 = no limit.")]
        [MinValue(0)]
        [MaxValue(100000)]
        public int SearchesPerRun { get; set; } = 200;

        [DisplayName("Downloads per run")]
        [Description("A run stops after this many downloads from all sources together, even with downloads left: every download is checked against the video's speech, which takes a while, so this keeps a run's length in hand. What's left of the day's downloads is used by the next run. 0 = no limit.")]
        [MinValue(0)]
        [MaxValue(100000)]
        public int DownloadsPerRun { get; set; } = 100;

        /// <summary>SubTools' own "Keep run logs for (days)" (Logs tab), as <see cref="Libraries"/>.</summary>
        public int KeepLogDays { get; set; } = 30;

        /// <summary>From SubFinder's own page; unused now that finding subtitles is a tab of SubTools (kept so SubFinder.json still reads).</summary>
        public bool ShowInSidebar { get; set; } = true;

        // ---- Account

        [DisplayName("Use an OpenSubtitles account of its own")]
        [Description("Talks to OpenSubtitles itself with the account below, which has a daily limit of its own.")]
        public bool UseOwnAccount { get; set; }

        [DisplayName("OpenSubtitles API key")]
        [Description("From www.opensubtitles.com/en/consumers (the .com site; opensubtitles.org has no API keys): sign in, New consumer, copy its key. Saved on this server; never shown again or written to a log.")]
        [VisibleCondition(nameof(UseOwnAccount), SimpleCondition.IsTrue)]
        [Secret]
        public string OwnApiKey { get; set; } = string.Empty;

        [DisplayName("OpenSubtitles username")]
        [Description("Your opensubtitles.com username. Use an account other than the one Emby signs in with: the daily limit belongs to the account.")]
        [VisibleCondition(nameof(UseOwnAccount), SimpleCondition.IsTrue)]
        public string OwnUserName { get; set; } = string.Empty;

        [DisplayName("OpenSubtitles password")]
        [Description("Saved on this server; never shown again or written to a log. Leave empty to keep the saved one.")]
        [VisibleCondition(nameof(UseOwnAccount), SimpleCondition.IsTrue)]
        [Secret]
        public string OwnPassword { get; set; } = string.Empty;

        [DisplayName("Daily limit of the own account, when it doesn't say")]
        [Description("OpenSubtitles normally says how many downloads are left; this is only used when it doesn't. 0 = no limit.")]
        [VisibleCondition(nameof(UseOwnAccount), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(10000)]
        public int OwnDailyLimit { get; set; } = 20;

        [DisplayName("Requests a minute (own account)")]
        [Description("SubTools waits rather than go over this many requests (searches, pages and downloads) in any minute. 0 = no limit of SubTools' own. OpenSubtitles allows a few a second.")]
        [VisibleCondition(nameof(UseOwnAccount), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(10000)]
        public int OwnRequestsPerMinute { get; set; } = 0;

        [DisplayName("Requests an hour (own account)")]
        [Description("Once this many requests were made in the past hour, this source sits out the run until the hour allows more; the other sources carry on, and the videos it missed wait for the next run. 0 = no limit of SubTools' own.")]
        [VisibleCondition(nameof(UseOwnAccount), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(100000)]
        public int OwnRequestsPerHour { get; set; } = 0;

        [DisplayName("Use Emby's subtitle downloaders")]
        [Description("Emby's subtitle search, with the downloaders installed in Emby and the logins Emby has. Only its OpenSubtitles downloads count against the daily limit on the Order and quota tab.")]
        public bool UseEmbyAccount { get; set; } = true;

        [DisplayName("Order the sources are tried in")]
        [Description("Each video asks the first source that is on and has downloads left; when it offers nothing usable, or runs out, the next one takes over.")]
        public string SourceOrder { get; set; } = string.Join(",", Accounts.DefaultOrder);

        [DisplayName("Use SubDL")]
        [Description("Searches and downloads at subdl.com with your own free API key.")]
        public bool UseSubDl { get; set; }

        [DisplayName("SubDL API key")]
        [Description("From subdl.com: sign in, open your account's API page and copy the key. Saved on this server; never shown again or written to a log.")]
        [VisibleCondition(nameof(UseSubDl), SimpleCondition.IsTrue)]
        [Secret]
        public string SubDlApiKey { get; set; } = string.Empty;

        [DisplayName("SubDL downloads a day")]
        [Description("SubFinder stops using SubDL for the day after this many downloads (counted from midnight UTC). A free SubDL key allows 50 downloads a day. 0 = no limit of SubFinder's own.")]
        [VisibleCondition(nameof(UseSubDl), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(10000)]
        public int SubDlDailyLimit { get; set; } = 50;

        [DisplayName("SubDL requests a minute")]
        [Description("SubTools waits rather than go over this many requests (searches, pages and downloads) in any minute. 0 = no limit of SubTools' own.")]
        [VisibleCondition(nameof(UseSubDl), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(10000)]
        public int SubDlRequestsPerMinute { get; set; } = 0;

        [DisplayName("SubDL requests an hour")]
        [Description("Once this many requests were made in the past hour, this source sits out the run until the hour allows more; the other sources carry on, and the videos it missed wait for the next run. 0 = no limit of SubTools' own. A free key may make 2,000 requests a day.")]
        [VisibleCondition(nameof(UseSubDl), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(100000)]
        public int SubDlRequestsPerHour { get; set; } = 0;

        [DisplayName("Use SubSource")]
        [Description("Searches and downloads at subsource.net with your own free API key.")]
        public bool UseSubSource { get; set; }

        [DisplayName("SubSource API key")]
        [Description("From subsource.net: sign in, open Dashboard, API and copy the key. Saved on this server; never shown again or written to a log.")]
        [VisibleCondition(nameof(UseSubSource), SimpleCondition.IsTrue)]
        [Secret]
        public string SubSourceApiKey { get; set; } = string.Empty;

        [DisplayName("SubSource downloads a day")]
        [Description("SubFinder stops using SubSource for the day after this many downloads (counted from midnight UTC). SubSource has no download limit of its own, only 7,200 requests a day (searches included); SubFinder also stops when fewer than 200 of those are left. 0 = no limit of SubFinder's own.")]
        [VisibleCondition(nameof(UseSubSource), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(10000)]
        public int SubSourceDailyLimit { get; set; } = 300;

        [DisplayName("SubSource requests a minute")]
        [Description("SubTools waits rather than go over this many requests (searches, pages and downloads) in any minute. 0 = no limit of SubTools' own. SubSource allows 60; the default 55 leaves a little room.")]
        [VisibleCondition(nameof(UseSubSource), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(10000)]
        public int SubSourceRequestsPerMinute { get; set; } = 55;

        [DisplayName("SubSource requests an hour")]
        [Description("Once this many requests were made in the past hour, this source sits out the run until the hour allows more; the other sources carry on, and the videos it missed wait for the next run. 0 = no limit of SubTools' own. SubSource allows 1,800; the default 1,700 leaves a little room.")]
        [VisibleCondition(nameof(UseSubSource), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(100000)]
        public int SubSourceRequestsPerHour { get; set; } = 1700;

        // ---- Matching

        [DisplayName("Languages to find")]
        [Description("A video gets a subtitle in each ticked language it has no text subtitle in.")]
        [EditMultilSelect]
        [SelectItemsSource("Languages")]
        public string WantedLanguages { get; set; } = "eng";

        [DisplayName("A text subtitle with no language counts for every language")]
        [Description("Such a subtitle is nearly always the film's own language, so the video is left alone.")]
        public bool UntaggedCounts { get; set; } = true;

        [DisplayName("A picture subtitle (PGS, DVD) counts too")]
        [Description("Off: a video with only a picture subtitle in the language still gets a text one.")]
        public bool PictureSubtitlesCount { get; set; }

        [DisplayName("Hash matches only")]
        [Description("Only download subtitles made for the exact file. Off: also ones found by IMDB/TMDB id and release name, checked against the speech.")]
        public bool HashOnly { get; set; }

        [DisplayName("Allow SDH subtitles")]
        [Description("Subtitles for the deaf and hard of hearing are taken when there is no regular one as good.")]
        public bool AllowHearingImpaired { get; set; } = true;

        [DisplayName("Allow machine-translated subtitles")]
        [Description("Off: subtitles marked as machine- or AI-translated are never downloaded.")]
        public bool AllowMachineTranslated { get; set; }

        [DisplayName("Downloads to try per video in one run")]
        [Description("When a download fails the checks, the next best is tried, up to this many. Each one comes off the daily limit.")]
        [MinValue(1)]
        [MaxValue(10)]
        public int DownloadsPerVideo { get; set; } = 10;

        [DisplayName("Check the timing against the video's speech")]
        [Description("Reads the video's audio (a minute or two per video) and checks the lines fall on speech. Off: only the language and length are checked.")]
        public bool CheckTiming { get; set; } = true;

        [DisplayName("Timing tolerance (milliseconds)")]
        [Description("A subtitle off by less than this is kept as it is; one off by more, by the same amount all the way through, is moved.")]
        [VisibleCondition(nameof(CheckTiming), SimpleCondition.IsTrue)]
        [MinValue(100)]
        [MaxValue(2000)]
        public int TimingToleranceMs { get; set; } = 300;

        [DisplayName("When the timing can't be measured")]
        [Description("Music, very little speech or too few lines give no clear answer.")]
        [VisibleCondition(nameof(CheckTiming), SimpleCondition.IsTrue)]
        public UnsureTiming UnsureTiming { get; set; } = UnsureTiming.KeepHashMatches;

        [DisplayName("Remove ads from downloaded subtitles")]
        [Description("Takes lines like \"Support us and become VIP member\" out before a subtitle is saved. It goes by the \"Text to remove\" list on the Subtitle files tab.")]
        public bool RemoveAds { get; set; } = true;

        // ---- Order and quota

        [DisplayName("Which first")]
        [Description("With about 20 downloads a day, the order decides which videos get a subtitle first.")]
        public OrderGroup OrderGroup { get; set; } = OrderGroup.Mixed;

        [DisplayName("In this order")]
        [Description("Within movies, within TV, or within each library.")]
        public OrderWithin OrderWithin { get; set; } = OrderWithin.NewestAdded;

        [DisplayName("Next episodes of shows being watched go first")]
        [Description("The 3 episodes after the last one somebody watched in the past 30 days, in each show.")]
        public bool NextUpFirst { get; set; }

        [DisplayName("Daily limit of Emby's account")]
        [Description("OpenSubtitles gives a free account 20 downloads a day. SubRemover's and AudioRemover's hash downloads count towards it. 0 = no limit.")]
        [MinValue(0)]
        [MaxValue(10000)]
        public int EmbyDailyLimit { get; set; } = 20;

        [DisplayName("Emby's searches and downloads a minute")]
        [Description("SubTools waits rather than ask Emby's downloaders more than this many times (searches and downloads) in any minute. 0 = no limit of SubTools' own.")]
        [VisibleCondition(nameof(UseEmbyAccount), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(10000)]
        public int EmbyRequestsPerMinute { get; set; } = 0;

        [DisplayName("Emby's searches and downloads an hour")]
        [Description("Once Emby's downloaders were asked this many times in the past hour, they sit out the run until the hour allows more; the other sources carry on. 0 = no limit of SubTools' own.")]
        [VisibleCondition(nameof(UseEmbyAccount), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(100000)]
        public int EmbyRequestsPerHour { get; set; } = 0;

        [DisplayName("Downloads to leave unused on Emby's account")]
        [Description("Kept back for subtitles you search for by hand in Emby.")]
        [MinValue(0)]
        [MaxValue(10000)]
        public int EmbyLeaveUnused { get; set; } = 5;

        [DisplayName("Start this many minutes before the limit resets")]
        [Description("The limit resets at midnight UTC. 60 = the run starts at 23:00 UTC.")]
        [VisibleCondition(nameof(AutoStart), SimpleCondition.IsTrue)]
        [MinValue(5)]
        [MaxValue(720)]
        public int MinutesBeforeReset { get; set; } = 60;

        [DisplayName("Time the start by the own account's reset instead")]
        [Description("Only matters if OpenSubtitles reports a reset time for the own account other than midnight UTC.")]
        [VisibleCondition(nameof(AutoStart), SimpleCondition.IsTrue)]
        public bool FollowOwnReset { get; set; }

        // ---- Errors

        [DisplayName("Stop trying a video after this many failed runs")]
        [Description("A video whose downloads all failed the checks (or were downloaded and couldn't be saved) this many runs in a row is skipped until you retry it or its file changes. 0 = never stop.")]
        [MinValue(0)]
        [MaxValue(99)]
        public int MaxFailedRuns { get; set; } = 2;

        [DisplayName("Try skipped videos again when no other video needs a download")]
        [Description("When a run has been through every video and still has downloads left for the day, it tries the videos skipped below again. A subtitle that failed the checks before is never downloaded again, so each try uses ones not tried yet.")]
        public bool RetryErrorsWhenDone { get; set; }

        [DisplayName("...downloads to try for each of them")]
        [Description("Each one comes off the daily limit.")]
        [VisibleCondition(nameof(RetryErrorsWhenDone), SimpleCondition.IsTrue)]
        [MinValue(1)]
        [MaxValue(99)]
        public int RetryErrorDownloads { get; set; } = 2;

        [DisplayName("Try every video on this list again after SubTools updates")]
        [Description("The first run on a new SubTools version forgets the list below, since the new version may choose or check subtitles better. A subtitle that failed the checks before is never downloaded again.")]
        public bool RetryAfterUpdate { get; set; } = true;

        [DisplayName("Ask again after this many days when nothing was on offer")]
        [Description("New subtitles get uploaded all the time. 0 = never ask again (until you retry it).")]
        [MinValue(0)]
        [MaxValue(3650)]
        public int RetryNothingDays { get; set; } = 30;

        public IEnumerable<string> WantedLanguageList() =>
            (WantedLanguages ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Languages.Normalize(l.Trim())).Where(l => l != "und").Distinct();

        public bool OwnAccountReady => UseOwnAccount && OpenSubtitlesSource.IsSetUp(OwnApiKey, OwnUserName, OwnPassword);

        /// <summary>At least one source can be used: Emby's downloaders, or one of SubTools' own that is set up.</summary>
        public bool AnySourceReady => UseEmbyAccount || OwnAccountReady || SubDlReady || SubSourceReady;

        public bool SubDlReady => UseSubDl && SubDlSource.IsSetUp(SubDlApiKey);

        public bool SubSourceReady => UseSubSource && SubSourceSource.IsSetUp(SubSourceApiKey);
    }
}
