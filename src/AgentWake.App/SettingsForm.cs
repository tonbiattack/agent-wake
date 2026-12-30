using AgentWake.Core.Audio;
using AgentWake.Core.Configuration;

namespace AgentWake.App;

/// <summary>
/// Settings editor. Validation runs before saving; an invalid configuration is never written
/// and the caller does not start listening with it.
/// </summary>
internal sealed class SettingsForm : Form
{
    private readonly string _configPath;
    private AppConfig _config;

    private readonly CheckBox _enabled = new() { Text = "待ち受けを有効にする", AutoSize = true };
    private readonly ComboBox _device = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
    private readonly NumericUpDown _confidence = new() { DecimalPlaces = 2, Minimum = 0, Maximum = 1, Increment = 0.05m, Width = 80 };
    private readonly NumericUpDown _margin = new() { DecimalPlaces = 2, Minimum = 0, Maximum = 1, Increment = 0.05m, Width = 80 };
    private readonly NumericUpDown _cooldown = new() { Minimum = 0, Maximum = 600000, Increment = 100, Width = 100 };
    private readonly CheckBox _feedback = new() { Text = "準備完了音を鳴らす", AutoSize = true };
    private readonly NumericUpDown _rms = new() { DecimalPlaces = 3, Minimum = 0, Maximum = 1, Increment = 0.005m, Width = 80 };
    private readonly CheckBox _startup = new() { Text = "ログオン時に自動起動する（オプトイン）", AutoSize = true };
    private readonly CheckBox _autostart = new() { Text = "Windows ログオン時に agent-wake を起動", AutoSize = true, Checked = AutostartManager.IsEnabled() };
    private readonly NumericUpDown _launchTimeout = new() { Minimum = 1, Maximum = 120, Width = 80 };
    private readonly NumericUpDown _dotTimeout = new() { Minimum = 1, Maximum = 120, Width = 80 };
    private readonly NumericUpDown _dotPoll = new() { Minimum = 50, Maximum = 5000, Increment = 50, Width = 80 };
    private readonly ListView _routes = new()
    {
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        Dock = DockStyle.Fill,
        Height = 160,
    };
    private readonly Button _addRoute = new() { Text = "追加..." };
    private readonly Button _editRoute = new() { Text = "編集..." };
    private readonly Button _removeRoute = new() { Text = "削除" };
    private readonly Button _save = new() { Text = "保存" };
    private readonly Button _cancel = new() { Text = "キャンセル" };

    public SettingsForm(string configPath, AppConfig config)
    {
        _configPath = configPath;
        _config = config;
        Text = "agent-wake 設定";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(720, 620);

        _routes.Columns.Add("ID", 100);
        _routes.Columns.Add("フレーズ", 230);
        _routes.Columns.Add("起動先", 230);
        _routes.Columns.Add("音声", 100);

        _addRoute.Click += (_, _) => AddRoute();
        _editRoute.Click += (_, _) => EditRoute();
        _removeRoute.Click += (_, _) => RemoveRoute();
        _routes.DoubleClick += (_, _) => EditRoute();
        _save.Click += (_, _) => SaveAndClose();
        _cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        BuildLayout();
        LoadValues();
    }

    public AppConfig? SavedConfig { get; private set; }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(12),
            RowCount = 4,
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var listening = new GroupBox { Text = "待ち受け・感度", Dock = DockStyle.Top, Height = 170 };
        var listeningGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            Padding = new Padding(8),
        };
        listeningGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        listeningGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        listeningGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        listeningGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        listeningGrid.Controls.Add(_enabled, 0, 0);
        listeningGrid.SetColumnSpan(_enabled, 4);
        listeningGrid.Controls.Add(new Label { Text = "マイク:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        listeningGrid.Controls.Add(_device, 1, 1);
        listeningGrid.Controls.Add(new Label { Text = "信頼度しきい値:", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 1);
        listeningGrid.Controls.Add(_confidence, 3, 1);
        listeningGrid.Controls.Add(new Label { Text = "曖昧判定の差:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        listeningGrid.Controls.Add(_margin, 1, 2);
        listeningGrid.Controls.Add(new Label { Text = "クールダウン (ms):", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 2);
        listeningGrid.Controls.Add(_cooldown, 3, 2);
        listeningGrid.Controls.Add(new Label { Text = "RMS しきい値:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        listeningGrid.Controls.Add(_rms, 1, 3);
        listeningGrid.Controls.Add(_feedback, 2, 3);
        listeningGrid.SetColumnSpan(_feedback, 2);
        listening.Controls.Add(listeningGrid);
        root.Controls.Add(listening, 0, 0);

        var routesGroup = new GroupBox { Text = "ルート（フレーズ → 起動先）", Dock = DockStyle.Fill };
        var routesLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        routesLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        routesLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        routesLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        routesLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        routesLayout.Controls.Add(_routes, 0, 0);
        var routeButtons = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Top };
        routeButtons.Controls.Add(_addRoute);
        routeButtons.Controls.Add(_editRoute);
        routeButtons.Controls.Add(_removeRoute);
        routesLayout.Controls.Add(routeButtons, 1, 0);
        routesGroup.Controls.Add(routesLayout);
        root.Controls.Add(routesGroup, 0, 1);

        var behavior = new GroupBox { Text = "動作", Dock = DockStyle.Fill, Height = 150 };
        var behaviorGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, Padding = new Padding(8) };
        behaviorGrid.Controls.Add(_startup, 0, 0);
        behaviorGrid.SetColumnSpan(_startup, 4);
        behaviorGrid.Controls.Add(_autostart, 0, 1);
        behaviorGrid.SetColumnSpan(_autostart, 4);
        behaviorGrid.Controls.Add(new Label { Text = "起動タイムアウト (秒):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        behaviorGrid.Controls.Add(_launchTimeout, 1, 2);
        behaviorGrid.Controls.Add(new Label { Text = "Dots 待機 (秒):", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 2);
        behaviorGrid.Controls.Add(_dotTimeout, 3, 2);
        behaviorGrid.Controls.Add(new Label { Text = "Dots ポーリング (ms):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        behaviorGrid.Controls.Add(_dotPoll, 1, 3);
        behavior.Controls.Add(behaviorGrid);
        root.Controls.Add(behavior, 0, 2);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true };
        buttons.Controls.Add(_cancel);
        buttons.Controls.Add(_save);
        root.Controls.Add(buttons, 0, 3);

        Controls.Add(root);
        AcceptButton = _save;
        CancelButton = _cancel;
    }

    private void LoadValues()
    {
        _enabled.Checked = _config.Listening.Enabled;
        _confidence.Value = Clamp(_config.Listening.ConfidenceThreshold, _confidence);
        _margin.Value = Clamp(_config.Listening.AmbiguityMargin, _margin);
        _cooldown.Value = Clamp(_config.Listening.CooldownMs, _cooldown);
        _feedback.Checked = _config.Listening.FeedbackSound;
        _rms.Value = Clamp(_config.Microphone.RmsThreshold, _rms);
        _startup.Checked = _config.Behavior.StartListeningOnStartup;
        _launchTimeout.Value = Clamp(_config.Behavior.LaunchTimeoutSeconds, _launchTimeout);
        _dotTimeout.Value = Clamp(_config.Behavior.DotTimeoutSeconds, _dotTimeout);
        _dotPoll.Value = Clamp(_config.Behavior.DotPollMilliseconds, _dotPoll);

        _device.Items.Clear();
        _device.Items.Add(new DeviceItem("default", "既定のマイク"));
        try
        {
            foreach (var device in NaudioCapture.GetDevices())
            {
                _device.Items.Add(new DeviceItem(device.DeviceNumber.ToString(), device.DisplayName));
            }
        }
        catch
        {
            // Without an audio device the default entry is still selectable.
        }

        var current = _device.Items.Cast<DeviceItem>()
            .FirstOrDefault(item => string.Equals(item.Value, _config.Listening.Device, StringComparison.OrdinalIgnoreCase))
            ?? _device.Items[0];
        _device.SelectedItem = current;
        RefreshRoutes();
    }

    private static decimal Clamp(double value, NumericUpDown control)
    {
        if (double.IsNaN(value))
        {
            return control.Minimum;
        }

        var decimalValue = (decimal)value;
        return Math.Min(Math.Max(decimalValue, control.Minimum), control.Maximum);
    }

    private static decimal Clamp(int value, NumericUpDown control)
    {
        return Math.Min(Math.Max((decimal)value, control.Minimum), control.Maximum);
    }

    private void RefreshRoutes()
    {
        _routes.Items.Clear();
        foreach (var route in _config.Routes)
        {
            var item = new ListViewItem(route.Id);
            item.SubItems.Add(string.Join(" / ", route.Phrases.Select(phrase => phrase.Text)));
            item.SubItems.Add(route.Target.Type + ": " + route.Target.Value);
            item.SubItems.Add(route.Voice.Mode);
            item.Tag = route;
            _routes.Items.Add(item);
        }
    }

    private void AddRoute()
    {
        using var dialog = new RouteEditDialog(new RouteConfig
        {
            Id = "route" + (_config.Routes.Count + 1),
            Culture = "ja-JP",
            Phrases = { new PhraseConfig { Text = "フレーズ" } },
            Target = new TargetConfig { Type = "app", Value = "" },
            Voice = new VoiceConfig { Mode = "launch_only" },
        });
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Result is not null)
        {
            _config.Routes.Add(dialog.Result);
            RefreshRoutes();
        }
    }

    private void EditRoute()
    {
        if (_routes.SelectedItems.Count == 0 || _routes.SelectedItems[0].Tag is not RouteConfig route)
        {
            return;
        }

        using var dialog = new RouteEditDialog(route);
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Result is not null)
        {
            var index = _config.Routes.IndexOf(route);
            if (index >= 0)
            {
                _config.Routes[index] = dialog.Result;
                RefreshRoutes();
            }
        }
    }

    private void RemoveRoute()
    {
        if (_routes.SelectedItems.Count == 0 || _routes.SelectedItems[0].Tag is not RouteConfig route)
        {
            return;
        }

        _config.Routes.Remove(route);
        RefreshRoutes();
    }

    private void SaveAndClose()
    {
        var candidate = _config.Clone();
        candidate.Listening.Enabled = _enabled.Checked;
        candidate.Listening.Device = (_device.SelectedItem as DeviceItem)?.Value ?? "default";
        candidate.Listening.ConfidenceThreshold = (double)_confidence.Value;
        candidate.Listening.AmbiguityMargin = (double)_margin.Value;
        candidate.Listening.CooldownMs = (int)_cooldown.Value;
        candidate.Listening.FeedbackSound = _feedback.Checked;
        candidate.Microphone.RmsThreshold = (double)_rms.Value;
        candidate.Behavior.StartListeningOnStartup = _startup.Checked;
        candidate.Behavior.LaunchTimeoutSeconds = (int)_launchTimeout.Value;
        candidate.Behavior.DotTimeoutSeconds = (int)_dotTimeout.Value;
        candidate.Behavior.DotPollMilliseconds = (int)_dotPoll.Value;

        var errors = ConfigValidator.Validate(candidate);
        if (errors.Count > 0)
        {
            MessageBox.Show(
                this,
                "設定を保存できません:\n\n" + string.Join("\n", errors),
                "agent-wake",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        try
        {
            ConfigStore.Save(_configPath, candidate);
            AutostartManager.SetEnabled(_autostart.Checked);
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                "設定を保存できません: " + exception.Message,
                "agent-wake",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        SavedConfig = candidate;
        DialogResult = DialogResult.OK;
        Close();
    }

    private sealed record DeviceItem(string Value, string Label)
    {
        public override string ToString() => Label;
    }
}

internal sealed class RouteEditDialog : Form
{
    private readonly TextBox _id = new() { Width = 220 };
    private readonly TextBox _culture = new() { Width = 100 };
    private readonly TextBox _phrases = new() { Width = 340, Height = 90, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly ComboBox _targetType = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    private readonly TextBox _targetValue = new() { Width = 340 };
    private readonly ComboBox _voiceMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    private readonly Button _ok = new() { Text = "OK" };
    private readonly Button _cancel = new() { Text = "キャンセル" };

    public RouteEditDialog(RouteConfig route)
    {
        Text = "ルート編集";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(480, 360);

        _targetType.Items.AddRange(["app", "url"]);
        _voiceMode.Items.AddRange(["auto", "dictation", "conversation", "launch_only"]);

        _id.Text = route.Id;
        _culture.Text = route.Culture;
        _phrases.Lines = route.Phrases.Select(phrase =>
            string.IsNullOrWhiteSpace(phrase.Culture) ? phrase.Text : phrase.Text + " | " + phrase.Culture).ToArray();
        _targetType.SelectedItem = route.Target.Type is "url" ? "url" : "app";
        _targetValue.Text = route.Target.Value;
        _voiceMode.SelectedItem = _voiceMode.Items.Contains(route.Voice.Mode) ? route.Voice.Mode : "launch_only";

        _ok.Click += (_, _) => Confirm();
        _cancel.Click += (_, _) => DialogResult = DialogResult.Cancel;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            Padding = new Padding(12),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddRow(layout, "ID:", _id);
        AddRow(layout, "言語:", _culture);
        AddRow(layout, "フレーズ\n(1行1つ。任意で「テキスト | ja-JP」):", _phrases);
        AddRow(layout, "起動先の種類:", _targetType);
        AddRow(layout, "起動先:", _targetValue);
        AddRow(layout, "音声モード:", _voiceMode);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
        buttons.Controls.Add(_cancel);
        buttons.Controls.Add(_ok);
        layout.Controls.Add(buttons, 0, layout.RowCount);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        AcceptButton = _ok;
        CancelButton = _cancel;
    }

    public RouteConfig? Result { get; private set; }

    private static void AddRow(TableLayoutPanel panel, string label, Control control)
    {
        var row = panel.RowCount++;
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Left }, 0, row);
        panel.Controls.Add(control, 1, row);
    }

    private void Confirm()
    {
        var phrases = new List<PhraseConfig>();
        foreach (var raw in _phrases.Lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split('|', 2);
            var text = parts[0].Trim();
            var culture = parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim() : null;
            if (text.Length > 0)
            {
                phrases.Add(new PhraseConfig { Text = text, Culture = culture });
            }
        }

        var route = new RouteConfig
        {
            Id = _id.Text.Trim(),
            Culture = _culture.Text.Trim(),
            Phrases = phrases,
            Target = new TargetConfig
            {
                Type = _targetType.SelectedItem?.ToString() ?? "app",
                Value = _targetValue.Text.Trim(),
            },
            Voice = new VoiceConfig
            {
                Mode = _voiceMode.SelectedItem?.ToString() ?? "launch_only",
            },
        };

        var probe = ConfigStore.CreateDefault();
        probe.Routes.Clear();
        probe.Routes.Add(route);
        var errors = ConfigValidator.Validate(probe);
        if (errors.Count > 0)
        {
            MessageBox.Show(
                this,
                "入力に誤りがあります:\n\n" + string.Join("\n", errors),
                "agent-wake",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        Result = route;
        DialogResult = DialogResult.OK;
        Close();
    }
}
