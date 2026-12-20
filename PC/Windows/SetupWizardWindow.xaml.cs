using System.IO;
using System.Windows;
using MyAiAssistant.Services;

namespace MyAiAssistant.Windows;

public partial class SetupWizardWindow : Window
{
    private readonly Services.Messaging.MessagingAccountStore _accountStore = new();
    private int _currentStep = 1;
    private const int TotalSteps = 13;


    public SetupWizardWindow()
    {
        InitializeComponent();
        // Events already connected in XAML — no double hookup needed
        EnableCustomPlatformCheckBox.Checked += (_, _) => UpdateCustomPlatformVisibility(true);
        EnableCustomPlatformCheckBox.Unchecked += (_, _) => UpdateCustomPlatformVisibility(false);
        LoadMessagingPlatforms();
        RenderAccounts();
    }







    private readonly Dictionary<string, System.Windows.Controls.Control> _credentialInputs = new();

    private void LoadMessagingPlatforms()
    {
        if (PlatformPicker is null) return;
        PlatformPicker.Items.Clear();
        foreach (var kind in Enum.GetValues<Services.Messaging.PlatformKind>())
        {
            // WebChat is config.json-only: it must not appear in the setup wizard's picker.
            if (Services.Messaging.MessagingAccountService.IsImplemented(kind) &&
                !Services.Messaging.MessagingAccountService.IsConfigOnly(kind))
                PlatformPicker.Items.Add(kind.ToString());
        }
        if (PlatformPicker.Items.Count > 0) PlatformPicker.SelectedIndex = 0;
        RenderCredentialInputs();
    }

    private void OnPlatformSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        RenderCredentialInputs();

    /// <summary>凭据字段随平台变化：Telegram 一个 Token，QQ 走插件终端无需在此填写。</summary>
    private void RenderCredentialInputs()
    {
        if (CredentialFieldHost is null) return;
        CredentialFieldHost.Children.Clear();
        _credentialInputs.Clear();

        if (PlatformPicker?.SelectedItem is not string platformText ||
            !Enum.TryParse<Services.Messaging.PlatformKind>(platformText, out var platform))
            return;

        var fields = Services.Messaging.MessagingAccountService.RequiredFields(platform);
        if (fields.Count == 0)
        {
            CredentialFieldHost.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = "该平台无需在此填写凭据：认证在它自己的终端/控制台里完成。",
                Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x66, 0x66, 0x66)),
                FontSize = 10,
                TextWrapping = System.Windows.TextWrapping.Wrap
            });
            return;
        }

        foreach (var field in fields)
        {
            CredentialFieldHost.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = field.Label,
                Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0xAA, 0xAA, 0xAA)),
                FontSize = 11,
                Margin = new System.Windows.Thickness(0, 4, 0, 2)
            });

            System.Windows.Controls.Control input = field.IsSecret
                ? new System.Windows.Controls.PasswordBox()
                : new System.Windows.Controls.TextBox();

            input.Height = 30;
            input.FontSize = 12;
            input.Padding = new System.Windows.Thickness(8, 4, 8, 4);
            input.Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0x2A, 0x2A, 0x3E));
            input.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0xDD, 0xDD, 0xDD));
            input.BorderBrush = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0x44, 0x44, 0x44));
            input.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;

            _credentialInputs[field.Key] = input;
            CredentialFieldHost.Children.Add(input);
        }
    }

    private void RenderAccounts()
    {
        if (AccountListHost is null) return;
        AccountListHost.Children.Clear();
        // Hand-configured WebChat accounts are not shown here either: the wizard never manages them.
        foreach (var account in _accountStore.List()
                     .Where(a => !Services.Messaging.MessagingAccountService.IsConfigOnly(a.Platform)))
        {
            AccountListHost.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = $"{account.DisplayName} · {account.PlatformName} · {(account.HasAllCredentials ? "凭据齐全" : "缺少：" + string.Join("、", account.MissingFields))}",
                Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0xAA, 0xAA, 0xAA)),
                FontSize = 11,
                Margin = new System.Windows.Thickness(0, 2, 0, 0)
            });
        }
    }

    private void OnAddMessagingAccount(object sender, RoutedEventArgs e)
    {
        if (PlatformPicker?.SelectedItem is not string platformText ||
            !Enum.TryParse<Services.Messaging.PlatformKind>(platformText, out var platform))
        {
            AccountListHeader.Text = "请先选择平台。";
            return;
        }

        var credentials = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, input) in _credentialInputs)
        {
            var value = input switch
            {
                System.Windows.Controls.PasswordBox password => password.Password,
                System.Windows.Controls.TextBox textBox => textBox.Text,
                _ => ""
            };
            if (!string.IsNullOrWhiteSpace(value)) credentials[key] = value.Trim();
        }

        var (ok, message, _) = _accountStore.Add(platform, AccountNameBox?.Text ?? "", credentials);
        AccountListHeader.Text = message;
        AccountListHeader.Foreground = ok
            ? System.Windows.Media.Brushes.LimeGreen
            : System.Windows.Media.Brushes.OrangeRed;

        if (ok)
        {
            foreach (var input in _credentialInputs.Values)
            {
                if (input is System.Windows.Controls.PasswordBox password) password.Password = "";
                else if (input is System.Windows.Controls.TextBox textBox) textBox.Text = "";
            }
            RenderAccounts();
        }
    }

    private void OnLLMProviderChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (LLMProviderCombo == null || LLMEndpointCombo == null) return;
        var provider = (LLMProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        LLMEndpointCombo.Items.Clear();
        var endpoints = provider switch
        {
            "Kimi (月之暗面)" => new[] { "https://api.moonshot.cn/v1/chat/completions" },
            "DeepSeek" => new[] { "https://api.deepseek.com/v1/chat/completions" },
            "MiMo (小米)" => new[] { "https://api.xiaomimimo.com/v1/chat/completions" },
            "MiMo TokenPlan (小米)" => new[] { "https://token-plan-cn.xiaomimimo.com/v1/chat/completions" },
            "OpenAI" => new[] { "https://api.openai.com/v1/chat/completions" },
            "OpenRouter" => new[] { "https://openrouter.ai/api/v1/chat/completions" },
            "Ollama (本地)" => new[] { "http://localhost:11434/v1/chat/completions" },
            _ => new[] { "" }
        };
        foreach (var ep in endpoints) LLMEndpointCombo.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = ep });
        if (LLMEndpointCombo.Items.Count > 0) LLMEndpointCombo.SelectedIndex = 0;

        LLMModelNameBox.Text = provider switch
        {
            "Kimi (月之暗面)" => "kimi-k2.6",
            "DeepSeek" => "deepseek-chat",
            "MiMo (小米)" or "MiMo TokenPlan (小米)" => "mimo-v2.5",
            "OpenAI" => "gpt-4o-mini",
            "OpenRouter" => "openai/gpt-4o-mini",
            "Ollama (本地)" => "llama3",
            _ => ""
        };
    }

    private void OnVisionProviderChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (VisionProviderCombo == null || VisionEndpointCombo == null) return;
        var provider = (VisionProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        VisionEndpointCombo.Items.Clear();
        var endpoints = provider switch
        {
            "OpenAI (GPT-4o)" => new[] { "https://api.openai.com/v1/chat/completions" },
            "Google Gemini" => new[] { "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions" },
            "DeepSeek" => new[] { "https://api.deepseek.com/v1/chat/completions" },
            "MiMo (小米)" => new[] { "https://api.xiaomimimo.com/v1/chat/completions" },
            "MiMo TokenPlan (小米)" => new[] { "https://token-plan-cn.xiaomimimo.com/v1/chat/completions" },
            "OpenRouter" => new[] { "https://openrouter.ai/api/v1/chat/completions" },
            "Azure OpenAI" => new[] { "https://{resource}.openai.azure.com/openai/deployments/{deployment}/chat/completions" },
            _ => new[] { "" }
        };
        foreach (var ep in endpoints) VisionEndpointCombo.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = ep });
        if (VisionEndpointCombo.Items.Count > 0) VisionEndpointCombo.SelectedIndex = 0;

        VisionModelNameBox.Text = provider switch
        {
            "OpenAI (GPT-4o)" => "gpt-4o-mini",
            "Google Gemini" => "gemini-2.0-flash",
            "DeepSeek" => "deepseek-chat",
            "MiMo (小米)" or "MiMo TokenPlan (小米)" => "mimo-v2.5",
            "OpenRouter" => "openai/gpt-4o-mini",
            _ => ""
        };
    }

    private void OnTTSProviderChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (TTSProviderCombo == null || TTSEndpointCombo == null) return;
        var selected = (TTSProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";

        TTSEndpointCombo.Items.Clear();
        var endpoints = selected switch
        {
            "MiMo-V2.5-TTS" => new[] { "https://api.xiaomimimo.com/v1/audio/speech" },
            "MiMo TokenPlan (小米)" => new[] { "https://token-plan-cn.xiaomimimo.com/v1/audio/speech" },
            "OpenAI TTS" => new[] { "https://api.openai.com/v1/audio/speech" },
            "Microsoft Azure TTS" => new[] { "https://{region}.tts.speech.microsoft.com/cognitiveservice/v1" },
            "Google TTS" => new[] { "https://texttospeech.googleapis.com/v1/text:synthesize" },
            "GPT-SoVITS (语音克隆)" => new[] { "http://localhost:9880/tts" },
            "OpenRouter" => new[] { "https://openrouter.ai/api/v1/audio/speech" },
            _ => new[] { "" }
        };
        foreach (var ep in endpoints) TTSEndpointCombo.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = ep });
        if (TTSEndpointCombo.Items.Count > 0) TTSEndpointCombo.SelectedIndex = 0;

        TTSModelNameBox.Text = selected switch
        {
            "MiMo-V2.5-TTS" or "MiMo TokenPlan (小米)" => "mi-tts-v2.5",
            "OpenAI TTS" => "tts-1",
            "OpenRouter" => "openai/tts-1",
            _ => ""
        };

        var isGptSoVits = selected.Contains("GPT-SoVITS");
        var visibility = isGptSoVits ? Visibility.Visible : Visibility.Collapsed;
        VoiceCloneHint.Visibility = visibility;
        VoiceCloneFileHint.Visibility = visibility;
        VoiceCloneFileGrid.Visibility = visibility;
        VoiceClonePromptHint.Visibility = visibility;
        VoiceClonePromptTextBox.Visibility = visibility;
        VoiceCloneLangHint.Visibility = visibility;
        VoiceCloneLangCombo.Visibility = visibility;
    }

    private void UpdateCustomPlatformVisibility(bool visible)
    {
        var v = visible ? Visibility.Visible : Visibility.Collapsed;
        CustomTextUrlHint.Visibility = v;
        CustomTextBaseUrlBox.Visibility = v;
        CustomTextModelHint.Visibility = v;
        CustomTextModelBox.Visibility = v;
        CustomMultimodalHint.Visibility = v;
        CustomMultimodalBaseUrlBox.Visibility = v;
        CustomMultimodalModelBox.Visibility = v;
    }

    private void OnBrowseVoiceClone(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择参考音频文件 (用于GPT-SoVITS语音克隆)",
            Filter = "音频文件 (*.wav;*.mp3;*.ogg;*.flac)|*.wav;*.mp3;*.ogg;*.flac|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true)
        {
            VoiceCloneAudioPathBox.Text = dialog.FileName;
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_currentStep > 1)
        {
            _currentStep--;
            UpdateUI();
        }
    }

    private bool _llmTestPassed;
    private bool _visionTestPassed;

    /// <summary>
    /// A blank main-model key still works at runtime when Pi is logged in; the wizard's test button
    /// has to resolve the same fallback or it would report a failure the app would never hit.
    /// </summary>
    private static string ResolveLlmApiKey(string baseUrl, string provider, string typedKey)
    {
        var key = typedKey.Trim();
        return key.Length > 0 ? key : PiAuthKeySource.GetApiKey(baseUrl, provider) ?? "";
    }

    private async void OnTestLLM(object sender, RoutedEventArgs e)
    {
        var baseUrl = (LLMEndpointCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        var provider = (LLMProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        var model = LLMModelNameBox.Text.Trim();
        var apiKey = ResolveLlmApiKey(baseUrl, provider, LLMApiKeyBox.Text);

        ModelTestSummary.Text = "测试中...";
        ModelTestSummary.Foreground = System.Windows.Media.Brushes.Yellow;

        var tester = new ModelTestService();
        var result = await tester.TestLlmAsync(baseUrl, model, apiKey);

        _llmTestPassed = result.Success;
        ModelTestSummary.Text = result.Success
            ? $"✓ {result.Message} ({result.LatencyMs}ms)"
            : $"✗ {result.Message}";
        ModelTestSummary.Foreground = result.Success
            ? System.Windows.Media.Brushes.LimeGreen
            : System.Windows.Media.Brushes.OrangeRed;
    }

    private async void OnTestAllModels(object sender, RoutedEventArgs e)
    {
        ModelTestSummary.Text = "测试中...";
        ModelTestSummary.Foreground = System.Windows.Media.Brushes.Yellow;

        var tester = new ModelTestService();
        var results = new List<string>();

        // Test LLM
        var llmUrl = (LLMEndpointCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        var llmProvider = (LLMProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        var llmResult = await tester.TestLlmAsync(llmUrl, LLMModelNameBox.Text.Trim(),
            ResolveLlmApiKey(llmUrl, llmProvider, LLMApiKeyBox.Text));
        results.Add($"LLM: {(llmResult.Success ? "✓" : "✗")} {llmResult.Message}");

        // Test Vision
        var visUrl = (VisionEndpointCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        var visResult = await tester.TestVisionAsync(visUrl, VisionModelNameBox.Text.Trim(), VisionApiKeyBox.Text.Trim());
        results.Add($"视觉: {(visResult.Success ? "✓" : "✗")} {visResult.Message}");

        // Test TTS (optional)
        var ttsUrl = (TTSEndpointCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        if (!string.IsNullOrWhiteSpace(TTSModelNameBox.Text))
        {
            var ttsResult = await tester.TestTtsAsync(ttsUrl, TTSModelNameBox.Text.Trim(), TTSApiKeyBox.Text.Trim());
            results.Add($"TTS: {(ttsResult.Success ? "✓" : "✗")} {ttsResult.Message}");
        }

        var allPassed = llmResult.Success && visResult.Success;
        ModelTestSummary.Text = string.Join("\n", results);
        ModelTestSummary.Foreground = allPassed
            ? System.Windows.Media.Brushes.LimeGreen
            : System.Windows.Media.Brushes.OrangeRed;

        _llmTestPassed = llmResult.Success;
        _visionTestPassed = visResult.Success;
    }

    private async void OnTestVision(object sender, RoutedEventArgs e)
    {
        var baseUrl = (VisionEndpointCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        var model = VisionModelNameBox.Text.Trim();
        var apiKey = VisionApiKeyBox.Text.Trim();

        ModelTestSummary.Text = "测试中...";
        ModelTestSummary.Foreground = System.Windows.Media.Brushes.Yellow;

        var tester = new ModelTestService();
        var result = await tester.TestVisionAsync(baseUrl, model, apiKey);

        _visionTestPassed = result.Success;
        ModelTestSummary.Text = result.Success
            ? $"✓ {result.Message} ({result.LatencyMs}ms)"
            : $"✗ {result.Message}";
        ModelTestSummary.Foreground = result.Success
            ? System.Windows.Media.Brushes.LimeGreen
            : System.Windows.Media.Brushes.OrangeRed;
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        // Validate model names on step 2 (dedicated model name step)
        if (_currentStep == 2)
        {
            if (LLMModelNameBox == null || string.IsNullOrWhiteSpace(LLMModelNameBox.Text))
            {
                MessageBox.Show("请填写文本模型名称！", "模型名称必填", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (VisionModelNameBox == null || string.IsNullOrWhiteSpace(VisionModelNameBox.Text))
            {
                MessageBox.Show("请填写视觉模型名称！", "模型名称必填", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        if (_currentStep < TotalSteps)
        {
            _currentStep++;
            UpdateUI();
        }
    }

    private void OnFinishClick(object sender, RoutedEventArgs e)
    {
        SaveConfig();
        MessageBox.Show(
            "配置完成！\n\n" +
            "使用方式：\n" +
            "1. 屏幕顶部中央有一枚玻璃药丸\n" +
            "2. 点药丸 → 展开对话面板，直接打字；或点「语音」说话\n" +
            "3. 点面板右上角的 ✕ → 收回药丸\n" +
            "4. 语音提问的回答会自动朗读；打字提问默认不朗读\n" +
            "   （可在控制中心 → 设置 → 对话 里打开）\n" +
            "5. 说\"看一下屏幕\"可让AI分析屏幕内容\n\n" +
            "按 Alt+Space 可随时显示或收起；退出请从托盘图标菜单操作。",
            "Fairy AI — 使用指南",
            MessageBoxButton.OK, MessageBoxImage.Information);

        DialogResult = true;
        Close();
    }

    private void UpdateUI()
    {
        if (StepIndicator != null)
            StepIndicator.Text = $"步骤 {_currentStep}/{TotalSteps}: {GetStepName(_currentStep)}";

        if (LLMPanel != null) LLMPanel.Visibility = _currentStep == 1 ? Visibility.Visible : Visibility.Collapsed;
        if (ModelNamePanel != null) ModelNamePanel.Visibility = _currentStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        if (VisionPanel != null) VisionPanel.Visibility = _currentStep == 3 ? Visibility.Visible : Visibility.Collapsed;
        if (ASRPanel != null) ASRPanel.Visibility = _currentStep == 4 ? Visibility.Visible : Visibility.Collapsed;
        if (TTSPanel != null) TTSPanel.Visibility = _currentStep == 5 ? Visibility.Visible : Visibility.Collapsed;
        if (FallbackLLMPanel != null) FallbackLLMPanel.Visibility = _currentStep == 6 ? Visibility.Visible : Visibility.Collapsed;
        if (LocalVisionPanel != null) LocalVisionPanel.Visibility = _currentStep == 7 ? Visibility.Visible : Visibility.Collapsed;
        if (Live2DPanel != null) Live2DPanel.Visibility = _currentStep == 8 ? Visibility.Visible : Visibility.Collapsed;
        if (PersonalityPanel != null) PersonalityPanel.Visibility = _currentStep == 9 ? Visibility.Visible : Visibility.Collapsed;
        if (WakeWordPanel != null) WakeWordPanel.Visibility = _currentStep == 10 ? Visibility.Visible : Visibility.Collapsed;
        if (CustomPlatformPanel != null) CustomPlatformPanel.Visibility = _currentStep == 11 ? Visibility.Visible : Visibility.Collapsed;
        if (SkillsPanel != null) SkillsPanel.Visibility = _currentStep == 12 ? Visibility.Visible : Visibility.Collapsed;
        if (BotLoginPanel != null) BotLoginPanel.Visibility = _currentStep == 13 ? Visibility.Visible : Visibility.Collapsed;

        if (BackBtn != null) BackBtn.Visibility = _currentStep > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (NextBtn != null) NextBtn.Visibility = _currentStep < TotalSteps ? Visibility.Visible : Visibility.Collapsed;
        if (FinishBtn != null) FinishBtn.Visibility = _currentStep == TotalSteps ? Visibility.Visible : Visibility.Collapsed;
    }

    private string GetStepName(int step) => step switch
    {
        1 => "文本模型提供商",
        2 => "★ 模型名称",
        3 => "视觉模型",
        4 => "语音识别",
        5 => "语音合成",
        6 => "备用模型",
        7 => "离线视觉",
        8 => "Live2D",
        9 => "AI人格",
        10 => "唤醒词与界面",
        11 => "自定义平台",
        12 => "AI技能",
        13 => "账号登录",
        _ => ""
    };

    private void SaveConfig()
    {
        var config = new AppConfig
        {
            LLM = new LLMConfig
            {
                Provider = (LLMProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Kimi",
                ApiKey = LLMApiKeyBox.Text.Trim(),
                Model = LLMModelNameBox.Text.Trim()
            },
            Vision = new VisionConfig
            {
                Provider = (VisionProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "OpenAI",
                ApiKey = VisionApiKeyBox.Text.Trim(),
                Model = VisionModelNameBox.Text.Trim()
            },
            ASR = new ASRConfig
            {
                Provider = (ASRProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "MiMo",
                ApiKey = ASRApiKeyBox.Text.Trim()
            },
            TTS = new TTSConfig
            {
                Provider = (TTSProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "MiMo",
                ApiKey = TTSApiKeyBox.Text.Trim(),
                Model = TTSModelNameBox.Text.Trim(),
                Voice = (TTSVoiceCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "茉莉",
                VoiceCloneAudioPath = VoiceCloneAudioPathBox.Text.Trim(),
                VoiceClonePromptText = VoiceClonePromptTextBox.Text.Trim(),
                VoiceCloneLang = (VoiceCloneLangCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "zh"
            },
            FallbackLLM = new LLMConfig
            {
                Provider = (FallbackLLMProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Kimi",
                ApiKey = FallbackLLMApiKeyBox.Text.Trim()
            },
            LocalVision = new LocalVisionConfig
            {
                Enabled = EnableLocalVisionCheckBox.IsChecked ?? false,
                ModelName = (LocalVisionModelCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString()?.Split(' ')[0] ?? "llava-phi3"
            }
        };

        // Use user-selected endpoint from dropdown (not preset lookup)
        config.LLM.BaseUrl = (LLMEndpointCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        config.Vision.BaseUrl = (VisionEndpointCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        config.TTS.BaseUrl = (TTSEndpointCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";

        // Vision base URL already set from dropdown above

        // Set ASR base URL
        var asrPreset = ConfigManager.GetAsrProviderInfo(config.ASR.Provider);
        if (asrPreset.HasValue)
        {
            config.ASR.BaseUrl = asrPreset.Value.BaseUrl;
        }

        // TTS base URL already set from dropdown above

        // Set fallback LLM base URL (keep user-entered model name)
        var fallbackLLMInfo = ConfigManager.GetProviderInfo(config.FallbackLLM.Provider);
        if (fallbackLLMInfo.HasValue)
        {
            config.FallbackLLM.BaseUrl = fallbackLLMInfo.Value.BaseUrl;
            if (string.IsNullOrWhiteSpace(config.FallbackLLM.Model))
                config.FallbackLLM.Model = fallbackLLMInfo.Value.Model;
        }

        // Set local vision model path
        var localVisionInfo = ConfigManager.GetLocalVisionModelInfo(config.LocalVision.ModelName);
        if (localVisionInfo.HasValue)
        {
            config.LocalVision.ModelPath = localVisionInfo.Value.ModelPath;
        }

        // Personality
        config.Personality.SystemPrompt = PersonalityPromptBox.Text.Trim();
        config.Personality.IsGameCharacter = IsGameCharacterCheckBox.IsChecked ?? false;
        config.Personality.GameCharacterName = GameCharacterNameBox.Text.Trim();

        // Wake word & UI
        config.WakeWord.WakeWord = WakeWordBox.Text.Trim();
        config.IslandUI.ShowInputBox = ShowInputBoxCheckBox.IsChecked ?? true;
        config.Context.Enabled = EnableContextCompressionCheckBox.IsChecked ?? true;
        config.Performance.Mode = (PerformanceModeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString()?.ToLowerInvariant() ?? "balanced";

        // Custom platform
        config.CustomPlatform.Enabled = EnableCustomPlatformCheckBox.IsChecked ?? false;
        if (config.CustomPlatform.Enabled)
        {
            config.CustomPlatform.TextBaseUrl = CustomTextBaseUrlBox.Text.Trim();
            config.CustomPlatform.TextModel = CustomTextModelBox.Text.Trim();
            config.CustomPlatform.MultimodalBaseUrl = CustomMultimodalBaseUrlBox.Text.Trim();
            config.CustomPlatform.MultimodalModel = CustomMultimodalModelBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(config.CustomPlatform.MultimodalModel))
                config.CustomPlatform.MultimodalEnabled = true;
        }

        // Skills selection
        var selectedSkills = new List<string>();
        if (SkillSummarize.IsChecked == true) selectedSkills.Add("summarize");
        if (SkillTranslate.IsChecked == true) selectedSkills.Add("translate");
        if (SkillCode.IsChecked == true) selectedSkills.Add("code");
        if (SkillEmail.IsChecked == true) selectedSkills.Add("email");
        if (SkillBrainstorm.IsChecked == true) selectedSkills.Add("brainstorm");
        if (SkillAnalyze.IsChecked == true) selectedSkills.Add("analyze");

        // Deploy selected skills
        var skillsDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "skills");
        var targetSkillsDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FairyAI", "skills");
        System.IO.Directory.CreateDirectory(targetSkillsDir);

        foreach (var skill in selectedSkills)
        {
            var src = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "BlenderAddon", "skills", skill + ".md");
            // Also check installer skills folder
            var installerSkills = System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "skills", skill + ".md");
            if (System.IO.File.Exists(installerSkills))
            {
                System.IO.File.Copy(installerSkills,
                    System.IO.Path.Combine(targetSkillsDir, skill + ".md"), overwrite: true);
            }
        }


        // Set Live2D config
        config.Live2D = new Live2DConfig
        {
            Enabled = EnableLive2DCheckBox.IsChecked ?? false,
            ModelFolder = Live2DModelPathBox.Text.Trim()
        };

        // Auto-detect model3.json in the folder
        if (config.Live2D.Enabled && !string.IsNullOrWhiteSpace(config.Live2D.ModelFolder))
        {
            var modelDir = config.Live2D.ModelFolder;
            if (Directory.Exists(modelDir))
            {
                var modelJson = Directory.GetFiles(modelDir, "*.model3.json").FirstOrDefault()
                              ?? Directory.GetFiles(modelDir, "*.model.json").FirstOrDefault();
                if (modelJson != null)
                    config.Live2D.ModelJsonPath = modelJson;
            }
        }

        ConfigManager.Save(config);
    }

    private void OnBrowseLive2D(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 Live2D 模型文件 (model3.json)",
            Filter = "Live2D Model (*.model3.json;*.model.json)|*.model3.json;*.model.json|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true)
        {
            // Use the parent directory as model folder
            var modelPath = dialog.FileName;
            var modelDir = Path.GetDirectoryName(modelPath);
            if (modelDir != null)
            {
                Live2DModelPathBox.Text = modelDir;
                EnableLive2DCheckBox.IsChecked = true;
            }
        }
    }
}
