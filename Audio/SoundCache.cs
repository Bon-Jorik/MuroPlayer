using MuroPlayer.Model;

namespace MuroPlayer.Audio;

/// <summary>
/// Звуки активной страницы открываются заранее в фоновом потоке, чтобы запуск по клику не ждал диск.
/// Один открытый поток на блок, он переиспользуется при каждом запуске.
/// </summary>
public sealed class SoundCache : IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, FilePlayer> _players = new();
    private readonly Dictionary<Guid, (string Path, string Message)> _errors = new();
    private readonly List<FilePlayer> _retired = new();
    private CancellationTokenSource? _cts;
    private Task? _bgTask;
    private int _device;
    private bool _preservePitch;
    private int _total;
    private int _loaded;
    private int _errorVersion;

    public int Device => _device;
    public bool PreservePitch => _preservePitch;
    public int Total => Volatile.Read(ref _total);
    public int Loaded => Volatile.Read(ref _loaded);
    public bool IsLoading => Loaded < Total;
    public int ErrorVersion => Volatile.Read(ref _errorVersion);

    /// <summary>Число блоков, которые не удалось открыть (файл не найден, формат не поддерживается).</summary>
    public int FailedCount
    {
        get { lock (_lock) return _errors.Count; }
    }

    public string? ErrorFor(SoundBlock block)
    {
        lock (_lock)
            return _errors.TryGetValue(block.Id, out var e) && e.Path == block.FilePath ? e.Message : null;
    }

    public HashSet<Guid> GetErrorIds()
    {
        lock (_lock) return new HashSet<Guid>(_errors.Keys);
    }

    /// <summary>Меняет устройство вывода. Все открытые звуки закрываются и открываются заново.</summary>
    public void SetDevice(int device)
    {
        if (device == _device) return;
        Reset();
        _device = device;
    }

    /// <summary>Меняет режим сохранения тона для основного потока. Все открытые звуки переоткрываются.</summary>
    public void SetPreservePitch(bool preservePitch)
    {
        if (preservePitch == _preservePitch) return;
        Reset();
        _preservePitch = preservePitch;
    }

    private void CancelBackground(bool wait)
    {
        var cts = _cts;
        var task = _bgTask;
        _cts = null;
        _bgTask = null;
        if (cts != null)
        {
            cts.Cancel();
            if (wait && task != null)
            {
                try { task.Wait(TimeSpan.FromSeconds(2)); }
                catch { /* отмена или ошибка открытия игнорируются при остановке */ }
            }
            cts.Dispose();
        }
    }

    private void CleanupRetiredLocked()
    {
        for (int i = _retired.Count - 1; i >= 0; i--)
        {
            var p = _retired[i];
            if (p.IsBusy || p.IsPaused) continue;
            p.Dispose();
            _retired.RemoveAt(i);
        }
    }

    private void RetireOrDisposeLocked(FilePlayer player)
    {
        if (player.IsBusy || player.IsPaused)
            _retired.Add(player);
        else
            player.Dispose();
    }

    public void Reset()
    {
        CancelBackground(wait: true);
        lock (_lock)
        {
            foreach (var p in _players.Values) p.Dispose();
            _players.Clear();
            foreach (var p in _retired) p.Dispose();
            _retired.Clear();
            if (_errors.Count > 0)
            {
                _errors.Clear();
                Interlocked.Increment(ref _errorVersion);
            }
        }
        Volatile.Write(ref _total, 0);
        Volatile.Write(ref _loaded, 0);
    }

    /// <summary>Закрывает звуки, которых нет в списке. Играющие и стоящие на паузе остаются.</summary>
    public void Retain(IEnumerable<Guid> keep)
    {
        var keepSet = new HashSet<Guid>(keep);
        lock (_lock)
        {
            CleanupRetiredLocked();
            foreach (Guid id in _players.Keys.ToList())
            {
                if (keepSet.Contains(id)) continue;
                var player = _players[id];
                if (player.IsBusy || player.IsPaused) continue;
                player.Dispose();
                _players.Remove(id);
            }
            bool removedError = false;
            foreach (Guid id in _errors.Keys.Where(k => !keepSet.Contains(k)).ToList())
            {
                _errors.Remove(id);
                removedError = true;
            }
            if (removedError) Interlocked.Increment(ref _errorVersion);
        }
    }

    private static void Configure(FilePlayer player, SoundBlock block)
    {
        // Gain (громкость блока × нормализация LUFS) управляется исключительно потоками MainStream/MultiStream,
        // поэтому кэш не трогает player.Gain и не сбрасывает нормализацию у уже играющего звука.
        player.ConfigureRange(block.StartMs / 1000.0, block.EndMs / 1000.0);
    }

    private static bool NeedsPrescan(SoundBlock block) => block.StartMs > 0 || block.EndMs > 0;

    /// <summary>Запускает фоновую загрузку недостающих звуков.</summary>
    public void Prepare(IReadOnlyList<SoundBlock> blocks)
    {
        int device = _device;
        bool preservePitch = _preservePitch;
        if (device < 1) return;

        var todo = new List<SoundBlock>();
        lock (_lock)
        {
            CleanupRetiredLocked();
            foreach (var block in blocks)
            {
                if (_players.TryGetValue(block.Id, out var existing) &&
                    existing.FilePath == block.FilePath &&
                    existing.PreservePitch == preservePitch)
                {
                    Configure(existing, block);
                    continue;
                }
                if (_errors.TryGetValue(block.Id, out var err) && err.Path == block.FilePath)
                    continue; // уже пробовали, файл так и не открылся
                todo.Add(block);
            }
        }

        CancelBackground(wait: false);
        if (todo.Count == 0)
        {
            Volatile.Write(ref _total, 0);
            Volatile.Write(ref _loaded, 0);
            return;
        }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _cts = cts;

        Volatile.Write(ref _total, todo.Count);
        Volatile.Write(ref _loaded, 0);

        _bgTask = Task.Run(() =>
        {
            foreach (var block in todo)
            {
                if (token.IsCancellationRequested) return;

                // Проверяем заранее: возможно, клик уже синхронно открыл этот блок.
                lock (_lock)
                {
                    if (_players.TryGetValue(block.Id, out var already) &&
                        already.FilePath == block.FilePath &&
                        already.PreservePitch == preservePitch)
                    {
                        Interlocked.Increment(ref _loaded);
                        continue;
                    }
                }

                FilePlayer? player = null;
                string? error = null;
                try
                {
                    player = FilePlayer.Open(block.FilePath, device, preservePitch, 1.0, 1f, prescan: NeedsPrescan(block));
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }

                lock (_lock)
                {
                    if (token.IsCancellationRequested)
                    {
                        player?.Dispose();
                        return;
                    }
                    if (player != null)
                    {
                        if (_players.TryGetValue(block.Id, out var old))
                        {
                            // Если клик успел открыть и запустить тот же файл, сохраняем играющий плеер!
                            if (old.FilePath == block.FilePath && old.PreservePitch == preservePitch)
                            {
                                player.Dispose();
                                Interlocked.Increment(ref _loaded);
                                continue;
                            }
                            RetireOrDisposeLocked(old);
                        }
                        Configure(player, block);
                        _players[block.Id] = player;
                        if (_errors.Remove(block.Id))
                            Interlocked.Increment(ref _errorVersion);
                    }
                    else
                    {
                        _errors[block.Id] = (block.FilePath, error ?? "не удалось открыть файл");
                        Interlocked.Increment(ref _errorVersion);
                    }
                }
                Interlocked.Increment(ref _loaded);
            }
        }, token);
    }

    /// <summary>Готовый поток для блока. Если ещё не загружен, открывает сразу (в потоке интерфейса).</summary>
    public FilePlayer? Get(SoundBlock block, out string? error)
    {
        error = null;
        bool preservePitch = _preservePitch;
        lock (_lock)
        {
            CleanupRetiredLocked();
            if (_players.TryGetValue(block.Id, out var existing) &&
                existing.FilePath == block.FilePath &&
                existing.PreservePitch == preservePitch)
            {
                Configure(existing, block);
                return existing;
            }
        }

        if (_device < 1)
        {
            error = "Не выбрано устройство вывода.";
            return null;
        }

        try
        {
            var player = FilePlayer.Open(block.FilePath, _device, preservePitch, 1.0, 1f, prescan: NeedsPrescan(block));
            Configure(player, block);
            lock (_lock)
            {
                if (_players.TryGetValue(block.Id, out var old))
                    RetireOrDisposeLocked(old);
                _players[block.Id] = player;
                if (_errors.Remove(block.Id))
                    Interlocked.Increment(ref _errorVersion);
            }
            return player;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            lock (_lock)
            {
                _errors[block.Id] = (block.FilePath, ex.Message);
                Interlocked.Increment(ref _errorVersion);
            }
            return null;
        }
    }

    public void Dispose() => Reset();
}
