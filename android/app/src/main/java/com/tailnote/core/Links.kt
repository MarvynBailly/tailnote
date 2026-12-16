package com.tailnote.core

/** `[[Title]]`, `[[Folder/Sub/Title]]` and `[[Title|text]]` per SPEC 2.4. */
object Links {
    data class WikiLink(val target: String, val display: String)

    fun parse(inner: String): WikiLink {
        val bar = inner.indexOf('|')
        return if (bar >= 0) WikiLink(inner.substring(0, bar).trim(), inner.substring(bar + 1).trim())
        else WikiLink(inner.trim(), inner.trim())
    }

    /**
     * The note a link points at, from all note paths in the vault, or null when missing.
     * By title: case-insensitive; several matches prefer the linking note's folder, then the
     * shortest path, then alphabetical. With a `/`: the path from the vault root (no `.md`).
     */
    fun resolve(target: String, fromPath: String?, notes: Collection<String>): String? {
        var t = target.trim().removeSuffix(".md")
        if (t.isEmpty()) return null
        if ('/' in t) {
            t = t.trimStart('/')
            val want = "$t.md"
            return notes.firstOrNull { it.equals(want, ignoreCase = true) }
        }
        val matches = notes.filter { VaultPaths.isNote(it) && VaultPaths.title(it).equals(t, ignoreCase = true) }
        if (matches.isEmpty()) return null
        val folder = fromPath?.let { VaultPaths.parent(it) }
        return matches.sortedWith(
            compareBy<String>({ if (folder != null && VaultPaths.parent(it).equals(folder, ignoreCase = true)) 0 else 1 },
                { it.length }, { it.lowercase() }, { it })
        ).first()
    }

    /** Where opening a missing link creates the note: in the linking note's folder. */
    fun newNotePathFor(target: String, fromPath: String?): Pair<String, String> {
        val t = target.trim().removeSuffix(".md").trimStart('/')
        return if ('/' in t) VaultPaths.parent(t) to VaultPaths.name(t)
        else (fromPath?.let { VaultPaths.parent(it) } ?: "") to t
    }
}
