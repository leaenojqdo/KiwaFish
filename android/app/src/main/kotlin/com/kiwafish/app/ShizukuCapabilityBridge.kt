package com.kiwafish.app

import android.content.Context
import android.content.pm.PackageManager

enum class ShizukuAvailability {
    NOT_INSTALLED,
    INSTALLED_API_ABSENT,
    BINDER_INACTIVE,
    READY_PERMISSION_REQUIRED,
    READY_GRANTED,
}

data class ShizukuStatus(val availability: ShizukuAvailability, val detail: String)

/**
 * Strictly optional runtime Shizuku probe (zero compile/runtime hard dependency).
 */
object ShizukuCapabilityBridge {
    private const val SHIZUKU_PACKAGE = "moe.shizuku.privileged.api"
    private const val SHIZUKU_CLASS = "rikka.shizuku.Shizuku"

    fun probe(context: Context): ShizukuStatus {
        val installed = try {
            context.packageManager.getPackageInfo(SHIZUKU_PACKAGE, 0)
            true
        } catch (_: PackageManager.NameNotFoundException) {
            false
        }
        if (!installed) {
            return ShizukuStatus(ShizukuAvailability.NOT_INSTALLED, "Shizuku no instalado. SAF activo.")
        }
        return try {
            val clazz = Class.forName(SHIZUKU_CLASS)
            val active = (clazz.getMethod("pingBinder").invoke(null) as? Boolean) == true
            if (!active) {
                return ShizukuStatus(ShizukuAvailability.BINDER_INACTIVE, "Shizuku inactivo. SAF activo.")
            }
            val granted = (clazz.getMethod("checkSelfPermission").invoke(null) as? Int) == PackageManager.PERMISSION_GRANTED
            if (granted) {
                ShizukuStatus(ShizukuAvailability.READY_GRANTED, "Shizuku autorizado (opcional).")
            } else {
                ShizukuStatus(ShizukuAvailability.READY_PERMISSION_REQUIRED, "Shizuku activo; permiso pendiente.")
            }
        } catch (_: ClassNotFoundException) {
            ShizukuStatus(ShizukuAvailability.INSTALLED_API_ABSENT, "API opcional no enlazada.")
        } catch (t: Throwable) {
            ShizukuStatus(ShizukuAvailability.BINDER_INACTIVE, "Error: ${t.javaClass.simpleName}")
        }
    }
}
