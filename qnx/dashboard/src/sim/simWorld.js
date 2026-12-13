/*
 * In-browser simulation of the whole chain, used until the Node.js bridge,
 * QNX and Unity are connected:
 *
 *   React  <-JSON->  [bridge]  <-JSON->  QnxControllerSim  <-link->  UnityRobotSim
 *
 * Every message is serialised with JSON.stringify / JSON.parse so the UI only
 * ever sees protocol messages, exactly as it will over a real WebSocket.
 * The QNX <-> Unity link supports the network faults of the Fault Injection
 * Lab (COMM_LOSS drops every message, NETWORK_DELAY adds latency).
 */
import { QnxControllerSim } from './qnxSim.js';
import { UnityRobotSim } from './unitySim.js';

const TICK_MS = 50; // 20 Hz, like the QNX controller loop rate class

export class SimWorld {
  constructor(onUiMessage) {
    this.onUiMessage = onUiMessage;
    this.linkFaults = { commLoss: false, delayMs: 0 };
    this.queue = []; // {at, to: 'qnx'|'unity', data}
    this.t0 = performance.now();
    this.qnx = new QnxControllerSim(
      (m) => this.onUiMessage(JSON.parse(JSON.stringify(m))),
      (m) => this.link('unity', m),
      this.linkFaults,
    );
    this.unity = new UnityRobotSim((m) => this.link('qnx', m));
    this.timer = null;
  }

  now() { return Math.round(performance.now() - this.t0); }

  link(to, m) {
    if (this.linkFaults.commLoss) return; // dropped on the wire
    // QNX -> Unity commands are small; the delay fault applies to both directions.
    this.queue.push({ at: this.now() + this.linkFaults.delayMs, to, data: JSON.stringify(m) });
  }

  deliver(now) {
    const due = this.queue.filter((q) => q.at <= now);
    this.queue = this.queue.filter((q) => q.at > now);
    for (const q of due) {
      const m = JSON.parse(q.data);
      if (q.to === 'qnx') this.qnx.handleUnity(m, now);
      else this.unity.receive(m, now);
    }
  }

  start() {
    this.unity.send({ v: 1, type: 'hello', src: 'unity', client: 'unity-sim', version: 1, t_ms: 0 });
    let last = this.now();
    this.timer = setInterval(() => {
      const now = this.now();
      const dt = Math.min(0.2, (now - last) / 1000);
      last = now;
      this.deliver(now);
      this.unity.tick(dt, now);
      this.deliver(now);
      this.qnx.tick(now);
    }, TICK_MS);
  }

  stop() { clearInterval(this.timer); }

  /** UI -> bridge -> QNX */
  fromUi(m) {
    const copy = JSON.parse(JSON.stringify(m));
    this.qnx._now = this.now();
    this.qnx.handleUi(copy);
  }
}
