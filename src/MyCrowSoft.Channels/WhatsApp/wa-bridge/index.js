/**
 * MyCrowSoft WhatsApp Bridge
 * 
 * A lightweight Node.js sidecar that connects to WhatsApp Web via Baileys
 * and communicates with the MyCrowSoft Gateway over stdin/stdout JSON lines.
 * 
 * Protocol:
 *   stdout → MyCrowSoft: { type: "qr"|"connected"|"message"|"disconnected", ... }
 *   stdin  ← MyCrowSoft: { type: "send", chat: "...", text: "..." }
 * 
 * Usage:
 *   cd wa-bridge && npm install
 *   node index.js
 * 
 * Environment:
 *   WA_AUTH_DIR - Directory to store WhatsApp session credentials
 *                 Default: ~/.mycrowsoft/credentials/whatsapp
 */

import makeWASocket, {
  useMultiFileAuthState,
  DisconnectReason,
  fetchLatestBaileysVersion,
  makeCacheableSignalKeyStore,
} from '@whiskeysockets/baileys';
import pino from 'pino';
import qrcode from 'qrcode-terminal';
import { createInterface } from 'readline';
import { join } from 'path';
import { homedir } from 'os';
import { mkdirSync } from 'fs';

// ── Config ────────────────────────────────────────────────────────────

const AUTH_DIR = process.env.WA_AUTH_DIR
  || join(homedir(), '.mycrowsoft', 'credentials', 'whatsapp');

const logger = pino({ level: 'silent' }); // Suppress Baileys noise

// Ensure auth dir exists
mkdirSync(AUTH_DIR, { recursive: true });

// ── Helpers ───────────────────────────────────────────────────────────

/** Send a JSON message to MyCrowSoft via stdout */
function emit(obj) {
  process.stdout.write(JSON.stringify(obj) + '\n');
}

/** Read JSON commands from MyCrowSoft via stdin */
function setupStdinReader(sock) {
  const rl = createInterface({ input: process.stdin });

  rl.on('line', async (line) => {
    try {
      const cmd = JSON.parse(line);

      if (cmd.type === 'send' && cmd.chat && cmd.text) {
        // Ensure JID format
        const jid = cmd.chat.includes('@') ? cmd.chat : `${cmd.chat}@s.whatsapp.net`;

        await sock.sendMessage(jid, { text: cmd.text });
      }
      else if (cmd.type === 'send' && cmd.chat && cmd.image) {
        const jid = cmd.chat.includes('@') ? cmd.chat : `${cmd.chat}@s.whatsapp.net`;
        await sock.sendMessage(jid, {
          image: { url: cmd.image },
          caption: cmd.caption || '',
        });
      }
      else if (cmd.type === 'send' && cmd.chat && cmd.document) {
        const jid = cmd.chat.includes('@') ? cmd.chat : `${cmd.chat}@s.whatsapp.net`;
        await sock.sendMessage(jid, {
          document: { url: cmd.document },
          mimetype: cmd.mimetype || 'application/octet-stream',
          fileName: cmd.fileName || 'file',
        });
      }
      else if (cmd.type === 'status') {
        emit({ type: 'status', connected: !!sock.user });
      }
      else if (cmd.type === 'logout') {
        await sock.logout();
        emit({ type: 'disconnected', reason: 'logout' });
        process.exit(0);
      }
    } catch (err) {
      emit({ type: 'error', message: err.message });
    }
  });

  rl.on('close', () => {
    process.exit(0);
  });
}

// ── Main ──────────────────────────────────────────────────────────────

async function startBridge() {
  const { state, saveCreds } = await useMultiFileAuthState(AUTH_DIR);
  const { version } = await fetchLatestBaileysVersion();

  const sock = makeWASocket({
    version,
    auth: {
      creds: state.creds,
      keys: makeCacheableSignalKeyStore(state.keys, logger),
    },
    logger,
    printQRInTerminal: false, // We handle QR ourselves
    browser: ['MyCrowSoft', 'Chrome', '120.0.0'],
    generateHighQualityLinkPreview: false,
    syncFullHistory: false,
  });

  // ── Connection events ─────────────────────────────────────────────

  sock.ev.on('connection.update', (update) => {
    const { connection, lastDisconnect, qr } = update;

    if (qr) {
      // Show QR in terminal (for direct use) and emit to MyCrowSoft
      qrcode.generate(qr, { small: true });
      emit({ type: 'qr', qr });
    }

    if (connection === 'open') {
      const name = sock.user?.name || sock.user?.id || 'Unknown';
      emit({ type: 'connected', name, id: sock.user?.id });
    }

    if (connection === 'close') {
      const statusCode = lastDisconnect?.error?.output?.statusCode;
      const shouldReconnect = statusCode !== DisconnectReason.loggedOut;

      emit({
        type: 'disconnected',
        reason: statusCode === DisconnectReason.loggedOut ? 'logged_out' : 'connection_lost',
        statusCode,
      });

      if (shouldReconnect) {
        // Reconnect after a delay
        setTimeout(() => startBridge(), 3000);
      } else {
        process.exit(0);
      }
    }
  });

  // ── Save credentials on update ────────────────────────────────────

  sock.ev.on('creds.update', saveCreds);

  // ── Incoming messages ─────────────────────────────────────────────

  sock.ev.on('messages.upsert', ({ messages, type }) => {
    if (type !== 'notify') return;

    for (const msg of messages) {
      // Skip our own messages
      if (msg.key.fromMe) continue;

      // Skip status broadcasts
      if (msg.key.remoteJid === 'status@broadcast') continue;

      // Extract text content
      const text = msg.message?.conversation
        || msg.message?.extendedTextMessage?.text
        || msg.message?.imageMessage?.caption
        || msg.message?.videoMessage?.caption
        || '';

      if (!text && !msg.message?.imageMessage && !msg.message?.documentMessage) {
        continue; // Skip non-text messages we can't handle
      }

      const isGroup = msg.key.remoteJid?.endsWith('@g.us') || false;
      const sender = isGroup
        ? msg.key.participant || msg.key.remoteJid
        : msg.key.remoteJid;

      emit({
        type: 'message',
        id: msg.key.id,
        chat: msg.key.remoteJid,
        sender: sender?.replace('@s.whatsapp.net', '').replace('@g.us', ''),
        senderName: msg.pushName || undefined,
        text,
        isGroup,
        timestamp: msg.messageTimestamp
          ? new Date(Number(msg.messageTimestamp) * 1000).toISOString()
          : new Date().toISOString(),
        // Media info (if present)
        hasImage: !!msg.message?.imageMessage,
        hasDocument: !!msg.message?.documentMessage,
        hasAudio: !!msg.message?.audioMessage,
        hasVideo: !!msg.message?.videoMessage,
      });
    }
  });

  // ── Group events ──────────────────────────────────────────────────

  sock.ev.on('groups.update', (updates) => {
    for (const update of updates) {
      emit({
        type: 'group.update',
        id: update.id,
        subject: update.subject,
      });
    }
  });

  // ── Start reading commands from MyCrowSoft ────────────────────────

  setupStdinReader(sock);
}

// ── Entry point ─────────────────────────────────────────────────────

emit({ type: 'starting', authDir: AUTH_DIR });
startBridge().catch((err) => {
  emit({ type: 'error', message: err.message, fatal: true });
  process.exit(1);
});
