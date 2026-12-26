import asyncio
import json
import sys

from shazamio import Shazam


async def identify(wav):
    async with Shazam() as service:
        response = await asyncio.wait_for(service.recognize(wav), timeout=24)
    track = response.get("track")
    if not track:
        return None
    return {
        "title": track.get("title"),
        "artist": track.get("subtitle"),
        "artwork": (track.get("images") or {}).get("coverart"),
    }


if __name__ == "__main__":
    limit = 5 * 1024 * 1024
    audio = sys.stdin.buffer.read(limit + 1)
    if not 44 <= len(audio) <= limit or audio[:4] != b"RIFF" or audio[8:12] != b"WAVE":
        sys.exit(2)
    try:
        print(json.dumps(asyncio.run(identify(audio))))
    except Exception as error:
        print(type(error).__name__, file=sys.stderr)
        sys.exit(1)
