using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace PipStudio
{
    /// <summary>
    /// Whether the app a PiP shows is playing or paused, for "Hide a PiP while its video is paused". Two ways to tell:
    /// 1. Windows' media controls (the play / pause flyout by the volume): browsers, media players and most music apps say
    ///    there whether they're playing. Their sessions are named by app ("Chrome", "MSEdge", "Spotify.exe"), so they're
    ///    matched to the PiP's program by name.
    /// 2. When no session matches: the app's sound. An app that was making sound and has gone quiet for a few seconds counts
    ///    as paused; one that has never made a sound since the PiP opened (a muted video, a window that isn't media at all)
    ///    is never hidden.
    /// It's checked on a background thread about once a second, and only while the setting is on and a PiP asks.
    /// </summary>
    static class Media
    {
        public enum State { Unknown, Playing, Paused }

        const int PollMs = 800;
        const double QuietSeconds = 4;           // no sound this long (after having sound) = paused

        static readonly object gate = new object();
        static readonly Dictionary<string, State> states = new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, DateTime> lastSound = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static DateTime lastAsked;
        static Thread worker;
        static Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager manager;
        static bool managerFailed;

        /// <summary>The app's last known state (Unknown until it's been checked). Asking keeps the checks running.</summary>
        public static State Of(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return State.Unknown;
            lock (gate)
            {
                wanted.Add(processName);
                lastAsked = DateTime.UtcNow;
                if (worker == null)
                {
                    worker = new Thread(Loop) { IsBackground = true, Name = "media state", Priority = ThreadPriority.BelowNormal };
                    worker.SetApartmentState(ApartmentState.MTA);
                    worker.Start();
                }
                State s;
                return states.TryGetValue(processName, out s) ? s : State.Unknown;
            }
        }

        static void Loop()
        {
            while (true)
            {
                string[] names;
                lock (gate)
                {
                    if ((DateTime.UtcNow - lastAsked).TotalSeconds > 5)     // nobody's asking: stop until someone does
                    {
                        worker = null; wanted.Clear(); states.Clear(); lastSound.Clear();
                        return;
                    }
                    names = wanted.ToArray();
                    wanted.Clear();
                }
                try { Check(names); } catch { }
                Thread.Sleep(PollMs);
            }
        }

        static void Check(string[] names)
        {
            var sessions = Sessions();
            var now = DateTime.UtcNow;
            foreach (var proc in names)
            {
                State st = State.Unknown;
                // 1. Windows' media controls
                var mine = sessions.Where(x => Matches(x.Key, proc)).ToList();
                if (mine.Count > 0) st = mine.Any(x => x.Value == State.Playing) ? State.Playing : State.Paused;
                else
                {
                    // 2. its sound
                    float? peak = Audio.Peak(proc);
                    bool muted = Audio.GetMute(proc) == true;
                    DateTime heard;
                    bool everHeard;
                    lock (gate) everHeard = lastSound.TryGetValue(proc, out heard);
                    if (peak != null && peak.Value > 0.002f) { lock (gate) lastSound[proc] = now; st = State.Playing; }
                    else if (muted || !everHeard) st = State.Unknown;       // can't tell from silence
                    else st = (now - heard).TotalSeconds >= QuietSeconds ? State.Paused : State.Playing;
                }
                lock (gate) states[proc] = st;
            }
        }

        /// <summary>Each media session's app id and whether it's playing.</summary>
        static List<KeyValuePair<string, State>> Sessions()
        {
            var list = new List<KeyValuePair<string, State>>();
            if (managerFailed) return list;
            try
            {
                if (manager == null) manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult();
                foreach (var s in manager.GetSessions())
                {
                    string id = s.SourceAppUserModelId ?? "";
                    var pi = s.GetPlaybackInfo();
                    var status = pi == null ? Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed : pi.PlaybackStatus;
                    State st = status == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing ? State.Playing
                             : status == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused
                               || status == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped ? State.Paused : State.Unknown;
                    if (st != State.Unknown) list.Add(new KeyValuePair<string, State>(id, st));
                }
            }
            catch { managerFailed = manager == null; }                      // e.g. Windows without the media controls
            return list;
        }

        // app ids that aren't simply the program's name
        static readonly Dictionary<string, string[]> knownIds = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "firefox", new[] { "308046B0AF4A39CB", "Firefox" } },
            { "msedge", new[] { "MSEdge" } },
            { "vlc", new[] { "VideoLAN.VLC" } },
            { "Video.UI", new[] { "Microsoft.ZuneVideo" } },
            { "Microsoft.Media.Player", new[] { "Microsoft.ZuneMusic" } },
        };

        /// <summary>Whether a media session's app id ("Chrome", "Spotify.exe", "Microsoft.ZuneVideo_8wekyb3d8bbwe!App")
        /// belongs to the program.</summary>
        public static bool Matches(string appId, string processName)
        {
            if (string.IsNullOrEmpty(appId) || string.IsNullOrEmpty(processName)) return false;
            string id = appId.Trim();
            string[] extra;
            if (knownIds.TryGetValue(processName, out extra) && extra.Any(e => id.IndexOf(e, StringComparison.OrdinalIgnoreCase) >= 0)) return true;
            int bang = id.LastIndexOf('!');
            string tail = bang >= 0 ? id.Substring(bang + 1) : id;          // a packaged app: Family!App
            int slash = Math.Max(tail.LastIndexOf('\\'), tail.LastIndexOf('/'));
            if (slash >= 0) tail = tail.Substring(slash + 1);                // a full path
            if (tail.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) tail = tail.Substring(0, tail.Length - 4);
            if (string.Equals(tail, processName, StringComparison.OrdinalIgnoreCase)) return true;
            string head = bang >= 0 ? id.Substring(0, bang) : "";
            if (head.Length > 0 && head.StartsWith(processName + "_", StringComparison.OrdinalIgnoreCase)) return true;
            return processName.Length >= 4 && tail.IndexOf(processName, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
