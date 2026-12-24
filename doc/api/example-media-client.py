#!/usr/bin/env python3
"""A client without a browser in a Meety meeting (doc/integration-api.md, "Admissions").

  pip install livekit==1.3.0
  export MEETY_URL=https://meet.example.com
  export MEETY_API_KEY=<integration key>
  example-media-client.py --meeting call-42      creates the open meeting call-42, or finds it, prints
                                                 its common link and enters

It plays a tone, says whom it hears, and leaves after --seconds. No sound card is needed.

Two programs in one, to stay short. In a real application credentials() runs on your server, the only
place that has the integration key, and take_part() in the client, which gets address and token from it.
"""

import argparse
import array
import asyncio
import json
import math
import os
import urllib.request

from livekit import rtc

SAMPLE_RATE = 48000
FRAME = SAMPLE_RATE // 100  # 10 ms


# --- Your server ---------------------------------------------------------------------------------

def meety(method, path, body=None):
    request = urllib.request.Request(
        os.environ.get("MEETY_URL", "http://127.0.0.1:8080").rstrip("/") + "/integration/v1" + path,
        data=None if body is None else json.dumps(body).encode(),
        headers={"Authorization": "Bearer " + os.environ["MEETY_API_KEY"], "Content-Type": "application/json"},
        method=method,
    )
    with urllib.request.urlopen(request, timeout=20) as answer:
        return json.load(answer)


def credentials(meeting, name, participant):
    """An admission delivered as credentials, right before entering: one connection, for 5 minutes."""
    admission = meety("POST", f"/meetings/{meeting}/admissions",
                      {"deliver": "credentials", "displayName": name, "participant": participant})
    return admission["credentials"]


# --- The client ----------------------------------------------------------------------------------

async def play_tone(source):
    tone = array.array("h", (int(6000 * math.sin(2 * math.pi * 440 * n / SAMPLE_RATE)) for n in range(SAMPLE_RATE)))
    while True:
        for start in range(0, SAMPLE_RATE, FRAME):
            await source.capture_frame(rtc.AudioFrame(tone[start : start + FRAME].tobytes(), SAMPLE_RATE, 1, FRAME))


async def listen(track, name):
    """Says once that there is sound, not only a track."""
    async for event in rtc.AudioStream(track, sample_rate=SAMPLE_RATE, num_channels=1):
        if max(map(abs, event.frame.data), default=0) > 500:
            print(f"hears {name}", flush=True)
            return


async def take_part(server_url, access_token, seconds):
    room = rtc.Room()
    over = asyncio.get_running_loop().create_future()
    tasks = set()  # asyncio forgets tasks that nobody holds.

    def start(work):
        task = asyncio.create_task(work)
        tasks.add(task)
        task.add_done_callback(tasks.discard)

    @room.on("track_subscribed")
    def _(track, publication, participant):
        if track.kind == rtc.TrackKind.KIND_AUDIO:
            start(listen(track, participant.name))

    # After a short loss the SDK comes back by itself. This is the final end.
    @room.on("disconnected")
    def _(reason):
        if not over.done():
            over.set_result(reason)

    await room.connect(server_url, access_token)
    source = rtc.AudioSource(SAMPLE_RATE, 1)
    await room.local_participant.publish_track(
        rtc.LocalAudioTrack.create_audio_track("tone", source),
        rtc.TrackPublishOptions(source=rtc.TrackSource.SOURCE_MICROPHONE),
    )
    start(play_tone(source))
    print("inside", flush=True)

    try:
        reason = await asyncio.wait_for(asyncio.shield(over), seconds)
    except TimeoutError:
        await room.disconnect()
        print("left", flush=True)
        return
    if reason in (rtc.DisconnectReason.PARTICIPANT_REMOVED, rtc.DisconnectReason.ROOM_DELETED):
        # Removed or ended by the application: never enter again by yourself.
        print("removed, or the meeting is over", flush=True)
    else:
        print("the connection is lost", flush=True)


def main():
    options = argparse.ArgumentParser(description="Takes part in a Meety meeting without a browser.")
    options.add_argument("--meeting", default="example", help="your reference for the meeting")
    options.add_argument("--name", default="Example client")
    options.add_argument("--participant", default="example", help="the same value is the same participant")
    options.add_argument("--seconds", type=float, default=60)
    chosen = options.parse_args()

    # Creating again finds the running meeting: repeating is safe.
    meeting = meety("POST", "/meetings", {"reference": chosen.meeting})
    print(meeting["link"], flush=True)
    given = credentials(meeting["id"], chosen.name, chosen.participant)
    asyncio.run(take_part(given["serverUrl"], given["accessToken"], chosen.seconds))


if __name__ == "__main__":
    main()
