package com.tailnote.ui

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.util.LruCache
import android.webkit.MimeTypeMap
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.core.content.FileProvider
import com.tailnote.TailnoteApp
import com.tailnote.core.Links
import com.tailnote.core.NoteDoc
import com.tailnote.core.Vault
import com.tailnote.core.VaultPaths
import java.io.ByteArrayOutputStream
import java.io.File

/** Note and folder operations shared by the tree, the editor and the palette. */
object Ops {
    /** Renames a note to [title]; returns the new path, or null if nothing changed / failed. */
    fun renameNote(app: TailnoteApp, path: String, title: String): String? {
        val name = VaultPaths.sanitizeTitle(title)
        if (name == VaultPaths.title(path)) return null
        val folder = VaultPaths.parent(path)
        val target = if (name.equals(VaultPaths.title(path), ignoreCase = true)) VaultPaths.join(folder, "$name.md")
        else VaultPaths.uniquePath(folder, name, ".md") { app.vault.isTaken(it) }
        if (!app.vault.move(path, target)) return null
        app.sync.requestPush()
        return target
    }

    fun renameFolder(app: TailnoteApp, path: String, name: String): String? {
        val n = VaultPaths.sanitizeTitle(name, 0)
        if (n == VaultPaths.name(path)) return null
        val parent = VaultPaths.parent(path)
        val target = if (n.equals(VaultPaths.name(path), true)) VaultPaths.join(parent, n)
        else VaultPaths.uniquePath(parent, n, "") { app.vault.isTaken(it) }
        if (!app.vault.move(path, target)) return null
        app.sync.requestPush()
        return target
    }

    /** Moves a note or folder into [folder]; returns the new path or null. */
    fun moveTo(app: TailnoteApp, path: String, folder: String): String? {
        if (VaultPaths.parent(path) == folder) return null
        if (app.vault.isDir(path) && (folder == path || folder.startsWith("$path/"))) return null
        val name = VaultPaths.name(path)
        val isNote = VaultPaths.isNote(name)
        val target = if (isNote) VaultPaths.uniquePath(folder, name.dropLast(3), ".md") { app.vault.isTaken(it) }
        else VaultPaths.uniquePath(folder, name, "") { app.vault.isTaken(it) }
        if (!app.vault.move(path, target)) return null
        app.sync.requestPush()
        return target
    }

    fun editMeta(app: TailnoteApp, path: String, f: (NoteDoc) -> Unit) {
        val text = app.vault.readText(path) ?: return
        val doc = NoteDoc.parse(text)
        f(doc)
        val out = doc.serialize()
        if (out != text) {
            app.vault.write(path, out.toByteArray())
            app.sync.requestPush()
        }
    }

    fun delete(app: TailnoteApp, path: String) {
        app.vault.delete(path)
        app.sync.requestPush()
    }

    /** Opens a `[[link]]`: the note it resolves to, or a new note for a missing one. */
    fun openWikiLink(nav: Nav, target: String, from: String?) {
        val app = nav.app
        val hit = Links.resolve(target, from, app.index.allNotePaths())
        if (hit != null) {
            nav.openNote(hit); return
        }
        val (folder, title) = Links.newNotePathFor(target, from)
        if (folder.isNotEmpty()) app.vault.ensureFolder(folder)
        val doc = NoteDoc.empty("")
        doc.created = Vault.nowIso()
        val p = app.vault.createNote(app.vault.existingCase(folder) ?: folder, title, doc.serialize())
        app.sync.requestPush()
        nav.openNote(p)
    }

    fun openUrl(ctx: Context, url: String) {
        try {
            ctx.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        } catch (_: ActivityNotFoundException) {
            toast(ctx, "No app opens $url")
        }
    }

    /** "Open with the system" for files that are not notes. */
    fun openExternally(ctx: Context, app: TailnoteApp, path: String) {
        val f = app.vault.file(path)
        val uri = FileProvider.getUriForFile(ctx, ctx.packageName + ".files", f)
        val mime = MimeTypeMap.getSingleton().getMimeTypeFromExtension(VaultPaths.extension(path)) ?: "*/*"
        try {
            ctx.startActivity(
                Intent(Intent.ACTION_VIEW).setDataAndType(uri, mime)
                    .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK),
            )
        } catch (_: ActivityNotFoundException) {
            toast(ctx, "No app opens this file")
        }
    }

    /**
     * Saves an image from a content URI (photo picker, keyboard paste) per SPEC 2.3 and returns
     * the Markdown to insert, or null.
     */
    fun importImage(ctx: Context, app: TailnoteApp, uri: Uri, mimeHint: String? = null): String? {
        return try {
            val mime = (mimeHint ?: ctx.contentResolver.getType(uri) ?: "").lowercase()
            val bytes = ctx.contentResolver.openInputStream(uri)?.use { it.readBytes() } ?: return null
            var ext = when {
                mime.endsWith("png") -> "png"
                mime.endsWith("jpeg") || mime.endsWith("jpg") -> "jpg"
                mime.endsWith("gif") -> "gif"
                mime.endsWith("webp") -> "webp"
                else -> sniff(bytes)
            }
            var data = bytes
            if (ext == null) {
                // Another format (HEIC, BMP…): store it as a JPEG, since the vault only holds
                // png, jpg, gif and webp.
                val bmp = BitmapFactory.decodeByteArray(bytes, 0, bytes.size) ?: return null
                val out = ByteArrayOutputStream()
                bmp.compress(Bitmap.CompressFormat.JPEG, 90, out)
                data = out.toByteArray(); ext = "jpg"
            }
            val path = app.vault.saveAttachment(data, ext)
            app.sync.requestPush()
            "![](/$path)"
        } catch (e: Exception) {
            null
        }
    }

    /** Saves raw bitmap bytes from the clipboard as PNG (SPEC 2.3). */
    fun importBitmap(app: TailnoteApp, bmp: Bitmap): String {
        val out = ByteArrayOutputStream()
        bmp.compress(Bitmap.CompressFormat.PNG, 100, out)
        val path = app.vault.saveAttachment(out.toByteArray(), "png")
        app.sync.requestPush()
        return "![](/$path)"
    }

    private fun sniff(b: ByteArray): String? {
        if (b.size < 12) return null
        if (b[0] == 0x89.toByte() && b[1] == 'P'.code.toByte()) return "png"
        if (b[0] == 0xFF.toByte() && b[1] == 0xD8.toByte()) return "jpg"
        if (b[0] == 'G'.code.toByte() && b[1] == 'I'.code.toByte() && b[2] == 'F'.code.toByte()) return "gif"
        if (b[0] == 'R'.code.toByte() && b[8] == 'W'.code.toByte() && b[9] == 'E'.code.toByte()) return "webp"
        return null
    }

    /** The vault path an image link points at (vault-root `/…` or relative to the note). */
    fun resolveImage(link: String, notePath: String): String? {
        if (link.startsWith("http://") || link.startsWith("https://")) return null
        val clean = Uri.decode(link)
        return if (clean.startsWith("/")) clean.trimStart('/')
        else {
            val parts = ArrayList(VaultPaths.parent(notePath).split("/").filter { it.isNotEmpty() })
            for (seg in clean.split("/")) {
                when (seg) {
                    ".", "" -> {}
                    ".." -> if (parts.isNotEmpty()) parts.removeAt(parts.size - 1)
                    else -> parts.add(seg)
                }
            }
            parts.joinToString("/")
        }
    }
}

/** Loads vault images scaled to the screen width, with a small memory cache. */
object Images {
    private val cache = object : LruCache<String, ImageBitmap>(24 * 1024 * 1024) {
        override fun sizeOf(key: String, value: ImageBitmap) = value.width * value.height * 4
    }

    fun size(file: File): Pair<Int, Int>? {
        val o = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(file.path, o)
        return if (o.outWidth > 0 && o.outHeight > 0) o.outWidth to o.outHeight else null
    }

    fun load(file: File, maxWidth: Int): ImageBitmap? {
        val key = file.path + "@" + file.lastModified() + "@" + maxWidth
        cache.get(key)?.let { return it }
        val (w, _) = size(file) ?: return null
        var sample = 1
        while (w / (sample * 2) >= maxWidth) sample *= 2
        val bmp = BitmapFactory.decodeFile(file.path, BitmapFactory.Options().apply { inSampleSize = sample }) ?: return null
        val img = bmp.asImageBitmap()
        cache.put(key, img)
        return img
    }
}
