package com.tailnote

import android.content.Intent
import android.graphics.Color
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import com.tailnote.core.VaultPaths
import com.tailnote.ui.AppRoot
import com.tailnote.ui.Nav
import com.tailnote.ui.Screen

class MainActivity : ComponentActivity() {
    private lateinit var nav: Nav

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
        )
        super.onCreate(savedInstanceState)
        nav = Nav(app)
        nav.lastNote = app.settings.lastNote
        handle(intent)
        setContent { AppRoot(nav) }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handle(intent)
    }

    private fun handle(intent: Intent?) {
        val path = intent?.getStringExtra(EXTRA_PATH) ?: return
        intent.removeExtra(EXTRA_PATH)
        if (!app.vault.exists(path)) return
        nav.openFolder(VaultPaths.parent(path))
        nav.openNote(path)
    }

    override fun onStart() {
        super.onStart()
        app.sync.onForeground()
    }

    override fun onStop() {
        super.onStop()
        app.sync.onBackground()
    }

    companion object {
        const val EXTRA_PATH = "com.tailnote.PATH"
    }
}

@Suppress("unused")
private val keepScreenImport = Screen.Recent
