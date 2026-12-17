using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class GroupAndOrderTests
{
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    private static int passed;
    private static int failed;

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string root = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "MusicCueGroupTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            TestPreferencesGroupNormalizationAndCopy(root);
            TestCueGroupBackwardCompatibleXml(root);
            TestWindowGroupingAndOrderingFlow(root);
            TestCueEditorGroupSelection(root);
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("UNHANDLED: " + ex);
        }
        Console.WriteLine("GroupAndOrderTests: " + passed + " passed, " + failed + " failed.");
        return failed == 0 ? 0 : 1;
    }

    private static void Check(bool condition, string label)
    {
        if (condition) { passed++; Console.WriteLine("PASS: " + label); }
        else { failed++; Console.WriteLine("FAIL: " + label); }
    }

    private static string WriteSilentWav(string path)
    {
        using (var writer = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(44100, 16, 1)))
        {
            byte[] zeros = new byte[44100 * 2 / 4];
            writer.Write(zeros, 0, zeros.Length);
        }
        return path;
    }

    private static void PumpTask(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            System.Threading.Thread.Sleep(10);
        }
        task.GetAwaiter().GetResult();
    }

    private static void TestPreferencesGroupNormalizationAndCopy(string root)
    {
        string dir = Path.Combine(root, "prefs");
        Directory.CreateDirectory(dir);
        var prefs = new AppPreferences
        {
            Groups = new List<string> { "  开场BGM ", "全部声音", "未分组", "整活音效", "开场bgm", "", "   " }
        };
        prefs.Normalize();
        Check(prefs.Groups.Count == 2 && prefs.Groups[0] == "开场BGM" && prefs.Groups[1] == "整活音效",
            "AppPreferences.Normalize trims, drops reserved/empty, and deduplicates case-insensitively");

        var copy = prefs.Copy();
        copy.Groups.Add("测试临时");
        Check(prefs.Groups.Count == 2 && copy.Groups.Count == 3,
            "AppPreferences.Copy clones Groups list independently");

        prefs.Save(dir);
        var loaded = AppPreferences.Load(dir);
        Check(loaded.Groups.SequenceEqual(new[] { "开场BGM", "整活音效" }),
            "AppPreferences persists and reloads Groups order cleanly");
    }

    private static void TestCueGroupBackwardCompatibleXml(string root)
    {
        string dir = Path.Combine(root, "legacy-xml");
        Directory.CreateDirectory(dir);
        string wav = WriteSilentWav(Path.Combine(dir, "legacy.wav"));
        string legacyXml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><ArrayOfCue><Cue><Name>Legacy</Name><LocalFile>" +
            System.Security.SecurityElement.Escape(wav) +
            "</LocalFile><StartMilliseconds>0</StartMilliseconds><Modifiers>3</Modifiers><Key>119</Key><Trigger>Toggle</Trigger><VolumePercent>100</VolumePercent><FadeInMs>80</FadeInMs><FadeOutMs>80</FadeOutMs><Overlay>false</Overlay></Cue></ArrayOfCue>";
        File.WriteAllText(Path.Combine(dir, "MusicCue.bindings.xml"), legacyXml);
        var store = new CueStore(dir);
        var loaded = store.Load();
        Check(loaded.Count == 1 && string.IsNullOrEmpty(loaded[0].Group),
            "Legacy MusicCue.bindings.xml without <Group> loads cleanly as ungrouped");

        loaded[0].Group = "游戏BGM";
        store.Save(loaded);
        var reloaded = store.Load();
        Check(reloaded.Count == 1 && reloaded[0].Group == "游戏BGM",
            "Cue.Group round-trips cleanly through CueStore XML");
    }

    private static void TestWindowGroupingAndOrderingFlow(string root)
    {
        string dir = Path.Combine(root, "window-flow");
        Directory.CreateDirectory(dir);
        string wavA = WriteSilentWav(Path.Combine(dir, "a.wav"));
        string wavB = WriteSilentWav(Path.Combine(dir, "b.wav"));
        string wavC = WriteSilentWav(Path.Combine(dir, "c.wav"));

        using (var window = new CueWindow(dir, true))
        {
            window.Show();
            Application.DoEvents();

            var freeKeys = new List<uint>();
            for (uint candidate = 135; candidate >= 112 && freeKeys.Count < 3; candidate--)
            {
                if (!RegisterHotKey(window.Handle, 0xBFF0, 7, candidate)) continue;
                UnregisterHotKey(window.Handle, 0xBFF0);
                freeKeys.Add(candidate);
            }
            Check(freeKeys.Count == 3, "Found 3 available test hotkey chords");

            var tA = window.Commit(new Cue { Name = "AudioA", LocalFile = wavA, Modifiers = 7, Key = freeKeys[0] }, 0);
            PumpTask(tA);
            int idA = tA.Result;

            var tB = window.Commit(new Cue { Name = "AudioB", LocalFile = wavB, Modifiers = 7, Key = freeKeys[1] }, 0);
            PumpTask(tB);
            int idB = tB.Result;

            var tC = window.Commit(new Cue { Name = "AudioC", LocalFile = wavC, Modifiers = 7, Key = freeKeys[2] }, 0);
            PumpTask(tC);
            int idC = tC.Result;

            Check(window.OrderedIdsForTest.SequenceEqual(new[] { idA, idB, idC }),
                "Initial cue order matches insertion order [A, B, C]");

            // Drag C to top (slot 0)
            PumpTask(window.ReorderCue(idC, 0));
            Check(window.OrderedIdsForTest.SequenceEqual(new[] { idC, idA, idB }),
                "ReorderCue moves C to top -> [C, A, B]");

            // Verify persisted XML order
            var persisted = new CueStore(dir).Load().Select(c => c.Name).ToArray();
            Check(persisted.SequenceEqual(new[] { "AudioC", "AudioA", "AudioB" }),
                "Reordered cue list persists exact order to MusicCue.bindings.xml");

            // Create two groups & verify validation
            PumpTask(window.CreateGroup("三角洲"));
            PumpTask(window.CreateGroup("整活音效"));
            Check(window.GroupsForTest.SequenceEqual(new[] { "三角洲", "整活音效" }),
                "CreateGroup adds custom folders in order");

            bool dupRejected = false;
            try { PumpTask(window.CreateGroup("三角洲")); }
            catch (CueException) { dupRejected = true; }
            Check(dupRejected, "CreateGroup rejects duplicate folder names");

            bool reservedRejected = false;
            try { PumpTask(window.CreateGroup("未分组")); }
            catch (CueException) { reservedRejected = true; }
            Check(reservedRejected, "CreateGroup rejects reserved folder names");

            // Reorder custom folders
            PumpTask(window.ReorderGroup("整活音效", 0));
            Check(window.GroupsForTest.SequenceEqual(new[] { "整活音效", "三角洲" }),
                "ReorderGroup moves custom folder to target slot");

            // Drag-move cues into groups
            PumpTask(window.MoveCueToGroup(idA, "三角洲"));
            PumpTask(window.MoveCueToGroup(idB, "整活音效"));

            window.SelectGroup(GroupFilterKind.All);
            Check(window.BindingCount == 3 && window.BindingViewCount == 3,
                "All view shows all 3 cues");

            window.SelectGroup(GroupFilterKind.Ungrouped);
            Check(window.BindingViewCount == 1,
                "Ungrouped view shows only C (1 cue)");

            window.SelectGroup(GroupFilterKind.Custom, "三角洲");
            Check(window.BindingViewCount == 1,
                "Custom folder '三角洲' view shows only A (1 cue)");

            window.SelectGroup(GroupFilterKind.Custom, "整活音效");
            Check(window.BindingViewCount == 1,
                "Custom folder '整活音效' view shows only B (1 cue)");

            // Rename active group '整活音效' -> '直播整活'
            PumpTask(window.RenameGroup("整活音效", "直播整活"));
            Check(window.ActiveGroupKind == GroupFilterKind.Custom && window.ActiveGroupName == "直播整活" && window.BindingViewCount == 1,
                "RenameGroup updates active folder name and keeps cues attached");

            // Delete folder '三角洲' -> A moves to ungrouped, never deleted
            window.SelectGroup(GroupFilterKind.Custom, "三角洲");
            PumpTask(window.DeleteGroup("三角洲"));
            Check(window.BindingCount == 3 && window.ActiveGroupKind == GroupFilterKind.All && !window.GroupsForTest.Contains("三角洲"),
                "DeleteGroup removes folder, keeps all 3 cues, and falls back to All view");

            window.SelectGroup(GroupFilterKind.Ungrouped);
            Check(window.BindingViewCount == 2,
                "Deleted folder's cue A is now in Ungrouped alongside C (2 cues)");

            window.ExitApplication();
        }

        // Re-open window on same directory (non-test restore) to verify persistence across restarts
        using (var restored = new CueWindow(dir, false))
        {
            restored.Show();
            Application.DoEvents();
            Check(restored.BindingCount == 3,
                "Restart restores all 3 cues");
            Check(restored.GroupsForTest.SequenceEqual(new[] { "直播整活" }),
                "Restart restores persisted custom folder list");
            var savedOrder = new CueStore(dir).Load().Select(c => c.Name).ToArray();
            Check(savedOrder.SequenceEqual(new[] { "AudioC", "AudioA", "AudioB" }),
                "Restart preserves exact cue order [C, A, B]");
            restored.SelectGroup(GroupFilterKind.Custom, "直播整活");
            Check(restored.BindingViewCount == 1,
                "Restart preserves cue B's membership in '直播整活'");
            restored.ExitApplication();
        }
    }

    private static void TestCueEditorGroupSelection(string root)
    {
        string dir = Path.Combine(root, "editor");
        Directory.CreateDirectory(dir);
        string wav = WriteSilentWav(Path.Combine(dir, "sample.wav"));
        using (var editor = new CueEditor(null, 119, wav, "Sample", null, new[] { "开场BGM", "整活音效" }, "整活音效"))
        {
            editor.Show();
            Application.DoEvents();
            var select = FindControl<StudioSelect>(editor, c => c.AccessibleName == "所属分组");
            Check(select != null && select.Items.Count == 3 && (string)select.SelectedItem == "整活音效",
                "CueEditor shows '所属分组' selector with Ungrouped + custom groups and pre-selects active folder");
            editor.Close();
        }
    }

    private static T FindControl<T>(Control root, Func<T, bool> predicate) where T : Control
    {
        foreach (Control child in root.Controls)
        {
            var match = child as T;
            if (match != null && predicate(match)) return match;
            var nested = FindControl(child, predicate);
            if (nested != null) return nested;
        }
        return null;
    }
}
