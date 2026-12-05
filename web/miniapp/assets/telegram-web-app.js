(function initSelfHostedTelegramWebAppShim(globalObj) {
  "use strict";

  const SESSION_KEY = "__telegram__initParams";
  const initParams = {};

  function parsePreservedTelegramHash() {
    const rawHash = globalObj.location && typeof globalObj.location.hash === "string"
      ? globalObj.location.hash.replace(/^#/, "")
      : "";

    if (rawHash.length > 0) {
      const segments = rawHash.split("&");
      for (let i = 0; i < segments.length; i += 1) {
        const seg = segments[i];
        if (!seg) {
          continue;
        }
        const eq = seg.indexOf("=");
        const k = eq >= 0 ? decodeURIComponent(seg.slice(0, eq)) : decodeURIComponent(seg);
        const v = eq >= 0 ? decodeURIComponent(seg.slice(eq + 1)) : "";
        if (k.startsWith("tgWebApp")) {
          initParams[k] = v;
        }
      }
    }

    try {
      if (globalObj.sessionStorage) {
        if (Object.keys(initParams).length > 0) {
          globalObj.sessionStorage.setItem(SESSION_KEY, JSON.stringify(initParams));
        } else {
          const cached = globalObj.sessionStorage.getItem(SESSION_KEY);
          if (cached) {
            const parsed = JSON.parse(cached);
            Object.assign(initParams, parsed);
          }
        }
      }
    } catch {
      // SessionStorage unavailable in strict WebView mode.
    }
  }

  function postBridgeEvent(eventType, eventData) {
    const payload = JSON.stringify({ eventType: eventType, eventData: eventData || {} });
    try {
      if (globalObj.TelegramWebviewProxy && typeof globalObj.TelegramWebviewProxy.postEvent === "function") {
        globalObj.TelegramWebviewProxy.postEvent(eventType, JSON.stringify(eventData || {}));
        return;
      }
      if (globalObj.external && typeof globalObj.external.notify === "function") {
        globalObj.external.notify(payload);
        return;
      }
      if (globalObj.parent && globalObj.parent !== globalObj && typeof globalObj.parent.postMessage === "function") {
        globalObj.parent.postMessage(payload, "https://web.telegram.org");
      }
    } catch {
      // Ignore bridge transport errors outside Telegram host container.
    }
  }

  parsePreservedTelegramHash();

  let themeParams = {};
  if (initParams.tgWebAppThemeParams) {
    try {
      themeParams = JSON.parse(initParams.tgWebAppThemeParams) || {};
    } catch {
      themeParams = {};
    }
  }

  const memoryFallbackDeviceStore = new Map();
  const deviceStorage = {
    getItem: function getDeviceItem(key, callback) {
      const scopedKey = "aimed_enc:" + String(key);
      let val = null;
      try {
        val = globalObj.localStorage ? globalObj.localStorage.getItem(scopedKey) : (memoryFallbackDeviceStore.get(scopedKey) || null);
      } catch {
        val = memoryFallbackDeviceStore.get(scopedKey) || null;
      }
      if (typeof callback === "function") {
        callback(null, val);
      }
      return Promise.resolve(val);
    },
    setItem: function setDeviceItem(key, value, callback) {
      const scopedKey = "aimed_enc:" + String(key);
      const strVal = String(value);
      try {
        if (globalObj.localStorage) {
          globalObj.localStorage.setItem(scopedKey, strVal);
        } else {
          memoryFallbackDeviceStore.set(scopedKey, strVal);
        }
      } catch {
        memoryFallbackDeviceStore.set(scopedKey, strVal);
      }
      if (typeof callback === "function") {
        callback(null, true);
      }
      return Promise.resolve(true);
    },
    removeItem: function removeDeviceItem(key, callback) {
      const scopedKey = "aimed_enc:" + String(key);
      try {
        if (globalObj.localStorage) {
          globalObj.localStorage.removeItem(scopedKey);
        }
      } catch {
        // Ignore storage quota/restriction errors.
      }
      memoryFallbackDeviceStore.delete(scopedKey);
      if (typeof callback === "function") {
        callback(null, true);
      }
      return Promise.resolve(true);
    }
  };

  const webApp = {
    initData: initParams.tgWebAppData || "",
    version: initParams.tgWebAppVersion || "8.0",
    platform: initParams.tgWebAppPlatform || "unknown",
    themeParams: themeParams,
    DeviceStorage: deviceStorage,
    HapticFeedback: {
      impactOccurred: function impact(style) {
        postBridgeEvent("web_app_trigger_haptic_feedback", { type: "impact", impact_style: style || "light" });
      },
      notificationOccurred: function notify(type) {
        postBridgeEvent("web_app_trigger_haptic_feedback", { type: "notification", notification_type: type || "warning" });
      }
    },
    ready: function ready() {
      postBridgeEvent("web_app_ready", {});
    },
    expand: function expand() {
      postBridgeEvent("web_app_expand", {});
    },
    sendData: function sendData(data) {
      const str = String(data || "");
      if (str.length === 0 || str.length > 4096) {
        throw new Error("WebApp.sendData payload must be 1..4096 characters.");
      }
      webApp.__lastSentData = str;
      postBridgeEvent("web_app_data_send", { data: str });
    },
    close: function close() {
      postBridgeEvent("web_app_close", {});
    }
  };

  globalObj.Telegram = globalObj.Telegram || {};
  globalObj.Telegram.WebApp = webApp;
})(typeof globalThis !== "undefined" ? globalThis : window);
