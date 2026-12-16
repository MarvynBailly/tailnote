package com.tailnote

import android.app.Application
import android.content.Context
import android.os.Build
import androidx.work.Constraints
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import com.tailnote.core.NoteIndex
import com.tailnote.core.NoteMeta
import com.tailnote.core.Vault
import com.tailnote.widget.TailnoteWidget
import androidx.glance.appwidget.updateAll
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.FlowPreview
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.debounce
import kotlinx.coroutines.launch
import java.io.File
import java.util.concurrent.TimeUnit

class Settings(context: Context) {
    private val prefs = context.getSharedPreferences("settings", Context.MODE_PRIVATE)

    var hubUrl: String
        get() = prefs.getString("hubUrl", null) ?: DEFAULT_HUB
        set(v) = prefs.edit().putString("hubUrl", v.trim()).apply()

    var deviceName: String
        get() = prefs.getString("device", null) ?: defaultDevice()
        set(v) = prefs.edit().putString("device", v.trim()).apply()

    var token: String
        get() = prefs.getString("token", "") ?: ""
        set(v) = prefs.edit().putString("token", v.trim()).apply()

    var captureFolder: String
        get() = prefs.getString("captureFolder", null) ?: "Inbox"
        set(v) = prefs.edit().putString("captureFolder", v.trim('/', ' ')).apply()

    var lastNote: String?
        get() = prefs.getString("lastNote", null)
        set(v) = prefs.edit().putString("lastNote", v).apply()

    companion object {
        /** No built-in hub: the user enters theirs (for example http://my-pc:8790) in Settings. */
        const val DEFAULT_HUB = ""

        /** SPEC 6: the phone model, lower case, spaces to `-`. */
        fun defaultDevice(): String = Build.MODEL.lowercase().trim().replace(Regex("\\s+"), "-")
    }
}

class TailnoteApp : Application() {
    lateinit var settings: Settings
    lateinit var vault: Vault
    lateinit var index: NoteIndex
    lateinit var sync: SyncManager
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)

    private val _notes = MutableStateFlow<Map<String, NoteMeta>>(emptyMap())
    /** All notes, updated whenever the vault changes. */
    val notes: StateFlow<Map<String, NoteMeta>> = _notes

    /** Bumped on every vault change; screens that list folders watch it. */
    val vaultVersion = MutableStateFlow(0L)
    private val widgetPoke = MutableSharedFlow<Unit>(extraBufferCapacity = 1)
    private val pendingPaths = HashSet<String>()
    private val indexPoke = MutableSharedFlow<Unit>(extraBufferCapacity = 1)

    @OptIn(FlowPreview::class)
    override fun onCreate() {
        super.onCreate()
        instance = this
        settings = Settings(this)
        vault = Vault(File(filesDir, "vault"), File(filesDir, "sync"))
        index = NoteIndex(vault)
        sync = SyncManager(this)
        scope.launch(Dispatchers.IO) {
            index.rebuild()
            _notes.value = index.notes
            widgetPoke.tryEmit(Unit)
        }
        vault.addListener { paths ->
            synchronized(pendingPaths) { pendingPaths.addAll(paths) }
            vaultVersion.value = vaultVersion.value + 1
            indexPoke.tryEmit(Unit)
        }
        scope.launch(Dispatchers.IO) {
            indexPoke.debounce(150).collect {
                val paths = synchronized(pendingPaths) { HashSet(pendingPaths).also { pendingPaths.clear() } }
                index.update(paths)
                _notes.value = index.notes
                widgetPoke.tryEmit(Unit)
            }
        }
        scope.launch {
            widgetPoke.debounce(1000).collect {
                try { TailnoteWidget().updateAll(this@TailnoteApp) } catch (_: Exception) {}
            }
        }
        schedulePeriodicSync(this)
    }

    companion object {
        lateinit var instance: TailnoteApp
            private set

        fun schedulePeriodicSync(context: Context) {
            val req = PeriodicWorkRequestBuilder<SyncWorker>(15, TimeUnit.MINUTES)
                .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
                .build()
            WorkManager.getInstance(context)
                .enqueueUniquePeriodicWork("tailnote-sync", ExistingPeriodicWorkPolicy.KEEP, req)
        }
    }
}

val Context.app: TailnoteApp get() = applicationContext as TailnoteApp
