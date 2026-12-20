using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyAiAssistant.Models;
using MyAiAssistant.Services;
using MyAiAssistant.Services.FairyCode;
using MyAiAssistant.Windows;

namespace MyAiAssistant.ViewModels;

public partial class FairyViewModel : ObservableObject, IDisposable
{
    private readonly IContinuousSpeechService _speech;
    private readonly ILlmService _llm;
    private readonly IChatHistoryService _history;
    private readonly IOpenClawAgentService _agent;
    private readonly IAppMappingService _mapping;
    private readonly IIntentAnalyzer _intent;
    private readonly ITavilySearchService _search;
    private readonly IMiMoTtsService _tts;
    private readonly IAudioPlayerService _audioPlayer;
    private readonly IVisionService _vision;
    private readonly ILive2DService _live2d;
    private readonly FunctionCallingService _functionCalling;
    private readonly ToolRegistry _toolRegistry;
    private readonly FairyCodeChatTasks _chatTasks;
    private readonly CodingDispatchGate _dispatchGate = new();
    private readonly Queue<CodingTaskOutcome> _queuedOutcomes = new();
    private readonly NoiseReductionService _noiseReduction = new();

    private DynamicIslandWindow? _island;
    private bool _speakAnswer = true;
    private bool _drainingOutcomes;

    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _isListening;
    [ObservableProperty] private bool _isProcessing;
    [ObservableProperty] private string _statusText = "点击开始对话";
    [ObservableProperty] private float _audioLevel;
    [ObservableProperty] private string _transcription = "";
    [ObservableProperty] private string _response = "";

    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private List<string>? _pendingCandidates;
    private string? _pendingKeyword;
    private static readonly string LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fairy.log");

    public FairyViewModel(
        IContinuousSpeechService speech, ILlmService llm,
        IChatHistoryService history, IOpenClawAgentService agent,
        IAppMappingService mapping, IIntentAnalyzer intent,
        ITavilySearchService search, IMiMoTtsService tts,
        IAudioPlayerService audioPlayer, IVisionService vision,
        ILive2DService live2d, FunctionCallingService functionCalling,
        ToolRegistry toolRegistry, FairyCodeChatTasks chatTasks)
    {
        _speech = speech;
        _llm = llm;
        _history = history;
        _agent = agent;
        _mapping = mapping;
        _intent = intent;
        _search = search;
        _tts = tts;
        _audioPlayer = audioPlayer;
        _vision = vision;
        _live2d = live2d;
        _functionCalling = functionCalling;
        _toolRegistry = toolRegistry;
        _chatTasks = chatTasks;

        _speech.SpeechRecognized += OnSpeechRecognized;
        _speech.SpeechEnded += OnSpeechEnded;
        _speech.AudioLevel += OnAudioLevel;
        _chatTasks.Completed += OnCodingTaskCompleted;
    }

    /// <summary>A message is held while the user decides whether it belongs to the running coding task.</summary>
    private bool AwaitingDispatch => _dispatchGate.IsAwaiting;

    /// <summary>Input is blocked both during a chat turn and while a routing choice is on screen.</summary>
    private bool InputBlocked => IsProcessing || AwaitingDispatch;

    public void SetWindows(DynamicIslandWindow island)
    {
        _island = island;

        _island.CloseClicked += OnIslandClose;
        _island.PillClicked += OnPillClicked;
        _island.Expanded += OnIslandExpanded;
        _island.DispatchChoiceMade += OnDispatchChoiceMade;
        _island.MessageSubmitted += text => _ = SendTypedMessageAsync(text);
        _island.MicClicked += OnMicClicked;
    }

    /// <summary>
    /// 通知、提醒或审批把药丸自己长成了面板：这里的「已打开」状态必须跟上，否则用户点
    /// 麦克风或说话时会被 <see cref="IsActive"/> 拦下。面板里显示什么由外面决定，不改。
    /// </summary>
    private void OnIslandExpanded()
    {
        IsActive = true;
        IsListening = false;
        _island?.SetBusy(InputBlocked);
        _island?.SetListening(false);
    }

    public async Task InitializeAsync()
    {
        await _history.InitializeAsync();

        // Initialize Live2D if configured
        if (_live2d.IsEnabled)
        {
            _live2d.Initialize();
        }
    }

    // === 药丸 / 面板 ===

    /// <summary>
    /// 点了一下收起的药丸：打开对话面板。药丸只有收起态才可点，所以这里不再用 IsActive 做
    /// 开关——点击永远是「打开」，收起由面板的 X 或向上拉负责。这样通知/审批自动展开、再被
    /// 收起或最小化之后，IsActive 的旧值不会把第一次点击吃掉。
    /// </summary>
    public void OnPillClicked()
    {
        OpenChat();
    }

    /// <summary>
    /// 打开对话面板。刻意不调用 StartListening（决策 Q4）：打字是默认动作，语音是面板里
    /// 一次明确的点击，开面板不该顺带把麦克风打开。
    /// </summary>
    public void OpenChat()
    {
        IsActive = true;
        IsListening = false;
        StatusText = "仙灵";

        _island?.Expand();
        _island?.SetBusy(InputBlocked);
        _island?.SetStatus("仙灵");
        _island?.SetTone(IslandTone.Idle);
        _island?.SetListening(false);
        _island?.HideWaveform();
    }

    public void Deactivate()
    {
        IsActive = false;
        IsListening = false;
        StatusText = "仙灵";

        _island?.SetListening(false);
        _island?.HideWaveform();
        _island?.Collapse();

        _speech.StopListening();
        _audioPlayer.Stop();
    }

    private void OnIslandClose()
    {
        Deactivate();
    }

    // === 语音 ===

    private void OnMicClicked()
    {
        if (!IsActive || AwaitingDispatch) return;
        if (IsListening)
        {
            StopListening();
            return;
        }
        StartListening();
    }

    private void StartListening()
    {
        IsListening = true;
        StatusText = "正在聆听…";
        _island?.SetListening(true);
        _island?.SetTone(IslandTone.Listening);
        _island?.SetStatus("正在聆听…");
        _island?.ShowWaveform();
        _speech.StartListening();
    }

    private void StopListening()
    {
        IsListening = false;
        _speech.StopListening();
        StatusText = "仙灵";
        _island?.SetListening(false);
        _island?.SetTone(IslandTone.Idle);
        _island?.SetStatus("仙灵");
        _island?.HideWaveform();
    }

    private async void OnSpeechRecognized(string text)
    {
        if (!IsActive) return;

        Log($"Speech recognized: '{text}'");

        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => Transcription = text);

        // A routing question is already on screen, or a typed turn is still running: do not
        // stack a second message behind it.
        if (AwaitingDispatch || IsProcessing) return;

        await RouteUserInputAsync(text, fromVoice: true);
    }

    private void OnSpeechEnded()
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            IsListening = false;
            _speech.StopListening();
            _island?.SetListening(false);
            if (!IsActive || IsProcessing) return;

            StatusText = "仙灵";
            _island?.SetTone(IslandTone.Idle);
            _island?.SetStatus("仙灵");
            _island?.HideWaveform();
        });
    }

    private void OnAudioLevel(float level)
    {
        // Apply noise reduction to increase sensitivity
        AudioLevel = level * 1.5f; // sensitivity boost
        System.Windows.Application.Current.Dispatcher.Invoke(() => _island?.UpdateWaveform(level));
    }

    // === 文字输入 ===

    /// <summary>
    /// 输入框里发来的一轮。不开麦；回答是否朗读由「打字提问时朗读回答」这个开关决定
    /// （默认关，决策 Q13/Q19）。
    /// </summary>
    public async Task SendTypedMessageAsync(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || IsProcessing || AwaitingDispatch) return;
        if (!IsActive) OpenChat();

        await RouteUserInputAsync(text, fromVoice: false);
    }

    // === 编码任务的派发与移交（Q15/Q16/Q28） ===

    /// <summary>
    /// The one gate in front of the chat: while a chat-dispatched coding task is running, the
    /// message is held and the user is asked whether it goes to Fairy Code or to a new chat
    /// (Q15). Everything else goes straight to <see cref="SubmitUserInputAsync"/>.
    /// </summary>
    private async Task RouteUserInputAsync(string text, bool fromVoice)
    {
        var active = _chatTasks.LatestRunning();
        if (active is not null)
        {
            var question = _dispatchGate.Ask(text, fromVoice, active.TaskId, active.Title);
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                _island?.SetBusy(true);
                _island?.ShowDispatchPrompt(question.Text, question.TaskTitle, question.SuggestCoding);
            });
            Log($"Awaiting dispatch choice: task={active.TaskId} suggestCoding={question.SuggestCoding}");
            return;
        }

        await SubmitUserInputAsync(text, fromVoice);
    }

    /// <summary>A message the user chose to handle as a normal chat turn.</summary>
    private async Task SubmitUserInputAsync(string text, bool fromVoice)
    {
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => _island?.ShowUserMessage(text));
        await ProcessUserInputAsync(text, fromVoice);
    }

    private void OnDispatchChoiceMade(bool toCoding)
    {
        var resolution = _dispatchGate.Resolve(toCoding ? CodingDispatchChoice.Coding : CodingDispatchChoice.Chat);
        if (resolution is null) return;

        _island?.ClearDispatchPrompt();
        _island?.SetBusy(IsProcessing);
        Log($"Dispatch choice: {(toCoding ? "coding" : "chat")}");

        if (resolution.Choice == CodingDispatchChoice.Coding)
        {
            _ = RouteFollowUpToCodingAsync(resolution.Question);
        }
        else
        {
            _ = SubmitUserInputAsync(resolution.Question.Text, resolution.Question.FromVoice);
        }
    }

    /// <summary>
    /// The user picked 「派给 Fairy Code」. The instruction goes into the same running session,
    /// so it shares the task's context and approval gate; the chat shows what was sent and who
    /// will answer. If the task ended or the engine refuses, the text goes back to the input
    /// instead of disappearing.
    /// </summary>
    private async Task RouteFollowUpToCodingAsync(CodingDispatchQuestion question)
    {
        var (ok, message) = await _chatTasks.SendFollowUpAsync(question.TaskId, question.Text);
        if (!ok)
        {
            Log($"Follow-up not delivered to {question.TaskId}: {message}");
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                _island?.ShowSystemLine($"没有派给 Fairy Code：{message}。这条消息已放回输入框。", warning: true);
                _island?.SetInputText(question.Text);
                _island?.SetBusy(InputBlocked);
                if (!IsListening) _island?.FocusInput();
            });
            return;
        }

        Log($"Follow-up sent to {question.TaskId}: {question.Text}");
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            _island?.ShowUserMessage(question.Text);
            _island?.ShowSystemLine($"已派给 Fairy Code · 任务 {ShortId(question.TaskId)}；完成后结果会回到这里。");
            _island?.SetBusy(InputBlocked);
            if (!IsListening) _island?.FocusInput();
        });

        Messages.Add(new ChatMessage { Role = "user", Content = question.Text });
        try
        {
            await _history.SaveAsync(_sessionId, new ChatMessage { Role = "user", Content = question.Text });
        }
        catch (Exception ex)
        {
            Log($"Follow-up history save failed: {ex.Message}");
        }
    }

    /// <summary>
    /// A tracked coding task reached a terminal state. Completion events arrive off the UI thread
    /// and can land while a chat turn is streaming; outcomes are queued and then inserted in
    /// order, so a handoff block never splits a user/assistant pair in the history.
    /// </summary>
    private void OnCodingTaskCompleted(CodingTaskOutcome outcome)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;

        dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsProcessing || _drainingOutcomes)
            {
                _queuedOutcomes.Enqueue(outcome);
                return;
            }

            _ = RunOutcomeHandoffAsync(outcome);
        }));
    }

    private async Task RunOutcomeHandoffAsync(CodingTaskOutcome first)
    {
        _drainingOutcomes = true;
        try
        {
            await InsertCodingOutcomeAsync(first);
            while (_queuedOutcomes.Count > 0)
                await InsertCodingOutcomeAsync(_queuedOutcomes.Dequeue());
        }
        catch (Exception ex)
        {
            Log($"Handoff error: {ex}");
        }
        finally
        {
            _drainingOutcomes = false;
        }
    }

    private async Task DrainQueuedOutcomesAsync()
    {
        if (_drainingOutcomes) return;
        _drainingOutcomes = true;
        try
        {
            while (_queuedOutcomes.Count > 0)
                await InsertCodingOutcomeAsync(_queuedOutcomes.Dequeue());
        }
        catch (Exception ex)
        {
            Log($"Handoff flush error: {ex}");
        }
        finally
        {
            _drainingOutcomes = false;
        }
    }

    /// <summary>
    /// Inserts one task result into the current conversation: the rich block in the transcript
    /// and the plain-text turn in <see cref="Messages"/> so the next chat question sees it (Q16).
    /// If the user was still choosing where a message goes when its task ended, that unsent
    /// message is returned to the input instead of being lost.
    /// </summary>
    private async Task InsertCodingOutcomeAsync(CodingTaskOutcome outcome)
    {
        var pending = _dispatchGate.IsAwaitingFor(outcome.TaskId) ? _dispatchGate.Cancel() : null;
        if (pending is not null) _island?.ClearDispatchPrompt();

        _island?.ShowTaskResult(outcome);
        _island?.SetBusy(InputBlocked);

        var chatText = outcome.ToChatText();
        Messages.Add(new ChatMessage { Role = "assistant", Content = chatText });
        try
        {
            await _history.SaveAsync(_sessionId, new ChatMessage { Role = "assistant", Content = chatText });
        }
        catch (Exception ex)
        {
            Log($"Handoff history save failed: {ex.Message}");
        }

        if (pending is not null)
        {
            _island?.ShowSystemLine("Fairy Code 已结束；刚才那条消息还没发出去，已放回输入框。", warning: true);
            _island?.SetInputText(pending.Text);
            _island?.SetBusy(InputBlocked);
            if (!IsListening) _island?.FocusInput();
            Log($"Unsent message restored to input: {pending.Text}");
        }

        Log($"Handoff inserted: task={outcome.TaskId} state={outcome.StateLabel} files={outcome.ChangedFiles.Count}");
    }

    private static string ShortId(string taskId) => taskId.Length <= 8 ? taskId : taskId[..8];

    // === Intent Processing ===

    /// <summary>
    /// 所有用户输入的唯一入口：语音与文字都走这里。fromVoice 决定两件事——这一轮的回答
    /// 要不要朗读（语音恒朗读；文字看设置），以及结束后回不回到「正在聆听」。
    /// </summary>
    public async Task ProcessUserInputAsync(string text, bool fromVoice)
    {
        _speakAnswer = fromVoice || ConfigManager.Load().Chat.SpeakTypedReplies;

        IsProcessing = true;
        IsListening = false;
        _island?.SetBusy(true);
        _island?.SetTone(IslandTone.Thinking);
        _island?.HideWaveform();

        try
        {
            // 等待「说编号确认」的回合不该再被当成新问题，语音和文字都一样。
            if (_pendingCandidates != null)
            {
                await HandleConfirmation(text);
                return;
            }

            await UpdateStatus("理解中…");

            // AI analyzes intent. A message naming the coding tool skips the classifier: it is a
            // dispatch for HandleChat's tool loop, and the classifier has misrouted these to
            // control_screen (a screen-automation prompt) instead.
            var historyText = string.Join("\n", Messages.TakeLast(10).Select(m => $"{m.Role}: {m.Content}"));
            var intent = IntentAnalyzer.IsExplicitCodingDispatch(text)
                ? new IntentResult { Intent = "chat" }
                : await _intent.AnalyzeAsync(text, historyText);
            Log($"Intent: {intent.Intent}, query: '{intent.Query}'");

            // 用户消息先入历史，后面的处理器都以它为最新一条。
            Messages.Add(new ChatMessage { Role = "user", Content = text });

            switch (intent.Intent)
            {
                case "open_app":
                    await HandleOpenApp(intent.Query);
                    break;
                case "search_file":
                    await HandleSearchFile(intent.Query);
                    break;
                case "search_web":
                    await HandleSearchWeb(intent.Query);
                    break;
                case "analyze_screen":
                    await HandleAnalyzeScreen(intent.Query);
                    break;
                case "control_screen":
                    await HandleControlScreen(text);
                    break;
                case "open_song":
                    await HandleOpenSong(intent.Query);
                    break;
                default:
                    await HandleChat(text);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log($"ProcessUserInput ERROR: {ex}");
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                StatusText = "出错了";
                _island?.SetStatus("出错了");
                _island?.ShowResponse($"出错了: {ex.Message}");
            });
        }
        finally
        {
            IsProcessing = false;
            _island?.SetBusy(InputBlocked);
            await RestoreAfterTurnAsync(fromVoice);
            await DrainQueuedOutcomesAsync();
        }
    }

    /// <summary>
    /// 一轮结束后的状态复位：语音那一轮回到聆听并继续录音；文字那一轮停在空闲，
    /// 不再把状态条强行拨回「正在聆听」（旧实现每轮都这么做，文字输入会被它带偏）。
    /// </summary>
    private async Task RestoreAfterTurnAsync(bool fromVoice)
    {
        if (fromVoice && IsActive)
        {
            IsListening = true;
            _island?.SetListening(true);
            _island?.SetTone(IslandTone.Listening);
            StatusText = "正在聆听…";
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                _island?.SetStatus("正在聆听…");
                _island?.ShowWaveform();
            });
            return;
        }

        IsListening = false;
        _island?.SetListening(false);
        _island?.SetTone(IslandTone.Idle);
        StatusText = "仙灵";
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            _island?.SetStatus("仙灵");
            _island?.HideWaveform();
        });
    }

    // === Intent Handlers ===

    private async Task HandleOpenApp(string query)
    {
        await UpdateStatus("执行中...");
        var result = await _agent.ExecuteAsync($"打开{query}");
        await ShowResponse(result.Message);

        if (result.NeedsConfirmation)
        {
            _pendingCandidates = result.Candidates;
            _pendingKeyword = result.PendingKeyword;
            await UpdateStatus("请输入编号确认");
        }
    }

    private async Task HandleSearchFile(string query)
    {
        await UpdateStatus("搜索文件...");
        var candidates = await _mapping.SearchExeAsync(query);

        if (candidates.Count == 0)
        {
            await UpdateStatus("联网搜索...");
            var webResult = await _search.SearchAsync(query);
            await ShowResponse($"本地未找到 \"{query}\"\n\n联网搜索：\n{webResult}");
            return;
        }

        // Auto-open safe files, confirm dangerous ones
        var allSafe = candidates.All(c =>
        {
            var ext = Path.GetExtension(c).ToLowerInvariant();
            return ext is not (".exe" or ".bat" or ".cmd" or ".com" or ".scr" or ".msi");
        });

        if (allSafe)
        {
            var file = candidates[0];
            await _agent.OpenAppAsync(file);
            await ShowResponse($"已打开: {Path.GetFileName(file)}");
        }
        else
        {
            var sb = new StringBuilder();
            sb.AppendLine($"找到 {candidates.Count} 个可执行文件：");
            for (int i = 0; i < Math.Min(candidates.Count, 8); i++)
                sb.AppendLine($"{i + 1}. {Path.GetFileName(candidates[i])}");
            sb.AppendLine("请说出编号确认打开。");
            await ShowResponse(sb.ToString());
            _pendingCandidates = candidates;
            _pendingKeyword = query;
        }
    }

    private async Task HandleSearchWeb(string query)
    {
        await UpdateStatus("联网搜索...");
        var webResult = await _search.SearchAsync(query);
        await HandleChatInternal($"[联网搜索结果]\n{webResult}\n\n[用户问题] {query}");
    }

    private async Task HandleAnalyzeScreen(string query)
    {
        await UpdateStatus("正在截取屏幕...");
        var prompt = string.IsNullOrWhiteSpace(query)
            ? "请详细描述这张屏幕截图中的所有内容，包括文字、界面元素、应用程序等。"
            : $"用户想了解: {query}。请根据屏幕截图回答。";

        var result = await _vision.AnalyzeScreenAsync(prompt);
        await ShowResponse(result);
    }

    private async Task HandleControlScreen(string task)
    {
        await UpdateStatus("正在操作屏幕...");
        var config = ConfigManager.Load();
        var systemTask = "你是屏幕自动化助手（Computer Use）。你可以用工具截屏查看界面，然后用鼠标点击、键盘输入完成用户任务。" +
            "步骤：1) take_screenshot 查看界面和坐标 2) 用 mouse_click/type_text/press_key 等工具操作 3) 再次 take_screenshot 确认结果 4) 完成后说明做了什么。\n[用户任务] " + task;

        var fullResponse = new StringBuilder();
        try
        {
            await foreach (var chunk in _functionCalling.ChatWithToolsAsync(
                GetHistoryMessages(), systemTask, config.LLM.BaseUrl, config.LLM.Model, config.LLM.ApiKey))
            {
                fullResponse.Append(chunk);
                var snapshot = fullResponse.ToString();
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Response = snapshot;
                    _island?.ShowResponse(snapshot);
                });
            }
        }
        catch (Exception ex)
        {
            Log($"control_screen error: {ex.Message}");
            await ShowResponse($"屏幕操作失败: {ex.Message}");
            return;
        }

        var finalText = fullResponse.ToString();
        if (!string.IsNullOrWhiteSpace(finalText))
        {
            await _history.SaveAsync(_sessionId, new ChatMessage { Role = "user", Content = task });
            await _history.SaveAsync(_sessionId, new ChatMessage { Role = "assistant", Content = finalText });
            await SpeakResponseAsync(finalText);
        }
    }

    private async Task HandleOpenSong(string query)
    {
        await UpdateStatus("搜索歌曲...");

        // First, try to search online for the song
        var searchResult = await _search.SearchAsync($"{query} 歌曲 播放");

        // Extract song name from search results
        var songName = ExtractSongNameFromSearch(searchResult, query);

        if (!string.IsNullOrWhiteSpace(songName))
        {
            // Try to find the song locally
            var localPath = await FindLocalSong(songName);
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                await UpdateStatus("播放歌曲...");
                await _agent.OpenAppAsync(localPath);
                await ShowResponse($"正在播放: {songName}");
                return;
            }
        }

        // If not found online or locally, try with original query
        var localPathWithOriginal = await FindLocalSong(query);
        if (!string.IsNullOrWhiteSpace(localPathWithOriginal))
        {
            await UpdateStatus("播放歌曲...");
            await _agent.OpenAppAsync(localPathWithOriginal);
            await ShowResponse($"正在播放: {query}");
            return;
        }

        // If still not found, inform user
        await ShowResponse($"未找到歌曲 \"{query}\"。请检查歌曲名称是否正确。");
    }

    private string ExtractSongNameFromSearch(string searchResult, string originalQuery)
    {
        // Simple extraction: look for patterns like "歌名: xxx" or "歌曲: xxx"
        var lines = searchResult.Split('\n');
        foreach (var line in lines)
        {
            if (line.Contains("歌名") || line.Contains("歌曲") || line.Contains("title"))
            {
                var parts = line.Split(new[] { ':', '：' }, 2);
                if (parts.Length > 1)
                {
                    var name = parts[1].Trim();
                    if (!string.IsNullOrWhiteSpace(name) && name.Length < 100)
                        return name;
                }
            }
        }
        return originalQuery;
    }

    private async Task<string?> FindLocalSong(string songName)
    {
        // Search common music directories
        var musicDirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Music",
            "C:\\Music",
            "D:\\Music"
        };

        var musicExtensions = new[] { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".wma", ".ogg" };

        foreach (var dir in musicDirs)
        {
            if (!Directory.Exists(dir)) continue;

            try
            {
                var files = Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories)
                    .Where(f => musicExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .Where(f => Path.GetFileNameWithoutExtension(f).Contains(songName, StringComparison.OrdinalIgnoreCase));

                if (files.Any())
                    return files.First();
            }
            catch { }
        }

        return null;
    }

    private async Task HandleChat(string text)
    {
        await HandleChatInternal(text);
    }

    private async Task HandleChatInternal(string text)
    {
        await UpdateStatus("思考中…");

        // AI-driven capability system: declare all tools, let AI decide
        var config = ConfigManager.Load();
        var systemPrompt = CapabilityRegistry.BuildSystemPrompt(config);

        // 本轮的用户消息已经在上一步加进 Messages；ChatWithToolsAsync 自己会把它作为
        // userPrompt 追加到末尾，所以这里只带之前的轮次，免得同一句话出现两次。
        var history = new List<ChatMessage>
        {
            new() { Role = "system", Content = systemPrompt }
        };
        history.AddRange(Messages.SkipLast(1).TakeLast(20));

        var fullResponse = new StringBuilder();
        try
        {
            await foreach (var chunk in _functionCalling.ChatWithToolsAsync(
                history, text, config.LLM.BaseUrl, config.LLM.Model, config.LLM.ApiKey))
            {
                fullResponse.Append(chunk);
                var snapshot = fullResponse.ToString();
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Response = snapshot;
                    _island?.ShowResponse(snapshot);
                });
            }
        }
        catch (Exception ex)
        {
            Log($"LLM error: {ex.Message}");
            await ShowResponse($"抱歉，出错了: {ex.Message}");
        }

        var finalText = fullResponse.ToString();
        if (!string.IsNullOrWhiteSpace(finalText))
        {
            Messages.Add(new ChatMessage { Role = "assistant", Content = finalText });
            await _history.SaveAsync(_sessionId, new ChatMessage { Role = "user", Content = text });
            await _history.SaveAsync(_sessionId, new ChatMessage { Role = "assistant", Content = finalText });
            await SpeakResponseAsync(finalText);
        }
    }

    // === Helpers ===

    private async Task HandleConfirmation(string text)
    {
        if (int.TryParse(text.Trim(), out var choice) && _pendingCandidates != null
            && choice >= 1 && choice <= _pendingCandidates.Count)
        {
            var path = _pendingCandidates[choice - 1];
            await _agent.OpenAppAsync(path);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (_pendingKeyword != null && ext is (".exe" or ".bat" or ".cmd"))
            {
                await _mapping.SaveMappingAsync(_pendingKeyword, path);
                await ShowResponse($"已打开并记住: {Path.GetFileName(path)}");
            }
            else
            {
                await ShowResponse($"已打开: {Path.GetFileName(path)}");
            }
        }
        else if (text.Contains("取消"))
        {
            await ShowResponse("已取消");
        }
        else
        {
            await ShowResponse("请输入有效编号或说\"取消\"");
        }
        _pendingCandidates = null;
        _pendingKeyword = null;
    }

    private async Task ShowResponse(string text)
    {
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            Response = text;
            _island?.ShowResponse(text);
        });

        Messages.Add(new ChatMessage { Role = "assistant", Content = text });
        await _history.SaveAsync(_sessionId, new ChatMessage { Role = "assistant", Content = text });
        await SpeakResponseAsync(text);
    }

    private async Task UpdateStatus(string text)
    {
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            StatusText = text;
            _island?.SetStatus(text);
        });
    }

    private async Task SpeakResponseAsync(string text)
    {
        // 语音提问的回答始终朗读；打字提问的回答默认不朗读，除非用户打开了
        // 控制中心里的「打字提问时朗读回答」（决策 Q13/Q19）。
        if (!_speakAnswer) return;

        try
        {
            var cleanText = text.Replace("**", "").Replace("*", "").Replace("`", "")
                .Replace("#", "").Replace("\n", " ").Trim();
            if (cleanText.Length > 0)
            {
                // Trigger Live2D lip sync
                if (_live2d.IsEnabled)
                    _live2d.Speak(cleanText);

                var audio = await _tts.SynthesizeAsync(cleanText);
                if (audio.Length > 0)
                    await _audioPlayer.PlayAsync(audio);
            }
        }
        catch (Exception ex) { Log($"TTS error: {ex.Message}"); }
        finally
        {
            if (_live2d.IsEnabled)
                _live2d.StopLipSync();
        }
    }

    private List<ChatMessage> GetHistoryMessages()
    {
        return Messages.TakeLast(20).ToList();
    }

    [ObservableProperty]
    private ObservableCollection<ChatMessage> _messages = new();

    [RelayCommand]
    private async Task ExportConversationAsync()
    {
        try
        {
            var messages = await _history.LoadAsync(_sessionId);
            var path = ExportService.ExportWithDialog(messages);
            if (path != null)
            {
                Log($"Conversation exported to: {path}");
                _island?.ShowNotice($"对话已导出到:\n{path}");
            }
        }
        catch (Exception ex)
        {
            Log($"Export error: {ex.Message}");
            _island?.ShowNotice($"导出失败: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _speech.SpeechRecognized -= OnSpeechRecognized;
        _speech.SpeechEnded -= OnSpeechEnded;
        _speech.AudioLevel -= OnAudioLevel;
        _chatTasks.Completed -= OnCodingTaskCompleted;
        _speech.Dispose();
        _audioPlayer.Stop();
        if (_live2d.IsEnabled)
            _live2d.CloseWindow();
    }

    private static void Log(string msg)
    {
        try { File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] {msg}\n"); } catch { }
    }
}
