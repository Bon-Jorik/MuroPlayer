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

    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--verify-pp51")
        {
            string tmp = Path.Combine(Path.GetTempPath(), "MuroPlayer_VerifyPp51_" + Guid.NewGuid().ToString("N"));
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var res = Pp51Importer.Import(args[1], tmp);
                sw.Stop();
                var loaded = ProjectStore.Load(res.ProjectFilePath, out _);
                var (_, missing) = ProjectStore.AuditFiles(loaded);
                Console.WriteLine($"OK in {sw.ElapsedMilliseconds} ms: \"{loaded.Name}\", pages={res.PageCount}, blocks={res.BlockCount}, extracted={res.ExtractedAudioCount}, dedup={res.DeduplicatedAudioCount}, missing={missing.Count}");
                int totalOverlaps = 0;
                foreach (var p in loaded.Pages)
                {
                    int overlaps = 0;
                    for (int i = 0; i < p.Blocks.Count; i++)
                        for (int j = i + 1; j < p.Blocks.Count; j++)
                        {
                            var a = p.Blocks[i]; var b = p.Blocks[j];
                            if (a.X < b.X + b.Width && a.X + a.Width > b.X && a.Y < b.Y + b.Height && a.Y + a.Height > b.Y)
                                overlaps++;
                        }
                    totalOverlaps += overlaps;
                    Console.WriteLine($"  Page \"{p.Name}\": {p.Blocks.Count} blocks, colored={p.Blocks.Count(b => b.Color.Length > 0)}, trimmed={p.Blocks.Count(b => b.StartMs > 0 || b.EndMs > 0)}, faded={p.Blocks.Count(b => b.FadeInMs != null)}, overlaps={overlaps}");
                }
                return missing.Count == 0 && totalOverlaps == 0 ? 0 : 2;
            }
            finally
            {
                try { Directory.Delete(tmp, recursive: true); } catch { }
            }
        }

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
            var loop = new MultiStream(StreamKind.Loop) { DefaultFadeInMs = 200, DefaultFadeOutMs = 400 };
            var b1 = new SoundBlock { Name = "Pad", Volume = 0.8 };
            var b2 = new SoundBlock { Name = "Rain", Volume = 1.2 };
            var p1 = new FakePlayable();
            var p2 = new FakePlayable();

            loop.Play(b1, () => p1);
            loop.Play(b2, () => p2);
            Assert(loop.Count == 2, "Expected 2 playing items");
            Assert(p1.Loop && p2.Loop, "Loop flag must be true for Loop stream");
            Assert(Math.Abs(p1.Gain - 0.8f) < 1e-4 && Math.Abs(p2.Gain - 1.2f) < 1e-4, "Block gains mismatch");

            // Пауза с фейдом одного блока (Shift/Ctrl+ПКМ по блоку) не трогает остальные
            loop.TogglePause(b1, withFade: true);
            Assert(p1.IsPausing && p1.LastFadeOutMs == 400 && p2.IsPlaying && !p2.IsPausing,
                "Fade-pause on b1 should fade only b1");
            // Повторный TogglePause во время затухания на паузу возвращает воспроизведение с fade-in
            loop.TogglePause(b1, withFade: true);
            Assert(p1.IsPlaying && !p1.IsPausing && p1.LastFadeInMs == 200,
                "Interrupting fade-pause on b1 should resume with fade-in");

            // Завершаем паузу b1 и убеждаемся, что повторный TogglePause снимает её с фейдом
            loop.TogglePause(b1, withFade: true);
            p1.CompleteFade();
            Assert(p1.IsPaused && p2.IsPlaying, "Only b1 should be paused after fade completes");
            loop.TogglePause(b1, withFade: true);
            Assert(p1.IsPlaying && !p1.IsPaused && p1.LastFadeInMs == 200, "Resuming paused b1 should use fade-in");

            // Stop(null) (Shift/Ctrl+ПКМ по пустоте) останавливает и играющий (с фейдом), и стоящий на паузе блок
            loop.TogglePause(b1, withFade: false);
            Assert(p1.IsPaused && p2.IsPlaying, "Setup: b1 paused, b2 playing");
            loop.Stop(null);
            Assert(!p1.IsPaused && !p1.IsBusy && p2.IsFadingOut, "Stop(null) should hard-stop paused b1 and fade-out playing b2");
            loop.Update();
            Assert(loop.Count == 1 && p1.Disposed && !p2.Disposed, "Paused b1 should be cleaned up on Update after Stop(null)");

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

        Test("Pp51Importer: parses .mpj51 & .pj51, BGR colors, trims/fades, grid & deduplicates audio", () =>
        {
            Assert(Pp51Importer.ColorRefToHex(0) == "", "0 colorRef should be default empty");
            Assert(Pp51Importer.ColorRefToHex(0x001E5A82) == "#825A1E", $"Expected #825A1E, got {Pp51Importer.ColorRefToHex(0x001E5A82)}");
            Assert(Pp51Importer.ColorRefToHex(0x0078283C) == "#3C2878", $"Expected #3C2878, got {Pp51Importer.ColorRefToHex(0x0078283C)}");

            static byte[] BuildChunk(uint type, byte[] payload)
            {
                using var ms = new MemoryStream();
                using var bw = new BinaryWriter(ms);
                bw.Write((uint)0x1001464D);
                bw.Write((uint)0);
                bw.Write((uint)(payload.Length + 4));
                bw.Write((uint)0);
                bw.Write(type);
                bw.Write(payload);
                while (ms.Length % 16 != 0) bw.Write((byte)0);
                return ms.ToArray();
            }

            static byte[] BuildTag(ushort tag, byte[] data)
            {
                using var ms = new MemoryStream();
                using var bw = new BinaryWriter(ms);
                bw.Write(tag);
                bw.Write((uint)data.Length);
                bw.Write(data);
                return ms.ToArray();
            }

            static byte[] BuildMfx3(ushort kind, params byte[][] chunks)
            {
                using var ms = new MemoryStream();
                using var bw = new BinaryWriter(ms);
                bw.Write(System.Text.Encoding.ASCII.GetBytes("MFX3"));
                bw.Write((ushort)2);
                bw.Write(kind);
                bw.Write((uint)chunks.Length);
                bw.Write(new byte[64 - 12]);
                foreach (var c in chunks) bw.Write(c);
                return ms.ToArray();
            }

            static byte[] BuildBlock(int x1, int y1, int x2, int y2, uint colorRef, string name, string path, int startMs, int endMs, int fadeInMs)
            {
                using var ms = new MemoryStream();
                using var bw = new BinaryWriter(ms);
                bw.Write(2); bw.Write(x1); bw.Write(y1); bw.Write(x2); bw.Write(y2); bw.Write(colorRef);
                byte[] nb = System.Text.Encoding.Unicode.GetBytes(name + "\0");
                bw.Write(nb.Length); bw.Write(nb);
                byte[] pb = System.Text.Encoding.Unicode.GetBytes(path + "\0");
                bw.Write(pb.Length); bw.Write(pb);
                bw.Write(startMs); bw.Write(endMs); bw.Write(fadeInMs);
                return ms.ToArray();
            }

            byte[] metaPayload = BuildTag(1, System.Text.Encoding.Unicode.GetBytes("ТестКонцерт\0"));
            byte[] pagePayload;
            using (var pms = new MemoryStream())
            {
                pms.Write(BuildTag(5, System.Text.Encoding.Unicode.GetBytes("Стр 1\0")));
                pms.Write(BuildTag(0x65, BuildBlock(14, 28, 154, 70, 0x001E5A82, "Фанфары", @"\Downloads\fanfare.mp3", 1500, 36000, 2000)));
                pms.Write(BuildTag(0x65, BuildBlock(154, 28, 294, 70, 0, "Фанфары повтор", @"\Downloads\fanfare.mp3", 0, 0, 0)));
                pagePayload = pms.ToArray();
            }

            byte[] pj51 = BuildMfx3(5, BuildChunk(0xAAE5F7B2, metaPayload), BuildChunk(0xAA2EBB21, pagePayload));
            byte[] fakeAudio = UiSounds.SynthesizeWav(UiSoundKind.Click);

            byte[] BuildAudioChunk(int bIdx, int pIdx, byte[] audio)
            {
                using var ams = new MemoryStream();
                ams.Write(BuildTag(1, BitConverter.GetBytes(bIdx)));
                ams.Write(BuildTag(2, BitConverter.GetBytes(pIdx)));
                ams.Write(BuildTag(0x0A, audio));
                return BuildChunk(0xB4E1E486, ams.ToArray());
            }

            byte[] mpj51 = BuildMfx3(9,
                BuildChunk(0x6CBDF8D0, BuildTag(0x32, pj51)),
                BuildAudioChunk(0, 0, fakeAudio),
                BuildAudioChunk(1, 0, fakeAudio));

            string tempDir = Path.Combine(Path.GetTempPath(), "MuroPlayer_Pp51Test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string mpjPath = Path.Combine(tempDir, "sample.mpj51");
                string pjPath = Path.Combine(tempDir, "standalone.pj51");
                string projRoot = Path.Combine(tempDir, "PROJECT");
                File.WriteAllBytes(mpjPath, mpj51);
                File.WriteAllBytes(pjPath, pj51);

                var res = Pp51Importer.Import(mpjPath, projRoot);
                Assert(res.IsPortableArchive, "Should detect portable .mpj51");
                Assert(res.Project.Name == "ТестКонцерт", $"Project name mismatch: {res.Project.Name}");
                Assert(res.PageCount == 1 && res.BlockCount == 2, $"Counts mismatch: {res.PageCount}/{res.BlockCount}");
                Assert(res.ExtractedAudioCount == 1 && res.DeduplicatedAudioCount == 1,
                    $"Dedup mismatch: ext={res.ExtractedAudioCount}, dup={res.DeduplicatedAudioCount}");

                var b0 = res.Project.Pages[0].Blocks[0];
                var b1 = res.Project.Pages[0].Blocks[1];
                Assert(b0.X == 1 && b0.Y == 2 && b0.Width == 10 && b0.Height == 3, $"Grid rect mismatch: {b0.X},{b0.Y},{b0.Width}x{b0.Height}");
                Assert(b1.X == 11 && b1.Y == 2, $"Touching block should align cleanly without overlap: {b1.X},{b1.Y}");
                Assert(b0.Color == "#825A1E", $"Color mismatch: {b0.Color}");
                Assert(b0.StartMs == 1500 && b0.EndMs == 36000 && b0.FadeInMs == 2000, $"Trim/fade mismatch");
                Assert(b1.FadeInMs == null, "Zero fadeIn should map to null");
                Assert(File.Exists(b0.FilePath) && b0.FilePath == b1.FilePath, "Deduplicated blocks should share extracted audio file");

                // Проверка импорта обычного .pj51 + уникального имени при совпадении
                var resPj = Pp51Importer.Import(pjPath, projRoot);
                Assert(!resPj.IsPortableArchive, "Should detect standalone .pj51");
                Assert(resPj.Project.Name == "ТестКонцерт (2)", $"Expected unique name, got {resPj.Project.Name}");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

        Test("MuroPackage: exports .muro with dedup & WAV compression, imports back intact", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "MuroPlayer_MuroPkgTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string wavA = Path.Combine(tempDir, "tone.wav");
                string wavDup = Path.Combine(tempDir, "tone_copy.wav");
                string mp3File = Path.Combine(tempDir, "clip.mp3");
                byte[] wavBytes = UiSounds.SynthesizeWav(UiSoundKind.Save);
                byte[] fakeMp3 = new byte[4096];
                new Random(42).NextBytes(fakeMp3);
                File.WriteAllBytes(wavA, wavBytes);
                File.WriteAllBytes(wavDup, wavBytes);
                File.WriteAllBytes(mp3File, fakeMp3);

                var proj = new Project { Name = "Шоу" };
                var page = new SoundPage { Name = "Акт 1" };
                page.Blocks.Add(new SoundBlock { Name = "Тон 1", FilePath = wavA, X = 1, Y = 2, Width = 10, Height = 3, Color = "#825A1E", StartMs = 100, EndMs = 500, FadeInMs = 50, Volume = 1.25 });
                page.Blocks.Add(new SoundBlock { Name = "Тон 2 (дубль)", FilePath = wavDup, X = 12, Y = 2, Width = 10, Height = 3 });
                page.Blocks.Add(new SoundBlock { Name = "Клип", FilePath = mp3File, X = 1, Y = 6, Width = 10, Height = 3 });
                page.Blocks.Add(new SoundBlock { Name = "Битый", FilePath = Path.Combine(tempDir, "missing.mp3"), X = 12, Y = 6, Width = 10, Height = 3 });
                proj.Pages.Add(page);

                string pkgPath = Path.Combine(tempDir, "Show.muro");
                var exp = MuroPackage.Export(proj, pkgPath);
                Assert(File.Exists(pkgPath), ".muro file should be created");
                Assert(exp.PackedAudioCount == 2, $"Expected 2 unique audio files packed, got {exp.PackedAudioCount}");
                Assert(exp.DeduplicatedAudioCount == 1, $"Expected 1 deduplicated file, got {exp.DeduplicatedAudioCount}");
                Assert(exp.MissingAudioCount == 1, $"Expected 1 missing file, got {exp.MissingAudioCount}");

                string targetRoot = Path.Combine(tempDir, "IMPORTED");
                var imp = MuroPackage.Import(pkgPath, targetRoot);
                Assert(imp.Project.Name == "Шоу", $"Name mismatch: {imp.Project.Name}");
                Assert(imp.PageCount == 1 && imp.BlockCount == 4, "Page/block count mismatch");
                Assert(imp.ExtractedAudioCount == 2, $"Extracted count mismatch: {imp.ExtractedAudioCount}");

                var loaded = ProjectStore.Load(imp.ProjectFilePath, out _);
                var b0 = loaded.Pages[0].Blocks[0];
                var b1 = loaded.Pages[0].Blocks[1];
                var b2 = loaded.Pages[0].Blocks[2];
                Assert(File.Exists(b0.FilePath) && b0.FilePath == b1.FilePath, "Deduplicated blocks should resolve to same extracted WAV");
                Assert(File.Exists(b2.FilePath) && File.ReadAllBytes(b2.FilePath).SequenceEqual(fakeMp3), "MP3 bytes should round-trip identically");
                Assert(b0.Color == "#825A1E" && b0.StartMs == 100 && b0.EndMs == 500 && b0.FadeInMs == 50 && Math.Abs(b0.Volume - 1.25) < 1e-6,
                    "Block properties should round-trip");

                // Повторный импорт не перезаписывает существующий проект
                var imp2 = MuroPackage.Import(pkgPath, targetRoot);
                Assert(imp2.Project.Name == "Шоу (2)", $"Expected unique name 'Шоу (2)', got '{imp2.Project.Name}'");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

        Test("Mixer streams: Mute preserves fader volume and restores cleanly", () =>
        {
            var main = new MainStream();
            main.SetVolume(0.7f);
            var p1 = new FakePlayable();
            main.Play(new SoundBlock { Name = "A" }, p1);
            Assert(Math.Abs(p1.Volume - 0.7f) < 1e-4f, "Initial volume should match fader");

            main.SetMuted(true);
            Assert(main.IsMuted && p1.Volume == 0f && Math.Abs(main.Volume - 0.7f) < 1e-4f,
                "Mute should zero player volume while preserving fader setting");
            main.SetVolume(0.85f);
            Assert(p1.Volume == 0f && Math.Abs(main.Volume - 0.85f) < 1e-4f,
                "Adjusting fader while muted should stay muted");
            main.SetMuted(false);
            Assert(!main.IsMuted && Math.Abs(p1.Volume - 0.85f) < 1e-4f,
                "Unmute should restore updated fader volume");

            var multi = new MultiStream(StreamKind.Extra);
            multi.SetVolume(0.6f);
            var p2 = new FakePlayable();
            multi.Play(new SoundBlock { Name = "B" }, () => p2);
            multi.SetMuted(true);
            Assert(p2.Volume == 0f && Math.Abs(multi.Volume - 0.6f) < 1e-4f, "MultiStream mute failed");
            multi.SetMuted(false);
            Assert(Math.Abs(p2.Volume - 0.6f) < 1e-4f, "MultiStream unmute failed");
            multi.HardStopAll();
        });

        Test("LoudnessAnalyzer & Stream Normalization: BS.1770 LUFS, peak protection & live toggle", () =>
        {
            // Генерируем тихий (-26 dB) и громкий (-8 dB) стерео-синусы 1 кГц длиной 1 с (48 кГц)
            const int sr = 48000;
            float[] MakeSine(float amp)
            {
                var buf = new float[sr * 2];
                for (int i = 0; i < sr; i++)
                {
                    float s = amp * MathF.Sin(2f * MathF.PI * 1000f * i / sr);
                    buf[i * 2] = s;
                    buf[i * 2 + 1] = s;
                }
                return buf;
            }

            var quiet = LoudnessAnalyzer.AnalyzePcm(MakeSine(0.05f), 2, sr);
            var loud = LoudnessAnalyzer.AnalyzePcm(MakeSine(0.50f), 2, sr);
            Assert(quiet.HasValue && loud.HasValue, "AnalyzePcm should return valid loudness");
            double diff = loud!.Value.Lufs - quiet!.Value.Lufs;
            Assert(Math.Abs(diff - 20.0) < 0.3, $"Expected ~20 dB difference for 10x amplitude, got {diff:0.00} dB");
            Assert(Math.Abs(loud.Value.Peak - 0.50) < 0.01, $"Peak mismatch: {loud.Value.Peak}");

            // Защита от клиппинга: тихий трек с высоким пиком (0.9) не должен клипповать выше -1 dBFS (~0.891)
            float safeGain = LoudnessAnalyzer.ComputeGain(-26.0, 0.90, -14.0);
            Assert(safeGain * 0.90f <= 0.892f, $"Peak ceiling violated: gain={safeGain}");

            // Проверка живого переключения нормализации на играющем потоке
            var stream = new MainStream();
            stream.SetVolume(0.5f);
            var block = new SoundBlock { Name = "Quiet", Volume = 1.0, LoudnessLufs = -20.0, PeakLevel = 0.2 };
            var player = new FakePlayable();
            stream.Play(block, player);
            Assert(Math.Abs(player.Gain - 1.0f) < 1e-3f, "Norm off should use manual gain 1.0");

            stream.SetNormalization(true, -14.0); // +6 dB (~2.0x), безопасно при пике 0.2
            Assert(player.Gain > 1.9f && player.Gain < 2.1f, $"Live norm ON should boost gain ~2x, got {player.Gain}");

            stream.SetNormalization(false, -14.0);
            Assert(Math.Abs(player.Gain - 1.0f) < 1e-3f, "Live norm OFF should restore manual gain 1.0");

            // Повторный PrepareCurrentPage / SoundCache.Prepare (закрытие настроек, возврат на страницу)
            // не должен сбрасывать нормализованный Gain у уже играющего блока.
            var outDev = AudioEngine.GetOutputDevices().FirstOrDefault(d => d.Index > 0);
            if (outDev != null)
            {
                string tmpWav = Path.Combine(Path.GetTempPath(), "MuroPlayer_NormCache_" + Guid.NewGuid().ToString("N") + ".wav");
                AudioEngine.Startup(100, 10, 0);
                try
                {
                    File.WriteAllBytes(tmpWav, UiSounds.SynthesizeWav(UiSoundKind.Save));
                    using var cache = new SoundCache();
                    cache.SetDevice(outDev.Index);
                    var loudBlock = new SoundBlock { Name = "Loud", FilePath = tmpWav, Volume = 1.0, LoudnessLufs = -6.0, PeakLevel = 0.9 };
                    var fp = cache.Get(loudBlock, out string? err);
                    Assert(fp != null && err == null, $"SoundCache.Get failed: {err}");

                    var liveMain = new MainStream();
                    liveMain.SetVolume(0f); // беззвучно для автотеста
                    liveMain.SetNormalization(true, -14.0);
                    liveMain.Play(loudBlock, fp!);
                    float expectedGain = fp!.Gain;
                    Assert(expectedGain < 0.5f, $"Expected normalized attenuation (<0.5) for -6 LUFS track, got {expectedGain}");

                    // Имитируем закрытие окна «Настройки» (ApplyAudioSettings -> PrepareCurrentPage -> _cache.Prepare)
                    liveMain.SetNormalization(true, -14.0);
                    cache.Prepare(new[] { loudBlock });
                    Assert(Math.Abs(fp.Gain - expectedGain) < 1e-5f,
                        $"SoundCache.Prepare must not overwrite normalized Gain (expected {expectedGain}, got {fp.Gain})");

                    // Изменение громкости блока + RefreshGains сохраняет множитель нормализации
                    loudBlock.Volume = 0.5;
                    liveMain.RefreshGains();
                    Assert(Math.Abs(fp.Gain - expectedGain * 0.5f) < 1e-4f,
                        $"RefreshGains should combine block.Volume and normalization (expected {expectedGain * 0.5f}, got {fp.Gain})");

                    liveMain.HardStopAll();
                }
                finally
                {
                    AudioEngine.Shutdown();
                    try { File.Delete(tmpWav); } catch { }
                }
            }
        });

        Test("MapZone: Undo/Redo (add, edit, Shift-move with blocks, delete) & .muro round-trip", () =>
        {
            var page = new SoundPage { Name = "Акт 1" };
            var blk = new SoundBlock { Name = "Трек", X = 4, Y = 5, Width = 10, Height = 3 };
            page.Blocks.Add(blk);

            var hist = new EditHistory();
            var zone = new MapZone { Title = "Фанфары", X = 2, Y = 2, Width = 16, Height = 10, Color = "#2F5A8E" };
            hist.AddZone(page, zone);
            Assert(page.Zones.Count == 1, "Zone should be added");

            hist.ChangeZone(page, zone, () => { zone.Title = "Начало"; zone.Color = "#B5651D"; });
            Assert(zone.Title == "Начало" && zone.Color == "#B5651D", "Zone change failed");

            // Имитируем Shift+перетаскивание рамки вместе с блоком внутри
            var oldZ = BlockRect.Of(zone);
            var oldB = BlockRect.Of(blk);
            zone.X += 5; zone.Y += 3;
            blk.X += 5; blk.Y += 3;
            hist.ZoneGeometry(page, zone, oldZ, new[] { (blk, oldB) });

            Assert(hist.Undo(page) && zone.X == 2 && blk.X == 4, "Undo Shift-move should restore both zone and block");
            Assert(hist.Redo(page) && zone.X == 7 && blk.X == 9, "Redo Shift-move should reapply both");
            Assert(hist.Undo(page) && hist.Undo(page) && zone.Title == "Фанфары" && zone.Color == "#2F5A8E", "Undo ChangeZone failed");

            hist.DeleteZone(page, zone);
            Assert(page.Zones.Count == 0, "Zone should be deleted");
            Assert(hist.Undo(page) && page.Zones.Count == 1 && page.Zones[0].Title == "Фанфары", "Undo DeleteZone failed");

            // Проверка атомарного Undo/Redo при создании рамки со сдвигом выделенных блоков вниз
            var wrapPage = new SoundPage { Name = "Wrap" };
            var wb = new SoundBlock { Name = "Верхний", X = 2, Y = 4, Width = 8, Height = 3 };
            wrapPage.Blocks.Add(wb);
            var oldWb = BlockRect.Of(wb);
            wb.Y += 1;
            var wrapZone = new MapZone { Title = "Группа", X = 1, Y = 2, Width = 10, Height = 7 };
            hist.AddZone(wrapPage, wrapZone, new[] { (wb, oldWb) });
            Assert(wrapPage.Zones.Count == 1 && wb.Y == 5, "AddZone with shift should apply both");
            Assert(hist.Undo(wrapPage) && wrapPage.Zones.Count == 0 && wb.Y == 4, "Undo AddZone with shift should restore block Y");
            Assert(hist.Redo(wrapPage) && wrapPage.Zones.Count == 1 && wb.Y == 5, "Redo AddZone with shift should re-shift block Y");

            // Проверка переноса рамок в .muro
            string tempDir = Path.Combine(Path.GetTempPath(), "MuroPlayer_ZoneMuro_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var proj = new Project { Name = "ЗоныТест" };
                proj.Pages.Add(page);
                string pkg = Path.Combine(tempDir, "zones.muro");
                MuroPackage.Export(proj, pkg);
                var imp = MuroPackage.Import(pkg, Path.Combine(tempDir, "OUT"));
                var loaded = ProjectStore.Load(imp.ProjectFilePath, out _);
                Assert(loaded.Pages[0].Zones.Count == 1, "Zone should round-trip through .muro");
                var lz = loaded.Pages[0].Zones[0];
                Assert(lz.Title == "Фанфары" && lz.Color == "#2F5A8E" && lz.X == 2 && lz.Width == 16, "Zone properties mismatch");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

        Test("PreConcertChecker: detects missing file, corrupt decode, bad trim, zero volume & silence", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "MuroPlayer_PreCheck_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string okFile = Path.Combine(tempDir, "ok.wav");
                string badFile = Path.Combine(tempDir, "corrupt.mp3");
                string silentFile = Path.Combine(tempDir, "silent.wav");
                File.WriteAllBytes(okFile, UiSounds.SynthesizeWav(UiSoundKind.Save));
                File.WriteAllBytes(badFile, new byte[] { 1, 2, 3, 4 });
                File.WriteAllBytes(silentFile, new byte[] { 0, 0, 0, 0 });

                var page = new SoundPage { Name = "Сцена" };
                page.Blocks.Add(new SoundBlock { Name = "Нормальный", FilePath = okFile });
                page.Blocks.Add(new SoundBlock { Name = "Нет файла", FilePath = Path.Combine(tempDir, "nope.mp3") });
                page.Blocks.Add(new SoundBlock { Name = "Битый кодек", FilePath = badFile });
                page.Blocks.Add(new SoundBlock { Name = "Обрезка мимо", FilePath = okFile, StartMs = 15000 });
                page.Blocks.Add(new SoundBlock { Name = "Тишина", FilePath = silentFile });
                page.Blocks.Add(new SoundBlock { Name = "Громкость 0", FilePath = okFile, Volume = 0.0 });
                var proj = new Project { Name = "Концерт" };
                proj.Pages.Add(page);

                AudioInspectResult FakeInspect(string path, int startMs, int endMs, CancellationToken _)
                {
                    if (path == badFile) return new AudioInspectResult(false, 41, 0, null);
                    if (path == silentFile) return new AudioInspectResult(true, 0, 3.0, null);
                    return new AudioInspectResult(true, 0, 5.0, new LoudnessInfo(-14.2, 0.72));
                }

                var report = PreConcertChecker.Run(proj, activeOutputDevice: 1, CancellationToken.None, customInspector: FakeInspect);
                Assert(report.TotalBlocks == 6, $"Expected 6 blocks, got {report.TotalBlocks}");
                Assert(report.MissingFileCount == 1, $"Expected 1 missing file, got {report.MissingFileCount}");
                Assert(report.ErrorCount == 3, $"Expected 3 errors (missing, corrupt, bad trim), got {report.ErrorCount}");
                Assert(report.WarningCount == 2, $"Expected 2 warnings (silence, 0% volume), got {report.WarningCount}");
                Assert(page.Blocks[0].LoudnessLufs is < -10 and > -20, "Valid block should receive cached LUFS");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

        Test("UpdateChecker: semantic version comparison", () =>
        {
            Assert(UpdateChecker.IsNewerVersion("1.2.0", "1.3.0"), "1.3.0 > 1.2.0");
            Assert(UpdateChecker.IsNewerVersion("1.2.0", "v1.2.1"), "v1.2.1 > 1.2.0");
            Assert(UpdateChecker.IsNewerVersion("1.2.9", "2.0.0"), "2.0.0 > 1.2.9");
            Assert(!UpdateChecker.IsNewerVersion("1.2.0", "v1.2.0"), "same version should not be newer");
            Assert(!UpdateChecker.IsNewerVersion("1.3.0", "1.2.9"), "older version should not be newer");
            Assert(!UpdateChecker.IsNewerVersion("1.2.0", "not-a-version"), "invalid version should return false");
        });

        Test("LoudnessAnalyzer: FindLeadingSilenceMs & DetectLeadingSilence (PCM + WAV)", () =>
        {
            const int sr = 48000;
            const int ch = 2;

            // 1. 250 мс тишины + синус -> 240 мс (с отступом 10 мс)
            var buf1 = new float[sr * ch]; // 1 с
            for (int f = sr / 4; f < sr / 2; f++)
            {
                float s = 0.5f * MathF.Sin(2f * MathF.PI * 1000f * f / sr);
                buf1[f * 2] = s;
                buf1[f * 2 + 1] = s;
            }
            int? ms1 = LoudnessAnalyzer.FindLeadingSilenceMs(buf1, ch, sr);
            Assert(ms1 == 240, $"Expected 240 ms leading silence, got {ms1}");

            // 2. Звук только в правом канале начиная со 100 мс -> 90 мс
            var buf2 = new float[sr / 2 * ch];
            buf2[(sr / 10) * 2 + 1] = 0.25f;
            int? ms2 = LoudnessAnalyzer.FindLeadingSilenceMs(buf2, ch, sr);
            Assert(ms2 == 90, $"Expected 90 ms for right-channel onset, got {ms2}");

            // 3. Звук на 5 мс (< pre-roll 10 мс) -> зажимается до 0 мс
            var buf3 = new float[sr / 10 * ch];
            buf3[(int)(sr * 0.005) * 2] = 0.25f;
            int? ms3 = LoudnessAnalyzer.FindLeadingSilenceMs(buf3, ch, sr);
            Assert(ms3 == 0, $"Expected 0 ms when onset < pre-roll, got {ms3}");

            // 4. Тихий шум ниже -50 dBFS -> null
            float quietAmp = MathF.Pow(10f, -52f / 20f);
            var buf4 = new float[sr / 4 * ch];
            Array.Fill(buf4, quietAmp);
            int? ms4 = LoudnessAnalyzer.FindLeadingSilenceMs(buf4, ch, sr);
            Assert(ms4 == null, $"Expected null for noise below threshold, got {ms4}");

            // 5. Реальный временный WAV: 300 мс тишины + 100 мс синуса (0.5) через BASS decode
            string tmpWav = Path.Combine(Path.GetTempPath(), "MuroPlayer_Silence_" + Guid.NewGuid().ToString("N") + ".wav");
            AudioEngine.Startup(100, 10, 0);
            try
            {
                int silenceFrames = sr * 300 / 1000;
                int toneFrames = sr * 100 / 1000;
                int totalFrames = silenceFrames + toneFrames;
                int dataBytes = totalFrames * sizeof(short);
                using (var fs = File.Create(tmpWav))
                using (var bw = new BinaryWriter(fs))
                {
                    bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
                    bw.Write(36 + dataBytes);
                    bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
                    bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
                    bw.Write(16);
                    bw.Write((short)1); // PCM
                    bw.Write((short)1); // mono
                    bw.Write(sr);
                    bw.Write(sr * sizeof(short));
                    bw.Write((short)sizeof(short));
                    bw.Write((short)16);
                    bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
                    bw.Write(dataBytes);
                    for (int i = 0; i < silenceFrames; i++) bw.Write((short)0);
                    for (int i = 0; i < toneFrames; i++)
                    {
                        short sample = (short)(0.5 * 32767 * Math.Sin(2.0 * Math.PI * 1000.0 * i / sr));
                        bw.Write(sample);
                    }
                }

                var res = LoudnessAnalyzer.DetectLeadingSilence(tmpWav);
                Assert(res.Opened && !res.IsAllSilent && Math.Abs(res.SilenceMs - 290) <= 5,
                    $"Unexpected WAV leading silence result: Opened={res.Opened}, AllSilent={res.IsAllSilent}, SilenceMs={res.SilenceMs}, Error={res.Error}");
            }
            finally
            {
                AudioEngine.Shutdown();
                try { File.Delete(tmpWav); } catch { }
            }

            // 6. Атомарный Undo/Redo для EditHistory.ChangeStartMs и сброс кэша громкости
            var histPage = new SoundPage { Name = "TrimPage" };
            var tb1 = new SoundBlock { Name = "A", StartMs = 0, LoudnessLufs = -14.0, PeakLevel = 0.8 };
            var tb2 = new SoundBlock { Name = "B", StartMs = 50, LoudnessLufs = -12.0, PeakLevel = 0.9 };
            histPage.Blocks.Add(tb1);
            histPage.Blocks.Add(tb2);
            var trimHist = new EditHistory();
            trimHist.ChangeStartMs(histPage, new[] { (tb1, 240), (tb2, 180) });
            Assert(tb1.StartMs == 240 && tb2.StartMs == 180, "ChangeStartMs should update both blocks");
            Assert(tb1.LoudnessLufs == null && tb2.LoudnessLufs == null, "ChangeStartMs should invalidate loudness");
            Assert(trimHist.Undo(histPage) && tb1.StartMs == 0 && tb2.StartMs == 50, "Undo ChangeStartMs should restore original StartMs");
            Assert(trimHist.Redo(histPage) && tb1.StartMs == 240 && tb2.StartMs == 180, "Redo ChangeStartMs should reapply StartMs");
        });

        Console.WriteLine();
        Console.WriteLine($"Итого: прошло {_passed}, упало {_failed}.");
        return _failed == 0 ? 0 : 1;
    }
}
