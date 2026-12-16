package com.tailnote.ui

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import com.tailnote.R

/** The palette of DESIGN.md (dark only). */
object C {
    val bgApp = Color(0xFF111418)
    val bgPane = Color(0xFF16191E)
    val bgEditor = Color(0xFF1B1F24)
    val bgRaised = Color(0xFF20262D)
    val bgSelected = Color(0xFF23303F)
    val border = Color(0xFF252A31)
    val borderControl = Color(0xFF2F3640)
    val text = Color(0xFFE6E8EB)
    val textBody = Color(0xFFD5DAE0)
    val textMuted = Color(0xFFA3ACB6)
    val textSyntax = Color(0xFF8A939D)
    val accent = Color(0xFF6CB6FF)
    val ok = Color(0xFF56D364)
    val warn = Color(0xFFE3B341)

    val noteColors = linkedMapOf(
        "red" to Color(0xFFF47067),
        "orange" to Color(0xFFF69D50),
        "yellow" to Color(0xFFE3B341),
        "green" to Color(0xFF56D364),
        "teal" to Color(0xFF39C5CF),
        "blue" to Color(0xFF6CB6FF),
        "purple" to Color(0xFFB083F0),
        "pink" to Color(0xFFF778BA),
        "gray" to Color(0xFF8A939D),
    )

    fun note(color: String?): Color? = color?.let { noteColors[it] }
}

object Fonts {
    val sans = FontFamily(
        Font(R.font.ibm_plex_sans_regular, FontWeight.Normal),
        Font(R.font.ibm_plex_sans_italic, FontWeight.Normal, FontStyle.Italic),
        Font(R.font.ibm_plex_sans_medium, FontWeight.Medium),
        Font(R.font.ibm_plex_sans_semibold, FontWeight.SemiBold),
        Font(R.font.ibm_plex_sans_bold, FontWeight.Bold),
        Font(R.font.ibm_plex_sans_bold_italic, FontWeight.Bold, FontStyle.Italic),
    )
    val mono = FontFamily(
        Font(R.font.ibm_plex_mono_regular, FontWeight.Normal),
        Font(R.font.ibm_plex_mono_medium, FontWeight.Medium),
        Font(R.font.ibm_plex_mono_bold, FontWeight.Bold),
    )
}

object T {
    val ui = TextStyle(fontFamily = Fonts.sans, fontSize = 16.sp, color = C.text)
    val body = TextStyle(fontFamily = Fonts.sans, fontSize = 17.sp, color = C.textBody, lineHeight = 26.sp)
    val label = TextStyle(fontFamily = Fonts.sans, fontSize = 14.sp, color = C.textMuted)
    val mono = TextStyle(fontFamily = Fonts.mono, fontSize = 15.sp, color = C.text)
    val monoSmall = TextStyle(fontFamily = Fonts.mono, fontSize = 13.sp, color = C.textMuted)
    val title = TextStyle(fontFamily = Fonts.sans, fontSize = 26.sp, fontWeight = FontWeight.Bold, color = C.text, lineHeight = 32.sp)
}
