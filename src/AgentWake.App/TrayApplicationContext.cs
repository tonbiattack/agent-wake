using AgentWake.Core.Audio;
using AgentWake.Core.Configuration;
using AgentWake.Core.Launching;
using AgentWake.Core.Wake;
using Microsoft.Win32;

namespace AgentWake.App;

/// <summary>
/// Long-running tray application. Owns the wake coordinator and restarts it whenever the
/// microphone is released, settings change, or the machine resumes from sleep.
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly string _configPath;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu;
    private readonly Control _invoker = new();
    private readonly ToolStripMenuItem _startItem;
    private readonly ToolStripMenuItem _stopItem;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _autostartItem;
    private AppConfig _config;
    private WakeCoordinator? _coordinator;
    private SettingsForm? _settingsForm;
    private bool _exiting;

    public TrayApplicationContext(string configPath)
    {
        _configPath = configPath;
        _invoker.CreateControl();
        _menu = new ContextMenuStrip();

        _statusItem = new ToolStripMenuItem("状態: 停止中") { Enabled = false };
        _startItem = new ToolStripMenuItem("待ち受け開始");
        _stopItem = new ToolStripMenuItem("停止");
        var settingsItem = new ToolStripMenuItem("設定...");
        _autostartItem = new ToolStripMenuItem("ログオン時に自動起動")
        {
            CheckOnClick = true,
            Checked = AutostartManager.IsEnabled(),
        };
        var exitItem = new ToolStripMenuItem("終了");

        _startItem.Click += async (_, _) => await StartListeningAsync();
        _stopItem.Click += async (_, _) => await StopListeningAsync();
        settingsItem.Click += async (_, _) => await ShowSettingsAsync();
        _autostartItem.Click += (_, _) => ToggleAutostart();
        exitItem.Click += async (_, _) => await ExitAsync();

        _menu.Items.Add(_statusItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_startItem);
        _menu.Items.Add(_stopItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(_autostartItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _tray = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "agent-wake",
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _tray.DoubleClick += async (_, _) => await ShowSettingsAsync();

        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _config = LoadOrCreateConfig();
        UpdateMenuForState(new WakeStatus(WakeState.Stopped, "停止中", null, DateTimeOffset.UtcNow));

        if (_config.Listening.Enabled && _config.Behavior.StartListeningOnStartup)
        {
            _ = StartListeningAsync();
        }
    }

    private AppConfig LoadOrCreateConfig()
    {
        try
        {
            var config = ConfigStore.LoadOrCreateDefault(_configPath);
            var errors = ConfigValidator.Validate(config);
            if (errors.Count > 0)
            {
                SetErrorStatus("設定エラー: " + string.Join(" / ", errors));
                // Invalid configuration must never lead to automatic listening.
                config.Listening.Enabled = false;
            }

            return config;
        }
        catch (Exception exception)
        {
            var fallback = ConfigStore.CreateDefault();
            fallback.Listening.Enabled = false;
            SetErrorStatus("設定を読み込めません: " + exception.Message);
            return fallback;
        }
    }

    private async Task StartListeningAsync()
    {
        if (_exiting)
        {
            return;
        }

        if (_coordinator is null)
        {
            var errors = ConfigValidator.Validate(_config);
            if (errors.Count > 0)
            {
                SetErrorStatus("設定エラー: " + string.Join(" / ", errors));
                return;
            }

            var device = _config.Listening.Device.Equals("default", StringComparison.OrdinalIgnoreCase)
                ? -1
                : int.Parse(_config.Listening.Device, System.Globalization.CultureInfo.InvariantCulture);
            var recognizer = new WindowsSpeechRecognizer(_config.Routes);
            var activator = new TargetActivator(_config.Behavior);
            var coordinator = new WakeCoordinator(
                _config,
                () => new NaudioCapture(device, _config.Microphone.FrameMs),
                recognizer,
                activator,
                System.Media.SystemSounds.Asterisk.Play);
            coordinator.StatusChanged += (_, status) => OnUi(() => UpdateMenuForState(status));
            _coordinator = coordinator;
        }

        try
        {
            await _coordinator.StartAsync();
        }
        catch (Exception exception)
        {
            SetErrorStatus("待ち受けを開始できません: " + exception.Message);
        }
    }

    private async Task StopListeningAsync()
    {
        if (_coordinator is not null)
        {
            await _coordinator.StopAsync();
        }

        UpdateMenuForState(new WakeStatus(WakeState.Stopped, "停止中", null, DateTimeOffset.UtcNow));
    }

    private async Task ShowSettingsAsync()
    {
        if (_settingsForm is { Visible: true })
        {
            _settingsForm.Activate();
            return;
        }

        _settingsForm = new SettingsForm(_configPath, _config.Clone());
        var result = _settingsForm.ShowDialog();
        if (result == DialogResult.OK && _settingsForm.SavedConfig is not null)
        {
            await ApplyConfigAsync(_settingsForm.SavedConfig);
        }

        _settingsForm.Dispose();
        _settingsForm = null;
    }

    private async Task ApplyConfigAsync(AppConfig config)
    {
        var wasListening = _coordinator is not null && _coordinator.Status.State != WakeState.Stopped;
        await StopCoordinatorAsync();
        _config = config;

        var errors = ConfigValidator.Validate(_config);
        if (errors.Count > 0)
        {
            SetErrorStatus("設定エラー: " + string.Join(" / ", errors));
            return;
        }

        if (_config.Listening.Enabled && (wasListening || _config.Behavior.StartListeningOnStartup))
        {
            await StartListeningAsync();
        }
        else
        {
            UpdateMenuForState(new WakeStatus(WakeState.Stopped, "停止中", null, DateTimeOffset.UtcNow));
        }
    }

    private async Task StopCoordinatorAsync()
    {
        var coordinator = _coordinator;
        _coordinator = null;
        if (coordinator is not null)
        {
            await coordinator.StopAsync();
            await coordinator.DisposeAsync();
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume || _exiting)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            // A sleeping machine can leave the WASAPI endpoint stale. Recreate the coordinator
            // so the microphone is reacquired after resume.
            await OnUiAsync(async () =>
            {
                if (_coordinator is null || _coordinator.Status.State == WakeState.Error)
                {
                    await StopCoordinatorAsync();
                    if (_config.Listening.Enabled)
                    {
                        await StartListeningAsync();
                    }
                }
                else
                {
                    await StopCoordinatorAsync();
                    if (_config.Listening.Enabled)
                    {
                        await StartListeningAsync();
                    }
                }
            });
        });
    }

    private void ToggleAutostart()
    {
        try
        {
            AutostartManager.SetEnabled(_autostartItem.Checked);
        }
        catch (Exception exception)
        {
            _autostartItem.Checked = AutostartManager.IsEnabled();
            _tray.ShowBalloonTip(
                3000,
                "agent-wake",
                "自動起動を変更できません: " + exception.Message,
                ToolTipIcon.Error);
        }
    }

    private void UpdateMenuForState(WakeStatus status)
    {
        var stateText = status.State switch
        {
            WakeState.Listening => "待ち受け中",
            WakeState.Recognizing => "認識中",
            WakeState.Launching => "起動中",
            WakeState.Cooldown => "クールダウン",
            WakeState.Paused => "マイク移譲中（再開は「待ち受け開始」）",
            WakeState.Error => "エラー",
            _ => "停止中",
        };

        _statusItem.Text = "状態: " + stateText;
        _tray.Text = Truncate("agent-wake — " + stateText, 63);
        _startItem.Enabled = status.State is WakeState.Stopped or WakeState.Paused or WakeState.Error;
        _stopItem.Enabled = status.State != WakeState.Stopped;

        if (status.State == WakeState.Error)
        {
            _tray.ShowBalloonTip(5000, "agent-wake", status.Message, ToolTipIcon.Error);
        }
        else if (status.State == WakeState.Paused)
        {
            _tray.ShowBalloonTip(3000, "agent-wake", status.Message, ToolTipIcon.Info);
        }
        else if (status.State == WakeState.Listening)
        {
            var warning = status.Message.Contains("認識できない言語", StringComparison.Ordinal) ? status.Message : "";
            if (warning.Length > 0)
            {
                _tray.ShowBalloonTip(3000, "agent-wake", warning, ToolTipIcon.Warning);
            }
        }
    }

    private void SetErrorStatus(string message)
    {
        UpdateMenuForState(new WakeStatus(WakeState.Error, message, null, DateTimeOffset.UtcNow));
    }

    private static string Truncate(string text, int length)
    {
        return text.Length <= length ? text : text[..(length - 1)] + "…";
    }

    private void OnUi(Action action)
    {
        if (_invoker.IsHandleCreated && _invoker.InvokeRequired)
        {
            _invoker.BeginInvoke(action);
            return;
        }

        action();
    }

    private Task OnUiAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action run = async () =>
        {
            try
            {
                await action();
                tcs.TrySetResult();
            }
            catch (Exception exception)
            {
                tcs.TrySetException(exception);
            }
        };

        if (_invoker.IsHandleCreated && _invoker.InvokeRequired)
        {
            _invoker.BeginInvoke(run);
        }
        else
        {
            run();
        }

        return tcs.Task;
    }

    private async Task ExitAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        try
        {
            await StopCoordinatorAsync();
        }
        catch
        {
            // Shutdown continues even if the audio endpoint is already gone.
        }

        _tray.Visible = false;
        _tray.Dispose();
        _menu.Dispose();
        ExitThread();
    }
}
