package com.tailnote

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import androidx.work.CoroutineWorker
import androidx.work.WorkerParameters
import com.tailnote.core.HubClient
import com.tailnote.core.HubError
import com.tailnote.core.HubUnreachable
import com.tailnote.core.SyncEngine
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.net.URI

/** The status line of SPEC 5. */
data class SyncStatus(
    val state: State,
    val pending: Int = 0,
    val message: String = "",
    val conflicts: List<String> = emptyList(),
) {
    enum class State { Synced, Syncing, Offline, Unreachable, Error, Idle, NoHub }

    fun label(): String = when (state) {
        State.Synced -> if (pending > 0) "Syncing…" else "Synced"
        State.Syncing -> "Syncing…"
        State.Offline -> if (pending > 0) "Offline · $pending ${if (pending == 1) "change" else "changes"} waiting" else "Offline"
        State.Unreachable -> if (pending > 0) "Hub unreachable · $pending waiting" else "Hub unreachable"
        State.Error -> message.ifEmpty { "Sync error" }
        State.NoHub -> "No hub set · tap to open Settings"
        State.Idle -> if (pending > 0) "$pending ${if (pending == 1) "change" else "changes"} waiting" else "Not synced yet"
    }
}

/**
 * Runs the sync engine: a long-poll loop while the app is open, a push 2 s after the last edit,
 * and one-off syncs (Sync now, the background worker).
 */
class SyncManager(private val app: TailnoteApp) {
    private val scope = app.scope
    private val _status = MutableStateFlow(
        SyncStatus(if (app.settings.hubUrl.isBlank()) SyncStatus.State.NoHub else SyncStatus.State.Idle, app.vault.pendingCount())
    )

    /** No hub URL yet: the app works offline and says so until one is set in Settings. */
    private fun hubSet() = app.settings.hubUrl.isNotBlank()
    val status: StateFlow<SyncStatus> = _status

    @Volatile private var engine: SyncEngine = build()
    private var loopJob: Job? = null
    private var pushJob: Job? = null
    @Volatile private var foreground = 0

    init {
        val cm = app.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
        try {
            cm.registerDefaultNetworkCallback(object : ConnectivityManager.NetworkCallback() {
                override fun onAvailable(network: Network) {
                    // Back online: push what waited, and restart the loop's wait.
                    if (foreground > 0) restartLoop()
                    requestPush(500)
                }

                override fun onLost(network: Network) {
                    setStatus(SyncStatus.State.Offline)
                }
            })
        } catch (_: Exception) {
        }
        app.vault.addListener { refreshPending() }
    }

    private fun build(): SyncEngine {
        val s = app.settings
        return SyncEngine(app.vault, HubClient(s.hubUrl, s.deviceName, s.token), s.deviceName)
    }

    fun client() = HubClient(app.settings.hubUrl, app.settings.deviceName, app.settings.token)

    /** After the settings changed. A new hub means catching up from the start. */
    fun reconfigure(hubChanged: Boolean) {
        if (hubChanged) synchronized(app.vault.lock) {
            app.vault.state.lastSeq = 0
            app.vault.state.save()
        }
        engine = build()
        if (foreground > 0) restartLoop()
        requestPush(0)
    }

    fun hubHost(): String = if (!hubSet()) "" else try {
        URI(app.settings.hubUrl.let { if ("://" in it) it else "http://$it" }).host ?: app.settings.hubUrl
    } catch (_: Exception) {
        app.settings.hubUrl
    }

    fun hasNetwork(): Boolean {
        val cm = app.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
        val caps = cm.getNetworkCapabilities(cm.activeNetwork) ?: return false
        return caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
    }

    private fun refreshPending() {
        val s = _status.value
        _status.value = s.copy(pending = app.vault.pendingCount())
    }

    private fun setStatus(state: SyncStatus.State, message: String = "", conflicts: List<String>? = null) {
        val cur = _status.value
        _status.value = SyncStatus(state, app.vault.pendingCount(), message, conflicts ?: cur.conflicts)
    }

    private fun fail(e: Exception) {
        when {
            e is HubError && e.status == 401 -> setStatus(SyncStatus.State.Error, "Hub needs a token")
            e is HubError -> setStatus(SyncStatus.State.Error, "Hub error: ${e.code}")
            !hasNetwork() -> setStatus(SyncStatus.State.Offline)
            else -> setStatus(SyncStatus.State.Unreachable, e.message ?: "")
        }
    }

    // ------------------------------------------------------------------ foreground loop

    fun onForeground() {
        foreground++
        if (foreground == 1) restartLoop()
    }

    fun onBackground() {
        foreground = (foreground - 1).coerceAtLeast(0)
        if (foreground == 0) {
            loopJob?.cancel(); loopJob = null
            // Leaving the app: push now rather than in 2 s.
            requestPush(0)
        }
    }

    private fun restartLoop() {
        loopJob?.cancel()
        if (!hubSet()) { setStatus(SyncStatus.State.NoHub); return }
        loopJob = scope.launch(Dispatchers.IO) {
            var first = true
            var backoff = 3_000L
            while (isActive) {
                try {
                    if (first) setStatus(SyncStatus.State.Syncing)
                    val r = engine.pull(if (first) 0 else 25)
                    if (app.vault.pendingCount() > 0) {
                        setStatus(SyncStatus.State.Syncing)
                        val p = engine.push()
                        noteConflicts(p.conflicts)
                    }
                    noteConflicts(r.conflicts)
                    if (!isActive) break
                    setStatus(SyncStatus.State.Synced)
                    first = false
                    backoff = 3_000L
                } catch (e: Exception) {
                    if (!isActive) break
                    fail(e)
                    first = true
                    delay(backoff)
                    backoff = (backoff * 2).coerceAtMost(60_000L)
                }
            }
        }
    }

    private fun noteConflicts(c: List<String>) {
        if (c.isNotEmpty()) _status.value = _status.value.copy(conflicts = _status.value.conflicts + c)
    }

    // ------------------------------------------------------------------ push and one-off syncs

    /** Push [delayMs] after the last call (SPEC 5: 2 s after the last edit). */
    fun requestPush(delayMs: Long = 2_000) {
        refreshPending()
        pushJob?.cancel()
        pushJob = scope.launch(Dispatchers.IO) {
            delay(delayMs)
            if (app.vault.pendingCount() == 0) return@launch
            if (!hubSet()) { setStatus(SyncStatus.State.NoHub); return@launch }
            try {
                setStatus(SyncStatus.State.Syncing)
                val r = engine.push()
                noteConflicts(r.conflicts)
                // Without the long poll running, pull now (it would otherwise wake on its own).
                if (foreground == 0) engine.pull(0)
                setStatus(SyncStatus.State.Synced)
            } catch (e: Exception) {
                fail(e)
            }
        }
    }

    /** "Sync now": pull, push, pull. Returns an error text or null. */
    suspend fun syncNow(): String? = withContext(Dispatchers.IO) {
        if (!hubSet()) {
            setStatus(SyncStatus.State.NoHub)
            return@withContext "No hub URL set. Enter it in Settings."
        }
        try {
            setStatus(SyncStatus.State.Syncing)
            val r = engine.sync()
            noteConflicts(r.conflicts)
            setStatus(SyncStatus.State.Synced)
            if (r.errors.isNotEmpty()) r.errors.joinToString("\n") else null
        } catch (e: Exception) {
            fail(e)
            _status.value.label()
        }
    }
}

/** Background sync every 15 minutes with a network (SPEC/DESIGN: WorkManager). */
class SyncWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        val app = applicationContext as TailnoteApp
        // Offline or hub down: try again at the next period (no retry storm).
        app.sync.syncNow()
        return Result.success()
    }
}
