# Bolt on your phone

Ask Bolt on your PC from your phone, from anywhere: talk or type, get the answer in words and in Bolt's voice, and say or tap **Yes** or **No** when
something is risky. There is no app to install: it is a web page you save to your phone's home screen.

*State on 31 December 2026: works from end to end on one PC with a pretend phone and with the page in a browser (computer voices instead of a real
microphone). Tried on a real Android phone over the internet, and for the first time on an iPhone (connecting and the live screen, on the same Wi-Fi). It is off unless you switch it on.*

## How it fits together

```
phone page  ──►  relay (Cloudflare, free plan)  ◄──  Bolt on your PC
```

Both sides call out to the relay, so nothing on the internet can connect to your PC and your router needs no changes. The relay only passes messages
along. They are locked on the phone and opened on the PC, and the other way round.

## Setting it up

1. In **Bolt Settings › Phone**, tick *Let my phone ask Bolt*.
2. Click **Connect a phone** and scan the QR code. Choose a PIN on the phone. Done.

This uses Bolt's own relay, `go.mybolt.workers.dev`. It's one small free one for everybody, so it may be full some day; then the phone can't reach the PC
until the next day. It can't read anything, but it does see that a phone and a PC talk, when, how much, and their internet addresses.

**Your own relay instead (optional).** Make a free account at [cloudflare.com](https://dash.cloudflare.com/sign-up), then open
[this link](https://deploy.workers.cloudflare.com/?url=https://github.com/cbharshainfinity07/BoltAi/tree/main/phone) and follow it (it puts a copy of
the `phone` folder in your GitHub account). At the end you get an address like `https://bolt-phone.yourname.workers.dev`. Or, with Node.js: `cd phone`,
`npx wrangler login`, `npx wrangler deploy`. Put the address into **Own relay** in Bolt's settings, click **Save**, and connect your phone again.

On an iPhone, open the address in Safari first, tap **Share › Add to Home Screen**, open Bolt from there and type the code: an iPhone keeps a saved
page's data apart from Safari's.

## The home screen

Bolt's ball in the middle: tap it and say what you want, tap it again when you're done. It moves with your voice. The light around the screen shows how full
the PC's battery is, and runs round while Bolt listens; both have the colours of Bolt's ring on the PC. Below are **Type to Bolt**, **Lock PC**, **Mute**, pause,
the next song and the volume. Those buttons work at once, without the AI. The page asks the PC for its battery, volume and music every six seconds, only while
it's on the screen. The buttons need a Bolt newer than 0.2.3; with an older one, only the ball and **Type to Bolt** work.

The glass bends what is behind it in Chrome on Android. Other browsers, and phones that are too slow for it, show frosted glass.

## Seeing and controlling the PC

Switch it on first in **Bolt Settings › Phone** (*Let my phone see this PC's screen and use its mouse and keyboard*); it's off until you do. Then tap **Control my
PC** on the phone and type your PIN. The PC checks it, every time.

The PC's screen is on top, in its own colours. Below it: a touchpad (tap to click, hold and move to drag, two fingers to scroll), a wheel, and buttons for click,
right click, Bolt, the keyboard and zoom. Turn the phone sideways for a bigger picture and drag straight on it. While it runs, there is a red dot in
Bolt's notch (at the left edge of the screen when the notch has made room for a window); click it to see which phone it is, and for **Stop**. It also ends with **End**, when you leave the page, when the line breaks, and after five minutes without a touch.

While you control the PC, the phone and the PC look for a **direct way** to each other (WebRTC, as in video calls), so a click doesn't have to travel to the relay
and back. The page then says *Live, direct*. They tell each other where they are over the locked connection, after the PIN, so nobody else can join. To learn
their own addresses they ask Cloudflare's public STUN server, which sees those addresses and nothing else. Some mobile networks don't allow a direct way; then everything goes on through the relay.

**The PC's own screen can be off meanwhile** (new, not in a release yet): the screen button at the top turns it black for whoever is near the PC, and turns its sound off; the
phone still sees and controls everything. It stays black when you end the control or the line breaks, and you can come back with your PIN. A key or a click on the PC
itself reaches nothing: Windows locks. Then the phone can't see it any more until you sign in there. Windows shows the Start menu, Alt+Tab and
notifications above everything, so Bolt keeps those from opening or blackens them; one may flash for a moment (0.14 seconds at most in our tests). Good to know: the PC still runs (lights, fan); it only helps if your
Windows account has a password; while it's black, "Hey Bolt" does no more than on a locked PC; if Bolt itself crashed, the screen would be visible again. It needs Windows 10 2004 or newer.

Only what changed on the screen is sent, as pictures, locked like everything else. A still screen costs almost no data; a video costs a lot and won't be smooth.
Only the main screen is shown. A locked PC, and Windows' question for an administrator, can't be seen or used from the phone: Windows doesn't allow it.

## Talking

Tap the microphone and say what you want, without "Hey Bolt". Bolt notices by itself when you have finished (or tap ✓), writes it down **on your PC**,
and answers on the screen and out loud. When it asks something ("Delete taxes.txt?", "When should I remind you?"), the phone listens again by itself.
Tap the microphone while Bolt talks to interrupt it. Your voice goes to your own PC and nowhere else, locked like everything else; the relay can't hear
it. What you type is answered silently. The microphone is on only while the bar with the moving bars is showing.

A minute of talking is about 0.9 MB of data, a minute of Bolt's voice about 1.8 MB.

## Good to know

Each PC has its own room at the relay, so many people can share one. Cloudflare's free plan allows 100,000 requests a day for all of them together.

## What protects it

| Danger | What stops it |
|---|---|
| Somebody reads along at the relay | Every message is encrypted (AES-256-GCM) with keys only the phone and the PC have |
| The relay swaps keys or plays old messages again | New keys for each connection from ECDH P-256 *and* the phone's own key; every message has to be exactly the next one |
| Guessing the pairing code | 12 characters (about 10¹⁸ codes), good for one phone and 5 minutes, slowed down by PBKDF2; five wrong tries cancel it |
| Somebody picks up your phone | A PIN, checked by the PC, after 5 minutes without use; five wrong ones in a row remove the phone |
| A lost phone | **Remove** in Settings: its key is gone from the PC at that moment |
| Somebody with your unlocked phone wants to see the PC | The PIN again, every time, checked by the PC; off until switched on; a red dot on the PC, with **Stop** |
| A removed phone pretends to be the PC | The relay asks the PC for a secret that phones never get |
| Something risky by accident | The same yes/no questions as by voice; no answer in a minute means no |

`tests/phone/phone_test.mjs` tries all of these except the lost phone's PIN pause; `tests/phone/page_test.mjs` taps through the page itself.

Worth knowing: a phone with the right PIN counts as you, so it also works while the PC is locked. The relay can see *that* your phone and PC are talking,
when, and from which internet addresses, but not what they say. Your request then goes the same way as a spoken one: to the AI if it isn't a quick command.

## What it can't do yet

- Wake a sleeping PC. Bolt can keep the PC awake while it is plugged in (a switch in Settings).
- Hear "Hey Bolt" on the phone: a web page may not listen all the time, so it needs a tap.
- Send files, alerts from Bolt Watch. Those come next.
- Cards such as notes or the clipboard open on the PC's screen; the phone only says so.
