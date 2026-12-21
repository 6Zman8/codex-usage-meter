#!/usr/bin/env python3
"""Headless emulator check of the PC 리모컨 app against stub meters that follow docs/PHONE_APP.md.

It builds the debug app (update URL pointed at a local stub) and a copy with a higher versionCode,
boots the AVD without a window or audio, and then, through adb only:
  * shows the first-run screen, pairs two PCs with the codexmeter://pair deep link (allowing the
    Android 17 nearby devices prompt), and checks the name comes from GET /status ("PC" until then);
  * holds 화면 끄기 and 절전 against the stubs (and checks a short press sends nothing);
  * toggles 화면 끄기 / 화면 켜기 in place with the status field `screen`;
  * swipes the button row to 다시 시작 / 컴 종료 in the same slots, holds them against a current, an older (404) and a
    v1 meter, and checks the row is back on the first page after each action and on returning to the app;
  * after 컴 종료 checks the PC shows one 켜기 (no other button, no second page) and is called off, not asleep, and
    that a PC that kept running gets its two pages back after the 60 s shutdown settle;
  * covers an unreachable PC, a renewed link (404 with the link body) fixed by re-scanning, a rename the meter name must
    not overwrite, reordering and deleting, the remembered PC after a restart;
  * offers an update, refuses an APK whose SHA-256 does not match, then installs the verified one;
  * talks signed v2 requests to a v2 stub and v1 to a legacy one, falls back to the outside address when the
    home address answers a foreign 404, shows the clock-skew message, puts the PC to sleep and wakes it with the
    magic packet from the same button slot (절전 → 절전 해제), cancels a wake with one tap, powers a shut-down PC on
    with 켜기 (magic packets keep coming while it is silent, answers inside the shutdown settle do not end the wait, then
    the two pages come back), and keeps a Wi-Fi PC (status wake "wireless") at a disabled 절전 after its sleep.
    The 180 s 켜기 timeout and its message are covered by the unit tests only.
Screenshots land in <out>/screens. Everything it started (stubs, emulator, adb server) is stopped.

  py -3 android/tools/emulator_check.py [--avd codexremote-api37] [--out work/phone-app]

Needs JAVA_HOME and ANDROID_HOME. Exits non-zero at the first failed step.
"""

import argparse
import base64
import functools
import hmac
import hashlib
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
import time
import xml.etree.ElementTree as ET
from http.server import BaseHTTPRequestHandler, SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

PACKAGE = "io.github.sixzman8.codexremote.limited"
# The application id changed in app 1.1.3; the classes keep the namespace io.github.sixzman8.codexremote.
MAIN = f"{PACKAGE}/io.github.sixzman8.codexremote.MainActivity"
UPDATE_PORT = 8766
HOST_FROM_EMULATOR = "10.0.2.2"
EMULATOR_PORT = 5580
SERIAL = f"emulator-{EMULATOR_PORT}"
ANDROID = Path(__file__).resolve().parent.parent

ANDROID_HOME = Path(os.environ["ANDROID_HOME"])
ADB = str(ANDROID_HOME / "platform-tools" / "adb")
EMULATOR = str(ANDROID_HOME / "emulator" / "emulator")


class CheckFailed(Exception):
    pass


FAILURE_SHOTS = None  # the output folder, once known, for a screenshot of the screen a step failed on


def log(text):
    print(time.strftime("%H:%M:%S"), text, flush=True)


# ---- Stub meter ----

class StubMeter:
    """One PC's meter: the same routes, header, token, signing and status JSON as src/PhoneRemote.cs.

    A legacy meter (v2=False) has only the v1 /r/<token>/ routes and no api/mac/public fields in its status.
    A v2 meter also serves the signed /s/<pcId>/ routes (docs/PHONE_APP.md), with an outside port that answers like
    its home port and a UDP wake port that starts the HTTP side `wake_delay` seconds after a valid magic packet.
    """

    def __init__(self, pc_id, name, port, token, v2=False, mac="", public_port=0, wake_port=0, wake_delay=6, wake=None):
        self.pc_id, self.name, self.port, self.token = pc_id, name, port, token
        self.v2, self.mac, self.public_port, self.wake_port, self.wake_delay = v2, mac, public_port, wake_port, wake_delay
        self.wake = wake  # the status field wake (meter 1.10.2+); None leaves it out like an older meter
        self.wakeable = True  # False: magic packets arrive but the PC never wakes
        self.ignored_packets = 0
        self.requests = []  # (method, resource) of every request that reached an action or status
        self.signed_requests = []  # the same for requests that came through /s/
        self.hits = {}  # server port -> requests that reached it
        self.nonces = set()
        self.clock_offset = 0  # seconds this PC's clock is off, to provoke 409 clock
        self.omit_api = False  # a status answer without "api", as a downgrading impostor or an old meter would give
        self.hide_public = False  # the short startup gap in which the meter reports no outside address yet
        self.v1_requests = 0  # requests that came through /r/<token>/
        self.screen = "on"  # the screen state a v2 meter reports; screen-off / screen-on switch it
        self.power = True  # False: a v2 meter older than restart / shutdown, which answers them with a plain 404
        self.delay = 0  # seconds an action waits before its answer, as over a slow link
        self.home_down = False  # the home port stays away (phone outside, or another device answers there)
        self.woke = False  # the HTTP side came back after a magic packet
        self.magic_packets = 0
        self.bad_packets = 0
        self.served = []  # (time, method, resource, HTTP code) of every answer, for failure reports
        self.servers = {}
        self.udp = None

    def status_json(self):
        body = {"status": "ok", "id": self.pc_id, "name": self.name, "version": "1.9.30"}
        if self.v2:
            outside = bool(self.public_port) and not self.hide_public
            body.update({"api": 2, "mac": self.mac, "publicHost": HOST_FROM_EMULATOR if outside else "",
                         "publicPort": self.public_port if outside else 0, "wakePort": self.wake_port if outside else 0,
                         "screen": self.screen})
            if self.wake is not None:
                body["wake"] = self.wake
            if self.omit_api:
                del body["api"]
        return json.dumps(body, ensure_ascii=False)

    def verify(self, headers, method, path):
        """None when the signature, time and nonce are accepted, else the (code, JSON) refusal in the order of the spec."""
        stamp, nonce, signature = (headers.get(h) for h in ("X-Codex-Time", "X-Codex-Nonce", "X-Codex-Signature"))
        if not stamp or not nonce or not signature:
            return 404, None
        expected = base64.urlsafe_b64encode(hmac.new(
            self.token.encode("utf-8"), f"{method}\n{path}\n{stamp}\n{nonce}".encode("utf-8"), hashlib.sha256).digest()).rstrip(b"=").decode()
        if not (16 <= len(nonce) <= 64 and re.fullmatch(r"[A-Za-z0-9_-]+", nonce)) or not hmac.compare_digest(expected, signature):
            return 404, None
        now = int(time.time()) + self.clock_offset
        if not stamp.isdigit() or abs(now - int(stamp)) > 300:
            return 409, {"status": "clock", "time": now}
        if nonce in self.nonces:
            return 409, {"status": "replay"}
        self.nonces.add(nonce)
        return None

    def start(self):
        self.start_http()
        if self.wake_port and not self.udp:
            self.start_udp()

    def start_http(self):
        meter = self

        class Handler(BaseHTTPRequestHandler):
            def do_GET(self):
                self.route("GET")

            def do_POST(self):
                self.route("POST")

            def route(self, method):
                path = self.path.split("?")[0]
                parts = path.split("/")
                signed = len(parts) == 4 and not parts[0] and parts[1] == "s" and meter.v2
                if len(parts) != 4 or parts[0] or parts[1] not in ("r", "s") or (parts[1] == "s" and not meter.v2) \
                        or parts[2] != (meter.pc_id if signed else meter.token):
                    return self.not_found(link=False)
                resource = parts[3]
                if resource not in ("status", "screen-off", "sleep") + (("wake", "screen-on") if signed else ()) \
                        + (("restart", "shutdown") if signed and meter.power else ()):
                    return self.not_found(link=False)
                if method != ("GET" if resource == "status" else "POST"):
                    return self.reply(405, "text/plain", b"method not allowed")
                if "Transfer-Encoding" in self.headers or self.headers.get("Content-Length", "0") != "0":
                    return self.reply(413, "text/plain", b"no body")
                if self.headers.get("X-Codex-Remote") != "1":
                    return self.reply(403, "text/plain", b"forbidden")
                if signed:
                    refusal = meter.verify(self.headers, method, path)
                    if refusal:
                        code, body = refusal
                        if body is None:
                            return self.not_found(link=True)
                        return self.reply(code, "application/json", json.dumps(body).encode("utf-8"))
                    meter.signed_requests.append((method, resource))
                else:
                    meter.v1_requests += 1
                meter.requests.append((method, resource))
                port = self.server.server_address[1]
                meter.hits[port] = meter.hits.get(port, 0) + 1
                if resource == "status":
                    return self.reply(200, "application/json; charset=utf-8", meter.status_json().encode("utf-8"))
                time.sleep(meter.delay)
                if resource in ("screen-off", "screen-on"):
                    meter.screen = "off" if resource == "screen-off" else "on"
                self.reply(200, "application/json", b'{"status":"ok"}')

            def not_found(self, link):
                """A 1.10.1 meter sends the link body (its own pcId) only for its pcId with a wrong signature; else plain not found."""
                if link:
                    return self.reply(404, "application/json", json.dumps({"status": "link", "id": meter.pc_id}).encode("utf-8"))
                return self.reply(404, "text/plain", b"not found")

            def reply(self, code, kind, body):
                meter.served.append((time.strftime("%H:%M:%S"), self.command, self.path.split("/")[-1], code))
                self.send_response(code)
                self.send_header("Content-Type", kind)
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def log_message(self, *args):
                pass

        for port in (None if self.home_down else self.port, self.public_port):
            if port and port not in self.servers:
                server = ThreadingHTTPServer(("127.0.0.1", port), Handler)
                threading.Thread(target=server.serve_forever, daemon=True).start()
                self.servers[port] = server
                log(f"stub meter {self.name} on 127.0.0.1:{port}")

    def start_udp(self):
        self.udp = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.udp.bind(("127.0.0.1", self.wake_port))
        threading.Thread(target=self.listen_udp, args=(self.udp,), daemon=True).start()

    def listen_udp(self, udp):
        """A magic packet for this PC's MAC wakes it: the HTTP side comes up after wake_delay seconds."""
        mac = bytes(int(part, 16) for part in self.mac.split(":"))
        while True:
            try:
                data, _ = udp.recvfrom(2048)
            except OSError:
                return
            if data != b"\xff" * 6 + mac * 16:
                self.bad_packets += 1
                continue
            if not self.wakeable:
                self.ignored_packets += 1
                continue
            self.magic_packets += 1
            log(f"stub meter {self.name}: magic packet #{self.magic_packets}")
            if self.magic_packets == 1:
                threading.Timer(self.wake_delay, self.wake_up).start()

    def wake_up(self):
        self.woke = True
        self.start_http()

    def stop_lan(self):
        """Only the home port goes away, as when the phone is outside; the outside port keeps answering."""
        self.home_down = True
        self.stop_port(self.port)

    def stop_port(self, port):
        server = self.servers.pop(port, None)
        if server:
            server.shutdown()
            server.server_close()
            log(f"stub meter {self.name} stopped on {port}")

    def stop(self, udp=True):
        for port in list(self.servers):
            self.stop_port(port)
        if udp and self.udp:
            self.udp.close()
            self.udp = None

    def link(self):
        return f"codexmeter://pair?v=1&id={self.pc_id}&host={HOST_FROM_EMULATOR}&port={self.port}&token={self.token}"

    def count(self, method, resource):
        return self.requests.count((method, resource))


class ForeignDevice:
    """Someone else's device at the PC's home address (a foreign network on the same subnet): 404 HTML for everything."""

    def __init__(self, port):
        self.port, self.hits, self.times = port, 0, []
        device = self

        class Handler(BaseHTTPRequestHandler):
            def answer(self):
                device.hits += 1
                device.times.append(time.time())
                body = b"<html><body><h1>404 Not Found</h1></body></html>"
                self.send_response(404)
                self.send_header("Content-Type", "text/html")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            do_GET = do_POST = answer

            def log_message(self, *args):
                pass

        self.server = ThreadingHTTPServer(("127.0.0.1", port), Handler)
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
        log(f"foreign device answering 404 on 127.0.0.1:{port}")

    def stop(self):
        if self.server:
            self.server.shutdown()
            self.server.server_close()
            self.server = None
            log(f"foreign device stopped on {self.port}")


class UpdateServer:
    """Serves CodexMeterRemote.json and CodexMeterRemote.apk like the latest GitHub release download URLs."""

    def __init__(self, folder):
        self.folder = folder
        class Quiet(SimpleHTTPRequestHandler):
            # Keep-alive: with HTTP/1.0 the server closes right after writing and the emulator's NAT
            # sometimes drops the tail of the 14 MB APK, which looks like a failed download.
            protocol_version = "HTTP/1.1"

            def log_message(self, *args):
                pass

        handler = functools.partial(Quiet, directory=str(folder))
        self.server = ThreadingHTTPServer(("127.0.0.1", UPDATE_PORT), handler)
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def publish(self, version_code, version_name, sha256):
        (self.folder / "CodexMeterRemote.json").write_text(
            json.dumps({"versionCode": version_code, "versionName": version_name, "sha256": sha256}), encoding="utf-8")

    def stop(self):
        self.server.shutdown()
        self.server.server_close()


# ---- Build ----

def gradle(project_dir, *tasks):
    wrapper = project_dir / ("gradlew.bat" if os.name == "nt" else "gradlew")
    log(f"gradle {' '.join(tasks)} in {project_dir}")
    subprocess.run([str(wrapper), "-p", str(project_dir), "--console=plain", "-q", *tasks], check=True)


def build(out):
    url = f"-PupdateBaseUrl=http://{HOST_FROM_EMULATOR}:{UPDATE_PORT}/"
    gradle(ANDROID, ":app:assembleDebug", url)
    apks = out / "apk"
    apks.mkdir(parents=True, exist_ok=True)
    v1 = apks / "remote-current.apk"
    shutil.copy2(ANDROID / "app/build/outputs/apk/debug/CodexMeterRemote-debug.apk", v1)
    props = dict(line.split("=", 1) for line in (ANDROID / "version.properties").read_text().splitlines()
                 if "=" in line and not line.startswith("#"))
    code = int(props["versionCode"].strip())
    # The same sources with the next versionCode, debug-signed with the same key, stand in for the next release.
    copy = Path(tempfile.mkdtemp(prefix="remote-next-"))
    try:
        shutil.copytree(ANDROID, copy / "android", ignore=shutil.ignore_patterns("build", ".gradle", ".kotlin", "local.properties"))
        (copy / "android/version.properties").write_text(f"versionCode={code + 1}\nversionName=1.1.3\n")
        gradle(copy / "android", ":app:assembleDebug", url)
        v2 = apks / "remote-next.apk"
        shutil.copy2(copy / "android/app/build/outputs/apk/debug/CodexMeterRemote-debug.apk", v2)
    finally:
        shutil.rmtree(copy, ignore_errors=True)
    return v1, v2, code


# ---- Device ----

def adb(*args, check=True, binary=False, timeout=120):
    result = subprocess.run([ADB, "-s", SERIAL, *args], capture_output=True, timeout=timeout)
    if check and result.returncode != 0:
        # am start reports its errors on stdout.
        output = (result.stderr or result.stdout).decode('utf-8', 'replace').strip()
        raise CheckFailed(f"adb {' '.join(args)} failed: {output}")
    return result.stdout if binary else result.stdout.decode("utf-8", "replace")


def shell(command, check=True):
    return adb("shell", command, check=check)


def boot(avd, out):
    log(f"booting {avd} headless")
    emulator_log = open(out / "emulator.log", "wb")
    process = subprocess.Popen(
        [EMULATOR, "-avd", avd, "-port", str(EMULATOR_PORT), "-no-window", "-no-audio", "-no-boot-anim",
         "-no-snapshot", "-gpu", "swiftshader_indirect"],
        stdout=emulator_log, stderr=subprocess.STDOUT)
    deadline = time.time() + 600
    while time.time() < deadline:
        if process.poll() is not None:
            raise CheckFailed(f"emulator exited with {process.returncode}; see {out / 'emulator.log'}")
        state = subprocess.run([ADB, "-s", SERIAL, "shell", "getprop", "sys.boot_completed"], capture_output=True)
        if state.stdout.strip() == b"1":
            break
        time.sleep(3)
    else:
        raise CheckFailed("emulator did not finish booting in 10 minutes")
    # Animations off, like the "remove animations" setting: the 0.6 s hold must still take 0.6 s (the short press checks it).
    for setting in ("window_animation_scale", "transition_animation_scale", "animator_duration_scale"):
        shell(f"settings put global {setting} 0")
    shell("input keyevent KEYCODE_WAKEUP")
    shell("wm dismiss-keyguard", check=False)
    log("booted: Android " + shell("getprop ro.build.version.release").strip() + ", API " + shell("getprop ro.build.version.sdk").strip())
    return process, emulator_log


def screenshot(out, name):
    path = out / "screens" / f"{name}.png"
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(adb("exec-out", "screencap", "-p", binary=True))
    log(f"screenshot {path.name}")


def nodes():
    for _ in range(5):
        dump = adb("shell", "uiautomator dump /sdcard/ui.xml", check=False)
        if "dumped to" in dump:
            break
        time.sleep(1)
    xml = adb("exec-out", "cat /sdcard/ui.xml", binary=True).decode("utf-8", "replace")
    result = []
    for node in ET.fromstring(xml).iter("node"):
        x1, y1, x2, y2 = map(int, re.findall(r"\d+", node.get("bounds", "[0,0][0,0]")))
        result.append({
            "text": node.get("text", ""), "desc": node.get("content-desc", ""), "id": node.get("resource-id", ""),
            "all": " ".join(t for t in (n.get("text", "") for n in node.iter("node")) if t),
            "class": node.get("class", ""), "package": node.get("package", ""), "selected": node.get("selected") == "true",
            "clickable": node.get("clickable") == "true", "center": ((x1 + x2) // 2, (y1 + y2) // 2),
        })
    return result


def fail(what):
    """Keeps a screenshot and the UI tree of the screen a step failed on, then fails."""
    if FAILURE_SHOTS:
        screenshot(FAILURE_SHOTS, "failure")
        (FAILURE_SHOTS / "failure-ui.xml").write_bytes(adb("exec-out", "cat /sdcard/ui.xml", binary=True))
        (FAILURE_SHOTS / "failure-logcat.txt").write_bytes(
            adb("logcat", "-d", "-s", "CodexRemote:V", "AndroidRuntime:E", "PackageInstaller:V", "System.err:W", binary=True))
    seen = [(n["package"], n["text"] or n["desc"]) for n in nodes() if n["text"] or n["desc"]]
    raise CheckFailed(f"{what}; screen: {seen}")


def find(text=None, desc=None, rid=None, cls=None, exact=False, timeout=15, gone=False):
    """Waits for a node whose text/description contains [text]/[desc] (or equals it when [exact]); with [gone], for its absence."""
    def match(n):
        if rid is not None and n["id"] != rid:
            return False
        if cls is not None and n["class"] != cls:
            return False
        for want, have in ((text, n["text"]), (desc, n["desc"])):
            if want is not None and (have != want if exact else want not in have):
                return False
        return True

    deadline = time.time() + timeout
    while True:
        found = [n for n in nodes() if match(n)]
        if bool(found) != gone:
            return found[0] if found else None
        if time.time() > deadline:
            fail(f"{'still showing' if gone else 'did not find'} text={text!r} desc={desc!r} id={rid!r}")
        time.sleep(1)


def texts():
    return [n["text"] for n in nodes() if n["text"]]


def tap(node):
    x, y = node["center"]
    shell(f"input tap {x} {y}")


def long_press(node, ms=900):
    x, y = node["center"]
    shell(f"input swipe {x} {y} {x} {y} {ms}")


def hold(node, seconds, out=None, shot=None, shot_after=0.7):
    """Presses and holds with real DOWN/UP events, optionally taking a screenshot mid-hold."""
    x, y = node["center"]
    shell(f"input motionevent DOWN {x} {y}")
    start = time.time()
    if shot:
        time.sleep(shot_after)
        screenshot(out, shot)
    time.sleep(max(0.0, seconds - (time.time() - start)))
    shell(f"input motionevent UP {x} {y}")


def swipe_pages(node):
    """Swipes the big button row one page to the left, starting on [node] (a full-width button)."""
    x, y = node["center"]
    shell(f"input swipe {x + x * 3 // 5} {y} {x - x * 3 // 5} {y} 300")


def power_page_shown():
    return any(n["desc"] in ("다시 시작", "컴 종료") for n in nodes())


ROW_BUTTONS = ("화면 끄기", "화면 켜기", "절전", "절전 해제", "다시 시작", "컴 종료")


def activity_state():
    """The lifecycle state Android reports for the app's activity (RESUMED, PAUSED, STOPPED...), or None."""
    found = re.search(re.escape(MAIN) + r".*?\bstate=(\w+)", shell("dumpsys activity activities"), re.S)
    return found.group(1) if found else None


def deep_link(link):
    shell(f"am start -W -a android.intent.action.VIEW -d '{link}' {PACKAGE}")


def expect(condition, what):
    if not condition:
        fail("not true: " + what)
    log("ok: " + what)


def wait_until(condition, what, details=lambda: "", timeout=15):
    deadline = time.time() + timeout
    while not condition():
        if time.time() > deadline:
            fail(f"not true within {timeout} s: {what}; {details()}")
        time.sleep(1)
    log("ok: " + what)


def allow_permission_prompt():
    node = find(rid="com.android.permissioncontroller:id/permission_allow_button", timeout=15)
    tap(node)


LINK_WORDS = ("연결됨", "연결 안 됨", "확인 중")


def tabs():
    """The PC tabs: clickable nodes whose own texts are a PC name followed by its link state; "text" becomes that pair."""
    found = []
    for n in nodes():
        # A selected Compose tab drops its click action, so it is recognised by its selected state instead.
        if (n["clickable"] or n["selected"]) and any(n["all"].endswith(" " + word) for word in LINK_WORDS):
            found.append(dict(n, text=n["all"]))
    return found


def tab(name):
    found = [n for n in tabs() if n["text"].startswith(name + " ")]
    if not found:
        fail(f"no tab for {name!r}; tabs: {[n['text'] for n in tabs()]}")
    return found[0]


def count(word):
    return sum(t.count(word) for t in texts())


# ---- Scenario ----

def run(out, avd, skip_build):
    if skip_build:
        v1 = out / "apk/remote-current.apk"
        v2 = out / "apk/remote-next.apk"
        code = int(re.search(r"versionCode=(\d+)", (ANDROID / "version.properties").read_text()).group(1))
    else:
        v1, v2, code = build(out)
    name = re.search(r"versionName=(\S+)", (ANDROID / "version.properties").read_text()).group(1)

    updates = Path(tempfile.mkdtemp(prefix="remote-updates-"))
    shutil.copy2(v2, updates / "CodexMeterRemote.apk")
    v2_hash = hashlib.sha256(v2.read_bytes()).hexdigest()
    server = UpdateServer(updates)
    server.publish(code, name, hashlib.sha256(v1.read_bytes()).hexdigest())

    # The desktop is a v2 meter (signed requests); the laptop stays a legacy meter that only speaks v1.
    desktop = StubMeter("deskTop0001", "데스크톱", 43131, "tokenDesktop0000000001", v2=True)
    laptop = StubMeter("lapTop00001", "노트북", 43132, "tokenLaptop00000000001")
    meters = [desktop, laptop]
    adb_was_running = os.name == "nt" and b"adb.exe" in subprocess.run(
        ["tasklist", "/FI", "IMAGENAME eq adb.exe"], capture_output=True).stdout
    emulator = emulator_log = None
    try:
        emulator, emulator_log = boot(avd, out)
        adb("uninstall", PACKAGE, check=False)
        adb("install", str(v1))
        expect(PACKAGE in shell(f"pm list packages {PACKAGE}"), "debug APK installed")

        # A · first run
        shell(f"am start -W -n {MAIN}")
        find("아직 등록한 PC가 없습니다", timeout=60)  # a cold first boot can still be busy for a while
        find("QR 찍어서 PC 추가")
        screenshot(out, "A-first-run")

        # Pair the desktop through the deep link; Android 17 asks for nearby devices first.
        desktop.start()
        deep_link(desktop.link())
        allow_permission_prompt()
        expect("granted=true" in shell(f"dumpsys package {PACKAGE} | grep ACCESS_LOCAL_NETWORK"), "nearby devices (ACCESS_LOCAL_NETWORK) granted through the prompt")
        find("데스크톱")
        find("연결됨")
        expect(desktop.count("GET", "status") >= 1, "the app read GET /status with X-Codex-Remote: 1 and took the meter's name")

        # The laptop is paired while its meter is off: placeholder name, unreachable, buttons disabled.
        deep_link(laptop.link())
        find("새 PC를 등록했습니다.")
        find("PC에 연결할 수 없습니다.", timeout=20)
        expect("연결 안 됨" in tab("PC")["text"], "an unreachable new PC shows the placeholder name 'PC' and 연결 안 됨")
        expect(count("연결되면 누를 수 있습니다") == 2, "both buttons are disabled for the unreachable PC")
        find("다시 확인")
        expect("QR 다시 찍기" not in texts(), "an unreachable PC is not told to re-scan the QR code")
        screenshot(out, "D-unreachable-new-pc")

        laptop.start()
        find("노트북", timeout=20)
        find("연결 안 됨", gone=True, timeout=20)
        expect([n["text"].startswith(("데스크톱", "노트북")) and "연결됨" in n["text"] for n in tabs()] == [True, True],
               "the laptop's name arrives with its first status answer and both PCs are connected")

        # B · main screen with the desktop selected
        tap(tab("데스크톱"))
        time.sleep(1)
        expect(tab("데스크톱")["selected"], "tapping a tab selects that PC")
        screenshot(out, "B-main")

        # C · hold screen off: the gauge fills, then the request goes out
        off = find(desc="화면 끄기", exact=True)
        hold(off, 2.0, out, "C-holding", shot_after=0.3)
        find("데스크톱 화면을 껐습니다.")
        expect(desktop.count("POST", "screen-off") == 1, "holding 화면 끄기 past 0.6 s sent POST /screen-off once")
        expect(("POST", "screen-off") in desktop.signed_requests and ("GET", "status") in desktop.signed_requests,
               "the v2 desktop was asked through signed /s/<pcId>/ requests (valid HMAC, time and nonce) once its status said api 2")
        screenshot(out, "C-done")

        # The screen button toggles in place: 화면 켜기 sends screen-on and turns back into 화면 끄기.
        find(desc="화면 켜기", exact=True, timeout=3)
        expect("화면 끄기" not in texts(), "after the screen went off the same slot shows 화면 켜기 at once, and only two buttons")
        time.sleep(5)
        expect("화면 켜기" in texts(), "the next status poll (screen \"off\") keeps 화면 켜기")
        hold(find(desc="화면 켜기", exact=True), 2.0)
        find("데스크톱 화면을 켰습니다.")
        expect(("POST", "screen-on") in desktop.signed_requests and desktop.screen == "on", "holding 화면 켜기 sent the signed POST /screen-on")
        find(desc="화면 끄기", exact=True, timeout=3)
        # Windows turning the screen off by itself shows up through the status field.
        desktop.screen = "off"
        find(desc="화면 켜기", exact=True, timeout=12)
        desktop.screen = "on"
        find(desc="화면 끄기", exact=True, timeout=12)
        log("ok: the left button follows the status field screen")

        # A 화면 끄기 still on its way over a slow link while the row is swiped to the second page brings the row back once it ends.
        desktop.delay = 5
        off = find(desc="화면 끄기", exact=True)
        hold(off, 1.0)
        swipe_pages(off)
        find(desc="다시 시작", exact=True, timeout=4)
        expect("데스크톱 화면을 껐습니다." not in texts(), "the second page is shown while 화면 끄기 is still waiting for its answer")
        find("데스크톱 화면을 껐습니다.", timeout=15)
        find(desc="화면 켜기", exact=True, timeout=5)
        expect(not power_page_shown(), "once the slow 화면 끄기 finished, the row came back from the second page to the first")
        desktop.delay = 0
        hold(find(desc="화면 켜기", exact=True), 2.0)
        find("데스크톱 화면을 켰습니다.")
        find(desc="화면 끄기", exact=True, timeout=5)

        # A short press drains the gauge and sends nothing.
        # One swipe in place keeps DOWN→UP at 0.25 s; separate `input` calls each take about a second to start.
        sleep_button = find(desc="절전", exact=True)
        long_press(sleep_button, 250)
        time.sleep(2.5)
        expect(desktop.count("POST", "sleep") == 0, "a 0.25 s press on 절전 sent nothing")

        # A sideways swipe shows 다시 시작 and 컴 종료 in the slots of 화면 끄기 and 절전; the swipe itself sends nothing.
        # Both slots are read together right before the swipe: the message line above can change their height meanwhile.
        first = {n["desc"]: n["center"] for n in nodes() if n["desc"] in ("화면 끄기", "절전")}
        off = find(desc="화면 끄기", exact=True)
        posts = len([r for r in desktop.requests if r[0] == "POST"])
        swipe_pages(off)
        find(desc="다시 시작", exact=True, timeout=5)
        second = {n["desc"]: n["center"] for n in nodes() if n["desc"] in ("다시 시작", "컴 종료", "화면 끄기", "절전")}
        expect(second == {"다시 시작": first.get("화면 끄기"), "컴 종료": first.get("절전")},
               f"the second page holds 다시 시작 and 컴 종료 exactly where 화면 끄기 and 절전 were ({first} -> {second})")
        expect(len([r for r in desktop.requests if r[0] == "POST"]) == posts, "the swipe that started on 화면 끄기 sent nothing")
        screenshot(out, "C-power-page")
        shell("input keyevent KEYCODE_HOME")
        time.sleep(1)
        shell(f"am start -W -n {MAIN}")
        find(desc="화면 끄기", exact=True, timeout=5)
        expect(not power_page_shown(), "coming back to the app shows the first page again")

        # A v2 meter older than the two actions answers 404: the app asks for a meter update and goes back to the first page.
        desktop.power = False
        swipe_pages(find(desc="화면 끄기", exact=True))
        hold(find(desc="다시 시작", exact=True, timeout=5), 2.0)
        find("데스크톱의 미터기가 다시 시작·컴 종료를 모르는 이전 버전입니다.")
        expect(("POST", "restart") not in desktop.requests and any(s[2] == "restart" and s[3] == 404 for s in desktop.served),
               "the older meter's 404 for restart became the meter update message")
        find(desc="화면 끄기", exact=True, timeout=5)
        expect(not power_page_shown(), "after the refused 다시 시작 the row is back on the first page")
        desktop.power = True

        # A current meter gets the signed POST /shutdown. The PC the app shut down shows one 켜기 instead of the two pages
        # until it answers again; one that keeps running (unsaved work) is connected again after the 60 s shutdown settle.
        desktop.mac, desktop.wake = "AA:BB:CC:DD:EE:01", "ready"
        time.sleep(5)  # a status poll stores the MAC and wake "ready"
        swipe_pages(find(desc="화면 끄기", exact=True))
        hold(find(desc="컴 종료", exact=True, timeout=5), 2.0)
        find("데스크톱이 종료됩니다.")
        expect(("POST", "shutdown") in desktop.signed_requests and desktop.count("POST", "restart") == 0, "holding 컴 종료 sent the signed POST /shutdown only")
        power_on = find(desc="켜기", exact=True, timeout=5)
        expect(not any(n["desc"] in ROW_BUTTONS for n in nodes()), "after 컴 종료 only 켜기 is shown: no 화면 끄기, 절전, 다시 시작, 컴 종료 or 절전 해제")
        find("데스크톱이 꺼져 있습니다. '켜기'를 꾹 누르면 켤 수 있습니다.", timeout=5)
        shown = " ".join(texts())
        expect("다시 켜려면 '켜기'를 꾹 누르세요." in shown and "절전 중" not in shown,
               "the result line and the notice say the desktop is off and how to turn it on")
        posts = len([r for r in desktop.requests if r[0] == "POST"])
        swipe_pages(power_on)
        time.sleep(1)
        expect([n["desc"] for n in nodes() if n["desc"] in ROW_BUTTONS + ("켜기",)] == ["켜기"]
               and len([r for r in desktop.requests if r[0] == "POST"]) == posts and not any("켜는 중" in t for t in texts()),
               "a swipe on 켜기 shows no second page and starts nothing")
        screenshot(out, "C-shut-down")
        wait_until(lambda: "연결됨" in tab("데스크톱")["text"], "the desktop that kept running is connected again after the shutdown settle", timeout=90)
        find(desc="화면 끄기", exact=True, timeout=5)
        expect(not power_page_shown() and not any(n["desc"] == "켜기" for n in nodes()),
               "with the desktop answering again the two-page row is back on its first page")

        # While a wake runs, a sideways swipe on the waking slot changes pages and does not cancel it; the row comes back when it ends.
        # The desktop goes away without a 컴 종료 from the app, so its right slot is 절전 해제.
        desktop.stop()
        hold(find(desc="절전 해제", exact=True, timeout=20), 2.0)
        waking_slot = find(desc="절전 해제", exact=True)
        wait_until(lambda: any("눌러서 취소" in t for t in texts()), "the desktop's wake is running", timeout=10)
        swipe_pages(waking_slot)
        find(desc="다시 시작", exact=True, timeout=5)
        shown = " ".join(texts())
        expect("데스크톱을 깨우는 중입니다." in shown and "깨우기를 취소했습니다." not in shown,
               "a sideways swipe that started on the waking slot showed the second page and did not cancel the wake")
        desktop.start()
        find("데스크톱이 깨어났습니다.", timeout=30)
        find(desc="화면 끄기", exact=True, timeout=5)
        expect(not power_page_shown(), "when the wake ended the row came back from the second page to the first")

        # Sleep on the laptop; a v1 meter is never sent 다시 시작 / 컴 종료, the app asks for a meter update at once.
        tap(tab("노트북"))
        time.sleep(1)
        swipe_pages(find(desc="화면 끄기", exact=True))
        hold(find(desc="컴 종료", exact=True, timeout=5), 2.0)
        find("노트북의 미터기가 다시 시작·컴 종료를 모르는 이전 버전입니다.")
        expect(not any(s[2] in ("restart", "shutdown") for s in laptop.served), "the v1 laptop was not sent 컴 종료")
        find(desc="화면 끄기", exact=True, timeout=5)
        hold(find(desc="절전", exact=True), 2.0)
        find("노트북이 절전에 들어갑니다.")
        expect(laptop.count("POST", "sleep") == 1 and desktop.count("POST", "sleep") == 0, "절전 went to the selected PC only")
        expect(not laptop.signed_requests, "the legacy laptop (status without api) was only asked with v1 requests")

        # D · the laptop goes away (asleep)
        laptop.stop()
        find("노트북에 연결할 수 없습니다.", timeout=20)
        expect("연결 안 됨" in tab("노트북")["text"] and "연결됨" in tab("데스크톱")["text"], "only the laptop tab shows 연결 안 됨")
        expect(count("연결되면 누를 수 있습니다") == 2, "its buttons are disabled")
        screenshot(out, "D-unreachable")
        # Tap right after the meter is back, before the next 4 s poll can reconnect it by itself.
        recheck = find("다시 확인")
        laptop.start()
        polled = laptop.count("GET", "status")
        tap(recheck)
        find("노트북에 연결할 수 없습니다.", gone=True, timeout=10)
        expect(laptop.count("GET", "status") > polled, "다시 확인 reconnects once the PC is back")

        # A renewed link answers 404 until the QR code is scanned again; same id updates, no duplicate.
        tap(tab("데스크톱"))
        desktop.stop()
        desktop.token = "tokenRenewed0000000002"
        desktop.start()
        find("연결 정보가 바뀌었습니다", timeout=20)
        screenshot(out, "D-link-renewed")
        deep_link(desktop.link())
        find("이미 등록된 PC라 주소만 고쳤습니다.")
        find("연결 정보가 바뀌었습니다", gone=True, timeout=15)
        wait_until(lambda: len(tabs()) == 2 and "연결됨" in tab("데스크톱")["text"],
                   "re-scanning the same PC id updated it to the new link instead of adding a second tab",
                   lambda: f"desktop stub answers: {desktop.served[-8:]}")

        # E · PC 관리
        tap(find(desc="PC 관리", exact=True))
        find(f"버전 {name}")
        find("확인 중", gone=True, timeout=20)
        if "업데이트를 확인하지 못했습니다" in texts():
            # The check at start ran before nearby devices access was allowed, and the stub release is on a
            # private address (10.0.2.2); the real one is on github.com. 업데이트 확인 must then succeed.
            causes = [line for line in adb("logcat", "-d", "-s", "CodexRemote:W").splitlines() if "Exception" in line or "manifest" in line]
            log("note: the start-up update check failed: " + (causes[1] if len(causes) > 1 else "".join(causes))[:220])
            tap(find("업데이트 확인", exact=True))
        find("최신 버전입니다", timeout=20)
        find(f"{HOST_FROM_EMULATOR} · 연결됨")
        screenshot(out, "E-manage")

        # Rename the laptop; the meter's own name must not come back.
        rename_buttons = [n for n in nodes() if n["text"] == "이름 바꾸기"]
        tap(rename_buttons[1])
        field = find(cls="android.widget.EditText", timeout=10)
        tap(field)
        shell("input keyevent KEYCODE_MOVE_END")
        for _ in range(6):
            shell("input keyevent KEYCODE_DEL")
        shell("input text Study")
        tap(find("저장", exact=True))
        find("Study")
        time.sleep(9)
        expect("Study" in texts() and "노트북" not in texts(), "the user's name survived two status polls that report '노트북'")

        # Reorder and delete through the long-press menu.
        long_press(find("Study", exact=True))
        tap(find("위로 옮기기"))
        time.sleep(1)
        order = [t for t in texts() if t in ("Study", "데스크톱")]
        expect(order == ["Study", "데스크톱"], "위로 옮기기 moved Study to the top")
        third = StubMeter("thirdPc0001", "서재", 43139, "tokenThird000000000001")
        deep_link(third.link())
        find("새 PC를 등록했습니다.")
        long_press(find("PC", exact=True))
        tap(find("삭제", exact=True))
        find("목록에서 지울까요?")
        tap(find("삭제", exact=True))
        find("PC", exact=True, gone=True)
        expect([t for t in texts() if t in ("Study", "데스크톱", "PC")] == ["Study", "데스크톱"], "삭제 removed the third PC and kept the others")

        # F · an update is offered; first a download whose hash does not match must never reach the installer.
        server.publish(code + 1, "1.1.3", "0" * 64)
        tap(find("업데이트 확인"))
        find("새 버전 1.1.3이 나왔습니다", timeout=20)
        shell("input keyevent KEYCODE_BACK")
        find("새 버전 1.1.3이 나왔습니다.")
        tap(tab("데스크톱"))
        time.sleep(1)
        screenshot(out, "F-update")
        tap(find("업데이트", exact=True))
        find("설치하지 않았습니다", timeout=60)
        expect("SHA-256 does not match" in adb("logcat", "-d", "-s", "CodexRemote:W"), "the APK downloaded fully and was rejected for its SHA-256")
        expect(PACKAGE in shell("dumpsys window | grep mCurrentFocus"), "a mismatched SHA-256 left the app in front; no installer was opened")
        screenshot(out, "F-update-rejected")

        server.publish(code + 1, "1.1.3", v2_hash)
        shell(f"appops set {PACKAGE} REQUEST_INSTALL_PACKAGES allow")
        # The installer's dialog only pauses the app (resume without start): the row must still come back to the first page.
        swipe_pages(find(desc="화면 끄기", exact=True))
        find(desc="다시 시작", exact=True, timeout=5)
        tap(find("다시 시도", exact=True))
        find(rid="android:id/button1", timeout=60)
        state = activity_state()
        expect(state == "PAUSED", f"under the installer dialog the app is paused, not stopped (state {state})")
        shell("input keyevent KEYCODE_BACK")
        find(desc="화면 끄기", exact=True, timeout=10)
        expect(not power_page_shown(), "back from the installer dialog (resume without start) the row is on the first page")
        tap(find("설치", exact=True))
        confirm = find(rid="android:id/button1", timeout=60)
        expect("packageinstaller" in confirm["package"], "the verified APK opened the system installer")
        screenshot(out, "F-installer")
        tap(confirm)
        deadline = time.time() + 90
        while f"versionCode={code + 1}" not in shell(f"dumpsys package {PACKAGE} | grep versionCode"):
            if time.time() > deadline:
                raise CheckFailed("the update did not install")
            time.sleep(2)
        log(f"ok: versionCode {code + 1} installed over {code} by the in-app update")

        # The remembered PC and the list survive the update and a restart.
        shell(f"am force-stop {PACKAGE}")
        shell(f"am start -W -n {MAIN}")
        find("Study")
        find("데스크톱")
        expect(tab("데스크톱")["selected"], "the last selected PC (데스크톱) is selected again after the update and restart")
        tap(tab("Study"))
        time.sleep(1)
        shell(f"am force-stop {PACKAGE}")
        shell(f"am start -W -n {MAIN}")
        find("Study")
        expect(tab("Study")["selected"], "the last selected PC (Study) is remembered across restarts")
        # G · outside the home network and waking a sleeping PC (v2): a PC with a MAC, an outside port and a wake port.
        # The stub's outside address is the same host (10.0.2.2) on another port, so "outside" means the home port is gone.
        pc = StubMeter("wakePc00001", "서버", 43133, "tokenWake0000000000001", v2=True,
                       mac="AA:BB:CC:DD:EE:FF", public_port=43143, wake_port=43144, wake_delay=15, wake="ready")
        meters.append(pc)
        pc.start()
        deep_link(pc.link())
        wait_until(lambda: any(t["text"].startswith("서버 ") and "연결됨" in t["text"] for t in tabs()),
                   "the PC with a MAC is paired and connected", lambda: f"stub answers: {pc.served[-8:]}", timeout=30)
        wait_until(lambda: ("GET", "status") in pc.signed_requests,
                   "after the v1 status that said api 2, the app signs its status requests", lambda: f"stub answers: {pc.served[-8:]}")

        # A status answer without "api" must not make the app fall back to v1: that would send the token in clear.
        legacy_before = pc.v1_requests
        signed_before = len(pc.signed_requests)
        pc.omit_api = True
        wait_until(lambda: len(pc.signed_requests) >= signed_before + 2, "the app kept polling with signed requests",
                   lambda: f"stub answers: {pc.served[-8:]}", timeout=20)
        expect(pc.v1_requests == legacy_before and "연결됨" in tab("서버")["text"],
               "a status without api did not lower the stored api: no /r/<token>/ request was sent")
        pc.omit_api = False

        # Outside, someone else's device answers 404 at the home address: the app moves on to the outside address
        # from the status answer and acts through it, without taking the 404 for a renewed link.
        pc.stop_lan()
        foreign = ForeignDevice(pc.port)
        meters.append(foreign)
        outside = pc.hits.get(pc.public_port, 0)
        wait_until(lambda: pc.hits.get(pc.public_port, 0) > outside and "연결됨" in tab("서버")["text"],
                   "with a foreign 404 at the home address the app reached the PC through publicHost:publicPort",
                   lambda: f"stub answers: {pc.served[-8:]}")
        expect(foreign.hits > 0 and "연결 정보가 바뀌었습니다" not in " ".join(texts()) and "QR 다시 찍기" not in texts(),
               "the foreign 404 at the home address did not show the renewed-link notice")
        hold(find(desc="화면 끄기", exact=True), 2.0)
        find("서버 화면을 껐습니다.")
        expect(pc.count("POST", "screen-off") == 1, "화면 끄기 reached the PC through the outside address")

        # The meter's startup gap reports no outside address; through the outside address that must not make the app forget it.
        # It stays hidden through the wake below, so the magic packet to the wake port also proves the stored values survived.
        pc.hide_public = True
        outside = pc.hits.get(pc.public_port, 0)
        wait_until(lambda: pc.hits.get(pc.public_port, 0) >= outside + 2 and "연결됨" in tab("서버")["text"],
                   "an empty outside address reported through the outside address did not make the app forget it",
                   lambda: f"stub answers: {pc.served[-8:]}", timeout=25)

        # A clock more than 300 s off is a clear message, not 연결 안 됨 without a reason.
        pc.clock_offset = 1000
        find("시계가 5분 넘게 차이 나서", timeout=20)
        screenshot(out, "G-clock")
        pc.clock_offset = 0
        find("시계가 5분 넘게 차이 나서", gone=True, timeout=20)

        # 절전 puts the PC to sleep (then nothing answers) and the same slot turns into 절전 해제 at once.
        hold(find(desc="절전", exact=True), 2.0)
        find("서버가 절전에 들어갑니다.")
        expect(pc.count("POST", "sleep") == 1, "절전 reached the PC through the outside address")
        find(desc="절전 해제", exact=True, timeout=3)
        pc.stop(udp=False)
        log("ok: after the sleep the right button is 절전 해제 at once")
        find("서버가 절전 중이거나 꺼져 있습니다.", timeout=5)
        expect(len([n for n in nodes() if n["desc"] in ("화면 끄기", "화면 켜기", "절전", "절전 해제")]) == 2,
               "there are still exactly two big buttons")
        expect(count("연결되면 누를 수 있습니다") == 1, "only 화면 끄기 is disabled; 절전 해제 can be held")
        time.sleep(9)  # two polls: the foreign 404 at home and the silent outside address
        shown = " ".join(texts())
        expect("서버가 절전 중이거나 꺼져 있습니다." in shown and "연결 정보가 바뀌었습니다" not in shown and "QR 다시 찍기" not in shown,
               "a sleeping PC with a MAC is shown as asleep or off, without QR advice")
        screenshot(out, "G-wake")

        # While waking, one tap on the slot cancels: the status checks stop at once and the slot is 절전 해제 again.
        pc.wakeable = False
        started = time.time()
        hold(find(desc="절전 해제", exact=True), 2.0)
        wait_until(lambda: any(re.fullmatch(r"깨우는 중… [1-9]\d*초 · 눌러서 취소", t) for t in texts()),
                   "the waking slot counts the seconds and offers 눌러서 취소", lambda: f"texts: {texts()}", timeout=10)
        screenshot(out, "G-cancel")
        tap(find(desc="절전 해제", exact=True))
        tapped = time.time()
        find("깨우기를 취소했습니다.", timeout=5)
        find("꾹 누르기", timeout=5)
        expect(not any("눌러서 취소" in t for t in texts()), "after the tap the slot is an idle 절전 해제 again")
        time.sleep(12)
        during = [b - a for a, b in zip(foreign.times, foreign.times[1:]) if started <= a and b <= tapped]
        after = [t for t in foreign.times if t > tapped + 1.5]
        after_gaps = [b - a for a, b in zip(after, after[1:])]
        expect(during and min(during) < 3 and after_gaps and min(after_gaps) >= 3,
               f"the wake's 2 s status checks stopped with the tap; only the 4 s poll is left "
               f"(gaps while waking {[round(g, 1) for g in during]}, after {[round(g, 1) for g in after_gaps]})")
        expect(pc.magic_packets == 0 and not pc.woke, "the cancelled wake woke nothing")
        pc.wakeable = True

        # Its LAN card wakes it on the magic packet sent to the outside wake port; the foreign 404 must not end the wait.
        hold(find(desc="절전 해제", exact=True), 2.0, out, "G-waking", shot_after=0.3)
        wait_until(lambda: any(re.fullmatch(r"깨우는 중… [1-9]\d*초 · 눌러서 취소", t) for t in texts()),
                   "the 절전 해제 slot counts the wake's seconds", lambda: f"texts: {texts()}", timeout=10)
        wait_until(lambda: pc.magic_packets >= 1, "the magic packet (0xFF x6 + MAC x16) reached the wake port", lambda: f"bad packets: {pc.bad_packets}")
        expect(pc.bad_packets == 0, "every datagram the PC saw was a well-formed magic packet")
        screenshot(out, "G-waiting")
        expect(not pc.woke and "깨어났습니다" not in " ".join(texts()) and "연결 정보가 바뀌었습니다" not in " ".join(texts()),
               "before the PC came back, the foreign 404 neither ended the wake nor showed the renewed-link notice")
        find("서버가 깨어났습니다.", timeout=90)
        expect(pc.woke and ("POST", "wake") in pc.signed_requests, "once the PC answered, the app sent the signed POST /wake")
        find(desc="절전", exact=True, timeout=3)
        screenshot(out, "G-woke")

        # 컴 종료 leaves only 켜기. Holding it sends the magic packet again and again while the PC is silent (one still shutting
        # down misses the first ones); answers inside the 60 s settle do not end it, and once the PC answers after it the two
        # pages are back. Its screen is still off from the 화면 끄기 above, so the row is swiped on 절전.
        swipe_pages(find(desc="절전", exact=True))
        hold(find(desc="컴 종료", exact=True, timeout=5), 2.0)
        find("서버가 종료됩니다.")
        shut_at = time.time()
        expect(pc.count("POST", "shutdown") == 1, "컴 종료 reached the PC through the outside address")
        pc.stop(udp=False)
        pc.screen = "on"  # a PC that powers on again starts with its screen on
        find(desc="켜기", exact=True, timeout=5)
        find("서버가 꺼져 있습니다. '켜기'를 꾹 누르면 켤 수 있습니다.", timeout=10)
        expect(not any(n["desc"] in ROW_BUTTONS for n in nodes()) and "절전 중" not in " ".join(texts()),
               "the shut-down PC shows only 켜기 and is called off, not asleep")
        pc.magic_packets, pc.woke = 0, False
        hold(find(desc="켜기", exact=True), 2.0, out, "G-powering-on", shot_after=0.3)
        wait_until(lambda: any(re.fullmatch(r"켜는 중… [1-9]\d*초 · 눌러서 취소", t) for t in texts()),
                   "the 켜기 slot counts the seconds and offers 눌러서 취소", lambda: f"texts: {texts()}", timeout=10)
        expect("서버를 켜는 중입니다." in " ".join(texts()), "the result line says 켜는 중")
        wait_until(lambda: pc.magic_packets >= 5, "magic packets keep arriving after the first three",
                   lambda: f"packets {pc.magic_packets}, bad {pc.bad_packets}", timeout=15)
        expect(not pc.woke and pc.bad_packets == 0, "the packets after the first three came while the PC was still silent")
        wait_until(lambda: pc.woke, "the PC came back on the magic packet", timeout=30)
        answered = len(pc.served)
        wait_until(lambda: any(s[2] == "status" and s[3] == 200 for s in pc.served[answered:]), "the PC answers its status again")
        shown = " ".join(texts())
        expect(time.time() - shut_at < 55 and "켜졌습니다" not in shown and "눌러서 취소" in shown,
               "an answer inside the 60 s settle after 컴 종료 did not end the wait")
        find("서버가 켜졌습니다.", timeout=60)
        expect(time.time() - shut_at >= 50 and pc.count("POST", "wake") >= 2, "the first answer after the settle ended the wait, and the app sent POST /wake")
        packets = pc.magic_packets
        find(desc="화면 끄기", exact=True, timeout=5)
        expect(any(n["desc"] == "절전" for n in nodes()) and not power_page_shown()
               and not any(n["desc"] in ("켜기", "절전 해제") for n in nodes()) and "깨어났습니다" not in " ".join(texts()),
               "once the PC answered, the two-page row is back on its first page")
        screenshot(out, "G-powered-on")
        time.sleep(4)
        expect(pc.magic_packets == packets, "no magic packet after the PC answered")

        # A PC on Wi-Fi (wake "wireless") cannot be woken by a magic packet even though its MAC is known:
        # after the sleep the right slot stays 절전, disabled, with the Wi-Fi text.
        wifi = StubMeter("wifiPc00001", "무선", 43134, "tokenWifi0000000000001", v2=True, mac="11:22:33:44:55:66", wake="wireless")
        meters.append(wifi)
        wifi.start()
        deep_link(wifi.link())
        # Its tab is scrolled out of view (four PCs), so the enabled buttons tell that the selected PC is connected.
        wait_until(lambda: count("꾹 누르기") == 2 and ("GET", "status") in wifi.signed_requests,
                   "the Wi-Fi PC is paired and connected", lambda: f"stub answers: {wifi.served[-12:]}", timeout=30)
        hold(find(desc="절전", exact=True), 2.0)
        find("무선이 절전에 들어갑니다. 다시 켜려면 PC에서 키보드나 전원 버튼을 눌러 깨우세요.")
        wifi.stop()
        find("와이파이로 연결된 PC는 폰으로 깨울 수 없습니다. PC에서 키보드나 전원 버튼을 눌러 깨워 주세요.", timeout=10)
        time.sleep(9)  # two polls
        expect([n["desc"] for n in nodes() if n["desc"] in ("화면 끄기", "화면 켜기", "절전", "절전 해제")] == ["화면 끄기", "절전"]
               and count("연결되면 누를 수 있습니다") == 2 and "와이파이로 연결된 PC는 폰으로 깨울 수 없습니다" in " ".join(texts()),
               "the sleeping Wi-Fi PC keeps 절전 (disabled) in the right slot and the Wi-Fi text, with no 절전 해제")
        screenshot(out, "G-wireless")
        log("ALL CHECKS PASSED")
    finally:
        for meter in meters:
            meter.stop()
        server.stop()
        shutil.rmtree(updates, ignore_errors=True)
        if emulator:
            subprocess.run([ADB, "-s", SERIAL, "emu", "kill"], capture_output=True)
            try:
                emulator.wait(timeout=60)
            except subprocess.TimeoutExpired:
                emulator.kill()
            emulator_log.close()
            log("emulator stopped")
        if not adb_was_running:
            subprocess.run([ADB, "kill-server"], capture_output=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--avd", default="codexremote-api37")
    parser.add_argument("--out", default=str(ANDROID.parent / "work" / "phone-app"))
    parser.add_argument("--skip-build", action="store_true", help="reuse <out>/apk from the previous run")
    args = parser.parse_args()
    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    global FAILURE_SHOTS
    FAILURE_SHOTS = out
    try:
        run(out, args.avd, args.skip_build)
    except CheckFailed as failure:
        log(f"FAILED: {failure}")
        sys.exit(1)


if __name__ == "__main__":
    main()
