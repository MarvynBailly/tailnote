package com.tailnote.ui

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
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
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
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tailnote.BuildConfig
import com.tailnote.core.HubError
import com.tailnote.core.Version
import com.tailnote.core.VaultPaths
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter

@Composable
fun SettingsScreen(nav: Nav) {
    val app = nav.app
    val s = app.settings
    val context = ctx()
    val scope = rememberCoroutineScope()
    var url by remember { mutableStateOf(s.hubUrl) }
    var device by remember { mutableStateOf(s.deviceName) }
    var token by remember { mutableStateOf(s.token) }
    var capture by remember { mutableStateOf(s.captureFolder) }
    var result by remember { mutableStateOf<Pair<Boolean, String>?>(null) }
    var busy by remember { mutableStateOf(false) }
    var license by remember { mutableStateOf(false) }
    val status by app.sync.status.collectAsState()

    fun save(): Boolean {
        val hubChanged = url.trim() != s.hubUrl
        val changed = hubChanged || device.trim() != s.deviceName || token.trim() != s.token
        s.hubUrl = url.ifBlank { com.tailnote.Settings.DEFAULT_HUB }
        s.deviceName = device.ifBlank { com.tailnote.Settings.defaultDevice() }
        s.token = token
        s.captureFolder = capture.ifBlank { "Inbox" }
        if (changed) app.sync.reconfigure(hubChanged)
        return changed
    }

    Column(Modifier.fillMaxSize()) {
        TopBar {
            IconBtn(Icons.back, "Back") { save(); nav.pop() }
            Txt("Settings", T.ui.copy(fontSize = 20.sp, fontWeight = FontWeight.SemiBold), Modifier.weight(1f))
        }
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(20.dp)) {
            Label("Hub URL")
            Input(url, { url = it }, placeholder = com.tailnote.Settings.DEFAULT_HUB, mono = true, onDone = { save() })
            Hint("The hub on your tailnet. Tailscale must be on for this phone.")
            Spacer(Modifier.height(18.dp))
            Label("Device name")
            Input(device, { device = it }, placeholder = com.tailnote.Settings.defaultDevice(), mono = true, onDone = { save() })
            Hint("Shown in version history and in conflict copy names.")
            Spacer(Modifier.height(18.dp))
            Label("Token")
            Input(token, { token = it }, placeholder = "none", mono = true, password = true, onDone = { save() })
            Hint("Only if the hub was started with a token.")
            Spacer(Modifier.height(18.dp))
            Label("Quick capture folder")
            Input(capture, { capture = it }, placeholder = "Inbox", mono = true, onDone = { save() })
            Spacer(Modifier.height(22.dp))
            Row(verticalAlignment = Alignment.CenterVertically) {
                Btn("Test connection", primary = true, enabled = !busy) {
                    save()
                    busy = true
                    scope.launch {
                        result = withContext(Dispatchers.IO) {
                            try {
                                val i = app.sync.client().info()
                                true to "Connected: ${i.optString("name")} ${i.optString("version")}, protocol ${i.optInt("protocol")}, seq ${i.optLong("seq")}" +
                                    (if (i.optBoolean("auth")) ", token required" else "")
                            } catch (e: HubError) {
                                false to (if (e.status == 401) "The hub wants a token (or this one is wrong)." else "Hub error: ${e.message}")
                            } catch (e: Exception) {
                                false to "Could not reach ${app.sync.hubHost()}: ${e.message ?: e.javaClass.simpleName}" +
                                    "\nIs Tailscale on, and is the hub running?"
                            }
                        }
                        busy = false
                    }
                }
                Spacer(Modifier.width(12.dp))
                Btn("Sync now", enabled = !busy) {
                    save()
                    scope.launch { toast(context, app.sync.syncNow() ?: "Synced") }
                }
            }
            result?.let { (ok, msg) ->
                Spacer(Modifier.height(12.dp))
                Row(verticalAlignment = Alignment.Top) {
                    Box(Modifier.padding(top = 7.dp)) { Dot(if (ok) C.ok else C.warn, 8.dp) }
                    Spacer(Modifier.width(10.dp))
                    Txt(msg, T.ui.copy(fontSize = 15.sp, color = C.textBody))
                }
            }
            Spacer(Modifier.height(24.dp))
            Box(Modifier.fillMaxWidth().height(1.dp).background(C.border))
            Spacer(Modifier.height(14.dp))
            Label("Status")
            Txt(app.sync.hubHost().let { if (it.isEmpty()) status.label() else "${status.label()} · $it" }, T.mono.copy(fontSize = 15.sp))
            if (status.message.isNotEmpty() && status.state != com.tailnote.SyncStatus.State.Synced) {
                Txt(status.message, T.monoSmall)
            }
            Spacer(Modifier.height(6.dp))
            Txt("Syncs while the app is open, every 15 minutes in the background when there is a network, and on Sync now.", T.label)
            Spacer(Modifier.height(24.dp))
            Txt("Tailnote ${BuildConfig.VERSION_NAME}", T.label)
            Txt("Fonts: IBM Plex Sans and IBM Plex Mono, SIL Open Font License 1.1", T.label.copy(color = C.accent),
                Modifier.clickable { license = !license }.padding(vertical = 8.dp))
            if (license) {
                val text = remember { try { context.assets.open("IBM-Plex-OFL.txt").bufferedReader().readText() } catch (_: Exception) { "" } }
                Txt(text, T.monoSmall.copy(fontSize = 12.sp))
            }
        }
    }
}

@Composable
private fun Label(t: String) {
    Txt(t, T.ui.copy(fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = C.textMuted), Modifier.padding(bottom = 6.dp))
}

@Composable
private fun Hint(t: String) {
    Txt(t, T.label.copy(fontSize = 13.sp), Modifier.padding(top = 5.dp))
}

private val timeFmt = DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm").withZone(ZoneId.systemDefault())

fun relTime(ms: Long): String {
    val d = (System.currentTimeMillis() - ms) / 1000
    return when {
        d < 60 -> "just now"
        d < 3600 -> "${d / 60} min ago"
        d < 86400 -> "${d / 3600} h ago"
        d < 7 * 86400 -> "${d / 86400} d ago"
        else -> timeFmt.format(Instant.ofEpochMilli(ms))
    }
}

@Composable
fun RecentScreen(nav: Nav) {
    val app = nav.app
    val notes by app.notes.collectAsState()
    val recent = remember(notes) { app.index.recent(100) }
    Column(Modifier.fillMaxSize()) {
        TopBar {
            Spacer(Modifier.width(12.dp))
            Txt("Recent", T.ui.copy(fontSize = 20.sp, fontWeight = FontWeight.SemiBold), Modifier.weight(1f))
            IconBtn(Icons.search, "Search") { nav.push(Screen.Search()) }
        }
        LazyColumn(Modifier.weight(1f)) {
            items(recent, key = { it.path }) { n ->
                Row(
                    Modifier.fillMaxWidth().heightIn(min = 64.dp).background(if (n.path == nav.lastNote) C.bgSelected else Color.Transparent)
                        .clickable { nav.openNote(n.path) }.padding(horizontal = 16.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Column(Modifier.weight(1f)) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Txt(n.title, T.ui.copy(fontSize = 16.sp, fontWeight = FontWeight.Medium), maxLines = 1,
                                color = if (n.isConflict) C.warn else C.text, modifier = Modifier.weight(1f, fill = false))
                            C.note(n.color)?.let { Spacer(Modifier.width(8.dp)); Dot(it, 7.dp) }
                            if (n.pinned) { Spacer(Modifier.width(6.dp)); Icon(Icons.pin, C.textMuted, 14.dp) }
                        }
                        Txt((if (n.folder.isEmpty()) "" else n.folder + " · ") + n.preview.ifEmpty { " " }, T.label, maxLines = 1)
                    }
                    Spacer(Modifier.width(10.dp))
                    Txt(relTime(n.modified), T.monoSmall.copy(fontSize = 12.sp))
                }
            }
            if (recent.isEmpty()) item { Txt("No notes yet.", T.label.copy(fontSize = 15.sp), Modifier.padding(20.dp)) }
        }
        Box(Modifier.fillMaxWidth().height(1.dp).background(C.border))
        SyncLine(nav)
    }
}

/** Version history from the hub; pick one to read it; Restore puts it back as a new edit. */
@Composable
fun HistoryScreen(nav: Nav, path: String) {
    val app = nav.app
    val context = ctx()
    val scope = rememberCoroutineScope()
    var versions by remember { mutableStateOf<List<Version>?>(null) }
    var error by remember { mutableStateOf<String?>(null) }
    var selected by remember { mutableStateOf<Version?>(null) }
    var content by remember { mutableStateOf<String?>(null) }
    var confirm by remember { mutableStateOf(false) }

    LaunchedEffect(path) {
        withContext(Dispatchers.IO) {
            try {
                versions = app.sync.client().history(path)
            } catch (e: HubError) {
                error = "The hub answered: ${e.message}"
            } catch (e: Exception) {
                error = if (!app.sync.hasNetwork()) "History needs the hub, and this phone is offline."
                else "History needs the hub, and ${app.sync.hubHost()} can't be reached."
            }
        }
    }
    LaunchedEffect(selected) {
        val v = selected ?: return@LaunchedEffect
        content = null
        content = withContext(Dispatchers.IO) {
            try {
                if (v.deleted) "(deleted in this version)" else app.sync.client().getFile(path, v.rev)?.first?.toString(Charsets.UTF_8) ?: "(not found)"
            } catch (e: Exception) {
                "Could not load this version: ${e.message}"
            }
        }
    }

    Column(Modifier.fillMaxSize().background(C.bgEditor)) {
        TopBar {
            IconBtn(Icons.back, "Back") { if (selected != null) selected = null else nav.pop() }
            Column(Modifier.weight(1f)) {
                Txt(if (selected == null) "History" else "Version", T.ui.copy(fontSize = 18.sp, fontWeight = FontWeight.SemiBold))
                Txt(path, T.monoSmall, maxLines = 1)
            }
            val sel = selected
            if (sel != null && !sel.deleted) {
                Btn("Restore", primary = true, enabled = content != null, modifier = Modifier.padding(end = 8.dp)) { confirm = true }
            }
        }
        val sel = selected
        if (sel == null) {
            when {
                error != null -> Txt(error!!, T.ui.copy(color = C.warn), Modifier.padding(20.dp))
                versions == null -> Txt("Loading versions…", T.label.copy(fontSize = 15.sp), Modifier.padding(20.dp))
                versions!!.isEmpty() -> Txt("No versions yet. The hub records a version about 20 seconds after a change.",
                    T.label.copy(fontSize = 15.sp), Modifier.padding(20.dp))
                else -> LazyColumn(Modifier.weight(1f)) {
                    items(versions!!) { v ->
                        Row(
                            Modifier.fillMaxWidth().heightIn(min = 60.dp).clickable { selected = v }.padding(horizontal = 16.dp, vertical = 8.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Column(Modifier.weight(1f)) {
                                Txt(formatIso(v.time), T.mono.copy(fontSize = 16.sp))
                                Txt(v.device + if (v.deleted) " · deleted" else "", T.label)
                            }
                            Icon(Icons.chevronRight, C.textMuted, 20.dp)
                        }
                        Box(Modifier.fillMaxWidth().height(1.dp).background(C.border))
                    }
                }
            }
        } else {
            Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(20.dp)) {
                Txt("${formatIso(sel.time)} · ${sel.device}", T.monoSmall.copy(fontSize = 14.sp))
                Spacer(Modifier.height(12.dp))
                val c = content
                if (c == null) Txt("Loading…", T.label) else {
                    val body = com.tailnote.core.NoteDoc.parse(c).body
                    val env = MdEnv(path, { com.tailnote.core.Links.resolve(it, path, app.index.allNotePaths()) != null },
                        { Ops.openWikiLink(nav, it, path) }, { Ops.openUrl(context, it) },
                        { l -> Ops.resolveImage(l, path)?.let { app.vault.file(it) } })
                    MarkdownView(body, env, Modifier.fillMaxWidth())
                }
            }
        }
    }
    if (confirm) {
        val sel2 = selected
        Confirm("Restore this version?", "It replaces the current text as a new edit. The current text stays in the history.", "Restore",
            { confirm = false }) {
            confirm = false
            val c = content ?: return@Confirm
            if (sel2 == null) return@Confirm
            scope.launch {
                withContext(Dispatchers.IO) {
                    if (app.vault.exists(path)) app.vault.write(path, c.toByteArray())
                    else app.vault.write(path, c.toByteArray())
                }
                app.sync.requestPush(0)
                toast(context, "Restored the version from ${formatIso(sel2.time)}")
                nav.pop()
            }
        }
    }
}

fun formatIso(iso: String): String = try {
    timeFmt.format(Instant.parse(iso))
} catch (_: Exception) {
    iso
}

@Suppress("unused")
private fun unusedTitle(p: String) = VaultPaths.title(p)
