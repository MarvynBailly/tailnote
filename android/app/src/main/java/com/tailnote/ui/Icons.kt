package com.tailnote.ui

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.addPathNodes
import androidx.compose.ui.unit.dp

/** Thin stroke icons (1.8 at 24), drawn from path data. Tinted where used. */
object Icons {
    private fun icon(name: String, vararg paths: String, width: Float = 1.8f): ImageVector {
        val b = ImageVector.Builder(name, 24.dp, 24.dp, 24f, 24f)
        for (p in paths) {
            b.addPath(
                pathData = addPathNodes(p),
                stroke = SolidColor(Color.White),
                strokeLineWidth = width,
                strokeLineCap = StrokeCap.Round,
                strokeLineJoin = StrokeJoin.Round,
            )
        }
        return b.build()
    }

    val files = icon("files", "M3 6.5A1.5 1.5 0 0 1 4.5 5H9l2 2h8.5A1.5 1.5 0 0 1 21 8.5v9a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z")
    val search = icon("search", "M11 4a7 7 0 1 0 0 14a7 7 0 1 0 0-14z", "M16.2 16.2L20.5 20.5")
    val plus = icon("plus", "M12 5v14", "M5 12h14")
    val recent = icon("recent", "M12 3a9 9 0 1 0 0 18a9 9 0 1 0 0-18z", "M12 7.5v4.5l3 2")
    val settings = icon("settings", "M4 7h9", "M17 7h3", "M4 17h3", "M11 17h9", "M15 5v4", "M9 15v4")
    val back = icon("back", "M15 5l-7 7 7 7")
    val history = icon("history", "M3.5 12a8.5 8.5 0 1 0 2.6-6.1", "M3.5 4.5v4h4", "M12 8v4l3 2")
    val more = icon("more", "M5.5 12h.01", "M12 12h.01", "M18.5 12h.01", width = 3f)
    val image = icon("image", "M4 5h16v14H4z", "M4 16l5-5 4 4 2.5-2.5L20 17", "M15.5 8.5h.01")
    val undo = icon("undo", "M9 14L4 9l5-5", "M4 9h10.5a5.5 5.5 0 0 1 0 11H11")
    val indent = icon("indent", "M4 6h16", "M11 10.5h9", "M11 15h9", "M4 19.5h16", "M4 10l3 2.5-3 2.5")
    val checklist = icon("checklist", "M4 5h4.5v4.5H4z", "M4 15.5l2 2 3-4", "M12 7.2h8", "M12 15.8h8")
    val pin = icon("pin", "M9 4h6", "M10 4v6l-3 4h10l-3-4V4", "M12 14v6")
    val close = icon("close", "M6 6l12 12", "M18 6L6 18")
    val check = icon("check", "M5 12.5l4.5 4.5L19 7.5")
    val sync = icon("sync", "M19.5 10.5A7.7 7.7 0 0 0 5.7 8", "M4.5 4.5v4h4", "M4.5 13.5A7.7 7.7 0 0 0 18.3 16", "M19.5 19.5v-4h-4")
    val trash = icon("trash", "M4 7h16", "M10 11v6", "M14 11v6", "M6 7l1 13h10l1-13", "M9 7V4h6v3")
    val chevronDown = icon("chevronDown", "M6 9l6 6 6-6")
    val chevronRight = icon("chevronRight", "M9 6l6 6-6 6")
    val note = icon("note", "M6 3h8l4 4v14H6z", "M14 3v4h4", "M9 12h6", "M9 16h6")
    val folderPlus = icon("folderPlus", "M3 6.5A1.5 1.5 0 0 1 4.5 5H9l2 2h8.5A1.5 1.5 0 0 1 21 8.5v9a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z", "M12 10v6", "M9 13h6")
    val warning = icon("warning", "M12 4l9 16H3z", "M12 10v4", "M12 17h.01")
    val tag = icon("tag", "M3 12V4h8l9 9-8 8z", "M7.5 8h.01")
    val move = icon("move", "M3 6.5A1.5 1.5 0 0 1 4.5 5H9l2 2h8.5A1.5 1.5 0 0 1 21 8.5v9a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z", "M9 13h6", "M13 11l2 2-2 2")
    val rename = icon("rename", "M4 20h4L19 9l-4-4L4 16z", "M13.5 6.5l4 4")
    val copy = icon("copy", "M8 8h12v12H8z", "M16 8V4H4v12h4")
    val palette = icon("palette", "M12 3a9 9 0 1 0 0 18c1.2 0 1.5-1 1-2s0-2 1.5-2H17a4 4 0 0 0 4-4c0-5.5-4-10-9-10z", "M7.5 11h.01", "M10.5 7.5h.01", "M15 7.5h.01")
    val keyboardHide = icon("keyboardHide", "M3 5h18v10H3z", "M7 8h.01", "M11 8h.01", "M15 8h.01", "M8 12h8", "M9 18l3 3 3-3")
}
