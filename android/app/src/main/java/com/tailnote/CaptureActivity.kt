package com.tailnote

import android.content.Intent
import android.graphics.Color as AColor
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tailnote.core.NoteDoc
import com.tailnote.core.Vault
import com.tailnote.core.VaultPaths
import com.tailnote.ui.Btn
import com.tailnote.ui.C
import com.tailnote.ui.FolderPicker
import com.tailnote.ui.Icon
import com.tailnote.ui.IconBtn
import com.tailnote.ui.Icons
import com.tailnote.ui.Ops
import com.tailnote.ui.T
import com.tailnote.ui.TopBar
import com.tailnote.ui.Txt
import com.tailnote.ui.toast
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** Quick capture (C's phone capture): a text box, `→ Inbox ▾`, a photo button and Save. */
class CaptureActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(SystemBarStyle.dark(AColor.TRANSPARENT), SystemBarStyle.dark(AColor.TRANSPARENT))
        super.onCreate(savedInstanceState)
        val shared = if (intent?.action == Intent.ACTION_SEND) {
            listOfNotNull(intent.getStringExtra(Intent.EXTRA_SUBJECT), intent.getStringExtra(Intent.EXTRA_TEXT)).joinToString("\n")
        } else ""
        setContent { CaptureScreen(shared) { finish() } }
    }

    override fun onStart() {
        super.onStart()
        app.sync.onForeground()
    }

    override fun onStop() {
        super.onStop()
        app.sync.onBackground()
    }
}

/** Splits captured text into a title (the first line) and a body (the rest). */
fun splitCapture(text: String): Pair<String, String> {
    val t = text.trim('\n', ' ')
    val nl = t.indexOf('\n')
    val first = (if (nl < 0) t else t.substring(0, nl)).trim().trimStart('#', ' ')
    val rest = if (nl < 0) "" else t.substring(nl + 1).trimStart('\n')
    return first to rest
}

@Composable
private fun CaptureScreen(initial: String, close: () -> Unit) {
    val context = androidx.compose.ui.platform.LocalContext.current
    val app = context.app
    val scope = rememberCoroutineScope()
    var text by remember { mutableStateOf(initial) }
    var folder by remember { mutableStateOf(app.settings.captureFolder) }
    var images by remember { mutableStateOf(listOf<String>()) }
    var picking by remember { mutableStateOf(false) }
    val fr = remember { FocusRequester() }

    val picker = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        if (uri != null) scope.launch {
            val md = withContext(Dispatchers.IO) { Ops.importImage(context, app, uri) }
            if (md == null) toast(context, "Could not read that image") else images = images + md
        }
    }

    fun save() {
        if (text.isBlank() && images.isEmpty()) { close(); return }
        val (title, body) = splitCapture(text)
        val doc = NoteDoc.empty("")
        doc.created = Vault.nowIso()
        val fullBody = (body.trimEnd() + (if (images.isNotEmpty()) "\n\n" + images.joinToString("\n") else "")).trim('\n') + "\n"
        val target = folder.trim('/', ' ')
        app.vault.ensureFolder(target)
        val real = app.vault.existingCase(target) ?: target
        val p = app.vault.createNote(real, title.ifBlank { "Quick note" }, doc.withBody(fullBody).serialize())
        app.sync.requestPush(0)
        toast(context, "Saved to ${real.ifEmpty { "/" }}: ${VaultPaths.title(p)}")
        close()
    }

    LaunchedEffect(Unit) { try { fr.requestFocus() } catch (_: Exception) {} }

    Column(Modifier.fillMaxSize().background(C.bgApp).statusBarsPadding().imePadding()) {
        TopBar {
            IconBtn(Icons.close, "Close") { close() }
            Txt("Quick note", T.ui.copy(fontSize = 20.sp, fontWeight = FontWeight.SemiBold), Modifier.weight(1f))
        }
        Column(Modifier.weight(1f).fillMaxWidth().background(C.bgEditor).verticalScroll(rememberScrollState())) {
            BasicTextField(
                value = text,
                onValueChange = { text = it },
                modifier = Modifier.fillMaxWidth().heightIn(min = 220.dp).padding(20.dp).focusRequester(fr),
                textStyle = T.body.copy(fontSize = 18.sp, lineHeight = 27.sp),
                cursorBrush = SolidColor(C.accent),
                keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
                decorationBox = { inner ->
                    Box {
                        if (text.isEmpty()) Txt("What's on your mind? The first line becomes the title.", T.body.copy(fontSize = 18.sp, color = C.textSyntax))
                        inner()
                    }
                },
            )
            if (images.isNotEmpty()) {
                Txt("${images.size} ${if (images.size == 1) "photo" else "photos"} attached", T.label, Modifier.padding(horizontal = 20.dp))
            }
        }
        Box(Modifier.fillMaxWidth().height(1.dp).background(C.border))
        Row(
            Modifier.fillMaxWidth().background(C.bgPane).padding(horizontal = 12.dp, vertical = 8.dp).navigationBarsPadding(),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Row(
                Modifier.clip(RoundedCornerShape(6.dp)).border(1.dp, C.borderControl, RoundedCornerShape(6.dp))
                    .clickable { picking = true }.heightIn(min = 44.dp).padding(horizontal = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Txt("→ ", T.mono.copy(color = C.accent))
                Txt(folder.ifEmpty { "/" }, T.mono, maxLines = 1)
                Spacer(Modifier.width(4.dp))
                Icon(Icons.chevronDown, C.textMuted, 18.dp)
            }
            Spacer(Modifier.width(4.dp))
            IconBtn(Icons.image, "Add photo") { picker.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) }
            Spacer(Modifier.weight(1f))
            Btn("Save", primary = true) { save() }
        }
    }
    if (picking) {
        val folders = remember {
            (app.vault.allFolders().filter { !VaultPaths.isHiddenPath(it) } + app.settings.captureFolder).distinct().sortedBy { it.lowercase() }
        }
        FolderPicker("Save to", folders, folder, { picking = false }) { picking = false; folder = it }
    }
}
