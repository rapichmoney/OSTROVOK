"""Interactive device authorization; tokens stay in the private service directory."""
import json
from pathlib import Path
from yandex_music import Client

root = Path(__file__).resolve().parent


def show_code(code):
    (root / "data").mkdir(exist_ok=True)
    (root / "data/device-code.json").write_text(json.dumps({"url": code.verification_url, "code": code.user_code, "expiresIn": code.expires_in}), encoding="utf-8")
    print(json.dumps({"url": code.verification_url, "code": code.user_code, "expiresIn": code.expires_in}), flush=True)


client = Client()
token = client.device_auth(on_code=show_code)
data = root / "data"
data.mkdir(exist_ok=True)
(data / "yandex-auth.json").write_text(json.dumps({"access_token": token.access_token, "refresh_token": token.refresh_token}), encoding="utf-8")
client.init()
print(json.dumps({"authorized": client.me is not None}), flush=True)
