using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MyAiAssistant.Services;

namespace LocalizedText.Tests;

/// <summary>
/// Pins the user-visible text that was silently corrupted for months: every translation prompt
/// except English arrived at the model as mojibake, so six of the seven languages were broken
/// and nothing failed. The reminder strings sit in the same class of bug, so they are checked
/// here too.
///
/// The check is deliberately structural rather than a copy of the current wording: a prompt must
/// name its own language, must carry the text to translate, must not contain a private-use
/// character (the signature of this particular corruption) and must be free of CJK unless the
/// target language is CJK. Fixing the wording without breaking these is fine; regressing the
/// encoding is not.
/// </summary>
internal static class Program
{
    private static int _checks;

    [STAThread]
    private static int Main()
    {
        try
        {
            PromptChecks().GetAwaiter().GetResult();
            ReminderChecks().GetAwaiter().GetResult();
            MojibakeScanChecks();
            Console.WriteLine($"All {_checks} localized-text checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAILED: " + ex.Message);
            return 1;
        }
    }

    private static async Task PromptChecks()
    {
        var captor = new PromptCaptor();
        var translator = new TranslateService(new HttpClient(captor));

        var cases = new (string Code, string Names, bool AllowsCjk, string Label)[]
        {
            ("en", "Translate the following text to English", false, "english prompt"),
            ("zh", "将以下文本翻译为中文", true, "chinese prompt"),
            ("ja", "日本語に翻訳", true, "japanese prompt"),
            ("ko", "한국어로 번역", true, "korean prompt"),
            ("fr", "en français", false, "french prompt"),
            ("de", "Übersetzen", false, "german prompt"),
            ("es", "español", false, "spanish prompt"),
        };

        foreach (var (code, names, allowsCjk, label) in cases)
        {
            var answer = await translator.TranslateAsync("hello world", code, "http://stub/", "test-model", "secret");
            Assert(answer == "stub-reply", $"{label} surfaces the model's reply");

            var prompt = captor.LastPrompt
                ?? throw new Exception($"{label} never reached the endpoint");
            Assert(prompt.Contains(names, StringComparison.Ordinal), $"{label} says what it is for");
            Assert(prompt.EndsWith("\n\nhello world", StringComparison.Ordinal),
                $"{label} carries the text to translate");
            Assert(!prompt.Contains("secret", StringComparison.Ordinal), $"{label} never leaks the api key");

            if (!allowsCjk)
                Assert(!prompt.Any(ch => ch is >= '\u4e00' and <= '\u9fff'),
                    $"{label} carries no stray CJK");

            Assert(!prompt.Any(ch => ch is >= '\ue000' and <= '\uf8ff'),
                $"{label} carries no private-use characters");
            Assert(!HasMojibakeMarkers(prompt), $"{label} carries no double-encoded remnants");
        }
    }

    private static async Task ReminderChecks()
    {
        // The service persists next to the executable; clear it so a previous run cannot
        // influence what is pending.
        var store = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "reminders.json");
        if (File.Exists(store)) File.Delete(store);

        string? firedTitle = null;
        var reminders = new ReminderService((title, _) => firedTitle = title);

        reminders.AddReminder("吃药", "饭后半小时", DateTime.Now.AddMinutes(10));

        var setTool = new SetReminderTool(reminders);
        await setTool.ExecuteAsync(new JsonObject());
        Assert(reminders.GetPendingReminders().Any(r => r.Title == "提醒"),
            "a set_reminder call without a title falls back to 提醒");

        var listing = await new ListRemindersTool(reminders).ExecuteAsync(new JsonObject());
        Assert(listing.Contains(" — ", StringComparison.Ordinal),
            "the reminder listing separates title and time with an em dash");
        Assert(listing.Contains("吃药", StringComparison.Ordinal), "the listing shows the reminder");
        Assert(!HasMojibakeMarkers(listing), "the listing is free of double-encoded remnants");

        reminders.AddReminder("过期项", "", DateTime.Now.AddMinutes(-1));
        reminders.Start();
        Assert(firedTitle is not null && firedTitle.StartsWith("提醒: ", StringComparison.Ordinal),
            "a fired reminder names itself in Chinese");

        reminders.Stop();
        if (File.Exists(store)) File.Delete(store);

        await PersistenceChecks(store);
    }

    /// <summary>
    /// Scans every PC source file for the double-encoding signature (UTF-8 read as GBK, saved as
    /// UTF-8). This project started because four service files carried exactly that corruption, and
    /// the repair was done by hand — this keeps it from coming back, and catches it in files nobody
    /// happened to look at.
    ///
    /// The marker set is rare characters only: an earlier attempt used common characters (存 appears
    /// inside the mojibake of 说明) and reported 120 innocent lines.
    /// </summary>
    private static void MojibakeScanChecks()
    {
        var pcRoot = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(ThisFile())!, "..", ".."));

        var markers = new HashSet<char>("鈥鍜鐨锛銆鏄鎴绋姟骞宸涓鏂鍏鍦璇槸勪嗕緥犲鍥缂鍚鍒闂寮娴鐐鍔熻兘鏃佺粡");

        var offenders = new List<string>();
        var scanned = 0;

        foreach (var path in Directory.EnumerateFiles(pcRoot, "*.*", SearchOption.AllDirectories))
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".cs" or ".xaml")) continue;
            if (path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;

            // This file holds the markers on purpose; it is the one place they are correct.
            if (string.Equals(Path.GetFileName(path), "Program.cs", StringComparison.OrdinalIgnoreCase) &&
                path.Contains("LocalizedText", StringComparison.Ordinal))
            {
                continue;
            }

            scanned++;
            string text;
            try
            {
                text = File.ReadAllText(path, new System.Text.UTF8Encoding(false, true));
            }
            catch (System.Text.DecoderFallbackException)
            {
                offenders.Add($"{Path.GetFileName(path)}: 不是合法 UTF-8");
                continue;
            }

            var line = 0;
            foreach (var content in text.Split('\n'))
            {
                line++;
                if (content.Any(markers.Contains) || content.Any(ch => ch is >= '\ue000' and <= '\uf8ff'))
                    offenders.Add($"{Path.GetFileName(path)}:{line}");
            }
        }

        Assert(scanned > 200, $"the scan actually looked at the sources ({scanned} files)");
        Assert(offenders.Count == 0, "no PC source carries double-encoding: " + string.Join(", ", offenders.Take(5)));
    }

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    /// <summary>
    /// Reminders are the one thing in this app that must survive a restart: a reminder that quietly
    /// disappears is worse than one that never existed. The store is a JSON file next to the exe.
    /// </summary>
    private static Task PersistenceChecks(string store)
    {
        foreach (var stale in Directory.GetFiles(Path.GetDirectoryName(store)!, "reminders.json.bad-*"))
            File.Delete(stale);
        if (File.Exists(store)) File.Delete(store);

        var first = new ReminderService();
        var added = first.AddReminder("喝水", "每小时一次", DateTime.Now.AddHours(2));
        first.AddReminder("开会", "", DateTime.Now.AddHours(3));

        var reloaded = new ReminderService();
        Assert(reloaded.GetPendingReminders().Count == 2, "reminders survive a restart");
        Assert(reloaded.GetPendingReminders().Any(r => r.Id == added.Id && r.Title == "喝水"),
            "the reloaded reminder keeps its id and title");

        reloaded.CancelReminder(added.Id);
        var third = new ReminderService();
        Assert(third.GetPendingReminders().Count == 1, "a cancelled reminder stays cancelled after a restart");
        Assert(third.GetPendingReminders().All(r => r.Title == "开会"), "the right one was cancelled");

        // A damaged file must not silently erase everything: the service keeps working, and the
        // unreadable file is preserved so it can be inspected instead of being overwritten.
        File.WriteAllText(store, "{ this is not json");
        var afterCorruption = new ReminderService();
        Assert(afterCorruption.GetPendingReminders().Count == 0, "a corrupt file does not crash the service");

        var quarantine = Directory.GetFiles(Path.GetDirectoryName(store)!, "reminders.json.bad-*");
        Assert(quarantine.Length == 1, "the unreadable file is moved aside for inspection");

        afterCorruption.AddReminder("恢复后", "", DateTime.Now.AddHours(1));
        var recovered = new ReminderService();
        Assert(recovered.GetPendingReminders().Count == 1, "the service saves normally after recovering");

        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(store)!, "reminders.json*"))
            File.Delete(file);

        return Task.CompletedTask;
    }

    private static bool HasMojibakeMarkers(string text)
    {
        string[] markers =
        [
            "鈥", "鎻", "愰", "啋", "灏", "嗕", "浠ヤ", "雼", "锟",
            "銆", "鏈", "璇戜", "负涓", "缈昏", "莽", "脺", "眉", "帽", "贸", "ǔ"
        ];
        return markers.Any(marker => text.Contains(marker, StringComparison.Ordinal));
    }

    /// <summary>Captures the prompt body the service posts, and answers like a chat endpoint.</summary>
    private sealed class PromptCaptor : HttpMessageHandler
    {
        public string? LastPrompt { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content!.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();
            using var document = JsonDocument.Parse(body);
            LastPrompt = document.RootElement
                .GetProperty("messages")[0]
                .GetProperty("content")
                .GetString();

            const string reply = """{"choices":[{"message":{"content":"stub-reply"}}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(reply, Encoding.UTF8, "application/json")
            });
        }
    }

    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        _checks++;
    }
}
