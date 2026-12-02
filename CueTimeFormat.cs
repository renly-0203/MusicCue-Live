using System;

internal static class CueTimeFormat
{
    internal static string Format(long milliseconds)
    {
        var t = TimeSpan.FromMilliseconds(milliseconds);
        string prefix = t.TotalHours >= 1 ? ((int)t.TotalHours).ToString() + ":" : "";
        string suffix = t.Milliseconds == 0 ? "" : "." + t.Milliseconds.ToString("000").TrimEnd('0');
        return prefix + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") + suffix;
    }
}
