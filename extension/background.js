const NATIVE_HOST_NAME = "com.idmclone.host";

const DEFAULT_SETTINGS = {
  enabled: true,
  bridgePort: 19742,
  bridgeToken: "",
  preferNativeMessaging: true,
  interceptExtensions: [
    "zip", "rar", "7z", "tar", "gz", "bz2", "xz", "iso",
    "exe", "msi", "msix", "apk", "dmg", "deb", "rpm",
    "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx",
    "mp4", "mkv", "avi", "mov", "webm", "flv", "mp3", "flac", "wav", "m4a"
  ],
  excludedDomains: []
};

// tabId -> Array<{ url, contentType, mediaType, sizeBytes, fileName, timestamp }>
const tabMediaMap = new Map();
const recentInterceptedUrls = new Map();

async function getSettings() {
  const stored = await chrome.storage.local.get(DEFAULT_SETTINGS);
  return { ...DEFAULT_SETTINGS, ...stored };
}

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.create({
    id: "idm-clone-download",
    title: "Download with IDM Clone",
    contexts: ["link", "video", "audio"]
  });
});

chrome.tabs.onRemoved.addListener((tabId) => {
  tabMediaMap.delete(tabId);
});

chrome.tabs.onUpdated.addListener((tabId, changeInfo) => {
  if (changeInfo.status === "loading" && changeInfo.url) {
    tabMediaMap.delete(tabId);
    chrome.action.setBadgeText({ tabId, text: "" }).catch(() => {});
  }
});

async function getCookieHeader(url) {
  try {
    const cookies = await chrome.cookies.getAll({ url });
    if (!cookies || cookies.length === 0) return "";
    return cookies.map((c) => `${c.name}=${c.value}`).join("; ");
  } catch {
    return "";
  }
}

async function sendViaNativeHost(payload) {
  return new Promise((resolve) => {
    try {
      chrome.runtime.sendNativeMessage(NATIVE_HOST_NAME, payload, (response) => {
        if (chrome.runtime.lastError) {
          resolve({ ok: false, error: chrome.runtime.lastError.message });
        } else if (response && response.ok) {
          resolve({ ok: true, response });
        } else {
          resolve({ ok: false, error: response?.error || "Native host returned error" });
        }
      });
    } catch (err) {
      resolve({ ok: false, error: String(err) });
    }
  });
}

async function sendViaHttpBridge(payload, settings) {
  const url = `http://127.0.0.1:${settings.bridgePort}/capture`;
  const headers = { "Content-Type": "application/json; charset=utf-8" };
  if (settings.bridgeToken) {
    headers["X-IdmClone-Token"] = settings.bridgeToken;
  }

  const resp = await fetch(url, {
    method: "POST",
    headers,
    body: JSON.stringify(payload)
  });

  if (!resp.ok) {
    const text = await resp.text().catch(() => "");
    throw new Error(`HTTP ${resp.status}: ${text}`);
  }
  return await resp.json();
}

async function sendToDesktopApp(payload) {
  const settings = await getSettings();

  if (settings.preferNativeMessaging) {
    const nativeRes = await sendViaNativeHost(payload);
    if (nativeRes.ok) {
      return { ok: true, channel: "native" };
    }
  }

  try {
    await sendViaHttpBridge(payload, settings);
    return { ok: true, channel: "http" };
  } catch (err) {
    return { ok: false, error: String(err) };
  }
}

function getFileExtension(urlOrName) {
  try {
    const clean = urlOrName.split("?")[0].split("#")[0];
    const parts = clean.split(".");
    if (parts.length > 1) {
      return parts.pop().toLowerCase();
    }
  } catch {}
  return "";
}

function isDomainExcluded(url, excludedDomains) {
  try {
    const host = new URL(url).hostname.toLowerCase();
    return excludedDomains.some((d) => host === d.toLowerCase() || host.endsWith("." + d.toLowerCase()));
  } catch {
    return false;
  }
}

function shouldInterceptDownload(item, settings) {
  if (!settings.enabled) return false;
  const targetUrl = item.finalUrl || item.url;
  if (!targetUrl || (!targetUrl.startsWith("http://") && !targetUrl.startsWith("https://"))) {
    return false;
  }
  if (isDomainExcluded(targetUrl, settings.excludedDomains)) {
    return false;
  }

  // Avoid infinite loop if we had to let browser handle a failed handoff
  const lastTs = recentInterceptedUrls.get(targetUrl);
  if (lastTs && Date.now() - lastTs < 4000) {
    return false;
  }

  const ext = getFileExtension(item.filename || targetUrl);
  if (ext && settings.interceptExtensions.includes(ext)) {
    return true;
  }
  if (item.fileSize && item.fileSize >= 1024 * 1024) {
    return true;
  }
  return false;
}

chrome.downloads.onCreated.addListener(async (downloadItem) => {
  const settings = await getSettings();
  if (!shouldInterceptDownload(downloadItem, settings)) {
    return;
  }

  const targetUrl = downloadItem.finalUrl || downloadItem.url;
  recentInterceptedUrls.set(targetUrl, Date.now());

  try {
    await chrome.downloads.cancel(downloadItem.id);
    await chrome.downloads.erase({ id: downloadItem.id });
  } catch {
    // Ignore if already cancelled
  }

  const cookies = await getCookieHeader(targetUrl);
  const payload = {
    url: targetUrl,
    fileName: downloadItem.filename ? downloadItem.filename.split(/[\\/]/).pop() : null,
    referrer: downloadItem.referrer || null,
    userAgent: navigator.userAgent,
    cookies: cookies || null,
    mediaType: "Direct",
    autoStart: false
  };

  await sendToDesktopApp(payload);
});

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  if (info.menuItemId !== "idm-clone-download") return;
  const targetUrl = info.linkUrl || info.srcUrl;
  if (!targetUrl || (!targetUrl.startsWith("http://") && !targetUrl.startsWith("https://"))) {
    return;
  }

  const cookies = await getCookieHeader(targetUrl);
  const payload = {
    url: targetUrl,
    referrer: info.pageUrl || tab?.url || null,
    userAgent: navigator.userAgent,
    cookies: cookies || null,
    mediaType: targetUrl.includes(".m3u8") ? "Hls" : "Direct",
    pageTitle: tab?.title || null,
    autoStart: false
  };

  await sendToDesktopApp(payload);
});

// Media stream sniffer (videos, audio, HLS .m3u8, DASH .mpd)
chrome.webRequest.onHeadersReceived.addListener(
  (details) => {
    if (details.tabId < 0) return;
    if (!details.url.startsWith("http://") && !details.url.startsWith("https://")) return;

    const headers = details.responseHeaders || [];
    let contentType = "";
    let contentLength = 0;

    for (const h of headers) {
      const name = (h.name || "").toLowerCase();
      if (name === "content-type") contentType = (h.value || "").toLowerCase();
      if (name === "content-length") contentLength = parseInt(h.value || "0", 10) || 0;
    }

    const ext = getFileExtension(details.url);
    const isHls =
      contentType.includes("mpegurl") ||
      ext === "m3u8";
    const isDirectMedia =
      contentType.startsWith("video/") ||
      contentType.startsWith("audio/") ||
      ["mp4", "webm", "mkv", "mov", "mp3", "m4a", "aac"].includes(ext);

    // Skip raw HLS .ts/.m4s chunks so user sees the master .m3u8 stream instead
    if (ext === "ts" || ext === "m4s") return;
    if (!isHls && !isDirectMedia) return;
    if (!isHls && contentLength > 0 && contentLength < 65536) return;

    const list = tabMediaMap.get(details.tabId) || [];
    if (list.some((m) => m.url === details.url)) return;

    let fileName = "video";
    try {
      const pathname = new URL(details.url).pathname;
      const seg = pathname.split("/").filter(Boolean).pop();
      if (seg) fileName = decodeURIComponent(seg);
    } catch {}

    const entry = {
      url: details.url,
      contentType,
      mediaType: isHls ? "Hls" : "Direct",
      sizeBytes: contentLength,
      fileName,
      timestamp: Date.now()
    };

    list.unshift(entry);
    if (list.length > 25) list.pop();
    tabMediaMap.set(details.tabId, list);

    chrome.action.setBadgeText({ tabId: details.tabId, text: String(list.length) }).catch(() => {});
    chrome.action.setBadgeBackgroundColor({ tabId: details.tabId, color: "#1D6FD1" }).catch(() => {});

    chrome.tabs.sendMessage(details.tabId, { type: "MEDIA_DETECTED", media: list }).catch(() => {});
  },
  { urls: ["http://*/*", "https://*/*"] },
  ["responseHeaders"]
);

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg?.type === "CHECK_DESKTOP_STATUS") {
    (async () => {
      try {
        const settings = await getSettings();
        const resp = await fetch(`http://127.0.0.1:${settings.bridgePort}/health`, {
          signal: AbortSignal.timeout(1200)
        });
        sendResponse({ online: resp.ok });
      } catch {
        sendResponse({ online: false });
      }
    })();
    return true;
  }

  if (msg?.type === "GET_TAB_MEDIA") {
    const tabId = msg.tabId ?? sender.tab?.id;
    sendResponse({ media: tabId != null ? (tabMediaMap.get(tabId) || []) : [] });
    return false;
  }

  if (msg?.type === "CAPTURE_URL") {
    (async () => {
      const url = msg.url;
      const cookies = await getCookieHeader(url);
      const res = await sendToDesktopApp({
        url,
        fileName: msg.fileName || null,
        referrer: msg.referrer || sender.tab?.url || null,
        userAgent: navigator.userAgent,
        cookies: cookies || null,
        mediaType: msg.mediaType || "Direct",
        pageTitle: msg.pageTitle || sender.tab?.title || null,
        autoStart: Boolean(msg.autoStart)
      });
      sendResponse(res);
    })();
    return true;
  }

  return false;
});
