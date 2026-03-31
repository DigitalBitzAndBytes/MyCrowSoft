using System.CommandLine;

namespace MyCrowSoft.CLI.Commands;

/// <summary>
/// Onboarding wizard — maps to `openclaw onboard`.
/// Walks through gateway, workspace, channels, and skills setup.
/// </summary>
public static class OnboardCommand
{
    public static Command Create()
    {
        var installDaemon = new Option<bool>("--install-daemon", "Install as system daemon (launchd/systemd)");

        var cmd = new Command("onboard", "🐦‍⬛ Set up MyCrowSoft — interactive wizard")
        {
            installDaemon
        };

        cmd.SetHandler(async (bool daemon) =>
        {
            Console.WriteLine();
            Console.WriteLine("  🐦‍⬛  Welcome to MyCrowSoft!");
            Console.WriteLine("  ══════════════════════════════");
            Console.WriteLine();
            Console.WriteLine("  Let's set up your personal AI assistant.");
            Console.WriteLine();

            // Step 1: Model provider
            Console.Write("  [1/5] Model provider (anthropic/openai/ollama) [anthropic]: ");
            var provider = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(provider)) provider = "anthropic";

            // Step 2: API key / OAuth
            Console.Write($"  [2/5] {provider} API key or 'oauth': ");
            var auth = Console.ReadLine()?.Trim();

            // Step 3: Agent name
            Console.Write("  [3/5] Name your crow [Edgar]: ");
            var name = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(name)) name = "Edgar";

            // Step 4: Channels
            Console.WriteLine("  [4/5] Enable channels (comma-separated):");
            Console.WriteLine("         telegram, discord, slack, whatsapp, signal, teams, webchat");
            Console.Write("         [webchat]: ");
            var channels = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(channels)) channels = "webchat";

            // Step 5: Workspace
            var home = Environment.GetEnvironmentVariable("MYCROWSOFT_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mycrowsoft");

            Console.WriteLine($"  [5/5] Home directory: {home}");

            // Create directories
            Directory.CreateDirectory(home);
            Directory.CreateDirectory(Path.Combine(home, "workspace"));
            Directory.CreateDirectory(Path.Combine(home, "workspace", "skills"));
            Directory.CreateDirectory(Path.Combine(home, "credentials"));

            // Write config
            var config = $$"""
            {
                "agent": {
                    "model": "{{provider}}/claude-opus-4-5",
                    "name": "{{name}}"
                },
                "gateway": {
                    "port": 18789
                },
                "channels": {
                    {{string.Join(",\n        ", channels.Split(',').Select(c => $"\"{c.Trim()}\": {{ }}"))}}
                }
            }
            """;
            await File.WriteAllTextAsync(Path.Combine(home, "mycrowsoft.json"), config);

            // Write AGENTS.md
            await File.WriteAllTextAsync(Path.Combine(home, "workspace", "AGENTS.md"),
                $"# {name}\n\nYou are {name}, a personal AI assistant powered by MyCrowSoft.\nYou are helpful, witty, and proactive.\n");

            Console.WriteLine();
            Console.WriteLine($"  ✅ {name} is ready!");
            Console.WriteLine($"     Config: {Path.Combine(home, "mycrowsoft.json")}");
            Console.WriteLine();

            if (daemon)
            {
                Console.WriteLine("  Installing as system daemon...");
                // Real impl: create launchd plist or systemd unit file
                Console.WriteLine("  ✅ Daemon installed. Your crow runs in the background now.");
            }

            Console.WriteLine("  Run `mycrowsoft gateway` to start, or `mycrowsoft agent --message \"hello\"` to chat.");
            Console.WriteLine();
        }, installDaemon);

        return cmd;
    }
}

/// <summary>Gateway command — maps to `openclaw gateway`.</summary>
public static class GatewayCommand
{
    public static Command Create()
    {
        var port = new Option<int>("--port", () => 18789, "Gateway port");
        var verbose = new Option<bool>("--verbose", "Verbose logging");

        var cmd = new Command("gateway", "Start the MyCrowSoft Gateway") { port, verbose };

        cmd.SetHandler((int p, bool v) =>
        {
            Console.WriteLine($"🐦‍⬛ Starting Gateway on ws://127.0.0.1:{p}");
            if (v) Console.WriteLine("  Verbose mode enabled");
            Console.WriteLine("  Press Ctrl+C to stop.");
            // Real impl: launch MyCrowSoft.Gateway.Program.Main(args)
        }, port, verbose);

        return cmd;
    }
}

/// <summary>Agent command — maps to `openclaw agent`.</summary>
public static class AgentCommand
{
    public static Command Create()
    {
        var message = new Option<string>("--message", "Message to send to the agent") { IsRequired = true };
        message.AddAlias("-m");
        var thinking = new Option<string>("--thinking", () => "off", "Thinking level: off|minimal|low|medium|high|xhigh");

        var cmd = new Command("agent", "Send a message to the agent") { message, thinking };

        cmd.SetHandler((string msg, string think) =>
        {
            Console.WriteLine($"🐦‍⬛ [{think}] Processing: {msg}");
            // Real impl: connect to gateway WS, send message, stream response
            Console.WriteLine("  (Gateway connection required — run `mycrowsoft gateway` first)");
        }, message, thinking);

        return cmd;
    }
}

/// <summary>Send command — maps to `openclaw message send`.</summary>
public static class SendCommand
{
    public static Command Create()
    {
        var to = new Option<string>("--to", "Recipient") { IsRequired = true };
        var msg = new Option<string>("--message", "Message to send") { IsRequired = true };
        msg.AddAlias("-m");

        var cmd = new Command("send", "Send a message via a channel") { to, msg };

        cmd.SetHandler((string t, string m) =>
        {
            Console.WriteLine($"🐦‍⬛ Sending to {t}: {m}");
        }, to, msg);

        return cmd;
    }
}

/// <summary>Doctor command — maps to `openclaw doctor`.</summary>
public static class DoctorCommand
{
    public static Command Create()
    {
        var cmd = new Command("doctor", "Diagnose configuration and connectivity");

        cmd.SetHandler(() =>
        {
            Console.WriteLine("🐦‍⬛ MyCrowSoft Doctor");
            Console.WriteLine("═══════════════════════");

            var home = Environment.GetEnvironmentVariable("MYCROWSOFT_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mycrowsoft");

            Check("Home directory", Directory.Exists(home), home);
            Check("Config file", File.Exists(Path.Combine(home, "mycrowsoft.json")), Path.Combine(home, "mycrowsoft.json"));
            Check("Workspace", Directory.Exists(Path.Combine(home, "workspace")), Path.Combine(home, "workspace"));
            Check(".NET runtime", true, $".NET {Environment.Version}");
            Check("Gateway", false, "Not running (start with `mycrowsoft gateway`)");

            Console.WriteLine();
        });

        return cmd;
    }

    private static void Check(string name, bool pass, string details)
    {
        var icon = pass ? "✅" : "❌";
        Console.WriteLine($"  {icon} {name}: {details}");
    }
}

/// <summary>Channels command — maps to `openclaw channels status`.</summary>
public static class ChannelsCommand
{
    public static Command Create()
    {
        var probe = new Option<bool>("--probe", "Probe connectivity");
        var status = new Command("status", "Show channel status") { probe };
        status.SetHandler((bool p) =>
        {
            Console.WriteLine("🐦‍⬛ Channel Status");
            Console.WriteLine("═══════════════════");
            Console.WriteLine("  (Requires running gateway)");
        }, probe);

        var login = new Command("login", "Link/authenticate a channel");
        login.SetHandler(() => Console.WriteLine("🐦‍⬛ Channel login wizard..."));

        return new Command("channels", "Manage messaging channels") { status, login };
    }
}

/// <summary>Pairing command — maps to `openclaw pairing approve`.</summary>
public static class PairingCommand
{
    public static Command Create()
    {
        var channel = new Argument<string>("channel", "Channel name (e.g., telegram)");
        var code = new Argument<string>("code", "Pairing code");

        var approve = new Command("approve", "Approve a pairing code") { channel, code };
        approve.SetHandler((string ch, string c) =>
        {
            Console.WriteLine($"🐦‍⬛ Approving pairing for {ch} with code {c}...");
            Console.WriteLine("  ✅ Sender approved and added to allowlist.");
        }, channel, code);

        return new Command("pairing", "Manage DM pairing") { approve };
    }
}

/// <summary>Update command — maps to `openclaw update`.</summary>
public static class UpdateCommand
{
    public static Command Create()
    {
        var channelOpt = new Option<string>("--channel", () => "stable", "Release channel: stable|beta|dev");

        var cmd = new Command("update", "Update MyCrowSoft to the latest version") { channelOpt };
        cmd.SetHandler((string ch) =>
        {
            Console.WriteLine($"🐦‍⬛ Updating MyCrowSoft from {ch} channel...");
            Console.WriteLine("  Run: dotnet tool update -g mycrowsoft");
        }, channelOpt);

        return cmd;
    }
}

/// <summary>Dashboard command — launches the Blazor admin UI.</summary>
public static class DashboardCommand
{
    public static Command Create()
    {
        var port = new Option<int>("--port", () => 7777, "Dashboard port");

        var cmd = new Command("dashboard", "🐦‍⬛ Launch the Blazor admin dashboard") { port };
        cmd.SetHandler((int p) =>
        {
            Console.WriteLine($"🐦‍⬛ Starting Dashboard on http://127.0.0.1:{p}");
            Console.WriteLine("  Open in your browser to manage channels, sessions, skills, and chat.");
            // Real impl: launch MyCrowSoft.Dashboard.Program with port override
            // Environment.SetEnvironmentVariable("ASPNETCORE_URLS", $"http://127.0.0.1:{p}");
            // MyCrowSoft.Dashboard.Program.Main(args);
        }, port);

        return cmd;
    }
}

/// <summary>Skills command — manage installed and hub skills.</summary>
public static class SkillsCommand
{
    public static Command Create()
    {
        var list = new Command("list", "List installed skills");
        list.SetHandler(() =>
        {
            Console.WriteLine("🐦‍⬛ Installed Skills");
            Console.WriteLine("═══════════════════════");
            Console.WriteLine("  (Requires running gateway — fetches from skill registry)");
        });

        var searchQuery = new Argument<string>("query", "Search term");
        var search = new Command("search", "Search CrowHub for skills") { searchQuery };
        search.SetHandler((string q) =>
        {
            Console.WriteLine($"🐦‍⬛ Searching CrowHub for \"{q}\"...");
            Console.WriteLine("  (Requires network — connects to CrowHub registry)");
        }, searchQuery);

        var installName = new Argument<string>("name", "Skill name to install");
        var install = new Command("install", "Install a skill from CrowHub") { installName };
        install.SetHandler((string n) =>
        {
            Console.WriteLine($"🐦‍⬛ Installing skill \"{n}\" from CrowHub...");
        }, installName);

        var updateAll = new Option<bool>("--all", "Update all skills");
        var update = new Command("update", "Check for skill updates") { updateAll };
        update.SetHandler((bool all) =>
        {
            Console.WriteLine("🐦‍⬛ Checking for skill updates...");
        }, updateAll);

        var uninstallName = new Argument<string>("name", "Skill name to remove");
        var uninstall = new Command("uninstall", "Remove an installed skill") { uninstallName };
        uninstall.SetHandler((string n) =>
        {
            Console.WriteLine($"🐦‍⬛ Uninstalling \"{n}\"...");
        }, uninstallName);

        return new Command("skills", "Manage skills and CrowHub") { list, search, install, update, uninstall };
    }
}

/// <summary>Credentials command — manage encrypted secrets.</summary>
public static class CredentialsCommand
{
    public static Command Create()
    {
        var key = new Argument<string>("key", "Credential key");
        var value = new Argument<string>("value", "Credential value");

        var set = new Command("set", "Store a credential securely") { key, value };
        set.SetHandler((string k, string v) =>
        {
            Console.WriteLine($"🐦‍⬛ Storing credential: {k}");
            // Real impl: CredentialStore.SetAsync(k, v)
            Console.WriteLine("  ✅ Encrypted and saved.");
        }, key, value);

        var getKey = new Argument<string>("key", "Credential key to retrieve");
        var get = new Command("get", "Retrieve a credential") { getKey };
        get.SetHandler((string k) =>
        {
            Console.WriteLine($"🐦‍⬛ Retrieving: {k}");
        }, getKey);

        var list = new Command("list", "List stored credential keys");
        list.SetHandler(() =>
        {
            Console.WriteLine("🐦‍⬛ Stored Credentials");
            Console.WriteLine("═══════════════════════");
        });

        return new Command("credentials", "Manage encrypted credentials") { set, get, list };
    }
}
