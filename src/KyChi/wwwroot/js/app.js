import { invokeHost, onHostEvent } from "./bridge.js";
import { SpatialNavigator } from "./navigation.js";

const ROW_PITCH_PX = 258; // 242px card height + 16px grid row gap

const state = {
  appVersion: "0.1.1",
  configFilePath: "%APPDATA%\\KyChi\\config.json",
  config: {
    chiakiExecutablePath: null,
    preferences: {
      fullscreen: true,
      exitChiakiOnStreamEnd: true,
      onStreamExit: "reopen",
      targetMonitor: "kychi",
      enableOcrGameAutoLaunch: true
    },
    profiles: []
  },
  detection: {
    isInstalled: false,
    executablePath: null,
    version: null,
    detectionSource: null,
    isWingetAvailable: false
  },
  discoveredProfiles: [],
  monitors: [],
  psnStatus: {
    isConnected: false,
    lastSyncedAt: null,
    cachedGameCount: 0
  },
  recentGames: [],
  selectedGameTargetProfileId: null,
  libraryExpanded: false,
  activeGameRow: 0,
  totalGameRows: 1,
  colsPerRow: 4,
  selectedAccentTheme: "cobalt",
  editingCoverUrl: null,
  wingetInstalling: false,
  psnBusy: false,
  launchingStream: false,
  windowMaximized: false,
  programmaticRowScrollUntil: 0,
  initialOnboardingShown: false
};

// DOM References
const els = {
  appTitlebar: document.getElementById("appTitlebar"),
  winMinBtn: document.getElementById("winMinBtn"),
  winMaxBtn: document.getElementById("winMaxBtn"),
  winCloseBtn: document.getElementById("winCloseBtn"),
  appVersionBadge: document.getElementById("appVersionBadge"),
  psnStatusBtn: document.getElementById("psnStatusBtn"),
  psnStatusText: document.getElementById("psnStatusText"),
  chiakiStatusBtn: document.getElementById("chiakiStatusBtn"),
  chiakiStatusText: document.getElementById("chiakiStatusText"),
  gamepadPill: document.getElementById("gamepadPill"),
  gamepadLabel: document.getElementById("gamepadLabel"),
  addProfileBtn: document.getElementById("addProfileBtn"),
  openSettingsBtn: document.getElementById("openSettingsBtn"),

  sessionBanner: document.getElementById("sessionBanner"),
  sessionBannerText: document.getElementById("sessionBannerText"),
  dismissBannerBtn: document.getElementById("dismissBannerBtn"),

  discoveredStrip: document.getElementById("discoveredStrip"),
  discoveredChipsContainer: document.getElementById("discoveredChipsContainer"),

  gridHeader: document.getElementById("gridHeader"),
  profilesGrid: document.getElementById("profilesGrid"),

  // Quick-Launch Games Shelf & Row Virtualizer
  gamesSection: document.getElementById("gamesSection"),
  gamesRowStatusBadge: document.getElementById("gamesRowStatusBadge"),
  targetConsolePickerWrap: document.getElementById("targetConsolePickerWrap"),
  gamesTargetConsoleSelect: document.getElementById("gamesTargetConsoleSelect"),
  expandLibraryBtn: document.getElementById("expandLibraryBtn"),
  toggleManualGameBarBtn: document.getElementById("toggleManualGameBarBtn"),
  syncPsnShelfBtn: document.getElementById("syncPsnShelfBtn"),
  manualGameForm: document.getElementById("manualGameForm"),
  manualGameNameInput: document.getElementById("manualGameNameInput"),
  manualGamePlatformSelect: document.getElementById("manualGamePlatformSelect"),
  cancelManualGameBtn: document.getElementById("cancelManualGameBtn"),
  gamesViewport: document.getElementById("gamesViewport"),
  gamesGrid: document.getElementById("gamesGrid"),
  libraryRowNavFooter: document.getElementById("libraryRowNavFooter"),
  prevGameRowBtn: document.getElementById("prevGameRowBtn"),
  nextGameRowBtn: document.getElementById("nextGameRowBtn"),
  libraryRowCounter: document.getElementById("libraryRowCounter"),
  gamesEmptyCallout: document.getElementById("gamesEmptyCallout"),
  connectPsnCalloutBtn: document.getElementById("connectPsnCalloutBtn"),
  manualPinCalloutBtn: document.getElementById("manualPinCalloutBtn"),

  emptyState: document.getElementById("emptyState"),
  emptyAddProfileBtn: document.getElementById("emptyAddProfileBtn"),
  emptyOpenChiakiBtn: document.getElementById("emptyOpenChiakiBtn"),
  postStreamModeIndicator: document.getElementById("postStreamModeIndicator"),

  // Onboarding Modal
  onboardingModal: document.getElementById("onboardingModal"),
  closeOnboardingBtn: document.getElementById("closeOnboardingBtn"),
  openReleasesBtn: document.getElementById("openReleasesBtn"),
  recheckInstallBtn: document.getElementById("recheckInstallBtn"),
  wingetAvailabilityTag: document.getElementById("wingetAvailabilityTag"),
  wingetProgressBox: document.getElementById("wingetProgressBox"),
  wingetProgressFill: document.getElementById("wingetProgressFill"),
  wingetProgressText: document.getElementById("wingetProgressText"),
  runWingetBtn: document.getElementById("runWingetBtn"),
  onboardingBrowseExeBtn: document.getElementById("onboardingBrowseExeBtn"),

  // Profile Modal
  profileModal: document.getElementById("profileModal"),
  profileModalTitle: document.getElementById("profileModalTitle"),
  closeProfileModalBtn: document.getElementById("closeProfileModalBtn"),
  profileForm: document.getElementById("profileForm"),
  profileIdInput: document.getElementById("profileIdInput"),
  profileCoverFileInput: document.getElementById("profileCoverFileInput"),
  profileNicknameInput: document.getElementById("profileNicknameInput"),
  chiakiProfileNameInput: document.getElementById("chiakiProfileNameInput"),
  modalDiscoveredQuickFill: document.getElementById("modalDiscoveredQuickFill"),
  consoleModelSelect: document.getElementById("consoleModelSelect"),
  fullscreenOverrideSelect: document.getElementById("fullscreenOverrideSelect"),
  targetMonitorOverrideSelect: document.getElementById("targetMonitorOverrideSelect"),
  profileNotesInput: document.getElementById("profileNotesInput"),
  coverPreviewBox: document.getElementById("coverPreviewBox"),
  coverPreviewImg: document.getElementById("coverPreviewImg"),
  coverPreviewPlaceholder: document.getElementById("coverPreviewPlaceholder"),
  previewModelBadge: document.getElementById("previewModelBadge"),
  pickCoverBtn: document.getElementById("pickCoverBtn"),
  clearCoverBtn: document.getElementById("clearCoverBtn"),
  themeSwatches: document.getElementById("themeSwatches"),
  liveCliPreview: document.getElementById("liveCliPreview"),
  deleteProfileBtn: document.getElementById("deleteProfileBtn"),
  openInChiakiModalBtn: document.getElementById("openInChiakiModalBtn"),
  cancelProfileModalBtn: document.getElementById("cancelProfileModalBtn"),

  // PSN Modal
  psnModal: document.getElementById("psnModal"),
  closePsnModalBtn: document.getElementById("closePsnModalBtn"),
  psnConnectedCard: document.getElementById("psnConnectedCard"),
  psnSyncSummaryText: document.getElementById("psnSyncSummaryText"),
  refreshPsnNowBtn: document.getElementById("refreshPsnNowBtn"),
  disconnectPsnBtn: document.getElementById("disconnectPsnBtn"),
  openPsnLoginBtn: document.getElementById("openPsnLoginBtn"),
  openPsnCookieBtn: document.getElementById("openPsnCookieBtn"),
  npssoInput: document.getElementById("npssoInput"),
  connectPsnSubmitBtn: document.getElementById("connectPsnSubmitBtn"),

  // Settings Drawer
  settingsBackdrop: document.getElementById("settingsBackdrop"),
  closeSettingsBtn: document.getElementById("closeSettingsBtn"),
  onStreamExitSelect: document.getElementById("onStreamExitSelect"),
  targetMonitorSelect: document.getElementById("targetMonitorSelect"),
  prefFullscreenToggle: document.getElementById("prefFullscreenToggle"),
  prefOcrAutoLaunchToggle: document.getElementById("prefOcrAutoLaunchToggle"),
  prefExitOnStreamEndToggle: document.getElementById("prefExitOnStreamEndToggle"),
  settingsDetStatus: document.getElementById("settingsDetStatus"),
  settingsDetSource: document.getElementById("settingsDetSource"),
  settingsDetPath: document.getElementById("settingsDetPath"),
  exeOverrideInput: document.getElementById("exeOverrideInput"),
  browseExeSettingsBtn: document.getElementById("browseExeSettingsBtn"),
  clearExeOverrideBtn: document.getElementById("clearExeOverrideBtn"),
  recheckSettingsBtn: document.getElementById("recheckSettingsBtn"),
  openOnboardingFromSettingsBtn: document.getElementById("openOnboardingFromSettingsBtn"),
  configPathDisplay: document.getElementById("configPathDisplay"),
  openConfigFolderBtn: document.getElementById("openConfigFolderBtn"),
  createShortcutsBtn: document.getElementById("createShortcutsBtn"),
  saveSettingsBtn: document.getElementById("saveSettingsBtn"),

  toastContainer: document.getElementById("toastContainer")
};

const navigatorController = new SpatialNavigator({
  getActiveScope: () => {
    if (!els.onboardingModal.classList.contains("hidden")) return "onboarding";
    if (!els.profileModal.classList.contains("hidden")) return "profile-modal";
    if (!els.psnModal.classList.contains("hidden")) return "psn-modal";
    if (!els.settingsBackdrop.classList.contains("hidden")) return "settings";
    return "main";
  },
  onActionShortcut: (action) => {
    if (action === "back") {
      if (!els.onboardingModal.classList.contains("hidden") && !state.wingetInstalling) {
        closeOnboardingModal();
      } else if (!els.profileModal.classList.contains("hidden")) {
        closeProfileModal();
      } else if (!els.psnModal.classList.contains("hidden") && !state.psnBusy) {
        closePsnModal();
      } else if (!els.settingsBackdrop.classList.contains("hidden")) {
        closeSettingsDrawer();
      } else if (state.libraryExpanded) {
        toggleLibraryExpanded(false);
      }
    } else if (action === "newProfile") {
      openProfileModal();
    } else if (action === "toggleSettings") {
      if (els.settingsBackdrop.classList.contains("hidden")) {
        openSettingsDrawer();
      } else {
        closeSettingsDrawer();
      }
    } else if (action === "editFocusedCard") {
      const card = document.activeElement?.closest(".console-card");
      if (card?.dataset.profileId) {
        openProfileModal(card.dataset.profileId);
      }
    } else if (action === "recheck") {
      handleRecheckChiaki(true);
    }
  },
  onGamepadStatusChange: (connected, label) => {
    if (connected) {
      els.gamepadLabel.textContent = label || "Controller Ready";
      els.gamepadPill.classList.remove("hidden");
    } else {
      els.gamepadPill.classList.add("hidden");
    }
  },
  isElementEligible: (el, scope) => {
    if (scope !== "main") return true;
    const gameCard = el.closest(".game-card");
    if (gameCard && state.libraryExpanded) {
      // Only expose the currently visible virtualized row to outer 2D spatial checks
      // so off-scrollport rows never overlap console cards or topbar coordinates!
      return Number(gameCard.dataset.rowIndex || 0) === state.activeGameRow;
    }
    return true;
  },
  tryCustomMove: (currentEl, direction) => {
    if (navigatorController.getActiveScope() !== "main") return false;
    const card = currentEl.closest(".game-card");
    if (!card) return false;

    const cards = Array.from(els.gamesGrid.querySelectorAll(".game-card"));
    if (cards.length === 0) return false;

    const idx = Number(card.dataset.gameIndex ?? cards.indexOf(card));
    if (idx < 0) return false;

    const cols = Math.max(1, state.colsPerRow);
    const rowIdx = Math.floor(idx / cols);
    const colIdx = idx % cols;
    const isRemoveBtn = currentEl.dataset.action === "remove-manual";
    const removeBtnInCard = card.querySelector('[data-action="remove-manual"]');
    const launchBtnInCard = card.querySelector('[data-action="launch-game"]');

    if (direction === "right") {
      if (!isRemoveBtn && removeBtnInCard) {
        removeBtnInCard.focus({ preventScroll: true });
        return true;
      }
      const nextIdx = idx + 1;
      if (nextIdx < cards.length && Math.floor(nextIdx / cols) === rowIdx) {
        focusGameCardByIndex(nextIdx);
      }
      return true;
    }

    if (direction === "left") {
      if (isRemoveBtn && launchBtnInCard) {
        launchBtnInCard.focus({ preventScroll: true });
        return true;
      }
      if (colIdx > 0) {
        focusGameCardByIndex(idx - 1);
      }
      return true;
    }

    if (direction === "down") {
      if (state.libraryExpanded && rowIdx + 1 < state.totalGameRows) {
        const targetIdx = Math.min((rowIdx + 1) * cols + colIdx, cards.length - 1);
        focusGameCardByIndex(targetIdx);
        return true;
      }
      // At the bottom visible row: allow SpatialNavigator to step down to Prev/Next Row buttons if visible
      return false;
    }

    if (direction === "up") {
      if (state.libraryExpanded && rowIdx > 0) {
        const targetIdx = (rowIdx - 1) * cols + colIdx;
        focusGameCardByIndex(targetIdx);
        return true;
      }
      // At Row 0: allow SpatialNavigator to step cleanly back up to Games Toolbar / Console Cards
      return false;
    }

    return false;
  }
});

function showToast(message, isError = false) {
  const toast = document.createElement("div");
  toast.className = `toast ${isError ? "toast-error" : ""}`;
  toast.textContent = message;
  els.toastContainer.appendChild(toast);
  setTimeout(() => {
    toast.remove();
  }, 3900);
}

function formatRelativeTime(isoString, prefix = "Played") {
  if (!isoString) return "Never played";
  const date = new Date(isoString);
  if (Number.isNaN(date.getTime())) return "Never played";

  const diffSeconds = Math.floor((Date.now() - date.getTime()) / 1000);
  if (diffSeconds < 60) return `${prefix} just now`;
  const diffMinutes = Math.floor(diffSeconds / 60);
  if (diffMinutes < 60) return `${prefix} ${diffMinutes}m ago`;
  const diffHours = Math.floor(diffMinutes / 60);
  if (diffHours < 24) return `${prefix} ${diffHours}h ago`;
  const diffDays = Math.floor(diffHours / 24);
  if (diffDays === 1) return `${prefix} yesterday`;
  if (diffDays < 30) return `${prefix} ${diffDays}d ago`;
  return `${prefix} ${date.toLocaleDateString()}`;
}

function escapeHtml(value) {
  const div = document.createElement("div");
  div.textContent = value ?? "";
  return div.innerHTML;
}

function measureGridColumns() {
  const width = els.gamesViewport.clientWidth || els.gamesSection.clientWidth || (window.innerWidth - 56);
  return Math.max(1, Math.floor((width + 16) / (215 + 16)));
}

function applyHostState(snapshot) {
  if (!snapshot) return;

  state.appVersion = snapshot.appVersion || state.appVersion;
  state.configFilePath = snapshot.configFilePath || state.configFilePath;
  state.config = snapshot.config || state.config;
  state.detection = snapshot.detection || state.detection;
  state.discoveredProfiles = snapshot.discoveredProfiles || [];
  state.monitors = snapshot.monitors || [];
  state.psnStatus = snapshot.psnStatus || state.psnStatus;
  state.recentGames = snapshot.recentGames || [];

  const profiles = state.config.profiles || [];
  if (profiles.length > 0 && !profiles.some((p) => p.id === state.selectedGameTargetProfileId)) {
    state.selectedGameTargetProfileId = profiles[0].id;
  }

  if (snapshot.restoredBanner) {
    els.sessionBannerText.textContent = snapshot.restoredBanner;
    els.sessionBanner.classList.remove("hidden");
  }

  renderAll();

  if (!state.detection.isInstalled && !state.initialOnboardingShown) {
    state.initialOnboardingShown = true;
    openOnboardingModal();
  }
}

function renderAll() {
  els.appVersionBadge.textContent = `v${state.appVersion}`;
  els.configPathDisplay.textContent = state.configFilePath;

  els.psnStatusBtn.classList.toggle("status-ready", Boolean(state.psnStatus?.isConnected));
  els.psnStatusText.textContent = state.psnStatus?.isConnected
    ? `PSN Synced (${state.psnStatus.cachedGameCount || 0})`
    : "Connect PSN";

  const det = state.detection;
  els.chiakiStatusBtn.classList.remove("status-checking", "status-ready", "status-missing");
  if (det.isInstalled) {
    els.chiakiStatusBtn.classList.add("status-ready");
    els.chiakiStatusText.textContent = det.version
      ? `chiaki-ng v${det.version}`
      : "chiaki-ng Ready";
  } else {
    els.chiakiStatusBtn.classList.add("status-missing");
    els.chiakiStatusText.textContent = "chiaki-ng Missing — Set Up";
  }

  const onExit = state.config.preferences?.onStreamExit === "exit"
    ? "Exit completely"
    : "Reopen KyChi";
  els.postStreamModeIndicator.textContent = `After stream: ${onExit}`;

  populateMonitorSelects();
  renderDiscoveredStrip();
  renderProfilesGrid();
  renderGamesSection();
  renderSettingsFields();
  renderOnboardingState();
  renderPsnModalState();
}

function populateMonitorSelects() {
  const prevGlobal = state.config.preferences?.targetMonitor || "kychi";
  const prevOverride = els.targetMonitorOverrideSelect.value;

  els.targetMonitorSelect.innerHTML = `
    <option value="kychi">Same monitor as KyChi (Recommended)</option>
    <option value="primary">Primary Windows Monitor</option>
  `;

  els.targetMonitorOverrideSelect.innerHTML = `
    <option value="">Use Global Monitor Setting</option>
    <option value="kychi">Same monitor as KyChi</option>
    <option value="primary">Primary Windows Monitor</option>
  `;

  for (const m of state.monitors) {
    const optGlobal = document.createElement("option");
    optGlobal.value = m.deviceName;
    optGlobal.textContent = m.label;
    els.targetMonitorSelect.appendChild(optGlobal);

    const optProfile = document.createElement("option");
    optProfile.value = m.deviceName;
    optProfile.textContent = m.label;
    els.targetMonitorOverrideSelect.appendChild(optProfile);
  }

  els.targetMonitorSelect.value = Array.from(els.targetMonitorSelect.options).some((o) => o.value === prevGlobal)
    ? prevGlobal
    : "kychi";

  if (Array.from(els.targetMonitorOverrideSelect.options).some((o) => o.value === prevOverride)) {
    els.targetMonitorOverrideSelect.value = prevOverride;
  }
}

function renderDiscoveredStrip() {
  const configuredNames = new Set(
    (state.config.profiles || []).map((p) => (p.chiakiProfileName || "").toLowerCase())
  );

  const unimported = state.discoveredProfiles.filter(
    (d) => !configuredNames.has((d.chiakiProfileName || "").toLowerCase())
  );

  if (unimported.length === 0) {
    els.discoveredStrip.classList.add("hidden");
    els.discoveredChipsContainer.innerHTML = "";
    return;
  }

  els.discoveredStrip.classList.remove("hidden");
  els.discoveredChipsContainer.innerHTML = "";

  for (const item of unimported) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = "btn btn-secondary btn-sm";
    const autoBadge = item.hasAutoConnect ? " • Auto-Connect On" : "";
    btn.textContent = `+ Import ${item.displayLabel}${autoBadge}`;
    btn.addEventListener("click", async () => {
      try {
        const res = await invokeHost("importDiscoveredProfile", {
          chiakiProfileName: item.chiakiProfileName
        });
        applyHostState(res.state);
        showToast(`Imported "${item.displayLabel}"`);
      } catch (err) {
        showToast(err.message, true);
      }
    });
    els.discoveredChipsContainer.appendChild(btn);
  }
}

function renderProfilesGrid() {
  const profiles = state.config.profiles || [];

  if (profiles.length === 0) {
    els.gridHeader.classList.add("hidden");
    els.profilesGrid.classList.add("hidden");
    els.emptyState.classList.remove("hidden");
    document.body.dataset.ambient = "cobalt";
    return;
  }

  els.emptyState.classList.add("hidden");
  els.gridHeader.classList.remove("hidden");
  els.profilesGrid.classList.remove("hidden");
  els.profilesGrid.innerHTML = "";

  document.body.dataset.ambient = profiles[0].accentTheme || "cobalt";

  for (const profile of profiles) {
    const card = document.createElement("article");
    card.className = "console-card";
    card.dataset.profileId = profile.id;
    card.dataset.theme = profile.accentTheme || "cobalt";

    card.addEventListener("mouseenter", () => {
      document.body.dataset.ambient = profile.accentTheme || "cobalt";
    });
    card.addEventListener("focusin", () => {
      document.body.dataset.ambient = profile.accentTheme || "cobalt";
    });

    const profileFlagText = profile.chiakiProfileName
      ? `--profile ${profile.chiakiProfileName}`
      : "Default Profile";

    let autoConnectBadgeHtml = "";
    if (profile.discoveredStatus) {
      if (profile.discoveredStatus.hasAutoConnect) {
        autoConnectBadgeHtml = `<span class="autoconnect-chip autoconnect-ok" title="Auto-Connect is enabled in chiaki-ng">Auto-Connect Ready</span>`;
      } else if (profile.discoveredStatus.hasRegisteredConsole) {
        autoConnectBadgeHtml = `<span class="autoconnect-chip autoconnect-warn" title="Enable Auto-Connect inside chiaki-ng Settings > Config">Enable Auto-Connect</span>`;
      }
    }

    const coverHtml = profile.coverUrl
      ? `<img class="card-cover-img" src="${escapeHtml(profile.coverUrl)}" alt="${escapeHtml(profile.nickname)} cover" />`
      : `<div class="card-vector-art" aria-hidden="true"><span>△ ○ × □</span></div>`;

    const subtitleText = profile.notes
      ? profile.notes
      : profile.dynamicHeroGameName
        ? `Recent: ${profile.dynamicHeroGameName}`
        : "";

    card.innerHTML = `
      <div class="card-art" data-theme="${escapeHtml(profile.accentTheme || "cobalt")}" title="Click to launch ${escapeHtml(profile.nickname)}">
        ${coverHtml}
        <div class="card-badges-top">
          <span class="card-model-badge">${escapeHtml(profile.consoleModel || "PS5")}</span>
          ${autoConnectBadgeHtml}
        </div>
      </div>
      <div class="card-body">
        <div class="card-title-row">
          <div>
            <h3 class="card-nickname">${escapeHtml(profile.nickname)}</h3>
            ${subtitleText ? `<p class="card-notes">${escapeHtml(subtitleText)}</p>` : ""}
          </div>
        </div>
        <div class="card-meta-row">
          <span class="profile-flag-chip" title="${escapeHtml(profile.commandPreview || "")}">${escapeHtml(profileFlagText)}</span>
          <span>${escapeHtml(formatRelativeTime(profile.lastPlayedAt))}</span>
        </div>
        <div class="card-actions">
          <button type="button" class="btn btn-primary btn-play" data-action="play">
            <svg class="icon-sm" viewBox="0 0 24 24" fill="currentColor">
              <path d="M8 5.14v14l11-7-11-7z" />
            </svg>
            <span>Play</span>
          </button>
          <button type="button" class="btn btn-secondary icon-btn" data-action="configure" title="Open profile in chiaki-ng settings">
            <svg class="icon-sm" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
              <path d="M12 6V4m0 2a2 2 0 100 4m0-4a2 2 0 110 4m-6 8a2 2 0 100-4m0 4a2 2 0 110-4m0 4v2m0-6V4m6 6v10m6-2a2 2 0 100-4m0 4a2 2 0 110-4m0 4v2m0-6V4" stroke-linecap="round" />
            </svg>
          </button>
          <button type="button" class="btn btn-secondary icon-btn" data-action="edit" title="Edit console card (E / Triangle)">
            <svg class="icon-sm" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
              <path d="M11 4H4a2 2 0 00-2 2v14a2 2 0 002 2h14a2 2 0 002-2v-7" stroke-linecap="round" />
              <path d="M18.5 2.5a2.121 2.121 0 013 3L12 15l-4 1 1-4 9.5-9.5z" stroke-linecap="round" stroke-linejoin="round" />
            </svg>
          </button>
        </div>
      </div>
    `;

    card.querySelector(".card-art").addEventListener("click", () => launchProfileStream(profile, null));
    card.querySelector('[data-action="play"]').addEventListener("click", () => launchProfileStream(profile, null));
    card.querySelector('[data-action="edit"]').addEventListener("click", () => openProfileModal(profile.id));
    card.querySelector('[data-action="configure"]').addEventListener("click", () => openChiakiSetup(profile.chiakiProfileName));

    els.profilesGrid.appendChild(card);
  }
}

/**
 * Renders the Quick-Launch Games shelf:
 * - Collapsed (default): Trimmed to a single row matching current window width.
 * - Expanded: Shows 1 active row at a time in a scroll-snapped viewport, preloading neighbor rows (±1)
 *   from local disk cache while explicitly detaching/unloading decoded image textures for rows ≥2 away!
 */
function renderGamesSection() {
  const profiles = state.config.profiles || [];
  if (profiles.length === 0) {
    els.gamesSection.classList.add("hidden");
    return;
  }

  els.gamesSection.classList.remove("hidden");

  if (profiles.length > 1) {
    els.targetConsolePickerWrap.classList.remove("hidden");
    els.gamesTargetConsoleSelect.innerHTML = "";
    for (const p of profiles) {
      const opt = document.createElement("option");
      opt.value = p.id;
      opt.textContent = p.nickname;
      els.gamesTargetConsoleSelect.appendChild(opt);
    }
    els.gamesTargetConsoleSelect.value = state.selectedGameTargetProfileId || profiles[0].id;
  } else {
    els.targetConsolePickerWrap.classList.add("hidden");
    state.selectedGameTargetProfileId = profiles[0].id;
  }

  const targetProfile = profiles.find((p) => p.id === state.selectedGameTargetProfileId) || profiles[0];
  const isTargetPs4 = (targetProfile.consoleModel || "").toUpperCase().startsWith("PS4");

  const allCompatibleGames = (state.recentGames || []).filter(
    (g) => !isTargetPs4 || (g.platform || "").toUpperCase() === "PS4"
  );

  // Cleanly unload any existing image bitmaps before rebuilding grid
  unloadAllGridImageBitmaps();
  els.gamesGrid.innerHTML = "";

  if (allCompatibleGames.length === 0) {
    els.gamesEmptyCallout.classList.remove("hidden");
    els.expandLibraryBtn.classList.add("hidden");
    els.libraryRowNavFooter.classList.add("hidden");
    els.gamesRowStatusBadge.classList.add("hidden");
    return;
  }

  els.gamesEmptyCallout.classList.add("hidden");

  state.colsPerRow = measureGridColumns();
  state.totalGameRows = Math.max(1, Math.ceil(allCompatibleGames.length / state.colsPerRow));

  if (allCompatibleGames.length > state.colsPerRow) {
    els.expandLibraryBtn.classList.remove("hidden");
    els.expandLibraryBtn.textContent = state.libraryExpanded
      ? "Trim to Top Row"
      : `Expand Library (${allCompatibleGames.length})`;
  } else {
    els.expandLibraryBtn.classList.add("hidden");
    state.libraryExpanded = false;
  }

  els.gamesViewport.classList.toggle("expanded", state.libraryExpanded);
  els.gamesViewport.classList.toggle("collapsed", !state.libraryExpanded);
  els.libraryRowNavFooter.classList.toggle("hidden", !state.libraryExpanded || state.totalGameRows <= 1);

  const gamesToMount = state.libraryExpanded
    ? allCompatibleGames
    : allCompatibleGames.slice(0, state.colsPerRow);

  if (!state.libraryExpanded) {
    state.activeGameRow = 0;
  } else {
    state.activeGameRow = Math.min(state.activeGameRow, state.totalGameRows - 1);
  }

  gamesToMount.forEach((game, idx) => {
    const rowIdx = Math.floor(idx / state.colsPerRow);
    const card = document.createElement("article");
    card.className = "game-card";
    card.dataset.gameIndex = String(idx);
    card.dataset.rowIndex = String(rowIdx);
    card.dataset.artUrl = game.artUrl || "";
    card.dataset.gameName = game.name || "";

    const durationBadge = game.playDurationFormatted
      ? `<span class="game-duration-chip">${escapeHtml(game.playDurationFormatted)}</span>`
      : game.isManual
        ? `<span class="game-duration-chip">Pinned</span>`
        : "";

    const metaText = game.lastPlayedAt
      ? formatRelativeTime(game.lastPlayedAt)
      : "Ready for Autolaunch";

    card.innerHTML = `
      <div class="game-art" title="Launch ${escapeHtml(game.name)} on ${escapeHtml(targetProfile.nickname)}">
        <div class="game-art-slot"></div>
        <div class="game-art-badges">
          <span class="card-model-badge">${escapeHtml(game.platform || "PS5")}</span>
          ${durationBadge}
        </div>
      </div>
      <div class="game-body">
        <h3 class="game-title" title="${escapeHtml(game.name)}">${escapeHtml(game.name)}</h3>
        <div class="game-meta">${escapeHtml(metaText)}</div>
        <div class="game-actions">
          <button type="button" class="btn btn-primary btn-sm btn-block" data-action="launch-game">
            Launch Game
          </button>
          ${game.isManual ? `<button type="button" class="btn btn-ghost btn-sm" data-action="remove-manual" title="Unpin">&times;</button>` : ""}
        </div>
      </div>
    `;

    card.addEventListener("focusin", () => {
      if (state.libraryExpanded && state.activeGameRow !== rowIdx) {
        scrollToGameRow(rowIdx, true);
      }
    });

    card.querySelector(".game-art").addEventListener("click", () => launchProfileStream(targetProfile, game.name));
    card.querySelector('[data-action="launch-game"]').addEventListener("click", () => launchProfileStream(targetProfile, game.name));

    const removeBtn = card.querySelector('[data-action="remove-manual"]');
    if (removeBtn) {
      removeBtn.addEventListener("click", async () => {
        try {
          const fresh = await invokeHost("removeManualGame", { id: game.titleId });
          applyHostState(fresh);
        } catch (err) {
          showToast(err.message, true);
        }
      });
    }

    els.gamesGrid.appendChild(card);
  });

  syncVirtualizedRowAssets(state.activeGameRow);
}

/**
 * Keeps decoded bitmap textures loaded ONLY for activeRow and preloaded neighbor rows (|row - activeRow| <= 1),
 * and explicitly strips & removes <img> nodes for rows ≥2 above or below to release working RAM/VRAM.
 */
function syncVirtualizedRowAssets(activeRow) {
  state.activeGameRow = Math.max(0, Math.min(activeRow, state.totalGameRows - 1));
  const cards = els.gamesGrid.querySelectorAll(".game-card");
  let loadedRowsSet = new Set();

  for (const card of cards) {
    const r = Number(card.dataset.rowIndex || 0);
    const artUrl = card.dataset.artUrl || "";
    const gameName = card.dataset.gameName || "";
    const slot = card.querySelector(".game-art-slot");
    if (!slot) continue;

    const shouldStayInMemory = !state.libraryExpanded || Math.abs(r - state.activeGameRow) <= 1;

    if (shouldStayInMemory) {
      loadedRowsSet.add(r);
      if (!slot.dataset.loaded) {
        if (artUrl) {
          const img = document.createElement("img");
          img.decoding = "async";
          img.alt = gameName;
          img.src = artUrl;
          slot.innerHTML = "";
          slot.appendChild(img);
        } else {
          slot.innerHTML = `<div class="game-art-fallback">${escapeHtml(gameName)}</div>`;
        }
        slot.dataset.loaded = "1";
      }
    } else if (slot.dataset.loaded) {
      // Explicitly purge decoded bitmap texture from WebView2 working memory!
      const existingImg = slot.querySelector("img");
      if (existingImg) {
        existingImg.src = "";
        existingImg.removeAttribute("src");
        existingImg.remove();
      }
      slot.innerHTML = `<div class="game-art-unloaded">${escapeHtml(gameName)}</div>`;
      delete slot.dataset.loaded;
    }
  }

  if (state.libraryExpanded && state.totalGameRows > 1) {
    const prevWasFocused = document.activeElement === els.prevGameRowBtn;
    const nextWasFocused = document.activeElement === els.nextGameRowBtn;

    els.libraryRowCounter.textContent = `Row ${state.activeGameRow + 1} of ${state.totalGameRows}`;
    els.prevGameRowBtn.disabled = state.activeGameRow <= 0;
    els.nextGameRowBtn.disabled = state.activeGameRow >= state.totalGameRows - 1;
    els.gamesRowStatusBadge.textContent = `${loadedRowsSet.size}/${state.totalGameRows} rows in RAM`;
    els.gamesRowStatusBadge.classList.remove("hidden");

    // Never drop keyboard/gamepad focus to document.body when reaching the first or last row button!
    if (prevWasFocused && els.prevGameRowBtn.disabled && !els.nextGameRowBtn.disabled) {
      els.nextGameRowBtn.focus({ preventScroll: true });
    } else if (nextWasFocused && els.nextGameRowBtn.disabled && !els.prevGameRowBtn.disabled) {
      els.prevGameRowBtn.focus({ preventScroll: true });
    }
  } else {
    els.gamesRowStatusBadge.classList.add("hidden");
  }
}

function unloadAllGridImageBitmaps() {
  for (const img of els.gamesGrid.querySelectorAll("img")) {
    img.src = "";
    img.removeAttribute("src");
    img.remove();
  }
}

function focusGameCardByIndex(targetIdx) {
  const cards = els.gamesGrid.querySelectorAll(".game-card");
  if (targetIdx < 0 || targetIdx >= cards.length) return;

  const targetCard = cards[targetIdx];
  const targetRow = Number(targetCard.dataset.rowIndex || 0);
  if (state.libraryExpanded) {
    scrollToGameRow(targetRow, true);
  }

  const launchBtn = targetCard.querySelector('[data-action="launch-game"]');
  if (launchBtn) {
    launchBtn.focus({ preventScroll: true });
    targetCard.scrollIntoView({ block: "nearest", behavior: "auto" });
  }
}

function scrollToGameRow(targetRow, moveScrollContainer = true) {
  const clamped = Math.max(0, Math.min(targetRow, state.totalGameRows - 1));
  syncVirtualizedRowAssets(clamped);
  if (moveScrollContainer && state.libraryExpanded) {
    state.programmaticRowScrollUntil = performance.now() + 220;
    els.gamesViewport.scrollTop = clamped * ROW_PITCH_PX;
  }
}

function toggleLibraryExpanded(forceState = null) {
  const wasInGamesSection = Boolean(document.activeElement?.closest("#gamesSection"));
  const expandBtnHadFocus = document.activeElement === els.expandLibraryBtn;

  state.libraryExpanded = typeof forceState === "boolean" ? forceState : !state.libraryExpanded;
  state.activeGameRow = 0;
  els.gamesViewport.scrollTop = 0;
  renderGamesSection();

  if (expandBtnHadFocus && !els.expandLibraryBtn.classList.contains("hidden")) {
    els.expandLibraryBtn.focus({ preventScroll: true });
  } else if (wasInGamesSection) {
    const firstGameBtn = els.gamesGrid.querySelector('[data-action="launch-game"]');
    if (firstGameBtn) {
      firstGameBtn.focus({ preventScroll: true });
    } else if (!els.expandLibraryBtn.classList.contains("hidden")) {
      els.expandLibraryBtn.focus({ preventScroll: true });
    }
  }
}

function renderSettingsFields() {
  const prefs = state.config.preferences || {};
  els.onStreamExitSelect.value = prefs.onStreamExit === "exit" ? "exit" : "reopen";
  els.targetMonitorSelect.value = Array.from(els.targetMonitorSelect.options).some((o) => o.value === prefs.targetMonitor)
    ? prefs.targetMonitor
    : "kychi";
  els.prefFullscreenToggle.checked = prefs.fullscreen !== false;
  els.prefOcrAutoLaunchToggle.checked = prefs.enableOcrGameAutoLaunch !== false;
  els.prefExitOnStreamEndToggle.checked = prefs.exitChiakiOnStreamEnd !== false;
  els.exeOverrideInput.value = state.config.chiakiExecutablePath || "";

  const det = state.detection;
  if (det.isInstalled) {
    els.settingsDetStatus.textContent = det.version ? `Installed (v${det.version})` : "Installed";
    els.settingsDetStatus.style.color = "#34d399";
    els.settingsDetSource.textContent = det.detectionSource || "Detected";
    els.settingsDetPath.textContent = det.executablePath || "";
  } else {
    els.settingsDetStatus.textContent = det.isOverrideInvalid ? "Missing (Override path not found)" : "Not Found";
    els.settingsDetStatus.style.color = "#fbbf24";
    els.settingsDetSource.textContent = "None";
    els.settingsDetPath.textContent = "chiaki.exe not detected on system";
  }
}

function renderOnboardingState() {
  const wingetAvailable = Boolean(state.detection.isWingetAvailable);
  els.runWingetBtn.disabled = !wingetAvailable || state.wingetInstalling;
  els.wingetAvailabilityTag.textContent = wingetAvailable
    ? "Option 2 • winget Detected"
    : "Option 2 • winget Not Installed";
}

function renderPsnModalState() {
  if (state.psnStatus?.isConnected) {
    els.psnConnectedCard.classList.remove("hidden");
    const syncText = state.psnStatus.lastSyncedAt
      ? `${state.psnStatus.cachedGameCount || 0} recent games cached • ${formatRelativeTime(state.psnStatus.lastSyncedAt, "Synced")}`
      : `${state.psnStatus.cachedGameCount || 0} recent games cached`;
    els.psnSyncSummaryText.textContent = syncText;
  } else {
    els.psnConnectedCard.classList.add("hidden");
  }
}

async function launchProfileStream(profile, targetGameName = null) {
  if (state.launchingStream) return;
  state.launchingStream = true;
  showToast(
    targetGameName
      ? `Launching "${targetGameName}" on ${profile.nickname}...`
      : `Connecting to ${profile.nickname}...`
  );

  try {
    const res = await invokeHost("launchStream", {
      profileId: profile.id,
      targetGameName: targetGameName || null
    });
    if (res.missingChiaki) {
      applyHostState(res.state);
      openOnboardingModal();
      showToast("chiaki-ng is required before launching a stream.", true);
    }
  } catch (err) {
    showToast(err.message, true);
  } finally {
    state.launchingStream = false;
  }
}

async function openChiakiSetup(chiakiProfileName = "") {
  try {
    const res = await invokeHost("openChiakiForSetup", { chiakiProfileName });
    if (res.missingChiaki) {
      applyHostState(res.state);
      openOnboardingModal();
      return;
    }
    showToast("Opened chiaki-ng. Configure Auto-Connect, close chiaki-ng, then click Re-check.");
  } catch (err) {
    showToast(err.message, true);
  }
}

function openOnboardingModal() {
  renderOnboardingState();
  els.onboardingModal.classList.remove("hidden");
  setTimeout(() => navigatorController.focusFirstInScope(), 30);
}

function closeOnboardingModal() {
  els.onboardingModal.classList.add("hidden");
}

function openPsnModal() {
  renderPsnModalState();
  els.psnModal.classList.remove("hidden");
  setTimeout(() => navigatorController.focusFirstInScope(), 30);
}

function closePsnModal() {
  els.psnModal.classList.add("hidden");
}

async function handleRecheckChiaki(showFeedback = true) {
  try {
    const fresh = await invokeHost("recheckChiaki");
    applyHostState(fresh);
    if (fresh.detection?.isInstalled) {
      if (!els.onboardingModal.classList.contains("hidden")) {
        closeOnboardingModal();
      }
      if (showFeedback) {
        showToast(`chiaki-ng detected (${fresh.detection.executablePath})`);
      }
    } else if (showFeedback) {
      showToast("chiaki-ng still not detected. Install the release or locate chiaki.exe manually.", true);
    }
  } catch (err) {
    showToast(err.message, true);
  }
}

function openProfileModal(profileId = null) {
  const existing = profileId
    ? (state.config.profiles || []).find((p) => p.id === profileId)
    : null;

  populateMonitorSelects();

  els.profileModalTitle.textContent = existing ? "Edit Console Profile" : "Add Console Profile";
  els.profileIdInput.value = existing ? existing.id : "";
  els.profileNicknameInput.value = existing ? existing.nickname : "";
  els.chiakiProfileNameInput.value = existing ? (existing.chiakiProfileName || "") : "";
  els.consoleModelSelect.value = existing ? (existing.consoleModel || "PS5") : "PS5";
  els.fullscreenOverrideSelect.value =
    existing && typeof existing.fullscreenOverride === "boolean"
      ? String(existing.fullscreenOverride)
      : "inherit";
  els.targetMonitorOverrideSelect.value = existing?.targetMonitorOverride || "";
  els.profileNotesInput.value = existing ? (existing.notes || "") : "";
  els.profileCoverFileInput.value = existing ? (existing.coverFileName || "") : "";

  state.editingCoverUrl = existing?.hasCustomCover ? existing.coverUrl : null;
  setAccentSwatch(existing ? (existing.accentTheme || "cobalt") : "cobalt");
  updateModalCoverPreview();
  updateModalCliPreview();
  renderModalQuickFillChips();

  els.deleteProfileBtn.classList.toggle("hidden", !existing);
  els.profileModal.classList.remove("hidden");
  setTimeout(() => els.profileNicknameInput.focus(), 30);
}

function closeProfileModal() {
  els.profileModal.classList.add("hidden");
}

function renderModalQuickFillChips() {
  if (!state.discoveredProfiles || state.discoveredProfiles.length === 0) {
    els.modalDiscoveredQuickFill.classList.add("hidden");
    els.modalDiscoveredQuickFill.innerHTML = "";
    return;
  }

  els.modalDiscoveredQuickFill.classList.remove("hidden");
  els.modalDiscoveredQuickFill.innerHTML = "";

  for (const d of state.discoveredProfiles) {
    const chip = document.createElement("button");
    chip.type = "button";
    chip.className = "quick-chip";
    chip.textContent = d.chiakiProfileName
      ? `Use "${d.chiakiProfileName}"`
      : `Use Default Profile${d.consoleNickname ? ` (${d.consoleNickname})` : ""}`;
    chip.addEventListener("click", () => {
      els.chiakiProfileNameInput.value = d.chiakiProfileName || "";
      if (!els.profileNicknameInput.value.trim() && d.consoleNickname) {
        els.profileNicknameInput.value = d.consoleNickname;
      }
      if (d.consoleModel) {
        els.consoleModelSelect.value = d.consoleModel;
      }
      updateModalCoverPreview();
      updateModalCliPreview();
    });
    els.modalDiscoveredQuickFill.appendChild(chip);
  }
}

function setAccentSwatch(theme) {
  state.selectedAccentTheme = theme || "cobalt";
  for (const btn of els.themeSwatches.querySelectorAll(".swatch")) {
    btn.classList.toggle("active", btn.dataset.theme === state.selectedAccentTheme);
  }
  els.coverPreviewBox.dataset.theme = state.selectedAccentTheme;
}

function updateModalCoverPreview() {
  els.previewModelBadge.textContent = els.consoleModelSelect.value || "PS5";
  if (state.editingCoverUrl) {
    els.coverPreviewImg.src = state.editingCoverUrl;
    els.coverPreviewImg.classList.remove("hidden");
    els.coverPreviewPlaceholder.classList.add("hidden");
    els.clearCoverBtn.classList.remove("hidden");
  } else {
    els.coverPreviewImg.removeAttribute("src");
    els.coverPreviewImg.classList.add("hidden");
    els.coverPreviewPlaceholder.classList.remove("hidden");
    els.clearCoverBtn.classList.add("hidden");
  }
}

function updateModalCliPreview() {
  const args = [];
  const pName = els.chiakiProfileNameInput.value.trim();
  if (pName) {
    args.push("--profile", /\s/.test(pName) ? `"${pName}"` : pName);
  }

  const fsChoice = els.fullscreenOverrideSelect.value;
  const effectiveFs = fsChoice === "inherit"
    ? state.config.preferences?.fullscreen !== false
    : fsChoice === "true";

  if (effectiveFs) {
    args.push("--fullscreen");
  }
  if (state.config.preferences?.exitChiakiOnStreamEnd !== false) {
    args.push("--exit-app-on-stream-exit");
  }

  els.liveCliPreview.textContent = `chiaki.exe ${args.join(" ")}`.trim();
}

function openSettingsDrawer() {
  renderSettingsFields();
  els.settingsBackdrop.classList.remove("hidden");
  setTimeout(() => navigatorController.focusFirstInScope(), 30);
}

function closeSettingsDrawer() {
  els.settingsBackdrop.classList.add("hidden");
}

function applyMaximizedWindowUi(isMaximized) {
  state.windowMaximized = Boolean(isMaximized);
  if (!els.winMaxBtn) return;
  const maxIcon = els.winMaxBtn.querySelector(".icon-maximize");
  const restoreIcon = els.winMaxBtn.querySelector(".icon-restore");
  maxIcon?.classList.toggle("hidden", state.windowMaximized);
  restoreIcon?.classList.toggle("hidden", !state.windowMaximized);
  els.winMaxBtn.title = state.windowMaximized ? "Restore" : "Maximize";
  els.winMaxBtn.setAttribute("aria-label", state.windowMaximized ? "Restore" : "Maximize");
}

function computeEdgeResizeHitTest(clientX, clientY, targetEl = null) {
  if (state.windowMaximized) return 0;
  if (targetEl && typeof targetEl.closest === "function" && targetEl.closest(".window-controls")) {
    return 0;
  }
  const edge = 7;
  const corner = 12;
  const w = window.innerWidth;
  const h = window.innerHeight;

  if (clientY <= corner && clientX <= corner) return 13;            // HTTOPLEFT
  if (clientY <= corner && clientX >= w - corner) return 14;        // HTTOPRIGHT
  if (clientY >= h - corner && clientX <= corner) return 16;        // HTBOTTOMLEFT
  if (clientY >= h - corner && clientX >= w - corner) return 17;    // HTBOTTOMRIGHT

  if (clientX <= edge) return 10;                                   // HTLEFT
  if (clientX >= w - edge) return 11;                               // HTRIGHT
  if (clientY <= 6) return 12;                                      // HTTOP
  if (clientY >= h - edge) return 15;                               // HTBOTTOM
  return 0;
}

function bindWindowChromeEvents() {
  els.winMinBtn?.addEventListener("click", () => {
    invokeHost("windowMinimize").catch(() => {});
  });

  els.winMaxBtn?.addEventListener("click", async () => {
    try {
      const res = await invokeHost("windowToggleMaximize");
      applyMaximizedWindowUi(res?.isMaximized);
    } catch {
      // Ignore transient host teardown.
    }
  });

  els.winCloseBtn?.addEventListener("click", () => {
    invokeHost("windowClose").catch(() => {});
  });

  // Dragging empty titlebar chrome moves the native OS window (supporting Aero Snap!)
  els.appTitlebar?.addEventListener("mousedown", (e) => {
    if (e.button !== 0) return;
    if (computeEdgeResizeHitTest(e.clientX, e.clientY, e.target) !== 0) return;
    if (e.target.closest("button, select, input, a, .status-pill, .window-controls")) return;
    if (e.detail === 2) {
      invokeHost("windowToggleMaximize")
        .then((res) => applyMaximizedWindowUi(res?.isMaximized))
        .catch(() => {});
      return;
    }
    invokeHost("windowDrag").catch(() => {});
  });

  // 8-edge/corner resize zones when window is in normal state
  window.addEventListener("mousemove", (e) => {
    const ht = computeEdgeResizeHitTest(e.clientX, e.clientY, e.target);
    const cursorMap = {
      10: "ew-resize",
      11: "ew-resize",
      12: "ns-resize",
      15: "ns-resize",
      13: "nwse-resize",
      17: "nwse-resize",
      14: "nesw-resize",
      16: "nesw-resize"
    };
    document.body.style.cursor = cursorMap[ht] || "";
  });

  window.addEventListener("mousedown", (e) => {
    if (e.button !== 0) return;
    const ht = computeEdgeResizeHitTest(e.clientX, e.clientY, e.target);
    if (ht !== 0) {
      e.preventDefault();
      invokeHost("windowResize", { hitTest: ht }).catch(() => {});
    }
  }, true);

  onHostEvent("windowStateChanged", (payload) => {
    applyMaximizedWindowUi(payload?.isMaximized);
  });

  invokeHost("windowGetState")
    .then((res) => applyMaximizedWindowUi(res?.isMaximized))
    .catch(() => {});
}

function bindUiEvents() {
  bindWindowChromeEvents();

  els.psnStatusBtn.addEventListener("click", openPsnModal);
  els.syncPsnShelfBtn.addEventListener("click", openPsnModal);
  els.connectPsnCalloutBtn.addEventListener("click", openPsnModal);

  els.chiakiStatusBtn.addEventListener("click", () => {
    if (state.detection.isInstalled) {
      openSettingsDrawer();
    } else {
      openOnboardingModal();
    }
  });

  els.addProfileBtn.addEventListener("click", () => openProfileModal());
  els.emptyAddProfileBtn.addEventListener("click", () => openProfileModal());
  els.emptyOpenChiakiBtn.addEventListener("click", () => openChiakiSetup(""));
  els.openSettingsBtn.addEventListener("click", () => openSettingsDrawer());

  els.dismissBannerBtn.addEventListener("click", () => {
    els.sessionBanner.classList.add("hidden");
  });

  // Games Shelf & Row Virtualizer Events
  els.expandLibraryBtn.addEventListener("click", () => toggleLibraryExpanded());

  els.prevGameRowBtn.addEventListener("click", () => scrollToGameRow(state.activeGameRow - 1, true));
  els.nextGameRowBtn.addEventListener("click", () => scrollToGameRow(state.activeGameRow + 1, true));

  let scrollTicking = false;
  els.gamesViewport.addEventListener("scroll", () => {
    if (!state.libraryExpanded || scrollTicking) return;
    if (performance.now() < state.programmaticRowScrollUntil) return;
    scrollTicking = true;
    requestAnimationFrame(() => {
      scrollTicking = false;
      const computedRow = Math.round(els.gamesViewport.scrollTop / ROW_PITCH_PX);
      if (computedRow !== state.activeGameRow) {
        syncVirtualizedRowAssets(computedRow);
      }
    });
  });

  window.addEventListener("resize", () => {
    const newCols = measureGridColumns();
    if (newCols !== state.colsPerRow) {
      renderGamesSection();
    }
  });

  els.gamesTargetConsoleSelect.addEventListener("change", () => {
    state.selectedGameTargetProfileId = els.gamesTargetConsoleSelect.value;
    renderGamesSection();
  });

  const showManualBar = () => {
    els.manualGameForm.classList.remove("hidden");
    els.manualGameNameInput.focus();
  };
  els.toggleManualGameBarBtn.addEventListener("click", showManualBar);
  els.manualPinCalloutBtn.addEventListener("click", showManualBar);
  els.cancelManualGameBtn.addEventListener("click", () => {
    els.manualGameForm.classList.add("hidden");
  });

  els.manualGameForm.addEventListener("submit", async (e) => {
    e.preventDefault();
    const title = els.manualGameNameInput.value.trim();
    if (!title) return;
    try {
      const fresh = await invokeHost("addManualGame", {
        name: title,
        platform: els.manualGamePlatformSelect.value
      });
      els.manualGameNameInput.value = "";
      els.manualGameForm.classList.add("hidden");
      applyHostState(fresh);
      showToast(`Pinned "${title}" for quick autolaunch.`);
    } catch (err) {
      showToast(err.message, true);
    }
  });

  // PSN Modal Events
  els.closePsnModalBtn.addEventListener("click", () => {
    if (!state.psnBusy) closePsnModal();
  });

  els.openPsnLoginBtn.addEventListener("click", async () => {
    try {
      await invokeHost("openPsnLoginPage");
    } catch (err) {
      showToast(err.message, true);
    }
  });

  els.openPsnCookieBtn.addEventListener("click", async () => {
    try {
      await invokeHost("openPsnSsoCookiePage");
    } catch (err) {
      showToast(err.message, true);
    }
  });

  els.connectPsnSubmitBtn.addEventListener("click", async () => {
    const raw = els.npssoInput.value.trim();
    if (!raw || state.psnBusy) return;
    state.psnBusy = true;
    els.connectPsnSubmitBtn.disabled = true;
    els.connectPsnSubmitBtn.textContent = "Connecting & Caching Art...";

    try {
      const fresh = await invokeHost("connectPsn", { npsso: raw });
      els.npssoInput.value = "";
      applyHostState(fresh);
      closePsnModal();
      showToast(`Synced ${fresh.psnStatus?.cachedGameCount || 0} PSN games to local cache!`);
    } catch (err) {
      showToast(err.message, true);
    } finally {
      state.psnBusy = false;
      els.connectPsnSubmitBtn.disabled = false;
      els.connectPsnSubmitBtn.textContent = "Connect & Sync Library";
    }
  });

  els.refreshPsnNowBtn.addEventListener("click", async () => {
    if (state.psnBusy) return;
    state.psnBusy = true;
    els.refreshPsnNowBtn.disabled = true;
    try {
      const fresh = await invokeHost("syncPsnGames");
      applyHostState(fresh);
      showToast("PSN game library refreshed.");
    } catch (err) {
      showToast(err.message, true);
    } finally {
      state.psnBusy = false;
      els.refreshPsnNowBtn.disabled = false;
    }
  });

  els.disconnectPsnBtn.addEventListener("click", async () => {
    try {
      const fresh = await invokeHost("disconnectPsn");
      applyHostState(fresh);
      showToast("Disconnected PlayStation Network account.");
    } catch (err) {
      showToast(err.message, true);
    }
  });

  // Onboarding Modal Events
  els.closeOnboardingBtn.addEventListener("click", () => {
    if (!state.wingetInstalling) closeOnboardingModal();
  });

  els.openReleasesBtn.addEventListener("click", async () => {
    try {
      await invokeHost("openOfficialReleases");
      showToast("Opened official chiaki-ng GitHub Releases in your browser.");
    } catch (err) {
      showToast(err.message, true);
    }
  });

  els.recheckInstallBtn.addEventListener("click", () => handleRecheckChiaki(true));

  els.runWingetBtn.addEventListener("click", async () => {
    if (state.wingetInstalling) return;
    state.wingetInstalling = true;
    renderOnboardingState();
    els.wingetProgressBox.classList.remove("hidden");
    els.wingetProgressFill.classList.add("indeterminate");
    els.wingetProgressText.textContent = "Starting winget install --id=StreetPea.chiaki-ng -e ...";

    try {
      const res = await invokeHost("installViaWinget");
      state.wingetInstalling = false;
      applyHostState(res.state);

      if (res.success && res.state?.detection?.isInstalled) {
        els.wingetProgressFill.classList.remove("indeterminate");
        els.wingetProgressFill.style.width = "100%";
        closeOnboardingModal();
        showToast("chiaki-ng installed and verified!");
      } else {
        showToast(res.summary || "winget completed, but chiaki-ng was not detected yet.", !res.success);
      }
    } catch (err) {
      state.wingetInstalling = false;
      renderOnboardingState();
      showToast(err.message, true);
    }
  });

  els.onboardingBrowseExeBtn.addEventListener("click", async () => {
    try {
      const res = await invokeHost("browseChiakiExecutable");
      if (res.selected) {
        applyHostState(res.state);
        if (res.state?.detection?.isInstalled) {
          closeOnboardingModal();
          showToast(`Linked chiaki-ng at ${res.path}`);
        }
      }
    } catch (err) {
      showToast(err.message, true);
    }
  });

  // Profile Modal Events
  els.closeProfileModalBtn.addEventListener("click", closeProfileModal);
  els.cancelProfileModalBtn.addEventListener("click", closeProfileModal);

  els.chiakiProfileNameInput.addEventListener("input", updateModalCliPreview);
  els.fullscreenOverrideSelect.addEventListener("change", updateModalCliPreview);
  els.consoleModelSelect.addEventListener("change", updateModalCoverPreview);

  for (const btn of els.themeSwatches.querySelectorAll(".swatch")) {
    btn.addEventListener("click", () => setAccentSwatch(btn.dataset.theme));
  }

  els.pickCoverBtn.addEventListener("click", async () => {
    try {
      const res = await invokeHost("pickCoverImage", {
        profileId: els.profileIdInput.value || null
      });
      if (res.selected) {
        els.profileCoverFileInput.value = res.fileName;
        state.editingCoverUrl = res.coverUrl;
        updateModalCoverPreview();
        if (res.state) {
          applyHostState(res.state);
        }
      }
    } catch (err) {
      showToast(err.message, true);
    }
  });

  els.clearCoverBtn.addEventListener("click", async () => {
    const id = els.profileIdInput.value;
    els.profileCoverFileInput.value = "";
    state.editingCoverUrl = null;
    updateModalCoverPreview();
    if (id) {
      try {
        const fresh = await invokeHost("clearCoverImage", { profileId: id });
        applyHostState(fresh);
      } catch (err) {
        showToast(err.message, true);
      }
    }
  });

  els.openInChiakiModalBtn.addEventListener("click", () => {
    openChiakiSetup(els.chiakiProfileNameInput.value.trim());
  });

  els.deleteProfileBtn.addEventListener("click", async () => {
    const id = els.profileIdInput.value;
    if (!id) return;
    try {
      const res = await invokeHost("deleteProfile", { id });
      applyHostState(res.state);
      closeProfileModal();
      showToast("Console profile removed.");
    } catch (err) {
      showToast(err.message, true);
    }
  });

  els.profileForm.addEventListener("submit", async (e) => {
    e.preventDefault();
    const fsVal = els.fullscreenOverrideSelect.value;
    const fullscreenOverride = fsVal === "inherit" ? null : fsVal === "true";

    try {
      const res = await invokeHost("saveProfile", {
        id: els.profileIdInput.value || null,
        nickname: els.profileNicknameInput.value.trim(),
        chiakiProfileName: els.chiakiProfileNameInput.value.trim(),
        consoleModel: els.consoleModelSelect.value,
        accentTheme: state.selectedAccentTheme,
        coverFileName: els.profileCoverFileInput.value || "",
        fullscreenOverride,
        targetMonitorOverride: els.targetMonitorOverrideSelect.value || null,
        notes: els.profileNotesInput.value.trim()
      });
      applyHostState(res.state);
      closeProfileModal();
      showToast("Console profile saved.");
    } catch (err) {
      showToast(err.message, true);
    }
  });

  // Settings Drawer Events
  els.closeSettingsBtn.addEventListener("click", closeSettingsDrawer);
  els.settingsBackdrop.addEventListener("click", (e) => {
    if (e.target === els.settingsBackdrop) closeSettingsDrawer();
  });

  els.browseExeSettingsBtn.addEventListener("click", async () => {
    try {
      const res = await invokeHost("browseChiakiExecutable");
      if (res.selected) {
        applyHostState(res.state);
        showToast("Updated chiaki-ng executable path.");
      }
    } catch (err) {
      showToast(err.message, true);
    }
  });

  els.clearExeOverrideBtn.addEventListener("click", async () => {
    els.exeOverrideInput.value = "";
    await saveSettingsPreferences();
  });

  els.recheckSettingsBtn.addEventListener("click", () => handleRecheckChiaki(true));

  els.openOnboardingFromSettingsBtn.addEventListener("click", () => {
    closeSettingsDrawer();
    openOnboardingModal();
  });

  els.openConfigFolderBtn.addEventListener("click", async () => {
    try {
      await invokeHost("openConfigFolder");
    } catch (err) {
      showToast(err.message, true);
    }
  });

  els.createShortcutsBtn?.addEventListener("click", async () => {
    try {
      const res = await invokeHost("createShortcuts");
      const count = res?.paths?.length || 0;
      showToast(`Updated ${count} shortcut(s) on Desktop & Start Menu.`);
    } catch (err) {
      showToast(err.message, true);
    }
  });

  els.saveSettingsBtn.addEventListener("click", async () => {
    await saveSettingsPreferences();
    closeSettingsDrawer();
  });

  onHostEvent("wingetProgress", (progress) => {
    if (!progress) return;
    els.wingetProgressBox.classList.remove("hidden");
    els.wingetProgressText.textContent = progress.message || "Installing...";
  });

  onHostEvent("stateUpdated", (freshState) => {
    if (freshState) {
      applyHostState(freshState);
    }
  });
}

async function saveSettingsPreferences() {
  try {
    const fresh = await invokeHost("savePreferences", {
      onStreamExit: els.onStreamExitSelect.value,
      targetMonitor: els.targetMonitorSelect.value || "kychi",
      fullscreen: els.prefFullscreenToggle.checked,
      enableOcrGameAutoLaunch: els.prefOcrAutoLaunchToggle.checked,
      exitChiakiOnStreamEnd: els.prefExitOnStreamEndToggle.checked,
      chiakiExecutablePath: els.exeOverrideInput.value.trim() || null
    });
    applyHostState(fresh);
    showToast("Settings saved.");
  } catch (err) {
    showToast(err.message, true);
  }
}

async function init() {
  bindUiEvents();
  navigatorController.start();

  try {
    const initial = await invokeHost("getBootstrapState");
    applyHostState(initial);
  } catch (err) {
    console.warn("Bootstrap warning:", err);
    renderAll();
  }
}

init();
