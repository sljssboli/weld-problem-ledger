package com.weldledger.problem_ledger_app

import android.content.Context
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.NetworkCapabilities
import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine
import io.flutter.plugin.common.MethodChannel
import java.net.Inet4Address

class MainActivity : FlutterActivity() {
    private val channelName = "com.weldledger/netinfo"

    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        MethodChannel(flutterEngine.dartExecutor.binaryMessenger, channelName).setMethodCallHandler { call, result ->
            when (call.method) {
                "getWifiNetwork" -> result.success(getWifiNetwork())
                else -> result.notImplemented()
            }
        }
        MethodChannel(flutterEngine.dartExecutor.binaryMessenger, "com.weldledger/permissions").setMethodCallHandler { call, result ->
            when (call.method) {
                "ensureCamera" -> {
                    if (androidx.core.content.ContextCompat.checkSelfPermission(this, android.Manifest.permission.CAMERA) == android.content.pm.PackageManager.PERMISSION_GRANTED) {
                        result.success(true)
                    } else {
                        pendingPermissionResult = result
                        androidx.core.app.ActivityCompat.requestPermissions(this, arrayOf(android.Manifest.permission.CAMERA), REQUEST_CAMERA)
                    }
                }
                else -> result.notImplemented()
            }
        }
        MethodChannel(flutterEngine.dartExecutor.binaryMessenger, "com.weldledger/system").setMethodCallHandler { call, result ->
            when (call.method) {
                "openUrl" -> {
                    val url = call.argument<String>("url") ?: ""
                    if (url.isEmpty()) {
                        result.success(false)
                    } else {
                        try {
                            val intent = android.content.Intent(android.content.Intent.ACTION_VIEW, android.net.Uri.parse(url))
                            intent.addFlags(android.content.Intent.FLAG_ACTIVITY_NEW_TASK)
                            startActivity(intent)
                            result.success(true)
                        } catch (_: Exception) {
                            result.success(false)
                        }
                    }
                }
                else -> result.notImplemented()
            }
        }
    }

    private var pendingPermissionResult: MethodChannel.Result? = null

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == REQUEST_CAMERA) {
            val granted = grantResults.isNotEmpty() && grantResults[0] == android.content.pm.PackageManager.PERMISSION_GRANTED
            pendingPermissionResult?.success(granted)
            pendingPermissionResult = null
        }
    }

    companion object {
        private const val REQUEST_CAMERA = 1001
    }

    /**
     * 只有读取 IPv4 地址、前缀和网关；不读取 WiFi 名称，不申请定位权限。
     */
    private fun getWifiNetwork(): Map<String, Any> {
        val out = HashMap<String, Any>()
        out["wifi"] = false
        out["ip"] = ""
        out["prefix"] = 24
        out["gateway"] = ""
        out["isVpn"] = false

        val cm = applicationContext.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
        val active = cm.activeNetwork ?: return out
        val caps = cm.getNetworkCapabilities(active) ?: return out
        val link: LinkProperties = cm.getLinkProperties(active) ?: return out

        out["isVpn"] = caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)
        val wifi = caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
        out["wifi"] = wifi
        if (!wifi) return out

        var ip = ""
        var prefix = 24
        var gateway = ""
        for (la in link.linkAddresses) {
            val addr = la.address
            if (addr is Inet4Address) {
                ip = addr.hostAddress ?: ""
                prefix = la.prefixLength
                break
            }
        }
        for (r in link.routes) {
            val gw = r.gateway
            if (gw is Inet4Address && r.isDefaultRoute) {
                gateway = gw.hostAddress ?: ""
            }
        }
        out["ip"] = ip
        out["prefix"] = prefix
        out["gateway"] = gateway
        return out
    }
}
