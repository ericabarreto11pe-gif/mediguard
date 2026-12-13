/*
 * Transport abstraction. The dashboard talks to exactly one of:
 *   - SimTransport: in-browser QNX + Unity simulation (default, no backend);
 *   - WebSocketTransport: the Node.js bridge (ws://host:8787), which relays to QNX over TCP.
 * Both expose the same API, so switching is one click in the header.
 */
import { SimWorld } from '../sim/simWorld.js';
import { isValidMessage, PROTOCOL_VERSION } from '../protocol/protocol.js';

export class SimTransport {
  constructor() { this.kind = 'sim'; this.world = null; }
  connect(onMessage, onStatus) {
    this.world = new SimWorld((m) => isValidMessage(m) && onMessage(m));
    this.world.start();
    this.world.fromUi({ v: PROTOCOL_VERSION, type: 'hello', src: 'ui', id: 0, client: 'command-center', t_ms: Date.now() });
    onStatus({ connected: true, label: 'Simulation (in-browser QNX + Unity)' });
  }
  send(m) { this.world?.fromUi(m); }
  close() { this.world?.stop(); this.world = null; }
}

export class WebSocketTransport {
  constructor(url) { this.kind = 'ws'; this.url = url; this.ws = null; this.closed = false; this.hb = null; }
  connect(onMessage, onStatus) {
    const open = () => {
      if (this.closed) return;
      onStatus({ connected: false, label: `Connecting to ${this.url}...` });
      const ws = new WebSocket(this.url);
      this.ws = ws;
      ws.onopen = () => {
        onStatus({ connected: true, label: `Bridge ${this.url}` });
        ws.send(JSON.stringify({ v: PROTOCOL_VERSION, type: 'hello', src: 'ui', id: 0, client: 'command-center', t_ms: Date.now() }));
        this.hb = setInterval(() => ws.readyState === 1 && ws.send(JSON.stringify({ v: PROTOCOL_VERSION, type: 'heartbeat', src: 'ui', t_ms: Date.now() })), 1000);
      };
      ws.onmessage = (ev) => {
        try { const m = JSON.parse(ev.data); if (isValidMessage(m)) onMessage(m); } catch { /* ignore malformed frame */ }
      };
      ws.onclose = () => {
        clearInterval(this.hb);
        onStatus({ connected: false, label: `Bridge unreachable (${this.url}) - retrying` });
        if (!this.closed) setTimeout(open, 1500);
      };
      ws.onerror = () => ws.close();
    };
    open();
  }
  send(m) { if (this.ws?.readyState === 1) this.ws.send(JSON.stringify(m)); }
  close() { this.closed = true; clearInterval(this.hb); this.ws?.close(); }
}
