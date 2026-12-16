package com.tailnote.ui

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.horizontalScroll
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
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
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
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tailnote.core.NoteMeta
import com.tailnote.core.VaultPaths
import kotlinx.coroutines.launch

data class TreeRow(
    val name: String,
    val path: String,
    val isDir: Boolean,
    val note: NoteMeta? = null,
)

fun listFolder(nav: Nav, folder: String, notes: Map<String, NoteMeta>): List<TreeRow> {
    val items = nav.app.vault.list(folder).filter { !VaultPaths.isHiddenName(it.name) }
    val rows = items.map { TreeRow(it.name, it.path, it.isDir, if (!it.isDir) notes[it.path] else null) }
    val pinned = rows.filter { it.note?.pinned == true }.sortedBy { it.name.lowercase() }
    val dirs = rows.filter { it.isDir }.sortedBy { it.name.lowercase() }
    val files = rows.filter { !it.isDir && it.note?.pinned != true }.sortedBy { it.name.lowercase() }
    return pinned + dirs + files
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
fun FilesScreen(nav: Nav, folder: String) {
    val app = nav.app
    val context = ctx()
    val scope = rememberCoroutineScope()
    val version by app.vaultVersion.collectAsState()
    val notes by app.notes.collectAsState()
    val rows = remember(folder, version, notes) { listFolder(nav, folder, notes) }
    var menuFor by remember { mutableStateOf<TreeRow?>(null) }
    var topMenu by remember { mutableStateOf(false) }
    var dialog by remember { mutableStateOf<(@Composable () -> Unit)?>(null) }

    // The folder may have vanished (deleted or moved on another device).
    LaunchedEffect(folder, version) {
        if (folder.isNotEmpty() && !app.vault.isDir(folder)) nav.pop()
    }

    fun newFolderIn(parent: String) {
        dialog = {
            TextPrompt("New folder", "", "Create", placeholder = "Folder name", onDismiss = { dialog = null }) { name ->
                dialog = null
                val p = app.vault.createFolder(parent, name)
                app.sync.requestPush()
                toast(context, "Created ${VaultPaths.name(p)}/")
            }
        }
    }

    Column(Modifier.fillMaxSize()) {
        TopBar {
            if (folder.isEmpty()) {
                Spacer(Modifier.width(12.dp))
                Txt("Tailnote", T.ui.copy(fontSize = 21.sp, fontWeight = FontWeight.SemiBold), Modifier.weight(1f))
            } else {
                IconBtn(Icons.back, "Up") { nav.pop() }
                Breadcrumb(folder, Modifier.weight(1f)) { nav.openFolder(it) }
            }
            IconBtn(Icons.search, "Search") { nav.push(Screen.Search()) }
            IconBtn(Icons.more, "More") { topMenu = true }
        }
        LazyColumn(Modifier.weight(1f).fillMaxWidth().background(C.bgApp)) {
            if (folder.isNotEmpty()) {
                item("..") {
                    TreeLine("..", C.textMuted, selected = false, onClick = { nav.pop() }, onLong = null)
                }
            }
            items(rows, key = { it.path }) { r ->
                val selected = !r.isDir && r.path == nav.lastNote
                val conflict = r.note?.isConflict == true
                val color = when {
                    r.isDir -> C.text
                    conflict -> C.warn
                    r.note != null -> C.text
                    else -> C.textMuted
                }
                TreeLine(
                    text = if (r.isDir) "▸ ${r.name}/" else r.name,
                    color = color,
                    selected = selected,
                    dot = C.note(r.note?.color),
                    pinned = r.note?.pinned == true,
                    onClick = {
                        when {
                            r.isDir -> nav.push(Screen.Files(r.path))
                            VaultPaths.isNote(r.path) -> nav.openNote(r.path)
                            else -> Ops.openExternally(context, app, r.path)
                        }
                    },
                    onLong = { menuFor = r },
                )
            }
            if (rows.isEmpty()) {
                item {
                    Txt(
                        if (folder.isEmpty()) "No notes yet. Tap + to write one, or set the hub in Settings to sync."
                        else "Empty folder. Tap + to add a note here.",
                        T.label.copy(fontSize = 15.sp), Modifier.padding(20.dp),
                    )
                }
            }
            item { Spacer(Modifier.height(24.dp)) }
        }
        Box(Modifier.fillMaxWidth().height(1.dp).background(C.border))
        SyncLine(nav, Modifier.background(C.bgApp))
    }

    if (topMenu) {
        SheetMenu(if (folder.isEmpty()) "/" else "$folder/", listOf(
            MenuItem("New note here", Icons.note) { nav.newNote(folder) },
            MenuItem("New folder here", Icons.folderPlus) { newFolderIn(folder) },
            MenuItem("Quick capture", Icons.plus) {
                context.startActivity(android.content.Intent(context, com.tailnote.CaptureActivity::class.java))
            },
            MenuItem("Sync now", Icons.sync) {
                scope.launch { toast(context, app.sync.syncNow() ?: "Synced") }
            },
            MenuItem("Settings", Icons.settings) { nav.push(Screen.Settings) },
        )) { topMenu = false }
    }

    menuFor?.let { r ->
        val items = ArrayList<MenuItem>()
        val here = if (r.isDir) r.path else VaultPaths.parent(r.path)
        items += MenuItem("New note here", Icons.note) { nav.newNote(here) }
        items += MenuItem("New folder here", Icons.folderPlus) { newFolderIn(here) }
        items += MenuItem("Rename", Icons.rename) {
            dialog = {
                val initial = if (VaultPaths.isNote(r.name)) VaultPaths.title(r.path) else r.name
                TextPrompt("Rename", initial, "Rename", onDismiss = { dialog = null }) { v ->
                    dialog = null
                    val to = if (r.isDir) Ops.renameFolder(app, r.path, v) else if (VaultPaths.isNote(r.path)) Ops.renameNote(app, r.path, v)
                    else {
                        val t = VaultPaths.join(VaultPaths.parent(r.path), VaultPaths.sanitizeTitle(v, 0))
                        if (app.vault.move(r.path, t)) { app.sync.requestPush(); t } else null
                    }
                    if (to != null) nav.renamed(r.path, to)
                }
            }
        }
        items += MenuItem("Move to…", Icons.move) {
            dialog = {
                FolderPicker("Move ${r.name} to", app.vault.allFolders().filter { !VaultPaths.isHiddenPath(it) && it != r.path && !it.startsWith(r.path + "/") }.sortedBy { it.lowercase() },
                    VaultPaths.parent(r.path), onDismiss = { dialog = null }) { dest ->
                    dialog = null
                    val to = Ops.moveTo(app, r.path, dest)
                    if (to != null) { nav.renamed(r.path, to); toast(context, "Moved to ${dest.ifEmpty { "/" }}") }
                }
            }
        }
        if (r.note != null) {
            items += MenuItem("Color", Icons.palette) {
                dialog = {
                    ColorPicker(r.note.color, { dialog = null }) { c ->
                        dialog = null
                        Ops.editMeta(app, r.path) { it.color = c }
                    }
                }
            }
            items += MenuItem(if (r.note.pinned) "Unpin" else "Pin", Icons.pin) {
                Ops.editMeta(app, r.path) { it.pinned = !r.note.pinned }
            }
        }
        items += MenuItem("Delete", Icons.trash, danger = true) {
            dialog = {
                Confirm("Delete", if (r.isDir) "Delete ${r.name}/ and everything in it?" else "Delete ${r.name}?", "Delete",
                    onDismiss = { dialog = null }) {
                    dialog = null
                    Ops.delete(app, r.path)
                }
            }
        }
        items += MenuItem("Copy path", Icons.copy) { copyText(context, "path", r.path); toast(context, "Copied ${r.path}") }
        SheetMenu(if (r.isDir) r.path + "/" else r.path, items) { menuFor = null }
    }
    dialog?.invoke()
}

@Composable
fun Breadcrumb(folder: String, modifier: Modifier = Modifier, onOpen: (String) -> Unit) {
    val parts = folder.split("/")
    val scroll = rememberScrollState()
    LaunchedEffect(folder) { scroll.scrollTo(scroll.maxValue) }
    Row(modifier.horizontalScroll(scroll), verticalAlignment = Alignment.CenterVertically) {
        Txt("~", T.mono.copy(color = C.textMuted), Modifier.clip(RoundedCornerShape(4.dp)).clickable { onOpen("") }.padding(horizontal = 4.dp, vertical = 8.dp))
        for (i in parts.indices) {
            Txt("/", T.mono.copy(color = C.textSyntax))
            val last = i == parts.size - 1
            Txt(
                parts[i],
                T.mono.copy(color = if (last) C.text else C.textMuted, fontWeight = if (last) FontWeight.SemiBold else FontWeight.Normal),
                Modifier.clip(RoundedCornerShape(4.dp)).clickable { onOpen(parts.subList(0, i + 1).joinToString("/")) }
                    .padding(horizontal = 4.dp, vertical = 8.dp),
                maxLines = 1,
            )
        }
        Spacer(Modifier.width(8.dp))
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
fun TreeLine(
    text: String,
    color: Color,
    selected: Boolean,
    dot: Color? = null,
    pinned: Boolean = false,
    sub: String? = null,
    onClick: () -> Unit,
    onLong: (() -> Unit)?,
) {
    val fg = if (selected) C.bgApp else color
    Row(
        Modifier
            .fillMaxWidth()
            .heightIn(min = 48.dp)
            .background(if (selected) C.text else Color.Transparent)
            .combinedClickable(onClick = onClick, onLongClick = onLong)
            .padding(start = 16.dp, end = 16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f, fill = false)) {
            Txt(text, T.mono.copy(fontSize = 16.sp), color = fg, maxLines = 1)
            if (sub != null) Txt(sub, T.monoSmall, color = if (selected) C.bgRaised else C.textMuted, maxLines = 1)
        }
        if (dot != null) {
            Spacer(Modifier.width(10.dp)); Dot(dot, 7.dp)
        }
        if (pinned) {
            Spacer(Modifier.width(8.dp)); Icon(Icons.pin, if (selected) C.bgApp else C.textMuted, 15.dp)
        }
    }
}
