(() => {
  let containerEl = null;
  let dropdownEl = null;
  let currentMedia = [];
  let dismissed = false;

  function formatSize(bytes) {
    if (!bytes || bytes <= 0) return "Stream";
    const mb = bytes / (1024 * 1024);
    if (mb >= 1) return `${mb.toFixed(1)} MB`;
    return `${Math.round(bytes / 1024)} KB`;
  }

  function ensureOverlay() {
    if (containerEl) return containerEl;

    containerEl = document.createElement("div");
    containerEl.id = "idm-clone-floating-panel";

    const btn = document.createElement("button");
    btn.id = "idm-clone-dl-btn";
    btn.type = "button";
    btn.textContent = "⬇ Download this video";
    btn.addEventListener("click", (e) => {
      e.stopPropagation();
      if (currentMedia.length === 1) {
        triggerCapture(currentMedia[0]);
      } else if (dropdownEl) {
        dropdownEl.classList.toggle("idm-open");
      }
    });

    const closeBtn = document.createElement("button");
    closeBtn.id = "idm-clone-close-btn";
    closeBtn.type = "button";
    closeBtn.textContent = "×";
    closeBtn.title = "Hide on this page";
    closeBtn.addEventListener("click", (e) => {
      e.stopPropagation();
      dismissed = true;
      containerEl.style.display = "none";
    });

    const row = document.createElement("div");
    row.className = "idm-clone-btn-row";
    row.appendChild(btn);
    row.appendChild(closeBtn);

    dropdownEl = document.createElement("div");
    dropdownEl.id = "idm-clone-dropdown";

    containerEl.appendChild(row);
    containerEl.appendChild(dropdownEl);
    document.documentElement.appendChild(containerEl);
    return containerEl;
  }

  function triggerCapture(mediaItem) {
    chrome.runtime.sendMessage({
      type: "CAPTURE_URL",
      url: mediaItem.url,
      fileName: mediaItem.fileName,
      mediaType: mediaItem.mediaType,
      pageTitle: document.title,
      referrer: window.location.href
    });
    if (dropdownEl) dropdownEl.classList.remove("idm-open");
  }

  function renderMedia(mediaList) {
    currentMedia = mediaList || [];
    if (dismissed || currentMedia.length === 0) {
      if (containerEl) containerEl.style.display = "none";
      return;
    }

    const panel = ensureOverlay();
    panel.style.display = "block";

    const mainBtn = panel.querySelector("#idm-clone-dl-btn");
    mainBtn.textContent =
      currentMedia.length > 1
        ? `⬇ Download video (${currentMedia.length})`
        : "⬇ Download this video";

    dropdownEl.innerHTML = "";
    for (const item of currentMedia) {
      const opt = document.createElement("button");
      opt.type = "button";
      opt.className = "idm-clone-stream-opt";
      const label = item.mediaType === "Hls" ? "HLS" : (item.contentType || "MEDIA").split("/").pop().toUpperCase();
      opt.textContent = `[${label}] ${item.fileName} (${formatSize(item.sizeBytes)})`;
      opt.addEventListener("click", (e) => {
        e.stopPropagation();
        triggerCapture(item);
      });
      dropdownEl.appendChild(opt);
    }
  }

  chrome.runtime.onMessage.addListener((msg) => {
    if (msg?.type === "MEDIA_DETECTED") {
      renderMedia(msg.media);
    }
  });

  chrome.runtime.sendMessage({ type: "GET_TAB_MEDIA" }, (resp) => {
    if (!chrome.runtime.lastError && resp?.media?.length) {
      renderMedia(resp.media);
    }
  });
})();
