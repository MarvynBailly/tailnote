package com.tailnote.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class MarkdownTest {
    @Test fun blocksAndMarks() {
        val t = "# Title\n\nSome **bold** and _it_ with [[Other|alias]] and [x](http://a.b).\n- [ ] task\n- item\n```\ncode\n```\n![](/_attachments/2026/12/abc.png)\n"
        val d = Md.parse(t)
        val kinds = d.blocks.map { it.kind }.filter { it != Md.BlockKind.Blank }
        assertEquals(listOf(Md.BlockKind.Heading, Md.BlockKind.Paragraph, Md.BlockKind.Task, Md.BlockKind.ListItem, Md.BlockKind.Code, Md.BlockKind.Image), kinds)
        val bold = d.spans.first { it.kind == Md.SpanKind.Bold }
        assertEquals("bold", t.substring(bold.start, bold.end))
        val wiki = d.spans.first { it.kind == Md.SpanKind.WikiLink }
        assertEquals("alias", t.substring(wiki.start, wiki.end))
        assertEquals("Other", wiki.data)
        val link = d.spans.first { it.kind == Md.SpanKind.Link }
        assertEquals("http://a.b", link.data)
        assertEquals("/_attachments/2026/12/abc.png", d.blocks.first { it.kind == Md.BlockKind.Image }.url)
        val task = d.blocks.first { it.kind == Md.BlockKind.Task }
        assertEquals('[', t[task.markerStart])
    }

    @Test fun codeIsNotEmphasis() {
        val d = Md.parse("a `**not bold**` b")
        assertTrue(d.spans.none { it.kind == Md.SpanKind.Bold })
        assertTrue(d.spans.any { it.kind == Md.SpanKind.Code })
    }

    @Test fun snakeCaseIsNotItalic() {
        val d = Md.parse("my_var_name here")
        assertTrue(d.spans.none { it.kind == Md.SpanKind.Italic })
    }

    @Test fun preview() {
        assertEquals("Hello world", Md.preview("\n# Hello **world**\nmore"))
    }

    @Test fun editOps() {
        val w = EditOps.toggleWrap(EditOps.Edit("a word b", 2, 6), "**")
        assertEquals("a **word** b", w.text)
        assertEquals(EditOps.Edit("a word b", 2, 6), EditOps.toggleWrap(w, "**"))
        assertEquals("- [ ] buy milk", EditOps.toggleTask(EditOps.Edit("buy milk", 3, 3)).text)
        assertEquals("buy milk", EditOps.toggleTask(EditOps.Edit("- [ ] buy milk", 3, 3)).text)
        assertEquals("# T", EditOps.cycleHeading(EditOps.Edit("T", 0, 0)).text)
        assertEquals("## T", EditOps.cycleHeading(EditOps.Edit("# T", 0, 0)).text)
        assertEquals("T", EditOps.cycleHeading(EditOps.Edit("### T", 0, 0)).text)
        assertEquals("a\n  b", EditOps.indent(EditOps.Edit("a\nb", 3, 3)).text)
        assertEquals("- [x] t", EditOps.toggleTaskAt("- [ ] t", 2))
        val img = EditOps.insertBlock(EditOps.Edit("abc", 3, 3), "![](/x.png)")
        assertEquals("abc\n![](/x.png)\n", img.text)
    }

    @Test fun listContinues() {
        val (t, c) = EditOps.continueList("- [x] one", "- [x] one\n")!!
        assertEquals("- [x] one\n- [ ] ", t)
        assertEquals(t.length, c)
        assertEquals("1. a\n2. " to 8, EditOps.continueList("1. a", "1. a\n"))
        assertEquals("a\n" to 2, EditOps.continueList("a\n- ", "a\n- \n")?.let { it })
        assertNull(EditOps.continueList("plain", "plain\n"))
        // Caret before a blank line: the inserted newline sits next to other newlines.
        assertEquals("- a\n- \n\nb" to 6, EditOps.continueList("- a\n\nb", "- a\n\n\nb", 4))
    }
}
