package com.tailnote.ui

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tailnote.TailnoteApp
import com.tailnote.core.EditOps
import com.tailnote.core.Fuzzy
import com.tailnote.core.Hashes
import com.tailnote.core.Links
import com.tailnote.core.NoteDoc
import com.tailnote.core.VaultPaths
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.time.LocalDate

/** One open note: its front matter, the body being edited, and autosave. */
class EditorState(private val app: TailnoteApp, path: String) {
    var path by mutableStateOf(path)
    var doc: NoteDoc = NoteDoc.empty()
        private set
    var value by mutableStateOf(TextFieldValue(""))
        private set
    var title by mutableStateOf(TextFieldValue(VaultPaths.title(path)))
    var color by mutableStateOf<String?>(null)
    var tags by mutableStateOf<List<String>>(emptyList())
    var pinned by mutableStateOf(false)
    var missing by mutableStateOf(false)
    var edits by mutableIntStateOf(0)
    private var loadedBody = ""
    private var loadedHash: String? = null
    var unsaved = false
        private set
    private val undo = ArrayDeque<TextFieldValue>()
    private var lastUndoAt = 0L

    init { load() }

    fun load() {
        val bytes = app.vault.read(path)
        if (bytes == null) { missing = true; return }
        missing = false
        val text = bytes.toString(Charsets.UTF_8)
        doc = NoteDoc.parse(text)
        loadedBody = doc.body.replace("\r\n", "\n")
        loadedHash = Hashes.sha256(bytes)
        val sel = value.selection
        value = TextFieldValue(loadedBody, TextRange(sel.start.coerceAtMost(loadedBody.length), sel.end.coerceAtMost(loadedBody.length)))
        syncMeta()
        unsaved = false
    }

    private fun syncMeta() {
        color = doc.color; tags = doc.tags; pinned = doc.pinned
    }

    /** The file on disk changed (a sync); reload unless we hold unsaved text. */
    fun externalChange() {
        if (unsaved) return
        val bytes = app.vault.read(path)
        if (bytes == null) { missing = true; return }
        if (Hashes.sha256(bytes) != loadedHash) load()
    }

    fun edit(nv: TextFieldValue) {
        val now = System.currentTimeMillis()
        if (nv.text != value.text) {
            if (now - lastUndoAt > 700 || undo.isEmpty()) {
                undo.addLast(value)
                if (undo.size > 200) undo.removeFirst()
            }
            lastUndoAt = now
            unsaved = true
            edits++
        }
        value = nv
    }

    fun canUndo() = undo.isNotEmpty()

    fun undo() {
        val prev = undo.removeLastOrNull() ?: return
        value = prev
        unsaved = true
        edits++
        lastUndoAt = 0
    }

    /** Writes the note if it changed. Returns a conflict copy's path when the file changed underneath. */
    fun save(): String? {
        if (missing) return null
        if (!unsaved && value.text == loadedBody) return null
        val body = if (value.text == loadedBody) doc.body else value.text
        val out = doc.withBody(body).serialize()
        val bytes = out.toByteArray(Charsets.UTF_8)
        val newHash = Hashes.sha256(bytes)
        if (newHash == loadedHash) { unsaved = false; return null }
        val copy = app.vault.writeChecked(path, bytes, loadedHash, app.settings.deviceName, LocalDate.now().toString())
        unsaved = false
        if (copy != null) {
            load()
        } else {
            doc = doc.withBody(body)
            loadedBody = value.text
            loadedHash = newHash
        }
        app.sync.requestPush()
        return copy
    }

    /** Changes front matter and saves at once. */
    fun meta(f: (NoteDoc) -> Unit) {
        save()
        val d = doc.copy()
        f(d)
        doc = d
        syncMeta()
        unsaved = true
        save()
    }

    fun isBlankFresh() = value.text.isBlank() && VaultPaths.title(path).startsWith("Untitled")
}

@OptIn(ExperimentalFoundationApi::class, ExperimentalLayoutApi::class)
@Composable
fun NoteScreen(nav: Nav, screen: Screen.Note) {
    val app = nav.app
    val context = ctx()
    val scope = rememberCoroutineScope()
    val st = remember { EditorState(app, screen.path) }
    var viewMode by remember { mutableStateOf(screen.view) }
    var bodyFocused by remember { mutableStateOf(false) }
    var titleFocused by remember { mutableStateOf(false) }
    var menu by remember { mutableStateOf(false) }
    var dialog by remember { mutableStateOf<(@Composable () -> Unit)?>(null) }
    val bodyFocus = remember { FocusRequester() }
    val titleFocus = remember { FocusRequester() }
    val focusManager = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    val notes by app.notes.collectAsState()
    val scroll = rememberScrollState()

    // Keep the stack entry pointing at the note when it is renamed.
    LaunchedEffect(st.path) { nav.lastNote = st.path }

    // Autosave 500 ms after the last keystroke.
    LaunchedEffect(st.edits) {
        if (st.edits == 0) return@LaunchedEffect
        delay(500)
        st.save()?.let { toast(context, "Changed on another device meanwhile; your text is in ${VaultPaths.title(it)}") }
    }

    // Changes from sync.
    DisposableEffect(Unit) {
        val l: (Set<String>) -> Unit = { paths ->
            if (st.path in paths) android.os.Handler(android.os.Looper.getMainLooper()).post { st.externalChange() }
        }
        app.vault.addListener(l)
        onDispose {
            app.vault.removeListener(l)
            st.save()
            if (screen.fresh && st.isBlankFresh() && app.vault.exists(st.path)) Ops.delete(app, st.path)
            // SPEC 5: push on leaving a note.
            app.sync.requestPush(0)
        }
    }

    LaunchedEffect(Unit) {
        if (screen.fresh) {
            st.title = TextFieldValue(st.title.text, TextRange(0, st.title.text.length))
            try { titleFocus.requestFocus() } catch (_: Exception) {}
        }
    }

    if (st.missing) {
        LaunchedEffect(Unit) {
            toast(context, "This note was deleted or moved")
            nav.pop()
        }
    }

    fun commitTitle() {
        val t = st.title.text.trim()
        if (t.isEmpty()) { st.title = TextFieldValue(VaultPaths.title(st.path)); return }
        st.save()
        val old = st.path
        val to = Ops.renameNote(app, old, t)
        if (to != null) {
            st.path = to
            nav.renamed(old, to)
        }
        st.title = TextFieldValue(VaultPaths.title(st.path), st.title.selection)
    }

    val env = remember(notes, st.path) {
        MdEnv(
            notePath = st.path,
            linkExists = { Links.resolve(it, st.path, notes.keys) != null },
            openWiki = { st.save(); Ops.openWikiLink(nav, it, st.path) },
            openUrl = { Ops.openUrl(context, it) },
            imageFile = { link -> Ops.resolveImage(link, st.path)?.let { app.vault.file(it) } },
        )
    }

    fun insertImage(md: String?) {
        if (md == null) { toast(context, "Could not read that image"); return }
        val e = EditOps.insertBlock(EditOps.Edit(st.value.text, st.value.selection.start, st.value.selection.end), md)
        st.edit(TextFieldValue(e.text, TextRange(e.selStart, e.selEnd)))
    }

    val picker = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        if (uri != null) scope.launch(kotlinx.coroutines.Dispatchers.IO) {
            val md = Ops.importImage(context, app, uri)
            kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.Main) { insertImage(md) }
        }
    }

    fun apply(f: (EditOps.Edit) -> EditOps.Edit) {
        val v = st.value
        val e = f(EditOps.Edit(v.text, v.selection.start, v.selection.end))
        st.edit(TextFieldValue(e.text, TextRange(e.selStart, e.selEnd)))
    }

    val copies = remember(notes, st.path) { app.index.conflictCopiesOf(st.path) }
    val original = remember(notes, st.path) { if (VaultPaths.isConflictCopy(st.path)) app.index.originalOf(st.path) else null }

    Column(Modifier.fillMaxSize().background(C.bgEditor).imePadding()) {
        // Top bar: path, Edit | View, History, ⋯
        TopBar {
            IconBtn(Icons.back, "Back") { nav.pop() }
            NotePath(st.path, Modifier.weight(1f).padding(end = 8.dp)) { nav.openFolder(it) }
            Segmented(listOf("Edit", "View"), if (viewMode) 1 else 0) {
                viewMode = it == 1
                if (viewMode) { st.save(); focusManager.clearFocus(); keyboard?.hide() }
            }
            IconBtn(Icons.history, "History") { st.save(); nav.push(Screen.History(st.path)) }
            IconBtn(Icons.more, "More") { menu = true }
        }
        Box(Modifier.fillMaxWidth().height(4.dp).background(C.note(st.color) ?: C.bgEditor))

        Column(Modifier.weight(1f).fillMaxWidth().verticalScroll(scroll)) {
            if (original != null || VaultPaths.isConflictCopy(st.path)) {
                ConflictBanner(
                    "Conflict copy" + (original?.let { " of ${VaultPaths.title(it)}" } ?: "") + ". Keep what you need, then delete it.",
                    buildList {
                        if (original != null) add("Open original" to { nav.openNote(original) })
                        if (original != null) add("Use this text" to {
                            st.save()
                            val text = app.vault.readText(st.path) ?: ""
                            val od = NoteDoc.parse(app.vault.readText(original) ?: "")
                            app.vault.write(original, od.withBody(NoteDoc.parse(text).body).serialize().toByteArray())
                            Ops.delete(app, st.path)
                            nav.openNote(original)
                        })
                        add("Delete copy" to { Ops.delete(app, st.path); nav.pop() })
                    },
                )
            }
            for (c in copies) {
                ConflictBanner("Changed on two devices: the other text is in “${VaultPaths.title(c)}”.",
                    listOf("Open copy" to { st.save(); nav.openNote(c) }, "Delete copy" to { Ops.delete(app, c) }))
            }
            // Title: the file name, editable in place.
            BasicTextField(
                value = st.title,
                onValueChange = { st.title = it.copy(text = it.text.replace("\n", "")) },
                modifier = Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, top = 14.dp)
                    .focusRequester(titleFocus)
                    .onFocusChanged {
                        if (titleFocused && !it.isFocused) commitTitle()
                        titleFocused = it.isFocused
                    },
                textStyle = T.title,
                cursorBrush = SolidColor(C.accent),
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next, capitalization = KeyboardCapitalization.Sentences),
                keyboardActions = KeyboardActions(onNext = {
                    commitTitle()
                    if (!viewMode) try { bodyFocus.requestFocus() } catch (_: Exception) {}
                }),
                readOnly = viewMode,
            )
            // Tags.
            FlowRow(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp)) {
                for (t in st.tags) {
                    Chip("#$t") {
                        dialog = {
                            SheetMenu("#$t", listOf(
                                MenuItem("Notes with #$t", Icons.search) { nav.push(Screen.Search("#$t")) },
                                MenuItem("Remove tag", Icons.close, danger = true) { st.meta { d -> d.tags = d.tags.filter { !it.equals(t, true) } } },
                            )) { dialog = null }
                        }
                    }
                }
                Chip("+ tag", muted = true) {
                    dialog = { AddTagDialog(app, { dialog = null }) { tag -> dialog = null; st.meta { d -> if (d.tags.none { it.equals(tag, true) }) d.tags = d.tags + tag } } }
                }
            }
            Spacer(Modifier.height(4.dp))
            if (viewMode) {
                MarkdownView(st.value.text, env, Modifier.fillMaxWidth().padding(horizontal = 20.dp)) { bracket ->
                    st.edit(st.value.copy(text = EditOps.toggleTaskAt(st.value.text, bracket)))
                }
                Spacer(Modifier.height(120.dp))
            } else {
                LiveEditor(
                    value = st.value,
                    onValueChange = { st.edit(it) },
                    env = env,
                    focusRequester = bodyFocus,
                    onFocusChange = { bodyFocused = it },
                    onContent = { uri, mime ->
                        scope.launch(kotlinx.coroutines.Dispatchers.IO) {
                            val md = Ops.importImage(context, app, uri, mime)
                            kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.Main) { insertImage(md) }
                        }
                    },
                    modifier = Modifier.fillMaxWidth().padding(horizontal = 20.dp),
                )
                // Tapping below the text puts the caret at the end.
                Box(
                    Modifier.fillMaxWidth().heightIn(min = 240.dp)
                        .clickable(remember { MutableInteractionSource() }, null) {
                            st.edit(st.value.copy(selection = TextRange(st.value.text.length)))
                            try { bodyFocus.requestFocus() } catch (_: Exception) {}
                            keyboard?.show()
                        },
                )
            }
        }

        if (!viewMode && bodyFocused) {
            LinkSuggestions(st, notes.values.map { it.title }.distinct())
            FormattingBar(
                canUndo = st.canUndo(),
                onIndent = { apply(EditOps::indent) },
                onOutdent = { apply(EditOps::outdent) },
                onHeading = { apply(EditOps::cycleHeading) },
                onBold = { apply { EditOps.toggleWrap(it, "**") } },
                onItalic = { apply { EditOps.toggleWrap(it, "_") } },
                onTask = { apply(EditOps::toggleTask) },
                onImage = { picker.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) },
                onLink = { apply { EditOps.insert(it, "[[]]", 2) } },
                onUndo = { st.undo() },
                onHide = { focusManager.clearFocus(); keyboard?.hide() },
            )
        } else {
            Spacer(Modifier.navigationBarsPadding())
        }
    }

    if (menu) {
        SheetMenu(st.path, listOf(
            MenuItem("Color", Icons.palette) {
                dialog = { ColorPicker(st.color, { dialog = null }) { c -> dialog = null; st.meta { it.color = c } } }
            },
            MenuItem("Add tag", Icons.tag) {
                dialog = { AddTagDialog(app, { dialog = null }) { tag -> dialog = null; st.meta { d -> if (d.tags.none { it.equals(tag, true) }) d.tags = d.tags + tag } } }
            },
            MenuItem(if (st.pinned) "Unpin" else "Pin", Icons.pin) { st.meta { it.pinned = !st.pinned } },
            MenuItem("Rename", Icons.rename) {
                st.title = TextFieldValue(st.title.text, TextRange(0, st.title.text.length))
                try { titleFocus.requestFocus() } catch (_: Exception) {}
            },
            MenuItem("Move to…", Icons.move) {
                dialog = {
                    FolderPicker("Move to", app.vault.allFolders().filter { !VaultPaths.isHiddenPath(it) }.sortedBy { it.lowercase() },
                        VaultPaths.parent(st.path), { dialog = null }) { dest ->
                        dialog = null
                        st.save()
                        val old = st.path
                        val to = Ops.moveTo(app, old, dest)
                        if (to != null) { st.path = to; nav.renamed(old, to); toast(context, "Moved to ${dest.ifEmpty { "/" }}") }
                    }
                }
            },
            MenuItem("Copy as Markdown", Icons.copy) {
                st.save(); copyText(context, VaultPaths.title(st.path), st.value.text); toast(context, "Copied")
            },
            MenuItem("Copy path", Icons.copy) { copyText(context, "path", st.path); toast(context, "Copied ${st.path}") },
            MenuItem("Delete", Icons.trash, danger = true) {
                dialog = {
                    Confirm("Delete", "Delete ${VaultPaths.title(st.path)}?", "Delete", { dialog = null }) {
                        dialog = null
                        Ops.delete(app, st.path)
                        nav.pop()
                    }
                }
            },
        )) { menu = false }
    }
    dialog?.invoke()
}

@Composable
private fun AddTagDialog(app: TailnoteApp, onDismiss: () -> Unit, onAdd: (String) -> Unit) {
    TextPrompt("Add tag", "", "Add", placeholder = "tag, or work/launcher", mono = true,
        validate = { v -> val t = v.trim().removePrefix("#"); if (t.isEmpty() || NoteDoc.isValidTag(t)) null else "Letters, digits, - _ and /, up to 40" },
        onDismiss = onDismiss) { onAdd(it.trim().removePrefix("#")) }
}

/** `Projects / Launcher / **Ideas**` in muted monospace. */
@Composable
fun NotePath(path: String, modifier: Modifier = Modifier, onFolder: (String) -> Unit) {
    val parts = path.split("/")
    Row(modifier, verticalAlignment = Alignment.CenterVertically) {
        // Only the parent folder fits beside the title on a phone; deeper levels fold into "…/",
        // which opens the grandparent folder. The title is measured first; the folder name
        // shrinks (with an ellipsis) to whatever room is left.
        val first = (parts.size - 2).coerceAtLeast(0)
        if (first > 0) {
            Txt("…/", T.monoSmall.copy(fontSize = 14.sp, color = C.textSyntax), Modifier.clip(RoundedCornerShape(4.dp))
                .clickable { onFolder(parts.subList(0, first).joinToString("/")) }.padding(vertical = 8.dp, horizontal = 2.dp))
        }
        for (i in first until parts.size - 1) {
            Txt(parts[i], T.monoSmall.copy(fontSize = 14.sp), Modifier.weight(1f, fill = false).clip(RoundedCornerShape(4.dp))
                .clickable { onFolder(parts.subList(0, i + 1).joinToString("/")) }.padding(vertical = 8.dp, horizontal = 2.dp), maxLines = 1)
            Txt(" / ", T.monoSmall.copy(fontSize = 14.sp, color = C.textSyntax))
        }
        Txt(VaultPaths.title(path), T.mono.copy(fontSize = 14.sp, fontWeight = FontWeight.Bold), maxLines = 1)
    }
}

@Composable
fun Segmented(options: List<String>, selected: Int, onSelect: (Int) -> Unit) {
    Row(
        Modifier.padding(horizontal = 4.dp).clip(RoundedCornerShape(7.dp)).border(1.dp, C.borderControl, RoundedCornerShape(7.dp))
            .background(C.bgApp).padding(2.dp),
    ) {
        options.forEachIndexed { i, o ->
            val sel = i == selected
            Box(
                Modifier.clip(RoundedCornerShape(5.dp)).background(if (sel) C.bgSelected else Color.Transparent)
                    .clickable { onSelect(i) }.heightIn(min = 36.dp).padding(horizontal = 10.dp),
                contentAlignment = Alignment.Center,
            ) {
                Txt(o, T.ui.copy(fontSize = 14.sp, fontWeight = if (sel) FontWeight.SemiBold else FontWeight.Normal), color = if (sel) C.text else C.textMuted)
            }
        }
    }
}

@Composable
fun Chip(text: String, muted: Boolean = false, onClick: () -> Unit) {
    Box(
        Modifier.padding(end = 8.dp, bottom = 6.dp).clip(RoundedCornerShape(14.dp))
            .border(1.dp, if (muted) C.borderControl else C.bgSelected, RoundedCornerShape(14.dp))
            .background(if (muted) Color.Transparent else C.bgSelected)
            .clickable(onClick = onClick).heightIn(min = 32.dp).padding(horizontal = 12.dp),
        contentAlignment = Alignment.Center,
    ) {
        Txt(text, T.mono.copy(fontSize = 14.sp), color = if (muted) C.textMuted else C.accent)
    }
}

private val LINK_QUERY = Regex("\\[\\[([^\\[\\]|\\n]*)$")

/** Typing `[[` lists matching note titles; tapping one inserts the link. */
@Composable
private fun LinkSuggestions(st: EditorState, titles: List<String>) {
    val v = st.value
    if (!v.selection.collapsed) return
    val before = v.text.substring(0, v.selection.start.coerceAtMost(v.text.length))
    val m = LINK_QUERY.find(before) ?: return
    val q = m.groupValues[1]
    val hits = titles.mapNotNull { t -> Fuzzy.score(q, t)?.let { t to it } }.sortedByDescending { it.second }.take(5).map { it.first }
    if (hits.isEmpty()) return
    Column(Modifier.fillMaxWidth().background(C.bgPane)) {
        Box(Modifier.fillMaxWidth().height(1.dp).background(C.border))
        for (t in hits) {
            Row(
                Modifier.fillMaxWidth().heightIn(min = 44.dp).clickable {
                    val start = m.range.first + 2
                    val caret = v.selection.start
                    val after = v.text.substring(caret)
                    val close = if (after.startsWith("]]")) "" else "]]"
                    val nt = v.text.substring(0, start) + t + close + after
                    val pos = start + t.length + 2
                    st.edit(TextFieldValue(nt, TextRange(pos.coerceAtMost(nt.length))))
                }.padding(horizontal = 16.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Txt("[[", T.mono.copy(color = C.textSyntax)); Txt(t, T.mono.copy(color = C.accent), maxLines = 1); Txt("]]", T.mono.copy(color = C.textSyntax))
            }
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun FormattingBar(
    canUndo: Boolean,
    onIndent: () -> Unit,
    onOutdent: () -> Unit,
    onHeading: () -> Unit,
    onBold: () -> Unit,
    onItalic: () -> Unit,
    onTask: () -> Unit,
    onImage: () -> Unit,
    onLink: () -> Unit,
    onUndo: () -> Unit,
    onHide: () -> Unit,
) {
    Column(Modifier.fillMaxWidth().background(C.bgPane)) {
        Box(Modifier.fillMaxWidth().height(1.dp).background(C.border))
        Row(
            Modifier.fillMaxWidth().height(52.dp).padding(horizontal = 2.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            // Nine keys share the width evenly, so all of them fit on a narrow phone.
            @Composable fun Slot(content: @Composable () -> Unit) =
                Box(Modifier.weight(1f), contentAlignment = Alignment.Center) { content() }
            Slot {
                Box(
                    Modifier.size(48.dp).clip(RoundedCornerShape(8.dp)).combinedClickable(onClick = onIndent, onLongClick = onOutdent)
                        .semantics { contentDescription = "Indent (hold to outdent)" },
                    contentAlignment = Alignment.Center,
                ) { Icon(Icons.indent, C.text) }
            }
            Slot { TextKey("H", "Heading", onHeading) }
            Slot { TextKey("B", "Bold", onBold, FontWeight.Bold) }
            Slot { TextKey("I", "Italic", onItalic, italic = true) }
            Slot { IconBtn(Icons.checklist, "Checklist", onClick = onTask) }
            Slot { IconBtn(Icons.image, "Image", onClick = onImage) }
            Slot { TextKey("[[ ]]", "Link to note", onLink) }
            Slot { IconBtn(Icons.undo, "Undo", enabled = canUndo, onClick = onUndo) }
            Slot { IconBtn(Icons.keyboardHide, "Hide keyboard", tint = C.textMuted, onClick = onHide) }
        }
    }
}

@Composable
private fun TextKey(label: String, desc: String, onClick: () -> Unit, weight: FontWeight = FontWeight.SemiBold, italic: Boolean = false) {
    Box(
        Modifier.heightIn(min = 48.dp).width(48.dp).clip(RoundedCornerShape(8.dp))
            .clickable(onClick = onClick).semantics { contentDescription = desc },
        contentAlignment = Alignment.Center,
    ) {
        Txt(label, (if (label.length > 2) T.mono else T.ui).copy(fontSize = if (label.length > 2) 14.sp else 18.sp, fontWeight = weight,
            fontStyle = if (italic) androidx.compose.ui.text.font.FontStyle.Italic else androidx.compose.ui.text.font.FontStyle.Normal), maxLines = 1)
    }
}
