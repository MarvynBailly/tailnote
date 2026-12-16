package com.tailnote.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class LinksTest {
    private val notes = listOf(
        "Ideas.md", "Projects/Ideas.md", "Projects/Launcher/Ideas.md", "Zeta/Ideas.md",
        "Home/Groceries.md", "A/B/Deep.md", "Home/notes.txt",
    )

    @Test fun byTitleCaseInsensitive() {
        assertEquals("Home/Groceries.md", Links.resolve("groceries", "x.md", notes))
    }

    @Test fun prefersSameFolder() {
        assertEquals("Projects/Launcher/Ideas.md", Links.resolve("Ideas", "Projects/Launcher/Plan.md", notes))
        assertEquals("Zeta/Ideas.md", Links.resolve("Ideas", "Zeta/Other.md", notes))
    }

    @Test fun thenShortestPathThenAlphabetical() {
        assertEquals("Ideas.md", Links.resolve("Ideas", "Elsewhere/n.md", notes))
        val two = listOf("B/Same.md", "A/Same.md", "Longer/Same.md")
        assertEquals("A/Same.md", Links.resolve("Same", "C/x.md", two))
    }

    @Test fun byPath() {
        assertEquals("A/B/Deep.md", Links.resolve("a/b/deep", "x.md", notes))
        assertEquals("Projects/Ideas.md", Links.resolve("Projects/Ideas", "Zeta/x.md", notes))
        assertNull(Links.resolve("Nope/Deep", "x.md", notes))
    }

    @Test fun aliasAndMissing() {
        val l = Links.parse("Groceries|the list")
        assertEquals("Groceries", l.target)
        assertEquals("the list", l.display)
        assertNull(Links.resolve("Missing", "Home/x.md", notes))
        assertNull(Links.resolve("notes", "Home/x.md", notes)) // not a note
        assertEquals("Home" to "Missing", Links.newNotePathFor("Missing", "Home/x.md"))
        assertEquals("A/B" to "New", Links.newNotePathFor("A/B/New", "Home/x.md"))
    }
}
