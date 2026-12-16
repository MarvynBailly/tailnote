package com.tailnote.core

/**
 * The strict front-matter subset of SPEC 2.2. [lines] keeps every line of the block as written
 * (known keys, unknown keys, anything else) so that changing one key leaves the rest alone, and
 * [body] is the exact text after the block.
 */
class NoteDoc private constructor(
    private val lines: MutableList<String>,
    val body: String,
    /** The original block text including both `---` lines, or "" when there was none. */
    private val rawBlock: String,
    private var changed: Boolean,
) {
    val hasBlock get() = lines.isNotEmpty()

    fun get(key: String): String? {
        for (l in lines) {
            val kv = splitLine(l) ?: continue
            if (kv.first == key) return unquote(kv.second)
        }
        return null
    }

    fun getList(key: String): List<String> {
        val raw = lines.firstNotNullOfOrNull { l -> splitLine(l)?.takeIf { it.first == key }?.second } ?: return emptyList()
        val v = raw.trim()
        if (v.startsWith("[") && v.endsWith("]")) {
            return v.substring(1, v.length - 1).split(",").map { unquote(it.trim()) }.filter { it.isNotEmpty() }
        }
        return if (v.isEmpty()) emptyList() else listOf(unquote(v))
    }

    /** Sets [key] to [value], keeping its place; null removes the line. */
    fun set(key: String, value: String?) {
        val i = lines.indexOfFirst { splitLine(it)?.first == key }
        if (value == null) {
            if (i >= 0) { lines.removeAt(i); changed = true }
            return
        }
        val line = "$key: $value"
        if (i >= 0) {
            if (lines[i] != line) { lines[i] = line; changed = true }
        } else {
            lines.add(line); changed = true
        }
    }

    fun setList(key: String, values: List<String>?) =
        set(key, if (values.isNullOrEmpty()) null else values.joinToString(", ", "[", "]"))

    var color: String?
        get() = get("color")?.lowercase()?.takeIf { it in COLORS }
        set(v) = set("color", v)

    var tags: List<String>
        get() = getList("tags").filter { isValidTag(it) }
        set(v) = setList("tags", v)

    var pinned: Boolean
        get() = get("pinned")?.equals("true", ignoreCase = true) == true
        set(v) = set("pinned", if (v) "true" else null)

    var created: String?
        get() = get("created")
        set(v) = set("created", v)

    /** Same front matter (byte for byte when untouched) with a new body. */
    fun withBody(newBody: String) = NoteDoc(lines.toMutableList(), newBody, rawBlock, changed)

    fun copy() = NoteDoc(lines.toMutableList(), body, rawBlock, changed)

    /** The file text. Untouched front matter is written exactly as read. */
    fun serialize(): String {
        if (!changed) return rawBlock + body
        if (lines.isEmpty()) return body
        return "---\n" + lines.joinToString("") { "$it\n" } + "---\n" + body
    }

    companion object {
        val COLORS = listOf("red", "orange", "yellow", "green", "teal", "blue", "purple", "pink", "gray")
        private val TAG_RE = Regex("^[\\p{L}\\p{N}_/-]{1,40}$")

        fun isValidTag(t: String) = TAG_RE.matches(t)

        fun empty(body: String = "") = NoteDoc(mutableListOf(), body, "", false)

        fun parse(text: String): NoteDoc {
            val firstEnd = when {
                text.startsWith("---\n") -> 4
                text.startsWith("---\r\n") -> 5
                else -> return NoteDoc(mutableListOf(), text, "", false)
            }
            val lines = mutableListOf<String>()
            var pos = firstEnd
            while (pos <= text.length) {
                val nl = text.indexOf('\n', pos)
                val lineEnd = if (nl < 0) text.length else nl
                var line = text.substring(pos, lineEnd)
                if (line.endsWith("\r")) line = line.dropLast(1)
                val next = if (nl < 0) text.length else nl + 1
                if (line == "---") {
                    return NoteDoc(lines, text.substring(next), text.substring(0, next), false)
                }
                if (nl < 0) break
                lines.add(line)
                pos = next
            }
            // No closing line: not front matter.
            return NoteDoc(mutableListOf(), text, "", false)
        }

        private fun splitLine(line: String): Pair<String, String>? {
            val i = line.indexOf(':')
            if (i <= 0) return null
            val key = line.substring(0, i).trim()
            if (key.isEmpty() || key.any { it.isWhitespace() }) return null
            return key to line.substring(i + 1).trim()
        }

        private fun unquote(v: String): String {
            val t = v.trim()
            return if (t.length >= 2 && t.startsWith("\"") && t.endsWith("\"")) t.substring(1, t.length - 1) else t
        }
    }
}
