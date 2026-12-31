using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MyAiAssistant.Services;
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

    // Updates: checking, verifying and staging are the shared SignedUpdateService; Linux adds the
    // XDG paths, a check loop that honours "自动检查并下载", and status text. Nothing here installs.
    private readonly SignedUpdateService _updates;
    private CancellationTokenSource? _autoCheck;
    private CancellationTokenSource? _downloadStop;
    private Task? _downloadTask;
    private int _activeChecks;
    private volatile bool _checked;
    private bool _closed;
    private string _page = "chat";
    private TextBlock? _updateStatusText;
    private Button? _updateCheckButton;
    private Button? _updateDownloadButton;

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

        // The shared service reads the bundled updates.json next to the executable (and an optional
        // ~/.config/fairyai/updates.json override), compares the signed ubuntu release entry and
        // stages the verified tar.gz under ~/.local/share/fairyai/updates. AutoUpdate mirrors the
        // Linux config checkbox so both places agree; CheckAutomatically is the single Linux switch.
        _updates = new SignedUpdateService(
            LinuxUpdate.CurrentVersion(),
            directory: LinuxPaths.ConfigDirectory,
            updateDirectory: LinuxPaths.UpdatesDirectory);
        _updates.AutoUpdate = config.Update.CheckAutomatically;
        _updates.UpdateAvailable += OnUpdateAvailable;
        _updates.UpdateReady += OnUpdateReady;
        _updates.Changed += OnUpdateChanged;

        Content = BuildLayout();
        RefreshPlatformText();
        RefreshUpdateStatusCore();

        if (config.Update.CheckAutomatically) StartAutoCheck();

        Closed += (_, _) =>
        {
            _closed = true;
            StopAutoCheck();
            try { _downloadStop?.Cancel(); } catch (ObjectDisposedException) { }
            _updates.Dispose();
        };
        Opened += (_, _) => _input.Focus();
    }

    private Control BuildLayout()
    {
        // _status, _platform, _input and _transcript survive page and theme rebuilds. Avalonia
        // refuses to add a control that still has a visual parent ("already has a visual parent"),
        // and swapping Window.Content does not detach descendants of the old tree, so detach the
        // reused controls from their previous parents first. Without this, 设置 → 返回对话 and the
        // paper/ink toggle would throw instead of rebuilding.
        Detach(_transcript);
        Detach(_status);
        Detach(_platform);
        Detach(_input);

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
        if (_page != "chat")
        {
            // 设置页会整页替换 Content；回对话时要重新搭回顶栏与输入区，否则只剩设置面板。
            _page = "chat";
            _updateStatusText = null;
            _updateCheckButton = null;
            _updateDownloadButton = null;
            Content = BuildLayout();
            RefreshPlatformText();
            RefreshUpdateStatusCore();
            return;
        }
        SetStatus(_config.LLM.IsUsable ? "对话" : "还没有配置模型，先去设置里填。");
    }

    private void ShowSettings()
    {
        _page = "settings";
        _updateStatusText = null;
        _updateCheckButton = null;
        _updateDownloadButton = null;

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

        var back = new Button { Content = "返回对话", Padding = new Thickness(14, 8), FontSize = 13 };
        back.Click += (_, _) => ShowChat();
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        header.Children.Add(new TextBlock
        {
            Text = "设置",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(back);
        panel.Children.Add(header);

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

        // ---------------------------------------------------------------- updates
        panel.Children.Add(new TextBlock
        {
            Text = "更新",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.TextPrimary)
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"当前版本 {ProductVersion.DisplayFor(LinuxUpdate.CurrentVersion())}。更新检查读取随包的 {LinuxUpdate.ConfigFileName}" +
                   $"（签名清单 {LinuxUpdate.DefaultManifestUrl}）；下载的 tar.gz 经 SHA-256 校验后只暂存到 " +
                   $"{LinuxPaths.UpdatesDirectory}。Linux 预览版不自动安装、不自动解压或覆盖当前程序。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush(_palette.TextMuted)
        });

        var autoCheck = new CheckBox
        {
            Content = "自动检查并下载更新（启动时检查一次，之后每 6 小时）",
            IsChecked = _config.Update.CheckAutomatically
        };
        autoCheck.IsCheckedChanged += (_, _) => ApplyAutoUpdateToggle(autoCheck.IsChecked == true);
        panel.Children.Add(autoCheck);

        var updateStatus = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush(_palette.TextMuted)
        };
        _updateStatusText = updateStatus;
        panel.Children.Add(updateStatus);

        var check = new Button { Content = "检查更新", Padding = new Thickness(14, 8), FontSize = 13 };
        check.Click += async (_, _) =>
        {
            if (Checking) return;
            await CheckForUpdatesAsync(CancellationToken.None);
        };
        _updateCheckButton = check;

        var download = new Button { Content = "下载更新", Padding = new Thickness(14, 8), FontSize = 13 };
        download.Click += async (_, _) =>
        {
            if (!download.IsEnabled) return;
            await EnsureDownloadAsync();
        };
        _updateDownloadButton = download;

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(check);
        row.Children.Add(download);
        panel.Children.Add(row);

        Content = new ScrollViewer { Content = panel };
        RefreshUpdateStatusCore();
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

    /// <summary>Removes a reused control from whatever panel/content host currently owns it so a
    /// rebuilt layout can attach it again.</summary>
    private static void Detach(Control control)
    {
        switch (control.Parent)
        {
            case Panel panel:
                panel.Children.Remove(control);
                break;
            case Decorator decorator:
                if (ReferenceEquals(decorator.Child, control)) decorator.Child = null;
                break;
            case ContentControl content:
                if (ReferenceEquals(content.Content, control)) content.Content = null;
                break;
        }
    }

    // ------------------------------------------------------------------ updates

    /// <summary>
    /// Linux owns its check timer so "自动检查并下载更新" can be turned off without restarting:
    /// the shared service only offers Start() (no Stop), and its Start() would keep checking after
    /// the user unchecked the box. Semantics match the shared service: check at startup, then
    /// every six hours; a found update is auto-downloaded only when automatic updates are on.
    /// </summary>
    private bool Checking => Volatile.Read(ref _activeChecks) > 0;

    private void StartAutoCheck()
    {
        if (_closed || _autoCheck is not null) return;
        _autoCheck = new CancellationTokenSource();
        _ = AutoCheckLoopAsync(_autoCheck.Token);
    }

    private void StopAutoCheck()
    {
        var cts = _autoCheck;
        _autoCheck = null;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        cts?.Dispose();
    }

    private async Task AutoCheckLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await CheckForUpdatesAsync(token);
                await Task.Delay(SignedUpdateService.CheckInterval, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Program.Log("更新：自动检查循环异常 " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// Checks the signed manifest once. Automatic download is started after the check when
    /// automatic updates are on; with them off the settings page offers 「下载更新」 instead.
    /// No path here unpacks, replaces, or runs the downloaded archive.
    /// </summary>
    private async Task CheckForUpdatesAsync(CancellationToken cancellationToken)
    {
        if (_closed) return;
        Interlocked.Increment(ref _activeChecks);
        RefreshUpdateStatus();
        Program.Log("更新：开始检查（当前版本 " + _updates.CurrentVersion + "）");
        var checkedOk = false;
        var canceled = false;
        try
        {
            await _updates.CheckOnceAsync(cancellationToken);
            _checked = true;
            checkedOk = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _closed)
        {
            canceled = true;
        }
        catch (Exception ex)
        {
            Program.Log("更新：检查异常 " + ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            Interlocked.Decrement(ref _activeChecks);
        }
        if (canceled)
        {
            Program.Log("更新：检查已取消");
        }
        else
        {
            Program.Log("更新：检查结束，状态 " + _updates.Status +
                (_updates.AvailableVersion is { } available ? "，可用版本 " + available : ""));
        }
        RefreshUpdateStatus();
        if (checkedOk && !_closed) EnsureAutoDownload();
    }

    /// <summary>Starts the background download only when auto-updates are on and a newer release is
    /// known but neither downloading nor already staged. Failures wait for a manual retry.</summary>
    private void EnsureAutoDownload()
    {
        if (_closed || !_updates.AutoUpdate) return;
        // Only a check that ended in "available" may start or retry a download; a failed check
        // must not silently reuse an older availability from the last successful check.
        if (_updates.Status != "available") return;
        if (_updates.AvailableVersion is null || _updates.IsReady || _updates.IsDownloading) return;
        Program.Log("更新：开始自动下载 " + _updates.AvailableVersion);
        _ = EnsureDownloadAsync(automatic: true);
    }

    /// <summary>One download at a time: update-check completion and the settings button can race,
    /// and the shared service would otherwise hash the staged file twice for the same version.
    /// Automatic downloads get a cancellation source so turning auto-updates off stops the
    /// download instead of merely hiding it; a manual download is left alone.</summary>
    private Task EnsureDownloadAsync(bool automatic = false)
    {
        if (_downloadTask is { IsCompleted: false }) return _downloadTask;
        var token = CancellationToken.None;
        if (automatic)
        {
            _downloadStop?.Dispose();
            _downloadStop = new CancellationTokenSource();
            token = _downloadStop.Token;
        }
        _downloadTask = DownloadUpdateAsync(token);
        return _downloadTask;
    }

    private async Task DownloadUpdateAsync(CancellationToken cancellationToken)
    {
        var service = _updates;
        try
        {
            var ok = await service.DownloadAsync(cancellationToken);
            if (ok) Program.Log("更新：下载并校验完成：" + (service.ReadyPath ?? ""));
            else Program.Log("更新：下载未完成 — " + (service.DownloadError ?? "未知原因"));
        }
        catch (OperationCanceledException) when (!_closed)
        {
            Program.Log("更新：下载已取消");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Program.Log("更新：下载异常 " + ex.GetType().Name + ": " + ex.Message);
        }
        RefreshUpdateStatus();
    }

    private void ApplyAutoUpdateToggle(bool enabled)
    {
        if (_closed) return;
        if (_config.Update.CheckAutomatically == enabled && _updates.AutoUpdate == enabled) return;
        _config.Update.CheckAutomatically = enabled;
        _config.Save();
        _updates.AutoUpdate = enabled;
        Program.Log("更新：自动检查并下载 " + (enabled ? "已开启" : "已关闭"));
        if (enabled)
        {
            StartAutoCheck();
            // A release found while auto was off may already be known to the service; the periodic
            // loop checks again but the "new version" notice is deduplicated, so download explicitly.
            EnsureAutoDownload();
        }
        else
        {
            StopAutoCheck();
            // Turning auto off also stops an automatic download in flight; the verified archive is
            // not staged mid-way, and the settings page then offers 下载更新 / 重试下载.
            try { _downloadStop?.Cancel(); } catch (ObjectDisposedException) { }
        }
        RefreshUpdateStatus();
    }

    private void OnUpdateAvailable(string version)
    {
        Program.Log("更新：发现新版本 " + version + "，签名已核对");
        RefreshUpdateStatus();
    }

    private void OnUpdateReady(string version)
    {
        Program.Log("更新：" + version + " 已下载并通过 SHA-256 校验，文件 " + (_updates.ReadyPath ?? "?"));
        RefreshUpdateStatus();
    }

    private void OnUpdateChanged() => RefreshUpdateStatus();

    private void RefreshUpdateStatus()
    {
        if (_closed) return;
        if (Dispatcher.UIThread.CheckAccess()) RefreshUpdateStatusCore();
        else Dispatcher.UIThread.Post(RefreshUpdateStatusCore);
    }

    /// <summary>Renders the shared service's state into the chat status bar or the settings page.
    /// Must run on the UI thread.</summary>
    private void RefreshUpdateStatusCore()
    {
        if (_closed) return;
        var text = LinuxUpdate.Describe(LinuxUpdate.Capture(_updates, Checking, _checked));
        if (_page == "chat") _status.Text = text;
        if (_updateStatusText is not null) _updateStatusText.Text = text;
        if (_updateCheckButton is not null) _updateCheckButton.IsEnabled = !Checking;
        if (_updateDownloadButton is not null)
        {
            var canDownload = _updates.AvailableVersion is not null && !_updates.IsDownloading && !_updates.IsReady;
            _updateDownloadButton.IsEnabled = canDownload;
            _updateDownloadButton.Content = _updates.DownloadState == "failed" ? "重试下载" : "下载更新";
        }
    }
}