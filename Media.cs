using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Playback = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

public sealed class TrackIdentity
{
    public string App { get; set; }
    public string Title { get; set; }
    public string Artist { get; set; }
    public string Album { get; set; }

    internal bool Matches(TrackIdentity other)
    {
        return MatchesSong(other) && (SameField(Album, other.Album) ||
            string.IsNullOrWhiteSpace(Album) || string.IsNullOrWhiteSpace(other.Album));
    }

    private bool MatchesSong(TrackIdentity other)
    {
        return other != null && SameField(App, other.App) && SameField(Title, other.Title) && SameField(Artist, other.Artist);
    }

    internal static bool SameField(string first, string second)
    {
        return string.Equals((first ?? "").Trim(), (second ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    }

}

public enum CueTrigger { Toggle, Retrigger, Hold }

public sealed class Cue
{
    public string Name { get; set; }
    [DefaultValue("")] public string Group { get; set; }
    [DefaultValue(false)] public bool Loop { get; set; }
    public string LocalFile { get; set; }
    public long StartMilliseconds { get; set; }
    public long? StopMilliseconds { get; set; }
    public uint Modifiers { get; set; }
    public uint Key { get; set; }
    public CueTrigger Trigger { get; set; }
    public int VolumePercent { get; set; }
    public int FadeInMs { get; set; }
    public int FadeOutMs { get; set; }
    public bool Overlay { get; set; }

    public Cue() { Group = ""; VolumePercent = 100; FadeInMs = FadeOutMs = 80; }

    internal static long? ParseTime(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string[] parts = text.Replace('：', ':').Replace('．', '.').Split(':');
        string last = parts[parts.Length - 1].Trim();
        if (parts.Length > 3 || !Regex.IsMatch(last, @"^[0-9]+(?:\.[0-9]{1,3})?$")) return null;
        decimal seconds;
        if (!decimal.TryParse(last, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out seconds)) return null;
        if (parts.Length > 1 && seconds >= 60) return null;
        long multiplier = 60;
        for (int i = parts.Length - 2; i >= 0; --i)
        {
            int value;
            if (!int.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value)) return null;
            if (i > 0 && value >= 60) return null;
            seconds += (long)value * multiplier;
            multiplier *= 60;
        }
        return seconds <= 86400 ? (long)(seconds * 1000) : (long?)null;
    }

    internal static string FormatTime(long milliseconds)
    {
        return CueTimeFormat.Format(milliseconds);
    }
}

internal sealed class CueException : Exception
{
    internal CueException(string message) : base(message) { }
    internal CueException(string message, Exception inner) : base(message, inner) { }
}

internal struct ExternalSessionState
{
    internal Playback Status;
    internal bool CanPause, CanPlay, CanToggle;
}

internal interface IExternalSession
{
    object Identity { get; }
    string SourceAppUserModelId { get; }
    ExternalSessionState GetState();
    Task<TrackIdentity> ReadTrack(CancellationToken token);
    Task<bool> Pause(CancellationToken token);
    Task<bool> Play(CancellationToken token);
    Task<bool> Toggle(CancellationToken token);
}

internal sealed class PausedExternalSession
{
    internal readonly IExternalSession Session;
    internal readonly string SourceAppUserModelId;
    internal readonly TrackIdentity Track;

    internal PausedExternalSession(IExternalSession session, string app, TrackIdentity track)
    { Session = session; SourceAppUserModelId = app; Track = track; }

    internal bool Matches(PausedExternalSession other, bool conservative = false)
    {
        if (Equals(Session.Identity, other.Session.Identity)) return true;
        if (!TrackIdentity.SameField(SourceAppUserModelId, other.SourceAppUserModelId)) return false;
        if (Track == null || other.Track == null) return conservative || (Track == null && other.Track == null);
        return Track.Matches(other.Track);
    }
}

internal sealed class SystemMedia
{
    private const int LinkTimeoutMs = 500;
    private readonly GlobalSystemMediaTransportControlsSessionManager manager;
    private readonly Func<IEnumerable<IExternalSession>> linkedSessions;

    internal SystemMedia(GlobalSystemMediaTransportControlsSessionManager manager)
    { this.manager = manager; linkedSessions = AllSessions; }

    internal SystemMedia(Func<IEnumerable<IExternalSession>> linkedSessions)
    { this.linkedSessions = linkedSessions; }

    internal sealed class WindowsSession : IExternalSession
    {
        private readonly Session session;
        internal WindowsSession(Session session) { this.session = session; }
        public object Identity { get { return session; } }
        public string SourceAppUserModelId { get { return session.SourceAppUserModelId; } }
        public ExternalSessionState GetState()
        {
            var info = session.GetPlaybackInfo();
            var controls = info == null ? null : info.Controls;
            return new ExternalSessionState {
                Status = info == null ? Playback.Closed : info.PlaybackStatus,
                CanPause = controls != null && controls.IsPauseEnabled,
                CanPlay = controls != null && controls.IsPlayEnabled,
                CanToggle = controls != null && controls.IsPlayPauseToggleEnabled
            };
        }
        public async Task<TrackIdentity> ReadTrack(CancellationToken token)
        {
            var props = await session.TryGetMediaPropertiesAsync().AsTask(token);
            return props == null ? null : new TrackIdentity {
                App = SourceAppUserModelId, Title = props.Title, Artist = props.Artist, Album = props.AlbumTitle
            };
        }
        public Task<bool> Pause(CancellationToken token) { return session.TryPauseAsync().AsTask(token); }
        public Task<bool> Play(CancellationToken token) { return session.TryPlayAsync().AsTask(token); }
        public Task<bool> Toggle(CancellationToken token) { return session.TryTogglePlayPauseAsync().AsTask(token); }
    }

    private IEnumerable<IExternalSession> AllSessions()
    {
        var result = new List<Session>();
        try { result.AddRange(manager.GetSessions()); } catch (Exception) { }
        try { result.Add(manager.GetCurrentSession()); } catch (Exception) { }
        return result.Where(session => session != null).Select(session => new WindowsSession(session));
    }

    internal async Task<List<PausedExternalSession>> PauseOtherPlayingSessions(Func<bool> canPause = null, CancellationToken budget = default(CancellationToken))
    {
        var paused = new List<PausedExternalSession>();
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(budget))
        {
            timeout.CancelAfter(LinkTimeoutMs);
            try
            {
                var seen = new HashSet<object>();
                var candidates = new List<Task<PausedExternalSession>>();
                using (var metadata = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
                {
                    metadata.CancelAfter(120);
                    foreach (var session in linkedSessions())
                    {
                        if (session != null && seen.Add(session.Identity))
                            candidates.Add(DescribePlaying(session, metadata.Token));
                    }
                    var unique = new List<PausedExternalSession>();
                    foreach (var candidate in (await Task.WhenAll(candidates)).Where(item => item != null).OrderBy(item => item.Track == null))
                    {
                        if (!unique.Any(item => item.Matches(candidate, true))) unique.Add(candidate);
                    }
                    if (timeout.IsCancellationRequested || (canPause != null && !canPause())) return paused;
                    var confirmed = await Task.WhenAll(unique.Select(item => PauseOne(item, timeout.Token)));
                    paused.AddRange(confirmed.Where(item => item != null));
                }
            }
            catch (Exception) { /* SMTC availability must never block a local cue. */ }
        }
        return paused;
    }

    private static async Task<PausedExternalSession> DescribePlaying(IExternalSession session, CancellationToken token)
    {
        try
        {
            var state = session.GetState();
            if (!IsPlayingOrChanging(state.Status)) return null;
            string source = session.SourceAppUserModelId;
            if (string.IsNullOrWhiteSpace(source)) return null;
            TrackIdentity track = null;
            try { track = await AwaitWithin(session.ReadTrack(token), token); }
            catch (Exception) { }
            if (track != null && string.IsNullOrWhiteSpace(track.Title)) track = null;
            return new PausedExternalSession(session, source, track);
        }
        catch (Exception) { return null; }
    }

    private static async Task<PausedExternalSession> PauseOne(PausedExternalSession item, CancellationToken token)
    {
        try
        {
            var state = item.Session.GetState();
            if (token.IsCancellationRequested || !IsPlayingOrChanging(state.Status)) return null;
            bool accepted;
            if (state.CanPause) accepted = await AwaitWithin(item.Session.Pause(token), token);
            else if (state.Status == Playback.Playing && state.CanToggle) accepted = await AwaitWithin(item.Session.Toggle(token), token);
            else return null;
            if (accepted && await WaitForState(item.Session, CanResume, token)) return item;
        }
        catch (Exception) { }
        return null;
    }

    internal async Task<int> ResumePausedSessions(IEnumerable<PausedExternalSession> sessions)
    {
        int resumed = 0;
        foreach (var session in sessions)
            if (await ResumePausedSession(session, null) == true) resumed++;
        return resumed;
    }

    // Null means playback became busy before the command was sent. The queue can retry later.
    internal async Task<bool?> ResumePausedSession(PausedExternalSession item, Func<bool> canResume)
    {
        using (var timeout = new CancellationTokenSource(LinkTimeoutMs))
        {
            try
            {
                if (canResume != null && !canResume()) return null;
                var session = item.Session;
                var state = session.GetState();
                if (!CanResume(state.Status) || !TrackIdentity.SameField(session.SourceAppUserModelId, item.SourceAppUserModelId)) return false;
                if (item.Track != null && !item.Track.Matches(await AwaitWithin(session.ReadTrack(timeout.Token), timeout.Token))) return false;
                if (canResume != null && !canResume()) return null;
                state = session.GetState();
                if (timeout.IsCancellationRequested || !CanResume(state.Status)) return false;
                bool accepted;
                if (state.CanPlay) accepted = await AwaitWithin(session.Play(timeout.Token), timeout.Token);
                else if (state.Status == Playback.Paused && state.CanToggle) accepted = await AwaitWithin(session.Toggle(timeout.Token), timeout.Token);
                else return false;
                return accepted && await WaitForState(session, status => status == Playback.Playing, timeout.Token);
            }
            catch (Exception) { return false; }
        }
    }

    private static async Task<T> AwaitWithin<T>(Task<T> task, CancellationToken token)
    {
        if (task.IsCompleted || !token.CanBeCanceled) return await task;
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (token.Register(() => cancelled.TrySetResult(true)))
        {
            if (await Task.WhenAny(task, cancelled.Task) == task) return await task;
            // Providers can ignore cancellation. Observe any later fault without holding up playback.
            ObserveLateFault(task);
            throw new OperationCanceledException(token);
        }
    }

    private static void ObserveLateFault(Task task)
    {
        task.ContinueWith(completed => GC.KeepAlive(completed.Exception), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static bool IsPlayingOrChanging(Playback status) { return status == Playback.Playing || status == Playback.Changing; }
    private static bool CanResume(Playback status) { return status == Playback.Paused || status == Playback.Stopped; }

    private static async Task<bool> WaitForState(IExternalSession session, Func<Playback, bool> matches, CancellationToken token)
    {
        while (true)
        {
            var state = session.GetState().Status;
            if (matches(state)) return true;
            if (state == Playback.Closed || token.IsCancellationRequested) return false;
            await Task.Delay(20, token);
        }
    }
}
