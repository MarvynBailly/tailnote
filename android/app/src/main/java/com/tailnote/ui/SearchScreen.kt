package com.tailnote.ui

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tailnote.core.Fuzzy
import com.tailnote.core.NoteMeta
import com.tailnote.core.VaultPaths
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private data class Hit(
    val main: String,
    val sub: String? = null,
    val right: String? = null,
    val color: Color? = null,
    val kind: Kind,
    val action: () -> Unit,
) {
    enum class Kind { Note, Command, Tag, Text }
}

/** The command palette, full screen (C's look): notes, commands, `#tags`, and `/` full text. */
@Composable
fun SearchScreen(nav: Nav, initial: String) {
    val app = nav.app
    val context = ctx()
    val scope = rememberCoroutineScope()
    var q by remember { mutableStateOf(TextFieldValue(initial, TextRange(initial.length))) }
    val notes by app.notes.collectAsState()
    val fr = remember { FocusRequester() }
    var textHits by remember { mutableStateOf<List<Hit>>(emptyList()) }
    var dialog by remember { mutableStateOf<(@Composable () -> Unit)?>(null) }
    val last = nav.lastNote?.takeIf { app.vault.exists(it) }

    val keepPicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri != null) scope.launch {
            toast(context, "Uploading the Takeout zip…")
            val msg = withContext(Dispatchers.IO) {
                try {
                    val bytes = context.contentResolver.openInputStream(uri)?.use { it.readBytes() } ?: return@withContext "Could not read the file"
                    val r = app.sync.client().importKeep(bytes)
                    app.sync.syncNow()
                    "Imported ${r.optInt("imported")} notes into ${r.optString("folder")} (${r.optInt("skipped")} skipped)"
                } catch (e: Exception) {
                    "Import failed: ${e.message}"
                }
            }
            toast(context, msg)
        }
    }

    fun noteHit(n: NoteMeta, sub: String? = null) = Hit(
        n.title, sub ?: n.folder.ifEmpty { "/" }, null, C.note(n.color), Hit.Kind.Note,
    ) { nav.openNote(n.path) }

    val commands: List<Hit> = remember(last, notes) {
        val l = last
        val lt = l?.let { VaultPaths.title(it) }
        buildList {
            add(Hit("New note", nav.currentFolder().ifEmpty { "/" }, null, null, Hit.Kind.Command) { nav.newNote() })
            add(Hit("New folder", nav.currentFolder().ifEmpty { "/" }, null, null, Hit.Kind.Command) {
                dialog = {
                    TextPrompt("New folder", "", "Create", placeholder = "Folder name", onDismiss = { dialog = null }) {
                        dialog = null
                        val p = app.vault.createFolder(nav.currentFolder(), it)
                        app.sync.requestPush()
                        nav.openFolder(p)
                    }
                }
            })
            add(Hit("Quick capture", "to ${app.settings.captureFolder}", null, null, Hit.Kind.Command) {
                context.startActivity(android.content.Intent(context, com.tailnote.CaptureActivity::class.java))
            })
            if (l != null) {
                add(Hit("Move note to…", lt, null, null, Hit.Kind.Command) {
                    dialog = {
                        FolderPicker("Move $lt to", app.vault.allFolders().filter { !VaultPaths.isHiddenPath(it) }.sortedBy { it.lowercase() },
                            VaultPaths.parent(l), { dialog = null }) { dest ->
                            dialog = null
                            Ops.moveTo(app, l, dest)?.let { nav.renamed(l, it); nav.openNote(it) }
                        }
                    }
                })
                add(Hit("Rename", lt, null, null, Hit.Kind.Command) {
                    dialog = {
                        TextPrompt("Rename", lt ?: "", "Rename", onDismiss = { dialog = null }) { v ->
                            dialog = null
                            Ops.renameNote(app, l, v)?.let { nav.renamed(l, it); nav.openNote(it) }
                        }
                    }
                })
                add(Hit("Set color", lt, null, null, Hit.Kind.Command) {
                    dialog = { ColorPicker(notes[l]?.color, { dialog = null }) { c -> dialog = null; Ops.editMeta(app, l) { it.color = c }; nav.openNote(l) } }
                })
                add(Hit("Add tag", lt, null, null, Hit.Kind.Command) {
                    dialog = {
                        TextPrompt("Add tag", "", "Add", mono = true,
                            validate = { v -> if (com.tailnote.core.NoteDoc.isValidTag(v.trim().removePrefix("#"))) null else "Letters, digits, - _ and /" },
                            onDismiss = { dialog = null }) { t ->
                            dialog = null
                            val tag = t.removePrefix("#")
                            Ops.editMeta(app, l) { d -> if (d.tags.none { it.equals(tag, true) }) d.tags = d.tags + tag }
                            nav.openNote(l)
                        }
                    }
                })
                add(Hit(if (notes[l]?.pinned == true) "Unpin" else "Pin", lt, null, null, Hit.Kind.Command) {
                    val p = notes[l]?.pinned == true
                    Ops.editMeta(app, l) { it.pinned = !p }
                    toast(context, if (p) "Unpinned $lt" else "Pinned $lt")
                })
                add(Hit("Toggle Edit/View", lt, null, null, Hit.Kind.Command) { nav.openNote(l, view = true) })
                add(Hit("Show history", lt, null, null, Hit.Kind.Command) { nav.openNote(l); nav.push(Screen.History(l)) })
            }
            add(Hit("Import Google Keep…", "Takeout .zip", null, null, Hit.Kind.Command) {
                keepPicker.launch(arrayOf("application/zip", "application/x-zip-compressed", "application/octet-stream"))
            })
            add(Hit("Settings", null, null, null, Hit.Kind.Command) { nav.pop(); nav.push(Screen.Settings) })
            add(Hit("Sync now", null, null, null, Hit.Kind.Command) {
                scope.launch { toast(context, app.sync.syncNow() ?: "Synced") }
            })
        }
    }

    // `/text`: search inside every note (off the main thread).
    LaunchedEffect(q.text, notes) {
        val t = q.text
        if (!t.startsWith("/") || t.length < 2) { textHits = emptyList(); return@LaunchedEffect }
        delay(150)
        val needle = t.substring(1).trim()
        if (needle.isEmpty()) { textHits = emptyList(); return@LaunchedEffect }
        textHits = withContext(Dispatchers.IO) {
            val out = ArrayList<Hit>()
            for (n in notes.values.sortedByDescending { it.modified }) {
                val text = app.vault.readText(n.path) ?: continue
                val line = text.lineSequence().firstOrNull { it.contains(needle, ignoreCase = true) }
                if (line != null || n.title.contains(needle, true)) {
                    out.add(noteHit(n, (line ?: n.title).trim().take(140)).copy(kind = Hit.Kind.Text))
                }
                if (out.size >= 80) break
            }
            out
        }
    }

    val hits: List<Hit> = remember(q.text, notes, commands, textHits) {
        val t = q.text
        when {
            t.startsWith("/") -> textHits
            t.startsWith("#") -> {
                val tq = t.substring(1).trim()
                val tags = app.index.allTags().mapNotNull { (tag, n) -> Fuzzy.score(tq, tag)?.let { Triple(tag, n, it) } }
                    .sortedByDescending { it.third }
                val exact = tags.firstOrNull { it.first.equals(tq, true) }
                val tagHits = tags.take(20).map { (tag, n, _) ->
                    Hit("#$tag", null, "$n", null, Hit.Kind.Tag) { q = TextFieldValue("#$tag", TextRange(tag.length + 1)) }
                }
                if (exact != null) app.index.withTag(exact.first).map { noteHit(it, it.path) } + tagHits.filter { it.main != "#${exact.first}" }
                else tagHits
            }
            t.isBlank() -> app.index.recent(6).map { noteHit(it) } + commands
            else -> {
                val ns = notes.values.mapNotNull { n ->
                    val s1 = Fuzzy.score(t, n.title)
                    val s2 = Fuzzy.score(t, n.path)?.minus(40)
                    val s = listOfNotNull(s1, s2).maxOrNull() ?: return@mapNotNull null
                    n to s + (if (n.pinned) 5 else 0)
                }.sortedByDescending { it.second }.take(40).map { noteHit(it.first) }
                val cs = commands.mapNotNull { c -> Fuzzy.score(t, c.main)?.let { c to it } }.sortedByDescending { it.second }.map { it.first }
                val ts = app.index.allTags().mapNotNull { (tag, n) -> Fuzzy.score(t, tag)?.let { Hit("#$tag", null, "$n", null, Hit.Kind.Tag) { q = TextFieldValue("#$tag", TextRange(tag.length + 1)) } to it } }
                    .sortedByDescending { it.second }.take(5).map { it.first }
                ns + cs + ts
            }
        }
    }

    LaunchedEffect(Unit) { try { fr.requestFocus() } catch (_: Exception) {} }

    Box(Modifier.fillMaxSize().padding(start = 12.dp, top = 12.dp, end = 20.dp, bottom = 20.dp)) {
        HardBox(Modifier.fillMaxSize()) {
            Column(Modifier.fillMaxSize()) {
                Row(Modifier.fillMaxWidth().heightIn(min = 56.dp).padding(start = 14.dp), verticalAlignment = Alignment.CenterVertically) {
                    Txt(">", T.mono.copy(fontSize = 18.sp, color = C.accent, fontWeight = FontWeight.Bold))
                    Spacer(Modifier.width(10.dp))
                    BasicTextField(
                        value = q,
                        onValueChange = { q = it },
                        modifier = Modifier.weight(1f).focusRequester(fr),
                        textStyle = T.mono.copy(fontSize = 17.sp, color = C.text),
                        singleLine = true,
                        cursorBrush = SolidColor(C.accent),
                        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Go, autoCorrectEnabled = false),
                        keyboardActions = KeyboardActions(onGo = { hits.firstOrNull()?.action?.invoke() }),
                        decorationBox = { inner ->
                            Box {
                                if (q.text.isEmpty()) Txt("notes, commands, #tag, /text", T.mono.copy(fontSize = 17.sp, color = C.textSyntax), maxLines = 1)
                                inner()
                            }
                        },
                    )
                    IconBtn(Icons.close, "Close") { nav.pop() }
                }
                Box(Modifier.fillMaxWidth().height(1.5.dp).background(C.text))
                LazyColumn(Modifier.weight(1f).fillMaxWidth()) {
                    itemsIndexed(hits) { i, h ->
                        val sel = i == 0
                        val fg = if (sel) C.bgApp else C.text
                        Row(
                            Modifier.fillMaxWidth().heightIn(min = 52.dp).background(if (sel) C.text else Color.Transparent)
                                .clickable { h.action() }.padding(horizontal = 14.dp, vertical = 6.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            val prefix = when (h.kind) { Hit.Kind.Command -> "› "; else -> "" }
                            Column(Modifier.weight(1f)) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Txt(prefix + h.main, T.mono.copy(fontSize = 16.sp, color = if (h.kind == Hit.Kind.Tag && !sel) C.accent else fg), maxLines = 1,
                                        modifier = Modifier.weight(1f, fill = false))
                                    if (h.color != null) { Spacer(Modifier.width(8.dp)); Dot(h.color, 7.dp) }
                                }
                                if (h.sub != null) Txt(h.sub, T.monoSmall, color = if (sel) C.bgRaised else C.textMuted, maxLines = 1)
                            }
                            if (h.right != null) Txt(h.right, T.monoSmall, color = if (sel) C.bgRaised else C.textMuted)
                        }
                    }
                    if (hits.isEmpty() && q.text.isNotEmpty()) {
                        item { Txt(if (q.text.startsWith("/")) "No note contains that text" else "No matches", T.label.copy(fontSize = 15.sp), Modifier.padding(16.dp)) }
                    }
                }
            }
        }
    }
    dialog?.invoke()
}
