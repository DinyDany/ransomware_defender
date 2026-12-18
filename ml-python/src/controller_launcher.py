"""Reserve the port once, or reopen a verified controller for this workspace."""
from __future__ import annotations

import http.client
import json
import os
from pathlib import Path
import socket
import sys
import threading
import time
import urllib.request
import webbrowser

from controller_identity import APPLICATION, PROTOCOL, workspace_id

ROOT = Path(__file__).resolve().parents[2]


class NoRedirects(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def existing_controller(url, root=ROOT):
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirects())
    try:
        with opener.open(url + "/api/identity", timeout=1.5) as response:
            if response.status != 200:
                return False
            data = json.loads(response.read(4096))
        return (isinstance(data, dict) and data.get("application") == APPLICATION
            and data.get("protocol") == PROTOCOL and data.get("workspace_id") == workspace_id(root))
    except (OSError, ValueError, http.client.HTTPException):
        return False


def serve_controller(listener, url, no_browser):
    import uvicorn
    from controller_app import create_app

    server = None
    app = create_app(shutdown=lambda: setattr(server, "should_exit", True))
    server = uvicorn.Server(uvicorn.Config(app, host="127.0.0.1", port=listener.getsockname()[1],
        proxy_headers=False, access_log=False, log_level="warning"))
    print(f"Ransomware Defender vezérlő: {url}", flush=True)
    if not no_browser:
        def open_when_ready():
            for _ in range(40):
                if server.started:
                    webbrowser.open(url)
                    return
                time.sleep(0.25)
        threading.Thread(target=open_when_ready, daemon=True).start()
    # Pass the socket already reserved below; do not close and rebind it.
    server.run(sockets=[listener])


def launch_controller(port=8765, no_browser=False):
    url = f"http://127.0.0.1:{port}"
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
        if os.name == "nt":
            listener.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        else:
            listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        try:
            listener.bind(("127.0.0.1", port))
        except OSError:
            if existing_controller(url):
                print(f"A vezérlő már fut: {url}", flush=True)
                if not no_browser:
                    webbrowser.open(url)
                return 0
            print(f"A(z) {port}-es port nem foglalható; nem azonosítható rajta ennek a projektnek a vezérlője.\n"
                f"Másik porttal indítható: .\\scripts\\start_controller.ps1 -Port {8766 if port != 8766 else 8767}",
                file=sys.stderr, flush=True)
            return 2
        serve_controller(listener, url, no_browser)
    return 0
