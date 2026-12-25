/**
 * Native WebView2 JSON-RPC bridge for KyChi.
 * Communicates with WebViewForm.cs via window.chrome.webview.postMessage.
 */

const pendingRequests = new Map();
const eventListeners = new Map();
let nextRequestId = 1;

function hasNativeWebView() {
  return Boolean(window.chrome && window.chrome.webview);
}

if (hasNativeWebView()) {
  window.chrome.webview.addEventListener("message", (event) => {
    const msg = typeof event.data === "string" ? JSON.parse(event.data) : event.data;
    if (!msg) return;

    if (msg.type === "response" && msg.id) {
      const entry = pendingRequests.get(msg.id);
      if (!entry) return;
      pendingRequests.delete(msg.id);

      if (msg.ok) {
        entry.resolve(msg.result);
      } else {
        entry.reject(new Error(msg.error || "Host RPC call failed."));
      }
      return;
    }

    if (msg.type === "event" && msg.event) {
      const handlers = eventListeners.get(msg.event);
      if (handlers) {
        for (const fn of handlers) {
          try {
            fn(msg.payload);
          } catch (err) {
            console.error("Event listener error:", err);
          }
        }
      }
    }
  });
}

export function invokeHost(method, params = {}) {
  if (!hasNativeWebView()) {
    return Promise.reject(new Error("WebView2 host bridge is not available in standalone browser preview."));
  }

  const id = `rpc_${nextRequestId++}`;
  return new Promise((resolve, reject) => {
    pendingRequests.set(id, { resolve, reject });
    window.chrome.webview.postMessage({ id, method, params });
  });
}

export function onHostEvent(eventName, callback) {
  if (!eventListeners.has(eventName)) {
    eventListeners.set(eventName, new Set());
  }
  eventListeners.get(eventName).add(callback);
  return () => eventListeners.get(eventName)?.delete(callback);
}
