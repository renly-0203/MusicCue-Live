using System;
using System.Collections.Generic;
using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

internal sealed class AudioOutputSession
{
    internal uint ProcessId;
    internal string ProcessName;
    internal int OutputNumber;
}

internal static class CoreAudioProbe
{
    internal static List<AudioOutputSession> ReadActive(out int failures, bool defaultOnly = false, uint excludedProcess = 0)
    {
        var result = new List<AudioOutputSession>();
        failures = 0;
        using (var enumerator = new MMDeviceEnumerator())
        {
            if (defaultOnly)
            {
                if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return result;
                using (var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                    ReadDevice(device, 1, excludedProcess, true, result, ref failures);
            }
            else
            {
                int outputNumber = 0;
                foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                    using (device) ReadDevice(device, ++outputNumber, excludedProcess, false, result, ref failures);
            }
        }
        result.Sort((left, right) => string.Compare(left.ProcessName, right.ProcessName, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    private static void ReadDevice(MMDevice device, int outputNumber, uint excludedProcess, bool useDisplayName,
        List<AudioOutputSession> result, ref int failures)
    {
        try
        {
            var sessions = device.AudioSessionManager.Sessions;
            int count = sessions.Count;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    using (var session = sessions[i])
                    {
                        if (session.State != AudioSessionState.AudioSessionStateActive || session.IsSystemSoundsSession) continue;
                        uint processId = session.GetProcessID;
                        if (excludedProcess != 0 && processId == excludedProcess) continue;
                        string processName = ReadProcessName(processId);
                        if (processName == null && useDisplayName)
                        {
                            try { processName = session.DisplayName; }
                            catch (Exception) { /* Some sessions provide no display name. */ }
                        }
                        result.Add(new AudioOutputSession {
                            ProcessId = processId,
                            ProcessName = string.IsNullOrWhiteSpace(processName) ? "进程名不可用" : processName.Trim(),
                            OutputNumber = outputNumber
                        });
                    }
                }
                catch (Exception) { failures++; }
            }
        }
        catch (Exception) { failures++; }
    }

    private static string ReadProcessName(uint processId)
    {
        if (processId != 0 && processId <= Int32.MaxValue)
        {
            try
            {
                using (var process = Process.GetProcessById((int)processId))
                    return process.ProcessName.Replace('\r', ' ').Replace('\n', ' ');
            }
            catch (Exception) { /* The process may have exited or may not be readable. */ }
        }
        return null;
    }
}
