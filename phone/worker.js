// Bolt's relay (a Cloudflare Worker, free plan). It passes messages between a phone and a PC that are in the same "room".
// It can't read them: they are encrypted on the phone and on the PC (phone/page/link.js, src/Bolt.Shell/Remote). It keeps nothing.
import { DurableObject } from "cloudflare:workers";

const ROOM = /^[0-9a-f]{32}$/, MAX_PHONES = 5, MAX_CHARS = 32768, MAX_FROM_PC = 262144, MAX_IN_10S = 900;      // from the PC also pictures of its screen; a finger on the touchpad sends 30 a second

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (url.pathname !== "/ws") return env.ASSETS.fetch(request);
    const room = url.searchParams.get("room") ?? "", side = url.searchParams.get("side");
    if (request.headers.get("Upgrade")?.toLowerCase() !== "websocket") return new Response("WebSocket only", { status: 426 });
    if (!ROOM.test(room) || (side !== "pc" && side !== "phone")) return new Response("Bad request", { status: 400 });
    if (side === "pc" && await nameOf(request.headers.get("X-Bolt-Room") ?? "") !== room) return new Response("Not your room", { status: 403 });
    const origin = request.headers.get("Origin");                  // a browser always says which page asks; only our own page may
    if (origin && new URL(origin).host !== url.host) return new Response("Not allowed", { status: 403 });
    return env.ROOMS.get(env.ROOMS.idFromName(room)).fetch(request);
  },
};

/** A room's name is the hash of a secret that only its PC has, so a phone can't pretend to be the PC. */
async function nameOf(secret) {
  const h = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(secret));
  return [...new Uint8Array(h).slice(0, 16)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

const open = (w) => w.readyState === 1;                            // WebSocket.OPEN

export class Room extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env);
    ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair("ping", "pong"));      // answered without waking (or billing) the room
  }

  async fetch(request) {
    const side = new URL(request.url).searchParams.get("side");
    const [client, server] = Object.values(new WebSocketPair());
    if (side === "pc") {
      for (const w of this.ctx.getWebSockets("pc")) w.close(4001, "another PC took over");
      this.ctx.acceptWebSocket(server, ["pc"]);
      server.serializeAttachment({ side });
      for (const w of this.ctx.getWebSockets("phone")) if (open(w)) w.send("pc:on");     // its old keys are gone: greet again
    } else {
      if (this.ctx.getWebSockets("phone").filter(open).length >= MAX_PHONES) return new Response("Full", { status: 429 });
      const cid = [...crypto.getRandomValues(new Uint8Array(6))].map((b) => b.toString(16).padStart(2, "0")).join("");
      this.ctx.acceptWebSocket(server, ["phone", cid]);
      server.serializeAttachment({ side, cid, since: Date.now(), n: 0 });
      server.send(this.pc() ? "pc:on" : "pc:off");
    }
    return new Response(null, { status: 101, webSocket: client });
  }

  pc() { return this.ctx.getWebSockets("pc").find(open); }

  webSocketMessage(ws, message) {
    const a = ws.deserializeAttachment();
    if (typeof message !== "string" || message.length > (a.side === "pc" ? MAX_FROM_PC : MAX_CHARS)) return ws.close(1009, "too big");
    if (a.side === "pc") {                                         // "<phone>|<message>"
      const [to] = this.ctx.getWebSockets(message.slice(0, 12));
      if (message[12] !== "|" || !to || !open(to)) return;
      if (message.length === 13) to.close(4003, "closed by the PC");
      else to.send(message.slice(13));
      return;
    }
    if (Date.now() - a.since > 10000) { a.since = Date.now(); a.n = 0; }
    a.n++;
    ws.serializeAttachment(a);
    if (a.n > MAX_IN_10S) return ws.close(4008, "too fast");
    this.pc()?.send(`${a.cid}|${message}`);
  }

  webSocketClose(ws) {
    const a = ws.deserializeAttachment();
    if (a.side === "phone") this.pc()?.send(`${a.cid}|`);          // an empty message: this phone is gone
    else if (!this.ctx.getWebSockets("pc").some((w) => w !== ws && open(w)))
      for (const w of this.ctx.getWebSockets("phone")) if (open(w)) w.send("pc:off");
  }

  webSocketError(ws) { this.webSocketClose(ws); }
}
