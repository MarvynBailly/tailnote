package com.tailnote.core

/** What lists, search and the widget need to know about each note, kept in memory. */
data class NoteMeta(
    val path: String,
    val title: String,
    val folder: String,
    val color: String?,
    val tags: List<String>,
    val pinned: Boolean,
    val modified: Long,
    val preview: String,
) {
    val isConflict get() = VaultPaths.isConflictCopy(path)
}

class NoteIndex(private val vault: Vault) {
    @Volatile
    var notes: Map<String, NoteMeta> = emptyMap()
        private set

    fun rebuild() {
        val m = HashMap<String, NoteMeta>()
        for (p in vault.allFiles()) {
            if (!VaultPaths.isNote(p) || VaultPaths.isHiddenPath(p)) continue
            read(p)?.let { m[p] = it }
        }
        notes = m
    }

    /** Updates the given paths; folders or unknown paths make a full rebuild. */
    fun update(paths: Set<String>) {
        if (paths.any { vault.file(it).isDirectory || (!VaultPaths.isNote(it) && !vault.exists(it) && '.' !in VaultPaths.name(it)) }) {
            rebuild(); return
        }
        val m = HashMap(notes)
        for (p in paths) {
            if (!VaultPaths.isNote(p) || VaultPaths.isHiddenPath(p)) continue
            val meta = read(p)
            if (meta == null) m.remove(p) else m[p] = meta
        }
        // Files moved by a folder rename show up as paths that no longer exist.
        m.keys.removeAll { !vault.file(it).isFile }
        notes = m
    }

    private fun read(p: String): NoteMeta? {
        val f = vault.file(p)
        if (!f.isFile) return null
        val text = try { f.readText() } catch (_: Exception) { return null }
        val doc = NoteDoc.parse(text)
        return NoteMeta(
            path = p,
            title = VaultPaths.title(p),
            folder = VaultPaths.parent(p),
            color = doc.color,
            tags = doc.tags,
            pinned = doc.pinned,
            modified = f.lastModified(),
            preview = Md.preview(doc.body),
        )
    }

    fun allNotePaths(): Collection<String> = notes.keys

    fun recent(limit: Int = 50): List<NoteMeta> = notes.values.sortedByDescending { it.modified }.take(limit)

    /** For the widget: pinned notes first, then recent ones, [limit] in all. */
    fun widgetNotes(limit: Int = 6): List<NoteMeta> {
        val pinned = notes.values.filter { it.pinned }.sortedBy { it.title.lowercase() }
        val rest = notes.values.filter { !it.pinned }.sortedByDescending { it.modified }
        return (pinned + rest).take(limit)
    }

    fun allTags(): List<Pair<String, Int>> {
        val counts = LinkedHashMap<String, Pair<String, Int>>()
        for (n in notes.values) for (t in n.tags) {
            val k = t.lowercase()
            val c = counts[k]
            counts[k] = (c?.first ?: t) to ((c?.second ?: 0) + 1)
        }
        return counts.values.sortedBy { it.first.lowercase() }
    }

    fun withTag(tag: String) = notes.values.filter { n -> n.tags.any { it.equals(tag, ignoreCase = true) } }
        .sortedBy { it.title.lowercase() }

    /** Conflict copies that belong to [path]. */
    fun conflictCopiesOf(path: String): List<String> {
        val folder = VaultPaths.parent(path)
        val title = VaultPaths.title(path)
        return notes.values.filter {
            it.folder.equals(folder, true) && VaultPaths.conflictOriginalTitle(it.title)?.equals(title, true) == true
        }.map { it.path }.sorted()
    }

    /** For a conflict copy, the note it belongs to (if it still exists). */
    fun originalOf(copyPath: String): String? {
        val orig = VaultPaths.conflictOriginalTitle(VaultPaths.title(copyPath)) ?: return null
        val want = VaultPaths.join(VaultPaths.parent(copyPath), "$orig.md")
        return notes.keys.firstOrNull { it.equals(want, true) }
    }
}

/** Fuzzy matching for the palette: all query characters in order; better when close together. */
object Fuzzy {
    fun score(query: String, target: String): Int? {
        if (query.isEmpty()) return 0
        val q = query.lowercase()
        val t = target.lowercase()
        val idx = t.indexOf(q)
        if (idx >= 0) return 1000 - idx * 2 - (t.length - q.length) / 4 + if (idx == 0) 200 else 0
        var ti = 0
        var score = 0
        var last = -2
        for (c in q) {
            val f = t.indexOf(c, ti)
            if (f < 0) return null
            score += if (f == last + 1) 15 else 1
            if (f == 0 || !t[f - 1].isLetterOrDigit()) score += 10
            last = f
            ti = f + 1
        }
        return score - t.length / 8
    }
}
