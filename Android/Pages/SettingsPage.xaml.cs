using FairyAI_Android.Services;
using FairyAI_Android.Services.Knowledge;
using FairyAI_Android.Services.Theme;
using FairyAI_Android.Services.Vision;

namespace FairyAI_Android.Pages;

public partial class SettingsPage : ContentPage
{
    private readonly ITtsApiService _apiTts;
    private readonly LocalEmbeddingStore _localModels;
    private readonly IEmbeddingRuntime _embeddingRuntime;
    private readonly SignedUpdateService _updates;
    private readonly IUpdateInstaller _installer;
    private bool _loadingUpdateUi;
    private bool _updateActionBusy;

    public SettingsPage(ITtsApiService apiTts, LocalEmbeddingStore localModels, IEmbeddingRuntime embeddingRuntime,
        SignedUpdateService updates, IUpdateInstaller installer)
    {
        // Assign before InitializeComponent: the auto-update CheckBox raises CheckedChanged while
        // XAML is being inflated, and its handler must see the shared service, not null.
        _apiTts = apiTts;
        _localModels = localModels;
        _embeddingRuntime = embeddingRuntime;
        _updates = updates;
        _installer = installer;
        _loadingUpdateUi = true;
        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SettingsPage XAML error: {ex}");
        }
        finally
        {
            _loadingUpdateUi = false;
        }

        Controls.GlassTabBar.AttachTo(this);

        try
        {
            LanguagePicker.Items.Add("zh-CN");
            LanguagePicker.Items.Add("en-US");
            LanguagePicker.Items.Add("ja-JP");

            foreach (var provider in ConfigManager.LLMProviders.Keys)
                LLMProviderPicker.Items.Add(provider);
            foreach (var provider in ConfigManager.TTSProviders.Keys)
                TTSProviderPicker.Items.Add(provider);

            // Voice clone language
            VoiceCloneLangPicker.Items.Add("zh");
            VoiceCloneLangPicker.Items.Add("en");
            VoiceCloneLangPicker.Items.Add("ja");
            VoiceCloneLangPicker.SelectedIndex = 0;

            // Performance mode
            PerformanceModePicker.Items.Add("高性能");
            PerformanceModePicker.Items.Add("均衡");
            PerformanceModePicker.Items.Add("低占用");
            PerformanceModePicker.SelectedIndex = 1;

            // Fallback LLM providers
            foreach (var provider in ConfigManager.LLMProviders.Keys)
                FallbackLLMProviderPicker.Items.Add(provider);

            LoadConfig();
            RefreshUpdateUi();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SettingsPage init error: {ex}");
        }
    }

    private void LoadConfig()
    {
        try
        {
            var config = ConfigManager.Load();
            ApplyThemeSelection(FairyThemeInfo.Parse(config.Appearance.Theme));
            PersonalityNameEntry.Text = config.Personality.Name ?? "Fairy";
            PersonalityPromptEditor.Text = config.Personality.SystemPrompt ?? "";
            LanguagePicker.SelectedIndex = config.Personality.Language switch { "en-US" => 1, "ja-JP" => 2, _ => 0 };
            EnableEmotionCheckBox.IsChecked = config.Personality.EnableEmotion;
            var llmIdx = Array.IndexOf(ConfigManager.LLMProviders.Keys.ToArray(), config.LLM.Provider);
            LLMProviderPicker.SelectedIndex = llmIdx >= 0 ? llmIdx : 0;
            LLMApiKeyEntry.Text = config.LLM.ApiKey;
            // The save path validates this field, so it has to be filled from the stored value —
            // without it every "save" answered "请填写文本模型名称" on a configured app.
            LLMModelNameEntry.Text = config.LLM.Model;
            FallbackLLMApiKeyEntry.Text = config.FallbackLLM.ApiKey;
            var ttsIdx = Array.IndexOf(ConfigManager.TTSProviders.Keys.ToArray(), config.TTS.Provider);
            TTSProviderPicker.SelectedIndex = ttsIdx >= 0 ? ttsIdx : 0;
            TTSApiKeyEntry.Text = config.TTS.ApiKey;
            TTSModelNameEntry.Text = config.TTS.Model;
            UpdateTTSVoices(config.TTS.Provider);
            if (!string.IsNullOrEmpty(config.TTS.Voice))
            { var vi = TTSVoicePicker.Items.IndexOf(config.TTS.Voice); if (vi >= 0) TTSVoicePicker.SelectedIndex = vi; }

            // Vision model, read back so 识屏's configuration is visible and editable here
            VisionBaseUrlEntry.Text = config.Vision.BaseUrl;
            VisionModelNameEntry.Text = config.Vision.Model;
            VisionApiKeyEntry.Text = config.Vision.ApiKey;
            VisionSettingsStatus.Text = string.IsNullOrWhiteSpace(config.Vision.BaseUrl) ||
                                        string.IsNullOrWhiteSpace(config.Vision.Model)
                ? "现在没有可用的视觉模型：识屏会直接告诉你缺配置，不会去截屏。"
                : $"识屏会用它：{config.Vision.Model}";

            // The budget used to be printed as a fixed "256K" in the label; show the real value so the
            // number on screen is the one the app acts on.
            ContextCompressionCheckBox.IsChecked = config.Context.Enabled;
            ContextBudgetLabel.Text = config.Context.Enabled
                ? $"超过约 {config.Context.AutoCompressTokens:N0} tokens 时，较早的对话会被折叠成一份摘要再发送（你看到的聊天记录不变）。"
                : "关闭后整段对话按原样发送，长会话会更贵。";

            // Knowledge: keyword search always works; the vector half needs a model name.
            VectorSearchCheckBox.IsChecked = config.Knowledge.VectorSearchEnabled;
            EmbeddingsModelEntry.Text = config.Knowledge.EmbeddingsModel;
            EmbeddingsUrlEntry.Text = config.Knowledge.EmbeddingsBaseUrl;
            var embeddings = FairyAI_Android.Services.Knowledge.EmbeddingSettings.From(
                config.Knowledge.EmbeddingsBaseUrl, config.Knowledge.EmbeddingsModel,
                config.Knowledge.EmbeddingsApiKey, config.LLM.BaseUrl, config.LLM.ApiKey);

            VectorStatusLabel.Text = !config.Knowledge.VectorSearchEnabled
                ? "现在只用关键词检索（离线、免费）：说法一致才找得到。"
                : !embeddings.IsUsable
                    ? "打开了向量检索，但还没填向量模型名，暂时仍按关键词检索。"
                    : $"向量检索会调用 {embeddings.BaseUrl} · {embeddings.Model}";

            RefreshLocalModel();

            // Wake word
            var ww = config.WakeWord;
            WakeWordEnabledCheckBox.IsChecked = ww.Enabled;
            WakeWordEntry.Text = string.IsNullOrEmpty(ww.WakeWord) ? "小精灵" : ww.WakeWord;
            WakeWordAltEntry.Text = ww.AlternateWords != null ? string.Join(",", ww.AlternateWords) : "";
            WakeWordTtsCheckBox.IsChecked = ww.UseTtsFeedback;
            WakeWordFeedbackEntry.Text = string.IsNullOrEmpty(ww.FeedbackText) ? "我在" : ww.FeedbackText;
        }
        catch { }
    }

    private void OnTTSProviderChanged(object? sender, EventArgs e)
    { UpdateTTSVoices(TTSProviderPicker.SelectedItem?.ToString() ?? "System"); }

    private void UpdateTTSVoices(string provider)
    {
        TTSVoicePicker.Items.Clear();
        if (ConfigManager.TTSProviders.TryGetValue(provider, out var info) && info.Voices.Length > 0)
        { foreach (var v in info.Voices) TTSVoicePicker.Items.Add(v); TTSVoicePicker.SelectedIndex = 0; }
    }

    private async void OnTestTts(object? sender, EventArgs e)
    {
        var provider = TTSProviderPicker.SelectedItem?.ToString() ?? "System";
        if (provider == "System")
        { var tts = new Services.TtsService(_apiTts); await tts.SpeakAsync("你好, 我是 Fairy, 很高兴为你服务。"); return; }
        if (string.IsNullOrWhiteSpace(TTSApiKeyEntry.Text?.Trim())) { TtsStatus.Text = "请先输入 API Key"; return; }
        TtsStatus.Text = "合成中...";
        var voice = TTSVoicePicker.SelectedItem?.ToString();
        var audio = await _apiTts.SynthesizeAsync("你好, 我是 Fairy, 很高兴为你服务。", provider, voice);
        TtsStatus.Text = audio.Length > 0 ? $"合成成功 ({audio.Length} bytes)" : "合成失败";
        if (audio.Length > 0) { var tts = new Services.TtsService(_apiTts); await tts.SpeakAsync("你好, 我是 Fairy, 很高兴为你服务。"); }
    }

    private async void OnOpenDevices(object? sender, EventArgs e)
    {
        // Connections live on their own page; this is only a doorway.
        if (await AppNavigation.PushAsync<DevicesPage>(Navigation)) return;

        await DisplayAlertAsync("设备连接", "打不开设备连接页，请重启应用后再试。", "确定");
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(LLMModelNameEntry.Text))
        {
            await DisplayAlertAsync("模型名称必填", "请填写文本模型名称", "确定");
            return;
        }

        var config = ConfigManager.Load();
        config.Personality.Name = PersonalityNameEntry.Text?.Trim() ?? "Fairy";
        config.Personality.SystemPrompt = PersonalityPromptEditor.Text?.Trim() ?? "";
        config.Personality.Language = LanguagePicker.SelectedItem?.ToString() switch { "en-US" => "en-US", "ja-JP" => "ja-JP", _ => "zh-CN" };
        config.Personality.EnableEmotion = EnableEmotionCheckBox.IsChecked;
        var llmP = LLMProviderPicker.SelectedItem?.ToString() ?? "Kimi";
        config.LLM.Provider = llmP; config.LLM.ApiKey = LLMApiKeyEntry.Text?.Trim() ?? "";
        config.LLM.Model = LLMModelNameEntry.Text?.Trim() ?? "";
        if (ConfigManager.LLMProviders.TryGetValue(llmP, out var lp)) { config.LLM.BaseUrl = lp.BaseUrl; }
        config.FallbackLLM.ApiKey = FallbackLLMApiKeyEntry.Text?.Trim() ?? "";

        // Vision: the 识屏 flow needs these three, and before this section existed the only way to
        // set them was to run the whole setup wizard again.
        var visionUrl = VisionBaseUrlEntry.Text?.Trim() ?? "";
        config.Vision.BaseUrl = visionUrl;
        config.Vision.Model = VisionModelNameEntry.Text?.Trim() ?? "";
        config.Vision.ApiKey = VisionApiKeyEntry.Text?.Trim() ?? "";
        config.Vision.Provider = string.IsNullOrWhiteSpace(visionUrl) ? "OpenAI" : "自定义";
        var ttsP = TTSProviderPicker.SelectedItem?.ToString() ?? "System";
        config.TTS.Provider = ttsP; config.TTS.ApiKey = TTSApiKeyEntry.Text?.Trim() ?? "";
        config.TTS.Model = TTSModelNameEntry.Text?.Trim() ?? "";
        config.TTS.Voice = TTSVoicePicker.SelectedItem?.ToString() ?? "";
        config.TTS.VoiceCloneAudioPath = VoiceClonePathEntry.Text?.Trim() ?? "";
        config.TTS.VoiceClonePromptText = VoiceClonePromptEntry.Text?.Trim() ?? "";
        config.TTS.VoiceCloneLang = VoiceCloneLangPicker.SelectedItem?.ToString() ?? "zh";
        if (ConfigManager.TTSProviders.TryGetValue(ttsP, out var tp)) { config.TTS.BaseUrl = tp.BaseUrl; }
        config.Context.Enabled = ContextCompressionCheckBox.IsChecked;
        config.Knowledge.VectorSearchEnabled = VectorSearchCheckBox.IsChecked;
        config.Knowledge.EmbeddingsModel = EmbeddingsModelEntry.Text?.Trim() ?? "";
        config.Knowledge.EmbeddingsBaseUrl = EmbeddingsUrlEntry.Text?.Trim() ?? "";
        config.Performance.Mode = PerformanceModePicker.SelectedIndex switch { 0 => "high", 1 => "balanced", 2 => "low", _ => "balanced" };

        // Wake word
        config.WakeWord = new WakeWordConfig
        {
            Enabled = WakeWordEnabledCheckBox.IsChecked,
            WakeWord = string.IsNullOrWhiteSpace(WakeWordEntry.Text) ? "小精灵" : WakeWordEntry.Text!.Trim(),
            AlternateWords = string.IsNullOrWhiteSpace(WakeWordAltEntry.Text)
                ? Array.Empty<string>()
                : WakeWordAltEntry.Text!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            UseTtsFeedback = WakeWordTtsCheckBox.IsChecked,
            FeedbackText = string.IsNullOrWhiteSpace(WakeWordFeedbackEntry.Text) ? "我在" : WakeWordFeedbackEntry.Text!.Trim()
        };

        ConfigManager.Save(config);
        await DisplayAlertAsync("设置", "已保存", "确定");
    }

    /// <summary>
    /// Shows the endpoint a red square and asks what colour it is. This is the only honest answer to
    /// "can this model see images" — no model name says it, and the answer decides whether 识屏 may
    /// fall back to the main model when no vision block is configured.
    /// </summary>
    private async void OnProbeVisionClicked(object? sender, EventArgs e)
    {
        var config = ConfigManager.Load();

        var visionSettings = new VisionSettings(config.Vision.Provider, config.Vision.BaseUrl,
            config.Vision.Model, config.Vision.ApiKey) { SeesImages = config.Vision.SeesImages == true };
        var multimodal = new MultimodalSettings(config.CustomPlatform.MultimodalEnabled,
            config.CustomPlatform.MultimodalBaseUrl, config.CustomPlatform.MultimodalModel,
            config.CustomPlatform.MultimodalApiKey);
        var mainModel = new VisionSettings(config.LLM.Provider, config.LLM.BaseUrl, config.LLM.Model,
            config.LLM.ApiKey) { SeesImages = true };

        var (configured, _) = VisionTargetSelector.Select(visionSettings, multimodal, null);
        var target = configured ?? VisionTargetSelector.Select(null, null, mainModel).Target;

        if (target is null)
        {
            VisionProbeStatus.Text = "没有可测的接口：先填视觉模型的接口地址和模型名称，或者先把主模型配好。";
            return;
        }

        VisionProbeStatus.Text = $"正在让「{target.Name}」看一张图…";
        VisionProbeStatus.TextColor = ThemeColors.ReadColor("Theme.TextSecondary");

        VisionProbeResult result;
        using (var client = new VisionClient(() => target))
            result = await client.ProbeAsync();

        if (configured is not null)
        {
            // Only a conclusive answer is written down: a timeout must not be remembered as "this
            // model cannot see images", or one bad network moment would disable the feature for good.
            if (result.Conclusive)
            {
                config.Vision.SeesImages = result.CanSeeImages;
                config.Vision.ProbedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            }
        }
        else if (result.Conclusive)
        {
            config.LLM.SeesImages = result.CanSeeImages;
        }

        ConfigManager.Save(config);

        VisionProbeStatus.Text = (configured is not null ? "视觉模型：" : "主模型：") +
                                 (result.Conclusive ? result.Message : "这次没测出结果 — " + result.Message);
        VisionProbeStatus.TextColor = result.Conclusive
            ? (result.CanSeeImages
                ? ThemeColors.ReadColor("Theme.Success")
                : ThemeColors.ReadColor("Theme.Error"))
            : ThemeColors.ReadColor("Theme.Warning");
        LoadConfig();
    }

    private async void OnTestClicked(object? sender, EventArgs e)    {
        var config = ConfigManager.Load();
        if (string.IsNullOrWhiteSpace(config.LLM.ApiKey)) { await DisplayAlertAsync("错误", "请先配置 LLM API Key", "确定"); return; }
        try
        {
            var llm = new LlmService();
            var r = await llm.ChatAsync(new List<Models.ChatMessage> { new() { Role = "user", Content = "Say hello" } }, "hello");
            await DisplayAlertAsync("Test", r, "OK");
        }
        catch (Exception ex) { await DisplayAlertAsync("Error", ex.Message, "OK"); }
    }

    private static LocalEmbeddingModel LocalModel => LocalEmbeddingModel.BundledChinese;

    /// <summary>
    /// What the phone actually has: the file's state, its size, and whether anything could run it.
    /// The runtime line is not decoration — without a native runtime a complete model file is still
    /// unusable, and the user should learn that here rather than from a failed question.
    /// </summary>
    private void RefreshLocalModel()
    {
        var model = LocalModel;
        var state = _localModels.StateOf(model);
        var size = _localModels.SizeOnDisk(model);

        var stateText = state switch
        {
            LocalModelState.Ready => $"已就绪（{size / 1024.0 / 1024.0:0} MB，指纹 {_localModels.Fingerprint(model)}）",
            LocalModelState.Partial => "有一次没下载完（.part 文件还在，不能使用）",
            _ => $"还没有模型文件（约 {model.ApproximateSize}，{model.License}）",
        };

        var runtimeText = _embeddingRuntime.IsReady
            ? "推理运行时已接入，会优先用它。"
            : _embeddingRuntime.Reason ?? "没有可用的推理运行时。";

        LocalModelStatusLabel.Text = $"{model.DisplayName} · {stateText}\n{runtimeText}";
    }

    private async void OnImportLocalModel(object? sender, EventArgs e)
    {
        try
        {
            var result = await FilePicker.PickAsync(new PickOptions { PickerTitle = "选择 ONNX 模型文件" });
            if (result is null) return;

            // Android hands back a content stream, not a usable path, so it is copied out first.
            var temporary = Path.Combine(FileSystem.CacheDirectory, LocalModel.FileName + ".import");
            await using (var source = await result.OpenReadAsync())
            await using (var target = File.Create(temporary))
                await source.CopyToAsync(target);

            var (ok, message) = _localModels.Import(LocalModel, temporary);
            try { File.Delete(temporary); } catch (IOException) { }

            LocalModelStatusLabel.Text = message;
            RefreshLocalModel();
        }
        catch (Exception ex)
        {
            LocalModelStatusLabel.Text = "导入失败：" + ex.Message;
        }
    }

    private async void OnDownloadLocalModel(object? sender, EventArgs e)
    {
        var url = LocalModelUrlEntry.Text?.Trim() ?? "";
        if (url.Length == 0)
        {
            LocalModelStatusLabel.Text = "先填一个模型下载地址（这里不预置第三方地址，避免装到来源不明的文件）。";
            return;
        }

        LocalModelStatusLabel.Text = "正在下载…";
        var progress = new Progress<double>(fraction => MainThread.BeginInvokeOnMainThread(() =>
            LocalModelStatusLabel.Text = $"正在下载… {fraction:P0}"));

        var (ok, message) = await _localModels.DownloadAsync(LocalModel, url, progress);
        LocalModelStatusLabel.Text = message;
        RefreshLocalModel();
    }

    private void OnDeleteLocalModel(object? sender, EventArgs e)
    {
        _localModels.Delete(LocalModel);
        LocalModelStatusLabel.Text = "已删除本地模型文件。";
        RefreshLocalModel();
    }

    /// <summary>
    /// Embeds three sentences with the model on this phone and prints the cosine similarities.
    ///
    /// This is the check that matters: two sentences saying the same thing in different words must be
    /// closer to each other than to an unrelated sentence. A model that loads but returns noise would
    /// pass any "is it installed" test and fail this one.
    /// </summary>
    private async void OnProbeLocalModel(object? sender, EventArgs e)
    {
        var model = LocalModel;
        var path = _localModels.PathOf(model);

        LocalModelStatusLabel.Text = "正在用本机模型算三句的相似度…";

        if (!_embeddingRuntime.IsReady)
        {
            LocalModelStatusLabel.Text = "本机向量不可用：" + (_embeddingRuntime.Reason ?? "原因未知");
            return;
        }

        var sentences = new[]
        {
            "预算在本季度增加了百分之十五",
            "这个季度市场预算上调了 15%",
            "明天下午三点在三楼会议室开会",
        };

        var batch = await _embeddingRuntime.EmbedAsync(path, sentences);
        if (!batch.Ok || batch.Vectors.Count < 3)
        {
            LocalModelStatusLabel.Text = "向量计算失败：" + (batch.Error ?? "向量数量不对");
            return;
        }

        var related = VectorMath.Cosine(batch.Vectors[0], batch.Vectors[1]);
        var unrelated = VectorMath.Cosine(batch.Vectors[0], batch.Vectors[2]);
        var dimension = batch.Vectors[0].Length;

        LocalModelStatusLabel.Text =
            $"本机向量可用（{dimension} 维）\n" +
            $"「预算增加」与「预算上调」：{related:0.000}\n" +
            $"「预算增加」与「会议室开会」：{unrelated:0.000}\n" +
            (related > unrelated ? "同义句更接近，向量是有效的。" : "警告：同义句没有更接近，向量可能不可用。");
    }

    private async void OnImportDocument(object? sender, EventArgs e)    {
        try
        {
            // Open file manager to select document
            var result = await FilePicker.PickAsync(new PickOptions
            {
                PickerTitle = "选择文档 (PPT/Word/PDF)",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    { DevicePlatform.Android, new[] { "application/pdf", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "application/vnd.openxmlformats-officedocument.presentationml.presentation" } },
                    { DevicePlatform.iOS, new[] { "com.adobe.pdf", "org.openxmlformats.wordprocessingml.document" } },
                    { DevicePlatform.MacCatalyst, new[] { "com.adobe.pdf", "org.openxmlformats.wordprocessingml.document" } },
                })
            });

            if (result != null)
            {
                var kb = new KnowledgeBaseService();
                var text = await kb.AnalyzeDocumentAsync(result.FullPath);
                KnowledgeStatus.Text = $"已导入: {result.FileName}";
                KnowledgeStatus.TextColor = ThemeColors.ReadColor("Theme.Success");
            }
        }
        catch (Exception ex)
        {
            KnowledgeStatus.Text = $"错误: {ex.Message}";
            KnowledgeStatus.TextColor = ThemeColors.ReadColor("Theme.Error");
        }
    }

    // ══════════════════════════════════════════════════════════════
    //  外观：纸 / 墨 两套主题
    // ══════════════════════════════════════════════════════════════

    /// <summary>
    /// 主题按钮点了之后立刻切换 —— 主题就是一个视觉偏好，让人先看效果再决定
    /// 是不是要保存，比挑一个下拉框再点保存强。
    /// </summary>
    private void OnThemeSelected(object? sender, EventArgs e)
    {
        if (sender is not Button button) return;

        var theme = button.AutomationId switch
        {
            "ThemeInk" => FairyTheme.Ink,
            _ => FairyTheme.Paper,
        };

        ThemeManager.SetTheme(theme);
        ApplyThemeSelection(theme);
    }

    /// <summary>
    /// 把当前主题标在对应的按钮上：选中的是强调色，其余是普通面。
    /// 切换主题后这些颜色要重刷，所以用的是当前主题的资源而不是写死的值。
    /// </summary>
    private void ApplyThemeSelection(FairyTheme theme)
    {
        var accent = ThemeColors.ReadColor("Theme.Accent");
        var onAccent = ThemeColors.ReadColor("Theme.TextOnAccent");
        var surface = ThemeColors.ReadColor("Theme.SurfaceRaised");
        var secondary = ThemeColors.ReadColor("Theme.TextSecondary");

        void Style(Button button, bool selected)
        {
            button.BackgroundColor = selected ? accent : surface;
            button.TextColor = selected ? onAccent : secondary;
        }

        Style(ThemePaperButton, theme == FairyTheme.Paper);
        Style(ThemeInkButton, theme == FairyTheme.Ink);

        ThemeDescriptionLabel.Text = FairyThemeInfo.Description(theme);
    }

    // ══════════════════════════════════════════════════════════════
    //  软件更新：与 App 共用同一个 SignedUpdateService 实例。
    //  这里只显示状态与按钮；发现新版本/安装提示只由 App 弹一次，
    //  避免两处同时弹窗。
    // ══════════════════════════════════════════════════════════════

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _updates.StateChanged -= OnUpdateStateChanged;
        _updates.StateChanged += OnUpdateStateChanged;
        _updates.DownloadProgress -= OnUpdateDownloadProgress;
        _updates.DownloadProgress += OnUpdateDownloadProgress;
        RefreshUpdateUi();
    }

    protected override void OnDisappearing()
    {
        _updates.StateChanged -= OnUpdateStateChanged;
        _updates.DownloadProgress -= OnUpdateDownloadProgress;
        base.OnDisappearing();
    }

    private void OnUpdateStateChanged(object? sender, EventArgs e) =>
        MainThread.BeginInvokeOnMainThread(RefreshUpdateUi);

    private void OnUpdateDownloadProgress(object? sender, UpdateDownloadProgress progress) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!_updates.IsDownloading) return;
            UpdateProgressBar.IsVisible = true;
            UpdateProgressLabel.IsVisible = true;
            if (_updates.DownloadTotalBytes is > 0)
            {
                UpdateProgressBar.Progress = _updates.DownloadProgressFraction ?? 0;
                UpdateProgressLabel.Text =
                    $"已下载 {FormatBytes(progress.BytesReceived)} / {FormatBytes(_updates.DownloadTotalBytes.Value)}";
            }
            else
            {
                UpdateProgressBar.Progress = 0;
                UpdateProgressLabel.Text = $"已下载 {FormatBytes(progress.BytesReceived)}";
            }
        });

    private void RefreshUpdateUi()
    {
        try
        {
            _loadingUpdateUi = true;
            try { AutoUpdateCheckBox.IsChecked = _updates.AutoUpdateEnabled; }
            finally { _loadingUpdateUi = false; }

            UpdateCurrentVersionLabel.Text = $"当前版本：{ProductVersion.DisplayFor(_updates.CurrentVersion)}";

            var downloading = _updates.IsDownloading;
            var checking = _updates.IsChecking;
            var ready = _updates.IsReady && _updates.ReadyPath is { } readyPath && File.Exists(readyPath);
            var available = _updates.AvailableVersion is not null && _updates.Status == "available";

            UpdateProgressBar.IsVisible = downloading;
            UpdateProgressLabel.IsVisible = downloading;
            if (downloading)
            {
                UpdateProgressBar.Progress = _updates.DownloadProgressFraction ?? 0;
                UpdateProgressLabel.Text = _updates.DownloadTotalBytes is > 0
                    ? $"已下载 {FormatBytes(_updates.DownloadReceivedBytes)} / {FormatBytes(_updates.DownloadTotalBytes.Value)}"
                    : $"已下载 {FormatBytes(_updates.DownloadReceivedBytes)}";
            }
            else
            {
                UpdateProgressBar.Progress = 0;
                UpdateProgressLabel.Text = "";
            }

            UpdateCheckButton.IsEnabled = !downloading && !checking && !_updateActionBusy;
            UpdateCheckButton.Text = checking ? "检查中…" : "检查更新";
            UpdateDownloadButton.IsVisible = available && !ready;
            UpdateDownloadButton.IsEnabled = available && !downloading && !checking && !_updateActionBusy;
            UpdateInstallButton.IsVisible = ready;

            UpdateStatusLabel.Text = BuildUpdateStatus(ready, downloading);
            UpdateStatusLabel.TextColor = ready || _updates.Status == "current"
                ? ThemeColors.ReadColor("Theme.Success")
                : _updates.Status is "error" or "key-mismatch" or "uncomparable"
                    ? ThemeColors.ReadColor("Theme.Error")
                    : ThemeColors.ReadColor("Theme.TextSecondary");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SettingsPage update UI error: {ex}");
        }
    }

    private string BuildUpdateStatus(bool ready, bool downloading)
    {
        var version = _updates.ReadyVersion ?? _updates.AvailableVersion;
        var versionLabel = ProductVersion.DisplayFor(version);
        if (downloading)
            return version is null ? "正在下载更新…" : $"正在下载更新 {versionLabel}…";

        if (ready)
        {
            var text = $"已下载并校验 {versionLabel}，可以安装。点「安装更新」会打开系统安装器；Android 不允许静默安装，需要你确认。";
            if (_updates.Status == "error" && _updates.LastError is { Length: > 0 })
                text += $"（最近一次检查失败：{_updates.LastError}）";
            return text;
        }

        if (!_updates.HasChecked && !_updates.IsChecking)
            return "尚未检查更新。点「检查更新」获取最新版本。";
        if (_updates.IsChecking)
            return "正在检查更新…";

        return _updates.Status switch
        {
            "available" when _updates.AutoUpdateEnabled && _updates.LastError is { Length: > 0 } =>
                $"发现新版本 {versionLabel}，但自动下载失败：{_updates.LastError} 可点「下载更新」重试。",
            "available" when _updates.AutoUpdateEnabled =>
                $"发现新版本 {versionLabel}，正在准备下载…",
            "available" =>
                $"发现新版本 {versionLabel}。自动更新已关闭，点「下载更新」手动下载并校验。",
            "current" => $"已是最新版本（{ProductVersion.DisplayFor(_updates.CurrentVersion)}）。",
            "uncomparable" => _updates.LastError ?? $"无法比较版本号（当前 {ProductVersion.DisplayFor(_updates.CurrentVersion)}），已停止更新检查。",
            "key-mismatch" => _updates.LastError ?? "更新配置中的公钥与本应用固定的公钥不一致，已停止更新检查。",
            "error" => $"检查更新失败：{_updates.LastError ?? "网络或清单校验失败"}",
            "disabled" => "更新检查未启用：没有找到可用的更新配置（内置 updates.json 可能缺失）。",
            _ => "尚未检查更新。",
        };
    }

    private async void OnAutoUpdateChanged(object? sender, CheckedChangedEventArgs e)
    {
        if (_loadingUpdateUi) return;
        try
        {
            _updates.SetAutoUpdate(e.Value);
        }
        catch (Exception ex)
        {
            _loadingUpdateUi = true;
            try { AutoUpdateCheckBox.IsChecked = _updates.AutoUpdateEnabled; }
            finally { _loadingUpdateUi = false; }
            await DisplayAlertAsync("自动更新", "没能保存自动更新开关：" + ex.Message, "知道了");
            return;
        }

        RefreshUpdateUi();
        // Turning the switch on while a verified new version is already known starts the download
        // right away; turning it off leaves any existing manual download/install path untouched.
        if (e.Value && _updates.AvailableVersion is not null && !_updates.IsReady && !_updates.IsDownloading)
            await DownloadFromCardAsync();
    }

    private async void OnCheckUpdateClicked(object? sender, EventArgs e)
    {
        if (_updateActionBusy || _updates.IsChecking || _updates.IsDownloading) return;
        _updateActionBusy = true;
        RefreshUpdateUi();
        try
        {
            // Auto-update on: check and download. Auto-update off: check only; the app shows the
            // "new version available" notice and the user can download with the button below.
            await _updates.CheckAndDownloadAsync();
        }
        catch (OperationCanceledException)
        {
            // Leaving the app cancels the pass; partial downloads are cleaned up by the service.
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("检查更新", "检查更新失败：" + ex.Message, "知道了");
        }
        finally
        {
            _updateActionBusy = false;
            RefreshUpdateUi();
        }
    }

    private async void OnDownloadUpdateClicked(object? sender, EventArgs e) => await DownloadFromCardAsync();

    private async Task DownloadFromCardAsync()
    {
        if (_updateActionBusy || _updates.IsDownloading || _updates.IsChecking) return;
        _updateActionBusy = true;
        RefreshUpdateUi();
        try
        {
            await _updates.DownloadAsync();
        }
        catch (OperationCanceledException)
        {
            // Cancelled by app stop/dispose; the service removed the partial file.
        }
        catch (Exception ex)
        {
            // Manual download: report the readable failure here; the app only alerts on automatic
            // download failures, so the user does not get the same error twice.
            await DisplayAlertAsync("下载更新", ex.Message, "知道了");
        }
        finally
        {
            _updateActionBusy = false;
            RefreshUpdateUi();
        }
    }

    private async void OnInstallUpdateClicked(object? sender, EventArgs e)
    {
        var path = _updates.ReadyPath;
        if (path is null || !File.Exists(path))
        {
            await DisplayAlertAsync("安装更新", "更新安装包不存在，请重新下载后再安装。", "知道了");
            return;
        }

        // Re-hash right before installation: a staged APK replaced on disk must not reach the
        // system installer as a "verified" update.
        if (!await _updates.VerifyReadyAsync())
        {
            _updates.DiscardReady();
            RefreshUpdateUi();
            await DisplayAlertAsync("安装更新", "更新安装包校验失败（可能已损坏或被替换），请重新下载后再安装。", "知道了");
            return;
        }

        var result = _installer.Install(path);
        if (result.Status == UpdateInstallStatus.Started)
        {
            // System installer is now on top; Android asks the user to confirm there.
            UpdateStatusLabel.Text = "已打开系统安装器，请在系统界面确认安装。安装完成后重新打开应用即可使用新版本。";
            return;
        }
        // Missing "install unknown apps" permission (settings screen was opened), no installer,
        // or a failure: all carry a readable message.
        await DisplayAlertAsync("安装更新", result.Message, "知道了");
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.00} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):0.0} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0} KB";
        return $"{bytes} B";
    }
}
