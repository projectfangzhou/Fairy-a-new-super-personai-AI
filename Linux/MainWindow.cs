using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MyAiAssistant.Services.Theme;

namespace FairyAI.Linux;

/// <summary>
/// The Linux window.
///
/// It is built in code rather than XAML for one reason: every colour comes from the shared
/// <see cref="ThemeCatalog"/>, so the Linux client cannot drift into a third palette. Switching the
/// theme re-runs the same builder, which is also how the paper/ink switch is verified.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly LinuxConfig _config;
    private readonly ChatSession _session = new();
    private readonly IChatTransport _transport = new HttpChatTransport();
    private LocalDashboard? _dashboard;

    private readonly StackPanel _transcript = new() { Spacing = 10 };
    private readonly TextBox _input;
    private readonly TextBlock _status;
    private readonly TextBlock _platform;

    private ThemePalette _palette;

    public MainWindow(LinuxConfig config)
    {
        _config = config;
        _palette = ThemeCatalog.For(config.Appearance.ThemeValue);

        Title = "仙灵 · Linux";
        Width = 980;
        Height = 720;
        MinWidth = 720;
        MinHeight = 520;
        Background = Brush(_palette.Bg);

        _input = new TextBox
        {
            Watermark = "说点什么，回车发送",
            AcceptsReturn = false,
            MinHeight = 40,
            FontSize = 14,
        };
        _input.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) await SendAsync();
        };

        _status = new TextBlock { FontSize = 12, Foreground = Brush(_palette.TextMuted), TextWrapping = TextWrapping.Wrap };
        _platform = new TextBlock { FontSize = 12, Foreground = Brush(_palette.TextMuted), TextWrapping = TextWrapping.Wrap };

        Content = BuildLayout();
        RefreshPlatformText();

        if (config.Update.CheckAutomatically) StartUpdateCheck();

        Opened += (_, _) => _input.Focus();
    }

    private Control BuildLayout()
    {
        var send = new Button { Content = "发送", Padding = new Thickness(18, 8), FontSize = 14 };
        send.Click += async (_, _) => await SendAsync();

        var clear = new Button { Content = "清空", Padding = new Thickness(14, 8), FontSize = 13 };
        clear.Click += (_, _) =>
        {
            _session.Clear();
            _transcript.Children.Clear();
            SetStatus("对话已清空。");
        };

        var theme = new Button { Content = _config.Appearance.ThemeValue == FairyTheme.Paper ? "换到墨色" : "换到纸色", Padding = new Thickness(14, 8), FontSize = 13 };
        theme.Click += (_, _) => ToggleTheme();

        var settings = new Button { Content = "设置", Padding = new Thickness(14, 8), FontSize = 13 };
        settings.Click += (_, _) => ShowSettings();

        var chat = new Button { Content = "对话", Padding = new Thickness(14, 8), FontSize = 13 };
        chat.Click += (_, _) => ShowChat();

        var top = new DockPanel
        {
            LastChildFill = false,
            Margin = new Thickness(24, 18, 24, 8),
        };
        var title = new TextBlock
        {
            Text = "仙灵",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0),
        };
        DockPanel.SetDock(title, Dock.Left);
        top.Children.Add(title);

        foreach (var button in new[] { chat, settings, theme }.Reverse())
        {
            button.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(button, Dock.Right);
            top.Children.Add(button);
        }
        clear.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(clear, Dock.Right);
        top.Children.Add(clear);
        _status.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(_status);

        var inputRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(24, 8, 24, 20)
        };
        Grid.SetColumn(_input, 0);
        send.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(send, 1);
        inputRow.Children.Add(_input);
        inputRow.Children.Add(send);

        var scroller = new ScrollViewer
        {
            Content = _transcript,
            Padding = new Thickness(24, 8, 24, 8),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };

        var body = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(inputRow, Dock.Bottom);
        DockPanel.SetDock(_platform, Dock.Bottom);
        _platform.Margin = new Thickness(24, 0, 24, 6);
        body.Children.Add(top);
        body.Children.Add(inputRow);
        body.Children.Add(_platform);
        body.Children.Add(scroller);
        return body;
    }

    // ------------------------------------------------------------------ chat

    private async Task SendAsync()
    {
        var text = _input.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return;

        _input.Text = "";
        _session.AddUser(text);
        Append("你", text);

        var answer = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
            Foreground = Brush(_palette.TextPrimary),
            Text = "…"
        };
        var bubble = Bubble(answer, isUser: false);
        _transcript.Children.Add(bubble);

        var builder = new System.Text.StringBuilder();
        var request = new ChatRequest(_config.LLM.BaseUrl, _config.LLM.Model, _config.LLM.ApiKey,
            _session.ContextFor(text), text);

        try
        {
            await foreach (var delta in _transport.StreamAsync(request))
            {
                builder.Append(delta);
                var snapshot = builder.ToString();
                await Dispatcher.UIThread.InvokeAsync(() => answer.Text = snapshot);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            builder.Append("请求中断：" + ex.Message);
            answer.Text = builder.ToString();
        }

        if (builder.Length == 0) answer.Text = "没有收到内容。";
        _session.AddAssistant(builder.ToString());
        SetStatus($"已发送 · 本轮 {builder.Length} 字");
    }

    private void Append(string role, string text)
    {
        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
            Foreground = Brush(role == "你" ? _palette.TextPrimary : _palette.TextPrimary)
        };
        _transcript.Children.Add(Bubble(block, role == "你"));
    }

    private Control Bubble(Control content, bool isUser)
    {
        var label = new TextBlock
        {
            Text = isUser ? "你" : "仙灵",
            FontSize = 11,
            Foreground = Brush(_palette.TextMuted),
            Margin = new Thickness(0, 0, 0, 4)
        };

        var card = new Border
        {
            Background = Brush(isUser ? _palette.SurfaceRaised : _palette.SurfaceCard),
            BorderBrush = Brush(_palette.SurfaceSunken),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 10),
            Child = content,
            HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = 640
        };

        var stack = new StackPanel { Spacing = 0 };
        stack.Children.Add(label);
        stack.Children.Add(card);
        return stack;
    }

    // ------------------------------------------------------------------ pages

    private void ShowChat()
    {
        SetStatus(_config.LLM.IsUsable ? "对话" : "还没有配置模型，先去设置里填。");
    }

    private void ShowSettings()
    {
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(24) };

        TextBox Field(string label, string value, bool secret = false)
        {
            var row = new StackPanel { Spacing = 4 };
            row.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Brush(_palette.TextMuted) });
            var box = new TextBox { Text = value, PasswordChar = secret ? '●' : '\0', MinHeight = 36 };
            row.Children.Add(box);
            panel.Children.Add(row);
            return box;
        }

        panel.Children.Add(new TextBlock
        {
            Text = "模型",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.TextPrimary)
        });

        var baseUrl = Field("接口地址（OpenAI 兼容）", _config.LLM.BaseUrl);
        var model = Field("模型名", _config.LLM.Model);
        var key = Field("API key", _config.LLM.ApiKey, secret: true);

        panel.Children.Add(new TextBlock
        {
            Text = SecretBox.ProtectionNote,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush(_palette.TextMuted)
        });

        var save = new Button { Content = "保存", Padding = new Thickness(18, 8), HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += (_, _) =>
        {
            _config.LLM.BaseUrl = baseUrl.Text?.Trim() ?? "";
            _config.LLM.Model = model.Text?.Trim() ?? "";
            _config.LLM.ApiKey = key.Text?.Trim() ?? "";
            _config.Save();
            SetStatus("设置已保存到 " + LinuxPaths.ConfigFile);
            RefreshPlatformText();
        };
        panel.Children.Add(save);

        Content = new ScrollViewer { Content = panel };
    }

    // ------------------------------------------------------------------ theme and status

    private void ToggleTheme()
    {
        if (Application.Current is FairyApp app)
        {
            _config.Appearance.Theme = _config.Appearance.ThemeValue == FairyTheme.Paper
                ? nameof(FairyTheme.Ink)
                : nameof(FairyTheme.Paper);
            _config.Save();
            app.RequestedThemeVariant = _config.Appearance.ThemeValue == FairyTheme.Paper
                ? Avalonia.Styling.ThemeVariant.Light
                : Avalonia.Styling.ThemeVariant.Dark;

            _palette = ThemeCatalog.For(_config.Appearance.ThemeValue);
            Background = Brush(_palette.Bg);
            Content = BuildLayout();
            RefreshPlatformText();
            SetStatus("已切到" + (_config.Appearance.ThemeValue == FairyTheme.Paper ? "纸色" : "墨色") + "。");
        }
    }

    private void RefreshPlatformText()
    {
        var distribution = LinuxPlatform.Distribution() ?? "未知发行版";
        var parts = new List<string>
        {
            distribution + (LinuxPlatform.IsVerified(distribution) ? "（已验证）" : "（社区兼容）"),
            "图形会话 " + LinuxPlatform.DisplayServer(),
            "模型 " + (_config.LLM.IsUsable ? _config.LLM.Model : "未配置"),
        };

        if (LinuxPlatform.ScreenAutomationRefusal() is { } refusal) parts.Add(refusal);
        _platform.Text = string.Join(" · ", parts);
    }

    private void SetStatus(string text) => _status.Text = text;

    private static IBrush Brush(string hex) =>
        new SolidColorBrush(Color.Parse(hex));

    // ------------------------------------------------------------------ updates

    private async void StartUpdateCheck()
    {
        try
        {
            var service = new MyAiAssistant.Services.SignedUpdateService(
                typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "0.0.0");
            service.UpdateAvailable += version => Dispatcher.UIThread.Post(() =>
                SetStatus($"发现新版本 {version}。签名已核对；更新由你决定装不装。"));
            await service.CheckOnceAsync();
        }
        catch (Exception ex)
        {
            Program.Log("更新检查失败：" + ex.Message);
        }
    }
}