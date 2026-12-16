package com.tailnote.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class VaultPathsTest {
    @Test fun forbiddenCharactersBecomeDash() {
        assertEquals("a-b-c-d-e-f-g-h-i", VaultPaths.sanitizeTitle("a\\b/c:d*e?f\"g<h>i"))
        assertEquals("Groceries- week", VaultPaths.sanitizeTitle("Groceries: week"))
        assertEquals("tab-here", VaultPaths.sanitizeTitle("tab\there"))
        assertEquals("pipe-", VaultPaths.sanitizeTitle("pipe|"))
    }

    @Test fun trailingSpacesAndDotsTrimmed() {
        assertEquals("Ideas", VaultPaths.sanitizeTitle("Ideas. . "))
        assertEquals("Untitled", VaultPaths.sanitizeTitle("..."))
        assertEquals("Untitled", VaultPaths.sanitizeTitle(""))
        assertEquals("Untitled", VaultPaths.sanitizeTitle("   "))
    }

    @Test fun leadingHiddenMarkerReplaced() {
        assertEquals("-draft", VaultPaths.sanitizeTitle("_draft"))
        assertEquals("-hidden", VaultPaths.sanitizeTitle(".hidden"))
    }

    @Test fun lengthLimited() {
        val s = VaultPaths.sanitizeTitle("x".repeat(300))
        assertEquals(117, s.length)
        assertTrue(VaultPaths.isValidSegment("$s.md"))
    }

    @Test fun nfc() {
        assertEquals("café", VaultPaths.sanitizeTitle("café"))
    }

    @Test fun uniqueNames() {
        val taken = setOf("inbox/ideas.md", "inbox/ideas 2.md")
        val p = VaultPaths.uniquePath("Inbox", "Ideas", ".md") { it.lowercase() in taken }
        assertEquals("Inbox/Ideas 3.md", p)
        assertEquals("Ideas.md", VaultPaths.uniquePath("", "Ideas", ".md") { false })
    }

    @Test fun validation() {
        for (p in listOf("/a.md", "a/../b.md", "a:b.md", "trail.", ".git/config", "a//b.md", "x".repeat(121), "a ", "")) {
            assertFalse(p, VaultPaths.isValidPath(p))
        }
        assertTrue(VaultPaths.isValidPath("Projects/Ideas.md"))
        assertTrue(VaultPaths.isValidPath("_attachments/2026/12/abc.png"))
    }

    @Test fun conflictName() {
        val p = VaultPaths.conflictCopyPath("Projects/Ideas.md", "2026-12-15", "phone") { false }
        assertEquals("Projects/Ideas (conflict 2026-12-15 phone).md", p)
        val p2 = VaultPaths.conflictCopyPath("Ideas.md", "2026-12-15", "my phone") { it == "Ideas (conflict 2026-12-15 my-phone).md" }
        assertEquals("Ideas (conflict 2026-12-15 my-phone) 2.md", p2)
        assertEquals("Ideas", VaultPaths.conflictOriginalTitle("Ideas (conflict 2026-12-15 phone)"))
        assertEquals("Ideas", VaultPaths.conflictOriginalTitle("Ideas (conflict 2026-12-15 phone) 2"))
        assertNull(VaultPaths.conflictOriginalTitle("Ideas"))
        assertTrue(VaultPaths.isConflictCopy(p))
    }

    @Test fun hidden() {
        assertTrue(VaultPaths.isHiddenPath("A/.keep"))
        assertTrue(VaultPaths.isHiddenPath("_attachments/2026/12/x.png"))
        assertFalse(VaultPaths.isHiddenPath("A/b.md"))
    }

    @Test fun percentEncoding() {
        assertEquals("Projects%2FIdeas%20x.md", VaultPaths.percentEncode("Projects/Ideas x.md"))
        assertEquals("caf%C3%A9.md", VaultPaths.percentEncode("café.md"))
    }
}
