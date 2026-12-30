using Microsoft.Win32;
using AgentWake.Core.Configuration;

namespace AgentWake.App;

internal static class Program
{
    /// <summary>
    /// The main entry point for the application. A named mutex prevents two tray instances from
    /// sharing the microphone and racing on the same configuration file.
    /// </summary>
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        var configPath = ConfigStore.DefaultConfigPath();
        for (var i = 0; i < args.Length; i++)
        {
            if ((args[i] == "--config" || args[i] == "-c") && i + 1 < args.Length)
            {
                configPath = args[++i];
            }
        }

        using var mutex = new Mutex(true, @"Local\AgentWake.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "agent-wake は既に起動しています。通知領域のアイコンを確認してください。",
                "agent-wake",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        using var context = new TrayApplicationContext(configPath);
        Application.Run(context);
    }
}

internal static class AutostartManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AgentWake";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (key is null)
        {
            throw new InvalidOperationException("自動起動の設定を保存できませんでした。");
        }

        if (enabled)
        {
            var exe = Environment.ProcessPath
                ?? throw new InvalidOperationException("実行ファイルのパスを取得できませんでした。");
            key.SetValue(ValueName, "\"" + exe + "\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
