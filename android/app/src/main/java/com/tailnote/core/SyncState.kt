package com.tailnote.core

import org.json.JSONObject
import java.io.File

/**
 * Per-path sync state (SPEC 5): the hash of the version last synced ([base]), whether the local
 * file changed since ([dirty]), and the hub seq that set the base. A dirty entry whose file is
 * missing is a local delete waiting to be pushed. [movedFrom] marks a new path that came from a
 * local rename or move, so the push can send POST /move instead of delete + create.
 */
class Entry(
    var base: String?,
    var dirty: Boolean,
    var seq: Long = 0,
    var movedFrom: String? = null,
)

class SyncState(private val file: File) {
    var lastSeq: Long = 0
    private val entries = LinkedHashMap<String, Entry>()
    private val lower = HashMap<String, String>()

    init {
        load()
    }

    val paths: Set<String> get() = entries.keys

    fun get(path: String): Entry? = entries[path]

    /** The stored path that matches [path] case-insensitively. */
    fun keyFor(path: String): String? = if (entries.containsKey(path)) path else lower[path.lowercase()]

    fun put(path: String, e: Entry) {
        val old = lower[path.lowercase()]
        if (old != null && old != path) entries.remove(old)
        entries[path] = e
        lower[path.lowercase()] = path
    }

    fun remove(path: String): Entry? {
        val e = entries.remove(path) ?: return null
        if (lower[path.lowercase()] == path) lower.remove(path.lowercase())
        return e
    }

    fun all(): List<Pair<String, Entry>> = entries.map { it.key to it.value }

    fun dirtyCount() = entries.values.count { it.dirty }

    fun load() {
        entries.clear(); lower.clear(); lastSeq = 0
        if (!file.exists()) return
        try {
            val o = JSONObject(file.readText())
            lastSeq = o.optLong("lastSeq", 0)
            val es = o.optJSONObject("entries") ?: JSONObject()
            for (k in es.keys()) {
                val e = es.getJSONObject(k)
                put(k, Entry(
                    base = if (e.isNull("base")) null else e.optString("base"),
                    dirty = e.optBoolean("dirty"),
                    seq = e.optLong("seq"),
                    movedFrom = if (!e.has("movedFrom") || e.isNull("movedFrom")) null else e.getString("movedFrom"),
                ))
            }
        } catch (_: Exception) {
            // A broken state file: start over. Every local file then counts as new, and the pull
            // matches the ones the hub already has by hash.
            entries.clear(); lower.clear(); lastSeq = 0
        }
    }

    fun save() {
        val es = JSONObject()
        for ((k, e) in entries) {
            val o = JSONObject()
            o.put("base", e.base ?: JSONObject.NULL)
            o.put("dirty", e.dirty)
            o.put("seq", e.seq)
            if (e.movedFrom != null) o.put("movedFrom", e.movedFrom)
            es.put(k, o)
        }
        val root = JSONObject()
        root.put("lastSeq", lastSeq)
        root.put("entries", es)
        file.parentFile?.mkdirs()
        val tmp = File(file.path + ".tmp")
        tmp.writeText(root.toString())
        if (!tmp.renameTo(file)) {
            file.delete(); tmp.renameTo(file)
        }
    }
}
