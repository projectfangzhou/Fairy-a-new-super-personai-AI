using System.IO;
using System.Text.Json;
using MyAiAssistant.Services;

var checks = 0;
void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    checks++;
}

var root = Path.Combine(Path.GetTempPath(), "fairyai-clipboard-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

try
{
    // --- 读得出来：不报错，顺序不变，也不乱动文件 ---
    {
        var dir = Path.Combine(root, "healthy");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "clipboard_history.json"),
            JsonSerializer.Serialize(new List<ClipboardEntry>
            {
                new() { Text = "第二条", Timestamp = new DateTime(2026, 1, 2, 3, 4, 5) },
                new() { Text = "第一条", Timestamp = new DateTime(2026, 1, 1, 3, 4, 5) },
            }));

        var service = new ClipboardHistoryService(dir);
        Assert(service.LoadFailure is null, "a readable history reports no failure");
        Assert(service.Entries.Count == 2, "both saved entries come back");
        Assert(service.Entries[0].Text == "第二条", "the saved order is kept, newest first");
        Assert(Directory.GetFiles(dir, "*.bad-*").Length == 0, "a readable history is left where it is");
    }

    // --- 坏的：不能渲染成"没有历史"，也不能留着被下一次保存覆盖 ---
    {
        var dir = Path.Combine(root, "broken");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "clipboard_history.json");
        var garbage = "[{\"Text\":\"半截写入的";
        var garbageBytes = System.Text.Encoding.UTF8.GetBytes(garbage);
        File.WriteAllBytes(path, garbageBytes);

        var service = new ClipboardHistoryService(dir);
        Assert(service.LoadFailure is not null, "an unreadable history is reported, not shown as empty");
        Assert(service.LoadFailure!.Contains("clipboard_history.json", StringComparison.Ordinal),
            "the report names the file");
        Assert(service.Entries.Count == 0, "nothing is invented from a broken file");

        var kept = Directory.GetFiles(dir, "clipboard_history.json.bad-*");
        Assert(kept.Length == 1, "the unreadable file is moved aside before anything can overwrite it");
        Assert(File.ReadAllBytes(kept[0]).SequenceEqual(garbageBytes),
            "the kept-aside copy is byte-for-byte the original");
        Assert(!File.Exists(path), "the unreadable file is no longer sitting where saving writes");
        Assert(service.LoadFailure!.Contains(Path.GetFileName(kept[0]), StringComparison.Ordinal),
            "the report says where the old file went");

        var reopened = new ClipboardHistoryService(dir);
        Assert(reopened.LoadFailure is null, "the failure is reported once, not on every start");

        reopened.Clear();
        Assert(reopened.SaveFailure is null, "saving into a writable directory reports no failure");
        Assert(File.ReadAllBytes(kept[0]).SequenceEqual(garbageBytes),
            "a later save leaves the kept-aside copy untouched");
        Assert(new ClipboardHistoryService(dir).LoadFailure is null,
            "what was just saved loads again without complaint");
    }

    // --- 文件内容是 "null"：这不是一份空历史 ---
    {
        var dir = Path.Combine(root, "nullliteral");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "clipboard_history.json"), "null");

        var service = new ClipboardHistoryService(dir);
        Assert(service.LoadFailure is not null, "a file holding null is not read as an empty history");
        Assert(Directory.GetFiles(dir, "clipboard_history.json.bad-*").Length == 1,
            "it is kept aside like any other unreadable file");
    }

    // --- 保存失败必须说出来 ---
    {
        var dir = Path.Combine(root, "unsavable");
        Directory.CreateDirectory(dir);
        // A directory wearing the file's name: every write fails, every load sees nothing.
        Directory.CreateDirectory(Path.Combine(dir, "clipboard_history.json"));

        var service = new ClipboardHistoryService(dir);
        Assert(service.SaveFailure is null, "no save has been attempted yet");
        service.Clear();
        Assert(service.SaveFailure is not null, "a failed save is reported instead of silently dropped");
        Assert(service.SaveFailure!.Contains("历史保存失败", StringComparison.Ordinal),
            "the save failure says what failed");
    }
}
finally
{
    try { Directory.Delete(root, true); } catch (IOException) { }
}

Console.WriteLine($"All {checks} clipboard checks passed.");
