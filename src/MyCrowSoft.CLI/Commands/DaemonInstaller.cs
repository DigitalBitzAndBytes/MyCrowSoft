namespace MyCrowSoft.CLI.Commands;

/// <summary>
/// Daemon installer — generates and installs systemd (Linux) or launchd (macOS)
/// service files so the Gateway runs in the background automatically.
/// </summary>
public static class DaemonInstaller
{
    public static async Task InstallAsync(int port = 18789)
    {
        if (OperatingSystem.IsMacOS())
            await InstallLaunchdAsync(port);
        else if (OperatingSystem.IsLinux())
            await InstallSystemdAsync(port);
        else
            Console.WriteLine("  ⚠️  Daemon install is only supported on macOS and Linux.");
    }

    public static async Task UninstallAsync()
    {
        if (OperatingSystem.IsMacOS())
            await UninstallLaunchdAsync();
        else if (OperatingSystem.IsLinux())
            await UninstallSystemdAsync();
    }

    // ── macOS: launchd ───────────────────────────────────────────────

    private static async Task InstallLaunchdAsync(int port)
    {
        var home = Environment.GetEnvironmentVariable("MYCROWSOFT_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mycrowsoft");

        var dotnetPath = GetDotnetPath();
        var gatewayDll = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MyCrowSoft.Gateway.dll");

        var plist = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>Label</key>
                <string>com.mycrowsoft.gateway</string>
                <key>ProgramArguments</key>
                <array>
                    <string>{dotnetPath}</string>
                    <string>{gatewayDll}</string>
                </array>
                <key>EnvironmentVariables</key>
                <dict>
                    <key>MYCROWSOFT_HOME</key>
                    <string>{home}</string>
                    <key>ASPNETCORE_URLS</key>
                    <string>http://127.0.0.1:{port}</string>
                </dict>
                <key>RunAtLoad</key>
                <true/>
                <key>KeepAlive</key>
                <true/>
                <key>StandardOutPath</key>
                <string>{home}/logs/gateway.log</string>
                <key>StandardErrorPath</key>
                <string>{home}/logs/gateway.err</string>
            </dict>
            </plist>
            """;

        var plistPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "LaunchAgents", "com.mycrowsoft.gateway.plist");

        Directory.CreateDirectory(Path.Combine(home, "logs"));
        await File.WriteAllTextAsync(plistPath, plist);

        // Load the service
        var psi = new System.Diagnostics.ProcessStartInfo("launchctl", $"load {plistPath}")
        { UseShellExecute = false };
        System.Diagnostics.Process.Start(psi)?.WaitForExit();

        Console.WriteLine($"  ✅ launchd service installed: {plistPath}");
        Console.WriteLine($"     Logs: {home}/logs/gateway.log");
    }

    private static async Task UninstallLaunchdAsync()
    {
        var plistPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "LaunchAgents", "com.mycrowsoft.gateway.plist");

        if (File.Exists(plistPath))
        {
            var psi = new System.Diagnostics.ProcessStartInfo("launchctl", $"unload {plistPath}")
            { UseShellExecute = false };
            System.Diagnostics.Process.Start(psi)?.WaitForExit();
            File.Delete(plistPath);
            Console.WriteLine("  ✅ launchd service removed");
        }
        await Task.CompletedTask;
    }

    // ── Linux: systemd ───────────────────────────────────────────────

    private static async Task InstallSystemdAsync(int port)
    {
        var home = Environment.GetEnvironmentVariable("MYCROWSOFT_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mycrowsoft");

        var dotnetPath = GetDotnetPath();
        var gatewayDll = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MyCrowSoft.Gateway.dll");

        var unit = $"""
            [Unit]
            Description=MyCrowSoft Gateway
            After=network-online.target
            Wants=network-online.target

            [Service]
            Type=simple
            ExecStart={dotnetPath} {gatewayDll}
            Environment=MYCROWSOFT_HOME={home}
            Environment=ASPNETCORE_URLS=http://127.0.0.1:{port}
            Restart=on-failure
            RestartSec=5
            WorkingDirectory={home}
            StandardOutput=journal
            StandardError=journal

            [Install]
            WantedBy=default.target
            """;

        var userSystemdDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "systemd", "user");

        Directory.CreateDirectory(userSystemdDir);
        var unitPath = Path.Combine(userSystemdDir, "mycrowsoft.service");
        await File.WriteAllTextAsync(unitPath, unit);

        // Enable and start
        Run("systemctl", "--user daemon-reload");
        Run("systemctl", "--user enable mycrowsoft");
        Run("systemctl", "--user start mycrowsoft");

        Console.WriteLine($"  ✅ systemd user service installed: {unitPath}");
        Console.WriteLine("     View logs: journalctl --user -u mycrowsoft -f");
    }

    private static async Task UninstallSystemdAsync()
    {
        Run("systemctl", "--user stop mycrowsoft");
        Run("systemctl", "--user disable mycrowsoft");

        var unitPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "systemd", "user", "mycrowsoft.service");

        if (File.Exists(unitPath))
        {
            File.Delete(unitPath);
            Run("systemctl", "--user daemon-reload");
            Console.WriteLine("  ✅ systemd service removed");
        }
        await Task.CompletedTask;
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private static string GetDotnetPath()
    {
        // Try to find dotnet
        var paths = new[] { "/usr/local/share/dotnet/dotnet", "/usr/bin/dotnet", "/usr/local/bin/dotnet" };
        foreach (var p in paths)
            if (File.Exists(p)) return p;
        return "dotnet"; // Rely on PATH
    }

    private static void Run(string command, string args)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(command, args)
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            System.Diagnostics.Process.Start(psi)?.WaitForExit(5000);
        }
        catch { }
    }
}
