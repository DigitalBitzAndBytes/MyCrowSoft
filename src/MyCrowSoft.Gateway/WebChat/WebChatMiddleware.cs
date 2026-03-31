namespace MyCrowSoft.Gateway.WebChat;

/// <summary>
/// WebChat UI middleware — maps to OpenClaw's built-in WebChat frontend.
/// Serves a self-contained HTML/JS/CSS chat interface directly from the Gateway.
/// Connects to the Gateway WebSocket for real-time messaging.
/// 
/// Mounted at: http://127.0.0.1:18789/chat
/// </summary>
public static class WebChatMiddleware
{
    /// <summary>Map the WebChat UI endpoints to the app.</summary>
    public static WebApplication MapWebChat(this WebApplication app)
    {
        app.MapGet("/chat", () => Results.Content(ChatHtml, "text/html"));
        app.MapGet("/chat/app.js", () => Results.Content(ChatJs, "application/javascript"));
        app.MapGet("/chat/style.css", () => Results.Content(ChatCss, "text/css"));
        return app;
    }

    private const string ChatHtml = """
    <!DOCTYPE html>
    <html lang="en">
    <head>
        <meta charset="UTF-8">
        <meta name="viewport" content="width=device-width, initial-scale=1.0">
        <title>🐦‍⬛ MyCrowSoft Chat</title>
        <link rel="stylesheet" href="/chat/style.css">
    </head>
    <body>
        <div id="app">
            <header>
                <h1>🐦‍⬛ MyCrowSoft</h1>
                <div id="status">Connecting...</div>
            </header>
            <div id="messages"></div>
            <div id="input-area">
                <textarea id="input" placeholder="Message your crow..." rows="1"></textarea>
                <button id="send" title="Send">→</button>
            </div>
        </div>
        <script src="/chat/app.js"></script>
    </body>
    </html>
    """;

    private const string ChatJs = """
    (function() {
        const messagesEl = document.getElementById('messages');
        const inputEl = document.getElementById('input');
        const sendBtn = document.getElementById('send');
        const statusEl = document.getElementById('status');
        
        let ws = null;
        let reconnectTimer = null;
        
        function connect() {
            const protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
            ws = new WebSocket(`${protocol}//${location.host}/ws`);
            
            ws.onopen = () => {
                statusEl.textContent = 'Connected';
                statusEl.className = 'connected';
                if (reconnectTimer) clearTimeout(reconnectTimer);
            };
            
            ws.onmessage = (event) => {
                try {
                    const msg = JSON.parse(event.data);
                    handleMessage(msg);
                } catch (e) {
                    console.error('Failed to parse message:', e);
                }
            };
            
            ws.onclose = () => {
                statusEl.textContent = 'Disconnected — reconnecting...';
                statusEl.className = 'disconnected';
                reconnectTimer = setTimeout(connect, 3000);
            };
            
            ws.onerror = () => {
                statusEl.textContent = 'Connection error';
                statusEl.className = 'error';
            };
        }
        
        function handleMessage(msg) {
            switch (msg.type) {
                case 'message':
                    appendMessage(msg.sender || 'Crow', msg.content, msg.sender === 'user' ? 'user' : 'assistant');
                    break;
                case 'typing.start':
                    showTyping();
                    break;
                case 'typing.stop':
                    hideTyping();
                    break;
                case 'stream.delta':
                    appendStreamDelta(msg.content);
                    break;
                case 'stream.end':
                    finalizeStream();
                    break;
                case 'canvas.update':
                    showCanvasArtifact(msg.artifact);
                    break;
            }
        }
        
        function appendMessage(sender, content, role) {
            const el = document.createElement('div');
            el.className = `message ${role}`;
            el.innerHTML = `
                <div class="sender">${escapeHtml(sender)}</div>
                <div class="content">${renderContent(content)}</div>
                <div class="time">${new Date().toLocaleTimeString()}</div>
            `;
            messagesEl.appendChild(el);
            messagesEl.scrollTop = messagesEl.scrollHeight;
        }
        
        let streamEl = null;
        function appendStreamDelta(content) {
            if (!streamEl) {
                streamEl = document.createElement('div');
                streamEl.className = 'message assistant streaming';
                streamEl.innerHTML = `
                    <div class="sender">Crow</div>
                    <div class="content"></div>
                `;
                messagesEl.appendChild(streamEl);
            }
            streamEl.querySelector('.content').innerHTML += escapeHtml(content);
            messagesEl.scrollTop = messagesEl.scrollHeight;
        }
        
        function finalizeStream() {
            if (streamEl) {
                streamEl.classList.remove('streaming');
                const time = document.createElement('div');
                time.className = 'time';
                time.textContent = new Date().toLocaleTimeString();
                streamEl.appendChild(time);
                streamEl = null;
            }
        }
        
        function showTyping() {
            let el = document.getElementById('typing');
            if (!el) {
                el = document.createElement('div');
                el.id = 'typing';
                el.className = 'typing';
                el.innerHTML = '<span></span><span></span><span></span>';
                messagesEl.appendChild(el);
            }
            messagesEl.scrollTop = messagesEl.scrollHeight;
        }
        
        function hideTyping() {
            const el = document.getElementById('typing');
            if (el) el.remove();
        }
        
        function showCanvasArtifact(artifact) {
            const el = document.createElement('div');
            el.className = 'message assistant canvas-artifact';
            el.innerHTML = `
                <div class="artifact-header">📄 ${escapeHtml(artifact.title)}</div>
                <pre><code>${escapeHtml(artifact.content)}</code></pre>
            `;
            messagesEl.appendChild(el);
            messagesEl.scrollTop = messagesEl.scrollHeight;
        }
        
        function send() {
            const text = inputEl.value.trim();
            if (!text || !ws || ws.readyState !== WebSocket.OPEN) return;
            
            ws.send(JSON.stringify({
                type: 'message',
                content: text,
                channel: 'webchat',
            }));
            
            appendMessage('You', text, 'user');
            inputEl.value = '';
            inputEl.style.height = 'auto';
        }
        
        function renderContent(text) {
            // Basic markdown rendering
            return escapeHtml(text)
                .replace(/\*\*(.*?)\*\*/g, '<strong>$1</strong>')
                .replace(/\*(.*?)\*/g, '<em>$1</em>')
                .replace(/`([^`]+)`/g, '<code>$1</code>')
                .replace(/\n/g, '<br>');
        }
        
        function escapeHtml(str) {
            const div = document.createElement('div');
            div.textContent = str;
            return div.innerHTML;
        }
        
        // Auto-resize textarea
        inputEl.addEventListener('input', () => {
            inputEl.style.height = 'auto';
            inputEl.style.height = Math.min(inputEl.scrollHeight, 150) + 'px';
        });
        
        // Send on Enter (Shift+Enter for newline)
        inputEl.addEventListener('keydown', (e) => {
            if (e.key === 'Enter' && !e.shiftKey) {
                e.preventDefault();
                send();
            }
        });
        
        sendBtn.addEventListener('click', send);
        connect();
    })();
    """;

    private const string ChatCss = """
    * { margin: 0; padding: 0; box-sizing: border-box; }
    
    body {
        font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif;
        background: #0d0d1a;
        color: #e0e0e0;
        height: 100vh;
        display: flex;
        justify-content: center;
    }
    
    #app {
        width: 100%;
        max-width: 800px;
        display: flex;
        flex-direction: column;
        height: 100vh;
    }
    
    header {
        display: flex;
        align-items: center;
        justify-content: space-between;
        padding: 16px 20px;
        background: #13132a;
        border-bottom: 1px solid #2a2a4a;
    }
    
    header h1 {
        font-size: 18px;
        font-weight: 600;
        color: #9b7aff;
    }
    
    #status {
        font-size: 12px;
        padding: 4px 10px;
        border-radius: 12px;
        background: #2a2a4a;
    }
    
    #status.connected { color: #4ade80; }
    #status.disconnected { color: #f59e0b; }
    #status.error { color: #ef4444; }
    
    #messages {
        flex: 1;
        overflow-y: auto;
        padding: 20px;
        display: flex;
        flex-direction: column;
        gap: 12px;
    }
    
    .message {
        max-width: 85%;
        padding: 12px 16px;
        border-radius: 16px;
        line-height: 1.5;
    }
    
    .message.user {
        align-self: flex-end;
        background: #4a3a8a;
        border-bottom-right-radius: 4px;
    }
    
    .message.assistant {
        align-self: flex-start;
        background: #1e1e3a;
        border: 1px solid #2a2a4a;
        border-bottom-left-radius: 4px;
    }
    
    .message .sender {
        font-size: 11px;
        font-weight: 600;
        color: #9b7aff;
        margin-bottom: 4px;
    }
    
    .message.user .sender { color: #c4b5fd; }
    
    .message .content { font-size: 14px; }
    .message .content code {
        background: #0d0d1a;
        padding: 2px 6px;
        border-radius: 4px;
        font-size: 13px;
    }
    
    .message .time {
        font-size: 10px;
        color: #666;
        margin-top: 6px;
        text-align: right;
    }
    
    .message.streaming .content::after {
        content: '▊';
        animation: blink 0.7s infinite;
    }
    
    .typing {
        display: flex;
        gap: 4px;
        padding: 12px 20px;
    }
    
    .typing span {
        width: 8px;
        height: 8px;
        background: #9b7aff;
        border-radius: 50%;
        animation: bounce 1.4s infinite;
    }
    
    .typing span:nth-child(2) { animation-delay: 0.2s; }
    .typing span:nth-child(3) { animation-delay: 0.4s; }
    
    .canvas-artifact {
        border: 1px solid #9b7aff33;
    }
    
    .artifact-header {
        font-weight: 600;
        color: #9b7aff;
        margin-bottom: 8px;
        font-size: 13px;
    }
    
    .canvas-artifact pre {
        background: #0d0d1a;
        padding: 12px;
        border-radius: 8px;
        overflow-x: auto;
        font-size: 12px;
    }
    
    #input-area {
        display: flex;
        gap: 8px;
        padding: 16px 20px;
        background: #13132a;
        border-top: 1px solid #2a2a4a;
    }
    
    #input {
        flex: 1;
        background: #1e1e3a;
        border: 1px solid #2a2a4a;
        border-radius: 12px;
        padding: 10px 16px;
        color: #e0e0e0;
        font-size: 14px;
        font-family: inherit;
        resize: none;
        outline: none;
        transition: border-color 0.2s;
    }
    
    #input:focus { border-color: #9b7aff; }
    
    #send {
        background: #9b7aff;
        color: white;
        border: none;
        border-radius: 12px;
        width: 44px;
        height: 44px;
        font-size: 20px;
        cursor: pointer;
        transition: background 0.2s;
    }
    
    #send:hover { background: #7c5aff; }
    
    @keyframes blink { 50% { opacity: 0; } }
    @keyframes bounce {
        0%, 80%, 100% { transform: scale(0); }
        40% { transform: scale(1); }
    }
    
    @media (max-width: 600px) {
        .message { max-width: 92%; }
        header h1 { font-size: 16px; }
    }
    """;
}
