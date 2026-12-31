// The short way to the PC while its screen is on the phone: WebRTC, as in video calls. Both tell each other through the relay, over the locked
// connection, where they are and which keys they'll use. Where the networks don't allow it, everything goes on through the relay.
const te = new TextEncoder();

/** signal(message) goes to the PC through the relay. data(bytes) comes the short way. change(open) says whether it's there. */
export function direct(signal, data, change) {
  let pc = null, ch = null, first = Promise.resolve(), relayed = 0, used = false;
  const open = () => ch?.readyState === "open";
  function stop() { const p = pc, was = open(); pc = ch = null; used = false; p?.close(); if (was) change(false); }
  return {
    get open() { return open(); },
    stop,
    async start() {
      stop();
      if (!globalThis.RTCPeerConnection) return;
      const me = pc = new RTCPeerConnection({ iceServers: [{ urls: "stun:stun.cloudflare.com:3478" }] }), c = ch = me.createDataChannel("screen");
      c.binaryType = "arraybuffer";
      c.onopen = () => { if (pc === me) change(true); };
      c.onclose = () => { if (pc === me) { pc = ch = null; used = false; me.close(); change(false); } };
      c.onmessage = (e) => { if (pc === me) data(new Uint8Array(e.data)); };
      me.onconnectionstatechange = () => { if (pc === me && me.connectionState === "failed") stop(); };
      let told; first = new Promise((r) => { told = r; });
      const early = [];
      me.onicecandidate = (e) => { if (e.candidate?.candidate) { const m = { t: "rtc", cand: e.candidate.candidate, mid: e.candidate.sdpMid }; if (told) early.push(m); else signal(m); } };
      try {
        await me.setLocalDescription();
        if (pc !== me) return;
        signal({ t: "rtc", offer: me.localDescription.sdp });
        told = null; early.forEach(signal);
      } catch { if (pc === me) stop(); }
    },
    /** From the PC, through the relay: its answer, then its addresses. */
    async heard(m) {
      const me = pc;
      if (!me) return;
      try { if (m.answer) await me.setRemoteDescription({ type: "answer", sdp: m.answer }); else if (m.cand) await me.addIceCandidate({ candidate: m.cand, sdpMid: m.mid }); } catch { /* that address is no use */ }
    },
    /** False: send it through the relay. What a finger does changes over only after a pause, or it could overtake what is still on the long way. */
    send(m) {
      if (!open()) { if (m.t === "hand") relayed = Date.now(); return false; }
      if (m.t === "hand" && !used && Date.now() - relayed < 500) { relayed = Date.now(); return false; }
      if (m.t === "hand") used = true;
      ch.send(te.encode(JSON.stringify(m)));
      return true;
    },
  };
}
