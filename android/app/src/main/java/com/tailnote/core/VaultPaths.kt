package com.tailnote.core

import java.security.MessageDigest
import java.text.Normalizer

/** Vault path rules from SPEC 2.1. Paths are relative, `/` separated, NFC. */
object VaultPaths {
    private const val FORBIDDEN = "\\/:*?\"<>|"
    const val MAX_SEGMENT = 120

    fun nfc(s: String): String = Normalizer.normalize(s, Normalizer.Form.NFC)

    fun isValidSegment(seg: String): Boolean {
        if (seg.isEmpty() || seg == "." || seg == "..") return false
        if (seg.length > MAX_SEGMENT) return false
        if (seg.endsWith(" ") || seg.endsWith(".")) return false
        return seg.none { it in FORBIDDEN || it.code < 32 || it.code == 127 }
    }

    fun isValidPath(path: String): Boolean {
        if (path.isEmpty() || path.startsWith("/") || path.endsWith("/")) return false
        val segs = path.split("/")
        if (segs[0] == ".git") return false
        return segs.all { isValidSegment(it) }
    }

    /** A segment is hidden (synced, not shown) when it starts with `.` or `_`. */
    fun isHiddenName(name: String) = name.startsWith(".") || name.startsWith("_")

    fun isHiddenPath(path: String) = path.split("/").any { isHiddenName(it) }

    fun name(path: String) = path.substringAfterLast('/')

    fun parent(path: String) = if ('/' in path) path.substringBeforeLast('/') else ""

    fun join(folder: String, name: String) = if (folder.isEmpty()) name else "$folder/$name"

    fun isNote(path: String) = path.endsWith(".md", ignoreCase = true)

    /** The note's title: its file name without `.md`. */
    fun title(path: String): String {
        val n = name(path)
        return if (isNote(n)) n.dropLast(3) else n
    }

    fun extension(path: String): String {
        val n = name(path)
        val i = n.lastIndexOf('.')
        return if (i <= 0) "" else n.substring(i + 1).lowercase()
    }

    /**
     * Makes a title into a file name segment (without `.md`) per SPEC 2.1: forbidden and control
     * characters become `-`, spaces and dots are trimmed from the end, empty becomes `Untitled`.
     * The result leaves room for [suffixRoom] more characters (".md", " 2") within 120.
     *
     * Also (a reading of the spec, see the report): leading whitespace is trimmed and a leading
     * `.` or `_` becomes `-`, since such a file would be hidden from the tree.
     */
    fun sanitizeTitle(title: String, suffixRoom: Int = 3): String {
        val sb = StringBuilder()
        for (ch in nfc(title)) {
            sb.append(if (ch in FORBIDDEN || ch.code < 32 || ch.code == 127) '-' else ch)
        }
        var s = sb.toString().trimStart().trimEnd(' ', '.')
        if (s.startsWith(".") || s.startsWith("_")) s = "-" + s.substring(1)
        val max = MAX_SEGMENT - suffixRoom
        if (s.length > max) s = s.substring(0, max).trimEnd(' ', '.')
        return s.ifEmpty { "Untitled" }
    }

    /**
     * The first free name for [base] + [ext] in [folder] (adding " 2", " 3", …), where [taken]
     * says whether a path is used (callers compare case-insensitively).
     */
    fun uniquePath(folder: String, base: String, ext: String, taken: (String) -> Boolean): String {
        var p = join(folder, base + ext)
        var i = 2
        while (taken(p)) {
            val suffix = " $i"
            val b = if (base.length + suffix.length + ext.length > MAX_SEGMENT)
                base.substring(0, MAX_SEGMENT - suffix.length - ext.length).trimEnd(' ', '.') else base
            p = join(folder, b + suffix + ext)
            i++
        }
        return p
    }

    fun sameIgnoreCase(a: String, b: String) = a.equals(b, ignoreCase = true)

    /** Sanitizes a device name so it can sit inside a file name. */
    fun deviceSegment(device: String): String {
        val s = device.map { if (it in FORBIDDEN || it.code < 32 || it == ' ') '-' else it }
            .joinToString("").trim('.', ' ')
        return s.take(40).ifEmpty { "device" }
    }

    /**
     * SPEC 2.5: `<Title> (conflict YYYY-MM-DD <device>).md` next to the note. For other files the
     * extension is kept the same way.
     */
    fun conflictCopyPath(path: String, date: String, device: String, taken: (String) -> Boolean): String {
        val folder = parent(path)
        val n = name(path)
        val ext = if (isNote(n)) ".md" else extension(n).let { if (it.isEmpty()) "" else ".$it" }
        val stem = if (ext.isEmpty()) n else n.dropLast(ext.length)
        val tag = " (conflict $date ${deviceSegment(device)})"
        val room = MAX_SEGMENT - tag.length - ext.length - 3
        val s = if (stem.length > room) stem.substring(0, room).trimEnd(' ', '.') else stem
        return uniquePath(folder, s + tag, ext, taken)
    }

    private val CONFLICT_RE = Regex("^(.*) \\(conflict \\d{4}-\\d{2}-\\d{2} [^)]*\\)( \\d+)?$")

    /** For a conflict copy's title, the title of the note it belongs to; else null. */
    fun conflictOriginalTitle(title: String): String? = CONFLICT_RE.matchEntire(title)?.groupValues?.get(1)

    fun isConflictCopy(path: String) = isNote(path) && conflictOriginalTitle(title(path)) != null

    fun percentEncode(s: String): String {
        val sb = StringBuilder()
        for (b in s.toByteArray(Charsets.UTF_8)) {
            val c = b.toInt() and 0xff
            if ((c in 'a'.code..'z'.code) || (c in 'A'.code..'Z'.code) || (c in '0'.code..'9'.code) ||
                c == '-'.code || c == '_'.code || c == '.'.code || c == '~'.code
            ) sb.append(c.toChar()) else sb.append('%').append("%02X".format(c))
        }
        return sb.toString()
    }
}

object Hashes {
    fun sha256(data: ByteArray): String {
        val md = MessageDigest.getInstance("SHA-256")
        return md.digest(data).joinToString("") { "%02x".format(it) }
    }
}
