const DEFAULTS = {
  enabled: true
};

function checkDesktopStatus() {
  const badge = document.getElementById("statusBadge");
  chrome.runtime.sendMessage({ type: "CHECK_DESKTOP_STATUS" }, (resp) => {
    if (!chrome.runtime.lastError && resp?.online) {
      badge.textContent = "Desktop Online";
      badge.className = "badge online";
    } else {
      badge.textContent = "Desktop Offline";
      badge.className = "badge offline";
    }
  });
}

async function init() {
  const settings = { ...DEFAULTS, ...(await chrome.storage.local.get(DEFAULTS)) };
  const enabledToggle = document.getElementById("enabledToggle");

  enabledToggle.checked = settings.enabled;
  enabledToggle.addEventListener("change", () => {
    chrome.storage.local.set({ enabled: enabledToggle.checked });
  });

  checkDesktopStatus();

  const [activeTab] = await chrome.tabs.query({ active: true, currentWindow: true });
  if (!activeTab) return;

  chrome.runtime.sendMessage({ type: "GET_TAB_MEDIA", tabId: activeTab.id }, (resp) => {
    const mediaList = document.getElementById("mediaList");
    const items = resp?.media || [];
    if (items.length === 0) return;

    mediaList.innerHTML = "";
    for (const m of items) {
      const row = document.createElement("div");
      row.className = "media-item";

      const name = document.createElement("div");
      name.className = "media-name";
      const tag = m.mediaType === "Hls" ? "HLS" : "MEDIA";
      name.textContent = `[${tag}] ${m.fileName}`;
      name.title = m.url;

      const btn = document.createElement("button");
      btn.className = "btn-dl";
      btn.textContent = "Download";
      btn.addEventListener("click", () => {
        chrome.runtime.sendMessage({
          type: "CAPTURE_URL",
          url: m.url,
          fileName: m.fileName,
          mediaType: m.mediaType,
          pageTitle: activeTab.title,
          referrer: activeTab.url
        });
        window.close();
      });

      row.appendChild(name);
      row.appendChild(btn);
      mediaList.appendChild(row);
    }
  });
}

document.addEventListener("DOMContentLoaded", init);
