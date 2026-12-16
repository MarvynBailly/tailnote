package com.tailnote.core

/**
 * A small Markdown reader for the live preview and the rendered view: it splits the text into
 * blocks and finds inline styles and the Markdown marks (which the live preview hides outside
 * the block holding the caret). Offsets are into the original text.
 */
object Md {
    enum class BlockKind { Paragraph, Heading, ListItem, Task, Quote, Code, Image, Rule, Table, Blank }

    data class Block(
        val kind: BlockKind,
        val start: Int,
        /** Exclusive; the end of the block's last line (before its newline). */
        val end: Int,
        val level: Int = 0,
        val checked: Boolean = false,
        /** Task: offset of `[`. List: offset of the bullet. Image: the link target. */
        val markerStart: Int = -1,
        val url: String? = null,
        /** Where the content starts after the line's marks (heading `## `, list `- `, task `- [ ] `). */
        val contentStart: Int = start,
        val indent: Int = 0,
        val ordered: String? = null,
    )

    enum class SpanKind { Mark, Bold, Italic, Strike, Code, Link, WikiLink, Url }

    data class Span(val start: Int, val end: Int, val kind: SpanKind, val data: String? = null)

    data class Doc(val text: String, val blocks: List<Block>, val spans: List<Span>) {
        fun blockAt(offset: Int): Block? = blocks.firstOrNull { offset >= it.start && offset <= it.end && it.kind != BlockKind.Blank }
    }

    private val HEADING = Regex("^(#{1,6})[ \\t]+")
    private val TASK = Regex("^([ \\t]*)([-*+]|\\d{1,9}[.)])[ \\t]+\\[([ xX])\\](?:[ \\t]+|$)")
    private val LIST = Regex("^([ \\t]*)([-*+]|\\d{1,9}[.)])[ \\t]+")
    private val QUOTE = Regex("^[ \\t]{0,3}>[ \\t]?")
    private val FENCE = Regex("^[ \\t]{0,3}(```|~~~)")
    private val RULE = Regex("^[ \\t]{0,3}([-*_])([ \\t]*\\1){2,}[ \\t]*$")
    private val IMAGE_LINE = Regex("^[ \\t]*!\\[([^\\]\\n]*)\\]\\(([^)\\s]+)(?:[ \\t]+\"[^\"]*\")?\\)[ \\t]*$")
    private val TABLE = Regex("^[ \\t]*\\|")

    fun parse(text: String): Doc {
        val blocks = ArrayList<Block>()
        val spans = ArrayList<Span>()
        // Lines with their offsets.
        val starts = ArrayList<Int>()
        val ends = ArrayList<Int>()
        var p = 0
        while (true) {
            val nl = text.indexOf('\n', p)
            starts.add(p)
            if (nl < 0) { ends.add(text.length); break }
            ends.add(nl)
            p = nl + 1
        }
        var i = 0
        fun line(k: Int) = text.substring(starts[k], ends[k])
        while (i < starts.size) {
            val s = starts[i]
            val e = ends[i]
            val l = line(i)
            if (l.isBlank()) {
                blocks.add(Block(BlockKind.Blank, s, e)); i++; continue
            }
            val fence = FENCE.find(l)
            if (fence != null) {
                val marker = fence.groupValues[1]
                var j = i + 1
                while (j < starts.size && !line(j).trimStart().startsWith(marker)) j++
                val last = if (j < starts.size) j else starts.size - 1
                blocks.add(Block(BlockKind.Code, s, ends[last], url = l.trim().drop(3).trim()))
                // Fence lines are marks (with their newlines).
                spans.add(Span(s, minOf(e + 1, text.length), SpanKind.Mark))
                if (j < starts.size) spans.add(Span(starts[j], minOf(ends[j] + 1, text.length), SpanKind.Mark))
                i = last + 1
                continue
            }
            val img = IMAGE_LINE.find(l)
            if (img != null) {
                blocks.add(Block(BlockKind.Image, s, e, url = img.groupValues[2]))
                spans.add(Span(s, e, SpanKind.Mark))
                i++; continue
            }
            if (RULE.matches(l)) {
                blocks.add(Block(BlockKind.Rule, s, e))
                spans.add(Span(s, e, SpanKind.Mark))
                i++; continue
            }
            val h = HEADING.find(l)
            if (h != null) {
                val level = h.groupValues[1].length
                blocks.add(Block(BlockKind.Heading, s, e, level = level, contentStart = s + h.range.last + 1))
                spans.add(Span(s, s + h.range.last + 1, SpanKind.Mark))
                inline(text, s + h.range.last + 1, e, spans)
                i++; continue
            }
            val t = TASK.find(l)
            if (t != null) {
                val indent = t.groupValues[1].length
                val bracket = l.indexOf('[', t.groups[2]!!.range.last + 1)
                val checked = t.groupValues[3] != " "
                blocks.add(Block(BlockKind.Task, s, e, checked = checked, markerStart = s + bracket,
                    contentStart = s + t.range.last + 1, indent = indent))
                spans.add(Span(s + indent, s + bracket, SpanKind.Mark))
                inline(text, s + t.range.last + 1, e, spans)
                i++; continue
            }
            val li = LIST.find(l)
            if (li != null) {
                val indent = li.groupValues[1].length
                val bullet = li.groupValues[2]
                blocks.add(Block(BlockKind.ListItem, s, e, markerStart = s + indent, contentStart = s + li.range.last + 1,
                    indent = indent, ordered = if (bullet[0].isDigit()) bullet else null))
                inline(text, s + li.range.last + 1, e, spans)
                i++; continue
            }
            if (QUOTE.containsMatchIn(l)) {
                var j = i
                while (j < starts.size && QUOTE.containsMatchIn(line(j))) {
                    val q = QUOTE.find(line(j))!!
                    spans.add(Span(starts[j], starts[j] + q.range.last + 1, SpanKind.Mark))
                    inline(text, starts[j] + q.range.last + 1, ends[j], spans)
                    j++
                }
                blocks.add(Block(BlockKind.Quote, s, ends[j - 1]))
                i = j; continue
            }
            if (TABLE.containsMatchIn(l)) {
                var j = i
                while (j < starts.size && TABLE.containsMatchIn(line(j))) {
                    inline(text, starts[j], ends[j], spans)
                    j++
                }
                blocks.add(Block(BlockKind.Table, s, ends[j - 1]))
                i = j; continue
            }
            // Paragraph: until a blank line or another kind of block.
            var j = i + 1
            while (j < starts.size) {
                val n = line(j)
                if (n.isBlank() || FENCE.containsMatchIn(n) || HEADING.containsMatchIn(n) || LIST.containsMatchIn(n) ||
                    QUOTE.containsMatchIn(n) || IMAGE_LINE.matches(n) || TABLE.containsMatchIn(n) || RULE.matches(n)
                ) break
                j++
            }
            blocks.add(Block(BlockKind.Paragraph, s, ends[j - 1]))
            inline(text, s, ends[j - 1], spans)
            i = j
        }
        return Doc(text, blocks, spans)
    }

    private val CODE = Regex("(`+)([^`\\n]|[^`\\n][\\s\\S]*?[^`\\n])\\1(?!`)")
    private val WIKI = Regex("\\[\\[([^\\[\\]\\n]+?)\\]\\]")
    private val IMAGE = Regex("!\\[([^\\]\\n]*)\\]\\(([^)\\s]+)(?:\\s+\"[^\"]*\")?\\)")
    private val LINK = Regex("\\[([^\\]\\n]+)\\]\\(([^)\\s]+)(?:\\s+\"[^\"]*\")?\\)")
    private val URL = Regex("https?://[^\\s<>()\\[\\]]+[^\\s<>()\\[\\].,;:!?'\"]")
    private val BOLD = Regex("(\\*\\*|__)(?=\\S)(.+?)(?<=\\S)\\1")
    private val ITALIC_STAR = Regex("(?<![*\\w])\\*(?=[^\\s*])(.+?)(?<=[^\\s*])\\*(?![*\\w])")
    private val ITALIC_UNDER = Regex("(?<![_\\p{L}\\p{N}])_(?=[^\\s_])(.+?)(?<=[^\\s_])_(?![_\\p{L}\\p{N}])")
    private val STRIKE = Regex("~~(?=\\S)(.+?)(?<=\\S)~~")

    /** Inline styles in text[from, to). */
    fun inline(text: String, from: Int, to: Int, out: MutableList<Span>) {
        if (from >= to) return
        val chunk = StringBuilder(text.substring(from, to))
        fun mask(a: Int, b: Int) { for (k in a until b) chunk.setCharAt(k, '\u0000') }
        fun add(a: Int, b: Int, kind: SpanKind, data: String? = null) = out.add(Span(from + a, from + b, kind, data))

        for (m in CODE.findAll(chunk.toString())) {
            val ticks = m.groupValues[1].length
            add(m.range.first, m.range.first + ticks, SpanKind.Mark)
            add(m.range.first + ticks, m.range.last + 1 - ticks, SpanKind.Code)
            add(m.range.last + 1 - ticks, m.range.last + 1, SpanKind.Mark)
            mask(m.range.first, m.range.last + 1)
        }
        for (m in WIKI.findAll(chunk.toString())) {
            val inner = m.groupValues[1]
            val a = m.range.first
            val bar = inner.indexOf('|')
            add(a, a + 2, SpanKind.Mark)
            if (bar >= 0) {
                add(a + 2, a + 2 + bar + 1, SpanKind.Mark)
                add(a + 2 + bar + 1, a + 2 + inner.length, SpanKind.WikiLink, inner.substring(0, bar).trim())
            } else {
                add(a + 2, a + 2 + inner.length, SpanKind.WikiLink, inner.trim())
            }
            add(m.range.last - 1, m.range.last + 1, SpanKind.Mark)
            mask(m.range.first, m.range.last + 1)
        }
        for (m in IMAGE.findAll(chunk.toString())) {
            add(m.range.first, m.range.last + 1, SpanKind.Link, m.groupValues[2])
            mask(m.range.first, m.range.last + 1)
        }
        for (m in LINK.findAll(chunk.toString())) {
            val a = m.range.first
            val textEnd = a + 1 + m.groupValues[1].length
            add(a, a + 1, SpanKind.Mark)
            add(a + 1, textEnd, SpanKind.Link, m.groupValues[2])
            add(textEnd, m.range.last + 1, SpanKind.Mark)
            // Mask only the target so emphasis inside the link text still works.
            mask(textEnd, m.range.last + 1)
            chunk.setCharAt(a, '\u0000')
        }
        for (m in URL.findAll(chunk.toString())) {
            add(m.range.first, m.range.last + 1, SpanKind.Url, m.value)
            mask(m.range.first, m.range.last + 1)
        }
        for (m in BOLD.findAll(chunk.toString())) {
            val a = m.range.first; val b = m.range.last + 1
            add(a, a + 2, SpanKind.Mark); add(a + 2, b - 2, SpanKind.Bold); add(b - 2, b, SpanKind.Mark)
            chunk.setCharAt(a, '\u0000'); chunk.setCharAt(a + 1, '\u0000')
            chunk.setCharAt(b - 2, '\u0000'); chunk.setCharAt(b - 1, '\u0000')
        }
        for (re in listOf(ITALIC_STAR, ITALIC_UNDER)) {
            for (m in re.findAll(chunk.toString())) {
                val a = m.range.first; val b = m.range.last + 1
                add(a, a + 1, SpanKind.Mark); add(a + 1, b - 1, SpanKind.Italic); add(b - 1, b, SpanKind.Mark)
                chunk.setCharAt(a, '\u0000'); chunk.setCharAt(b - 1, '\u0000')
            }
        }
        for (m in STRIKE.findAll(chunk.toString())) {
            val a = m.range.first; val b = m.range.last + 1
            add(a, a + 2, SpanKind.Mark); add(a + 2, b - 2, SpanKind.Strike); add(b - 2, b, SpanKind.Mark)
        }
    }

    /** Spans fully inside [from, to). */
    fun spansIn(doc: Doc, from: Int, to: Int) = doc.spans.filter { it.start >= from && it.end <= to }

    /** The text a note shows in lists: the first non-empty body line without marks. */
    fun preview(body: String, max: Int = 120): String {
        for (raw in body.lineSequence()) {
            val l = raw.trim()
            if (l.isEmpty() || FENCE.containsMatchIn(l) || IMAGE_LINE.matches(l) || RULE.matches(l)) continue
            var s = l.replace(HEADING, "").replace(TASK, "").replace(LIST, "").replace(QUOTE, "")
            s = s.replace(Regex("\\[\\[([^\\]|]+\\|)?([^\\]]+)\\]\\]"), "$2")
                .replace(Regex("!?\\[([^\\]]*)\\]\\([^)]*\\)"), "$1")
                .replace(Regex("[*_~`]{1,3}"), "")
            if (s.isNotBlank()) return s.take(max)
        }
        return ""
    }
}

/** Text edits for the formatting bar. Each takes and returns text plus selection. */
object EditOps {
    data class Edit(val text: String, val selStart: Int, val selEnd: Int)

    private fun lineStart(t: String, i: Int) = t.lastIndexOf('\n', (i - 1).coerceAtLeast(-1)).let { if (i == 0) 0 else it + 1 }
    private fun lineEnd(t: String, i: Int) = t.indexOf('\n', i).let { if (it < 0) t.length else it }

    /** Wraps the selection in [mark] (or removes it when already wrapped). */
    fun toggleWrap(e: Edit, mark: String): Edit {
        val (t, a, b) = e
        val s = minOf(a, b); val en = maxOf(a, b)
        if (s >= mark.length && en + mark.length <= t.length &&
            t.substring(s - mark.length, s) == mark && t.substring(en, en + mark.length) == mark
        ) {
            val nt = t.substring(0, s - mark.length) + t.substring(s, en) + t.substring(en + mark.length)
            return Edit(nt, s - mark.length, en - mark.length)
        }
        val nt = t.substring(0, s) + mark + t.substring(s, en) + mark + t.substring(en)
        return Edit(nt, s + mark.length, en + mark.length)
    }

    private val PREFIX = Regex("^([ \\t]*)(#{1,6} |[-*+] \\[[ xX]\\] |[-*+] |\\d{1,9}[.)] )?")

    /** Applies [f] to each selected line (line text without newline) and keeps the caret sensible. */
    private fun mapLines(e: Edit, f: (String) -> String): Edit {
        val (t, a, b) = e
        val s = minOf(a, b); val en = maxOf(a, b)
        val ls = lineStart(t, s)
        val le = lineEnd(t, en)
        val old = t.substring(ls, le)
        val lines = old.split("\n")
        val newLines = lines.map(f)
        val nb = newLines.joinToString("\n")
        val nt = t.substring(0, ls) + nb + t.substring(le)
        if (lines.size == 1) {
            val delta = newLines[0].length - lines[0].length
            return Edit(nt, (a + delta).coerceIn(ls, ls + nb.length), (b + delta).coerceIn(ls, ls + nb.length))
        }
        return Edit(nt, ls, ls + nb.length)
    }

    /** Checklist: plain line -> `- [ ] `, list item -> task, task -> plain. */
    fun toggleTask(e: Edit): Edit = mapLines(e) { l ->
        val m = PREFIX.find(l)!!
        val indent = m.groupValues[1]
        val pre = m.groupValues[2]
        val rest = l.substring(m.range.last + 1)
        when {
            pre.matches(Regex("[-*+] \\[[ xX]\\] ")) -> indent + rest
            pre.isEmpty() || pre.startsWith("#") -> "$indent- [ ] $rest"
            else -> "$indent- [ ] $rest"
        }
    }

    /** Heading: none -> # -> ## -> ### -> none. */
    fun cycleHeading(e: Edit): Edit = mapLines(e) { l ->
        val m = Regex("^(#{1,6}) ").find(l)
        when (val n = m?.groupValues?.get(1)?.length ?: 0) {
            0 -> "# $l"
            in 1..2 -> "#".repeat(n + 1) + " " + l.substring(n + 1)
            else -> l.substring(n + 1)
        }
    }

    fun indent(e: Edit): Edit = mapLines(e) { "  $it" }

    fun outdent(e: Edit): Edit = mapLines(e) { l ->
        when {
            l.startsWith("  ") -> l.substring(2)
            l.startsWith("\t") || l.startsWith(" ") -> l.substring(1)
            else -> l
        }
    }

    fun insert(e: Edit, s: String, caretOffsetInS: Int = s.length): Edit {
        val (t, a, b) = e
        val st = minOf(a, b); val en = maxOf(a, b)
        val nt = t.substring(0, st) + s + t.substring(en)
        return Edit(nt, st + caretOffsetInS, st + caretOffsetInS)
    }

    /** Inserts a block (an image link) on its own line at the caret. */
    fun insertBlock(e: Edit, line: String): Edit {
        val (t, a, _) = e
        val before = if (a > 0 && t[a - 1] != '\n') "\n" else ""
        val after = if (a < t.length && t[a] != '\n') "\n" else if (a == t.length) "\n" else ""
        val s = before + line + after
        return insert(e, s, before.length + line.length + (if (after.isNotEmpty()) 1 else 0))
    }

    /** Toggles the task box of the task line starting at [bracket] (the `[`). */
    fun toggleTaskAt(text: String, bracket: Int): String {
        if (bracket + 2 >= text.length || text[bracket] != '[' || text[bracket + 2] != ']') return text
        val c = text[bracket + 1]
        val n = if (c == ' ') 'x' else ' '
        return text.substring(0, bracket + 1) + n + text.substring(bracket + 2)
    }

    /**
     * When [newText] is [oldText] with one newline typed inside a list or task line, continues the
     * list on the new line (or ends it when the item was empty). Returns the text and caret.
     */
    fun continueList(oldText: String, newText: String, caretAfter: Int = -1): Pair<String, Int>? {
        if (newText.length != oldText.length + 1) return null
        // Where the newline went: just before the caret (several newlines in a row make the
        // first difference ambiguous), else the first difference.
        var i = caretAfter - 1
        if (i < 0 || i >= newText.length || newText[i] != '\n' || newText.removeRange(i, i + 1) != oldText) {
            i = 0
            while (i < oldText.length && oldText[i] == newText[i]) i++
        }
        if (newText[i] != '\n' || newText.substring(i + 1) != oldText.substring(i)) return null
        val ls = lineStart(oldText, i)
        val line = oldText.substring(ls, i)
        val m = Regex("^([ \\t]*)([-*+] \\[[ xX]\\] |[-*+] |(\\d{1,9})([.)]) )").find(line) ?: return null
        val content = line.substring(m.range.last + 1)
        val rest = oldText.substring(i, lineEnd(oldText, i))
        if (content.isBlank() && rest.isBlank()) {
            // Enter on an empty item ends the list.
            return (oldText.substring(0, ls) + oldText.substring(i)) to ls
        }
        val indent = m.groupValues[1]
        val pre = when {
            m.groupValues[3].isNotEmpty() -> "${m.groupValues[3].toInt() + 1}${m.groupValues[4]} "
            m.groupValues[2].contains("[") -> m.groupValues[2].substring(0, 2) + "[ ] "
            else -> m.groupValues[2]
        }
        val ins = "\n" + indent + pre
        return (oldText.substring(0, i) + ins + oldText.substring(i)) to (i + ins.length)
    }
}
