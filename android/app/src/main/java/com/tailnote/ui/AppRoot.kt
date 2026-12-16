package com.tailnote.ui

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.isImeVisible
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tailnote.TailnoteApp
import com.tailnote.core.NoteDoc
import com.tailnote.core.Vault
import com.tailnote.core.VaultPaths

private var idCounter = 0L
private fun nextId() = ++idCounter

sealed class Screen {
    data class Files(val folder: String) : Screen()
    data class Note(val path: String, val fresh: Boolean = false, val view: Boolean = false, val id: Long = nextId()) : Screen()
    data class Search(val initial: String = "") : Screen()
    object Settings : Screen()
    object Recent : Screen()
    data class History(val path: String) : Screen()
}

/** The back stack and what screens share (current folder, last note). */
class Nav(val app: TailnoteApp) {
    val stack = mutableStateListOf<Screen>(Screen.Files(""))
    val top get() = stack.last()
    /** The note the palette's note commands act on. */
    var lastNote by mutableStateOf<String?>(null)

    fun push(s: Screen) { stack.add(s) }
    fun pop(): Boolean {
        if (stack.size <= 1) return false
        stack.removeAt(stack.size - 1)
        return true
    }
    fun replaceTop(s: Screen) { stack[stack.size - 1] = s }

    /** The folder new notes go to: the open folder, or the open note's folder. */
    fun currentFolder(): String {
        for (s in stack.asReversed()) {
            when (s) {
                is Screen.Files -> return s.folder
                is Screen.Note -> return VaultPaths.parent(s.path)
                else -> {}
            }
        }
        return ""
    }

    fun openNote(path: String, view: Boolean = false) {
        lastNote = path
        app.settings.lastNote = path
        if (top is Screen.Note || top is Screen.History) {
            // Keep one note on the stack at a time below search, etc.
            while (stack.size > 1 && (top is Screen.Note || top is Screen.History || top is Screen.Search)) stack.removeAt(stack.size - 1)
        } else if (top is Screen.Search) {
            stack.removeAt(stack.size - 1)
        }
        push(Screen.Note(path, view = view))
    }

    fun openFolder(folder: String) {
        // Rebuild the drill-down: root, then each level.
        stack.clear()
        stack.add(Screen.Files(""))
        if (folder.isNotEmpty()) {
            val parts = folder.split("/")
            for (i in parts.indices) stack.add(Screen.Files(parts.subList(0, i + 1).joinToString("/")))
        }
    }

    fun newNote(folder: String = currentFolder()) {
        val doc = NoteDoc.empty("")
        doc.created = Vault.nowIso()
        val path = app.vault.createNote(folder, "Untitled", doc.serialize())
        lastNote = path
        if (top is Screen.Search) stack.removeAt(stack.size - 1)
        while (stack.size > 1 && (top is Screen.Note || top is Screen.History)) stack.removeAt(stack.size - 1)
        push(Screen.Note(path, fresh = true))
        app.sync.requestPush()
    }

    /** Re-points stack entries after a rename or move. */
    fun renamed(from: String, to: String) {
        for (i in stack.indices) {
            val s = stack[i]
            stack[i] = when (s) {
                is Screen.Note -> if (s.path == from) s.copy(path = to) else if (s.path.startsWith("$from/")) s.copy(path = to + s.path.substring(from.length)) else s
                is Screen.Files -> if (s.folder == from) s.copy(folder = to) else if (s.folder.startsWith("$from/")) s.copy(folder = to + s.folder.substring(from.length)) else s
                is Screen.History -> if (s.path == from) s.copy(path = to) else s
                else -> s
            }
        }
        if (lastNote == from) lastNote = to
    }
}

fun toast(ctx: Context, text: String) = Toast.makeText(ctx, text, Toast.LENGTH_SHORT).show()

fun copyText(ctx: Context, label: String, text: String) {
    val cm = ctx.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
    cm.setPrimaryClip(ClipData.newPlainText(label, text))
}

@OptIn(ExperimentalLayoutApi::class, ExperimentalFoundationApi::class)
@Composable
fun AppRoot(nav: Nav) {
    val app = nav.app
    BackHandler(enabled = nav.stack.size > 1) { nav.pop() }
    val top = nav.top
    val imeVisible = WindowInsets.isImeVisible
    val showBottom = top is Screen.Files || top is Screen.Recent || (top is Screen.Search && !imeVisible)
    Column(Modifier.fillMaxSize().background(C.bgApp).statusBarsPadding()) {
        Box(Modifier.weight(1f).fillMaxWidth()) {
            when (top) {
                is Screen.Files -> FilesScreen(nav, top.folder)
                is Screen.Note -> androidx.compose.runtime.key(top.id) { NoteScreen(nav, top) }
                is Screen.Search -> SearchScreen(nav, top.initial)
                is Screen.Settings -> SettingsScreen(nav)
                is Screen.Recent -> RecentScreen(nav)
                is Screen.History -> HistoryScreen(nav, top.path)
            }
        }
        if (showBottom) BottomBar(nav)
        else if (top !is Screen.Note) Spacer(Modifier.navigationBarsPadding().imePadding())
    }
}

@Composable
private fun BottomBar(nav: Nav) {
    val top = nav.top
    Column(Modifier.fillMaxWidth().background(C.bgPane)) {
        Box(Modifier.fillMaxWidth().height(1.dp).background(C.border))
        Row(
            Modifier.fillMaxWidth().height(64.dp).padding(horizontal = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceEvenly,
        ) {
            BarItem(Icons.files, "Files", top is Screen.Files) {
                if (top !is Screen.Files) {
                    while (nav.stack.size > 1 && nav.top !is Screen.Files) nav.pop()
                }
            }
            BarItem(Icons.search, "Search", top is Screen.Search) {
                if (top !is Screen.Search) nav.push(Screen.Search())
            }
            Box(
                Modifier
                    .offset(y = (-10).dp)
                    .shadow(8.dp, CircleShape)
                    .size(58.dp)
                    .clip(CircleShape)
                    .background(C.accent)
                    .clickable { nav.newNote() }
                    .semantics { contentDescription = "New note" },
                contentAlignment = Alignment.Center,
            ) { Icon(Icons.plus, C.bgApp, 28.dp) }
            BarItem(Icons.recent, "Recent", top is Screen.Recent) {
                if (top !is Screen.Recent) {
                    while (nav.stack.size > 1 && nav.top !is Screen.Files) nav.pop()
                    nav.push(Screen.Recent)
                }
            }
        }
        Spacer(Modifier.navigationBarsPadding())
    }
}

@Composable
private fun BarItem(icon: androidx.compose.ui.graphics.vector.ImageVector, label: String, active: Boolean, onClick: () -> Unit) {
    Column(
        Modifier.width(72.dp).clip(RoundedCornerShape(10.dp)).clickable(onClick = onClick).padding(vertical = 6.dp)
            .semantics { contentDescription = label },
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Icon(icon, if (active) C.accent else C.textMuted, 24.dp)
        Spacer(Modifier.height(3.dp))
        Txt(label, T.label.copy(fontSize = 12.sp, fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal),
            color = if (active) C.accent else C.textMuted)
    }
}

/** `● Synced · my-pc` (B's sync block). */
@Composable
fun SyncLine(nav: Nav, modifier: Modifier = Modifier) {
    val st by nav.app.sync.status.collectAsState()
    val color = when (st.state) {
        com.tailnote.SyncStatus.State.Synced -> if (st.pending > 0) C.accent else C.ok
        com.tailnote.SyncStatus.State.Syncing -> C.accent
        com.tailnote.SyncStatus.State.Idle -> C.textSyntax
        else -> C.warn
    }
    Row(
        modifier.fillMaxWidth().clickable { nav.push(Screen.Settings) }.padding(horizontal = 16.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Dot(color, 8.dp)
        Spacer(Modifier.width(10.dp))
        val host = nav.app.sync.hubHost()
        Txt(if (host.isEmpty()) st.label() else "${st.label()} · $host", T.monoSmall, maxLines = 1)
    }
}

@Composable
fun ConflictBanner(text: String, actions: List<Pair<String, () -> Unit>>) {
    Column(
        Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 6.dp)
            .clip(RoundedCornerShape(8.dp))
            .background(C.warn.copy(alpha = 0.12f))
            .border(1.dp, C.warn.copy(alpha = 0.6f), RoundedCornerShape(8.dp))
            .padding(12.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Icon(Icons.warning, C.warn, 20.dp)
            Spacer(Modifier.width(10.dp))
            Txt(text, T.ui.copy(fontSize = 14.sp, color = C.text))
        }
        if (actions.isNotEmpty()) {
            Spacer(Modifier.height(6.dp))
            Row {
                for ((label, act) in actions) {
                    Txt(label, T.ui.copy(fontSize = 14.sp, fontWeight = FontWeight.SemiBold), color = C.warn,
                        modifier = Modifier.clip(RoundedCornerShape(6.dp)).clickable(onClick = act).padding(horizontal = 8.dp, vertical = 10.dp))
                }
            }
        }
    }
}

fun LocalContextToast(ctx: Context, s: String) = toast(ctx, s)

@Composable
fun ctx(): Context = LocalContext.current
