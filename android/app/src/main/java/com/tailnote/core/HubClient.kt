package com.tailnote.core

import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL

/** The hub could not be reached (no network, wrong address, hub down). */
class HubUnreachable(msg: String, cause: Throwable? = null) : IOException(msg, cause)

/** The hub answered with an error we do not handle in place. */
class HubError(val status: Int, val code: String, msg: String) : IOException("$status $code: $msg")

data class Change(val seq: Long, val path: String, val deleted: Boolean, val hash: String?, val size: Long, val mtime: Double)
data class ChangeList(val seq: Long, val changes: List<Change>)
data class Version(val rev: String, val time: String, val device: String, val deleted: Boolean)

sealed class WriteResult {
    data class Ok(val hash: String?, val seq: Long) : WriteResult()
    data class Precondition(val currentHash: String?) : WriteResult()
    object NotFound : WriteResult()
    data class Clash(val code: String) : WriteResult()
}

/** The HTTP API of SPEC 4. Blocking; call from a background thread. */
class HubClient(
    baseUrl: String,
    private val device: String,
    private val token: String = "",
) {
    val base = baseUrl.trim().trimEnd('/').let { if (it.contains("://")) it else "http://$it" } + "/api/v1"

    private class Resp(val status: Int, val body: ByteArray, val headers: Map<String, List<String>>) {
        fun json() = JSONObject(body.toString(Charsets.UTF_8))
        fun header(name: String) = headers.entries.firstOrNull { it.key?.equals(name, true) == true }?.value?.firstOrNull()
    }

    private fun call(
        method: String,
        ep: String,
        body: ByteArray? = null,
        headers: Map<String, String> = emptyMap(),
        readTimeoutMs: Int = 30_000,
    ): Resp {
        val conn = try {
            URL(base + ep).openConnection() as HttpURLConnection
        } catch (e: Exception) {
            throw HubUnreachable("bad hub address: ${e.message}", e)
        }
        try {
            conn.requestMethod = method
            conn.connectTimeout = 10_000
            conn.readTimeout = readTimeoutMs
            conn.useCaches = false
            conn.setRequestProperty("X-Device", device)
            if (token.isNotEmpty()) conn.setRequestProperty("Authorization", "Bearer $token")
            for ((k, v) in headers) conn.setRequestProperty(k, v)
            if (body != null) {
                conn.doOutput = true
                conn.setFixedLengthStreamingMode(body.size)
                conn.outputStream.use { it.write(body) }
            }
            val status = conn.responseCode
            val stream = if (status >= 400) conn.errorStream else conn.inputStream
            val out = ByteArrayOutputStream()
            stream?.use { it.copyTo(out) }
            val resp = Resp(status, out.toByteArray(), conn.headerFields.filterKeys { it != null })
            if (status == 401) throw HubError(401, "unauthorized", "the hub wants a token (Settings)")
            return resp
        } catch (e: HubError) {
            throw e
        } catch (e: IOException) {
            throw HubUnreachable(e.message ?: e.javaClass.simpleName, e)
        } finally {
            conn.disconnect()
        }
    }

    private fun fail(r: Resp): Nothing {
        val (code, msg) = try {
            val o = r.json(); o.optString("error", "error") to o.optString("message", "")
        } catch (_: Exception) {
            "error" to r.body.toString(Charsets.UTF_8).take(200)
        }
        throw HubError(r.status, code, msg)
    }

    private fun q(path: String) = "path=" + VaultPaths.percentEncode(path)

    fun info(): JSONObject {
        val r = call("GET", "/info")
        if (r.status != 200) fail(r)
        return r.json()
    }

    fun changes(since: Long, wait: Int = 0): ChangeList {
        val r = call("GET", "/changes?since=$since&wait=$wait", readTimeoutMs = (wait + 20) * 1000)
        if (r.status != 200) fail(r)
        val o = r.json()
        val arr = o.getJSONArray("changes")
        val list = (0 until arr.length()).map { i ->
            val c = arr.getJSONObject(i)
            Change(
                seq = c.getLong("seq"),
                path = c.getString("path"),
                deleted = c.optBoolean("deleted"),
                hash = if (c.isNull("hash")) null else c.getString("hash"),
                size = c.optLong("size"),
                mtime = c.optDouble("mtime", 0.0),
            )
        }
        return ChangeList(o.getLong("seq"), list)
    }

    /** The file and its hash, or null when it does not exist. */
    fun getFile(path: String, rev: String? = null): Pair<ByteArray, String>? {
        val r = call("GET", "/file?" + q(path) + (rev?.let { "&rev=" + VaultPaths.percentEncode(it) } ?: ""))
        if (r.status == 404) return null
        if (r.status != 200) fail(r)
        val etag = r.header("ETag")?.trim()?.removePrefix("W/")?.trim('"')
        return r.body to (etag ?: Hashes.sha256(r.body))
    }

    /** PUT with If-Match [base], or If-None-Match: * when [base] is null. */
    fun put(path: String, data: ByteArray, base: String?): WriteResult {
        val h = if (base != null) mapOf("If-Match" to "\"$base\"") else mapOf("If-None-Match" to "*")
        val r = call("PUT", "/file?" + q(path), data, h + ("Content-Type" to "application/octet-stream"))
        return writeResult(r)
    }

    fun delete(path: String, base: String): WriteResult {
        val r = call("DELETE", "/file?" + q(path), null, mapOf("If-Match" to "\"$base\""))
        return writeResult(r)
    }

    fun move(from: String, to: String, ifMatch: String?): WriteResult {
        val o = JSONObject().put("from", from).put("to", to)
        if (ifMatch != null) o.put("if_match", ifMatch)
        val r = call("POST", "/move", o.toString().toByteArray(), mapOf("Content-Type" to "application/json"))
        return writeResult(r)
    }

    private fun writeResult(r: Resp): WriteResult = when (r.status) {
        200 -> r.json().let { WriteResult.Ok(it.optString("hash", "").ifEmpty { null }, it.optLong("seq")) }
        412 -> r.json().let { WriteResult.Precondition(if (it.isNull("current_hash")) null else it.optString("current_hash")) }
        404 -> WriteResult.NotFound
        409 -> WriteResult.Clash(try { r.json().optString("error", "exists") } catch (_: Exception) { "exists" })
        else -> fail(r)
    }

    fun history(path: String, limit: Int = 50): List<Version> {
        val r = call("GET", "/history?" + q(path) + "&limit=$limit")
        if (r.status != 200) fail(r)
        val arr: JSONArray = r.json().getJSONArray("versions")
        return (0 until arr.length()).map { i ->
            val v = arr.getJSONObject(i)
            Version(v.getString("rev"), v.optString("time"), v.optString("device"), v.optBoolean("deleted"))
        }
    }

    fun importKeep(zip: ByteArray): JSONObject {
        val r = call("POST", "/import/google-keep", zip, mapOf("Content-Type" to "application/zip"), readTimeoutMs = 300_000)
        if (r.status != 200) fail(r)
        return r.json()
    }
}
