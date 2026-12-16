package com.tailnote.ui

import android.net.Uri
import android.os.Build
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.waitForUpOrCancellation
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.ExperimentalComposeUiApi
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.InterceptPlatformTextInput
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.PlatformTextInputInterceptor
import androidx.compose.ui.platform.PlatformTextInputMethodRequest
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.ParagraphStyle
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.OffsetMapping
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.input.TransformedText
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.LineHeightStyle
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.view.inputmethod.EditorInfoCompat
import androidx.core.view.inputmethod.InputConnectionCompat
import com.tailnote.core.EditOps
import com.tailnote.core.Md
import java.io.File
import kotlin.math.abs
import kotlin.math.roundToInt

private val HIDE = SpanStyle(fontSize = 0.1.sp, color = Color.Transparent, letterSpacing = 0.sp)
private val MARK = SpanStyle(color = C.textSyntax, fontFamily = Fonts.mono, fontWeight = FontWeight.Normal, fontStyle = FontStyle.Normal)

/** An image shown under its line in the live preview. */
private class InlineImage(val block: Md.Block, val bitmap: ImageBitmap, val widthPx: Int, val heightPx: Int)

/**
 * Builds the live preview: the same text (so caret offsets never change) with styles, and the
 * Markdown marks shrunk to nothing outside the active block [active].
 */
private fun styleLive(doc: Md.Doc, active: IntRange?, images: Map<Int, InlineImage>, density: Density, env: MdEnv): AnnotatedString {
    val text = doc.text
    val b = AnnotatedString.Builder(text)
    fun isActive(bl: Md.Block) = active != null && bl.start <= active.last && bl.end >= active.first
    val blockOf = HashMap<Int, Md.Block>()
    // Line heights: a line is as tall as its tallest character, newline included. Invisible
    // newlines of a chosen size space list items, pad code blocks and make room for images.
    val post = ArrayList<Pair<Int, SpanStyle>>()
    fun newline(at: Int, size: androidx.compose.ui.unit.TextUnit) {
        if (at in text.indices && text[at] == '\n') post.add(at to SpanStyle(fontSize = size, color = Color.Transparent))
    }
    for (bl in doc.blocks) {
        val act = isActive(bl)
        when (bl.kind) {
            Md.BlockKind.Heading -> b.addStyle(SpanStyle(fontSize = headingSize(bl.level), fontWeight = FontWeight.Bold, color = C.text), bl.start, bl.end)
            Md.BlockKind.Code -> {
                b.addStyle(SpanStyle(fontFamily = Fonts.mono, fontSize = 14.sp, color = C.textBody), bl.start, bl.end)
                if (!act) {
                    newline(text.indexOf('\n', bl.start), 9.sp)
                    if (bl.end < text.length) newline(bl.end, 9.sp)
                }
            }
            Md.BlockKind.Quote -> b.addStyle(SpanStyle(color = C.textMuted, fontStyle = FontStyle.Italic), bl.start, bl.end)
            Md.BlockKind.Task -> {
                newline(bl.end, 21.sp)
                if (bl.checked) b.addStyle(SpanStyle(color = C.textMuted, textDecoration = TextDecoration.LineThrough), bl.contentStart, bl.end)
                val boxEnd = (bl.markerStart + 3).coerceAtMost(bl.end)
                b.addStyle(if (act) MARK else SpanStyle(color = Color.Transparent, fontFamily = Fonts.mono), bl.markerStart, boxEnd)
            }
            Md.BlockKind.ListItem -> {
                newline(bl.end, 21.sp)
                val markerEnd = bl.contentStart
                if (bl.ordered != null) b.addStyle(SpanStyle(color = C.textMuted), bl.markerStart, markerEnd)
                else b.addStyle(if (act) MARK else SpanStyle(color = Color.Transparent), bl.markerStart, (bl.markerStart + 1).coerceAtMost(markerEnd))
            }
            Md.BlockKind.Table -> b.addStyle(SpanStyle(fontFamily = Fonts.mono, fontSize = 14.sp), bl.start, bl.end)
            Md.BlockKind.Image -> {
                val img = images[bl.start]
                if (!act && img != null && bl.end < text.length && text[bl.end] == '\n') {
                    // A line's height follows its tallest character, newline included: a large,
                    // invisible newline makes room for the image under the line.
                    newline(bl.end, with(density) { ((img.heightPx + 16.dp.toPx()) / 1.25f).toSp() })
                }
            }
            else -> {}
        }
        for (k in bl.start..bl.end) blockOf[k] = bl
    }
    for (s in doc.spans) {
        val bl = blockOf[s.start]
        val act = bl != null && isActive(bl)
        when (s.kind) {
            Md.SpanKind.Mark -> {
                if (act) b.addStyle(MARK, s.start, s.end)
                else if (bl?.kind == Md.BlockKind.Rule) b.addStyle(SpanStyle(color = Color.Transparent), s.start, s.end)
                else if (bl?.kind == Md.BlockKind.Image && images[bl.start] == null) b.addStyle(MARK, s.start, s.end)
                else b.addStyle(HIDE, s.start, s.end)
            }
            Md.SpanKind.Bold -> b.addStyle(SpanStyle(fontWeight = FontWeight.Bold, color = C.text), s.start, s.end)
            Md.SpanKind.Italic -> b.addStyle(SpanStyle(fontStyle = FontStyle.Italic), s.start, s.end)
            Md.SpanKind.Strike -> b.addStyle(SpanStyle(textDecoration = TextDecoration.LineThrough), s.start, s.end)
            Md.SpanKind.Code -> b.addStyle(SpanStyle(fontFamily = Fonts.mono, fontSize = 15.sp, background = C.bgApp, color = C.text), s.start, s.end)
            Md.SpanKind.Link, Md.SpanKind.Url -> b.addStyle(SpanStyle(color = C.accent), s.start, s.end)
            Md.SpanKind.WikiLink -> {
                val exists = env.linkExists(s.data ?: "")
                b.addStyle(SpanStyle(color = if (exists) C.accent else C.accent.copy(alpha = 0.5f),
                    textDecoration = if (exists) null else TextDecoration.Underline), s.start, s.end)
            }
        }
    }
    for ((at, st) in post) b.addStyle(st, at, at + 1)
    return b.toAnnotatedString()
}


private class LiveTransformation(val styled: AnnotatedString) : VisualTransformation {
    override fun filter(text: AnnotatedString): TransformedText =
        // Same characters, so the identity mapping is exact.
        TransformedText(if (styled.text == text.text) styled else text, OffsetMapping.Identity)

    override fun equals(other: Any?) = other is LiveTransformation && other.styled == styled
    override fun hashCode() = styled.hashCode()
}

/**
 * The phone editor: one text field over the whole note body with live preview (DESIGN "Live
 * preview"). Marks show only in the block holding the caret, on a `bg.raised` band; task boxes
 * are tappable; links open on tap; images render under their line.
 */
@OptIn(ExperimentalFoundationApi::class, ExperimentalComposeUiApi::class)
@Composable
fun LiveEditor(
    value: TextFieldValue,
    onValueChange: (TextFieldValue) -> Unit,
    env: MdEnv,
    focusRequester: FocusRequester,
    onFocusChange: (Boolean) -> Unit,
    onContent: (Uri, String?) -> Unit,
    modifier: Modifier = Modifier,
) {
    val density = LocalDensity.current
    val doc = remember(value.text) { Md.parse(value.text) }
    var focused by remember { mutableStateOf(false) }
    var layout by remember { mutableStateOf<TextLayoutResult?>(null) }
    var widthPx by remember { mutableStateOf(0) }
    val active: IntRange? = if (!focused) null else {
        val a = value.selection.min; val z = value.selection.max
        val hit = doc.blocks.filter { it.kind != Md.BlockKind.Blank && it.start <= z && it.end >= a }
        if (hit.isEmpty()) null else hit.minOf { it.start }..hit.maxOf { it.end }
    }
    val images = remember(doc, widthPx) {
        val m = HashMap<Int, InlineImage>()
        if (widthPx > 0) for (bl in doc.blocks) {
            if (bl.kind != Md.BlockKind.Image) continue
            val f: File = env.imageFile(bl.url ?: "") ?: continue
            if (!f.isFile) continue
            val bmp = Images.load(f, widthPx) ?: continue
            val nat = with(density) { bmp.width.toDp().roundToPx() }
            val w = minOf(nat, widthPx)
            val h = (w.toFloat() * bmp.height / bmp.width).roundToInt()
            m[bl.start] = InlineImage(bl, bmp, w, h)
        }
        m
    }
    val styled = remember(doc, active, images, env) { styleLive(doc, active, images, density, env) }
    val transformation = remember(styled) { LiveTransformation(styled) }
    val bringer = remember { BringIntoViewRequester() }
    val latestDoc by rememberUpdatedState(doc)
    val latestActive by rememberUpdatedState(active)
    val latestValue by rememberUpdatedState(value)

    // Keep the caret visible above the keyboard and formatting bar while typing.
    LaunchedEffect(value.selection, value.text, layout, focused) {
        val l = layout ?: return@LaunchedEffect
        if (!focused || value.selection.end > l.layoutInput.text.length) return@LaunchedEffect
        val r = l.getCursorRect(value.selection.end)
        val pad = with(density) { 24.dp.toPx() }
        try { bringer.bringIntoView(Rect(r.left, r.top - pad, r.right, r.bottom + pad)) } catch (_: Exception) {}
    }

    val interceptor = remember {
        PlatformTextInputInterceptor { request, next ->
            val wrapped = object : PlatformTextInputMethodRequest {
                override fun createInputConnection(outAttributes: EditorInfo): InputConnection {
                    val ic = request.createInputConnection(outAttributes)
                    EditorInfoCompat.setContentMimeTypes(outAttributes, arrayOf("image/png", "image/jpeg", "image/gif", "image/webp", "image/*"))
                    return InputConnectionCompat.createWrapper(ic, outAttributes) { info, flags, _ ->
                        if (Build.VERSION.SDK_INT >= 25 && (flags and InputConnectionCompat.INPUT_CONTENT_GRANT_READ_URI_PERMISSION) != 0) {
                            try { info.requestPermission() } catch (_: Exception) { return@createWrapper false }
                        }
                        val mime = if (info.description.mimeTypeCount > 0) info.description.getMimeType(0) else null
                        onContent(info.contentUri, mime)
                        true
                    }
                }
            }
            next.startInputMethod(wrapped)
        }
    }

    Box(
        modifier
            .onSizeChanged { widthPx = it.width }
            .pointerInput(Unit) {
                // Tapping a link outside the block being edited opens it instead of placing the caret.
                awaitEachGesture {
                    val down = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
                    val l = layout ?: return@awaitEachGesture
                    val d = latestDoc
                    if (l.layoutInput.text.text != d.text) return@awaitEachGesture
                    val off = l.getOffsetForPosition(down.position)
                    val line = l.getLineForOffset(off)
                    if (down.position.x > l.getLineRight(line) + 8 || down.position.y > l.getLineBottom(line)) return@awaitEachGesture
                    val span = d.spans.firstOrNull {
                        (it.kind == Md.SpanKind.Link || it.kind == Md.SpanKind.Url || it.kind == Md.SpanKind.WikiLink) &&
                            off >= it.start && off < it.end
                    } ?: return@awaitEachGesture
                    val act = latestActive
                    if (act != null && span.start <= act.last && span.end >= act.first) return@awaitEachGesture
                    down.consume()
                    val up = waitForUpOrCancellation(PointerEventPass.Initial) ?: return@awaitEachGesture
                    up.consume()
                    if (abs(up.position.x - down.position.x) > viewConfiguration.touchSlop ||
                        abs(up.position.y - down.position.y) > viewConfiguration.touchSlop
                    ) return@awaitEachGesture
                    val target = span.data ?: return@awaitEachGesture
                    if (span.kind == Md.SpanKind.WikiLink) env.openWiki(target)
                    else if (target.startsWith("http://") || target.startsWith("https://") || target.startsWith("mailto:")) env.openUrl(target)
                    else if (target.endsWith(".md")) env.openWiki(target.removeSuffix(".md").trimStart('/'))
                    else env.openUrl(target)
                }
            },
    ) {
        InterceptPlatformTextInput(interceptor) {
            BasicTextField(
                value = value,
                onValueChange = { nv ->
                    val cont = if (nv.text.length == latestValue.text.length + 1) EditOps.continueList(latestValue.text, nv.text, nv.selection.start) else null
                    if (cont != null) onValueChange(TextFieldValue(cont.first, androidx.compose.ui.text.TextRange(cont.second)))
                    else onValueChange(nv)
                },
                modifier = Modifier
                    .fillMaxWidth()
                    .focusRequester(focusRequester)
                    .bringIntoViewRequester(bringer)
                    .onFocusChanged { focused = it.isFocused; onFocusChange(it.isFocused) }
                    .drawBehind {
                        val l = layout ?: return@drawBehind
                        if (l.layoutInput.text.text != doc.text) return@drawBehind
                        val bleed = 10.dp.toPx()
                        fun band(start: Int, end: Int, color: Color, pad: Float = 0f) {
                            val top = l.getLineTop(l.getLineForOffset(start)) - pad
                            val bottom = l.getLineBottom(l.getLineForOffset(end)) + pad
                            drawRect(color, Offset(-bleed, top), Size(size.width + 2 * bleed, bottom - top))
                        }
                        for (bl in doc.blocks) {
                            val act = active != null && bl.start <= active.last && bl.end >= active.first
                            when (bl.kind) {
                                Md.BlockKind.Code -> if (!act) {
                                    // Band over the code lines (the fences are collapsed).
                                    band(bl.start, bl.end, C.bgApp)
                                }
                                Md.BlockKind.Quote -> if (!act) {
                                    val top = l.getLineTop(l.getLineForOffset(bl.start))
                                    val bottom = l.getLineBottom(l.getLineForOffset(bl.end))
                                    drawRect(C.borderControl, Offset(-bleed + 2.dp.toPx(), top + 2.dp.toPx()), Size(3.dp.toPx(), bottom - top - 4.dp.toPx()))
                                }
                                Md.BlockKind.Rule -> if (!act) {
                                    val line = l.getLineForOffset(bl.start)
                                    val y = (l.getLineTop(line) + l.getLineBottom(line)) / 2
                                    drawRect(C.borderControl, Offset(0f, y), Size(size.width, 1.dp.toPx()))
                                }
                                Md.BlockKind.ListItem -> if (!act && bl.ordered == null && bl.markerStart < doc.text.length) {
                                    val box = l.getBoundingBox(bl.markerStart)
                                    val base = l.getLineBaseline(l.getLineForOffset(bl.markerStart))
                                    drawCircle(C.textMuted, 3.dp.toPx(), Offset(box.center.x, base - 6.dp.toPx()))
                                }
                                else -> {}
                            }
                        }
                        if (active != null) {
                            val s = active.first.coerceIn(0, doc.text.length)
                            val e = active.last.coerceIn(0, doc.text.length)
                            band(s, e, C.bgRaised)
                        }
                    },
                textStyle = T.body.copy(lineHeight = androidx.compose.ui.unit.TextUnit.Unspecified),
                cursorBrush = SolidColor(C.accent),
                visualTransformation = transformation,
                onTextLayout = { layout = it },
                keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
            )
        }
        // Overlays: task boxes and images, placed from the text layout.
        val l = layout
        if (l != null && l.layoutInput.text.text == doc.text) {
            for (bl in doc.blocks) {
                val act = active != null && bl.start <= active.last && bl.end >= active.first
                if (act) continue
                if (bl.kind == Md.BlockKind.Task && bl.markerStart + 2 < doc.text.length) {
                    val box = l.getBoundingBox(bl.markerStart)
                    val line = l.getLineForOffset(bl.markerStart)
                    val cy = l.getLineBaseline(line) - with(density) { 6.dp.toPx() }
                    val sizePx = with(density) { 20.dp.toPx() }
                    Box(Modifier.offset { IntOffset(box.left.roundToInt(), (cy - sizePx / 2).roundToInt()) }) {
                        CheckBox(bl.checked) {
                            val nt = EditOps.toggleTaskAt(value.text, bl.markerStart)
                            onValueChange(value.copy(text = nt))
                        }
                    }
                }
                if (bl.kind == Md.BlockKind.Image) {
                    val img = images[bl.start] ?: continue
                    val line = l.getLineForOffset(bl.start)
                    val top = l.getLineTop(line) + with(density) { 8.dp.toPx() }
                    Image(
                        img.bitmap, null,
                        Modifier.offset { IntOffset(0, top.roundToInt()) }
                            .size(with(density) { img.widthPx.toDp() }, with(density) { img.heightPx.toDp() })
                            .clip(androidx.compose.foundation.shape.RoundedCornerShape(4.dp))
                            .clickable {
                                // Tapping an image puts the caret on its line, showing the link.
                                onValueChange(value.copy(selection = androidx.compose.ui.text.TextRange(bl.end)))
                                try { focusRequester.requestFocus() } catch (_: Exception) {}
                            },
                        contentScale = ContentScale.Fit,
                    )
                }
            }
        }
    }
}
