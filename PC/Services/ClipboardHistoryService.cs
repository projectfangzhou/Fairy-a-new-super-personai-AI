using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace MyAiAssistant.Services;

public class ClipboardEntry
{
    public string Text { get; set; } = "";
    public DateTime Timestamp { get; set; } = DateTime.Now;
}

/// <summary>
/// Monitors clipboard text changes and keeps a rolling history (default 50 entries),
/// persisted to JSON in the app directory.
/// </summary>
public class ClipboardHistoryService : IDisposable
{
    private DispatcherTimer? _timer;
    private readonly List<ClipboardEntry> _entries = new();
    private string _lastClipboardText = "";
    private bool _isEnabled;
    private readonly string _historyPath;
    private readonly string _logPath;
    private const int MaxEntries = 50;
    private const int CheckIntervalMs = 800;

    public event Action<ClipboardEntry>? NewEntry;

    public bool IsEnabled => _isEnabled;
    public IReadOnlyList<ClipboardEntry> Entries => _entries;

    /// <summary>
    ///     Why the saved history could not be read, or null. The window shows it: an unreadable file
    ///     rendered as "no history yet" is a lie the user cannot see through, and the very next copy
    ///     would overwrite the only copy of what was in there.
    /// </summary>
    public string? LoadFailure { get; private set; }

    /// <summary>Why the last save failed, or null. A swallowed save makes the list look persisted when it is not.</summary>
    public string? SaveFailure { get; private set; }

    public ClipboardHistoryService() : this(AppDomain.CurrentDomain.BaseDirectory) { }

    /// <param name="directory">Where the history and the log live. Injectable so the load and save
    /// failure paths can be exercised without writing into the real application directory.</param>
    public ClipboardHistoryService(string directory)
    {
        _historyPath = Path.Combine(directory, "clipboard_history.json");
        _logPath = Path.Combine(directory, "fairy.log");
        LoadHistory();
    }

    public void Start()
    {
        if (_isEnabled) return;
        _isEnabled = true;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(CheckIntervalMs) };
        _timer.Tick += OnTick;
        _timer.Start();
        Log("Clipboard history monitoring started");
    }

    public void Stop()
    {
        _isEnabled = false;
        _timer?.Stop();
        _timer = null;
        Log("Clipboard history monitoring stopped");
    }

    public void Clear()
    {
        _entries.Clear();
        SaveHistory();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        try
        {
            if (!Clipboard.ContainsText()) return;

            var text = Clipboard.GetText();
            if (string.IsNullOrEmpty(text) || text == _lastClipboardText) return;

            _lastClipboardText = text;

            // Skip if same as the latest entry
            if (_entries.Count > 0 && _entries[0].Text == text) return;

            var entry = new ClipboardEntry { Text = text };
            _entries.Insert(0, entry);

            while (_entries.Count > MaxEntries)
                _entries.RemoveAt(_entries.Count - 1);

            NewEntry?.Invoke(entry);
            SaveHistory();
        }
        catch (Exception ex)
        {
            Log($"Clipboard tick error: {ex.Message}");
        }
    }

    public void CopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            _lastClipboardText = text;
            Log($"Copied history entry to clipboard ({text.Length} chars)");
        }
        catch (Exception ex) { Log($"Copy error: {ex.Message}"); }
    }

    private void LoadHistory()
    {
        LoadFailure = null;
        if (!File.Exists(_historyPath)) return;

        try
        {
            var saved = JsonSerializer.Deserialize<List<ClipboardEntry>>(File.ReadAllText(_historyPath));
            // A file holding literal "null" is not an empty history; treating it as one is how the
            // contents get overwritten without anyone noticing.
            if (saved is null) throw new JsonException("文件内容不是一份历史记录");
            _entries.AddRange(saved);
        }
        catch (Exception ex)
        {
            var keptAs = QuarantineHistory(ex);
            LoadFailure = keptAs is null
                ? $"历史文件无法读取：{ex.Message}。原文件未能另存。"
                : $"历史文件无法读取：{ex.Message}。原文件已另存为 {Path.GetFileName(keptAs)}。";
        }
    }

    /// <summary>
    ///     Moves the unreadable history aside so the next save cannot destroy it. Null when it could
    ///     not be moved, so the caller reports that instead of claiming the file was kept.
    /// </summary>
    private string? QuarantineHistory(Exception cause)
    {
        Log($"History load failed: {cause.Message}");
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var target = _historyPath + ".bad-" + stamp + (attempt == 0 ? "" : "-" + attempt);
            try
            {
                File.Move(_historyPath, target);
                return target;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { return null; }
        }
        return null;
    }

    private void SaveHistory()
    {
        try
        {
            var json = JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_historyPath, json);
            SaveFailure = null;
        }
        catch (Exception ex)
        {
            SaveFailure = $"历史保存失败：{ex.Message}";
            Log($"History save failed: {ex.Message}");
        }
    }

    private void Log(string msg)
    {
        try { File.AppendAllText(_logPath, $"[{DateTime.Now:HH:mm:ss}] [Clipboard] {msg}\n"); } catch { }
    }

    public void Dispose()
    {
        Stop();
    }
}
