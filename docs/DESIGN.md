<!-- Look and features shared by the Windows and Android apps. The data rules are in SPEC.md. -->
# Tailnote — look and features (v1)

Three mockups were drawn first (A · Paper, B · Outline, C · Ledger). The pick was **B's dark
look**, with **C's file tree and command palette**. This file is the written version; where they disagree, this file wins.

## Look

Dark only in v1.

| Token | Hex | Use |
|---|---|---|
| `bg.app` | `#111418` | window, tree pane |
| `bg.pane` | `#16191E` | secondary panes, bottom bars |
| `bg.editor` | `#1B1F24` | editor |
| `bg.raised` | `#20262D` | current line in live preview, hover |
| `bg.selected` | `#23303F` | selected row |
| `border` | `#252A31` | pane dividers |
| `border.control` | `#2F3640` | inputs, buttons |
| `text` | `#E6E8EB` | main text |
| `text.body` | `#D5DAE0` | note body |
| `text.muted` | `#A3ACB6` | labels, counts, paths |
| `text.syntax` | `#8A939D` | Markdown marks (`##`, `**`, `- [ ]`) when shown |
| `accent` | `#6CB6FF` | links, caret, focus, primary button |
| `ok` | `#56D364` | synced dot |
| `warn` | `#E3B341` | conflict banner, offline dot |

Note colors (dot in the tree, 4 px strip at the top of the editor, chip in the palette):
red `#F47067`, orange `#F69D50`, yellow `#E3B341`, green `#56D364`, teal `#39C5CF`,
blue `#6CB6FF`, purple `#B083F0`, pink `#F778BA`, gray `#8A939D`.

Fonts (bundle them; both are SIL OFL): **IBM Plex Sans** for the UI and the note body,
**IBM Plex Mono** for the file tree, paths, the command palette, code and Markdown marks.

Icons are thin stroke icons (1.8 px at 24 px), never emoji. Touch targets at least 44 px
(48 dp on Android).

## The file tree (from C)

- Monospace, one row per entry, indented 16 px per level.
  Folders: `▾ name/` (open) or `▸ name/` (closed). Notes: `name.md`, with the note's
  color as a 6 px dot after the name when it has one. Pinned notes sort first in their
  folder, with a small pin mark. Then folders, then notes, alphabetical (case-insensitive).
- The selected note row is inverted: `bg` = `text` (#E6E8EB), text = `bg.app`.
- Hidden entries (2. in SPEC) are not shown. Conflict copies are shown with the `warn` color.
- Right-click (Windows) / long-press (Android): New note here, New folder here, Rename,
  Move to…, Color, Pin/Unpin, Delete, Copy path.
- Drag and drop to move notes and folders (Windows; Android uses "Move to…").
- Above the tree: the app name and a "new note" button. Below it: the sync block from B
  (status line, list of devices is not needed in v1: just `● Synced · my-pc`).

## The editor (from B)

- Top bar: the note's path in muted monospace (`Projects / Launcher / `**`Ideas`**), then
  a segmented toggle **Live | Split** (Windows) or **Edit | View** (Android), then
  History and a `⋯` menu (Color, Tags, Pin, Rename, Move, Delete, Copy as Markdown).
- Title: the file name, 30 px bold (26 on phone), editable in place (renames the file).
- Under the title: tag chips (`#launcher`), a `+ tag` chip, and the note color strip.
- **Live preview**: the note looks formatted. Markdown marks (`#`, `**`, `_`, `` ` ``,
  `[`/`](url)`, `- [ ]`) are hidden except on the line (Windows) or block (Android) that
  holds the caret, where they show in `text.syntax` on a `bg.raised` band.
  Headings get sizes (H1 24, H2 20, H3 17), bold and italic render, inline code and code
  blocks are monospace on `bg.app`, task boxes are clickable checkboxes, `[[links]]` and
  URLs are `accent` and open on Ctrl+click (Windows) or tap (Android), and images render
  inline under their line, at most the editor width.
- **Split** (Windows): raw Markdown (monospace, colored marks) on the left, the rendered
  note on the right, scrolled together.
- Pasting an image (Ctrl+V on Windows; keyboard image paste or the image button on
  Android) saves it per SPEC 2.3 and inserts the link at the caret.
- Typing `[[` opens a small list of matching note titles; Enter inserts the link.
- Autosave: write locally 500 ms after the last keystroke; sync per SPEC 5.

## Command palette (from C)

- Windows Ctrl+K (commands) and Ctrl+P (jump to note); Android: a search button in the
  top bar opens the same thing full screen.
- Look: a box 560 px wide near the top, `bg.pane`, 1.5 px `text`-colored border and a hard
  offset shadow (8 px right, 8 px down, solid `#000000`), monospace. The input starts with
  an `accent` `>` prompt. The selected row is inverted like the tree.
- Matches fuzzily over: note titles and paths (shows the path in muted text), commands
  (each with its shortcut on the right), and tags (`#tag` lists notes with that tag).
  Typing `/` searches the text of all notes and shows the matching line.
- Commands: New note, New folder, Move note to…, Rename, Set color, Add tag, Pin/Unpin,
  Toggle Live/Split, Show history, Import Google Keep…, Settings, Sync now.

## Version history

Opened from the editor's History button (Windows: Ctrl+H). A panel lists versions from the
hub (`GET /history`): time, device. Selecting one shows that version read-only (rendered);
**Restore** puts it back as a new edit. Needs the hub; offline it says so.

## Windows only

- Keyboard shortcuts: Ctrl+K palette, Ctrl+P jump to note, Ctrl+N new note in the current
  folder, Ctrl+Shift+N new folder, Ctrl+E toggle Live/Split, Ctrl+B bold, Ctrl+I italic,
  Ctrl+Shift+C toggle checkbox on the line, Ctrl+F find in note, Ctrl+Shift+F search all
  (palette in `/` mode), Ctrl+H history, F2 rename, Ctrl+W close note, Ctrl+Tab recent notes,
  Alt+Left / Alt+Right back and forward. Settings has a read-only list of them.
- **Global hotkey** (default Ctrl+Alt+N, changeable in Settings): from anywhere, opens a
  small always-on-top **quick capture** window (C's phone capture screen, in the dark
  palette): a text box, a folder picker defaulting to `Inbox`, and Save (Ctrl+Enter).
  The first line becomes the title. Esc closes it.
- The app keeps running in the tray when its window is closed, so the hotkey and sync keep
  working. Settings: start with Windows (on by default).
- Import Google Keep…: pick the Takeout `.zip`, upload it to `POST /import/google-keep`,
  show the counts.
- Settings: hub URL, device name, token, hotkey, start with Windows, "Test connection".

## Android only

- Screens: **Files** (the tree as a drill-down list: one folder per screen with `..` at the
  top, breadcrumb path in the top bar), **Note** (editor), **Search** (the palette),
  **Settings**. A bottom bar: Files, Search, a raised + button (new note in the current
  folder), Recent.
- Formatting bar above the keyboard (from B's phone): indent, H, B, I, checklist,
  image, `[[ ]]`, undo.
- **Home-screen widget** (Jetpack Glance): a header with the app name and a + button that
  opens quick capture; below it up to 6 pinned notes (then recent ones), each opening its note.
  Resizable; updates when notes change.
- Quick capture screen: like C's phone capture: a text box, `→ Inbox ▾` folder picker,
  photo button, Save.
- Sync runs while the app is open (long poll) and every 15 minutes in the background
  (WorkManager, only with a network), and on "Sync now".
- Images: the image button opens the system photo picker; keyboard image paste
  (`commitContent`) also works.
- Settings: hub URL, device name, token, "Test connection".
