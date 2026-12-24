# Bolt on your phone

Ask Bolt on your PC from your phone, from anywhere: type a request, get the answer, and tap **Yes** or **No** when something is risky. There is no
app to install: it is a web page you save to your phone's home screen.

*State on 24 December 2026: works from end to end on one PC with a pretend phone and with the page in a browser. Not yet tried on a real phone over the
internet, because the relay isn't online yet. It is off unless you switch it on.*

## How it fits together

```
phone page  ──►  relay (Cloudflare, free plan)  ◄──  Bolt on your PC
```

Both sides call out to the relay, so nothing on the internet can connect to your PC and your router needs no changes. The relay only passes messages
along. They are locked on the phone and opened on the PC, and the other way round.

## Setting it up

1. **Put the relay online (once).** Make a free account at [cloudflare.com](https://dash.cloudflare.com/sign-up), then open
   [this link](https://deploy.workers.cloudflare.com/?url=https://github.com/cbharshainfinity07/BoltAi/tree/main/phone) and follow it (it puts a copy of
   the `phone` folder in your GitHub account). At the end you get an address like `https://bolt-phone.yourname.workers.dev`. Or, with Node.js: `cd phone`, `npx wrangler login`, `npx wrangler deploy`.
2. In **Bolt Settings › Phone**, tick *Let my phone ask Bolt*, paste the address, click **Save**.
3. Click **Connect a phone** and scan the QR code. Choose a PIN on the phone. Done.

On an iPhone, open the address in Safari first, tap **Share › Add to Home Screen**, open Bolt from there and type the code: an iPhone keeps a saved
page's data apart from Safari's.

One relay is enough for you and your friends. Each PC has its own room there, and the free plan allows 100,000 requests a day.

## What protects it

| Danger | What stops it |
|---|---|
| Somebody reads along at the relay | Every message is encrypted (AES-256-GCM) with keys only the phone and the PC have |
| The relay swaps keys or plays old messages again | New keys for each connection from ECDH P-256 *and* the phone's own key; every message has to be exactly the next one |
| Guessing the pairing code | 12 characters (about 10¹⁸ codes), good for one phone and 5 minutes, slowed down by PBKDF2; five wrong tries cancel it |
| Somebody picks up your phone | A PIN, checked by the PC, after 5 minutes without use; five wrong ones in a row remove the phone |
| A lost phone | **Remove** in Settings: its key is gone from the PC at that moment |
| A removed phone pretends to be the PC | The relay asks the PC for a secret that phones never get |
| Something risky by accident | The same yes/no questions as by voice; no answer in a minute means no |

`tests/phone/phone_test.mjs` tries all of these except the lost phone's PIN pause.

Worth knowing: a phone with the right PIN counts as you, so it also works while the PC is locked. The relay can see *that* your phone and PC are talking,
when, and from which internet addresses, but not what they say. Your request then goes the same way as a spoken one: to the AI if it isn't a quick command.

## What it can't do yet

- Wake a sleeping PC. Bolt can keep the PC awake while it is plugged in (a switch in Settings).
- Voice from the phone, alerts from Bolt Watch, files and pictures of a window. Those come next.
- Cards such as notes or the clipboard open on the PC's screen; the phone only says so.
