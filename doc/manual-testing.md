# Manual Testing and Test Lab

Automated tests use simulated devices and one machine
([testing.md](testing.md)). They cannot prove that real cameras, mobile
browsers, home routers and restrictive networks work. This guide lists the
manual checks for a release and describes a small test lab to run them
repeatably.

## Contents

- [What only manual tests cover](#what-only-manual-tests-cover)
- [Release checklist](#release-checklist)
- [Test lab](#test-lab)
  - [Devices](#devices)
  - [Networks](#networks)
  - [Network C: blocking UDP on a test client](#network-c-blocking-udp-on-a-test-client)
  - [Seeing which path a call uses](#seeing-which-path-a-call-uses)
- [Recording results](#recording-results)

## What only manual tests cover

| Id | Scenario | Pass when |
| --- | --- | --- |
| S21 | Fresh server start-up | `./verify.sh` reports 0 FAIL on the server |
| S22 | Behind an existing Traefik | routes for `meet`, `rtc` and `turn` work; no second proxy on 80/443 |
| S23 | Two different real networks | two devices on different networks (for example home broadband and mobile data) see and hear each other; the invitation link works across them |
| S24 | Restricted network (UDP blocked) | a device without UDP still joins, over TCP 7881 or TURN over TLS on 443; the path used is recorded |
| M1 | Real permission prompts | each browser asks only after a device is turned on; denying shows the explanation and the meeting continues |
| M2 | Device release | turning a camera off turns its light off; leaving releases all devices |
| M3 | Full view and mobile layout | the meeting opens in full view; on a phone in portrait and landscape: controls reachable, captions readable and steady (no jump when the muted badge appears); the controls fade and come back by touch, near the bottom edge, or near the camera switch (computer) |
| M4 | Screen sharing | desktop browsers share a screen, window and tab; "Stop sharing" in the browser ends it |
| M5 | Audio quality | two people in different rooms talk for a minute: no echo, no dropouts |
| M6 | Stop while the network is gone | with the camera and microphone on, cut the device's network (flight mode, Wi-Fi off) and turn both off during "Reconnecting…": the camera light goes off at once; after the network returns, both stay off |
| M7 | Device lost during a call | unplug the USB camera or microphone in use (or revoke the permission in the browser): the meeting continues, the device shows as off with "Your camera stopped" (or microphone), and no other device starts by itself; plugging it back in starts nothing until turned on |
| M8 | Camera switch | phone: flip front/back with the camera on, the other side sees the change, the own picture is mirrored for the front camera only; computer with two cameras (also a built-in plus a USB camera): switch back and forth several times, the previous camera's light goes off each time; with a camera added or removed during the call the switch appears or disappears; turn the camera off right after pressing the switch (repeat a few times): every camera light goes off |
| M9 | Pre-join switches | switch microphone and camera on before joining: one permission prompt (Chrome; Safari and Firefox may ask per device) after entering, both on; deny: the meeting continues with the explanation; after Leave and Rejoin the switches are off again |
| M10 | Floating view | computer (Chrome or Edge): open it, switch to another program: the floating window stays on top and shows the other participants stacked, their videos move and are heard; someone joins with video: the window grows or the pictures share its height, everyone visible; point at it: Back to the meeting and Close floating view appear and work, still in the meeting; open it and minimise the meeting window: video continues; leave from the page: the window closes. Chrome: switch to another tab during a call without clicking: the floating view opens by itself (allow it if asked) and closes on return. Phone (Chrome on Android, Safari; record device, system version and browser version): open it alone, with sound only, and with cameras on, also on a Samsung phone (Chrome and Samsung Internet): the player shows the Meety meeting sign, not black (waiting / in progress / reconnecting, no names), at a usable size and the same shape each time; the player's own buttons return to the meeting (same session, devices unchanged) and close it (still in the meeting); open and close it several times; turn the phone sideways and back; switch to another app and back: record whether both sides still hear each other while away; a participant joins or leaves: the sign changes; leave the meeting: the sign closes; nothing unusual in the phone's battery use for the browser; the meeting controls span the screen width as large buttons on one row (also with a large system text size); with your camera on, leave the browser for more than 5 s: the others see your initials, not black; return: your camera continues; return within 5 s, and leave again right after returning: the camera is right on both sides afterwards |
| M11 | Screen stays on | phone and laptop with a short screen timeout (30 s): in a meeting without touching the device for longer than that, the screen neither dims nor locks, also with cameras off; switch to another app and back: still on afterwards; leave the meeting: the screen dims again after the timeout; in power saving mode: record whether it stays on |

## Release checklist

Run on a server deployment (`server-edge` or `server-standalone`) with the
release image, after `./verify.sh` passes.

| Check | Desktop Chrome or Edge | Desktop Firefox | Desktop Safari | Android Chrome | iOS Safari |
| --- | --- | --- | --- | --- | --- |
| Start a meeting (with the creation code, if set) | | | | | |
| Join from the link on another device and network (S23) | | | | | |
| Microphone on: the other side hears it; muted badge when off | | | | | |
| Camera on and off: video appears; light goes off (M2) | | | | | |
| Deny the camera once: explanation shown, meeting continues (M1) | | | | | |
| Screen share and stop (M4) | | | | n/a | n/a |
| Opens in full view; focus a video; controls fade and return (M3) | | | | | |
| Turn camera and microphone off while reconnecting (M6) | | | | | |
| Unplug or block the camera during a call: off with a message, nothing else starts (M7) | | | | | |
| Switch cameras (front/back on phones, two cameras on a computer) (M8) | | | | | |
| Pre-join switches on: devices on after entering; off again after Rejoin (M9) | | | | | |
| Floating view: stays on top, controls work, closing it does not leave (M10) | | | | | |
| Screen stays on during a meeting, also after switching apps (M11) | | | | | |
| Three people in one meeting see and hear each other | | | | | |
| Leave and rejoin; last person leaves, the link later shows "not available" | | | | | |

Mark each cell pass, fail (with a note) or not run. Record the release
version, the server, the networks and the date with the results.

## Test lab

A test lab is a fixed set of devices and networks, so that the same checks
can be repeated for each release.

```mermaid
flowchart LR
    subgraph Server["Server with Meety (public address)"]
        S[Traefik + app + LiveKit]
    end
    subgraph NetA["Network A: home or office broadband"]
        D1[Laptop: Chrome, Firefox]
        D2[Mac: Safari]
    end
    subgraph NetB["Network B: mobile data"]
        P1[Android phone]
        P2[iPhone]
    end
    subgraph NetC["Network C: restricted (no UDP)"]
        R[Laptop or VM with firewall rules]
    end
    D1 & D2 --- S
    P1 & P2 --- S
    R -- "TCP 7881 or TLS 443 only" --- S
```

A [test meeting](configuration.md#test-meeting) on the lab server gives
every device one link to keep for all rounds; clear it after the session.

### Devices

| Device | Browsers | Notes |
| --- | --- | --- |
| Laptop or desktop (Windows or Linux) | Chrome or Edge, Firefox | camera with a visible light helps for M2 |
| Mac | Safari | Safari's WebRTC differs most from Chromium |
| Android phone | Chrome | check the system privacy switch for camera and microphone |
| iPhone | Safari | iOS allows camera access only to the browser in front |

### Networks

| Network | How | Covers |
| --- | --- | --- |
| A: broadband | the usual home or office connection | baseline |
| B: mobile data | phone with Wi-Fi off, or a laptop on the phone's hotspot | S23: a different network and NAT |
| C: UDP blocked | firewall rules on one client (below), or a guest Wi-Fi that blocks UDP | S24 |
| Same LAN as the server | a device in the server's own network | hairpin NAT or split DNS ([deployment.md](deployment.md#troubleshooting)) |

### Network C: blocking UDP on a test client

Block outgoing UDP except DNS on one machine, run the test, then remove the
rules. Use a test machine or VM, not one that needs the network for other
work while blocked.

Linux:

```sh
sudo iptables -I OUTPUT -p udp ! --dport 53 -j REJECT          # no UDP except DNS
# to also force TURN over TLS on 443, block WebRTC over TCP:
sudo iptables -I OUTPUT -p tcp --dport 7881 -j REJECT
# afterwards
sudo iptables -D OUTPUT -p udp ! --dport 53 -j REJECT
sudo iptables -D OUTPUT -p tcp --dport 7881 -j REJECT
```

Windows (PowerShell as administrator):

```powershell
New-NetFirewallRule -DisplayName "Test: block UDP" -Direction Outbound -Protocol UDP -RemotePort "1-52","54-65535" -Action Block
New-NetFirewallRule -DisplayName "Test: block WebRTC TCP" -Direction Outbound -Protocol TCP -RemotePort 7881 -Action Block   # forces TURN/TLS
Remove-NetFirewallRule -DisplayName "Test: block UDP", "Test: block WebRTC TCP"                                            # afterwards
```

Browser-only alternative: in Firefox, `about:config` →
`media.peerconnection.ice.relay_only` = `true` forces every connection through
TURN (set it back to `false` afterwards).

### Seeing which path a call uses

| Browser | Where | Look for |
| --- | --- | --- |
| Chrome, Edge | `chrome://webrtc-internals` (open before joining) | the selected candidate pair: local candidate type `host`/`srflx` = direct; `relay` = TURN, with `relayProtocol` `udp` or `tls`; protocol `tcp` to port 7881 = WebRTC over TCP |
| Firefox | `about:webrtc` | "ICE stats": the nominated pair and its candidate types |

Expected order: UDP 7882 when allowed; otherwise TCP 7881; otherwise TURN
(UDP 3478, then TLS through `turn.<domain>:443`). Joining over TCP or TURN takes
a few seconds longer.

On the server, `docker compose logs livekit` shows each participant's
connection; repeated `removing participant without connection` lines mean no
path worked.

## Recording results

Keep one line per check with the release version, date, device and browser,
network, result and the path seen (for S24). Failures go into an issue with the
browser's WebRTC statistics, the LiveKit log lines around the attempt and the
output of `./verify.sh`.
