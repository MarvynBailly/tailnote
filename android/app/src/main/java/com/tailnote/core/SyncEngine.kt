package com.tailnote.core

import java.io.File
import java.time.LocalDate
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/**
 * The client algorithm of SPEC 5: pull changes from the hub, push local changes, and make
 * conflict copies (SPEC 2.5) when both sides changed a file.
 *
 * Network waits (the long poll) happen outside any lock. Applying a pull and running a push are
 * serialized with [syncLock]; each file operation also holds the vault's lock, so the editor can
 * keep writing while a sync runs.
 */
class SyncEngine(
    private val vault: Vault,
    private val client: HubClient,
    private val device: String,
    private val today: () -> String = { LocalDate.now().toString() },
) {
    private val syncLock = ReentrantLock()

    data class Report(val changed: Set<String>, val conflicts: List<String>, val errors: List<String>)

    private val changed = HashSet<String>()
    private val conflicts = ArrayList<String>()
    private val errors = ArrayList<String>()

    private fun report(): Report {
        val r = Report(HashSet(changed), ArrayList(conflicts), ArrayList(errors))
        changed.clear(); conflicts.clear(); errors.clear()
        return r
    }

    /** Pull, push, pull. Throws [HubUnreachable] / [HubError] when the hub cannot be used. */
    fun sync(): Report {
        val a = pull(0)
        val b = push()
        val c = if (b.changed.isNotEmpty()) pull(0) else Report(emptySet(), emptyList(), emptyList())
        return Report(a.changed + b.changed + c.changed, a.conflicts + b.conflicts + c.conflicts, a.errors + b.errors + c.errors)
    }

    // ------------------------------------------------------------------ pull

    fun pull(waitSeconds: Int = 0): Report {
        val since = synchronized(vault.lock) { vault.state.lastSeq }
        val list = client.changes(since, waitSeconds)
        syncLock.withLock {
            applyChanges(list.changes)
            synchronized(vault.lock) {
                if (list.seq > vault.state.lastSeq) vault.state.lastSeq = list.seq
                vault.state.save()
            }
            val r = report()
            vault.notifyChanged(r.changed)
            return r
        }
    }

    private fun applyChanges(changes: List<Change>) {
        // A move shows as a delete of the old path and a put of the new one with the same hash.
        // Keep the deleted local file aside so the put can reuse it instead of downloading.
        val putHashes = changes.filter { !it.deleted && it.hash != null }.map { it.hash!! }.toSet()
        val stash = HashMap<String, File>()
        val stashDir = File(vault.root.parentFile, "sync-stash").apply { deleteRecursively(); mkdirs() }
        try {
            for (c in changes.sortedBy { it.seq }) {
                if (!VaultPaths.isValidPath(c.path)) continue
                applyChange(c, null, stash, putHashes, stashDir)
            }
        } finally {
            stashDir.deleteRecursively()
        }
    }

    /**
     * Applies the newest state of one path (SPEC 5, pull step 2). [preloaded] is the remote file
     * when the caller already has it.
     */
    private fun applyChange(
        c: Change,
        preloaded: Pair<ByteArray, String>?,
        stash: MutableMap<String, File> = HashMap(),
        putHashes: Set<String> = emptySet(),
        stashDir: File? = null,
    ) {
        var data = preloaded
        var attempts = 0
        while (attempts++ < 4) {
            val needData = synchronized(vault.lock) { decideAndApply(c, data, stash, putHashes, stashDir) }
            if (!needData) return
            // Download outside the lock, then decide again with the bytes in hand.
            val stashed = c.hash?.let { stash[it] }
            data = if (stashed != null && stashed.exists()) {
                stashed.readBytes().let { it to Hashes.sha256(it) }
            } else {
                client.getFile(c.path) ?: return // gone since; a later change will say so
            }
        }
    }

    /** Returns true when the remote bytes are needed first. Runs under the vault lock. */
    private fun decideAndApply(
        c: Change,
        data: Pair<ByteArray, String>?,
        stash: MutableMap<String, File>,
        putHashes: Set<String>,
        stashDir: File?,
    ): Boolean {
        val st = vault.state
        val key = st.keyFor(c.path) ?: vault.existingCase(c.path)?.takeIf { vault.file(it).isFile } ?: c.path
        val e = st.get(key)
        if (e != null && c.seq != 0L && c.seq <= e.seq) return false // older than what we have
        val local = vault.file(key)
        val localExists = local.isFile
        val dirty = (e == null && localExists) || (e?.dirty == true)

        fun takeRemote(): Boolean {
            if (c.deleted) {
                if (localExists) {
                    val b = e?.base
                    if (stashDir != null && b != null && b in putHashes && !stash.containsKey(b)) {
                        val t = File(stashDir, b)
                        if (!local.renameTo(t)) local.delete() else stash[b] = t
                    } else local.delete()
                    vault.pruneEmptyDirs(VaultPaths.parent(key))
                }
                st.remove(key)
                vault.dropBase(key)
                changed.add(key)
                return false
            }
            if (data == null) return true
            if (key != c.path && localExists) {
                // Same file, other letter case on the hub: take the hub's spelling.
                File(vault.root, c.path).parentFile?.mkdirs()
                val tmp = File(local.path + ".case" + Vault.TMP_SUFFIX)
                local.renameTo(tmp); tmp.renameTo(vault.file(c.path))
                vault.pruneEmptyDirs(VaultPaths.parent(key))
                st.remove(key)
                vault.dropBase(key)
            }
            vault.writeFile(c.path, data.first)
            vault.saveBase(c.path, data.first)
            st.put(c.path, Entry(data.second, false, c.seq))
            changed.add(c.path)
            return false
        }

        if (!dirty) {
            if (!c.deleted && localExists && e?.base == c.hash) {
                e!!.seq = c.seq
                return false
            }
            if (c.deleted && !localExists) {
                if (e != null) st.remove(key)
                return false
            }
            return takeRemote()
        }

        // The local file changed too.
        val base = e?.base
        if (!c.deleted && c.hash == base) {
            if (e != null) e.seq = maxOf(e.seq, c.seq)
            return false // keep the local edit; the push sends it
        }
        if (!localExists) {
            // Deleted here. Deleted there too: done. Changed there: the hub's version wins, so
            // nothing written anywhere is lost.
            if (c.deleted) {
                st.remove(key); vault.dropBase(key); return false
            }
            if (e?.movedFrom == null && st.all().any { it.second.movedFrom == key }) {
                // The local file was moved away and the hub changed the old one: keep both.
                st.all().filter { it.second.movedFrom == key }.forEach { it.second.movedFrom = null }
            }
            return takeRemote()
        }
        if (!c.deleted && c.hash != null && Hashes.sha256(local.readBytes()) == c.hash) {
            // Both sides made the same change.
            st.put(key, Entry(c.hash, false, c.seq))
            if (key != c.path) return takeRemote()
            return false
        }
        if (c.deleted) {
            // Deleted on the hub, edited here: keep the edit as a new file.
            e?.let { it.base = null; it.seq = c.seq; it.movedFrom = null }
            if (e == null) st.put(key, Entry(null, true, c.seq))
            vault.dropBase(key)
            return false
        }
        // Both changed: conflict (SPEC 2.5). The local text moves to the conflict copy, then the
        // hub's version is applied as the note.
        if (data == null) return true
        val copy = VaultPaths.conflictCopyPath(c.path, today(), device) { p ->
            vault.existingCase(p) != null || (st.keyFor(p)?.let { st.get(it) } != null)
        }
        val bytes = local.readBytes()
        vault.writeFile(copy, bytes)
        st.put(copy, Entry(null, true))
        conflicts.add(copy)
        changed.add(copy)
        st.remove(key)
        vault.dropBase(key)
        if (key != c.path) local.delete()
        vault.writeFile(c.path, data.first)
        vault.saveBase(c.path, data.first)
        st.put(c.path, Entry(data.second, false, c.seq))
        changed.add(c.path)
        return false
    }

    // ------------------------------------------------------------------ push

    fun push(): Report {
        syncLock.withLock {
            synchronized(vault.lock) { vault.trackUntracked(); vault.state.save() }
            val tried = HashMap<String, Int>()
            while (true) {
                val next = synchronized(vault.lock) {
                    val dirty = vault.state.all().filter { it.second.dirty && (tried[it.first] ?: 0) < 3 }
                    // Moves first (they need the old path's delete still pending), then writes,
                    // then deletes.
                    dirty.sortedBy { (p, e) ->
                        when {
                            e.movedFrom != null -> 0
                            vault.file(p).isFile -> 1
                            else -> 2
                        }
                    }.firstOrNull()?.first
                } ?: break
                tried[next] = (tried[next] ?: 0) + 1
                try {
                    pushOne(next)
                } catch (e: HubError) {
                    if (e.status == 401) throw e
                    errors.add("$next: ${e.message}")
                    tried[next] = 99 // not again in this run
                }
            }
            synchronized(vault.lock) { vault.state.save() }
            val r = report()
            vault.notifyChanged(r.changed)
            return r
        }
    }

    private fun pushOne(path: String) {
        // Snapshot under the lock; network outside it.
        val e: Entry
        val bytes: ByteArray?
        synchronized(vault.lock) {
            e = vault.state.get(path) ?: return
            if (!e.dirty) return
            bytes = vault.read(path)
        }

        // A rename or move: POST /move, then any edit goes as a normal PUT.
        val from = e.movedFrom
        if (from != null && bytes != null) {
            val caseOnly = e.base != null
            val oldBase = if (caseOnly) e.base else synchronized(vault.lock) {
                vault.state.get(from)?.takeIf { it.dirty && it.base != null && !vault.file(from).exists() }?.base
            }
            if (oldBase != null) {
                val r = client.move(from, path, oldBase)
                synchronized(vault.lock) {
                    val cur = vault.state.get(path)
                    if (r is WriteResult.Ok) {
                        if (!caseOnly) vault.state.remove(from)
                        cur?.let {
                            it.base = oldBase; it.seq = r.seq; it.movedFrom = null
                            it.dirty = vault.hashOf(path) != oldBase
                        }
                        vault.baseCopy(from)?.let { b -> vault.saveBase(path, b) }
                        if (!caseOnly) vault.dropBase(from)
                        changed.add(path)
                    } else {
                        // The hub's old file changed, is gone, or the new path is taken: send it as
                        // a delete of the old path (if any) plus a new file.
                        cur?.movedFrom = null
                        if (caseOnly) cur?.base = null
                    }
                    vault.state.save()
                }
                return
            }
            synchronized(vault.lock) { e.movedFrom = null }
        }

        if (bytes != null) {
            val h = Hashes.sha256(bytes)
            if (h == e.base) {
                synchronized(vault.lock) { if (vault.hashOf(path) == h) e.dirty = false }
                return
            }
            when (val r = client.put(path, bytes, e.base)) {
                is WriteResult.Ok -> synchronized(vault.lock) {
                    val hash = r.hash ?: h
                    e.base = hash; e.seq = r.seq
                    e.dirty = vault.hashOf(path) != hash
                    vault.saveBase(path, bytes)
                    vault.state.save()
                    changed.add(path)
                }
                is WriteResult.Precondition -> resolve(path)
                is WriteResult.Clash -> errors.add("$path: ${r.code}")
                WriteResult.NotFound -> errors.add("$path: not found")
            }
        } else {
            val base = e.base
            if (base == null) {
                synchronized(vault.lock) { vault.state.remove(path); vault.state.save() }
                return
            }
            when (client.delete(path, base)) {
                is WriteResult.Ok, WriteResult.NotFound -> synchronized(vault.lock) {
                    if (!vault.file(path).exists()) {
                        vault.state.remove(path)
                        vault.dropBase(path)
                    }
                    vault.state.save()
                    changed.add(path)
                }
                is WriteResult.Precondition -> resolve(path)
                is WriteResult.Clash -> errors.add("$path: clash")
            }
        }
    }

    /** After a 412: pull that one path, which runs the conflict rule. */
    private fun resolve(path: String) {
        val remote = client.getFile(path)
        val c = if (remote == null) Change(0, path, true, null, 0, 0.0)
        else Change(0, path, false, remote.second, remote.first.size.toLong(), 0.0)
        applyChange(c, remote)
        synchronized(vault.lock) { vault.state.save() }
    }
}
