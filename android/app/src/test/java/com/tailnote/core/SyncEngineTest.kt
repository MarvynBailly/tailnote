package com.tailnote.core

import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import java.io.File
import java.nio.file.Files

/**
 * Sync against a throwaway hub (never the real one): -PtestHub, default http://localhost:8792.
 * Skipped when that hub is not running. Each test works in its own folder of the vault.
 */
class SyncEngineTest {
    private val hubUrl = System.getProperty("tailnote.testHub") ?: "http://localhost:8792"
    private val day = "2026-12-15"
    private lateinit var tmp: File
    private lateinit var p: String // this test's folder on the hub
    private lateinit var hub: HubClient

    inner class Device(val name: String, url: String = hubUrl) {
        val vault = Vault(File(tmp, "$name/vault"), File(tmp, "$name/sync"))
        var engine = SyncEngine(vault, HubClient(url, name), name) { day }
        fun sync() = engine.sync()
        fun text(path: String) = vault.readText(path)
        fun online() { engine = SyncEngine(vault, HubClient(hubUrl, name), name) { day } }
    }

    @Before fun setUp() {
        hub = HubClient(hubUrl, "unit-test")
        val seq = try {
            hub.info().getLong("seq")
        } catch (e: Exception) {
            -1L
        }
        assumeTrue("test hub not running at $hubUrl", seq >= 0)
        tmp = Files.createTempDirectory("tailnote-test").toFile()
        p = "t" + Vault.randomId()
    }

    @After fun tearDown() {
        if (::tmp.isInitialized) tmp.deleteRecursively()
    }

    /** A device that starts from the hub's current seq (so it skips other tests' files). */
    private fun device(name: String, url: String = hubUrl): Device {
        val d = Device(name, url)
        d.vault.state.lastSeq = hub.info().getLong("seq")
        return d
    }

    private fun hubText(path: String) = hub.getFile(path)?.first?.toString(Charsets.UTF_8)

    @Test fun twoClientsConverge() {
        val a = device("dev-a")
        val b = device("dev-b")
        val note = a.vault.createNote(p, "Ideas", "---\ncreated: 2026-12-15T22:30:00Z\n---\nfirst\n")
        assertEquals("$p/Ideas.md", note)
        a.sync()
        assertEquals("---\ncreated: 2026-12-15T22:30:00Z\n---\nfirst\n", hubText(note))
        b.sync()
        assertEquals(a.text(note), b.text(note))

        b.vault.write(note, "edited on b\n".toByteArray())
        b.sync()
        a.sync()
        assertEquals("edited on b\n", a.text(note))
        assertEquals(0, a.vault.pendingCount())
        assertEquals(0, b.vault.pendingCount())

        // A second sync with nothing new changes nothing.
        val r = a.sync()
        assertTrue(r.changed.isEmpty())
    }

    @Test fun offlineEditsQueueThenPush() {
        val a = device("dev-a", "http://127.0.0.1:9") // nothing listens there
        val n1 = a.vault.createNote(p, "One", "1\n")
        val n2 = a.vault.createNote(p, "Two", "2\n")
        a.vault.write(n1, "1 edited\n".toByteArray())
        try {
            a.sync(); fail("expected the hub to be unreachable")
        } catch (e: HubUnreachable) {
            // expected
        }
        assertEquals(2, a.vault.pendingCount())
        a.vault.delete(n2) // never reached the hub: just forgotten
        assertEquals(1, a.vault.pendingCount())
        a.online()
        a.sync()
        assertEquals("1 edited\n", hubText(n1))
        assertNull(hubText(n2))
        assertEquals(0, a.vault.pendingCount())
    }

    @Test fun concurrentEditMakesConflictCopyOnPull() {
        val a = device("dev-a")
        val b = device("dev-b")
        val note = a.vault.createNote(p, "Plan", "base\n")
        a.sync(); b.sync()
        a.vault.write(note, "from a\n".toByteArray())
        b.vault.write(note, "from b\n".toByteArray())
        a.sync()
        val r = b.sync()
        val copy = "$p/Plan (conflict $day dev-b).md"
        assertEquals(listOf(copy), r.conflicts)
        assertEquals("from a\n", b.text(note)) // the hub's version stays the note
        assertEquals("from b\n", b.text(copy))
        assertEquals("from b\n", hubText(copy))
        a.sync()
        assertEquals("from b\n", a.text(copy))
        assertEquals("from a\n", a.text(note))
    }

    @Test fun concurrentEditMakesConflictCopyOnPush412() {
        val a = device("dev-a")
        val b = device("dev-b")
        val note = a.vault.createNote(p, "Plan", "base\n")
        a.sync(); b.sync()
        a.vault.write(note, "from a\n".toByteArray())
        a.sync()
        b.vault.write(note, "from b\n".toByteArray())
        b.engine.push() // no pull first: the PUT gets 412
        val copy = "$p/Plan (conflict $day dev-b).md"
        assertEquals("from a\n", b.text(note))
        assertEquals("from b\n", hubText(copy))
        assertEquals("from a\n", hubText(note))
    }

    @Test fun localDeleteAgainstRemoteEditKeepsRemote() {
        val a = device("dev-a")
        val b = device("dev-b")
        val note = a.vault.createNote(p, "Keep", "v1\n")
        a.sync(); b.sync()
        a.vault.write(note, "v2\n".toByteArray()); a.sync()
        b.vault.delete(note)
        b.sync()
        assertEquals("v2\n", b.text(note))
        assertEquals("v2\n", hubText(note))
    }

    @Test fun folderMove() {
        val a = device("dev-a")
        val b = device("dev-b")
        a.vault.createNote("$p/F", "x", "x\n")
        a.vault.createNote("$p/F/Sub", "y", "y\n")
        a.vault.createFolder("$p/F", "Empty")
        a.sync(); b.sync()
        assertEquals("y\n", b.text("$p/F/Sub/y.md"))
        assertTrue(b.vault.exists("$p/F/Empty/.keep"))

        assertTrue(a.vault.move("$p/F", "$p/G/F"))
        a.sync()
        assertNull(hubText("$p/F/x.md"))
        assertEquals("x\n", hubText("$p/G/F/x.md"))
        assertEquals("y\n", hubText("$p/G/F/Sub/y.md"))
        assertNotNull(hub.getFile("$p/G/F/Empty/.keep"))
        b.sync()
        assertFalse(b.vault.exists("$p/F"))
        assertEquals("x\n", b.text("$p/G/F/x.md"))
        assertEquals("y\n", b.text("$p/G/F/Sub/y.md"))
        assertEquals(0, a.vault.pendingCount())
        // History follows the move because the hub moved the files (POST /move).
        val ch = hub.changes(0).changes.filter { it.path.startsWith("$p/") }
        assertTrue(ch.any { it.path == "$p/F/x.md" && it.deleted })
    }

    @Test fun renameNoteAndCaseOnlyRename() {
        val a = device("dev-a")
        val b = device("dev-b")
        val n = a.vault.createNote(p, "groceries", "milk\n")
        a.sync(); b.sync()
        assertTrue(a.vault.move(n, "$p/Groceries.md"))
        a.sync()
        assertEquals("milk\n", hubText("$p/Groceries.md"))
        b.sync()
        assertEquals("milk\n", b.text("$p/Groceries.md"))
        assertEquals(listOf("Groceries.md"), b.vault.list(p).map { it.name })

        assertTrue(a.vault.move("$p/Groceries.md", "$p/Food/Shopping.md"))
        a.vault.write("$p/Food/Shopping.md", "milk\neggs\n".toByteArray())
        a.sync()
        assertNull(hubText("$p/Groceries.md"))
        assertEquals("milk\neggs\n", hubText("$p/Food/Shopping.md"))
        b.sync()
        assertEquals("milk\neggs\n", b.text("$p/Food/Shopping.md"))
        assertFalse(b.vault.exists("$p/Groceries.md"))
    }

    @Test fun deletePropagates() {
        val a = device("dev-a")
        val b = device("dev-b")
        val n = a.vault.createNote(p, "Gone", "bye\n")
        a.sync(); b.sync()
        assertTrue(b.vault.exists(n))
        a.vault.delete(n)
        a.sync()
        assertNull(hubText(n))
        b.sync()
        assertFalse(b.vault.exists(n))
        assertEquals(0, b.vault.pendingCount())
    }

    @Test fun remoteDeleteOfLocallyEditedNoteKeepsTheEdit() {
        val a = device("dev-a")
        val b = device("dev-b")
        val n = a.vault.createNote(p, "Edited", "v1\n")
        a.sync(); b.sync()
        a.vault.delete(n); a.sync()
        b.vault.write(n, "v2 from b\n".toByteArray())
        b.sync()
        assertEquals("v2 from b\n", hubText(n))
    }

    @Test fun imageUpload() {
        val a = device("dev-a")
        val b = device("dev-b")
        val png = ByteArray(300) { (it * 7).toByte() }.also { it[0] = 0x89.toByte(); it[1] = 'P'.code.toByte() }
        val img = a.vault.saveAttachment(png, "png")
        assertTrue(img, Regex("_attachments/\\d{4}/\\d{2}/[a-z0-9]{12}\\.png").matches(img))
        val note = a.vault.createNote(p, "With image", "Look:\n![](/$img)\n")
        a.sync()
        assertArrayEquals(png, hub.getFile(img)!!.first)
        // b only follows from the seq it started at, so it sees just these two files.
        b.sync()
        assertArrayEquals(png, b.vault.read(img))
        assertEquals("Look:\n![](/$img)\n", b.text(note))
    }

    @Test fun freshClientGetsWholeVaultAndSkipsTombstones() {
        val a = device("dev-a")
        val keep = a.vault.createNote(p, "Stay", "s\n")
        val gone = a.vault.createNote(p, "Go", "g\n")
        a.sync()
        a.vault.delete(gone); a.sync()
        val c = Device("dev-c") // from seq 0
        c.sync()
        assertEquals("s\n", c.text(keep))
        assertFalse(c.vault.exists(gone))
        assertEquals(0, c.vault.pendingCount())
    }

    @Test fun remoteEditArrives() {
        val a = device("dev-a")
        val n = a.vault.createNote(p, "Remote", "v1\n")
        a.sync()
        val base = hub.getFile(n)!!.second
        val r = hub.put(n, "edited on the hub\n".toByteArray(), base)
        assertTrue(r is WriteResult.Ok)
        val rep = a.sync()
        assertTrue(n in rep.changed)
        assertEquals("edited on the hub\n", a.text(n))
    }

    @Test fun stateSurvivesRestart() {
        val a = device("dev-a")
        val n = a.vault.createNote(p, "Persist", "1\n")
        a.sync()
        a.vault.write(n, "2\n".toByteArray())
        val again = Vault(a.vault.root, File(tmp, "dev-a/sync"))
        assertEquals(1, again.pendingCount())
        SyncEngine(again, HubClient(hubUrl, "dev-a"), "dev-a").sync()
        assertEquals("2\n", hubText(n))
        assertEquals("2\n", again.baseCopy(n)?.toString(Charsets.UTF_8))
    }
}
