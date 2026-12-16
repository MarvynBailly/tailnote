#!/usr/bin/env python3
"""Tailnote hub: keeps the main copy of the notes vault and syncs it with the apps.

Python 3.10 standard library only. The protocol is in docs/SPEC.md.

    python3 tailnote_hub.py serve [--root DIR] [--state DIR] [--bind ADDR] [--port N] [--token-file F]
    python3 tailnote_hub.py import-keep TAKEOUT.zip [--root DIR] [--state DIR]
"""

import argparse
import datetime as dt
import hashlib
import hmac
import io
import json
import mimetypes
import os
import re
import secrets
import shutil
import sqlite3
import subprocess
import sys
import threading
import time
import unicodedata
import zipfile
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

VERSION = "1.0.0"
PROTOCOL = 1
MAX_BODY = 64 * 1024 * 1024
SCAN_INTERVAL = 10.0
COMMIT_DELAY = 20.0
FORBIDDEN = set('\\/:*?"<>|')
COLORS = {"red", "orange", "yellow", "green", "teal", "blue", "purple", "pink", "gray"}

DEFAULT_ROOT = os.path.expanduser("~/tailnote/notes")
DEFAULT_STATE = os.path.expanduser("~/.local/state/tailnote-hub")


class HubError(Exception):
    def __init__(self, status, code, message, **extra):
        super().__init__(message)
        self.status = status
        self.code = code
        self.message = message
        self.extra = extra


# ---------------------------------------------------------------- paths

def check_path(path):
    """Return the normalized vault path, or raise HubError(400) per SPEC 2.1."""
    if path is None or path == "":
        raise HubError(400, "bad_path", "path is required")
    path = unicodedata.normalize("NFC", path)
    if path.startswith("/") or path.endswith("/"):
        raise HubError(400, "bad_path", "path must not start or end with /")
    for seg in path.split("/"):
        if seg in ("", ".", ".."):
            raise HubError(400, "bad_path", "empty, . or .. segment")
        if len(seg) > 120:
            raise HubError(400, "bad_path", "segment longer than 120 characters")
        if seg.endswith(" ") or seg.endswith("."):
            raise HubError(400, "bad_path", "segment ends with a space or dot")
        for ch in seg:
            if ch in FORBIDDEN or ord(ch) < 32 or ord(ch) == 127:
                raise HubError(400, "bad_path", "forbidden character in %r" % seg)
    if path.split("/")[0] == ".git":
        raise HubError(400, "bad_path", ".git is reserved")
    return path


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def now_iso():
    return dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


# ---------------------------------------------------------------- store

class Store:
    """The vault folder plus the change journal in SQLite."""

    def __init__(self, root, state_dir):
        self.root = os.path.abspath(root)
        self.state_dir = state_dir
        os.makedirs(self.root, exist_ok=True)
        os.makedirs(state_dir, exist_ok=True)
        self.lock = threading.RLock()
        self.changed = threading.Condition(self.lock)
        self.db = sqlite3.connect(os.path.join(state_dir, "hub.db"), check_same_thread=False)
        self.db.executescript(
            "CREATE TABLE IF NOT EXISTS files (path TEXT PRIMARY KEY, hash TEXT, size INTEGER,"
            " mtime REAL, seq INTEGER, deleted INTEGER);"
            "CREATE INDEX IF NOT EXISTS files_seq ON files(seq);"
            "CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT);"
        )
        self.db.commit()
        self.pending_devices = set()
        self.last_write = 0.0
        self.git = Git(self.root)

    # -- journal

    def seq(self):
        row = self.db.execute("SELECT value FROM meta WHERE key='seq'").fetchone()
        return int(row[0]) if row else 0

    def _bump(self):
        n = self.seq() + 1
        self.db.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('seq', ?)", (str(n),))
        return n

    def _row(self, path):
        return self.db.execute(
            "SELECT path, hash, size, mtime, seq, deleted FROM files WHERE path=?", (path,)
        ).fetchone()

    def _live(self, path):
        row = self._row(path)
        return row if row and not row[5] else None

    def _record(self, path, h, size, mtime, deleted):
        n = self._bump()
        self.db.execute(
            "INSERT OR REPLACE INTO files(path, hash, size, mtime, seq, deleted) VALUES(?,?,?,?,?,?)",
            (path, h, size, mtime, n, 1 if deleted else 0),
        )
        return n

    def _touched(self, device):
        self.db.commit()
        if device:
            self.pending_devices.add(device)
        self.last_write = time.time()
        self.changed.notify_all()

    def _case_clash(self, path):
        low = path.lower()
        for (p,) in self.db.execute("SELECT path FROM files WHERE deleted=0 AND lower(path)=?", (low,)):
            if p != path:
                return p
        # A folder on the way may exist with other casing.
        parts = path.split("/")
        for i in range(1, len(parts)):
            prefix = "/".join(parts[:i])
            row = self.db.execute(
                "SELECT path FROM files WHERE deleted=0 AND lower(path) LIKE ? ESCAPE '\\' LIMIT 1",
                (_like_prefix(prefix.lower() + "/"),),
            ).fetchone()
            if row and not row[0].startswith(prefix + "/"):
                return row[0]
        return None

    def abs(self, path):
        return os.path.join(self.root, *path.split("/"))

    # -- operations

    def changes(self, since):
        with self.lock:
            rows = self.db.execute(
                "SELECT path, hash, size, mtime, seq, deleted FROM files WHERE seq > ? ORDER BY seq",
                (since,),
            ).fetchall()
            return self.seq(), [
                {"seq": r[4], "path": r[0], "deleted": bool(r[5]), "hash": None if r[5] else r[1],
                 "size": 0 if r[5] else r[2], "mtime": r[3]}
                for r in rows
            ]

    def wait_for(self, since, timeout):
        deadline = time.time() + timeout
        with self.lock:
            while self.seq() <= since:
                left = deadline - time.time()
                if left <= 0:
                    break
                self.changed.wait(left)

    def read(self, path):
        with self.lock:
            row = self._live(path)
            if not row:
                raise HubError(404, "not_found", "no such file")
            with open(self.abs(path), "rb") as f:
                return f.read(), row[1]

    def put(self, path, data, if_match=None, if_none_match=False, device=None):
        with self.lock:
            row = self._live(path)
            cur = row[1] if row else None
            if if_none_match and cur is not None:
                raise HubError(412, "precondition_failed", "file exists", current_hash=cur)
            if if_match is not None and if_match != cur:
                raise HubError(412, "precondition_failed", "file changed", current_hash=cur)
            if cur is None:
                clash = self._case_clash(path)
                if clash:
                    raise HubError(409, "case_clash", "differs only by case from %s" % clash)
            h = sha256(data)
            if h == cur:
                return {"hash": h, "seq": row[4]}
            full = self.abs(path)
            parent = os.path.dirname(full)
            if os.path.isfile(parent):
                raise HubError(409, "exists", "a parent is a file")
            os.makedirs(parent, exist_ok=True)
            tmp = full + ".tailnote-tmp"
            with open(tmp, "wb") as f:
                f.write(data)
            os.replace(tmp, full)
            st = os.stat(full)
            n = self._record(path, h, st.st_size, st.st_mtime, False)
            self._touched(device)
            return {"hash": h, "seq": n}

    def delete(self, path, if_match=None, device=None):
        with self.lock:
            row = self._live(path)
            if not row:
                raise HubError(404, "not_found", "no such file")
            if if_match is not None and if_match != row[1]:
                raise HubError(412, "precondition_failed", "file changed", current_hash=row[1])
            full = self.abs(path)
            if os.path.exists(full):
                os.remove(full)
            self._prune_dirs(os.path.dirname(full))
            n = self._record(path, None, 0, time.time(), True)
            self._touched(device)
            return {"seq": n}

    def move(self, src, dst, if_match=None, device=None):
        with self.lock:
            row = self._live(src)
            if row:  # a file
                if if_match is not None and if_match != row[1]:
                    raise HubError(412, "precondition_failed", "file changed", current_hash=row[1])
                pairs = [(src, dst)]
            else:
                kids = self.db.execute(
                    "SELECT path FROM files WHERE deleted=0 AND path LIKE ? ESCAPE '\\'",
                    (_like_prefix(src + "/"),),
                ).fetchall()
                if not kids:
                    raise HubError(404, "not_found", "no such file or folder")
                if (dst + "/").startswith(src + "/"):
                    raise HubError(400, "bad_path", "cannot move a folder into itself")
                pairs = [(k, dst + k[len(src):]) for (k,) in kids]
            for _, new in pairs:
                check_path(new)
                if self._live(new) or os.path.exists(self.abs(new)):
                    raise HubError(409, "exists", "%s exists" % new)
                if src.lower() != dst.lower():
                    clash = self._case_clash(new)
                    if clash:
                        raise HubError(409, "case_clash", "differs only by case from %s" % clash)
            n = None
            for old, new in pairs:
                o, d = self.abs(old), self.abs(new)
                os.makedirs(os.path.dirname(d), exist_ok=True)
                os.replace(o, d)
                h = self._row(old)[1]
                self._record(old, None, 0, time.time(), True)
                st = os.stat(d)
                n = self._record(new, h, st.st_size, st.st_mtime, False)
                self._prune_dirs(os.path.dirname(o))
            self._touched(device)
            return {"seq": n}

    def _prune_dirs(self, d):
        while os.path.abspath(d) != self.root and d.startswith(self.root):
            try:
                os.rmdir(d)
            except OSError:
                return
            d = os.path.dirname(d)

    def scan(self):
        """Pick up edits made directly in the vault folder."""
        with self.lock:
            seen = set()
            dirty = False
            for dirpath, dirnames, filenames in os.walk(self.root):
                rel_dir = os.path.relpath(dirpath, self.root)
                if rel_dir == ".":
                    dirnames[:] = [d for d in dirnames if d != ".git"]
                for name in filenames:
                    if name.endswith(".tailnote-tmp"):
                        continue
                    rel = name if rel_dir == "." else rel_dir.replace(os.sep, "/") + "/" + name
                    try:
                        rel = check_path(rel)
                    except HubError:
                        continue  # a name the apps could not use (for example with ':')
                    seen.add(rel)
                    full = os.path.join(dirpath, name)
                    try:
                        st = os.stat(full)
                    except FileNotFoundError:
                        continue
                    row = self._row(rel)
                    if row and not row[5] and row[2] == st.st_size and abs(row[3] - st.st_mtime) < 1e-6:
                        continue
                    with open(full, "rb") as f:
                        h = sha256(f.read())
                    if row and not row[5] and row[1] == h:
                        self.db.execute("UPDATE files SET mtime=? WHERE path=?", (st.st_mtime, rel))
                        continue
                    self._record(rel, h, st.st_size, st.st_mtime, False)
                    dirty = True
            for (p,) in self.db.execute("SELECT path FROM files WHERE deleted=0").fetchall():
                if p not in seen:
                    self._record(p, None, 0, time.time(), True)
                    dirty = True
            self.db.commit()
            if dirty:
                self.pending_devices.add("hub")
                self.last_write = time.time()
                self.changed.notify_all()

    # -- history

    def commit_if_due(self, force=False):
        with self.lock:
            if not self.pending_devices:
                return
            if not force and time.time() - self.last_write < COMMIT_DELAY:
                return
            devices = sorted(self.pending_devices)
            self.pending_devices = set()
        self.git.commit(", ".join(devices))

    def history(self, path, limit):
        return self.git.history(path, limit)

    def read_rev(self, path, rev):
        if not re.fullmatch(r"[0-9a-f]{7,40}", rev or ""):
            raise HubError(400, "bad_rev", "rev must be a commit hash")
        for v in self.git.history(path, 500, internal=True):
            if v["rev"].startswith(rev):
                data = self.git.show(v["rev"], v["_path"])
                if data is None:
                    break
                return data
        data = self.git.show(rev, path)
        if data is None:
            raise HubError(404, "not_found", "no such version")
        return data


def _like_prefix(prefix):
    return prefix.replace("\\", "\\\\").replace("%", "\\%").replace("_", "\\_") + "%"


class Git:
    def __init__(self, root):
        self.root = root
        if not os.path.isdir(os.path.join(root, ".git")):
            self._run("init", "-q")
        self.lock = threading.Lock()

    def _run(self, *args, check=True):
        return subprocess.run(
            ["git", "-c", "core.quotepath=off", "-c", "user.name=tailnote-hub",
             "-c", "user.email=hub@tailnote", *args],
            cwd=self.root, capture_output=True, check=check,
        )

    def commit(self, devices):
        with self.lock:
            self._run("add", "-A")
            if self._run("diff", "--cached", "--quiet", check=False).returncode == 0:
                return
            author = "%s <%s@tailnote>" % (devices, re.sub(r"[^a-z0-9-]", "-", devices.lower()))
            self._run("commit", "-q", "--author", author, "-m", "Edits from " + devices)

    def history(self, path, limit, internal=False):
        res = self._run("log", "--follow", "--name-status", "-n", str(limit),
                        "--format=@@%H%x09%aI%x09%an", "--", path, check=False)
        if res.returncode != 0:
            return []
        out = []
        cur = None
        for line in res.stdout.decode("utf-8", "replace").splitlines():
            if line.startswith("@@"):
                rev, when, who = line[2:].split("\t", 2)
                t = dt.datetime.fromisoformat(when).astimezone(dt.timezone.utc)
                cur = {"rev": rev, "time": t.strftime("%Y-%m-%dT%H:%M:%SZ"), "device": who,
                       "deleted": False, "_path": path}
                out.append(cur)
            elif line.strip() and cur is not None:
                parts = line.split("\t")
                status = parts[0]
                if status.startswith("D"):
                    cur["deleted"] = True
                cur["_path"] = parts[-1]
        if not internal:
            for v in out:
                v.pop("_path", None)
        return out

    def show(self, rev, path):
        res = self._run("show", "%s:%s" % (rev, path), check=False)
        return res.stdout if res.returncode == 0 else None


# ---------------------------------------------------------------- Google Keep import

KEEP_COLORS = {"RED": "red", "ORANGE": "orange", "YELLOW": "yellow", "GREEN": "green",
               "TEAL": "teal", "BLUE": "blue", "CERULEAN": "blue", "PURPLE": "purple",
               "PINK": "pink", "BROWN": "orange", "GRAY": "gray"}


def safe_name(title):
    name = "".join("-" if (c in FORBIDDEN or ord(c) < 32) else c for c in title)
    name = unicodedata.normalize("NFC", name.strip()).rstrip(" .")
    name = name[:110].rstrip(" .")
    return name or "Untitled"


def import_keep(store, zip_bytes, device="google-keep-import"):
    try:
        zf = zipfile.ZipFile(io.BytesIO(zip_bytes))
    except zipfile.BadZipFile:
        raise HubError(400, "bad_zip", "not a zip file")
    names = zf.namelist()
    notes = [n for n in names if n.lower().endswith(".json") and "/keep/" in "/" + n.lower()]
    if not notes:
        raise HubError(400, "no_keep_notes", "no Takeout/Keep/*.json files in the zip")
    by_lower = {n.lower(): n for n in names}
    imported = skipped = 0
    used = set()
    for jn in sorted(notes):
        try:
            note = json.loads(zf.read(jn).decode("utf-8"))
        except (ValueError, UnicodeDecodeError):
            skipped += 1
            continue
        if not isinstance(note, dict) or note.get("isTrashed"):
            skipped += 1
            continue
        text = note.get("textContent") or ""
        items = note.get("listContent") or []
        body_lines = []
        if text:
            body_lines.append(text.replace("\r\n", "\n").rstrip("\n"))
        if items:
            body_lines.append("\n".join(
                "- [%s] %s" % ("x" if it.get("isChecked") else " ", (it.get("text") or "").replace("\n", " "))
                for it in items))
        title = (note.get("title") or "").strip()
        if not title:
            first = (text.strip().splitlines() or [""])[0] if text.strip() else ""
            if not first and items:
                first = items[0].get("text") or ""
            title = first[:60].strip() or "Keep note"
        folder = "Google Keep/Archive" if note.get("isArchived") else "Google Keep"
        # attachments
        base_dir = jn.rsplit("/", 1)[0] + "/" if "/" in jn else ""
        images = []
        for att in note.get("attachments") or []:
            fp = att.get("filePath") or ""
            stem, _, ext = fp.rpartition(".")
            candidates = [fp]
            if ext.lower() in ("jpg", "jpeg"):
                candidates += [stem + ".jpg", stem + ".jpeg", stem + ".JPG"]
            src = None
            for c in candidates:
                key = (base_dir + c).lower()
                if key in by_lower:
                    src = by_lower[key]
                    break
            if not src:
                continue
            ext = src.rpartition(".")[2].lower()
            if ext == "jpeg":
                ext = "jpg"
            if ext not in ("png", "jpg", "gif", "webp"):
                continue
            ts = dt.datetime.now(dt.timezone.utc)
            apath = "_attachments/%04d/%02d/%s.%s" % (ts.year, ts.month, _rand_id(), ext)
            store.put(apath, zf.read(src), if_none_match=True, device=device)
            images.append("![](/%s)" % apath)
        fm = []
        color = KEEP_COLORS.get((note.get("color") or "").upper())
        if color:
            fm.append("color: " + color)
        tags = []
        for lab in note.get("labels") or []:
            t = re.sub(r"[^\w\-/]", "", re.sub(r"\s+", "-", (lab.get("name") or "").strip()))[:40]
            if t:
                tags.append(t)
        if tags:
            fm.append("tags: [" + ", ".join(tags) + "]")
        if note.get("isPinned"):
            fm.append("pinned: true")
        usec = note.get("createdTimestampUsec")
        if usec:
            t = dt.datetime.fromtimestamp(int(usec) / 1e6, dt.timezone.utc)
            fm.append("created: " + t.strftime("%Y-%m-%dT%H:%M:%SZ"))
        if images:
            body_lines.append("\n".join(images))
        content = ""
        if fm:
            content = "---\n" + "\n".join(fm) + "\n---\n"
        content += "\n\n".join(body_lines) + "\n"
        name = safe_name(title)
        path = "%s/%s.md" % (folder, name)
        i = 2
        while path.lower() in used or store._live(path) or store._case_clash(path):
            path = "%s/%s %d.md" % (folder, name, i)
            i += 1
        used.add(path.lower())
        store.put(path, content.encode("utf-8"), if_none_match=True, device=device)
        imported += 1
    return {"imported": imported, "skipped": skipped, "folder": "Google Keep"}


def _rand_id():
    alphabet = "abcdefghijklmnopqrstuvwxyz0123456789"
    return "".join(secrets.choice(alphabet) for _ in range(12))


# ---------------------------------------------------------------- HTTP

class Handler(BaseHTTPRequestHandler):
    server_version = "tailnote-hub/" + VERSION
    protocol_version = "HTTP/1.1"
    store = None  # set by serve()
    token = ""

    def log_message(self, fmt, *args):
        if os.environ.get("TAILNOTE_HUB_QUIET"):
            return
        sys.stderr.write("%s %s\n" % (self.address_string(), fmt % args))

    # -- plumbing

    def _send(self, status, body=b"", ctype="application/json", headers=None):
        self.send_response(status)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        for k, v in (headers or {}).items():
            self.send_header(k, v)
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(body)

    def _json(self, status, obj):
        self._send(status, json.dumps(obj).encode("utf-8"))

    def _error(self, e):
        obj = {"error": e.code, "message": e.message}
        obj.update(e.extra)
        self._json(e.status, obj)

    def _body(self):
        n = int(self.headers.get("Content-Length") or 0)
        if n > MAX_BODY:
            raise HubError(413, "too_large", "body over 64 MiB")
        return self.rfile.read(n) if n else b""

    def _etag(self, name):
        v = self.headers.get(name)
        if v is None:
            return None
        v = v.strip()
        if v == "*":
            return "*"
        if v.startswith("W/"):
            v = v[2:]
        return v.strip('"')

    def _route(self, method):
        try:
            url = urlparse(self.path)
            q = {k: v[0] for k, v in parse_qs(url.query, keep_blank_values=True).items()}
            if not url.path.startswith("/api/v1/"):
                raise HubError(404, "not_found", "unknown endpoint")
            if self.token:
                got = self.headers.get("Authorization", "")
                if not hmac.compare_digest(got.encode(), ("Bearer " + self.token).encode()):
                    self._body()
                    raise HubError(401, "unauthorized", "missing or wrong token")
            ep = url.path[len("/api/v1/"):]
            device = (self.headers.get("X-Device") or "").strip()[:60] or "unknown"
            fn = getattr(self, "ep_%s_%s" % (method, ep.replace("/", "_").replace("-", "_")), None)
            if fn is None:
                raise HubError(404 if method == "GET" else 405, "not_found", "unknown endpoint")
            fn(q, device)
        except HubError as e:
            self._error(e)
        except (BrokenPipeError, ConnectionResetError):
            pass
        except Exception as e:  # pragma: no cover
            self._json(500, {"error": "internal", "message": repr(e)})

    def do_GET(self):
        self._route("GET")

    def do_PUT(self):
        self._route("PUT")

    def do_DELETE(self):
        self._route("DELETE")

    def do_POST(self):
        self._route("POST")

    # -- endpoints

    def ep_GET_info(self, q, device):
        self._json(200, {"name": "tailnote-hub", "protocol": PROTOCOL, "version": VERSION,
                         "seq": self.store.seq(), "auth": bool(self.token)})

    def ep_GET_changes(self, q, device):
        try:
            since = int(q.get("since", "0"))
            wait = max(0.0, min(60.0, float(q.get("wait", "0"))))
        except ValueError:
            raise HubError(400, "bad_request", "since and wait must be numbers")
        if wait:
            self.store.wait_for(since, wait)
        seq, changes = self.store.changes(since)
        self._json(200, {"seq": seq, "changes": changes})

    def ep_GET_file(self, q, device):
        path = check_path(q.get("path"))
        ctype = content_type(path)
        if q.get("rev"):
            data = self.store.read_rev(path, q["rev"])
            self._send(200, data, ctype, {"ETag": '"%s"' % sha256(data)})
        else:
            data, h = self.store.read(path)
            self._send(200, data, ctype, {"ETag": '"%s"' % h})

    def ep_PUT_file(self, q, device):
        path = check_path(q.get("path"))
        im, inm = self._etag("If-Match"), self._etag("If-None-Match")
        body = self._body()
        if (im is None) == (inm is None):
            raise HubError(428, "precondition_required", "send exactly one of If-Match or If-None-Match: *")
        if inm is not None and inm != "*":
            raise HubError(400, "bad_request", "If-None-Match must be *")
        self._json(200, self.store.put(path, body, if_match=im, if_none_match=inm == "*", device=device))

    def ep_DELETE_file(self, q, device):
        path = check_path(q.get("path"))
        im = self._etag("If-Match")
        if im is None:
            raise HubError(428, "precondition_required", "send If-Match")
        self._json(200, self.store.delete(path, if_match=im, device=device))

    def ep_POST_move(self, q, device):
        try:
            req = json.loads(self._body() or b"{}")
        except ValueError:
            raise HubError(400, "bad_request", "body must be JSON")
        src, dst = check_path(req.get("from")), check_path(req.get("to"))
        if src == dst:
            raise HubError(400, "bad_request", "from and to are the same")
        self._json(200, self.store.move(src, dst, if_match=req.get("if_match"), device=device))

    def ep_GET_history(self, q, device):
        path = check_path(q.get("path"))
        try:
            limit = max(1, min(500, int(q.get("limit", "50"))))
        except ValueError:
            raise HubError(400, "bad_request", "limit must be a number")
        self.store.commit_if_due(force=False)
        self._json(200, {"versions": self.store.history(path, limit)})

    def ep_POST_import_google_keep(self, q, device):
        self._json(200, import_keep(self.store, self._body(), device=device + " (Keep import)"))


def content_type(path):
    low = path.lower()
    if low.endswith(".md"):
        return "text/markdown; charset=utf-8"
    if low.endswith(".webp"):
        return "image/webp"
    return mimetypes.guess_type(path)[0] or "application/octet-stream"


# ---------------------------------------------------------------- main

def background(store, stop):
    next_scan = 0.0
    while not stop.wait(1.0):
        try:
            if time.time() >= next_scan:
                store.scan()
                next_scan = time.time() + SCAN_INTERVAL
            store.commit_if_due()
        except Exception as e:  # keep running
            sys.stderr.write("background: %r\n" % (e,))


def tailscale_ip():
    try:
        out = subprocess.run(["tailscale", "ip", "-4"], capture_output=True, text=True, timeout=5)
        ip = out.stdout.strip().splitlines()[0]
        return ip or None
    except Exception:
        return None


def make_server(store, bind, port, token=""):
    handler = type("BoundHandler", (Handler,), {"store": store, "token": token})
    srv = ThreadingHTTPServer((bind, port), handler)
    srv.daemon_threads = True
    return srv


def main(argv=None):
    ap = argparse.ArgumentParser(description="Tailnote hub")
    sub = ap.add_subparsers(dest="cmd", required=True)
    s = sub.add_parser("serve")
    s.add_argument("--root", default=DEFAULT_ROOT)
    s.add_argument("--state", default=DEFAULT_STATE)
    s.add_argument("--bind", default="tailscale", help="address, or 'tailscale' for this machine's tailnet IPv4")
    s.add_argument("--port", type=int, default=8790)
    s.add_argument("--token-file", default=None, help="file holding a bearer token; empty or absent = no token")
    k = sub.add_parser("import-keep")
    k.add_argument("zip")
    k.add_argument("--root", default=DEFAULT_ROOT)
    k.add_argument("--state", default=DEFAULT_STATE)
    args = ap.parse_args(argv)

    store = Store(args.root, args.state)
    store.scan()
    if args.cmd == "import-keep":
        with open(args.zip, "rb") as f:
            print(json.dumps(import_keep(store, f.read(), device="hub (Keep import)")))
        store.commit_if_due(force=True)
        return

    token = ""
    if args.token_file and os.path.exists(args.token_file):
        with open(args.token_file) as f:
            token = f.read().strip()
    bind = args.bind
    if bind == "tailscale":
        bind = None
        for _ in range(30):  # tailscaled may still be starting
            bind = tailscale_ip()
            if bind:
                break
            time.sleep(2)
        if not bind:
            sys.exit("could not find the tailnet address; pass --bind")
    srv = make_server(store, bind, args.port, token)
    stop = threading.Event()
    threading.Thread(target=background, args=(store, stop), daemon=True).start()
    sys.stderr.write("tailnote-hub %s on http://%s:%d, vault %s\n" % (VERSION, bind, args.port, store.root))
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        stop.set()
        store.commit_if_due(force=True)


if __name__ == "__main__":
    main()
