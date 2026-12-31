"""The relay on this PC, for tests without a Cloudflare account: the same rules as phone/worker.js, and it serves the phone page.

    python tests/phone/local_relay.py [port] [folder]        needs aiohttp; listens on 127.0.0.1 only

A folder's .wav files are at /test/wav/<name>, to play into the page's microphone code in a browser.
"""
import hashlib, re, secrets, sys, time
from pathlib import Path

from aiohttp import WSMsgType, web

PAGE = Path(__file__).resolve().parents[2] / "phone" / "page"
rooms: dict[str, dict] = {}
seen: list[str] = []            # everything that passed through, so a test can check that nothing is readable


def is_on(s):
    return s is not None and not s.closed        # not "if s": an aiohttp response without extras counts as empty, so as False


async def ws(request):
    room, side = request.query.get("room", ""), request.query.get("side")
    if not re.fullmatch("[0-9a-f]{32}", room) or side not in ("pc", "phone"):
        return web.Response(status=400)
    if side == "pc" and hashlib.sha256(request.headers.get("X-Bolt-Room", "").encode()).hexdigest()[:32] != room:
        return web.Response(status=403)
    s = web.WebSocketResponse(max_msg_size=262144 if side == "pc" else 32768)
    await s.prepare(request)
    r = rooms.setdefault(room, {"pc": None, "phones": {}})
    cid = secrets.token_hex(6)
    if side == "pc":
        if is_on(r["pc"]):
            await r["pc"].close(code=4001)
        r["pc"] = s
        for p in list(r["phones"].values()):
            await p.send_str("pc:on")
    else:
        if len(r["phones"]) >= 5:
            await s.close(code=4029)
            return s
        r["phones"][cid] = s
        await s.send_str("pc:on" if is_on(r["pc"]) else "pc:off")
    since, n = time.monotonic(), 0
    async for m in s:
        if m.type != WSMsgType.TEXT:
            break
        if m.data == "ping":
            await s.send_str("pong")
            continue
        seen.append(m.data)
        if side == "pc":
            to = r["phones"].get(m.data[:12])
            if to is not None and m.data[12:13] == "|":
                await (to.close(code=4003) if len(m.data) == 13 else to.send_str(m.data[13:]))
            continue
        if time.monotonic() - since > 10:
            since, n = time.monotonic(), 0
        n += 1
        if n > 900:
            await s.close(code=4008)
            break
        if is_on(r["pc"]):
            await r["pc"].send_str(f"{cid}|{m.data}")
    if side == "phone":
        r["phones"].pop(cid, None)
        if is_on(r["pc"]):
            await r["pc"].send_str(f"{cid}|")
    elif r["pc"] is s:
        r["pc"] = None
        for p in list(r["phones"].values()):
            await p.send_str("pc:off")
    return s


async def page(request):
    f = PAGE / (request.match_info["name"] or "index.html")
    if not f.is_file() or f.parent != PAGE:
        return web.Response(status=404)
    head = {"Cache-Control": "no-store"}
    for line in (PAGE / "_headers").read_text().splitlines()[1:]:
        k, v = line.strip().split(": ", 1)
        head[k] = v
    return web.FileResponse(f, headers=head)


async def passed(request):
    return web.json_response(seen)


async def wav(request):
    f = Path(sys.argv[2]) / request.match_info["name"] if len(sys.argv) > 2 else None
    return web.FileResponse(f) if f and f.suffix == ".wav" and f.parent == Path(sys.argv[2]) and f.is_file() else web.Response(status=404)


app = web.Application()
app.add_routes([web.get("/ws", ws), web.get("/test/seen", passed), web.get("/test/wav/{name}", wav), web.get("/{name:.*}", page)])
if __name__ == "__main__":
    web.run_app(app, host="127.0.0.1", port=int(sys.argv[1]) if len(sys.argv) > 1 else 8790)
