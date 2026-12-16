package com.tailnote.ui

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextLinkStyles
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tailnote.core.Md
import java.io.File

/** What rendered and live Markdown need from the app. */
class MdEnv(
    val notePath: String,
    val linkExists: (String) -> Boolean,
    val openWiki: (String) -> Unit,
    val openUrl: (String) -> Unit,
    val imageFile: (String) -> File?,
)

fun headingSize(level: Int) = when (level) {
    1 -> 24.sp
    2 -> 20.sp
    3 -> 17.sp
    else -> 16.sp
}

/**
 * The inline text of [from, to) with the marks left out and styles applied, for the rendered
 * view. Links become clickable.
 */
fun renderInline(doc: Md.Doc, from: Int, to: Int, env: MdEnv, base: SpanStyle = SpanStyle()): AnnotatedString {
    val text = doc.text
    val spans = Md.spansIn(doc, from, to)
    val hidden = BooleanArray(to - from)
    for (s in spans) if (s.kind == Md.SpanKind.Mark) for (k in s.start until s.end) hidden[k - from] = true
    val map = IntArray(to - from + 1)
    val sb = StringBuilder()
    for (k in from until to) {
        map[k - from] = sb.length
        if (!hidden[k - from]) sb.append(text[k])
    }
    map[to - from] = sb.length
    return buildAnnotatedString {
        append(sb.toString())
        addStyle(base, 0, sb.length)
        for (s in spans) {
            val a = map[s.start - from]; val b = map[s.end - from]
            if (a >= b) continue
            when (s.kind) {
                Md.SpanKind.Bold -> addStyle(SpanStyle(fontWeight = FontWeight.Bold, color = C.text), a, b)
                Md.SpanKind.Italic -> addStyle(SpanStyle(fontStyle = FontStyle.Italic), a, b)
                Md.SpanKind.Strike -> addStyle(SpanStyle(textDecoration = TextDecoration.LineThrough), a, b)
                Md.SpanKind.Code -> addStyle(SpanStyle(fontFamily = Fonts.mono, fontSize = 0.9.em(), background = C.bgApp, color = C.text), a, b)
                Md.SpanKind.Link, Md.SpanKind.Url -> {
                    val url = s.data ?: ""
                    addLink(LinkAnnotation.Clickable(url, TextLinkStyles(SpanStyle(color = C.accent))) { env.openUrlOrWiki(url) }, a, b)
                }
                Md.SpanKind.WikiLink -> {
                    val target = s.data ?: ""
                    val exists = env.linkExists(target)
                    addLink(LinkAnnotation.Clickable("wiki:$target", TextLinkStyles(
                        SpanStyle(color = if (exists) C.accent else C.accent.copy(alpha = 0.5f),
                            textDecoration = if (exists) null else TextDecoration.Underline),
                    )) { env.openWiki(target) }, a, b)
                }
                Md.SpanKind.Mark -> {}
            }
        }
    }
}

private fun Double.em() = androidx.compose.ui.unit.TextUnit(this.toFloat(), androidx.compose.ui.unit.TextUnitType.Em)

private fun MdEnv.openUrlOrWiki(url: String) {
    if (url.startsWith("http://") || url.startsWith("https://") || url.startsWith("mailto:")) openUrl(url)
    else if (url.endsWith(".md")) openWiki(url.removeSuffix(".md").trimStart('/'))
    else openUrl(url)
}

/** The note rendered read-only (View mode, history versions). */
@Composable
fun MarkdownView(text: String, env: MdEnv, modifier: Modifier = Modifier, onToggleTask: ((Int) -> Unit)? = null) {
    val doc = remember(text) { Md.parse(text) }
    val body = T.body
    Column(modifier) {
        var prevBlank = true
        for (b in doc.blocks) {
            if (b.kind == Md.BlockKind.Blank) { prevBlank = true; continue }
            if (!prevBlank) Spacer(Modifier.height(2.dp)) else Spacer(Modifier.height(8.dp))
            prevBlank = false
            when (b.kind) {
                Md.BlockKind.Heading -> BasicText(
                    renderInline(doc, b.contentStart, b.end, env),
                    Modifier.padding(top = 6.dp, bottom = 2.dp),
                    style = body.copy(fontSize = headingSize(b.level), fontWeight = FontWeight.Bold, color = C.text,
                        lineHeight = headingSize(b.level) * 1.3f),
                )
                Md.BlockKind.Paragraph -> BasicText(renderInline(doc, b.start, b.end, env), style = body)
                Md.BlockKind.ListItem -> Row(Modifier.padding(start = (b.indent * 8).dp)) {
                    Txt(b.ordered ?: "•", body.copy(color = C.textMuted), Modifier.widthIn(min = 22.dp))
                    BasicText(renderInline(doc, b.contentStart, b.end, env), Modifier.weight(1f), style = body)
                }
                Md.BlockKind.Task -> Row(Modifier.padding(start = (b.indent * 8).dp), verticalAlignment = Alignment.Top) {
                    Box(Modifier.padding(top = 3.dp)) {
                        CheckBox(b.checked, enabled = onToggleTask != null) { onToggleTask?.invoke(b.markerStart) }
                    }
                    Spacer(Modifier.width(10.dp))
                    BasicText(
                        renderInline(doc, b.contentStart, b.end, env,
                            if (b.checked) SpanStyle(color = C.textMuted, textDecoration = TextDecoration.LineThrough) else SpanStyle()),
                        Modifier.weight(1f).padding(top = 1.dp), style = body,
                    )
                }
                Md.BlockKind.Quote -> Row(Modifier.height(IntrinsicSize.Min)) {
                    Box(Modifier.width(3.dp).fillMaxHeight().background(C.borderControl))
                    Spacer(Modifier.width(12.dp))
                    BasicText(renderInline(doc, b.start, b.end, env), style = body.copy(color = C.textMuted, fontStyle = FontStyle.Italic))
                }
                Md.BlockKind.Code -> {
                    val lines = text.substring(b.start, b.end).split("\n")
                    val inner = if (lines.size >= 2 && lines.last().trimStart().let { it.startsWith("```") || it.startsWith("~~~") })
                        lines.subList(1, lines.size - 1) else lines.drop(1)
                    Box(Modifier.fillMaxWidth().clip(RoundedCornerShape(6.dp)).background(C.bgApp)
                        .horizontalScroll(rememberScrollState()).padding(12.dp)) {
                        Txt(inner.joinToString("\n"), T.mono.copy(fontSize = 14.sp, color = C.textBody, lineHeight = 20.sp))
                    }
                }
                Md.BlockKind.Image -> MdImage(b.url ?: "", env)
                Md.BlockKind.Rule -> Box(Modifier.fillMaxWidth().padding(vertical = 10.dp).height(1.dp).background(C.borderControl))
                Md.BlockKind.Table -> MdTable(doc, b, env)
                Md.BlockKind.Blank -> {}
            }
        }
    }
}

@Composable
fun CheckBox(checked: Boolean, enabled: Boolean = true, size: androidx.compose.ui.unit.Dp = 20.dp, onClick: () -> Unit) {
    Box(
        Modifier
            .size(size)
            .clip(RoundedCornerShape(4.dp))
            .background(if (checked) C.accent else Color.Transparent)
            .border(1.6.dp, if (checked) C.accent else C.textMuted, RoundedCornerShape(4.dp))
            .clickable(enabled = enabled, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        if (checked) Icon(Icons.check, C.bgApp, size - 4.dp)
    }
}

@Composable
fun MdImage(link: String, env: MdEnv) {
    val f = env.imageFile(link)
    if (f == null || !f.isFile) {
        Txt("[image: $link]", T.monoSmall)
        return
    }
    BoxWithConstraints(Modifier.fillMaxWidth()) {
        val density = LocalDensity.current
        val maxPx = with(density) { maxWidth.roundToPx() }
        val img = remember(f.path, f.lastModified(), maxPx) { Images.load(f, maxPx) }
        if (img == null) {
            Txt("[image: $link]", T.monoSmall)
        } else {
            val wDp = with(density) { img.width.toDp() }.coerceAtMost(maxWidth)
            val hDp = wDp * (img.height.toFloat() / img.width)
            Image(img, null, Modifier.width(wDp).height(hDp).clip(RoundedCornerShape(4.dp)), contentScale = ContentScale.Fit)
        }
    }
}

@Composable
private fun MdTable(doc: Md.Doc, b: Md.Block, env: MdEnv) {
    val lines = doc.text.substring(b.start, b.end).split("\n")
    val rows = lines.filter { !it.trim().matches(Regex("^\\|?[\\s:|-]+\\|?$")) }
    Column(Modifier.fillMaxWidth().border(1.dp, C.borderControl).horizontalScroll(rememberScrollState())) {
        rows.forEachIndexed { ri, line ->
            val cells = line.trim().trim('|').split("|").map { it.trim() }
            Row(Modifier.background(if (ri == 0) C.bgRaised else Color.Transparent), horizontalArrangement = Arrangement.Start) {
                for (c in cells) {
                    val d = Md.parse(c)
                    BasicText(
                        renderInline(d, 0, c.length, env),
                        Modifier.widthIn(min = 80.dp, max = 240.dp).padding(horizontal = 10.dp, vertical = 6.dp),
                        style = T.body.copy(fontSize = 15.sp, fontWeight = if (ri == 0) FontWeight.SemiBold else FontWeight.Normal),
                    )
                }
            }
            if (ri < rows.size - 1) Box(Modifier.fillMaxWidth().height(1.dp).background(C.border))
        }
    }
}

@Suppress("unused")
private val unusedStyle = TextStyle()
