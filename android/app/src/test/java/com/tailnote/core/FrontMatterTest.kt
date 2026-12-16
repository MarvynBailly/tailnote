package com.tailnote.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class FrontMatterTest {
    private val sample = "---\ncolor: blue\ntags: [launcher, release]\nmood: \"sunny\"\npinned: true\ncreated: 2026-12-15T22:30:00Z\nlayout: wide\n---\nBody text\r\nwith CRLF  \n\n- [ ] task\n"

    @Test fun readsKnownKeys() {
        val d = NoteDoc.parse(sample)
        assertEquals("blue", d.color)
        assertEquals(listOf("launcher", "release"), d.tags)
        assertTrue(d.pinned)
        assertEquals("2026-12-15T22:30:00Z", d.created)
        assertEquals("sunny", d.get("mood"))
        assertEquals("Body text\r\nwith CRLF  \n\n- [ ] task\n", d.body)
    }

    @Test fun untouchedRoundTripIsExact() {
        assertEquals(sample, NoteDoc.parse(sample).serialize())
        val crlf = "---\r\ncolor: red\r\n---\r\nbody\r\n"
        assertEquals(crlf, NoteDoc.parse(crlf).serialize())
        assertEquals("red", NoteDoc.parse(crlf).color)
    }

    @Test fun changeKeepsUnknownKeysOrderAndBody() {
        val d = NoteDoc.parse(sample)
        d.color = "green"
        d.tags = listOf("launcher")
        val out = d.serialize()
        assertEquals(
            "---\ncolor: green\ntags: [launcher]\nmood: \"sunny\"\npinned: true\ncreated: 2026-12-15T22:30:00Z\nlayout: wide\n---\nBody text\r\nwith CRLF  \n\n- [ ] task\n",
            out,
        )
    }

    @Test fun addsKeyAtTheEnd() {
        val d = NoteDoc.parse("---\nfoo: bar\n---\nx")
        d.pinned = true
        assertEquals("---\nfoo: bar\npinned: true\n---\nx", d.serialize())
    }

    @Test fun blockRemovedWhenEmpty() {
        val d = NoteDoc.parse("---\ncolor: red\npinned: true\n---\nHello\n")
        d.color = null
        d.pinned = false
        assertEquals("Hello\n", d.serialize())
        assertFalse(d.hasBlock)
    }

    @Test fun unknownKeysKeepBlock() {
        val d = NoteDoc.parse("---\ncolor: red\nx: 1\n---\nHello")
        d.color = null
        assertEquals("---\nx: 1\n---\nHello", d.serialize())
    }

    @Test fun noFrontMatter() {
        val d = NoteDoc.parse("Just text\n---\n")
        assertNull(d.color)
        assertEquals("Just text\n---\n", d.serialize())
        d.color = "teal"
        assertEquals("---\ncolor: teal\n---\nJust text\n---\n", d.serialize())
    }

    @Test fun unclosedBlockIsBody() {
        val t = "---\ncolor: red\nno end"
        val d = NoteDoc.parse(t)
        assertNull(d.color)
        assertEquals(t, d.body)
    }

    @Test fun newBodyKeepsFrontMatterBytes() {
        val d = NoteDoc.parse(sample).withBody("New\n")
        assertEquals(sample.substring(0, sample.indexOf("Body")) + "New\n", d.serialize())
    }

    @Test fun badValuesIgnored() {
        val d = NoteDoc.parse("---\ncolor: magenta\ntags: [ok, \"quoted\", bad tag, ${"x".repeat(41)}]\npinned: yes\n---\n")
        assertNull(d.color)
        assertEquals(listOf("ok", "quoted"), d.tags)
        assertFalse(d.pinned)
    }

    @Test fun nestedTagsAllowed() {
        assertTrue(NoteDoc.isValidTag("work/launcher"))
        assertTrue(NoteDoc.isValidTag("a_b-c"))
        assertFalse(NoteDoc.isValidTag("a b"))
        assertFalse(NoteDoc.isValidTag(""))
    }
}
