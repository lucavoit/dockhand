#!/usr/bin/env python3
"""
Dockhand Connect demo (standard library only).

Adds one action, "Demo timer", to Dockhand. Put it on a key in the editor (group "Demo"), set the
number of seconds, press the key: the key counts down as a progress ring.

    python demo.py

The first run asks you to allow "Demo" in a Windows dialog. The token is kept in demo-token.txt
next to this file (a real app would keep it in its own settings).
"""
import json
import pathlib
import threading
import time
import urllib.error
import urllib.parse
import urllib.request

BASE = "http://127.0.0.1:8766/v1"
APP = "demo"
TOKEN_FILE = pathlib.Path(__file__).with_name("demo-token.txt")

ACTIONS = {
    "actions": [
        {
            "id": "timer",
            "name": "Demo timer",
            "description": "Counts down and shows the time left on the key",
            "icon": "timer",
            "live": True,
            "options": [
                {"key": "seconds", "label": "Seconds", "type": "integer", "min": 1, "max": 3600, "default": 10},
                {"key": "accent", "label": "Colour", "type": "color", "default": "#f59e0b"},
            ],
        }
    ]
}


def call(method, path, body=None, token=None, timeout=70):
    request = urllib.request.Request(BASE + path, method=method)
    if body is not None:
        request.data = json.dumps(body).encode()
        request.add_header("Content-Type", "application/json")
    if token:
        request.add_header("Authorization", "Bearer " + token)
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        raise SystemExit(f"{method} {path}: {error.code} {error.read().decode()}")


def register():
    token = TOKEN_FILE.read_text().strip() if TOKEN_FILE.exists() else None
    # With the token: no dialog. Without (or after a revoke): Dockhand asks the user.
    answer = call("POST", "/apps", {"app": APP, "name": "Demo"}, token)
    if "token" in answer:
        TOKEN_FILE.write_text(answer["token"])
        token = answer["token"]
    return token


def countdown(token, instance, seconds, accent):
    path = f"/apps/{APP}/instances/{urllib.parse.quote(instance, safe='')}/state"
    for left in range(seconds, -1, -1):
        call("PUT", path, {"title": "Demo", "value": f"{left}s", "progress": left / seconds, "color": accent, "busy": left > 0}, token)
        time.sleep(1)
    call("PUT", path, {"title": "Done", "value": None, "progress": None, "busy": False}, token)


def main():
    token = register()
    call("PUT", f"/apps/{APP}/actions", ACTIONS, token)
    print("Connected. Put 'Demo timer' on a key in the Dockhand editor and press it.")

    request = urllib.request.Request(f"{BASE}/apps/{APP}/events", headers={"Authorization": "Bearer " + token})
    with urllib.request.urlopen(request) as stream:  # stays open
        for raw in stream:
            line = raw.decode().strip()
            if not line.startswith("data: "):
                continue  # blank lines and ": keep-alive"
            event = json.loads(line[6:])
            if event["event"] == "press" and event["action"] == "timer":
                options = event["options"]  # already checked against the schema above
                threading.Thread(
                    target=countdown, args=(token, event["instance"], options["seconds"], options["accent"]), daemon=True
                ).start()


if __name__ == "__main__":
    main()
