/**
 * Spatial 2D Keyboard & HTML5 Gamepad Navigation Controller for KyChi.
 * Supports DualSense / DualShock / Xbox XInput controllers and Arrow/Keyboard shortcuts.
 */

export class SpatialNavigator {
  constructor({ getActiveScope, onActionShortcut, onGamepadStatusChange, tryCustomMove, isElementEligible }) {
    this.getActiveScope = getActiveScope;
    this.onActionShortcut = onActionShortcut;
    this.onGamepadStatusChange = onGamepadStatusChange;
    this.tryCustomMove = tryCustomMove;
    this.isElementEligible = isElementEligible;

    this.rafId = null;
    this.lastMoveTime = 0;
    this.prevButtons = new Map();
    this.connectedPadName = null;

    this._handleKeyDown = this._handleKeyDown.bind(this);
    this._pollGamepads = this._pollGamepads.bind(this);
  }

  start() {
    window.addEventListener("keydown", this._handleKeyDown);
    window.addEventListener("gamepadconnected", (e) => this._updatePadPresence(e.gamepad));
    window.addEventListener("gamepaddisconnected", () => this._refreshConnectedPads());
    this._refreshConnectedPads();
    this.rafId = requestAnimationFrame(this._pollGamepads);
  }

  stop() {
    window.removeEventListener("keydown", this._handleKeyDown);
    if (this.rafId) {
      cancelAnimationFrame(this.rafId);
      this.rafId = null;
    }
  }

  focusFirstInScope() {
    const candidates = this._getFocusableElements();
    if (candidates.length > 0) {
      const playBtn = candidates.find((el) => el.classList.contains("btn-play"));
      (playBtn || candidates[0]).focus();
    }
  }

  _getFocusableElements() {
    const scope = this.getActiveScope();
    let root = document;
    if (scope === "onboarding") {
      root = document.getElementById("onboardingModal");
    } else if (scope === "profile-modal") {
      root = document.getElementById("profileModal");
    } else if (scope === "psn-modal") {
      root = document.getElementById("psnModal");
    } else if (scope === "settings") {
      root = document.getElementById("settingsBackdrop");
    }

    if (!root) return [];

    const selector = 'button:not(:disabled), input:not([type="hidden"]):not(:disabled), select:not(:disabled), [tabindex="0"]';
    return Array.from(root.querySelectorAll(selector)).filter((el) => {
      if (el.dataset.noSpatial === "true") return false;
      if (el.closest(".hidden")) return false;
      if (typeof this.isElementEligible === "function" && !this.isElementEligible(el, scope)) {
        return false;
      }
      const rect = el.getBoundingClientRect();
      return rect.width > 0 && rect.height > 0;
    });
  }

  _moveFocus(direction) {
    const current = document.activeElement;

    // Allow deterministic grid/row handlers (e.g. row-virtualized Expanded Library) to step cleanly first
    if (current && current !== document.body && typeof this.tryCustomMove === "function") {
      if (this.tryCustomMove(current, direction)) {
        return;
      }
    }

    const elements = this._getFocusableElements();
    if (elements.length === 0) return;

    if (!current || current === document.body || !elements.includes(current)) {
      this.focusFirstInScope();
      return;
    }

    const curRect = current.getBoundingClientRect();
    const curCenter = {
      x: curRect.left + curRect.width / 2,
      y: curRect.top + curRect.height / 2
    };

    let bestCandidate = null;
    let bestScore = Infinity;

    for (const el of elements) {
      if (el === current) continue;
      const r = el.getBoundingClientRect();
      const center = {
        x: r.left + r.width / 2,
        y: r.top + r.height / 2
      };

      const dx = center.x - curCenter.x;
      const dy = center.y - curCenter.y;

      let primary = 0;
      let secondary = 0;

      if (direction === "right" && dx > 6) {
        primary = dx;
        secondary = Math.abs(dy);
      } else if (direction === "left" && dx < -6) {
        primary = -dx;
        secondary = Math.abs(dy);
      } else if (direction === "down" && dy > 6) {
        primary = dy;
        secondary = Math.abs(dx);
      } else if (direction === "up" && dy < -6) {
        primary = -dy;
        secondary = Math.abs(dx);
      } else {
        continue;
      }

      const score = primary + secondary * 2.35;
      if (score < bestScore) {
        bestScore = score;
        bestCandidate = el;
      }
    }

    if (bestCandidate) {
      bestCandidate.focus();
      bestCandidate.scrollIntoView({ block: "nearest", behavior: "auto" });
    }
  }

  _handleKeyDown(e) {
    const tag = document.activeElement?.tagName;
    const isTypingInput = tag === "INPUT" && document.activeElement?.type === "text";
    const isSelect = tag === "SELECT";

    if (e.key === "Escape") {
      e.preventDefault();
      this.onActionShortcut("back");
      return;
    }

    if (isTypingInput) {
      return;
    }

    if (!isSelect) {
      if (e.key === "ArrowRight") { e.preventDefault(); this._moveFocus("right"); return; }
      if (e.key === "ArrowLeft") { e.preventDefault(); this._moveFocus("left"); return; }
      if (e.key === "ArrowDown") { e.preventDefault(); this._moveFocus("down"); return; }
      if (e.key === "ArrowUp") { e.preventDefault(); this._moveFocus("up"); return; }
    }

    if (this.getActiveScope() === "main" && !e.ctrlKey && !e.altKey && !e.metaKey) {
      const k = e.key.toLowerCase();
      if (k === "n") {
        e.preventDefault();
        this.onActionShortcut("newProfile");
      } else if (k === "s") {
        e.preventDefault();
        this.onActionShortcut("toggleSettings");
      } else if (k === "e") {
        e.preventDefault();
        this.onActionShortcut("editFocusedCard");
      } else if (k === "r") {
        e.preventDefault();
        this.onActionShortcut("recheck");
      }
    }
  }

  _updatePadPresence(pad) {
    if (!pad) return;
    const shortName = pad.id.includes("DualSense")
      ? "DualSense"
      : pad.id.includes("Wireless Controller")
        ? "PlayStation Controller"
        : pad.id.includes("Xbox")
          ? "Xbox Controller"
          : "Controller";

    if (this.connectedPadName !== shortName) {
      this.connectedPadName = shortName;
      this.onGamepadStatusChange?.(true, shortName);
    }
  }

  _refreshConnectedPads() {
    const pads = navigator.getGamepads ? Array.from(navigator.getGamepads()).filter(Boolean) : [];
    if (pads.length === 0) {
      if (this.connectedPadName !== null) {
        this.connectedPadName = null;
        this.onGamepadStatusChange?.(false, null);
      }
    } else {
      this._updatePadPresence(pads[0]);
    }
  }

  _pollGamepads(timestamp) {
    if (document.visibilityState === "visible" && navigator.getGamepads) {
      const pads = navigator.getGamepads();
      for (const pad of pads) {
        if (!pad || !pad.connected) continue;
        this._updatePadPresence(pad);

        const deadzone = 0.55;
        const axisX = pad.axes[0] || 0;
        const axisY = pad.axes[1] || 0;

        let dir = null;
        if (pad.buttons[12]?.pressed || axisY < -deadzone) dir = "up";
        else if (pad.buttons[13]?.pressed || axisY > deadzone) dir = "down";
        else if (pad.buttons[14]?.pressed || axisX < -deadzone) dir = "left";
        else if (pad.buttons[15]?.pressed || axisX > deadzone) dir = "right";

        if (dir && timestamp - this.lastMoveTime > 195) {
          this.lastMoveTime = timestamp;
          this._moveFocus(dir);
        }

        const prev = this.prevButtons.get(pad.index) || [];
        const justPressed = (idx) => Boolean(pad.buttons[idx]?.pressed && !prev[idx]);

        if (justPressed(0)) {
          const active = document.activeElement;
          if (active && active !== document.body && typeof active.click === "function") {
            active.click();
          } else {
            this.focusFirstInScope();
          }
        } else if (justPressed(1)) {
          this.onActionShortcut("back");
        } else if (justPressed(2) && this.getActiveScope() === "main") {
          this.onActionShortcut("newProfile");
        } else if (justPressed(3) && this.getActiveScope() === "main") {
          this.onActionShortcut("editFocusedCard");
        } else if (justPressed(9)) {
          this.onActionShortcut("toggleSettings");
        }

        this.prevButtons.set(
          pad.index,
          pad.buttons.map((b) => Boolean(b?.pressed))
        );
      }
    }

    this.rafId = requestAnimationFrame(this._pollGamepads);
  }
}
