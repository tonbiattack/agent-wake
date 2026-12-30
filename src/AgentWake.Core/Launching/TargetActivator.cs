using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using AgentWake.Core.Configuration;

namespace AgentWake.Core.Launching;

/// <summary>
/// Launches or focuses configured app / URL targets and, for verified adapters only,
/// starts the target's voice input. No message submission, login bypass or shell execution.
/// </summary>
public sealed class TargetActivator : ITargetActivator
{
    private readonly BehaviorConfig _behavior;

    public TargetActivator(BehaviorConfig behavior)
    {
        _behavior = behavior;
    }

    public async Task<LaunchOutcome> ActivateAsync(RouteConfig route, CancellationToken cancellationToken)
    {
        var target = route.Target;
        var value = target.Value?.Trim() ?? "";
        if (string.IsNullOrEmpty(value))
        {
            return new LaunchOutcome(false, false, "起動先が設定されていません。");
        }

        if (target.Type == "url")
        {
            try
            {
                Process.Start(new ProcessStartInfo(value) { UseShellExecute = true });
                return new LaunchOutcome(true, false, "URL を開きました。音声操作は手動で行ってください。");
            }
            catch (Exception exception)
            {
                return new LaunchOutcome(false, false, "URL を開けません: " + exception.Message);
            }
        }

        var isDots = IsKnownDots(value);
        var isMuse = IsKnownMuse(value);
        var processName = isDots ? KnownTargets.DotsProcessName
            : isMuse ? KnownTargets.MuseProcessName
            : target.Type == "app" && !value.Contains('!') ? Path.GetFileNameWithoutExtension(value)
            : null;

        var before = NativeWindows.GetVisibleWindowHandles();
        var window = processName is null ? IntPtr.Zero : NativeWindows.FindMainWindow(processName);
        if (window == IntPtr.Zero)
        {
            try
            {
                if (target.Type == "app" && value.Contains('!'))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + value)
                    {
                        UseShellExecute = true,
                    });
                }
                else
                {
                    Process.Start(new ProcessStartInfo(value) { UseShellExecute = true });
                }
            }
            catch (Exception exception)
            {
                return new LaunchOutcome(false, false, "起動先を開けません: " + exception.Message);
            }

            var timeout = TimeSpan.FromSeconds(Math.Max(1, _behavior.LaunchTimeoutSeconds));
            var deadline = DateTimeOffset.UtcNow + timeout;
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (processName is not null)
                {
                    window = NativeWindows.FindMainWindow(processName);
                }
                else
                {
                    var candidates = NativeWindows.GetVisibleWindowHandles();
                    candidates.ExceptWith(before);
                    if (candidates.Count > 0)
                    {
                        window = candidates.First();
                    }
                }

                if (window != IntPtr.Zero)
                {
                    break;
                }

                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }

            if (window == IntPtr.Zero)
            {
                return new LaunchOutcome(false, false, "起動先のウィンドウを確認できませんでした。時間内に起動したか確認してください。");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        NativeWindows.Activate(window);

        if (isDots)
        {
            return await DotsAdapter.OpenAndStartVoiceAsync(
                window,
                route,
                _behavior,
                cancellationToken).ConfigureAwait(false);
        }

        var message = isMuse
            ? "Muse を開きました。音声入力は Muse の画面で手動で開始してください。"
            : "起動先を開きました。音声操作は手動で行ってください。";
        return new LaunchOutcome(true, false, message);
    }

    private static bool IsKnownDots(string value)
    {
        return string.Equals(value, KnownTargets.DotsAppUserModelId, StringComparison.OrdinalIgnoreCase)
               || string.Equals(Path.GetFileName(value), KnownTargets.DotsProcessName + ".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsKnownMuse(string value)
    {
        return string.Equals(value, KnownTargets.MuseAppUserModelId, StringComparison.OrdinalIgnoreCase)
               || string.Equals(Path.GetFileName(value), KnownTargets.MuseProcessName + ".exe", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Dots-specific UI Automation adapter. Every control is found at runtime; there are no
/// window-relative or screen-fixed coordinates. If the Dots screen or voice controls cannot
/// be verified, the result degrades to launch-only.
/// </summary>
internal static class DotsAdapter
{
    private static readonly string[] DotItemNames = ["dot", "dots"];
    private static readonly string[] DictationStartNames = ["音声入力", "音声入力を開始", "Start voice input", "Voice input"];
    private static readonly string[] DictationActiveNames = ["音声入力を停止", "音声入力をキャンセル", "Stop voice input", "Cancel voice input"];
    private static readonly string[] ConversationStartNames = ["通話を開始", "Start call", "Start a call"];
    private static readonly string[] ConversationActiveNames = ["通話を終了", "マイクをミュート", "End call", "Mute microphone"];

    public static async Task<LaunchOutcome> OpenAndStartVoiceAsync(
        IntPtr window,
        RouteConfig route,
        BehaviorConfig behavior,
        CancellationToken cancellationToken)
    {
        var mode = route.Voice.Mode;
        if (mode == "launch_only")
        {
            return new LaunchOutcome(true, false, "Dots を開きました。音声操作は手動で行ってください。");
        }

        AutomationElement? root;
        try
        {
            root = AutomationElement.FromHandle(window);
        }
        catch
        {
            return new LaunchOutcome(true, false, "Dots の画面を確認できませんでした。手動で音声入力を開始してください。");
        }

        var timeout = TimeSpan.FromSeconds(Math.Max(1, behavior.DotTimeoutSeconds));
        var pollMs = Math.Max(50, behavior.DotPollMilliseconds);
        var deadline = DateTimeOffset.UtcNow + timeout;

        // The regular ChatGPT composer also exposes a button named "音声入力". Confirm the
        // Dots screen first so dictation is never started in a normal chat by mistake.
        if (FindDotsScreen(root) is null)
        {
            var dotItem = await FindControlAsync(root, DotItemNames, DateTimeOffset.UtcNow.AddMilliseconds(500), pollMs, cancellationToken).ConfigureAwait(false);
            if (dotItem is not null)
            {
                TryClick(dotItem);
            }
        }

        var dotsScreen = await WaitForDotsScreenAsync(root, deadline, pollMs, cancellationToken).ConfigureAwait(false);
        if (dotsScreen is null)
        {
            return new LaunchOutcome(
                true,
                false,
                "Dots の画面を確認できませんでした（ログイン未完了または UI 変更の可能性）。手動で音声入力を開始してください。");
        }

        var startNames = mode == "conversation" ? ConversationStartNames : DictationStartNames;
        var activeNames = mode == "conversation" ? ConversationActiveNames : DictationActiveNames;

        // Search inside the Dots screen only. Degrade to launch-only when the voice control
        // is not there; never fall back to a control elsewhere in the main window.
        var control = await FindControlAsync(dotsScreen, startNames, deadline, pollMs, cancellationToken).ConfigureAwait(false);

        if (control is null)
        {
            return new LaunchOutcome(
                true,
                false,
                "Dots の音声操作コントロールを確認できませんでした（ログイン未完了または UI 変更の可能性）。手動で音声入力を開始してください。");
        }

        if (!TryClick(control))
        {
            return new LaunchOutcome(
                true,
                false,
                "Dots の音声操作コントロールを操作できませんでした。手動で音声入力を開始してください。");
        }

        var active = await FindControlAsync(
            root,
            activeNames,
            DateTimeOffset.UtcNow + timeout,
            pollMs,
            cancellationToken).ConfigureAwait(false);
        if (active is not null)
        {
            var label = mode == "conversation" ? "通話" : "音声入力";
            return new LaunchOutcome(true, true, "Dots の" + label + "を開始しました。");
        }

        return new LaunchOutcome(
            true,
            false,
            "Dots を開きましたが、音声開始を確認できませんでした。画面で状態を確認してください。");
    }

    private static async Task<AutomationElement?> FindControlAsync(
        AutomationElement root,
        string[] names,
        DateTimeOffset deadline,
        int pollMs,
        CancellationToken cancellationToken)
    {
        while (DateTimeOffset.UtcNow <= deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var name in names)
            {
                var found = FindByName(root, name);
                if (found is not null)
                {
                    return found;
                }
            }

            await Task.Delay(pollMs, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task<AutomationElement?> WaitForDotsScreenAsync(
        AutomationElement root,
        DateTimeOffset deadline,
        int pollMs,
        CancellationToken cancellationToken)
    {
        while (DateTimeOffset.UtcNow <= deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var screen = FindDotsScreen(root);
            if (screen is not null)
            {
                return screen;
            }

            await Task.Delay(pollMs, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private static AutomationElement? FindDotsScreen(AutomationElement root)
    {
        try
        {
            // Verified on Dots 26.1218.14179.0: the Dots screen has a Document named "dot".
            var document = root.FindFirst(
                TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                    new PropertyCondition(AutomationElement.NameProperty, "dot")));
            if (document is not null)
            {
                return document;
            }

            var toolbar = root.FindFirst(
                TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group),
                    new PropertyCondition(AutomationElement.NameProperty, "dot の操作コントロール")));
            return toolbar;
        }
        catch
        {
            return null;
        }
    }

    private static AutomationElement? FindByName(AutomationElement root, string name)
    {
        try
        {
            var condition = new PropertyCondition(AutomationElement.NameProperty, name);
            return root.FindFirst(TreeScope.Descendants, condition);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryClick(AutomationElement element)
    {
        try
        {
            var rectangle = element.Current.BoundingRectangle;
            if (rectangle.IsEmpty || rectangle.Width <= 0 || rectangle.Height <= 0)
            {
                return false;
            }

            NativeWindows.Click(
                (int)Math.Round(rectangle.X + rectangle.Width / 2),
                (int)Math.Round(rectangle.Y + rectangle.Height / 2));
            return true;
        }
        catch
        {
            return false;
        }
    }
}
