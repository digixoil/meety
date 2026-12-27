# User Guide

Meety is a meeting in your browser: no account and nothing to install. Open
the site, say what others should call you, start a meeting and send the link
to whoever should join.

> The pictures below come from automated tests with simulated cameras: Alice
> and Bob are illustrated avatars, and the page is shown in the dark color
> scheme. Meety follows your device's light or dark
> setting.

## Contents

- [Start a meeting](#start-a-meeting)
- [Plan a meeting for later](#plan-a-meeting-for-later)
- [Invite others and join](#invite-others-and-join)
- [In the meeting](#in-the-meeting)
  - [Focus on one video](#focus-on-one-video)
  - [Full view](#full-view)
  - [Floating view](#floating-view)
- [When a meeting ends](#when-a-meeting-ends)
- [Common problems](#common-problems)
  - [Camera or microphone blocked](#camera-or-microphone-blocked)
  - [Other messages](#other-messages)
- [Privacy in short](#privacy-in-short)
- [Questions and feedback](#questions-and-feedback)

## Start a meeting

![Start page: "Just share a link and meet." with a name field](images/home.png)

1. Open the Meety address your host gave you (for example
   `https://meet.example.com`).
2. Type the name others should see and choose **Continue**. Meety remembers it
   in this browser; change it with **Change name**, or remove it with
   **Forget me**. The name is not checked and is not an account.
3. Choose **Start a meeting**. If the host has set a code for starting
   meetings, the page asks for it (**Code to start a meeting**); joining never
   needs it.

## Plan a meeting for later

Some servers also offer **Plan for later** next to **Start a meeting**.
Choose the date, the times (a time the clocks skip or repeat that day is
refused) and when the meeting
**Can be opened**: at the start, 15 minutes early, 1 hour early, or any time
before (to try camera and microphone in advance). **Create link** gives one
link for everyone: **Copy link** or **Share** it.

Times are in your device's time zone, shown under the times ("Times in
Europe/Stockholm (GMT+1)"). **Change** picks another one, for example to
plan in the participants' zone or when the device's zone is wrong. The
choice stays in this browser for planning and for planned links you open;
**Forget me** removes it. Everyone who opens the link sees the planned time
in their own zone.

- Meety does not keep the link. Save it before you leave the page.
- Anyone with the link can join. It cannot be cancelled or changed: to move
  a meeting, plan a new one and send the new link.
- Nothing starts until someone joins in the planned period. Before that, the
  link shows when the meeting can be opened.
- A running meeting does not stop at the planned end. Once everyone has left
  after the end, the link shows that the meeting has ended.

## Invite others and join

![Ready to join? with the invitation link and the devices you join with](images/pre-join.png)

The **Ready to join?** page shows the meeting's **invitation link**. Use
**Copy link** and send it by chat or mail. Anyone with the
link can join while the meeting exists, so share it only with the people you
mean.

Choose **Join meeting**. The **Microphone** and **Camera** switches are off
each time the page opens, so you join listening and watching only. Switch one
on to have it on as soon as you are in; nothing is captured before you enter,
and the browser asks for permission then (once for both). Screen sharing
always starts in the meeting. **Change name** changes the name you join with.

Someone who received the link opens it, types a name and joins the same way.
A link made by another application (for example after a call is answered)
may switch camera or microphone on, or join at once, when it is opened
soon after it was made; a notice then says which devices are on.
A link pasted on the start page (**Have an invitation link?**) opens the
meeting too.

## In the meeting

![Meeting with two participants and the control bar](images/meeting.png)

| Control | What it does |
| --- | --- |
| Microphone | Turns your microphone on or off. Off releases the device; a red microphone badge on your picture shows everyone that you are muted, and a short "You are muted" note appears above the controls when you enter or turn it off. |
| Camera | Turns your camera on or off. Off releases the camera (its light goes off). While it is on and another camera exists, holding the button (on a phone) or a right click on it lists every camera to choose from; the camera stays on. |
| Choose a microphone (on the microphone button) | Appears on the corner of the microphone button while your microphone is on and another microphone exists, also one connected during the meeting, such as a Bluetooth headset. Opens the list; so does holding the microphone button (on a phone) or a right click on it, which then leaves the microphone on. A picture beside each name shows what it is (Bluetooth, the phone itself, speaker, headset); the microphone in use stops before the chosen one starts. If the chosen one cannot start, the previous one comes back. Meety never changes the microphone by itself. |
| Switch camera (on your own picture) | Appears on your picture while your camera is on and another camera exists. On a phone it flips between the front and the back camera; on a computer it moves to the other camera, or opens a list when there are three or more. The camera in use stops before the next one starts. |
| Share screen | Shares a screen, window or tab; the browser asks which each time. Stop with the same button or the browser's own "Stop sharing". Not shown where the browser cannot share a screen (most phones). |
| Sounds | Turns the meeting sounds on or off (see below). This browser remembers the choice. |
| Copy link | Copies the invitation link again. |
| Full view | The meeting fills the whole window; this is how a meeting opens. Press it (or Esc) to see the page around the meeting again, and again to go back. |
| Leave (the red handset) | Leaves the meeting; the others stay. |

Short, quiet tones tell you what happens without looking:

| Sound | When |
| --- | --- |
| Three rising notes | you joined the meeting (or your connection came back) |
| Two rising notes | someone joined |
| Two falling notes | someone left |
| Three falling notes | you left, or the meeting ended for you |
| Two low notes | your connection was lost; Meety is reconnecting |

People already in the meeting when you join do not each make a sound. Screen
readers announce the same events in words ("Bob joined the meeting").

A green ring around a video shows who is speaking: in the picture above Bob
is talking, and Alice's microphone is off (red badge). Hover a button to see
what a click does; every control also works with the keyboard (Tab, Enter or
Space).

If a camera or microphone stops by itself (unplugged, or its permission
withdrawn), Meety turns it off and says so; it never moves to another device
on its own. Turn it on again when it is available.

While a meeting runs (also while it reconnects), the screen stays on: it does
not dim, lock or start a screen saver; it follows the device's settings again
as soon as the meeting ends. This needs a browser that supports it (current Chrome,
Edge, Safari and Firefox do) and may be refused in power saving mode. In
another app or tab, the screen follows the device's settings again.

Outside full view, on a phone, the tiles stack and the controls stay at the
bottom:

![The same meeting on a phone](images/meeting-phone.png)

### Focus on one video

Click a video to enlarge it; the others float over it as small thumbnails
(on phones, in a row below it).
Click a thumbnail to switch, or **Show all** (the grid button at the top right, or Esc) to go back to the grid.
When someone shares their screen, it is enlarged automatically.

![One video enlarged, the others as thumbnails](images/focus-view.png)

### Full view

A meeting opens in **full view**: it uses the whole window (on a phone, the
whole screen). **Full view** in the controls, or Esc, shows the page around
it again; the pictures below show both. The controls float over
the video and fade after a few seconds, with the camera switch on your
picture; move the pointer near the bottom edge or near where the camera switch
was, touch the screen or press Tab to bring them back. Esc leaves a focused video
first, then full view.

![Full view: both videos fill the window, controls float at the bottom](images/full-view.png)

A focused video in full view, after the controls have faded:

![Full view with one video enlarged and the controls hidden](images/full-view-focus.png)

On a phone, full view gives the whole screen to the videos:

![Full view on a phone](images/full-view-phone.png)

There, notices such as "Sound is off" appear just above the controls.

### Floating view

**Floating view** in the controls keeps the meeting in a small window on top
of your other windows, so you can work in another program and still see the
others. The button is there only in browsers that offer it.

- In Chrome and Edge on a computer, the small window shows the other
  participants one below the other. When someone joins, the window grows to
  fit them where the browser allows it (browsers allow this only shortly
  after you clicked something); otherwise the pictures share the window's
  height, and it scrolls only when there are too many to see. While you are
  alone it shows the Meety symbol and "Waiting for others". Point at
  it to see two buttons: **Back to the meeting** and **Close floating view**.
  Your microphone, camera and the other controls stay in the meeting window.
  While the floating window is open, the meeting page shows a note instead of
  the videos; **Show here** brings them back.
- Chrome on a computer also opens the floating view by itself when you switch
  to another tab or program during a call (the browser may ask once whether
  to allow this). It closes again when you come back.
- In browsers with only a video player for this (for example Chrome on
  Android, Safari), the floating view is a small Meety sign of the meeting:
  the number of people in the meeting (you included) in large type, and a
  word for the state: waiting, in meeting, or reconnecting. It never
  shows anyone's name or video, and it works the same alone, with sound only,
  and with videos on. Use the player's own buttons to go back to Meety or to
  close it. It does not show whether sound is getting through: the phone may
  pause the browser in the background.

Closing the floating window does not leave the meeting. The floating view
closes by itself when the meeting ends. Sound always plays from the meeting
page. A floating view never turns on your camera or microphone.

On a phone, when you leave the browser for more than a few seconds with your
camera on, the others see your initials instead of your picture (the phone
pauses the camera in the background). Your camera continues when you return,
if it is still yours to use; if the phone stopped it meanwhile, it is off and
you can turn it on again. Your microphone is not affected.

## When a meeting ends

A meeting ends by itself when everyone has left (after about a minute) or when
nobody joined it within about five minutes. Its link then shows **This meeting
is not available**: start a new meeting and send a new link. Nothing about the
meeting is kept.

If you leave or lose the connection, the page offers **Rejoin** or **Try
again** while the meeting still exists.

A meeting that another application opened for you may close the tab, or
take you back to that application, when you leave. When such a meeting is
ended, the page says **The meeting has ended** and does the same after five
seconds; **Close** does it at once.

A **planned** meeting can be started again with its link until its planned
end, even after everyone has left. After the planned end, the link says
**This meeting has ended**.

A meeting marked **Test meeting** is a server's fixed meeting for testing: its
link keeps working after the meeting ends.

## Common problems

### Camera or microphone blocked

"Access to your camera was blocked" means the browser or the device refused
access. Check, in this order:

1. **Site permission:** select the icon next to the address and allow camera
   and microphone for this site.
2. **Browser permission in the device settings:** for example Android
   *Settings → Apps → Chrome → Permissions*, iOS *Settings → Safari → Camera*,
   Windows *Settings → Privacy → Camera*, macOS *System Settings → Privacy &
   Security → Camera*.
3. **Privacy switch:** some phones (Android quick settings "Camera access") and
   laptops have a switch or shutter that turns the camera off for every app.
4. **Open the link in the browser itself:** links opened inside another app
   (chat or mail apps) may not get camera access.

You can stay in the meeting without the device and turn it on once allowed.

### Other messages

| Message | Meaning |
| --- | --- |
| "No camera was found." | No device of that kind is connected or enabled. |
| "Your camera is in use by another application" | Close the other app (another meeting, the camera app) and try again. |
| "Your camera stopped: it was disconnected, or access to it was withdrawn." | The camera (or microphone) went away during the meeting; Meety turned it off. Turn it on again when it is back. |
| "That camera could not be started." | The camera you switched to is busy or gone; your picture stays on the camera you had. |
| "Turn on sound" button | The browser blocked sound until you click; click it. |
| "Connection lost. Reconnecting…" | The network dropped; Meety reconnects by itself. |
| "The meeting is full. Try again later." | The meeting has reached its participant limit (10 by default). |
| "This meeting is not available" | The link is wrong or the meeting has ended. |
| "Try again in N seconds." | Too many attempts from your network in a short time; wait and retry. |
| "Too many wrong codes. Try again in 15 minutes." | The code for starting meetings was wrong too often; ask the host for it. |
| "Too many meetings are running right now." | The server's limit of meetings at the same time is reached. |
| "The server is busy. Try again in a moment." | Many people are starting or joining at the same moment; try again shortly. |
| "Changes are accepted only from …" | Open Meety at exactly the address shown. |

## Privacy in short

No accounts, no recording, no tracking. Your name is kept in a cookie in your
browser and shown to the people in your meeting. Audio and video travel
encrypted to the meeting server, which forwards them to the others and keeps
nothing. Details: the **Privacy** link at the bottom of every page.

## Questions and feedback

Problems with a particular server (you cannot join, a link stopped working)
are best taken to whoever runs it. For Meety itself, the **Feedback** link at
the bottom of every page opens, in a new tab, a short page with links to ask a
question, share an idea, report a bug, or report a security problem privately,
all on GitHub. Meety sends nothing by itself.
