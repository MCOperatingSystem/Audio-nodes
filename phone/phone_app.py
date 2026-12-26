# SPDX-License-Identifier: GPL-3.0-or-later
"""Audio Nodes on a phone: hands what the screens want to the engine (engine/, the computer version's own nodes
as a C library) and keeps the layouts and recordings."""

import ctypes
import json
import os
import re
import shutil
import threading
import time

import phone

HERE = os.path.dirname(os.path.abspath(__file__))
SOUND = (".wav", ".mp3", ".m4a", ".flac", ".ogg", ".opus", ".aac")
VIDEO = (".mp4", ".mkv")
_lock = threading.Lock()
_engine = None
_running = False
root = lambda *p: os.path.join(phone.files, *p)


def _start():
    """The engine, ready."""
    global _engine
    with _lock:
        if _engine:
            return _engine
        name = "libaudionodes.so"
        if phone.android():
            lib = ctypes.CDLL(name)
        else:
            here = os.path.join(HERE, "engine", "out", "here")
            ctypes.CDLL(os.path.join(here, "libSkiaSharp.so"), ctypes.RTLD_GLOBAL)
            lib = ctypes.CDLL(os.path.join(here, "audionodes.so"))
        lib.an_start.argtypes = [ctypes.c_char_p, ctypes.c_char_p]
        lib.an_start.restype = None
        lib.an_call.argtypes = [ctypes.c_char_p]
        lib.an_call.restype = ctypes.c_void_p
        lib.an_free.argtypes = [ctypes.c_void_p]
        lib.an_free.restype = None
        lib.an_picture.argtypes = [ctypes.c_int, ctypes.c_int, ctypes.POINTER(ctypes.c_int)]
        lib.an_picture.restype = ctypes.c_void_p
        # the engine starts ffmpeg by its name; Android only runs it as lib…so from the app's own folder
        tools = root("tools")
        os.makedirs(tools, exist_ok=True)
        for tool in ("ffmpeg", "ffprobe"):
            link = os.path.join(tools, tool)
            if os.path.lexists(link):
                os.remove(link)
            os.symlink(phone.program(tool), link)
        os.makedirs(root("layouts"), exist_ok=True)
        lib.an_start(phone.files.encode(), tools.encode())
        _engine = lib
        return lib


def _ask(what, **more):
    lib = _start()
    p = lib.an_call(json.dumps({"do": what, **more}).encode())
    try:
        answer = json.loads(ctypes.string_at(p).decode())
    finally:
        lib.an_free(p)
    if isinstance(answer, dict) and "error" in answer:
        if answer["said"]:
            raise phone.Problem(answer["error"])
        raise RuntimeError(answer["error"])
    return answer


def engine(what, more=None):
    """Everything the engine can do by itself: see engine/Api.cs."""
    if what == "options":
        _devices()
    return _ask(what, **(more or {}))


def live():
    return _ask("live")


NAMES = {1: "Phone call speaker", 2: "Phone speaker", 3: "Headset", 4: "Headphones", 8: "Bluetooth", 9: "HDMI", 11: "USB sound", 12: "USB sound",
         22: "USB headset", 23: "Hearing aid", 26: "Bluetooth headset", 27: "Bluetooth speaker"}


def _devices():
    """Tells the engine which microphones and speakers there are right now."""
    context = phone.android()
    if not context:
        return
    out, seen = [], {}
    for d in context.getSystemService("audio").getDevices(3):
        kind, sink = d.getType(), bool(d.isSink())
        own = str(d.getProductName() or "")
        if kind == 15 and not sink:
            name = "Phone microphone" + (f" ({d.getAddress()})" if d.getAddress() else "")
        elif kind in NAMES and (sink or kind in (3, 11, 22)):
            name = NAMES[kind] + (f" ({own})" if kind in (8, 11, 12, 22, 26, 27) and own else "")
        else:
            continue
        key = f"{'out' if sink else 'in'}:{name}"
        if key in seen:
            continue
        seen[key] = True
        out.append({"id": d.getId(), "key": key, "name": name, "sink": sink})
    _ask("devices", list=out)


def run(on):
    global _running
    if on:
        # (first the notification: Android wants it up before the microphone opens)
        phone.busy("Your nodes are running")
        time.sleep(0.2 if phone.android() else 0)
        _devices()
    try:
        answer = _ask("run", on=on)
    except Exception:
        phone.busy(None)
        raise
    if not on:
        phone.busy(None)
    _running = on
    return answer


# ---------------------------------------------------------------- pictures of the Preview nodes

def serve(path, query):
    if path.startswith("preview/"):
        lib, n = _start(), ctypes.c_int()
        p = lib.an_picture(int(path.split("/")[1]), int(query.get("size", 480)), ctypes.byref(n))
        if not p:
            return None
        try:
            return "image/jpeg", ctypes.string_at(p, n.value)
        finally:
            lib.an_free(p)
    if path.startswith("recording/"):
        for r in recordings():
            if r["name"] == path.split("/", 1)[1]:
                return r["mime"], r["path"]
    return None


# ---------------------------------------------------------------- recordings

def recordings():
    out = []
    for folder, _, names in os.walk(root("home")):
        for name in names:
            end = os.path.splitext(name)[1].lower()
            if name.startswith(".") or end not in SOUND + VIDEO + (".txt",):
                continue
            path = os.path.join(folder, name)
            s = os.stat(path)
            kind = "video" if end in VIDEO else "text" if end == ".txt" else "sound"
            out.append({"name": name, "path": path, "size": s.st_size, "time": int(s.st_mtime), "kind": kind,
                        # (still being written: the engine adds to it every second)
                        "going": _running and time.time() - s.st_mtime < 3,
                        "seconds": (s.st_size - 80) / 192000 if end == ".wav" else None,
                        "mime": {"video": "video/mp4", "text": "text/plain"}.get(kind) or {".mp3": "audio/mpeg", ".m4a": "audio/mp4"}.get(end, "audio/x-wav")})
    return sorted(out, key=lambda r: -r["time"])


def _recording(name):
    for r in recordings():
        if r["name"] == name:
            return r
    raise phone.Problem("This recording isn't there any more.")


def delete_recording(name):
    os.remove(_recording(name)["path"])
    return recordings()


def rename_recording(name, to):
    r = _recording(name)
    to = _clean(to) + os.path.splitext(name)[1]
    if to != name:
        if os.path.exists(os.path.join(os.path.dirname(r["path"]), to)):
            raise phone.Problem("There is already a recording with that name.")
        os.rename(r["path"], os.path.join(os.path.dirname(r["path"]), to))
    return recordings()


def as_mp3(name):
    """The recording as a small file for sending; made once, kept in the cache."""
    import subprocess
    r = _recording(name)
    folder = os.path.join(phone.cache, "mp3")
    os.makedirs(folder, exist_ok=True)
    out = os.path.join(folder, os.path.splitext(name)[0] + ".mp3")
    if not os.path.exists(out) or os.path.getmtime(out) < os.path.getmtime(r["path"]):
        done = subprocess.run([phone.program("ffmpeg"), "-v", "error", "-nostdin", "-y", "-i", r["path"], "-vn", "-b:a", "192k", out + ".part.mp3"],
                              stdin=subprocess.DEVNULL, capture_output=True, text=True)
        if done.returncode:
            raise phone.Problem("This recording can't be turned into an MP3.")
        os.replace(out + ".part.mp3", out)
    return out


# ---------------------------------------------------------------- layouts

def _clean(name):
    name = re.sub(r'[\\/:*?"<>|\x00-\x1f]+', " ", name or "").strip(" .")[:60]
    if not name:
        raise phone.Problem("Type a name first.")
    return name


def _about(path):
    """What a layout says about itself: its first note."""
    for line in open(path, encoding="utf-8"):
        parts = line.rstrip("\n").split("\t")
        if parts[:1] == ["node"] and len(parts) > 2 and parts[2] == "note":
            note = next((p[5:] for p in parts if p.startswith("Note=")), "")
            return note.replace("\x1e", " ").strip()
    return ""


def layouts():
    starts = os.path.join(phone.data, "starts")
    own = root("layouts")
    os.makedirs(own, exist_ok=True)
    one = lambda folder, f: {"name": re.sub(r"^\d+ ", "", f[:-4]) if folder == starts else f[:-4], "about": _about(os.path.join(folder, f)), "path": os.path.join(folder, f)}
    return {"starts": [one(starts, f) for f in sorted(os.listdir(starts)) if f.endswith(".atm")],
            "own": [one(own, f) for f in sorted(os.listdir(own), key=str.lower) if f.endswith(".atm")]}


def use_layout(path):
    if os.path.getsize(path) > 5_000_000:
        raise phone.Problem("That isn't an Audio Nodes layout.")
    try:
        text = open(path, encoding="utf-8-sig").read()
    except UnicodeDecodeError:
        raise phone.Problem("That isn't an Audio Nodes layout.") from None
    return _ask("use", text=text)


def new_layout():
    return _ask("use", text="")


def save_layout(name):
    with open(root("layouts", _clean(name) + ".atm"), "w", encoding="utf-8") as f:
        f.write(_ask("text"))
    return layouts()


def delete_layout(path):
    if os.path.dirname(os.path.abspath(path)) == os.path.abspath(root("layouts")):
        os.remove(path)
    return layouts()


def take(path, name):
    """Copies a picked file where it stays, for a node that plays or shows it."""
    folder = root("media")
    os.makedirs(folder, exist_ok=True)
    to = os.path.join(folder, re.sub(r"[\t\r\n/]+", " ", name))
    if os.path.abspath(path) != to:
        shutil.copyfile(path, to)
        if path.startswith(phone.cache):
            os.remove(path)
    return to


def tidy_files():
    """Files no layout uses any more."""
    used = _ask("text") + "".join(open(l["path"], encoding="utf-8").read() for l in layouts()["own"])
    folder = root("media")
    for f in os.listdir(folder) if os.path.isdir(folder) else ():
        if f not in used:
            os.remove(os.path.join(folder, f))
