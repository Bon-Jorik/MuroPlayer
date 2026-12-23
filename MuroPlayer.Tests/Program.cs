using System.IO;
using System.Windows.Media;
using MuroPlayer.Audio;
using MuroPlayer.Model;
using MuroPlayer.Settings;
using MuroPlayer.Storage;

namespace MuroPlayer.Tests;

internal sealed class FakePlayable : IPlayable, IDisposable
{
    public bool IsPlaying { get; private set; }
    public bool IsPaused { get; private set; }
    public bool IsBusy => IsPlaying || IsFadingOut;
    public bool IsFadingOut { get; private set; }
    public bool IsPausing { get; private set; }
    public bool Loop { get; set; }
    public double Position { get; set; }
    public double Length { get; set; } = 10.0;
    public double StartPosition { get; set; }
    public double EndPosition { get; set; }
    public float Volume { get; set; } = 1f;
    public float Gain { get; set; } = 1f;
    public double Speed { get; set; } = 1.0;

    public int PlayCalls { get; private set; }
    public int LastFadeInMs { get; private set; }
    public int StopCalls { get; private set; }
    public int LastFadeOutMs { get; private set; }
    public int HardStopCalls { get; private set; }
    public bool Disposed { get; private set; }

    public void Play(int fadeInMs)
    {
        PlayCalls++;
        LastFadeInMs = fadeInMs;
        IsPlaying = true;
        IsPaused = false;
        IsFadingOut = false;
        IsPausing = false;
    }

    public void Pause(int fadeOutMs)
    {
        if (fadeOutMs > 0 && IsPlaying)
        {
            IsPausing = true;
            LastFadeOutMs = fadeOutMs;
        }
        else
        {
            IsPlaying = false;
            IsPaused = true;
            IsPausing = false;
        }
    }

    public void Stop(int fadeOutMs)
    {
        StopCalls++;
        LastFadeOutMs = fadeOutMs;
        if (fadeOutMs > 0 && IsPlaying)
        {
            if (IsFadingOut) return;
            IsFadingOut = true;
            IsPausing = false;
        }
        else
        {
            HardStop();
        }
    }

    public void HardStop()
    {
        HardStopCalls++;
        IsPlaying = false;
        IsPaused = false;
        IsFadingOut = false;
        IsPausing = false;
        Position = StartPosition;
    }

    public void CompleteFade()
    {
        if (IsFadingOut) HardStop();
        else if (IsPausing) { IsPlaying = false; IsPaused = true; IsPausing = false; }
    }

    public void Update() { }
    public void Dispose() => Disposed = true;
}

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static void Test(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static int Main()
    {
        Test("MainStream: Play sets volume, gain, speed and fade", () =>
        {
            var stream = new MainStream { DefaultFadeInMs = 150 };
            stream.SetVolume(0.75f);
            stream.SetSpeed(1.25);
            var block = new SoundBlock { Name = "Track", Volume = 1.4 };
            var p = new FakePlayable();

            stream.Play(block, p);
            Assert(p.IsPlaying, "Player should be playing");
            Assert(Math.Abs(p.Volume - 0.75f) < 1e-4, "Volume mismatch");
            Assert(Math.Abs(p.Gain - 1.4f) < 1e-4, "Gain mismatch");
            Assert(Math.Abs(p.Speed - 1.25) < 1e-4, "Speed mismatch");
            Assert(p.LastFadeInMs == 150, "FadeIn mismatch");
            Assert(stream.ActiveCount == 1, "ActiveCount should be 1");
        });

        Test("MainStream: Crossfade moves previous track to fading and counts it", () =>
        {
            var stream = new MainStream { Crossfade = true, DefaultFadeOutMs = 400 };
            var b1 = new SoundBlock { Name = "A" };
            var b2 = new SoundBlock { Name = "B" };
            var p1 = new FakePlayable();
            var p2 = new FakePlayable();

            stream.Play(b1, p1);
            stream.Play(b2, p2);

            Assert(p1.IsFadingOut, "Previous track should be fading out");
            Assert(p2.IsPlaying, "New track should be playing");
            Assert(stream.ActiveCount == 2, "ActiveCount should include fading track");

            // Повторный Stop не должен перезапускать фейд
            stream.Stop();
            int stopsBefore = p2.StopCalls;
            stream.Stop();
            Assert(p2.StopCalls == stopsBefore, "Second Stop during fade should be ignored");

            // Громкость 0 останавливает затухающие
            stream.SetVolume(0f);
            Assert(!p1.IsBusy, "Setting volume to 0 should hard-stop fading players");
        });

        Test("MainStream: Describe clamps EndPosition to Length", () =>
        {
            var stream = new MainStream();
            var block = new SoundBlock { Name = "Trimmed" };
            var p = new FakePlayable { Length = 5.0, StartPosition = 1.0, EndPosition = 12.0, Position = 2.0 };
            stream.Play(block, p);

            var snap = stream.Snapshot();
            Assert(snap.Count == 1, "Expected 1 snapshot");
            Assert(Math.Abs(snap[0].Length - 4.0) < 1e-6, $"Expected clamped length 4.0, got {snap[0].Length}");
            Assert(Math.Abs(snap[0].Position - 1.0) < 1e-6, $"Expected relative pos 1.0, got {snap[0].Position}");
        });

        Test("MultiStream: Loop mode, independent players, HardStopAll disposes", () =>
        {
            var loop = new MultiStream(StreamKind.Loop);
            var b1 = new SoundBlock { Name = "Pad", Volume = 0.8 };
            var b2 = new SoundBlock { Name = "Rain", Volume = 1.2 };
            var p1 = new FakePlayable();
            var p2 = new FakePlayable();

            loop.Play(b1, () => p1);
            loop.Play(b2, () => p2);
            Assert(loop.Count == 2, "Expected 2 playing items");
            Assert(p1.Loop && p2.Loop, "Loop flag must be true for Loop stream");
            Assert(Math.Abs(p1.Gain - 0.8f) < 1e-4 && Math.Abs(p2.Gain - 1.2f) < 1e-4, "Block gains mismatch");

            loop.TogglePause(b1, withFade: false);
            Assert(p1.IsPaused && p2.IsPlaying, "Only b1 should be paused");

            // Stop(block) останавливает с фейдом только указанный блок (Shift+ПКМ / Ctrl+ПКМ)
            loop.Stop(b2);
            Assert(p2.IsFadingOut && !p1.IsFadingOut, "Stop(b2) should only fade out b2");

            loop.HardStopAll();
            Assert(loop.Count == 0, "Expected 0 items after HardStopAll");
            Assert(p1.Disposed && p2.Disposed, "Players must be disposed");
        });

        Test("EditHistory: Undo and Redo across geometry, colors, block, delete, max depth", () =>
        {
            var history = new EditHistory(maxDepth: 3);
            var page = new SoundPage { Name = "P1" };
            var b = new SoundBlock { Name = "Kick", X = 2, Y = 3, Width = 14, Height = 4, Color = "", Volume = 1.0 };
            page.Blocks.Add(b);

            // 1. Geometry
            var oldRect = BlockRect.Of(b);
            b.X = 10;
            history.Geometry(page, [(b, oldRect)]);
            Assert(history.Undo(page) && b.X == 2, "Geometry Undo failed");
            Assert(history.Redo(page) && b.X == 10, "Geometry Redo failed");

            // 2. Block properties including Volume
            history.ChangeBlock(page, b, () => { b.Name = "Snare"; b.Volume = 1.5; b.StartMs = 200; });
            Assert(b.Name == "Snare" && Math.Abs(b.Volume - 1.5) < 1e-6, "ChangeBlock apply failed");
            Assert(history.Undo(page) && b.Name == "Kick" && Math.Abs(b.Volume - 1.0) < 1e-6 && b.StartMs == 0, "ChangeBlock Undo failed");
            Assert(history.Redo(page) && b.Name == "Snare" && Math.Abs(b.Volume - 1.5) < 1e-6 && b.StartMs == 200, "ChangeBlock Redo failed");

            // 3. Delete & Undo & Redo
            history.Delete(page, [b]);
            Assert(page.Blocks.Count == 0, "Delete failed");
            Assert(history.Undo(page) && page.Blocks.Count == 1, "Delete Undo failed");
            Assert(history.Redo(page) && page.Blocks.Count == 0, "Delete Redo failed");

            // 4. MaxDepth (3)
            history.Undo(page); // restore block
            for (int i = 0; i < 5; i++)
                history.ChangeProperties(page, [b], () => b.Name = "N" + i);
            int undoCount = 0;
            while (history.Undo(page)) undoCount++;
            Assert(undoCount == 3, $"Expected max depth 3, got {undoCount}");

            // 5. RemovePage
            history.RemovePage(page);
            Assert(!history.CanUndo(page) && !history.CanRedo(page), "RemovePage should clear page stacks");
        });

        Test("ProjectStore: SanitizeFileName handles invalid and reserved Windows names", () =>
        {
            Assert(ProjectStore.SanitizeFileName("CON") == "_CON", "CON must be prefixed");
            Assert(ProjectStore.SanitizeFileName("aux") == "_aux", "aux must be prefixed");
            Assert(ProjectStore.SanitizeFileName("COM1") == "_COM1", "COM1 must be prefixed");
            Assert(ProjectStore.SanitizeFileName("a/b:c*d") == "a_b_c_d", "Invalid chars must become _");
            Assert(ProjectStore.SanitizeFileName("   ...  ") == "project", "Empty/dot name must fallback to project");
        });

        Test("ProjectStore: Save, .bak recovery, Delete collision, relative paths & Relink", () =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "MuroPlayerTests_" + Guid.NewGuid().ToString("N"));
            string prevRoot = ProjectStore.RootDirectory;
            try
            {
                ProjectStore.RootDirectory = tempRoot;
                ProjectStore.EnsureDirectory();

                // Создаём проект и локальный фейковый аудиофайл внутри папки проекта
                var proj = ProjectStore.CreateNew("Show");
                string mediaFile = Path.Combine(tempRoot, "Show_media", "intro.wav");
                Directory.CreateDirectory(Path.GetDirectoryName(mediaFile)!);
                File.WriteAllText(mediaFile, "dummy");

                proj.Pages[0].Blocks.Add(new SoundBlock { Name = "Intro", FilePath = mediaFile, Volume = 1.3 });
                ProjectStore.Save(proj);

                // Проверяем, что в JSON сохранён относительный путь
                string rawJson = File.ReadAllText(proj.FilePath);
                Assert(rawJson.Contains("Show_media\\\\intro.wav") || rawJson.Contains("Show_media/intro.wav"),
                    "Expected relative path in saved .padproj");

                // Загружаем обратно: путь должен резолвиться в полный, Volume сохранён
                var loaded = ProjectStore.Load(proj.FilePath, out bool fromBak);
                Assert(!fromBak, "Should load main file");
                Assert(string.Equals(loaded.Pages[0].Blocks[0].FilePath, mediaFile, StringComparison.OrdinalIgnoreCase),
                    "Loaded path should resolve to full path");
                Assert(Math.Abs(loaded.Pages[0].Blocks[0].Volume - 1.3) < 1e-6, "Block volume should persist");

                // Второе сохранение создаст .bak, затем портим основной файл и проверяем восстановление
                loaded.Pages[0].Name = "Act 1";
                ProjectStore.Save(loaded);
                File.WriteAllText(loaded.FilePath, "{ broken json");
                var recovered = ProjectStore.Load(loaded.FilePath, out bool fromBackup);
                Assert(fromBackup, "Should recover from .bak");
                Assert(recovered.IsDirty, "Recovered project must be marked dirty");

                // RelinkMissingFiles
                string relocatedDir = Path.Combine(tempRoot, "relocated");
                Directory.CreateDirectory(relocatedDir);
                string relocatedFile = Path.Combine(relocatedDir, "missing_song.mp3");
                File.WriteAllText(relocatedFile, "dummy");
                recovered.Pages[0].Blocks.Add(new SoundBlock { Name = "Lost", FilePath = @"Z:\nonexistent\missing_song.mp3" });
                int relinked = ProjectStore.RelinkMissingFiles(recovered, relocatedDir);
                Assert(relinked == 1, $"Expected 1 relinked file, got {relinked}");
                Assert(string.Equals(recovered.Pages[0].Blocks[^1].FilePath, relocatedFile, StringComparison.OrdinalIgnoreCase),
                    "Relinked path mismatch");

                // AuditFiles находит отсутствующие файлы на всех страницах
                recovered.Pages.Add(new SoundPage { Name = "Act 2" });
                recovered.Pages[1].Blocks.Add(new SoundBlock { Name = "Ghost", FilePath = @"Z:\nonexistent\ghost.wav" });
                var (totalBlocks, missingFiles) = ProjectStore.AuditFiles(recovered);
                Assert(totalBlocks == 3 && missingFiles.Count == 1 && missingFiles[0].PageName == "Act 2",
                    $"AuditFiles mismatch: total={totalBlocks}, missing={missingFiles.Count}");

                // Delete collision в одну секунду
                ProjectStore.Save(recovered);
                ProjectStore.Delete(recovered.FilePath);
                var second = ProjectStore.CreateNew("Show");
                ProjectStore.Delete(second.FilePath);
                string trashDir = Path.Combine(tempRoot, "_trash");
                Assert(Directory.GetFiles(trashDir, "*.padproj").Length == 2, "Both deleted files should exist in _trash");
            }
            finally
            {
                ProjectStore.RootDirectory = prevRoot;
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        });

        Test("PositionSmoother & ColorUtil & HotkeyList", () =>
        {
            var smoother = new PositionSmoother();
            Assert(Math.Abs(smoother.Update(2.5, playing: false, rate: 1.0) - 2.5) < 1e-6, "Paused should snap");
            smoother.Reset(1.0);
            double jumped = smoother.Update(5.0, playing: true, rate: 1.0);
            Assert(Math.Abs(jumped - 5.0) < 1e-6, "Jump > 0.3s should snap immediately");

            Assert(ColorUtil.TryParse("#112233") == Color.FromRgb(0x11, 0x22, 0x33), "Valid hex failed");
            Assert(ColorUtil.TryParse("not-a-color") == null, "Invalid hex should return null");
            Assert(ColorUtil.ParseOr("", "#FF0000") == Color.FromRgb(0xFF, 0x00, 0x00), "Fallback hex failed");

            Assert(HotkeyList.PageIndexFor(HotkeyList.Default, 'P') < 0, "P must not be in default page hotkeys");
            Assert(HotkeyList.PageIndexFor(HotkeyList.Default, '1') == 0, "1 must map to page 0");
            Assert(HotkeyList.Normalize("1 2 a A b! 2") == "12AB", "HotkeyList.Normalize failed");
        });

        Test("Custom .cur cursor files load cleanly in WPF", () =>
        {
            string assetsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Assets"));
            foreach (string name in new[] { "cursor_default.cur", "cursor_hand.cur", "cursor_brush.cur", "cursor_resize.cur", "cursor_pan.cur" })
            {
                string path = Path.Combine(assetsDir, name);
                Assert(File.Exists(path), $"Missing cursor file: {path}");
                using var fs = File.OpenRead(path);
                using var cur = new System.Windows.Input.Cursor(fs);
                Assert(cur != null, $"Failed to load cursor {name}");
            }
        });

        Test("MapControl.FitBlockText scales font to fit block size", () =>
        {
            var small = MuroPlayer.Controls.MapControl.FitBlockText("Интро", 80, 24, Brushes.White, 1.0, true, 13, 48);
            var large = MuroPlayer.Controls.MapControl.FitBlockText("Интро", 280, 90, Brushes.White, 1.0, true, 13, 48);
            var longTitle = MuroPlayer.Controls.MapControl.FitBlockText("Очень длинное название трека для выхода ведущего", 160, 48, Brushes.White, 1.0, true, 13, 48);

            Assert(large.Height > small.Height, "Larger block should render larger text");
            Assert(small.Height <= 25 && small.MinWidth <= 81, "Small block text should fit without breaking word");
            Assert(longTitle.Height <= 49, $"Long title should fit inside block height (got {longTitle.Height})");
        });

        Test("UiSounds: concert-safe routing and valid WAV synthesis", () =>
        {
            // Концертная защита: если наушники редактора совпадают с основным выходом — в режиме плеера тишина!
            Assert(!UiSounds.ShouldPlay(true, 0.75, editorDevice: 1, mainDevice: 1, isEditMode: false),
                "Player mode with shared device must stay silent");
            Assert(UiSounds.ShouldPlay(true, 0.75, editorDevice: 1, mainDevice: 1, isEditMode: true),
                "Edit mode with shared device should play");
            Assert(UiSounds.ShouldPlay(true, 0.75, editorDevice: 2, mainDevice: 1, isEditMode: false),
                "Player mode with separate headphones device should play");
            Assert(!UiSounds.ShouldPlay(false, 0.75, editorDevice: 2, mainDevice: 1, isEditMode: true),
                "Disabled UI sounds must stay silent");
            Assert(!UiSounds.ShouldPlay(true, 0.75, editorDevice: 0, mainDevice: 1, isEditMode: true),
                "NoDevice (0) must stay silent");
            Assert(UiSounds.ShouldPlay(true, 0.75, editorDevice: 1, mainDevice: 1, isEditMode: false, forcePreview: true),
                "Test preview button should play even when devices match");

            foreach (UiSoundKind kind in Enum.GetValues<UiSoundKind>())
            {
                byte[] wav = UiSounds.SynthesizeWav(kind);
                Assert(wav.Length > 44, $"WAV too short for {kind}");
                Assert(wav[0] == 'R' && wav[1] == 'I' && wav[2] == 'F' && wav[3] == 'F', $"Invalid RIFF header for {kind}");
                Assert(wav[8] == 'W' && wav[9] == 'A' && wav[10] == 'V' && wav[11] == 'E', $"Invalid WAVE header for {kind}");
            }
        });

        Console.WriteLine();
        Console.WriteLine($"Итого: прошло {_passed}, упало {_failed}.");
        return _failed == 0 ? 0 : 1;
    }
}
