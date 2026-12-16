package com.tailnote.core

import java.io.File
import java.security.SecureRandom
import java.time.Instant
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.util.concurrent.CopyOnWriteArrayList

/**
 * The local copy of the vault (a folder tree, SPEC 2) plus its sync state. Every local change goes
 * through here so the state knows what to push. All methods are thread-safe ([lock]).
 */
class Vault(val root: File, stateDir: File) {
    val lock = Any()
    val state: SyncState
    private val baseDir = File(stateDir, "base")
    private val listeners = CopyOnWriteArrayList<(Set<String>) -> Unit>()

    init {
        root.mkdirs()
        stateDir.mkdirs()
        state = SyncState(File(stateDir, "state.json"))
        synchronized(lock) {
            trackUntracked()
            state.save()
        }
    }

    data class Item(val name: String, val path: String, val isDir: Boolean, val modified: Long)

    fun addListener(l: (Set<String>) -> Unit) = listeners.add(l)
    fun removeListener(l: (Set<String>) -> Unit) = listeners.remove(l)
    fun notifyChanged(paths: Set<String>) {
        if (paths.isEmpty()) return
        for (l in listeners) try { l(paths) } catch (_: Exception) {}
    }

    fun file(path: String) = if (path.isEmpty()) root else File(root, path)
    fun exists(path: String) = file(path).exists()
    fun isDir(path: String) = path.isEmpty() || file(path).isDirectory

    /** The existing file or folder whose path matches [path] ignoring letter case. */
    fun existingCase(path: String): String? {
        if (path.isEmpty()) return ""
        var cur = ""
        for (seg in path.split("/")) {
            val dir = file(cur)
            val names = dir.list() ?: return null
            val hit = names.firstOrNull { it == seg } ?: names.firstOrNull { it.equals(seg, ignoreCase = true) } ?: return null
            cur = VaultPaths.join(cur, hit)
        }
        return cur
    }

    fun isTaken(path: String) = existingCase(path) != null ||
        synchronized(lock) { state.keyFor(path)?.let { k -> state.get(k)?.let { !it.dirty || exists(k) } } == true }

    fun list(folder: String): List<Item> {
        val dir = file(folder)
        val names = dir.list() ?: return emptyList()
        return names.filter { !it.endsWith(TMP_SUFFIX) }.map { n ->
            val f = File(dir, n)
            Item(n, VaultPaths.join(folder, n), f.isDirectory, f.lastModified())
        }
    }

    /** Every file in the vault, as vault paths. */
    fun allFiles(): List<String> {
        val out = ArrayList<String>()
        fun walk(dir: File, prefix: String) {
            val names = dir.list() ?: return
            for (n in names) {
                if (n.endsWith(TMP_SUFFIX)) continue
                val f = File(dir, n)
                val p = VaultPaths.join(prefix, n)
                if (f.isDirectory) walk(f, p) else out.add(p)
            }
        }
        walk(root, "")
        return out
    }

    fun allFolders(): List<String> {
        val out = ArrayList<String>()
        fun walk(dir: File, prefix: String) {
            val names = dir.list() ?: return
            for (n in names) {
                val f = File(dir, n)
                if (!f.isDirectory) continue
                val p = VaultPaths.join(prefix, n)
                out.add(p)
                walk(f, p)
            }
        }
        walk(root, "")
        return out
    }

    fun read(path: String): ByteArray? = file(path).takeIf { it.isFile }?.readBytes()
    fun readText(path: String): String? = read(path)?.toString(Charsets.UTF_8)
    fun hashOf(path: String): String? = read(path)?.let { Hashes.sha256(it) }

    // ------------------------------------------------------------------ local edits

    /** Writes a file as a local edit (dirty, pushed later). */
    fun write(path: String, data: ByteArray) {
        synchronized(lock) {
            writeFile(path, data)
            markWritten(path)
            state.save()
        }
        notifyChanged(setOf(path))
    }

    /**
     * Writes [data] only if the file still has [expectedHash] (what the editor loaded). If the
     * file changed underneath (a sync arrived), the text goes to a conflict copy instead and
     * that copy's path is returned; otherwise null.
     */
    fun writeChecked(path: String, data: ByteArray, expectedHash: String?, device: String, date: String): String? {
        val copy: String?
        synchronized(lock) {
            val cur = hashOf(path)
            if (expectedHash == null || cur == expectedHash || cur == null) {
                writeFile(path, data)
                markWritten(path)
                copy = null
            } else {
                copy = VaultPaths.conflictCopyPath(path, date, device) { isTaken(it) }
                writeFile(copy, data)
                markWritten(copy)
            }
            state.save()
        }
        notifyChanged(setOfNotNull(path, copy))
        return copy
    }

    private fun markWritten(path: String) {
        val key = state.keyFor(path)
        val e = key?.let { state.get(it) }
        if (e == null) state.put(path, Entry(null, true))
        else {
            e.dirty = true
            if (key != path) { state.remove(key); state.put(path, e) }
        }
    }

    fun createNote(folder: String, title: String, text: String): String {
        val path: String
        synchronized(lock) {
            path = VaultPaths.uniquePath(folder, VaultPaths.sanitizeTitle(title), ".md") { isTaken(it) }
            writeFile(path, text.toByteArray(Charsets.UTF_8))
            markWritten(path)
            state.save()
        }
        notifyChanged(setOf(path))
        return path
    }

    /** Creates an empty section: the folder plus its `.keep` (SPEC 2). */
    fun createFolder(parent: String, name: String): String {
        val path: String
        synchronized(lock) {
            path = VaultPaths.uniquePath(parent, VaultPaths.sanitizeTitle(name, 0), "") { isTaken(it) }
            file(path).mkdirs()
            val keep = "$path/.keep"
            writeFile(keep, ByteArray(0))
            markWritten(keep)
            state.save()
        }
        notifyChanged(setOf(path))
        return path
    }

    /** Ensures a folder exists (for quick capture's Inbox). */
    fun ensureFolder(path: String) {
        if (path.isEmpty()) return
        val have = existingCase(path)
        if (have != null && file(have).isDirectory) return
        val parent = VaultPaths.parent(path)
        ensureFolder(parent)
        createFolder(existingCase(parent) ?: parent, VaultPaths.name(path))
    }

    /** Renames or moves a file or folder. Returns false when [to] is taken. */
    fun move(from: String, to: String): Boolean {
        if (from == to) return true
        val changed = HashSet<String>()
        synchronized(lock) {
            val src = file(from)
            if (!src.exists()) return false
            val dst = file(to)
            val caseOnly = from.equals(to, ignoreCase = true)
            if (!caseOnly && isTaken(to)) return false
            if (src.isDirectory && (to + "/").startsWith("$from/")) return false
            val moved = if (src.isDirectory) {
                allFiles().filter { it.startsWith("$from/") }.map { it to to + it.substring(from.length) }
            } else listOf(from to to)
            dst.parentFile?.mkdirs()
            if (caseOnly) {
                val tmp = File(src.path + ".case" + TMP_SUFFIX)
                src.renameTo(tmp); tmp.renameTo(dst)
            } else if (!src.renameTo(dst)) return false
            for ((a, b) in moved) {
                moveEntry(a, b, caseOnly)
                moveBase(a, b)
                changed.add(a); changed.add(b)
            }
            pruneEmptyDirs(VaultPaths.parent(from))
            state.save()
        }
        changed.add(from); changed.add(to)
        notifyChanged(changed)
        return true
    }

    private fun moveEntry(a: String, b: String, caseOnly: Boolean) {
        val key = state.keyFor(a)
        val e = key?.let { state.get(it) }
        if (caseOnly) {
            // Only the letter case changes: one entry, which remembers the old spelling (with its
            // base) so the push can send POST /move.
            if (e == null) { state.put(b, Entry(null, true)); return }
            state.remove(key)
            if (e.base != null && e.movedFrom == null) e.movedFrom = key
            e.dirty = true
            state.put(b, e)
            return
        }
        // What is left at the old path: a delete to push, if the hub had it.
        val origin: String?
        if (e == null) {
            origin = null
        } else if (e.base == null) {
            state.remove(key)
            origin = e.movedFrom
        } else {
            e.dirty = true
            origin = key
        }
        val targetKey = state.keyFor(b)
        val target = targetKey?.let { state.get(it) }
        if (target != null && target.base != null) {
            // Moving onto a path whose delete is not pushed yet: it becomes an edit of that file.
            target.dirty = true
            target.movedFrom = null
            if (targetKey != b) { state.remove(targetKey); state.put(b, target) }
        } else {
            state.put(b, Entry(null, true, 0, origin))
        }
    }

    /** Deletes a file or a whole folder. */
    fun delete(path: String) {
        val changed = HashSet<String>()
        synchronized(lock) {
            val f = file(path)
            if (!f.exists()) return
            val files = if (f.isDirectory) allFiles().filter { it.startsWith("$path/") } else listOf(path)
            for (p in files) {
                file(p).delete()
                markDeleted(p)
                changed.add(p)
            }
            if (f.isDirectory) f.deleteRecursively()
            pruneEmptyDirs(VaultPaths.parent(path))
            state.save()
        }
        changed.add(path)
        notifyChanged(changed)
    }

    private fun markDeleted(p: String) {
        val key = state.keyFor(p) ?: return
        val e = state.get(key) ?: return
        if (e.base == null) state.remove(key) else e.dirty = true
        File(baseDir, key).delete()
    }

    /** Saves an image per SPEC 2.3 and returns its vault path (without the leading `/`). */
    fun saveAttachment(data: ByteArray, ext: String, now: Instant = Instant.now()): String {
        val t = now.atZone(ZoneOffset.UTC)
        val path: String
        synchronized(lock) {
            var p: String
            do {
                p = "_attachments/%04d/%02d/%s.%s".format(t.year, t.monthValue, randomId(), ext)
            } while (exists(p))
            path = p
            writeFile(path, data)
            markWritten(path)
            state.save()
        }
        notifyChanged(setOf(path))
        return path
    }

    // ------------------------------------------------------------------ for the sync engine

    internal fun writeFile(path: String, data: ByteArray) {
        val f = file(path)
        f.parentFile?.mkdirs()
        val tmp = File(f.path + TMP_SUFFIX)
        tmp.writeBytes(data)
        if (!tmp.renameTo(f)) {
            f.delete()
            if (!tmp.renameTo(f)) { f.writeBytes(data); tmp.delete() }
        }
    }

    internal fun saveBase(path: String, data: ByteArray) {
        if (!VaultPaths.isNote(path)) return
        val f = File(baseDir, path)
        f.parentFile?.mkdirs()
        f.writeBytes(data)
    }

    internal fun dropBase(path: String) {
        File(baseDir, path).delete()
    }

    private fun moveBase(a: String, b: String) {
        val f = File(baseDir, a)
        if (f.exists()) {
            val t = File(baseDir, b)
            t.parentFile?.mkdirs()
            t.delete()
            f.renameTo(t)
        }
    }

    /** The base copy of a note: the version last synced. */
    fun baseCopy(path: String): ByteArray? = File(baseDir, path).takeIf { it.isFile }?.readBytes()

    fun pruneEmptyDirs(folder: String) {
        var p = folder
        while (p.isNotEmpty()) {
            val d = file(p)
            val names = d.list() ?: return
            if (names.isNotEmpty()) return
            d.delete()
            p = VaultPaths.parent(p)
        }
    }

    /** Files on disk with no entry are new local files. */
    internal fun trackUntracked() {
        for (p in allFiles()) {
            if (state.keyFor(p) == null && VaultPaths.isValidPath(p)) state.put(p, Entry(null, true))
        }
    }

    fun pendingCount(): Int = synchronized(lock) { state.dirtyCount() }

    companion object {
        const val TMP_SUFFIX = ".tailnote-tmp"
        private val rnd = SecureRandom()
        private const val ALPHABET = "abcdefghijklmnopqrstuvwxyz0123456789"

        fun randomId(): String = (1..12).map { ALPHABET[rnd.nextInt(ALPHABET.length)] }.joinToString("")

        fun nowIso(now: Instant = Instant.now()): String =
            DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss'Z'").withZone(ZoneOffset.UTC).format(now)
    }
}
