package com.atoll.connect

import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification

class AtollNotificationListener : NotificationListenerService() {
    override fun onNotificationPosted(sbn: StatusBarNotification) {
        val extras = sbn.notification.extras
        val title = extras.getCharSequence("android.title")?.toString().orEmpty()
        val body = extras.getCharSequence("android.text")?.toString().orEmpty()
        if (title.isNotBlank() || body.isNotBlank()) {
            AtollSocketClient.sendNotification(sbn.packageName, title.take(300), body.take(1200))
        }
    }
}
