# Tailnote — data format and sync protocol (v1)

This is the contract between the hub (`hub/`), the Windows app (`windows/`) and the
Android app (`android/`). Change it here first, then in the code.

## 1. Pieces

- **Hub**: one Python 3.10 stdlib-only service (for example in WSL on a desktop), reached over
  the tailnet at `http://<hub-host>:8790`, where `<hub-host>` is that machine's tailnet name.
  It holds the main copy of every note as plain files in a git repository (`~/tailnote/notes`)
  and keeps every version in git.
- **Clients**: the Windows app and the Android app. Each keeps a full local copy of the
  vault, works with no connection, and syncs with the hub when it can.
- Transport is plain HTTP. The tailnet (WireGuard) already encrypts and authenticates the
  devices, so there is no TLS. An optional bearer token (section 4) can be switched on.

## 2. The vault on disk

The vault is a folder tree. The same tree exists on the hub and on every client.

- **Folders are sections.** Nesting is unlimited. A folder name is its display name.
- **A note is a `.md` file.** The file's name without `.md` is the note's title.
  Renaming a note renames the file; moving a note moves the file.
- **Hidden entries.** A file or folder whose name starts with `.` or `_` is synced but
  not shown in the tree. Two have meaning:
  - `<folder>/.keep`: an empty file that keeps an empty folder alive (git does not track
    empty folders). Creating a section = PUT `<folder>/.keep`. Clients write it only when
    they create an empty folder; they never need to delete it.
  - `_attachments/`: pasted and inserted images (section 2.3).
- Other files (not `.md`, not hidden) are synced and listed in the tree but opened only as
  "open with the system".

### 2.1 Paths

- Relative to the vault root, `/` separated, UTF-8, Unicode NFC. No leading or trailing `/`.
- A name segment must not contain `\ / : * ? " < > |` or control characters, must not end
  with a space or `.`, must not be `.` or `..`, and is at most 120 characters.
  (These are Windows' rules; Android and Linux would allow more.)
- **Case**: Windows treats `A.md` and `a.md` as the same file. The hub refuses (409
  `case_clash`) to create a path that differs only by letter case from an existing path.
  Clients compare paths case-insensitively when matching local and remote entries.
- Clients make a title into a file name by replacing forbidden characters with `-` and
  trimming spaces and dots from the end. An empty title becomes `Untitled`. If the name is
  taken, add ` 2`, ` 3`, ….

### 2.2 Note files

A note is Markdown (CommonMark + GitHub task lists, tables and strikethrough), optionally
starting with a front matter block:

```
---
color: blue
tags: [launcher, release]
pinned: true
created: 2026-12-15T22:30:00Z
---
Body text…
```

Front matter is a strict subset of YAML so that three implementations agree:

- The file starts with exactly `---\n` (a `\r\n` line ending is accepted when reading) and
  the block ends at the next line that is exactly `---`.
- Each line is `key: value`. Values are a bare scalar or a flow list `[a, b, c]`.
  No nesting, no multi-line values, no quotes needed (a value wrapped in `"…"` has the
  quotes removed on reading).
- Known keys:
  - `color`: one of `red orange yellow green teal blue purple pink gray`. Absent = no color.
  - `tags`: list of tags. A tag is 1–40 characters of letters, digits, `-`, `_` and `/`
    (`/` makes nested tags like `work/launcher`). Compared case-insensitively, shown as written.
  - `pinned`: `true` or `false`. Absent = false.
  - `created`: UTC ISO-8601 time the note was made. Absent = unknown.
- **Preserve what you don't know.** When a client changes the front matter it keeps
  unknown keys and their order, and it never changes a byte of the body it did not edit.
- When a note has no metadata left, the client removes the whole block.
- Line endings: clients write `\n`. They read `\r\n` too.

### 2.3 Images

- A pasted or inserted image is saved as `_attachments/YYYY/MM/<12 random lowercase
  letters and digits>.<ext>` (ext `png`, `jpg`, `gif` or `webp`) and linked from the note
  with a **vault-root path**: `![](/_attachments/2026/12/k3j9x0aa2mzq.png)`.
- A path that starts with `/` is relative to the vault root, so the link survives moving
  the note. Relative paths (`![](pic.png)`) are also resolved, against the note's folder.
- Pasted bitmaps are saved as PNG. Files are not resized.
- Deleting a note does not delete its images (another note may use them).

### 2.4 Links between notes

- `[[Title]]` links to the note with that title (file name without `.md`), compared
  case-insensitively. `[[Folder/Sub/Title]]` links by path (no `.md`). `[[Title|text]]`
  shows `text`.
- Several notes with the same title: prefer one in the same folder as the linking note,
  then the shortest path, then alphabetical.
- A link to a missing note is shown dimmed; opening it creates the note in the linking
  note's folder.
- When a note is renamed, clients do **not** rewrite links in other notes (v1).

### 2.5 Conflict copies

When the same note was changed on two devices since they last synced, nothing is merged
and nothing is lost: the version already on the hub stays as the note, and the device that
finds the clash saves its own text beside it as
`<Title> (conflict YYYY-MM-DD <device>).md` and uploads that as a new note. The app shows a
banner on both notes until the conflict copy is deleted.

## 3. Hub state

- Vault: `~/tailnote/notes` (a git repository).
- State: `~/.local/state/tailnote-hub/hub.db` (SQLite). Table `files(path PRIMARY KEY,
  hash, size, mtime, seq, deleted)` and a counter `seq`.
- Every change to a path (write, delete, move) gets the next `seq`. The row for a path
  always holds its latest state; deleted paths stay as tombstones (`deleted = 1`), so a
  client that was away for months can still catch up from its last `seq`.
- `hash` is the lowercase hex SHA-256 of the file's bytes.
- The hub rescans the vault every 10 s and on start, so edits made directly in the
  folder (vim in WSL, `git checkout`) show up as ordinary changes.
- **History**: a committer commits the vault 20 s after the last change (debounced), with
  the device names of the writers as the author. History is per file from `git log --follow`.

## 4. HTTP API

Base URL: `http://<hub-host>:8790/api/v1`. All JSON is UTF-8. Every request should send
`X-Device: <device name>` (for example `desk-pc`, `phone`); the hub records it in history.

If the hub was started with a token, every request must send
`Authorization: Bearer <token>`, or gets 401. With no token configured, the header is ignored.

Errors are JSON: `{"error": "<code>", "message": "<text>"}` with the status codes below.

Paths go in the `path` query parameter, percent-encoded (`?path=Projects%2FIdeas.md`).
The hub checks every path against section 2.1 and answers 400 `bad_path` otherwise.

### GET /info

```json
{"name": "tailnote-hub", "protocol": 1, "version": "1.0.0", "seq": 1234, "auth": false}
```

### GET /changes?since=SEQ&wait=SECONDS

All paths whose `seq` is greater than `since`, oldest first, one entry per path:

```json
{"seq": 1240,
 "changes": [
   {"seq": 1236, "path": "Projects/Ideas.md", "deleted": false,
    "hash": "9f2c…", "size": 812, "mtime": 1765838000.0},
   {"seq": 1239, "path": "Old note.md", "deleted": true,
    "hash": null, "size": 0, "mtime": 1765838100.0}
 ]}
```

- `since=0` returns the whole vault (deleted entries included; a fresh client skips them).
- `seq` in the reply is the hub's current counter: store it and send it as the next `since`.
- `wait` (0–60, default 0): if nothing is newer than `since`, hold the request open up to
  that many seconds and answer as soon as something changes (long poll). An empty
  `changes` list after the wait is normal.

### GET /file?path=P[&rev=REV]

The raw bytes of the file. Headers: `ETag: "<hash>"`, `Content-Type` from the extension.
404 `not_found` if it does not exist (or is deleted). With `rev` (a commit hash from
`/history`), the file as it was in that version.

### PUT /file?path=P

Body: the file's new raw bytes (at most 64 MiB). Exactly one precondition header:

- `If-Match: "<hash>"`: replace the file only if its current hash is this one
  (the version the client last synced).
- `If-None-Match: *`: create the file only if it does not exist.

Answers:

- 200 `{"hash": "…", "seq": 1241}`.
- 412 `{"error": "precondition_failed", "current_hash": "…" | null}`: the hub's file has
  changed (or exists / doesn't exist). The client handles it as a conflict (2.5).
- 409 `case_clash`.

Parent folders are created as needed. Writing the same bytes again is fine (200, no new seq).

### DELETE /file?path=P

Header `If-Match: "<hash>"`. 200 `{"seq": …}`, 412 as for PUT, 404 if already gone.
Deleting the last file in a folder removes the folder.

### POST /move

Body `{"from": "A/Old.md", "to": "B/New.md", "if_match": "<hash>"}` for a file, or
`{"from": "A/Folder", "to": "B/Folder"}` (no `if_match`) for a whole folder.
200 `{"seq": …}`. 404 if `from` is missing, 409 `exists` if `to` exists, 412 if `if_match`
is given and differs. In `/changes` a move shows as a delete of each old path and a put of
each new path with the same hash; a client may notice the equal hashes and move its local
file instead of downloading it again.

### GET /history?path=P&limit=N

Versions of one file, newest first (default limit 50):

```json
{"versions": [
  {"rev": "a1b2c3…", "time": "2026-12-15T22:31:04Z", "device": "phone",
   "deleted": false}
]}
```

The newest entry can be up to 20 s behind the live file (see the committer in section 3).
To restore a version, GET it with `rev` and PUT it as a normal edit.

### POST /import/google-keep

Body: a Google Takeout zip (`Content-Type: application/zip`) holding `Takeout/Keep/*.json`.
The hub writes each note to `Google Keep/<title>.md` (archived ones in
`Google Keep/Archive/`), skips trashed notes, and answers
`{"imported": 212, "skipped": 4, "folder": "Google Keep"}`. Mapping:

| Keep | Tailnote |
|---|---|
| `title` (empty: first line of the text, max 60 chars, else `Keep note`) | file name |
| `textContent` | body |
| `listContent` items | `- [ ] text` / `- [x] text` lines |
| `labels[].name` | `tags` (spaces become `-`) |
| `color` RED, ORANGE, YELLOW, GREEN, TEAL, BLUE/CERULEAN, PURPLE, PINK, BROWN, GRAY | `red orange yellow green teal blue purple pink orange gray` (DEFAULT: none) |
| `isPinned` | `pinned: true` |
| `createdTimestampUsec` | `created` |
| `attachments[].filePath` (from the zip) | copied to `_attachments/` and linked at the end of the body |

The same import is available from the WSL command line:
`python3 tailnote_hub.py import-keep takeout.zip`.

## 5. What a client does

The client keeps, per path: the hash of the version it last synced (`base`) and whether
the local file changed since (`dirty`). It also keeps the last `seq` it saw. For notes it
keeps a copy of the base version so a conflict copy can be made from the local text.

**Pull** (on start, on resume, after a push, and in a long-poll loop while the app is open):

1. `GET /changes?since=<seq>&wait=25`.
2. For each change, newest state of that path:
   - Local file clean (or absent): apply it (download, or delete locally), set `base`.
   - Local file dirty and the remote hash equals `base`: keep the local edit (it will be pushed).
   - Local file dirty and the remote changed too: **conflict** (2.5): rename the local
     text to the conflict-copy name (as a new dirty file), then apply the remote change.
3. Save the reply's `seq`.

**Push** (debounced 2 s after the last edit, on leaving a note, and after reconnecting):

- New file: `PUT` with `If-None-Match: *`. Edited: `PUT` with `If-Match: "<base>"`.
  Deleted: `DELETE` with `If-Match`. Renamed or moved: `POST /move`.
- 200: set `base` to the returned hash, clear `dirty`.
- 412: pull that path, which runs the conflict rule above, then push again.
- No connection: leave it dirty and retry later. The app stays fully usable offline.

A status line shows: `Synced` / `Syncing…` / `Offline · N changes waiting` / `Hub unreachable`.

## 6. Defaults

| Setting | Default |
|---|---|
| Hub URL | none: the user enters it on first run (`http://<hub-host>:8790`); until then the app works offline and shows `No hub set` |
| Device name | Windows: the computer name in lower case. Android: the phone model, lower case, spaces to `-` |
| Token | empty |
| New-note folder for quick capture | `Inbox` |
