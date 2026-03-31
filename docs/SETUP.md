# 🐦‍⬛ MyCrowSoft — Setup Guide

## Quick Start

```bash
dotnet tool install -g mycrowsoft
mycrowsoft onboard
mycrowsoft gateway
```

The onboard wizard walks you through everything below interactively.
This doc is for manual setup or reference.

---

## 1. Model Provider (Required)

You need at least one LLM provider. Set via `mycrowsoft onboard` or edit `~/.mycrowsoft/mycrowsoft.json`.

### Anthropic (Recommended)

1. Go to [console.anthropic.com](https://console.anthropic.com)
2. Create an API key
3. Set it:
   ```bash
   export ANTHROPIC_API_KEY=sk-ant-...
   ```
   Or store encrypted:
   ```bash
   mycrowsoft credentials set anthropic_api_key sk-ant-...
   ```

### OpenAI

1. Go to [platform.openai.com/api-keys](https://platform.openai.com/api-keys)
2. Create a key
3. `export OPENAI_API_KEY=sk-...`

### Ollama (Local, Free)

1. Install from [ollama.com](https://ollama.com)
2. `ollama pull llama3.1:70b`
3. Set model in config: `"model": "ollama/llama3.1:70b"`

No API key needed — runs on your machine.

---

## 2. Channels (Pick Your Favorites)

### Telegram

1. Message [@BotFather](https://t.me/BotFather) on Telegram
2. Send `/newbot`, follow prompts
3. Copy the bot token
4. Add to config:
   ```json
   "channels": {
     "telegram": {
       "botToken": "123456:ABCdef...",
       "dmPolicy": "pairing"
     }
   }
   ```
5. Message your bot → receive a pairing code → `mycrowsoft pairing approve telegram <code>`

### Discord

1. Go to [discord.com/developers/applications](https://discord.com/developers/applications)
2. New Application → Bot → Reset Token → copy it
3. Enable: Message Content Intent, Server Members Intent
4. Generate invite URL: Bot scope + Send Messages + Read Message History
5. Add to config:
   ```json
   "channels": {
     "discord": {
       "token": "MTIz...",
       "dmPolicy": "pairing"
     }
   }
   ```

### Slack

1. Go to [api.slack.com/apps](https://api.slack.com/apps)
2. Create New App → From Scratch
3. OAuth & Permissions → Bot Token Scopes: `chat:write`, `im:read`, `im:write`, `im:history`
4. Socket Mode → Enable → generate App-Level Token with `connections:write`
5. Event Subscriptions → Enable → Subscribe to: `message.im`
6. Install to workspace, copy Bot Token and App Token
7. Add to config:
   ```json
   "channels": {
     "slack": {
       "botToken": "xoxb-...",
       "appToken": "xapp-..."
     }
   }
   ```

### WhatsApp

1. Ensure Node.js 18+ is installed
2. Install the bridge:
   ```bash
   cd ~/.mycrowsoft/wa-bridge && npm install
   ```
3. Add to config:
   ```json
   "channels": {
     "whatsapp": {
       "dmPolicy": "pairing"
     }
   }
   ```
4. Start the gateway → scan the QR code with your phone
5. Session persists in `~/.mycrowsoft/credentials/whatsapp/`

### Signal

1. Install signal-cli: [github.com/AsamK/signal-cli](https://github.com/AsamK/signal-cli)
2. Register your number: `signal-cli -u +1234567890 register`
3. Verify: `signal-cli -u +1234567890 verify <code>`
4. Add to config:
   ```json
   "channels": {
     "signal": {
       "phoneNumber": "+1234567890",
       "dmPolicy": "pairing"
     }
   }
   ```

### iMessage (macOS only)

1. Ensure Messages.app is signed in with your Apple ID
2. Grant Full Disk Access to Terminal (System Settings → Privacy)
3. Add to config:
   ```json
   "channels": {
     "imessage": {}
   }
   ```
4. No additional setup — reads from `~/Library/Messages/chat.db`

### Microsoft Teams

1. Go to [dev.teams.microsoft.com](https://dev.teams.microsoft.com)
2. Create a new Bot → note the App ID
3. In Azure Portal → Bot Channels Registration → Settings → get App Password
4. Add to config:
   ```json
   "channels": {
     "teams": {
       "appId": "xxxxxxxx-xxxx-...",
       "appPassword": "..."
     }
   }
   ```

### WebChat (Always Available)

Enabled by default. Open `http://127.0.0.1:18789/chat` in your browser.

---

## 3. Skills (Optional)

### Gmail Integration

1. Go to [console.cloud.google.com](https://console.cloud.google.com)
2. Enable the Gmail API
3. Create OAuth 2.0 credentials (Desktop app)
4. Download `credentials.json` → `~/.mycrowsoft/credentials/google_credentials.json`
5. On first use, you'll be prompted to authorize in your browser
6. For push notifications (proactive email alerts):
   - Create a Pub/Sub topic
   - Set webhook URL (requires Tailscale Funnel or public URL)

### Google Calendar

Same Google Cloud project as Gmail. Enable Calendar API.

### Browser Control

```bash
# Install Playwright browsers
dotnet tool run playwright install chromium
```

Or set a custom Chrome path:
```json
"browser": {
  "enabled": true,
  "chromePath": "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
}
```

---

## 4. Security

### DM Policies

| Policy | Behavior |
|--------|----------|
| `pairing` | Unknown senders get a 6-digit code. Approve with `mycrowsoft pairing approve <channel> <code>` |
| `open` | Anyone can message (use with caution) |
| `closed` | Only allowlisted senders |

**Recommended:** Use `pairing` for all channels.

### Sandbox Mode

For untrusted sessions (group chats, non-paired users):

```json
"sandbox": {
  "mode": "non-main",
  "memoryLimitMb": 512,
  "cpuLimit": 1.0,
  "allowNetwork": false
}
```

Requires Docker. Non-main sessions run in isolated containers.

---

## 5. Advanced

### Tailscale (Remote Access)

```json
"gateway": {
  "tailscale": {
    "mode": "serve"
  }
}
```

- `serve` — accessible from your tailnet only
- `funnel` — accessible from the public internet (for webhooks)

### Daemon Mode

```bash
mycrowsoft onboard --install-daemon
```

Creates a systemd (Linux) or launchd (macOS) service that auto-starts on boot.

### Workspace Skills

Drop `.cs` files in `~/.mycrowsoft/workspace/skills/` — they're compiled and loaded automatically:

```csharp
// ~/.mycrowsoft/workspace/skills/WeatherSkill.cs
using MyCrowSoft.Core.Skills;

public class WeatherSkill : CrowSkillBase
{
    public override string Name => "weather";
    public override string Description => "Get current weather for a location.";
    public override string Category => "utility";
    protected override string InputSchema => """{ "type": "object", "properties": { "city": { "type": "string" } }, "required": ["city"] }""";

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        return Ok($"Weather for {context.Input}: 72°F, sunny");
    }
}
```

### CrowHub (Community Skills)

```bash
mycrowsoft skills search "weather"
mycrowsoft skills install weather-api
mycrowsoft skills update --all
```

---

## Configuration Reference

Minimal `~/.mycrowsoft/mycrowsoft.json`:

```json
{
  "agent": {
    "model": "anthropic/claude-opus-4-5",
    "name": "Edgar",
    "maxTokens": 8192,
    "thinkingLevel": "off"
  },
  "gateway": {
    "port": 18789
  },
  "channels": {
    "telegram": {
      "botToken": "YOUR_TOKEN",
      "dmPolicy": "pairing"
    }
  }
}
```

Environment variables override config file values:
- `MYCROWSOFT_HOME` — home directory (default: `~/.mycrowsoft`)
- `ANTHROPIC_API_KEY` — Anthropic API key
- `OPENAI_API_KEY` — OpenAI API key

---

🐦‍⬛ Not affiliated with Microsoft. We just like crows and C#.
