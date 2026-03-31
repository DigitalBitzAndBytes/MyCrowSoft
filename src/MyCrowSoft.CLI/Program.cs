using System.CommandLine;
using MyCrowSoft.CLI.Commands;

namespace MyCrowSoft.CLI;

/// <summary>
/// MyCrowSoft CLI — maps to OpenClaw's CLI surface.
/// Commands: onboard, gateway, agent, send, doctor, channels, pairing, update, etc.
/// 
/// Usage:
///   mycrowsoft onboard --install-daemon
///   mycrowsoft gateway --port 18789 --verbose
///   mycrowsoft agent --message "Ship checklist" --thinking high
///   mycrowsoft doctor
///   mycrowsoft channels status --probe
///   mycrowsoft pairing approve telegram 123456
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        var root = new RootCommand("🐦‍⬛ MyCrowSoft — Personal AI Assistant in C#")
        {
            OnboardCommand.Create(),
            GatewayCommand.Create(),
            DashboardCommand.Create(),
            AgentCommand.Create(),
            SendCommand.Create(),
            DoctorCommand.Create(),
            ChannelsCommand.Create(),
            SkillsCommand.Create(),
            CredentialsCommand.Create(),
            PairingCommand.Create(),
            UpdateCommand.Create(),
        };

        return await root.InvokeAsync(args);
    }
}
