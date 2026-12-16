"""Tests for the hub. Run in WSL: python3 -m unittest -v test_hub.py"""

import io
import json
import os
import shutil
import tempfile
import threading
import time
import unittest
import urllib.error
import urllib.request
import zipfile
from urllib.parse import quote

os.environ["TAILNOTE_HUB_QUIET"] = "1"
import tailnote_hub as hub  # noqa: E402


class HubTest(unittest.TestCase):
    token = ""

    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.store = hub.Store(os.path.join(self.tmp, "notes"), os.path.join(self.tmp, "state"))
        self.srv = hub.make_server(self.store, "127.0.0.1", 0, self.token)
        self.base = "http://127.0.0.1:%d/api/v1" % self.srv.server_address[1]
        threading.Thread(target=self.srv.serve_forever, daemon=True).start()

    def tearDown(self):
        self.srv.shutdown()
        self.srv.server_close()
        shutil.rmtree(self.tmp)

    def req(self, method, ep, body=None, headers=None, raw=False):
        h = {"X-Device": "test-pc"}
        if self.token:
            h["Authorization"] = "Bearer " + self.token
        h.update(headers or {})
        if isinstance(body, (dict, list)):
            body = json.dumps(body).encode()
        r = urllib.request.Request(self.base + ep, data=body, method=method, headers=h)
        try:
            with urllib.request.urlopen(r, timeout=30) as resp:
                data = resp.read()
                return resp.status, (data if raw else json.loads(data)), resp.headers
        except urllib.error.HTTPError as e:
            data = e.read()
            return e.code, json.loads(data) if data else None, e.headers

    def put(self, path, data, base=None):
        hdr = {"If-Match": '"%s"' % base} if base else {"If-None-Match": "*"}
        return self.req("PUT", "/file?path=" + quote(path, safe=""), data, hdr)


class Basics(HubTest):
    def test_info(self):
        st, body, _ = self.req("GET", "/info")
        self.assertEqual(st, 200)
        self.assertEqual(body["protocol"], 1)
        self.assertFalse(body["auth"])

    def test_create_read_update(self):
        st, r, _ = self.put("Projects/Ideas.md", b"hello")
        self.assertEqual(st, 200)
        h1 = r["hash"]
        st, data, hdr = self.req("GET", "/file?path=Projects%2FIdeas.md", raw=True)
        self.assertEqual(data, b"hello")
        self.assertEqual(hdr["ETag"], '"%s"' % h1)
        st, r, _ = self.put("Projects/Ideas.md", b"hello 2", base=h1)
        self.assertEqual(st, 200)
        # stale base -> 412 with the current hash
        st, r2, _ = self.put("Projects/Ideas.md", b"other", base=h1)
        self.assertEqual(st, 412)
        self.assertEqual(r2["current_hash"], r["hash"])
        # create over an existing file -> 412
        st, _, _ = self.put("Projects/Ideas.md", b"x")
        self.assertEqual(st, 412)

    def test_precondition_required(self):
        st, r, _ = self.req("PUT", "/file?path=a.md", b"x")
        self.assertEqual(st, 428)

    def test_bad_paths(self):
        for p in ["/a.md", "a/../b.md", "a:b.md", "trail.", ".git/config", "a//b.md", "x" * 121]:
            st, r, _ = self.put(p, b"x")
            self.assertEqual(st, 400, p)

    def test_case_clash(self):
        self.put("Home/Groceries.md", b"x")
        st, r, _ = self.put("Home/groceries.md", b"y")
        self.assertEqual(st, 409)
        self.assertEqual(r["error"], "case_clash")
        st, r, _ = self.put("home/Other.md", b"y")
        self.assertEqual(st, 409)

    def test_changes_and_delete(self):
        _, a, _ = self.put("a.md", b"a")
        _, b, _ = self.put("F/b.md", b"b")
        st, ch, _ = self.req("GET", "/changes?since=0")
        self.assertEqual([c["path"] for c in ch["changes"]], ["a.md", "F/b.md"])
        seq = ch["seq"]
        st, r, _ = self.req("DELETE", "/file?path=F%2Fb.md", headers={"If-Match": '"%s"' % b["hash"]})
        self.assertEqual(st, 200)
        self.assertFalse(os.path.exists(os.path.join(self.store.root, "F")))
        st, ch, _ = self.req("GET", "/changes?since=%d" % seq)
        self.assertEqual(ch["changes"][0]["path"], "F/b.md")
        self.assertTrue(ch["changes"][0]["deleted"])
        st, _, _ = self.req("GET", "/file?path=F%2Fb.md")
        self.assertEqual(st, 404)

    def test_long_poll(self):
        _, info, _ = self.req("GET", "/info")
        t0 = time.time()
        threading.Timer(0.5, lambda: self.put("late.md", b"x")).start()
        st, ch, _ = self.req("GET", "/changes?since=%d&wait=10" % info["seq"])
        self.assertLess(time.time() - t0, 5)
        self.assertEqual(ch["changes"][0]["path"], "late.md")
        t0 = time.time()
        st, ch, _ = self.req("GET", "/changes?since=%d&wait=1" % ch["seq"])
        self.assertEqual(ch["changes"], [])
        self.assertGreaterEqual(time.time() - t0, 0.9)

    def test_move_file_and_folder(self):
        _, a, _ = self.put("A/One.md", b"1")
        self.put("A/Sub/Two.md", b"2")
        st, r, _ = self.req("POST", "/move", {"from": "A/One.md", "to": "B/Uno.md", "if_match": a["hash"]})
        self.assertEqual(st, 200)
        st, r, _ = self.req("POST", "/move", {"from": "A", "to": "C/A"})
        self.assertEqual(st, 200)
        _, data, _ = self.req("GET", "/file?path=C%2FA%2FSub%2FTwo.md", raw=True)
        self.assertEqual(data, b"2")
        _, ch, _ = self.req("GET", "/changes?since=0")
        live = sorted(c["path"] for c in ch["changes"] if not c["deleted"])
        self.assertEqual(live, ["B/Uno.md", "C/A/Sub/Two.md"])
        st, r, _ = self.req("POST", "/move", {"from": "C", "to": "C/inside"})
        self.assertEqual(st, 400)
        self.put("D.md", b"d")
        st, r, _ = self.req("POST", "/move", {"from": "B/Uno.md", "to": "D.md"})
        self.assertEqual(st, 409)

    def test_scan_picks_up_external_edits(self):
        self.put("x.md", b"1")
        with open(os.path.join(self.store.root, "x.md"), "wb") as f:
            f.write(b"edited in vim")
        os.makedirs(os.path.join(self.store.root, "New"))
        with open(os.path.join(self.store.root, "New", "y.md"), "wb") as f:
            f.write(b"y")
        with open(os.path.join(self.store.root, "bad:name.md"), "wb") as f:
            f.write(b"skip me")
        _, info, _ = self.req("GET", "/info")
        self.store.scan()
        _, ch, _ = self.req("GET", "/changes?since=%d" % info["seq"])
        self.assertEqual(sorted(c["path"] for c in ch["changes"]), ["New/y.md", "x.md"])
        self.store.scan()  # no changes the second time
        _, ch2, _ = self.req("GET", "/changes?since=%d" % ch["seq"])
        self.assertEqual(ch2["changes"], [])

    def test_history_and_rev(self):
        _, a, _ = self.put("h.md", b"v1")
        self.store.commit_if_due(force=True)
        self.put("h.md", b"v2", base=a["hash"])
        self.store.commit_if_due(force=True)
        _, h, _ = self.req("GET", "/history?path=h.md")
        self.assertEqual(len(h["versions"]), 2)
        self.assertEqual(h["versions"][0]["device"], "test-pc")
        old = h["versions"][1]["rev"]
        _, data, _ = self.req("GET", "/file?path=h.md&rev=" + old, raw=True)
        self.assertEqual(data, b"v1")
        # history follows a rename
        _, cur, hdr = self.req("GET", "/file?path=h.md", raw=True)
        self.req("POST", "/move", {"from": "h.md", "to": "renamed.md"})
        self.store.commit_if_due(force=True)
        _, h2, _ = self.req("GET", "/history?path=renamed.md")
        self.assertGreaterEqual(len(h2["versions"]), 3)
        _, data, _ = self.req("GET", "/file?path=renamed.md&rev=" + old, raw=True)
        self.assertEqual(data, b"v1")

    def test_keep_import(self):
        buf = io.BytesIO()
        with zipfile.ZipFile(buf, "w") as z:
            z.writestr("Takeout/Keep/a.json", json.dumps({
                "title": "Groceries: week", "color": "YELLOW", "isPinned": True,
                "labels": [{"name": "home stuff"}], "createdTimestampUsec": 1700000000000000,
                "listContent": [{"text": "milk", "isChecked": True}, {"text": "eggs", "isChecked": False}],
                "attachments": [{"filePath": "pic.jpeg", "mimetype": "image/jpeg"}]}))
            z.writestr("Takeout/Keep/pic.jpg", b"\xff\xd8fakejpeg")
            z.writestr("Takeout/Keep/b.json", json.dumps({"title": "", "textContent": "First line\nmore", "isArchived": True}))
            z.writestr("Takeout/Keep/c.json", json.dumps({"title": "gone", "isTrashed": True}))
            z.writestr("Takeout/Keep/d.json", json.dumps({"title": "Groceries- week", "textContent": "dup"}))
        st, r, _ = self.req("POST", "/import/google-keep", buf.getvalue(), {"Content-Type": "application/zip"})
        self.assertEqual(st, 200, r)
        self.assertEqual(r["imported"], 3)
        self.assertEqual(r["skipped"], 1)
        _, data, _ = self.req("GET", "/file?path=" + quote("Google Keep/Groceries- week.md", safe=""), raw=True)
        text = data.decode()
        self.assertTrue(text.startswith("---\ncolor: yellow\ntags: [home-stuff]\npinned: true\ncreated: 2023-11-14T22:13:20Z\n---\n"), text)
        self.assertIn("- [x] milk\n- [ ] eggs", text)
        self.assertIn("![](/_attachments/", text)
        st, _, _ = self.req("GET", "/file?path=" + quote("Google Keep/Groceries- week 2.md", safe=""), raw=True)
        self.assertEqual(st, 200)
        st, _, _ = self.req("GET", "/file?path=" + quote("Google Keep/Archive/First line.md", safe=""), raw=True)
        self.assertEqual(st, 200)


class WithToken(HubTest):
    token = "s3cret"

    def test_token_required(self):
        st, _, _ = self.req("GET", "/info")
        self.assertEqual(st, 200)
        self.token = ""
        try:
            st, r, _ = self.req("GET", "/info")
        finally:
            self.token = "s3cret"
        self.assertEqual(st, 401)


if __name__ == "__main__":
    unittest.main()
