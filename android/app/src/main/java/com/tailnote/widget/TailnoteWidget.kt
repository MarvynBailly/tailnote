package com.tailnote.widget

import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.glance.GlanceId
import androidx.glance.GlanceModifier
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidget
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.SizeMode
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.appwidget.cornerRadius
import androidx.glance.appwidget.lazy.LazyColumn
import androidx.glance.appwidget.lazy.items
import androidx.glance.appwidget.provideContent
import androidx.glance.background
import androidx.glance.layout.Alignment
import androidx.glance.layout.Box
import androidx.glance.layout.Column
import androidx.glance.layout.Row
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxSize
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.height
import androidx.glance.layout.padding
import androidx.glance.layout.size
import androidx.glance.layout.width
import androidx.glance.text.FontFamily
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import androidx.glance.unit.ColorProvider
import com.tailnote.CaptureActivity
import com.tailnote.MainActivity
import com.tailnote.TailnoteApp
import com.tailnote.core.NoteMeta

private val BG = Color(0xFF111418)
private val ROW = Color(0xFF16191E)
private val TEXT = Color(0xFFE6E8EB)
private val MUTED = Color(0xFFA3ACB6)
private val ACCENT = Color(0xFF6CB6FF)
private val WARN = Color(0xFFE3B341)

private val NOTE_COLORS = mapOf(
    "red" to Color(0xFFF47067), "orange" to Color(0xFFF69D50), "yellow" to Color(0xFFE3B341),
    "green" to Color(0xFF56D364), "teal" to Color(0xFF39C5CF), "blue" to Color(0xFF6CB6FF),
    "purple" to Color(0xFFB083F0), "pink" to Color(0xFFF778BA), "gray" to Color(0xFF8A939D),
)

/** Home-screen widget: the app name and a + (quick capture), then up to 6 pinned, then recent notes. */
class TailnoteWidget : GlanceAppWidget() {
    override val sizeMode = SizeMode.Exact

    override suspend fun provideGlance(context: Context, id: GlanceId) {
        val app = context.applicationContext as TailnoteApp
        provideContent {
            val all by app.notes.collectAsState()
            val notes = (all.values.filter { it.pinned }.sortedBy { it.title.lowercase() } +
                all.values.filter { !it.pinned }.sortedByDescending { it.modified }).take(6)
            WidgetBody(context, notes)
        }
    }
}

class TailnoteWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget: GlanceAppWidget = TailnoteWidget()
}

@Composable
private fun WidgetBody(context: Context, notes: List<NoteMeta>) {
    Column(
        GlanceModifier.fillMaxSize().background(BG).cornerRadius(18.dp).padding(horizontal = 10.dp, vertical = 8.dp),
    ) {
        Row(
            GlanceModifier.fillMaxWidth().padding(start = 6.dp, bottom = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                "Tailnote",
                GlanceModifier.defaultWeight().clickable(actionStartActivity(Intent(context, MainActivity::class.java))),
                style = TextStyle(color = ColorProvider(TEXT), fontSize = 17.sp, fontWeight = FontWeight.Bold),
            )
            Box(
                GlanceModifier.size(40.dp).background(ACCENT).cornerRadius(20.dp)
                    .clickable(actionStartActivity(Intent(context, CaptureActivity::class.java))),
                contentAlignment = Alignment.Center,
            ) {
                Text("+", style = TextStyle(color = ColorProvider(BG), fontSize = 24.sp, fontWeight = FontWeight.Bold))
            }
        }
        if (notes.isEmpty()) {
            Text("No notes yet. Tap + to write one.", GlanceModifier.padding(6.dp),
                style = TextStyle(color = ColorProvider(MUTED), fontSize = 14.sp))
        } else {
            LazyColumn(GlanceModifier.fillMaxSize()) {
                items(notes, itemId = { it.path.hashCode().toLong() }) { n ->
                    Column(GlanceModifier.fillMaxWidth().padding(bottom = 4.dp)) {
                        Row(
                            GlanceModifier.fillMaxWidth().height(44.dp).background(ROW).cornerRadius(10.dp)
                                .padding(horizontal = 12.dp)
                                .clickable(actionStartActivity(openIntent(context, n.path))),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            val dot = NOTE_COLORS[n.color]
                            if (dot != null) {
                                Box(GlanceModifier.size(8.dp).background(dot).cornerRadius(4.dp)) {}
                                Spacer(GlanceModifier.width(10.dp))
                            }
                            Text(
                                n.title,
                                GlanceModifier.defaultWeight(),
                                style = TextStyle(color = ColorProvider(if (n.isConflict) WARN else TEXT), fontSize = 15.sp, fontFamily = FontFamily.Monospace),
                                maxLines = 1,
                            )
                            if (n.pinned) Text("pinned", style = TextStyle(color = ColorProvider(MUTED), fontSize = 11.sp))
                        }
                    }
                }
            }
        }
    }
}

private fun openIntent(context: Context, path: String) =
    Intent(context, MainActivity::class.java)
        .setData(Uri.parse("tailnote://note/" + Uri.encode(path)))
        .putExtra(MainActivity.EXTRA_PATH, path)
        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
