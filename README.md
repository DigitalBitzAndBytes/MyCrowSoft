# 🐦‍⬛ MyCrowSoft — Personal AI Assistant in C#

**CAW! CAW!**

[![.NET 9](https://img.shields.io/badge/.NET-9.0-512BD4?style=for-the-badge&logo=dotnet)](https://dotnet.microsoft.com)
[![C# 13](https://img.shields.io/badge/C%23-13-239120?style=for-the-badge&logo=csharp)](https://learn.microsoft.com/en-us/dotnet/csharp/)
[![MIT License](https://img.shields.io/badge/License-MIT-blue.svg?style=for-the-badge)](LICENSE)

**MyCrowSoft** is a *personal AI assistant* you run on your own devices, written entirely in **C# / .NET 9**.
It answers you on the channels you already use (WhatsApp, Telegram, Slack, Discord, Signal, iMessage, Microsoft Teams, WebChat).
It can browse the web, manage your files, run commands, and remember everything.

Inspired by [OpenClaw](https://openclaw.ai) 🦞 — reimagined for the .NET ecosystem. 🐦‍⬛

---

## Table of Contents

- [Architecture](#architecture)
- [Getting Started](#getting-started)
  - [Prerequisites](#prerequisites)
  - [Install](#install)
  - [From Source](#from-source)
  - [Docker](#docker)
- [Configuration](#configuration)
- [Gateway Setup](#gateway-setup)
- [Channel Setup](#channel-setup)
  - [Telegram](#telegram)
  - [Discord](#discord)
  - [Slack](#slack)
  - [Microsoft Teams](#microsoft-teams)
  - [WhatsApp](#whatsapp)
  - [Signal](#signal)
  - [iMessage (native macOS)](#imessage-native-macos)
  - [BlueBubbles (iMessage from any platform)](#bluebubbles-imessage-from-any-platform)
  - [WebChat](#webchat)
- [Skills & Tools](#skills--tools)
- [Chat Commands](#chat-commands)
- [DI Registration](#di-registration)
- [Security Model](#security-model)
- [Building & Distribution](#building--distribution)
- [Solution Structure](#solution-structure)
- [License](#license)

---

## Architecture

```
WhatsApp / Telegram / Slack / Discord / Signal / Teams / WebChat
               │
               ▼
┌───────────────────────────────┐
│         Gateway (ASP.NET)     │
│        (control plane)        │
│     ws://127.0.0.1:18789      │
└──────────────┬────────────────┘
               │
               ├─ CrowAgent (AI brain)
               ├─ CLI (mycrowsoft …)
               ├─ WebChat UI
               ├─ Quartz.NET Heartbeats
               └─ Playwright Browser
```

---

## Getting Started

### Prerequisites

| Requirement | Details |
|---|---|
| **.NET 9 SDK** | [Download](https://dotnet.microsoft.com/en-us/download/dotnet/9.0) |
| **AI Model API Key** | An API key for your LLM provider (e.g., `ANTHROPIC_API_KEY` or `OPENAI_API_KEY`) set as an environment variable |
| **Channel credentials** | Bot tokens / app tokens for whichever channels you want to enable (see [Channel Setup](#channel-setup)) |

### Install

```bash
# Install as .NET global tool
dotnet tool install -g mycrowsoft

# Meet your crow
mycrowsoft onboard --install-daemon

# Start the gateway
mycrowsoft gateway --port 18789 --verbose
```

### From Source

```bash
git clone https://github.com/mycrowsoft/mycrowsoft.git
cd mycrowsoft
dotnet build
dotnet run --project src/MyCrowSoft.CLI -- onboard
```

### Docker

```bash
docker pull ghcr.io/mycrowsoft/mycrowsoft:latest
docker run -d --name mycrow \
  -v ~/.mycrowsoft:/data \
  -p 18789:18789 \
  -e ANTHROPIC_API_KEY=sk-ant-... \
  ghcr.io/mycrowsoft/mycrowsoft:latest
```

---

## Configuration

All configuration lives in `~/.mycrowsoft/mycrowsoft.json`. Override the home directory with the `MYCROWSOFT_HOME` environment variable.

### Directory Layout

```
~/.mycrowsoft/
├── mycrowsoft.json          # Main configuration file
├── crow.db                  # SQLite memory database
├── credentials/             # OAuth tokens, API keys
│   ├── gmail.json           # Google OAuth credentials (optional)
│   ├── google.json          # Google Calendar credentials (optional)
│   └── whatsapp/            # WhatsApp session data (auto-generated)
└── workspace/               # Agent workspace for file operations
```

### Minimal Configuration

```json
{
  "agent": {
    "model": "anthropic/claude-opus-4-6",
    "name": "Edgar",
    "maxTokens": 8192,
    "temperature": 0.7
  },
  "gateway": {
    "port": 18789,
    "bind": "loopback"
  }
}
```

### Full Configuration Reference

```json
{
  "agent": {
    "model": "anthropic/claude-opus-4-6",
    "name": "Edgar",
    "maxTokens": 8192,
    "temperature": 0.7,
    "thinkingLevel": "Off",
    "fallbackModel": "openai/gpt-4o",
    "workspace": null
  },
  "gateway": {
    "port": 18789,
    "bind": "loopback",
    "verbose": false,
    "auth": {
      "mode": "token",
      "token": null,
      "password": null,
      "allowTailscale": true
    },
    "tailscale": {
      "mode": "Off",
      "resetOnExit": false
    }
  },
  "channels": {
    "telegram":    { "botToken": "..." },
    "discord":     { "token": "...", "nativeCommands": true, "textCommands": true },
    "slack":       { "botToken": "xoxb-...", "appToken": "xapp-..." },
    "teams":       { "appId": "...", "appPassword": "..." },
    "whatsApp":    { "bridgePath": null, "authDir": null },
    "signal":      { "phoneNumber": "+1234567890" },
    "webChat":     { "enabled": true },
    "blueBubbles": { "serverUrl": "http://mac:1234", "password": "...", "webhookUrl": null }
  },
  "browser": {
    "enabled": false,
    "chromePath": null
  },
  "sandbox": {
    "mode": "none"
  }
}
```

> **Tip:** You only need to include the channels you want to use. Any channel key that is `null` or missing is simply not started.

---

## Gateway Setup

The Gateway is an ASP.NET Core application that serves as the central control plane. All channels, skills, and the agent runtime are wired into the Gateway.

### Starting the Gateway

```bash
# Via CLI
mycrowsoft gateway --port 18789 --verbose

# Via dotnet run (from source)
dotnet run --project src/MyCrowSoft.Gateway
```

### Gateway Endpoints

| Endpoint | Method | Description |
|---|---|---|
| `/ws` | WebSocket | Control plane — CLI and WebChat clients connect here |
| `/health` | GET | Health check — returns status of all subsystems |
| `/api/sessions` | GET | List active agent sessions |
| `/api/channels` | GET | List all channels and their connection status |
| `/api/messages` | POST | Microsoft Teams Bot Framework incoming messages |
| `/slack/commands` | POST | Slack slash command handler |
| `/webhook/bluebubbles` | POST | BlueBubbles incoming message webhook |
| `/webhook/{path}` | POST | Generic webhook receiver for custom integrations |

### Exposing the Gateway

By default the Gateway binds to `loopback` (127.0.0.1). For channels that require a public URL (Teams, Slack webhooks, BlueBubbles webhooks), you need to expose the Gateway:

| Method | Config |
|---|---|
| **Dev Tunnels** (VS) | Use Visual Studio Dev Tunnels — zero config |
| **ngrok** | `ngrok http 18789` |
| **Tailscale Funnel** | Set `"gateway": { "tailscale": { "mode": "Funnel" } }` |
| **Cloud Deploy** | Deploy to Azure App Service / Container Apps with a public URL |

---

## Channel Setup

Each channel connects MyCrowSoft to a messaging platform. Enable a channel by adding its configuration block to `mycrowsoft.json` under `"channels"`.

---

### Telegram

Connect to Telegram via the [Telegram Bot API](https://core.telegram.org/bots/api). Supports polling (no public URL needed) and webhook mode.

#### What You Need

| Item | How to Get It |
|---|---|
| **Bot Token** | Message [@BotFather](https://t.me/BotFather) on Telegram → `/newbot` → copy the token |

#### Configuration

```json
{
  "channels": {
    "telegram": {
      "botToken": "123456789:ABCdefGHIjklMNOpqrsTUVwxyz"
    }
  }
}
```

#### Optional: Webhook Mode

By default, MyCrowSoft uses **long polling** (no public URL needed). To use webhooks instead (lower latency, recommended for production):

```json
{
  "channels": {
    "telegram": {
      "botToken": "123456789:ABCdefGHIjklMNOpqrsTUVwxyz",
      "webhookUrl": "https://your-domain.com/webhook/telegram"
    }
  }
}
```

#### Features

- ✅ Text messages (HTML formatting, 4096-char chunking)
- ✅ Document / file attachments
- ✅ Typing indicators
- ✅ Group chats and DMs
- ✅ Polling mode (no public URL needed) or webhook mode

---

### Discord

Connect to Discord via [Discord.Net](https://discordnet.dev/). Supports text messages, DMs, @mentions, and slash commands.

#### What You Need

| Item | How to Get It |
|---|---|
| **Bot Token** | [Discord Developer Portal](https://discord.com/developers/applications) → New Application → Bot → Reset Token → copy |
| **Privileged Intents** | In the Bot settings, enable **Message Content Intent** |
| **Invite URL** | OAuth2 → URL Generator → select `bot` + `applications.commands` scopes → select permissions → copy URL → open in browser to invite bot to your server |

#### Configuration

```json
{
  "channels": {
    "discord": {
      "token": "MTIzNDU2Nzg5.ABCDEF.ghijklmnopqrstuvwxyz",
      "nativeCommands": true,
      "textCommands": true
    }
  }
}
```

| Option | Default | Description |
|---|---|---|
| `token` | *(required)* | Discord bot token |
| `nativeCommands` | `false` | Register `/ask`, `/status`, `/clear`, `/talk` slash commands with Discord |
| `textCommands` | `true` | Respond to DMs and @mentions in text channels |

#### Slash Commands

When `nativeCommands` is enabled, MyCrowSoft registers these global slash commands:

| Command | Description |
|---|---|
| `/ask [prompt]` | Ask the agent a question |
| `/status` | Show agent and channel status |
| `/clear` | Clear conversation history |
| `/talk` | Toggle talk mode (voice) |

#### Features

- ✅ Text messages (2000-char chunking)
- ✅ DM conversations
- ✅ @mention replies in guild channels
- ✅ Slash commands
- ✅ Typing indicators
- ✅ Multi-guild support

---

### Slack

Connect to Slack via [Socket Mode](https://api.slack.com/apis/socket-mode) (no public URL needed). Uses the Bot Token for sending and the App Token for receiving.

#### What You Need

| Item | How to Get It |
|---|---|
| **Bot Token** (`xoxb-...`) | [api.slack.com/apps](https://api.slack.com/apps) → Create New App → OAuth & Permissions → Install to Workspace → copy Bot User OAuth Token |
| **App Token** (`xapp-...`) | Same app → Basic Information → App-Level Tokens → Generate Token → select `connections:write` scope → copy |
| **Socket Mode** | Settings → Socket Mode → Enable Socket Mode |
| **Event Subscriptions** | Event Subscriptions → Enable → subscribe to `message.channels`, `message.groups`, `message.im` events |
| **Bot Scopes** | OAuth & Permissions → add scopes: `chat:write`, `channels:history`, `groups:history`, `im:history`, `commands` |

#### Configuration

```json
{
  "channels": {
    "slack": {
      "botToken": "xoxb-your-bot-token",
      "appToken": "xapp-your-app-token"
    }
  }
}
```

#### Optional: Slash Commands

Register slash commands in your Slack App configuration at [api.slack.com](https://api.slack.com/apps):

1. Go to **Slash Commands** → Create New Command
2. Set the Request URL to `https://your-domain.com/slack/commands` (only needed if using HTTP mode, not Socket Mode)
3. Recommended commands: `/ask`, `/status`, `/clear`, `/talk`

> With Socket Mode enabled, slash commands are delivered over the WebSocket — no public URL needed.

#### Features

- ✅ Socket Mode (no public URL needed)
- ✅ Text messages with Markdown formatting
- ✅ Slash command handling
- ✅ Interactive payload handling (buttons, modals)
- ✅ Thread support
- ✅ Multi-workspace

---

### Microsoft Teams

Connect to Microsoft Teams via the [Bot Framework SDK](https://learn.microsoft.com/en-us/azure/bot-service/). Receives messages via HTTP webhook and sends proactive replies via the Bot Framework adapter.

#### What You Need

| Item | How to Get It |
|---|---|
| **Azure Bot Registration** | [Azure Portal](https://portal.azure.com) → Create a resource → Azure Bot → fill in details |
| **App ID** | Azure Bot → Configuration → Microsoft App ID |
| **App Password** | Azure Bot → Configuration → Manage Password → New client secret → copy the value |
| **Messaging Endpoint** | Set to `https://your-domain.com/api/messages` in the Azure Bot Configuration |

> ⚠️ **Teams requires a publicly accessible HTTPS endpoint.** Use Dev Tunnels, ngrok, or deploy to Azure.

#### Configuration

```json
{
  "channels": {
    "teams": {
      "appId": "12345678-1234-1234-1234-123456789012",
      "appPassword": "your-client-secret-value"
    }
  }
}
```

#### Setup Steps

1. **Register an Azure Bot** in the [Azure Portal](https://portal.azure.com)
2. **Copy the App ID and Password** into `mycrowsoft.json`
3. **Set the Messaging Endpoint** to `https://<your-host>/api/messages`
4. **Install the bot** in Teams:
   - Azure Portal → Channels → Microsoft Teams → Save
   - Or use the Teams App Studio to create a custom app manifest
5. **Start the Gateway** — the bot will begin receiving messages at `/api/messages`

#### Local Development

```bash
# Start the gateway
dotnet run --project src/MyCrowSoft.Gateway

# Expose with Dev Tunnels (Visual Studio) or ngrok
ngrok http 18789

# Set the ngrok URL as the Messaging Endpoint in Azure Bot Configuration
# e.g., https://abc123.ngrok.io/api/messages
```

#### Features

- ✅ 1:1 chat and group conversations
- ✅ Proactive messaging (agent can reply asynchronously)
- ✅ Typing indicators
- ✅ Hero Card attachments
- ✅ Conversation reference storage for persistent sessions

---

### WhatsApp

Connect to WhatsApp via a Node.js sidecar using [@whiskeysockets/baileys](https://github.com/WhiskeySockets/Baileys). MyCrowSoft spawns a small `wa-bridge` process and communicates over stdio JSON lines.

#### What You Need

| Item | How to Get It |
|---|---|
| **Node.js 18+** | [nodejs.org](https://nodejs.org) |
| **WhatsApp account** | A phone with WhatsApp — you'll scan a QR code to link |

#### Setup

```bash
# Install the bridge dependencies
cd src/MyCrowSoft.Channels/WhatsApp/wa-bridge
npm install
```

#### Configuration

```json
{
  "channels": {
    "whatsApp": {
      "bridgePath": null,
      "authDir": null
    }
  }
}
```

| Option | Default | Description |
|---|---|---|
| `bridgePath` | Auto-detected from build output | Path to `wa-bridge/index.js` |
| `authDir` | `~/.mycrowsoft/credentials/whatsapp` | WhatsApp session auth data directory |

#### First Run — QR Pairing

When the bridge starts for the first time, it prints a QR code to the console:

```
[WhatsApp] Scan QR code to pair:
█████████████████████████████
█████████████████████████████
...
```

Open WhatsApp on your phone → Settings → Linked Devices → Link a Device → scan the QR code.

Once paired, the session is saved to `authDir` and subsequent starts connect automatically.

#### Features

- ✅ Text messages
- ✅ Typing indicators
- ✅ QR code pairing
- ✅ Session persistence (auto-reconnect)
- ✅ Runs on any platform (Windows, macOS, Linux)

---

### Signal

Connect to Signal via [signal-cli](https://github.com/AsamK/signal-cli) running as a JSON-RPC daemon subprocess.

#### What You Need

| Item | How to Get It |
|---|---|
| **signal-cli** | [Install signal-cli](https://github.com/AsamK/signal-cli#installation) (Java required) |
| **Registered phone number** | Register with `signal-cli -u +1234567890 register` and verify with `signal-cli -u +1234567890 verify CODE` |

#### Setup

```bash
# Install signal-cli (example: Linux/macOS via manual download)
# See https://github.com/AsamK/signal-cli/releases

# Register your phone number
signal-cli -u +1234567890 register
signal-cli -u +1234567890 verify 123-456
```

#### Configuration

```json
{
  "channels": {
    "signal": {
      "phoneNumber": "+1234567890"
    }
  }
}
```

#### Features

- ✅ Text messages
- ✅ 1:1 conversations
- ✅ Runs as daemon subprocess (auto-managed by MyCrowSoft)
- ⚠️ No typing indicators (signal-cli limitation)
- ⚠️ Requires Java runtime for signal-cli

---

### iMessage (native macOS)

Connect directly to iMessage on macOS by polling the Messages SQLite database and sending via AppleScript.

> ⚠️ **macOS only.** For iMessage from any platform, see [BlueBubbles](#bluebubbles-imessage-from-any-platform) below.

#### What You Need

| Item | How to Get It |
|---|---|
| **macOS** | MyCrowSoft must be running on macOS |
| **Messages.app** | Must be signed in to Messages with your Apple ID |
| **Full Disk Access** | System Settings → Privacy & Security → Full Disk Access → add your terminal / MyCrowSoft |

#### Configuration

No additional configuration needed — just add an empty block or omit it (the iMessage channel auto-detects macOS):

```json
{
  "channels": {}
}
```

Register the iMessage channel in your DI setup if running from source:

```csharp
.AddChannel<IMessageChannel>()
```

#### Features

- ✅ Send via AppleScript
- ✅ Receive by polling `~/Library/Messages/chat.db`
- ⚠️ macOS only
- ⚠️ No typing indicators
- ⚠️ Requires Full Disk Access permission

---

### BlueBubbles (iMessage from any platform)

Connect to iMessage from **any platform** via [BlueBubbles](https://bluebubbles.app) — a self-hosted iMessage bridge that runs on a Mac and exposes a REST API.

#### What You Need

| Item | How to Get It |
|---|---|
| **BlueBubbles Server** | Install on a Mac that stays online — [bluebubbles.app](https://bluebubbles.app) |
| **Server URL** | The URL where BlueBubbles Server is accessible (e.g., `http://192.168.1.100:1234`) |
| **Server Password** | Set during BlueBubbles Server setup |

#### Configuration

```json
{
  "channels": {
    "blueBubbles": {
      "serverUrl": "http://192.168.1.100:1234",
      "password": "your-server-password",
      "webhookUrl": null,
      "pollIntervalMs": 3000
    }
  }
}
```

| Option | Default | Description |
|---|---|---|
| `serverUrl` | *(required)* | BlueBubbles Server URL |
| `password` | *(required)* | Server authentication password |
| `webhookUrl` | `null` | If set, BlueBubbles pushes messages to this URL instead of MyCrowSoft polling. Set to `https://your-domain.com/webhook/bluebubbles` |
| `pollIntervalMs` | `3000` | Polling interval in milliseconds (only used when `webhookUrl` is null) |

#### Setup Steps

1. **Install BlueBubbles Server** on a Mac (always-on Mac mini recommended)
2. **Copy the server URL and password** into `mycrowsoft.json`
3. **Optionally set a webhook URL** — if your Gateway is publicly accessible, this gives instant delivery instead of polling
4. **Start the Gateway** — MyCrowSoft will connect to BlueBubbles and begin receiving iMessages

#### Features

- ✅ Send and receive iMessages from any platform
- ✅ REST API for sending
- ✅ Webhook or polling for receiving
- ✅ Typing indicators (sent via REST, received via webhook)
- ✅ Chat management (list chats, read messages)

---

### WebChat

WebChat is built into the Gateway — no external services needed. Connect to it via the Gateway WebSocket at `/ws`.

#### Configuration

```json
{
  "channels": {
    "webChat": {
      "enabled": true
    }
  }
}
```

#### Usage

WebChat is served directly from the Gateway. Connect with:
- The MyCrowSoft CLI: `mycrowsoft agent "Hello!"`
- The MyCrowSoft Dashboard (Blazor)
- Any WebSocket client connecting to `ws://localhost:18789/ws`

#### Features

- ✅ Zero configuration
- ✅ Works on localhost (no public URL needed)
- ✅ WebSocket-based real-time messaging
- ✅ Streaming responses

---

## Skills & Tools

MyCrowSoft ships with these built-in skills, all registered via DI:

| Skill | Category | Description |
|---|---|---|
| `gmail` | Communication | Search, read, send, reply, label Gmail messages (requires Google OAuth) |
| `calendar` | Productivity | Create, list, update, delete calendar events (requires Google OAuth) |
| `cron` | Automation | List, create, delete scheduled heartbeat tasks |
| `sessions_list` | System | List active agent sessions |
| `sessions_send` | System | Send messages between sessions (agent-to-agent) |
| `sessions_history` | System | View session conversation history |
| `sessions_spawn` | System | Spawn sub-agent sessions |
| `memory_store` | Memory | Store a memory entry |
| `memory_search` | Memory | Search stored memories |
| `canvas` | Canvas | Create and manage Canvas/A2UI artifacts |
| `node_invoke` | Nodes | Invoke tools on remote device nodes |
| `web_search` | Web | Search the web via Brave, Bing, or SearXNG |
| `web_fetch` | Web | Fetch and extract content from a URL |
| `github` | Development | 21 GitHub actions via Octokit (repos, issues, PRs, search) |
| `coding_agent` | Development | Autonomous coding sub-agent (plan, implement, test, review) |
| `mcp` | MCP | Connect to MCP tool servers (stdio + SSE transports) |
| `image_gen` | Media | Generate, edit, and create variations of images via OpenAI |
| `read` | Filesystem | Read files with optional line range selection |
| `write` | Filesystem | Write or append content to files |
| `edit` | Filesystem | Find-and-replace editing within files |
| `bash` | System | Execute shell commands with permission checks and timeout |

---

## Chat Commands

Send these in any channel:

| Command | Description |
|---|---|
| `/status` | Session status (model, tokens, usage) |
| `/new` or `/reset` | Reset the session |
| `/compact` | Compact session context |
| `/think <level>` | Set thinking level: `off`, `minimal`, `low`, `medium`, `high`, `xhigh` |
| `/verbose on\|off` | Toggle verbose mode |
| `/usage off\|tokens\|full` | Set usage display mode |

---

## DI Registration

The Gateway wires everything together via the MyCrowSoft DI builder:

```csharp
builder.Services
    .AddMyCrowSoft()

    // Channels
    .AddChannel<TelegramChannel>()
    .AddChannel<DiscordChannel>()
    .AddChannel<SlackChannel>()
    .AddChannel<TeamsChannel>()
    .AddChannel<WebChatChannel>()
    .AddChannel<BlueBubblesChannel>()

    // Skills
    .AddSkill<GmailSkill>()
    .AddSkill<CalendarSkill>()
    .AddSkill<SessionsListSkill>()
    .AddSkill<SessionsSendSkill>()
    .AddSkill<CronSkill>()
    .AddSkill<MemoryStoreSkill>()
    .AddSkill<MemorySearchSkill>()
    .AddSkill<CanvasSkill>()
    .AddSkill<NodeInvokeSkill>()
    .AddSkill<WebSearchSkill>()
    .AddSkill<WebFetchSkill>()
    .AddSkill<GitHubSkill>()
    .AddSkill<CodingAgentSkill>()
    .AddSkill<McpClientSkill>()
    .AddSkill<ImageGenSkill>()

    // Tools
    .AddSkill<FileReadSkill>()
    .AddSkill<FileWriteSkill>()
    .AddSkill<FileEditSkill>()
    .AddSkill<BashExecutor>()

    // Heartbeats
    .AddHeartbeat("0 8 * * *", "Morning briefing")
    .AddHeartbeat("0 18 * * *", "Evening wrap-up");
```

---

## Security Model

- **Default:** tools run on host for the `main` session (full access for just you).
- **Sandbox mode:** set `sandbox.mode: "non-main"` to run non-main sessions in Docker containers.
- **DM pairing:** unknown senders receive a pairing code. Approve with `mycrowsoft pairing approve <channel> <code>`.

---

## Building & Distribution

MyCrowSoft can be distributed as a **.NET global tool**, a **self-contained single-file executable**, a **tarball/zip**, or a **Docker image**.

### .NET Global Tool

The CLI project is already configured with `PackAsTool=true`. Users with the .NET 9 SDK can install directly:

```bash
# Pack locally
dotnet pack src/MyCrowSoft.CLI -c Release

# Install from local package
dotnet tool install -g --add-source src/MyCrowSoft.CLI/bin/Release mycrowsoft

# Or publish to NuGet and install from there
dotnet nuget push src/MyCrowSoft.CLI/bin/Release/mycrowsoft.*.nupkg --source https://api.nuget.org/v3/index.json --api-key YOUR_KEY
dotnet tool install -g mycrowsoft
```

### Self-Contained Executable

Publish a single-file executable with the .NET runtime bundled — no SDK required on the target machine:

```bash
# Windows x64
dotnet publish src/MyCrowSoft.CLI -c Release -r win-x64 -o dist/win-x64

# Linux x64
dotnet publish src/MyCrowSoft.CLI -c Release -r linux-x64 -o dist/linux-x64

# macOS Apple Silicon
dotnet publish src/MyCrowSoft.CLI -c Release -r osx-arm64 -o dist/osx-arm64

# macOS Intel
dotnet publish src/MyCrowSoft.CLI -c Release -r osx-x64 -o dist/osx-x64
```

This produces a single `mycrowsoft` (or `mycrowsoft.exe` on Windows) in the output directory.

> The `.csproj` already sets `PublishSingleFile`, `EnableCompressionInSingleFile`, and `IncludeNativeLibrariesForSelfExtract`. `SelfContained` activates automatically when you pass `-r <RID>` — just pick your target and go.

### Tarball / Zip

After publishing, package the output for distribution:

```bash
# Linux tarball
tar -czf mycrowsoft-linux-x64.tar.gz -C dist/linux-x64 .

# macOS tarball
tar -czf mycrowsoft-osx-arm64.tar.gz -C dist/osx-arm64 .

# Windows zip (PowerShell)
Compress-Archive -Path dist/win-x64/* -DestinationPath mycrowsoft-win-x64.zip
```

### Docker

```bash
docker build -t mycrowsoft .
docker run -d --name mycrow \
  -v ~/.mycrowsoft:/data \
  -p 18789:18789 \
  -e ANTHROPIC_API_KEY=sk-ant-... \
  mycrowsoft
```

### All-Platform Build Script

Build all targets at once:

```bash
#!/usr/bin/env bash
set -e
RIDS=("win-x64" "linux-x64" "osx-arm64" "osx-x64")
for rid in "${RIDS[@]}"; do
  echo "Publishing $rid..."
  dotnet publish src/MyCrowSoft.CLI -c Release -r "$rid" -o "dist/$rid"
done

# Package
tar -czf dist/mycrowsoft-linux-x64.tar.gz -C dist/linux-x64 .
tar -czf dist/mycrowsoft-osx-arm64.tar.gz -C dist/osx-arm64 .
tar -czf dist/mycrowsoft-osx-x64.tar.gz   -C dist/osx-x64 .
cd dist/win-x64 && zip -r ../mycrowsoft-win-x64.zip . && cd ../..

echo "Done! Artifacts in dist/"
```

### Runtime Identifiers (RIDs)

| RID | Platform |
|---|---|
| `win-x64` | Windows 64-bit |
| `win-arm64` | Windows ARM64 |
| `linux-x64` | Linux 64-bit (Ubuntu, Debian, Fedora, etc.) |
| `linux-arm64` | Linux ARM64 (Raspberry Pi 4/5, AWS Graviton) |
| `osx-arm64` | macOS Apple Silicon (M1/M2/M3/M4) |
| `osx-x64` | macOS Intel |

> **Note:** Playwright browser automation requires Chromium binaries installed separately on the target machine. Run `playwright install chromium` after extracting, or set `browser.chromePath` in `mycrowsoft.json` to point to an existing Chrome installation.

---

## Solution Structure

```
MyCrowSoft.sln
├── src/
│   ├── MyCrowSoft.Core/          # Core interfaces & models
│   │   ├── Agents/               # ICrowAgent, CrowAgent, CrowMessage
│   │   ├── Channels/             # ICrowChannel, ChannelRouter
│   │   ├── Memory/               # ICrowMemory, SqliteMemory
│   │   ├── Models/               # IModelProvider, FailoverProvider
│   │   ├── Sessions/             # ICrowSession, SessionManager
│   │   ├── Skills/               # ICrowSkill, SkillRegistry
│   │   ├── Security/             # ICrowSecurity, DM pairing, sandboxing
│   │   ├── Config/               # MyCrowSoftConfig (mycrowsoft.json)
│   │   ├── Voice/                # ICrowVoice, CrowVoice (TTS/STT/Wake)
│   │   └── Nodes/                # INodeManager, CrowNode
│   │
│   ├── MyCrowSoft.Gateway/       # ASP.NET WebSocket control plane
│   │   ├── WebSocket/            # GatewayServer
│   │   ├── Cron/                 # HeartbeatScheduler (Quartz.NET)
│   │   ├── Health/               # GatewayDoctor
│   │   └── Webhooks/             # Webhook handlers
│   │
│   ├── MyCrowSoft.Channels/      # Channel implementations
│   │   ├── Telegram/             # Telegram.Bot 22.9.0
│   │   ├── Discord/              # Discord.Net 3.16.0
│   │   ├── Slack/                # Socket Mode (WebSocket)
│   │   ├── Teams/                # Bot Framework 4.22.9
│   │   ├── WebChat/              # Gateway-hosted WebChat
│   │   ├── BlueBubbles/          # BlueBubbles REST API
│   │   └── AdditionalChannels.cs # WhatsApp (Baileys bridge), Signal (signal-cli), iMessage (AppleScript)
│   │
│   ├── MyCrowSoft.Tools/         # Tool implementations
│   │   ├── Browser/              # Playwright browser control
│   │   ├── FileSystem/           # read/write/edit tools
│   │   └── Process/              # bash executor with permissions
│   │
│   ├── MyCrowSoft.Skills/        # Bundled skills
│   │   ├── BundledSkills.cs      # Gmail, Calendar, Cron, Sessions
│   │   ├── GitHub/               # GitHub API (Octokit 13.0.1)
│   │   ├── CodingAgent/          # Autonomous coding sub-agent
│   │   ├── Memory/               # memory_store, memory_search
│   │   ├── Canvas/               # Canvas/A2UI artifact management
│   │   ├── Nodes/                # Device node invoke/list/describe
│   │   ├── Web/                  # web_search (Brave/Bing/SearXNG), web_fetch
│   │   ├── Sessions/             # sessions_history, sessions_spawn
│   │   ├── Mcp/                  # MCP client (stdio + SSE transports)
│   │   └── ImageGen/             # Image generation (OpenAI Images API)
│   │
│   ├── MyCrowSoft.Dashboard/     # Blazor Server dashboard
│   │
│   ├── MyCrowSoft.CLI/           # CLI tool (dotnet tool)
│   │   └── Commands/             # onboard, gateway, agent, doctor, etc.
│   │
│   └── MyCrowSoft.Tests/         # xUnit tests (60 tests)
│
├── Dockerfile
├── docker-compose.yml
└── README.md
```

## Key Subsystems

| Subsystem | OpenClaw Equivalent | MyCrowSoft Implementation |
|---|---|---|
| Agent Runtime | Pi agent (RPC) | `ICrowAgent` / `CrowAgent` |
| Channels | grammY, discord.js, Bolt, Teams | `Telegram.Bot`, `Discord.Net`, `Bot Framework` |
| Memory | SQLite + embeddings | `SqliteMemory` / `ICrowMemory` |
| Memory Tools | memory_store / memory_search | `MemoryStoreSkill` / `MemorySearchSkill` |
| Models | Anthropic/OpenAI SDK | `IModelProvider` + failover |
| Sessions | Session model + sessions_* | `ICrowSession` / `SessionManager` |
| Skills | Skills platform | `ICrowSkill` / `ISkillRegistry` |
| Security | DM pairing + sandbox | `ICrowSecurity` / `ICrowPermission` |
| Gateway | WS control plane | ASP.NET WebSocket + minimal API |
| Heartbeats | Cron + wakeups | Quartz.NET scheduler |
| Browser | CDP control | Playwright for .NET |
| Canvas | A2UI + Canvas | `ICrowCanvas` / `CanvasSkill` |
| Nodes | node.invoke / node.list | `INodeManager` / `NodeInvokeSkill` |
| Web | web_search / web_fetch | `WebSearchSkill` / `WebFetchSkill` |
| GitHub | GitHub skill | `GitHubSkill` (Octokit) |
| Coding Agent | coding-agent skill | `CodingAgentSkill` |
| MCP | MCP client | `McpClientSkill` (stdio + SSE) |
| Image Gen | Image generation | `ImageGenSkill` (OpenAI Images) |
| Voice | Voice wake + talk mode | `CrowVoice` (Whisper STT + ElevenLabs/OpenAI TTS) |
| CLI | openclaw CLI | System.CommandLine |
| Config | openclaw.json | `MyCrowSoftConfig` |
| Dashboard | Web UI | Blazor Server |

---

## License

MIT — Not affiliated with Microsoft. We just like crows and C#.

Built by the MyCrowSoft community. 🐦‍⬛
