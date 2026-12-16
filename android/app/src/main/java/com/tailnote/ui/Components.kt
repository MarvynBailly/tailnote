package com.tailnote.ui

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicText
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ColorFilter
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.rememberVectorPainter
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.tailnote.core.NoteDoc

@Composable
fun Icon(v: ImageVector, tint: Color = C.text, size: Dp = 24.dp, modifier: Modifier = Modifier) {
    Image(rememberVectorPainter(v), null, modifier.size(size), colorFilter = ColorFilter.tint(tint))
}

/** A 48 dp touch target with a thin icon. */
@Composable
fun IconBtn(v: ImageVector, desc: String, tint: Color = C.text, enabled: Boolean = true, onClick: () -> Unit) {
    Box(
        Modifier
            .size(48.dp)
            .clip(CircleShape)
            .clickable(enabled = enabled, onClick = onClick)
            .semantics { contentDescription = desc },
        contentAlignment = Alignment.Center,
    ) {
        Icon(v, if (enabled) tint else C.textSyntax.copy(alpha = 0.5f))
    }
}

@Composable
fun Txt(
    text: String,
    style: TextStyle = T.ui,
    modifier: Modifier = Modifier,
    color: Color = Color.Unspecified,
    maxLines: Int = Int.MAX_VALUE,
) {
    BasicText(
        text,
        modifier,
        style = if (color != Color.Unspecified) style.copy(color = color) else style,
        maxLines = maxLines,
        overflow = TextOverflow.Ellipsis,
    )
}

@Composable
fun TopBar(content: @Composable androidx.compose.foundation.layout.RowScope.() -> Unit) {
    Column(Modifier.fillMaxWidth().background(C.bgApp)) {
        Row(
            Modifier.fillMaxWidth().height(56.dp).padding(horizontal = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
            content = content,
        )
        Box(Modifier.fillMaxWidth().height(1.dp).background(C.border))
    }
}

@Composable
fun Btn(text: String, primary: Boolean = false, enabled: Boolean = true, modifier: Modifier = Modifier, onClick: () -> Unit) {
    val bg = if (primary) C.accent else C.bgRaised
    val fg = if (primary) C.bgApp else C.text
    Box(
        modifier
            .heightIn(min = 48.dp)
            .clip(RoundedCornerShape(6.dp))
            .background(if (enabled) bg else C.bgRaised)
            .border(1.dp, if (primary) bg else C.borderControl, RoundedCornerShape(6.dp))
            .clickable(enabled = enabled, onClick = onClick)
            .padding(horizontal = 18.dp),
        contentAlignment = Alignment.Center,
    ) {
        Txt(text, T.ui.copy(fontWeight = FontWeight.SemiBold, fontSize = 15.sp), color = if (enabled) fg else C.textSyntax)
    }
}

@Composable
fun Input(
    value: String,
    onChange: (String) -> Unit,
    modifier: Modifier = Modifier,
    placeholder: String = "",
    mono: Boolean = false,
    password: Boolean = false,
    singleLine: Boolean = true,
    imeAction: ImeAction = ImeAction.Done,
    onDone: () -> Unit = {},
    focusRequester: FocusRequester? = null,
    capitalize: Boolean = false,
) {
    var tfv by remember { mutableStateOf(TextFieldValue(value, TextRange(value.length))) }
    if (tfv.text != value) tfv = TextFieldValue(value, TextRange(value.length))
    val style = (if (mono) T.mono else T.ui).copy(color = C.text)
    BasicTextField(
        value = tfv,
        onValueChange = { tfv = it; if (it.text != value) onChange(it.text) },
        modifier = modifier
            .fillMaxWidth()
            .let { if (focusRequester != null) it.focusRequester(focusRequester) else it }
            .clip(RoundedCornerShape(6.dp))
            .background(C.bgApp)
            .border(1.dp, C.borderControl, RoundedCornerShape(6.dp))
            .padding(horizontal = 12.dp, vertical = 13.dp),
        textStyle = style,
        singleLine = singleLine,
        cursorBrush = SolidColor(C.accent),
        visualTransformation = if (password) PasswordVisualTransformation() else VisualTransformation.None,
        keyboardOptions = KeyboardOptions(
            imeAction = imeAction,
            capitalization = if (capitalize) KeyboardCapitalization.Sentences else KeyboardCapitalization.None,
            autoCorrectEnabled = !mono && !password,
        ),
        keyboardActions = KeyboardActions(onDone = { onDone() }, onGo = { onDone() }, onSearch = { onDone() }),
        decorationBox = { inner ->
            Box {
                if (value.isEmpty()) Txt(placeholder, style.copy(color = C.textSyntax))
                inner()
            }
        },
    )
}

/** The C-style box: `bg.pane`, 1.5 dp text-colored border, a hard 8 dp offset shadow. */
@Composable
fun HardBox(modifier: Modifier = Modifier, content: @Composable BoxScope.() -> Unit) {
    Box(modifier) {
        Box(Modifier.matchParentSize().offset(8.dp, 8.dp).background(Color.Black))
        Box(
            Modifier.matchParentSize().background(C.bgPane).border(1.5.dp, C.text),
        )
        Box(Modifier.padding(1.5.dp), content = content)
    }
}

@Composable
fun TnDialog(title: String, onDismiss: () -> Unit, content: @Composable ColumnScope.() -> Unit) {
    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Box(Modifier.fillMaxWidth().padding(horizontal = 20.dp).imePadding()) {
            HardBox(Modifier.fillMaxWidth()) {
                Column(Modifier.fillMaxWidth().padding(18.dp)) {
                    Txt(title, T.ui.copy(fontSize = 18.sp, fontWeight = FontWeight.SemiBold))
                    Spacer(Modifier.height(14.dp))
                    content()
                }
            }
        }
    }
}

@Composable
fun TextPrompt(
    title: String,
    initial: String,
    confirm: String,
    placeholder: String = "",
    mono: Boolean = false,
    validate: (String) -> String? = { null },
    onDismiss: () -> Unit,
    onConfirm: (String) -> Unit,
) {
    var v by remember { mutableStateOf(initial) }
    val fr = remember { FocusRequester() }
    val err = validate(v)
    TnDialog(title, onDismiss) {
        Input(v, { v = it }, placeholder = placeholder, mono = mono, focusRequester = fr, capitalize = !mono,
            onDone = { if (err == null && v.isNotBlank()) onConfirm(v.trim()) })
        if (err != null && v.isNotEmpty()) {
            Spacer(Modifier.height(6.dp)); Txt(err, T.label.copy(color = C.warn))
        }
        Spacer(Modifier.height(16.dp))
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
            Btn("Cancel", onClick = onDismiss)
            Spacer(Modifier.width(10.dp))
            Btn(confirm, primary = true, enabled = err == null && v.isNotBlank()) { onConfirm(v.trim()) }
        }
    }
    LaunchedEffect(Unit) { try { fr.requestFocus() } catch (_: Exception) {} }
}

@Composable
fun Confirm(title: String, text: String, confirm: String, onDismiss: () -> Unit, onConfirm: () -> Unit) {
    TnDialog(title, onDismiss) {
        Txt(text, T.ui.copy(color = C.textBody))
        Spacer(Modifier.height(18.dp))
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
            Btn("Cancel", onClick = onDismiss)
            Spacer(Modifier.width(10.dp))
            Btn(confirm, primary = true, onClick = onConfirm)
        }
    }
}

data class MenuItem(val label: String, val icon: ImageVector? = null, val danger: Boolean = false, val action: () -> Unit)

/** A menu that rises from the bottom (long-press menus, the editor's ⋯ menu). */
@Composable
fun SheetMenu(title: String?, items: List<MenuItem>, onDismiss: () -> Unit) {
    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Box(
            Modifier.fillMaxSize().clickable(remember { MutableInteractionSource() }, null, onClick = onDismiss),
            contentAlignment = Alignment.BottomCenter,
        ) {
            Column(
                Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(topStart = 14.dp, topEnd = 14.dp))
                    .background(C.bgPane)
                    .border(1.dp, C.borderControl, RoundedCornerShape(topStart = 14.dp, topEnd = 14.dp))
                    .clickable(remember { MutableInteractionSource() }, null) {}
                    .navigationBarsPadding()
                    .padding(vertical = 8.dp),
            ) {
                if (title != null) {
                    Txt(title, T.monoSmall.copy(fontSize = 14.sp), Modifier.padding(horizontal = 20.dp, vertical = 10.dp), maxLines = 1)
                    Box(Modifier.fillMaxWidth().height(1.dp).background(C.border))
                }
                LazyColumn(Modifier.heightIn(max = 520.dp)) {
                    items(items) { it ->
                        Row(
                            Modifier.fillMaxWidth().heightIn(min = 52.dp).clickable { onDismiss(); it.action() }
                                .padding(horizontal = 20.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            if (it.icon != null) {
                                Icon(it.icon, if (it.danger) C.noteColors["red"]!! else C.textMuted, 22.dp)
                                Spacer(Modifier.width(16.dp))
                            }
                            Txt(it.label, T.ui.copy(fontSize = 16.sp), color = if (it.danger) C.noteColors["red"]!! else C.text)
                        }
                    }
                }
            }
        }
    }
}

@Composable
fun ColorPicker(current: String?, onDismiss: () -> Unit, onPick: (String?) -> Unit) {
    TnDialog("Color", onDismiss) {
        val all = listOf<String?>(null) + NoteDoc.COLORS
        for (row in all.chunked(5)) {
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                for (c in row) {
                    Column(
                        Modifier.width(56.dp).clip(RoundedCornerShape(8.dp)).clickable { onPick(c) }.padding(vertical = 8.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                    ) {
                        Box(
                            Modifier.size(30.dp).clip(CircleShape)
                                .background(C.note(c) ?: C.bgApp)
                                .border(if (c == current) 2.5.dp else 1.dp, if (c == current) C.text else C.borderControl, CircleShape),
                        )
                        Spacer(Modifier.height(4.dp))
                        Txt(c ?: "none", T.label.copy(fontSize = 12.sp))
                    }
                }
                repeat(5 - row.size) { Spacer(Modifier.width(56.dp)) }
            }
        }
    }
}

@Composable
fun FolderPicker(
    title: String,
    folders: List<String>,
    current: String?,
    onDismiss: () -> Unit,
    onPick: (String) -> Unit,
) {
    var filter by remember { mutableStateOf("") }
    TnDialog(title, onDismiss) {
        Input(filter, { filter = it }, placeholder = "filter folders", mono = true)
        Spacer(Modifier.height(8.dp))
        val shown = (listOf("") + folders).filter { filter.isBlank() || it.contains(filter, ignoreCase = true) }
        LazyColumn(Modifier.heightIn(max = 380.dp)) {
            items(shown) { f ->
                val sel = f == current
                Row(
                    Modifier.fillMaxWidth().heightIn(min = 48.dp)
                        .background(if (sel) C.text else Color.Transparent)
                        .clickable { onPick(f) }.padding(horizontal = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Txt(if (f.isEmpty()) "/ (top level)" else "$f/", T.mono, color = if (sel) C.bgApp else C.text, maxLines = 1)
                }
            }
        }
    }
}

@Composable
fun Dot(color: Color, size: Dp = 6.dp) {
    Box(Modifier.size(size).clip(CircleShape).background(color))
}
