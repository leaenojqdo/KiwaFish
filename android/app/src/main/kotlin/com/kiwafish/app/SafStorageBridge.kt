package com.kiwafish.app

import android.content.ContentResolver
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.provider.DocumentsContract
import java.io.Closeable
import java.io.InputStream
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger

data class SafDocumentEntry(
    val uri: Uri,
    val documentId: String,
    val displayName: String,
    val mimeType: String,
    val sizeBytes: Long,
    val lastModifiedMillis: Long,
    val isDirectory: Boolean,
    val isVirtual: Boolean,
)

data class SafTreeSummary(
    val treeUri: Uri,
    val hasPersistentReadPermission: Boolean,
    val childCount: Int,
    val virtualCount: Int,
    val requiresReauthorization: Boolean,
    val error: String? = null,
)

class TrackedFdHandle(
    val handleId: Int,
    val fd: Int,
    private val onClose: () -> Unit,
) : Closeable {
    override fun close() = onClose()
}

/**
 * Full Stage 3 SAF + ContentResolver bridge.
 * Works completely without Shizuku, root, or broad storage permissions.
 * Persists user-authorized roots in SharedPreferences so revoked permissions
 * are detected accurately and can be re-authorized via ACTION_OPEN_DOCUMENT_TREE.
 */
class SafStorageBridge(context: Context) {
    private val resolver: ContentResolver = context.contentResolver
    private val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
    private val nextHandle = AtomicInteger(1)
    private val trackedDescriptors = ConcurrentHashMap<Int, ParcelFileDescriptor>()

    fun buildAuthorizeTreeIntent(): Intent =
        Intent(Intent.ACTION_OPEN_DOCUMENT_TREE).apply {
            addFlags(
                Intent.FLAG_GRANT_READ_URI_PERMISSION or
                    Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION,
            )
        }

    fun persistReadPermission(treeUri: Uri, resultFlags: Int) {
        val readFlags = resultFlags and Intent.FLAG_GRANT_READ_URI_PERMISSION
        val flagsToPersist = if (readFlags != 0) readFlags else Intent.FLAG_GRANT_READ_URI_PERMISSION
        resolver.takePersistableUriPermission(treeUri, flagsToPersist)

        val current = getSavedTreeUris().map { it.toString() }.toMutableSet()
        current.add(treeUri.toString())
        prefs.edit().putStringSet(KEY_SAVED_TREES, current).apply()
    }

    fun forgetTree(treeUri: Uri) {
        val current = getSavedTreeUris().map { it.toString() }.toMutableSet()
        current.remove(treeUri.toString())
        prefs.edit().putStringSet(KEY_SAVED_TREES, current).apply()

        try {
            resolver.releasePersistableUriPermission(treeUri, Intent.FLAG_GRANT_READ_URI_PERMISSION)
        } catch (_: SecurityException) {
            // Permission was already revoked by the system or user.
        }
    }

    fun getSavedTreeUris(): List<Uri> {
        val saved = prefs.getStringSet(KEY_SAVED_TREES, emptySet())?.mapNotNull {
            runCatching { Uri.parse(it) }.getOrNull()
        }.orEmpty()
        val persisted = resolver.persistedUriPermissions
            .filter { it.isReadPermission }
            .map { it.uri }
        return (saved + persisted).distinct()
    }

    fun hasPersistentReadPermission(treeUri: Uri): Boolean =
        resolver.persistedUriPermissions.any { it.uri == treeUri && it.isReadPermission }

    fun enumerateChildren(treeUri: Uri, parentDocumentId: String? = null): List<SafDocumentEntry> {
        if (!hasPersistentReadPermission(treeUri)) {
            throw SecurityException("SAF persistent read permission revoked for $treeUri")
        }
        val rootDocId = parentDocumentId ?: DocumentsContract.getTreeDocumentId(treeUri)
        val childrenUri = DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, rootDocId)
        val projection = arrayOf(
            DocumentsContract.Document.COLUMN_DOCUMENT_ID,
            DocumentsContract.Document.COLUMN_DISPLAY_NAME,
            DocumentsContract.Document.COLUMN_MIME_TYPE,
            DocumentsContract.Document.COLUMN_SIZE,
            DocumentsContract.Document.COLUMN_LAST_MODIFIED,
            DocumentsContract.Document.COLUMN_FLAGS,
        )

        val entries = mutableListOf<SafDocumentEntry>()
        resolver.query(childrenUri, projection, null, null, null)?.use { cursor ->
            val idIdx = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_DOCUMENT_ID)
            val nameIdx = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_DISPLAY_NAME)
            val mimeIdx = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_MIME_TYPE)
            val sizeIdx = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_SIZE)
            val modIdx = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_LAST_MODIFIED)
            val flagsIdx = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_FLAGS)

            while (cursor.moveToNext()) {
                val docId = cursor.getString(idIdx) ?: continue
                val mimeType = cursor.getString(mimeIdx) ?: "application/octet-stream"
                val flags = if (cursor.isNull(flagsIdx)) 0 else cursor.getInt(flagsIdx)
                val isDir = mimeType == DocumentsContract.Document.MIME_TYPE_DIR
                val isVirtual = (flags and DocumentsContract.Document.FLAG_VIRTUAL_DOCUMENT) != 0
                entries += SafDocumentEntry(
                    uri = DocumentsContract.buildDocumentUriUsingTree(treeUri, docId),
                    documentId = docId,
                    displayName = cursor.getString(nameIdx) ?: docId,
                    mimeType = mimeType,
                    sizeBytes = if (cursor.isNull(sizeIdx)) -1L else cursor.getLong(sizeIdx),
                    lastModifiedMillis = if (cursor.isNull(modIdx)) 0L else cursor.getLong(modIdx),
                    isDirectory = isDir,
                    isVirtual = isVirtual,
                )
            }
        }
        return entries
    }

    fun inspectTree(treeUri: Uri): SafTreeSummary {
        if (!hasPersistentReadPermission(treeUri)) {
            return SafTreeSummary(
                treeUri = treeUri,
                hasPersistentReadPermission = false,
                childCount = 0,
                virtualCount = 0,
                requiresReauthorization = true,
                error = "Permiso persistente revocado; requiere reautorizar.",
            )
        }
        return try {
            val items = enumerateChildren(treeUri)
            SafTreeSummary(
                treeUri = treeUri,
                hasPersistentReadPermission = true,
                childCount = items.size,
                virtualCount = items.count { it.isVirtual },
                requiresReauthorization = false,
            )
        } catch (t: Throwable) {
            SafTreeSummary(
                treeUri = treeUri,
                hasPersistentReadPermission = false,
                childCount = 0,
                virtualCount = 0,
                requiresReauthorization = true,
                error = t.message ?: t::class.java.simpleName,
            )
        }
    }

    fun openInputStream(documentUri: Uri): InputStream? = resolver.openInputStream(documentUri)

    fun openTrackedReadFd(documentUri: Uri): TrackedFdHandle? {
        val pfd = resolver.openFileDescriptor(documentUri, "r") ?: return null
        val handleId = nextHandle.getAndIncrement()
        trackedDescriptors[handleId] = pfd
        return TrackedFdHandle(handleId, pfd.fd) { releaseTrackedFd(handleId) }
    }

    fun detachFd(handleId: Int): Int? = trackedDescriptors.remove(handleId)?.detachFd()

    fun releaseTrackedFd(handleId: Int) {
        trackedDescriptors.remove(handleId)?.close()
    }

    fun closeAllTrackedFds() {
        for (key in trackedDescriptors.keys.toList()) {
            trackedDescriptors.remove(key)?.close()
        }
    }

    companion object {
        private const val PREFS_NAME = "kiwafish_saf_roots"
        private const val KEY_SAVED_TREES = "saved_tree_uris"
    }
}
