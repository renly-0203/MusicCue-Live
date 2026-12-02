using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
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
    [DefaultValue(false)] public bool SessionOnly { get; set; }

    internal bool Matches(TrackIdentity other)
    {
        if (SessionOnly) return other != null && SameField(App, other.App);
        return MatchesSong(other) && (SameField(Album, other.Album) ||
            string.IsNullOrWhiteSpace(Album) || string.IsNullOrWhiteSpace(other.Album));
    }

    internal bool MatchesExactly(TrackIdentity other)
    {
        if (SessionOnly) return other != null && other.SessionOnly && SameField(App, other.App);
        return MatchesSong(other) && SameField(Album, other.Album);
    }

    private bool MatchesSong(TrackIdentity other)
    {
        return other != null && !other.SessionOnly && SameField(App, other.App) && SameField(Title, other.Title) && SameField(Artist, other.Artist);
    }

    internal static bool SameField(string first, string second)
    {
        return string.Equals((first ?? "").Trim(), (second ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    }

    internal string SongLabel { get { return Title + (string.IsNullOrEmpty(Artist) ? "" : "  /  " + Artist); } }
}

public enum CueTrigger { Toggle, Retrigger, Hold }

public sealed class Cue
{
    public string Name { get; set; }
    [DefaultValue(false)] public bool Loop { get; set; }
    public TrackIdentity Track { get; set; }
    public string LocalFile { get; set; }
    public bool FollowPlayerPosition { get; set; }
    public long StartMilliseconds { get; set; }
    public long? StopMilliseconds { get; set; }
    public uint Modifiers { get; set; }
    public uint Key { get; set; }
    public CueTrigger Trigger { get; set; }
    public int VolumePercent { get; set; }
    public int FadeInMs { get; set; }
    public int FadeOutMs { get; set; }
    public bool Overlay { get; set; }

    public Cue() { VolumePercent = 100; FadeInMs = FadeOutMs = 80; }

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

internal sealed class TrackState
{
    internal Session Session;
    internal TrackIdentity Identity;
    internal bool CanSeek;
    internal bool CanPlay;
    internal bool CanControl { get { return CanPlay && !string.IsNullOrWhiteSpace(Identity.Title); } }
    internal bool CanStart { get { return CanSeek && CanControl; } }

    public override string ToString()
    {
        string app = PlayerNames.Friendly(Identity.App);
        string capability = !CanControl ? "无法控制" : (CanSeek ? "支持指定起点" : "可直接播放");
        if (Identity.SessionOnly) return app + "  ·  未读取到歌名  ·  " + capability;
        return (string.IsNullOrEmpty(Identity.Title) ? "未读取到歌名" : Identity.SongLabel) + "  ·  " + app + "  ·  " + capability;
    }
}

internal static class PlayerNames
{
    internal static string Friendly(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "未知播放器";
        string value = name.Trim().Replace('\r', ' ').Replace('\n', ' ');
        int slash = Math.Max(value.LastIndexOf('\\'), value.LastIndexOf('/'));
        if (slash >= 0) value = value.Substring(slash + 1);
        string app = value;
        int separator = app.IndexOf('_');
        if (separator >= 0) app = app.Substring(0, separator);
        if (app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) app = app.Substring(0, app.Length - 4);
        switch (app.ToLowerInvariant())
        {
            case "cloudmusic": case "netease.cloudmusic": return "网易云音乐";
            case "qqmusic": case "tencent.qqmusic": return "QQ音乐";
            case "kugou": case "kugoo": return "酷狗音乐";
            case "kwmusic": case "kuwomusic": return "酷我音乐";
            case "msedge": return "Microsoft Edge";
            case "chrome": return "Google Chrome";
            case "firefox": return "Firefox";
            case "spotify": return "Spotify";
            default: return value;
        }
    }
}

internal sealed class PlayerScanResult
{
    internal readonly List<TrackState> Tracks;
    internal readonly string Feedback;
    internal readonly bool Error;

    internal PlayerScanResult(List<TrackState> tracks, string feedback, bool error = false)
    { Tracks = tracks; Feedback = feedback; Error = error; }
}

internal sealed class SystemMedia
{
    private readonly GlobalSystemMediaTransportControlsSessionManager manager;

    internal SystemMedia(GlobalSystemMediaTransportControlsSessionManager manager) { this.manager = manager; }

    internal async Task<List<TrackState>> ReadTracks(string app = null)
    {
        var result = new List<TrackState>();
        var sessions = new List<Session>();
        Session current = null;
        Exception scanFailure = null;
        try { sessions.AddRange(manager.GetSessions()); }
        catch (Exception error) { scanFailure = error; }
        try { current = manager.GetCurrentSession(); }
        catch (Exception error) { if (scanFailure == null) scanFailure = error; }
        if (sessions.Count == 0 && current == null && scanFailure != null)
            throw new CueException("无法读取 Windows 媒体会话，请稍后刷新。", scanFailure);

        foreach (var session in new HashSet<Session>(sessions))
        {
            var track = await ReadTrack(session, app);
            if (track != null) result.Add(track);
        }
        if (current != null && !result.Exists(track => Equals(current, track.Session)))
        {
            var track = await ReadTrack(current, app);
            if (track != null && !result.Exists(listed => AlreadyListed(listed, track))) result.Add(track);
        }
        return result;
    }

    private static async Task<TrackState> ReadTrack(Session session, string app)
    {
        string source;
        try
        {
            source = session.SourceAppUserModelId;
            if (string.IsNullOrWhiteSpace(source) || (app != null && !TrackIdentity.SameField(app, source))) return null;
        }
        catch (Exception) { return null; }

        bool canSeek = false, canPlay = false;
        try
        {
            var info = session.GetPlaybackInfo();
            var flags = info == null ? null : info.Controls;
            canSeek = flags != null && flags.IsPlaybackPositionEnabled;
            canPlay = flags != null && (flags.IsPlayEnabled || info.PlaybackStatus == Playback.Playing);
        }
        catch (Exception) { /* A readable title can still be shown if controls are temporarily unavailable. */ }

        TrackIdentity identity = null;
        try { identity = await ReadIdentity(session, source); }
        catch (Exception) { /* A session can provide controls before publishing metadata. */ }
        if (identity == null || string.IsNullOrWhiteSpace(identity.Title))
        {
            if (!canPlay) return null;
            identity = new TrackIdentity { App = source, Title = PlayerNames.Friendly(source), SessionOnly = true };
            canSeek = false;
        }
        return new TrackState { Identity = identity, Session = session, CanSeek = canSeek, CanPlay = canPlay };
    }

    private static bool AlreadyListed(TrackState listed, TrackState current)
    {
        if (!TrackIdentity.SameField(listed.Identity.App, current.Identity.App)) return false;
        // Windows can return a different wrapper for the current session. A missing title alone
        // cannot establish an extra same-app session. Preserve every entry from GetSessions.
        if (listed.Identity.SessionOnly || current.Identity.SessionOnly) return true;
        return listed.Identity.Matches(current.Identity);
    }

    internal static async Task<TrackIdentity> ReadIdentity(Session session, string app = null)
    {
        var props = await session.TryGetMediaPropertiesAsync().AsTask();
        return new TrackIdentity { App = app ?? session.SourceAppUserModelId ?? "", Title = props == null ? "" : props.Title ?? "",
            Artist = props == null ? "" : props.Artist ?? "", Album = props == null ? "" : props.AlbumTitle ?? "" };
    }

    private static async Task<bool> MatchesSession(TrackIdentity identity, Session session)
    {
        if (!TrackIdentity.SameField(identity.App, session.SourceAppUserModelId)) return false;
        return identity.SessionOnly || identity.Matches(await ReadIdentity(session));
    }

    internal async Task<TrackState> Resolve(TrackIdentity track)
    {
        var target = await FindTrack(track);
        if (target == null) throw new CueException("找不到已绑定的歌曲。请在播放器中打开「" + track.SongLabel + "」。");
        return target;
    }

    internal async Task<TrackState> FindTrack(TrackIdentity track)
    {
        return SelectTrack(track, await ReadTracks(track.App));
    }

    internal static TrackState SelectTrack(TrackIdentity track, List<TrackState> items)
    {
        var matches = track.SessionOnly ? items.FindAll(t => track.Matches(t.Identity)) : items.FindAll(t => track.MatchesExactly(t.Identity));
        if (matches.Count == 0) matches = items.FindAll(t => track.Matches(t.Identity));
        if (matches.Count > 1) throw new CueException("检测到多个同名播放会话，请关闭多余的标签页或播放器窗口。");
        return matches.Count == 1 ? matches[0] : null;
    }

    internal async Task<bool> PauseCurrentIfPlaying(string app)
    {
        if (string.IsNullOrWhiteSpace(app)) return false;
        var session = manager.GetCurrentSession();
        if (session == null || !TrackIdentity.SameField(app, session.SourceAppUserModelId))
        {
            Session match = null;
            foreach (var candidate in manager.GetSessions())
            {
                if (!TrackIdentity.SameField(app, candidate.SourceAppUserModelId) || !HasPauseControl(candidate)) continue;
                if (match != null) return false;
                match = candidate;
            }
            session = match;
        }
        if (session == null || !HasPauseControl(session)) return false;
        var identity = await ReadIdentity(session);
        return await PauseIfPlaying(identity, session);
    }

    private static bool HasPauseControl(Session session)
    {
        var info = session.GetPlaybackInfo();
        return info != null && info.Controls != null && info.Controls.IsPauseEnabled &&
            (info.PlaybackStatus == Playback.Playing || info.PlaybackStatus == Playback.Changing);
    }

    internal static async Task<bool> PauseIfPlaying(TrackIdentity identity, Session session)
    {
        if (!await MatchesSession(identity, session)) return false;
        var info = session.GetPlaybackInfo();
        if (info == null || (info.PlaybackStatus != Playback.Playing && info.PlaybackStatus != Playback.Changing)) return false;
        if (!await session.TryPauseAsync().AsTask()) throw new CueException("播放器拒绝停止当前片段。");
        var wait = Stopwatch.StartNew();
        while (wait.ElapsedMilliseconds < 950)
        {
            info = session.GetPlaybackInfo();
            if (info == null || (info.PlaybackStatus != Playback.Playing && info.PlaybackStatus != Playback.Changing)) return true;
            await Task.Delay(25);
        }
        throw new CueException("已请求停止，但播放器尚未确认。");
    }

    internal async Task<ExternalPlayback> Restart(Cue cue, TrackState target = null)
    {
        if (target == null) target = await Resolve(cue.Track);
        var session = target.Session;
        if (!await MatchesSession(cue.Track, session)) throw new CueException("播放器已切换歌曲，请重新触发。");
        if (!target.CanControl) throw new CueException("当前播放器没有开放 Windows 播放控制。");
        if (cue.FollowPlayerPosition)
        {
            await PlayCurrentPosition(session);
            return new ExternalPlayback(session, null);
        }
        if (!target.CanStart) throw new CueException("当前播放器无法定位指定起点。请编辑绑定，选择「直接播放」。");
        var info = session.GetPlaybackInfo();
        var timeline = session.GetTimelineProperties();
        long limit = (long)(timeline.MaxSeekTime > timeline.MinSeekTime ? timeline.MaxSeekTime.TotalMilliseconds : timeline.EndTime.TotalMilliseconds);
        if (cue.StartMilliseconds < timeline.MinSeekTime.TotalMilliseconds || (limit > 0 && cue.StartMilliseconds >= limit))
            throw new CueException("起点超出播放器公布的可跳转范围。");
        if (limit > 0 && cue.StopMilliseconds > limit) throw new CueException("结束时间超过歌曲的可播放范围。");
        if (info != null && info.Controls != null && info.PlaybackStatus == Playback.Playing && info.Controls.IsPauseEnabled && info.Controls.IsPlayEnabled == false)
        {
            if (await session.TryPauseAsync().AsTask())
            {
                var pausing = Stopwatch.StartNew();
                while (IsPlaying(session.GetPlaybackInfo()) && pausing.ElapsedMilliseconds < 600)
                    await Task.Delay(25);
                info = session.GetPlaybackInfo();
                timeline = session.GetTimelineProperties();
            }
        }
        double positionBeforeSeek = EstimatedPosition(timeline, info);
        var progress = new ExternalProgress(cue.StartMilliseconds, timeline.LastUpdatedTime, timeline.Position, positionBeforeSeek);
        if (!await session.TryChangePlaybackPositionAsync(checked(cue.StartMilliseconds * TimeSpan.TicksPerMillisecond)).AsTask())
            throw new CueException("播放器拒绝跳到指定位置。");
        if (!cue.Track.Matches(await ReadIdentity(session))) throw new CueException("播放器已切换歌曲，请重新触发。");
        info = session.GetPlaybackInfo();
        if (info == null || info.PlaybackStatus != Playback.Playing)
        {
            if (!await session.TryPlayAsync().AsTask()) throw new CueException("播放器拒绝开始播放。");
        }
        var wait = Stopwatch.StartNew();
        while (true)
        {
            var currentInfo = session.GetPlaybackInfo();
            var current = session.GetTimelineProperties();
            double position = progress.Position(current, currentInfo);
            bool reachedEnd = cue.StopMilliseconds.HasValue && position >= cue.StopMilliseconds.Value;
            if (IsPlaying(currentInfo) && (progress.Confirmed || wait.ElapsedMilliseconds >= 1800 || reachedEnd))
            {
                if (!cue.Track.Matches(await ReadIdentity(session))) throw new CueException("播放器已切换歌曲，请重新触发。");
                if (IsPlaying(session.GetPlaybackInfo()))
                    return new ExternalPlayback(session, cue.StopMilliseconds.HasValue ? new EndWatch(cue, session, progress) : null);
            }
            if (wait.ElapsedMilliseconds >= 1800) break;
            await Task.Delay(35);
        }
        throw new CueException("已发出跳转和播放指令，但播放器未确认开始播放。");
    }

    internal static bool IsPlaying(GlobalSystemMediaTransportControlsSessionPlaybackInfo info)
    { return info != null && info.PlaybackStatus == Playback.Playing; }

    private static async Task PlayCurrentPosition(Session session)
    {
        var info = session.GetPlaybackInfo();
        if (info != null && info.PlaybackStatus == Playback.Playing) return;
        if (!await session.TryPlayAsync().AsTask()) throw new CueException("播放器拒绝开始播放。");
        var wait = Stopwatch.StartNew();
        while (wait.ElapsedMilliseconds < 950)
        {
            info = session.GetPlaybackInfo();
            if (info != null && info.PlaybackStatus == Playback.Playing) return;
            await Task.Delay(25);
        }
        throw new CueException("已发送播放命令，播放器尚未确认。");
    }

    internal static double EstimatedPosition(GlobalSystemMediaTransportControlsSessionTimelineProperties timeline,
                                              GlobalSystemMediaTransportControlsSessionPlaybackInfo info)
    {
        // Windows supplies a position and its timestamp. A playing session may publish only on state changes.
        double position = timeline.Position.TotalMilliseconds;
        if (info != null && info.PlaybackStatus == Playback.Playing && timeline.LastUpdatedTime.Year >= 2000)
        {
            double elapsed = (DateTimeOffset.UtcNow - timeline.LastUpdatedTime).TotalMilliseconds;
            double rate = info.PlaybackRate ?? 1.0;
            if (elapsed > 0 && rate > 0 && rate <= 4) position += elapsed * rate;
        }
        return position;
    }
}

internal sealed class ExternalPlayback
{
    internal readonly Session Session;
    internal readonly EndWatch Watch;
    internal ExternalPlayback(Session session, EndWatch watch) { Session = session; Watch = watch; }
}

internal sealed class ExternalProgress
{
    private readonly long start;
    private readonly DateTimeOffset previousUpdate;
    private readonly TimeSpan previousPosition;
    private readonly bool alreadyNearStart;
    private readonly Stopwatch playing = new Stopwatch();
    internal bool Confirmed { get; private set; }

    internal ExternalProgress(long start, DateTimeOffset previousUpdate, TimeSpan previousPosition, double positionBeforeSeek)
    {
        this.start = start;
        this.previousUpdate = previousUpdate;
        this.previousPosition = previousPosition;
        alreadyNearStart = Math.Abs(positionBeforeSeek - start) <= 150;
    }

    internal double Position(GlobalSystemMediaTransportControlsSessionTimelineProperties timeline,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo info)
    {
        if (SystemMedia.IsPlaying(info)) playing.Start();
        else playing.Stop();
        double rate = info == null ? 1.0 : info.PlaybackRate ?? 1.0;
        if (rate <= 0 || rate > 4 || double.IsNaN(rate)) rate = 1.0;
        double elapsed = playing.Elapsed.TotalMilliseconds * rate;
        if (timeline == null) return start + elapsed;
        double estimated = SystemMedia.EstimatedPosition(timeline, info);
        bool changed = timeline.LastUpdatedTime > previousUpdate || timeline.Position != previousPosition;
        if (!Confirmed && SystemMedia.IsPlaying(info) && (changed || alreadyNearStart) &&
            estimated >= start - 300 && estimated <= start + elapsed + 600) Confirmed = true;
        // Some players acknowledge a seek without publishing the new position. Until they do,
        // count from the requested start and do not use the stale pre-seek position to stop the cue.
        return Confirmed ? estimated : start + elapsed;
    }
}

internal sealed class EndWatch
{
    private readonly Cue cue;
    private readonly Session session;
    private readonly ExternalProgress progress;
    internal EndWatch(Cue cue, Session session, ExternalProgress progress) { this.cue = cue; this.session = session; this.progress = progress; }

    internal async Task<bool> CheckAndPause()
    {
        var info = session.GetPlaybackInfo();
        var timeline = SystemMedia.IsPlaying(info) ? session.GetTimelineProperties() : null;
        double position = progress.Position(timeline, info);
        if (!SystemMedia.IsPlaying(info) || position < cue.StopMilliseconds.GetValueOrDefault()) return false;
        if (!cue.Track.Matches(await SystemMedia.ReadIdentity(session)))
            throw new CueException("歌曲已切换，已结束本次片段监测。");
        return await SystemMedia.PauseIfPlaying(cue.Track, session);
    }
}
