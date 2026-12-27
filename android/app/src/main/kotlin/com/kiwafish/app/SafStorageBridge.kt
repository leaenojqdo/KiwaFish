package com.kiwafish.app

import android.content.ContentResolver
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract

data class SafTreeSummary(
    val treeUri: Uri,
    val hasPersistentReadPermission: Boolean,
    val childCount: Int,
    val virtualCount: Int,
    val error: String? = null,
)

/**
 * Storage Access Framework (SAF) host boundary.
 * Works completely without Shizuku and without broad storage permissions.
 */
class SafStorageBridge(context: Context) {
    private val resolver: ContentResolver = context.contentResolver

    fun persistReadPermission(treeUri: Uri, resultFlags: Int) {
        val readFlags = resultFlags and Intent.FLAG_GRANT_READ_URI_PERMISSION
        val flagsToPersist = if (readFlags != 0) readFlags else Intent.FLAG_GRANT_READ_URI_PERMISSION
        resolver.takePersistableUriPermission(treeUri, flagsToPersist)
    }

    fun getPersistedTreeUris(): List<Uri> =
        resolver.persistedUriPermissions
            .filter { it.isReadPermission }
            .map { it.uri }

    fun inspectTree(treeUri: Uri): SafTreeSummary {
        val persisted = resolver.persistedUriPermissions.any { it.uri == treeUri && it.isReadPermission }
        if (!persisted) {
            return SafTreeSummary(treeUri, false, 0, 0, "Permiso persistente revocado")
        }
        return try {
            val rootDocId = DocumentsContract.getTreeDocumentId(treeUri)
            val childrenUri = DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, rootDocId)
            val projection = arrayOf(
                DocumentsContract.Document.COLUMN_DOCUMENT_ID,
                DocumentsContract.Document.COLUMN_FLAGS,
            )
            var count = 0
            var virtualCount = 0
            resolver.query(childrenUri, projection, null, null, null)?.use { cursor ->
                val flagsIdx = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_FLAGS)
                while (cursor.moveToNext()) {
                    count++
                    val flags = if (cursor.isNull(flagsIdx)) 0 else cursor.getInt(flagsIdx)
                    if ((flags and DocumentsContract.Document.FLAG_VIRTUAL_DOCUMENT) != 0) {
                        virtualCount++
                    }
                }
            }
            SafTreeSummary(treeUri, true, count, virtualCount)
        } catch (t: Throwable) {
            SafTreeSummary(treeUri, true, 0, 0, t.message ?: t::class.java.simpleName)
        }
    }
}
