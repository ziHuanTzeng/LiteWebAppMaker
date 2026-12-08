using System.Text.Json;

namespace LiteWebApp.Runner.Host;

/// <summary>
/// Generates the privileged Closed Shadow DOM overlay script injected via
/// CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync.
/// 100% Trusted-Types safe (never touches innerHTML; compatible with YouTube / Google Docs / Gmail).
/// Provides:
/// - Translucent frosted-glass custom right-click menu with smooth fade-in / fade-out
/// - Left-edge touch-swipe &amp; configurable mouse-dwell slide-out translucent drawer (maximized/fullscreen only)
/// - Session browsing history list, overscroll swipe-nav lock &amp; quick controls synchronized with C# host
/// </summary>
internal static class OverlayScript
{
    public static string Build(string ipcToken, string appName)
    {
        var tokenLiteral = JsonSerializer.Serialize(ipcToken);
        var appNameLiteral = JsonSerializer.Serialize(appName);

        return $$"""
(() => {
  if (window.top !== window) return;
  if (window.__liteWebAppOverlayInstalled) return;
  window.__liteWebAppOverlayInstalled = true;

  const IPC_TOKEN = {{tokenLiteral}};
  const APP_NAME = {{appNameLiteral}};

  let state = {
    isFullscreen: false,
    isMobileMode: false,
    isEdgeMenuAllowed: false,
    disableSwipeNavigation: true,
    zoomPercent: 100,
    canGoBack: false,
    canGoForward: false,
    pageUrl: location.href,
    options: {
      showNavigation: true,
      showCopyPaste: true,
      showLinkActions: true,
      showCopyPageUrl: true,
      showFullscreen: true,
      showMobileMode: true,
      showZoom: true,
      enableEdgeSwipeMenu: true,
      edgeHoverDelayMs: 500
    },
    history: []
  };

  let lastCtxPos = { x: 0, y: 0, time: 0 };
  let ctxMenuOpen = false;
  let ctxCloseTimer = null;
  let drawerOpen = false;
  let drawerCloseTimer = null;
  let hoverOpenTimer = null;
  let hoverCloseTimer = null;
  let toastTimer = null;
  let touchSwipe = null;
  let drawerTouchClose = null;

  let hostEl = null;
  let shadow = null;
  let ctxMenuEl = null;
  let drawerBackdropEl = null;
  let drawerEl = null;
  let edgeHintEl = null;
  let toastEl = null;

  function postAction(action, extra) {
    try {
      window.chrome.webview.postMessage(Object.assign({ token: IPC_TOKEN, action }, extra || {}));
    } catch (_) {}
  }

  function applyOverscrollLock() {
    try {
      const val = state.disableSwipeNavigation ? 'none' : '';
      if (document.documentElement) {
        document.documentElement.style.overscrollBehaviorX = val;
      }
      if (document.body) {
        document.body.style.overscrollBehaviorX = val;
      }
    } catch (_) {}
  }

  function ensureMounted() {
    const targetParent = document.fullscreenElement || document.documentElement;
    if (!targetParent) return false;

    if (!hostEl) {
      hostEl = document.createElement('div');
      hostEl.setAttribute('data-litewebapp-ui', '1');
      hostEl.style.cssText = 'position:fixed;inset:0;pointer-events:none;z-index:2147483647;';
      shadow = hostEl.attachShadow({ mode: 'closed' });

      const style = document.createElement('style');
      style.textContent = `
        :host {
          all: initial;
          font-family: "Segoe UI Variable Text", "Segoe UI", "Microsoft JhengHei UI", system-ui, sans-serif;
          --bg: rgba(26, 27, 33, 0.78);
          --bg-strong: rgba(22, 23, 29, 0.86);
          --card: rgba(255, 255, 255, 0.07);
          --card-hover: rgba(255, 255, 255, 0.14);
          --border: rgba(255, 255, 255, 0.14);
          --text: #f5f6fa;
          --text-muted: rgba(235, 238, 248, 0.68);
          --accent: #4cc2ff;
          --accent-bg: rgba(76, 194, 255, 0.20);
          --shadow: 0 12px 36px rgba(0, 0, 0, 0.42);
        }
        @media (prefers-color-scheme: light) {
          :host {
            --bg: rgba(248, 249, 252, 0.80);
            --bg-strong: rgba(246, 248, 252, 0.88);
            --card: rgba(0, 0, 0, 0.045);
            --card-hover: rgba(0, 0, 0, 0.095);
            --border: rgba(0, 0, 0, 0.11);
            --text: #16181d;
            --text-muted: rgba(22, 24, 29, 0.62);
            --accent: #0067c0;
            --accent-bg: rgba(0, 103, 192, 0.14);
            --shadow: 0 12px 32px rgba(0, 0, 0, 0.18);
          }
        }
        * { box-sizing: border-box; user-select: none; -webkit-user-select: none; }

        /* Translucent Context Menu with Smooth Fade-In / Fade-Out */
        .ctx-menu {
          position: fixed;
          min-width: 236px;
          max-width: 290px;
          padding: 6px;
          border-radius: 12px;
          background: var(--bg);
          backdrop-filter: blur(12px) saturate(140%);
          -webkit-backdrop-filter: blur(12px) saturate(140%);
          border: 1px solid var(--border);
          box-shadow: var(--shadow);
          color: var(--text);
          display: none;
          flex-direction: column;
          gap: 2px;
          pointer-events: none;
          opacity: 0;
          transform: scale(0.95);
          transform-origin: top left;
          transition: opacity 0.16s cubic-bezier(0.2, 0, 0, 1), transform 0.16s cubic-bezier(0.2, 0, 0, 1);
          will-change: opacity, transform;
          font-size: 13px;
        }
        .ctx-menu.visible {
          display: flex;
        }
        .ctx-menu.open {
          pointer-events: auto;
          opacity: 1;
          transform: scale(1);
        }

        .nav-row {
          display: grid;
          grid-template-columns: repeat(3, 1fr);
          gap: 4px;
          margin-bottom: 2px;
        }
        .nav-row.four {
          grid-template-columns: repeat(4, 1fr);
        }
        .nav-btn {
          border: none;
          background: var(--card);
          color: var(--text);
          border-radius: 8px;
          height: 32px;
          font-size: 12.5px;
          font-family: inherit;
          cursor: pointer;
          display: flex;
          align-items: center;
          justify-content: center;
          gap: 4px;
          transition: background 0.12s ease;
        }
        .nav-btn:hover:not(:disabled) { background: var(--card-hover); }
        .nav-btn:disabled { opacity: 0.36; cursor: default; }

        .sep {
          height: 1px;
          background: var(--border);
          margin: 4px 6px;
        }

        .menu-item {
          width: 100%;
          border: none;
          background: transparent;
          color: var(--text);
          border-radius: 8px;
          padding: 7px 10px;
          font-size: 13px;
          font-family: inherit;
          cursor: pointer;
          display: flex;
          align-items: center;
          justify-content: space-between;
          gap: 10px;
          text-align: left;
          transition: background 0.1s ease;
        }
        .menu-item:hover { background: var(--card-hover); }
        .menu-item .left {
          display: flex;
          align-items: center;
          gap: 8px;
          min-width: 0;
        }
        .menu-item .label {
          overflow: hidden;
          text-overflow: ellipsis;
          white-space: nowrap;
        }
        .badge {
          font-size: 11px;
          padding: 2px 7px;
          border-radius: 999px;
          background: var(--card);
          color: var(--text-muted);
          flex-shrink: 0;
        }
        .badge.active {
          background: var(--accent-bg);
          color: var(--accent);
          font-weight: 600;
        }

        .zoom-block {
          padding: 6px 8px;
          border-radius: 8px;
          background: var(--card);
          display: flex;
          flex-direction: column;
          gap: 6px;
          margin-top: 2px;
        }
        .zoom-top {
          display: flex;
          align-items: center;
          justify-content: space-between;
          gap: 6px;
        }
        .zoom-title {
          font-size: 12px;
          color: var(--text-muted);
        }
        .zoom-controls {
          display: flex;
          align-items: center;
          gap: 4px;
        }
        .zoom-btn {
          border: none;
          background: var(--card-hover);
          color: var(--text);
          border-radius: 6px;
          min-width: 28px;
          height: 24px;
          padding: 0 7px;
          font-size: 12px;
          font-family: inherit;
          cursor: pointer;
        }
        .zoom-btn:hover { background: var(--accent-bg); color: var(--accent); }
        .zoom-presets {
          display: grid;
          grid-template-columns: repeat(5, 1fr);
          gap: 4px;
        }
        .zoom-pill {
          border: none;
          background: transparent;
          color: var(--text-muted);
          border-radius: 6px;
          height: 24px;
          font-size: 11.5px;
          font-family: inherit;
          cursor: pointer;
        }
        .zoom-pill:hover { background: var(--card-hover); color: var(--text); }
        .zoom-pill.active {
          background: var(--accent-bg);
          color: var(--accent);
          font-weight: 600;
        }

        /* Subtle left-edge dwell indicator */
        .edge-hint {
          position: fixed;
          left: 2px;
          top: 50%;
          transform: translateY(-50%) scaleY(0.5);
          width: 4px;
          height: 76px;
          border-radius: 999px;
          background: var(--accent);
          opacity: 0;
          pointer-events: none;
          transition: opacity 0.18s ease, transform 0.25s ease;
        }
        .edge-hint.visible {
          opacity: 0.78;
          transform: translateY(-50%) scaleY(1);
        }

        /* Left-edge Translucent Slide-out Drawer with Smooth Slide Animation */
        .drawer-backdrop {
          position: fixed;
          inset: 0;
          background: rgba(0, 0, 0, 0.22);
          opacity: 0;
          display: none;
          pointer-events: none;
          transition: opacity 0.24s ease;
        }
        .drawer-backdrop.visible {
          display: block;
        }
        .drawer-backdrop.open {
          pointer-events: auto;
          opacity: 1;
        }

        .drawer {
          position: fixed;
          top: 10px;
          bottom: 10px;
          left: 10px;
          width: 316px;
          max-width: calc(100vw - 24px);
          border-radius: 16px;
          background: var(--bg-strong);
          backdrop-filter: blur(14px) saturate(145%);
          -webkit-backdrop-filter: blur(14px) saturate(145%);
          border: 1px solid var(--border);
          box-shadow: var(--shadow);
          color: var(--text);
          display: none;
          flex-direction: column;
          pointer-events: none;
          opacity: 0.35;
          transform: translateX(-350px);
          transition: transform 0.28s cubic-bezier(0.16, 1, 0.3, 1), opacity 0.22s ease;
          will-change: transform, opacity;
          overflow: hidden;
        }
        .drawer.visible {
          display: flex;
        }
        .drawer.open {
          pointer-events: auto;
          opacity: 1;
          transform: translateX(0);
        }
        .drawer.dragging {
          transition: none;
          opacity: 1;
        }

        .drawer-header {
          padding: 14px 14px 10px;
          display: flex;
          align-items: center;
          justify-content: space-between;
          border-bottom: 1px solid var(--border);
          gap: 8px;
        }
        .drawer-title-wrap { min-width: 0; }
        .drawer-title {
          font-size: 14.5px;
          font-weight: 600;
          overflow: hidden;
          text-overflow: ellipsis;
          white-space: nowrap;
        }
        .drawer-subtitle {
          font-size: 11.5px;
          color: var(--text-muted);
          margin-top: 2px;
        }
        .close-btn {
          border: none;
          background: var(--card);
          color: var(--text);
          width: 28px;
          height: 28px;
          border-radius: 8px;
          cursor: pointer;
          font-size: 14px;
          flex-shrink: 0;
        }
        .close-btn:hover { background: var(--card-hover); }

        .drawer-body {
          padding: 12px 12px 14px;
          display: flex;
          flex-direction: column;
          gap: 10px;
          overflow-y: auto;
          flex: 1;
        }
        .section-label {
          font-size: 11.5px;
          font-weight: 600;
          color: var(--text-muted);
          padding: 0 4px;
          letter-spacing: 0.3px;
        }
        .drawer-actions {
          display: flex;
          flex-direction: column;
          gap: 3px;
        }
        .history-list {
          display: flex;
          flex-direction: column;
          gap: 4px;
        }
        .history-item {
          width: 100%;
          border: none;
          background: var(--card);
          color: var(--text);
          border-radius: 10px;
          padding: 8px 10px;
          cursor: pointer;
          text-align: left;
          font-family: inherit;
          display: flex;
          flex-direction: column;
          gap: 2px;
          border-left: 3px solid transparent;
          transition: background 0.12s ease;
        }
        .history-item:hover { background: var(--card-hover); }
        .history-item.current {
          border-left-color: var(--accent);
          background: var(--accent-bg);
        }
        .history-top {
          display: flex;
          align-items: center;
          justify-content: space-between;
          gap: 8px;
        }
        .history-title {
          font-size: 12.5px;
          font-weight: 500;
          overflow: hidden;
          text-overflow: ellipsis;
          white-space: nowrap;
        }
        .history-time {
          font-size: 10.5px;
          color: var(--text-muted);
          flex-shrink: 0;
        }
        .history-url {
          font-size: 11px;
          color: var(--text-muted);
          overflow: hidden;
          text-overflow: ellipsis;
          white-space: nowrap;
        }
        .empty-history {
          font-size: 12px;
          color: var(--text-muted);
          padding: 10px 6px;
        }

        /* Toast */
        .toast {
          position: fixed;
          left: 50%;
          bottom: 28px;
          transform: translateX(-50%) translateY(10px);
          padding: 8px 16px;
          border-radius: 999px;
          background: var(--bg-strong);
          backdrop-filter: blur(10px);
          -webkit-backdrop-filter: blur(10px);
          border: 1px solid var(--border);
          box-shadow: var(--shadow);
          color: var(--text);
          font-size: 12.5px;
          opacity: 0;
          pointer-events: none;
          transition: opacity 0.16s ease, transform 0.16s ease;
        }
        .toast.show {
          opacity: 1;
          transform: translateX(-50%) translateY(0);
        }
      `;

      ctxMenuEl = document.createElement('div');
      ctxMenuEl.className = 'ctx-menu';
      ctxMenuEl.addEventListener('mousedown', (e) => e.preventDefault());

      edgeHintEl = document.createElement('div');
      edgeHintEl.className = 'edge-hint';

      drawerBackdropEl = document.createElement('div');
      drawerBackdropEl.className = 'drawer-backdrop';
      drawerBackdropEl.addEventListener('click', () => closeDrawer());

      drawerEl = document.createElement('div');
      drawerEl.className = 'drawer';
      drawerEl.addEventListener('mouseenter', () => {
        if (hoverCloseTimer) { clearTimeout(hoverCloseTimer); hoverCloseTimer = null; }
      });
      drawerEl.addEventListener('mouseleave', () => {
        if (!drawerOpen) return;
        if (hoverCloseTimer) clearTimeout(hoverCloseTimer);
        hoverCloseTimer = setTimeout(() => closeDrawer(), 380);
      });
      drawerEl.addEventListener('touchstart', (e) => {
        if (!drawerOpen || e.touches.length !== 1) return;
        const t = e.touches[0];
        drawerTouchClose = { startX: t.clientX, startY: t.clientY, dx: 0 };
      }, { passive: true });
      drawerEl.addEventListener('touchmove', (e) => {
        if (!drawerTouchClose || e.touches.length !== 1) return;
        const t = e.touches[0];
        const dx = t.clientX - drawerTouchClose.startX;
        const dy = t.clientY - drawerTouchClose.startY;
        if (dx < -10 && Math.abs(dx) > Math.abs(dy) * 1.3) {
          drawerTouchClose.dx = dx;
          drawerEl.classList.add('dragging');
          drawerEl.style.transform = `translateX(${Math.max(-350, dx)}px)`;
        }
      }, { passive: true });
      drawerEl.addEventListener('touchend', () => {
        if (!drawerTouchClose) return;
        drawerEl.classList.remove('dragging');
        drawerEl.style.transform = '';
        if (drawerTouchClose.dx < -60) {
          closeDrawer();
        }
        drawerTouchClose = null;
      }, { passive: true });

      toastEl = document.createElement('div');
      toastEl.className = 'toast';

      shadow.appendChild(style);
      shadow.appendChild(edgeHintEl);
      shadow.appendChild(drawerBackdropEl);
      shadow.appendChild(drawerEl);
      shadow.appendChild(ctxMenuEl);
      shadow.appendChild(toastEl);
    }

    if (hostEl.parentNode !== targetParent) {
      targetParent.appendChild(hostEl);
    }
    return true;
  }

  function clearElement(el) {
    if (!el) return;
    // Trusted-Types safe clearing (never uses innerHTML, so YouTube/Google CSP never throws)
    if (typeof el.replaceChildren === 'function') {
      el.replaceChildren();
    } else {
      while (el.firstChild) {
        el.removeChild(el.firstChild);
      }
    }
  }

  function showToast(text) {
    if (!ensureMounted()) return;
    toastEl.textContent = text;
    toastEl.classList.add('show');
    if (toastTimer) clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toastEl.classList.remove('show'), 1400);
  }

  function closeContextMenu() {
    if (!ctxMenuEl) return;
    ctxMenuOpen = false;
    ctxMenuEl.classList.remove('open');
    if (ctxCloseTimer) clearTimeout(ctxCloseTimer);
    ctxCloseTimer = setTimeout(() => {
      if (!ctxMenuOpen && ctxMenuEl) {
        ctxMenuEl.classList.remove('visible');
      }
    }, 170);
  }

  function makeMenuItem(label, badgeText, isActive, onClick) {
    const btn = document.createElement('button');
    btn.className = 'menu-item';
    btn.type = 'button';

    const left = document.createElement('span');
    left.className = 'left';
    const lbl = document.createElement('span');
    lbl.className = 'label';
    lbl.textContent = label;
    left.appendChild(lbl);
    btn.appendChild(left);

    if (badgeText) {
      const b = document.createElement('span');
      b.className = isActive ? 'badge active' : 'badge';
      b.textContent = badgeText;
      btn.appendChild(b);
    }

    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      onClick();
    });
    return btn;
  }

  function makeZoomBlock(onZoomSelected) {
    const block = document.createElement('div');
    block.className = 'zoom-block';

    const top = document.createElement('div');
    top.className = 'zoom-top';

    const title = document.createElement('span');
    title.className = 'zoom-title';
    title.textContent = `縮放網頁 (${state.zoomPercent}%)`;
    top.appendChild(title);

    const ctrls = document.createElement('div');
    ctrls.className = 'zoom-controls';

    const minus = document.createElement('button');
    minus.type = 'button';
    minus.className = 'zoom-btn';
    minus.textContent = '−';
    minus.addEventListener('click', (e) => {
      e.stopPropagation();
      postAction('zoomDelta', { delta: -0.1 });
      onZoomSelected(Math.max(50, state.zoomPercent - 10));
    });

    const reset = document.createElement('button');
    reset.type = 'button';
    reset.className = 'zoom-btn';
    reset.textContent = '100%';
    reset.addEventListener('click', (e) => {
      e.stopPropagation();
      postAction('zoomSet', { zoom: 1.0 });
      onZoomSelected(100);
    });

    const plus = document.createElement('button');
    plus.type = 'button';
    plus.className = 'zoom-btn';
    plus.textContent = '+';
    plus.addEventListener('click', (e) => {
      e.stopPropagation();
      postAction('zoomDelta', { delta: 0.1 });
      onZoomSelected(Math.min(300, state.zoomPercent + 10));
    });

    ctrls.appendChild(minus);
    ctrls.appendChild(reset);
    ctrls.appendChild(plus);
    top.appendChild(ctrls);
    block.appendChild(top);

    const presetsRow = document.createElement('div');
    presetsRow.className = 'zoom-presets';
    for (const p of [75, 90, 100, 125, 150]) {
      const pill = document.createElement('button');
      pill.type = 'button';
      pill.className = Math.abs(state.zoomPercent - p) <= 2 ? 'zoom-pill active' : 'zoom-pill';
      pill.textContent = `${p}%`;
      pill.addEventListener('click', (e) => {
        e.stopPropagation();
        postAction('zoomSet', { zoom: p / 100.0 });
        onZoomSelected(p);
      });
      presetsRow.appendChild(pill);
    }
    block.appendChild(presetsRow);
    return block;
  }

  function showContextMenu(payload) {
    if (!ensureMounted()) return;
    closeDrawer();

    if (ctxCloseTimer) {
      clearTimeout(ctxCloseTimer);
      ctxCloseTimer = null;
    }

    const opt = state.options || {};
    clearElement(ctxMenuEl);
    let hasItems = false;

    const addSepIfNeeded = () => {
      if (hasItems && ctxMenuEl.lastChild && !ctxMenuEl.lastChild.classList.contains('sep')) {
        const sep = document.createElement('div');
        sep.className = 'sep';
        ctxMenuEl.appendChild(sep);
      }
    };

    // 1. Navigation row
    if (opt.showNavigation) {
      const row = document.createElement('div');
      row.className = 'nav-row';

      const back = document.createElement('button');
      back.type = 'button';
      back.className = 'nav-btn';
      back.textContent = '← 上一頁';
      back.disabled = !state.canGoBack;
      back.addEventListener('click', () => { closeContextMenu(); postAction('goBack'); });

      const fwd = document.createElement('button');
      fwd.type = 'button';
      fwd.className = 'nav-btn';
      fwd.textContent = '下一頁 →';
      fwd.disabled = !state.canGoForward;
      fwd.addEventListener('click', () => { closeContextMenu(); postAction('goForward'); });

      const rel = document.createElement('button');
      rel.type = 'button';
      rel.className = 'nav-btn';
      rel.textContent = '↻ 重整';
      rel.addEventListener('click', () => { closeContextMenu(); postAction('reload'); });

      row.appendChild(back);
      row.appendChild(fwd);
      row.appendChild(rel);
      ctxMenuEl.appendChild(row);
      hasItems = true;
    }

    // 2. Dynamic selection / edit actions
    const hasEditOrSel = opt.showCopyPaste && (payload.hasSelection || payload.isEditable);
    if (hasEditOrSel) {
      addSepIfNeeded();
      if (payload.hasSelection) {
        ctxMenuEl.appendChild(makeMenuItem('複製選取文字', 'Ctrl+C', false, () => {
          closeContextMenu();
          postAction('copyText', { text: payload.selectionText || '' });
          showToast('已複製選取文字');
        }));
        hasItems = true;
      }
      if (payload.isEditable) {
        if (payload.hasSelection) {
          ctxMenuEl.appendChild(makeMenuItem('剪下', 'Ctrl+X', false, () => {
            closeContextMenu();
            postAction('cut');
          }));
        }
        ctxMenuEl.appendChild(makeMenuItem('貼上', 'Ctrl+V', false, () => {
          closeContextMenu();
          postAction('paste');
        }));
        hasItems = true;
      }
    }

    // 3. Dynamic link actions
    if (opt.showLinkActions && payload.hasLink && payload.linkUri) {
      addSepIfNeeded();
      ctxMenuEl.appendChild(makeMenuItem('複製連結網址', null, false, () => {
        closeContextMenu();
        postAction('copyText', { text: payload.linkUri });
        showToast('已複製連結網址');
      }));
      ctxMenuEl.appendChild(makeMenuItem('在預設瀏覽器開啟連結', '↗', false, () => {
        closeContextMenu();
        postAction('openExternal', { url: payload.linkUri });
      }));
      hasItems = true;
    }

    // 4. App actions
    const hasAppActions = opt.showCopyPageUrl || opt.showFullscreen || opt.showMobileMode;
    if (hasAppActions) {
      addSepIfNeeded();
      if (opt.showCopyPageUrl) {
        ctxMenuEl.appendChild(makeMenuItem('複製當前頁面網址', null, false, () => {
          closeContextMenu();
          postAction('copyPageUrl');
          showToast('已複製當前頁面網址');
        }));
        hasItems = true;
      }
      if (opt.showFullscreen) {
        ctxMenuEl.appendChild(makeMenuItem(
          '全螢幕',
          state.isFullscreen ? '已開啟' : 'F11',
          state.isFullscreen,
          () => {
            closeContextMenu();
            postAction('toggleFullscreen');
          }
        ));
        hasItems = true;
      }
      if (opt.showMobileMode) {
        ctxMenuEl.appendChild(makeMenuItem(
          '手機版網頁',
          state.isMobileMode ? '已開啟' : '關閉',
          state.isMobileMode,
          () => {
            closeContextMenu();
            postAction('toggleMobileMode');
          }
        ));
        hasItems = true;
      }
    }

    // 5. Zoom section
    if (opt.showZoom) {
      addSepIfNeeded();
      ctxMenuEl.appendChild(makeZoomBlock((pct) => {
        showToast(`網頁縮放：${pct}%`);
        closeContextMenu();
      }));
      hasItems = true;
    }

    if (!hasItems) return;

    // Position menu accurately inside viewport while hidden at opacity 0
    let x = payload.fallbackX || 0;
    let y = payload.fallbackY || 0;
    if (Date.now() - lastCtxPos.time < 400) {
      x = lastCtxPos.x;
      y = lastCtxPos.y;
    } else {
      const scale = window.devicePixelRatio || 1;
      x = x / scale;
      y = y / scale;
    }

    ctxMenuEl.classList.remove('open');
    ctxMenuEl.classList.add('visible');
    ctxMenuEl.style.left = '0px';
    ctxMenuEl.style.top = '0px';

    const rect = ctxMenuEl.getBoundingClientRect();
    const maxX = Math.max(8, window.innerWidth - rect.width - 8);
    const maxY = Math.max(8, window.innerHeight - rect.height - 8);
    ctxMenuEl.style.left = `${Math.min(Math.max(8, x), maxX)}px`;
    ctxMenuEl.style.top = `${Math.min(Math.max(8, y), maxY)}px`;

    // Force layout flush so opacity 0 -> 1 fade-in always animates smoothly
    void ctxMenuEl.offsetWidth;
    ctxMenuOpen = true;
    requestAnimationFrame(() => {
      if (ctxMenuOpen && ctxMenuEl) {
        ctxMenuEl.classList.add('open');
      }
    });
  }

  function renderDrawerContents() {
    if (!drawerEl) return;
    const opt = state.options || {};
    clearElement(drawerEl);

    // Header
    const header = document.createElement('div');
    header.className = 'drawer-header';

    const titleWrap = document.createElement('div');
    titleWrap.className = 'drawer-title-wrap';
    const title = document.createElement('div');
    title.className = 'drawer-title';
    title.textContent = APP_NAME;
    const sub = document.createElement('div');
    sub.className = 'drawer-subtitle';
    sub.textContent = state.isFullscreen ? '全螢幕快捷面板' : '最大化快捷面板';
    titleWrap.appendChild(title);
    titleWrap.appendChild(sub);

    const closeBtn = document.createElement('button');
    closeBtn.type = 'button';
    closeBtn.className = 'close-btn';
    closeBtn.textContent = '✕';
    closeBtn.addEventListener('click', () => closeDrawer());

    header.appendChild(titleWrap);
    header.appendChild(closeBtn);
    drawerEl.appendChild(header);

    // Scrollable body
    const body = document.createElement('div');
    body.className = 'drawer-body';

    const actionsWrap = document.createElement('div');
    actionsWrap.className = 'drawer-actions';
    let anyAction = false;

    if (opt.showNavigation) {
      const nav = document.createElement('div');
      nav.className = 'nav-row four';

      const back = document.createElement('button');
      back.type = 'button';
      back.className = 'nav-btn';
      back.textContent = '←';
      back.title = '上一頁';
      back.disabled = !state.canGoBack;
      back.addEventListener('click', () => { closeDrawer(); postAction('goBack'); });

      const fwd = document.createElement('button');
      fwd.type = 'button';
      fwd.className = 'nav-btn';
      fwd.textContent = '→';
      fwd.title = '下一頁';
      fwd.disabled = !state.canGoForward;
      fwd.addEventListener('click', () => { closeDrawer(); postAction('goForward'); });

      const rel = document.createElement('button');
      rel.type = 'button';
      rel.className = 'nav-btn';
      rel.textContent = '↻';
      rel.title = '重新整理';
      rel.addEventListener('click', () => { closeDrawer(); postAction('reload'); });

      const home = document.createElement('button');
      home.type = 'button';
      home.className = 'nav-btn';
      home.textContent = '⌂';
      home.title = '回到首頁';
      home.addEventListener('click', () => { closeDrawer(); postAction('goHome'); });

      nav.appendChild(back);
      nav.appendChild(fwd);
      nav.appendChild(rel);
      nav.appendChild(home);
      actionsWrap.appendChild(nav);
      anyAction = true;
    }

    if (opt.showCopyPageUrl) {
      actionsWrap.appendChild(makeMenuItem('複製當前頁面網址', null, false, () => {
        postAction('copyPageUrl');
        showToast('已複製當前頁面網址');
        closeDrawer();
      }));
      anyAction = true;
    }

    if (opt.showFullscreen) {
      actionsWrap.appendChild(makeMenuItem(
        '全螢幕',
        state.isFullscreen ? '已開啟' : 'F11',
        state.isFullscreen,
        () => {
          closeDrawer();
          postAction('toggleFullscreen');
        }
      ));
      anyAction = true;
    }

    if (opt.showMobileMode) {
      actionsWrap.appendChild(makeMenuItem(
        '手機版網頁',
        state.isMobileMode ? '已開啟' : '關閉',
        state.isMobileMode,
        () => {
          closeDrawer();
          postAction('toggleMobileMode');
        }
      ));
      anyAction = true;
    }

    if (opt.showZoom) {
      actionsWrap.appendChild(makeZoomBlock((pct) => {
        state.zoomPercent = pct;
        showToast(`網頁縮放：${pct}%`);
        renderDrawerContents();
      }));
      anyAction = true;
    }

    if (anyAction) {
      const actionLabel = document.createElement('div');
      actionLabel.className = 'section-label';
      actionLabel.textContent = '常用功能';
      body.appendChild(actionLabel);
      body.appendChild(actionsWrap);
    }

    // Session browsing history
    const histLabel = document.createElement('div');
    histLabel.className = 'section-label';
    const items = Array.isArray(state.history) ? state.history : [];
    histLabel.textContent = `本次瀏覽紀錄 (${items.length})`;
    body.appendChild(histLabel);

    const histList = document.createElement('div');
    histList.className = 'history-list';

    if (items.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'empty-history';
      empty.textContent = '目前尚無其他瀏覽紀錄';
      histList.appendChild(empty);
    } else {
      for (let i = items.length - 1; i >= 0; i--) {
        const entry = items[i];
        const itemBtn = document.createElement('button');
        itemBtn.type = 'button';
        const isCurrent = entry.url === state.pageUrl;
        itemBtn.className = isCurrent ? 'history-item current' : 'history-item';

        const topRow = document.createElement('div');
        topRow.className = 'history-top';

        const tEl = document.createElement('span');
        tEl.className = 'history-title';
        tEl.textContent = entry.title || entry.url;

        const timeEl = document.createElement('span');
        timeEl.className = 'history-time';
        timeEl.textContent = entry.time || '';

        topRow.appendChild(tEl);
        topRow.appendChild(timeEl);

        const urlEl = document.createElement('div');
        urlEl.className = 'history-url';
        urlEl.textContent = entry.url;

        itemBtn.appendChild(topRow);
        itemBtn.appendChild(urlEl);
        itemBtn.addEventListener('click', () => {
          closeDrawer();
          postAction('navigate', { url: entry.url });
        });
        histList.appendChild(itemBtn);
      }
    }

    body.appendChild(histList);
    drawerEl.appendChild(body);
  }

  function openDrawer(fromDrag) {
    if (!state.options.enableEdgeSwipeMenu || !state.isEdgeMenuAllowed) return;
    if (!ensureMounted()) return;
    closeContextMenu();
    if (hoverOpenTimer) { clearTimeout(hoverOpenTimer); hoverOpenTimer = null; }
    if (hoverCloseTimer) { clearTimeout(hoverCloseTimer); hoverCloseTimer = null; }
    if (drawerCloseTimer) { clearTimeout(drawerCloseTimer); drawerCloseTimer = null; }
    edgeHintEl.classList.remove('visible');

    renderDrawerContents();
    drawerOpen = true;

    drawerBackdropEl.classList.add('visible');
    drawerEl.classList.add('visible');

    if (!fromDrag) {
      // Ensure the browser paints the off-screen start frame (-350px) before sliding in
      drawerEl.classList.remove('open');
      drawerBackdropEl.classList.remove('open');
      void drawerEl.offsetWidth;
      requestAnimationFrame(() => {
        requestAnimationFrame(() => {
          if (drawerOpen && drawerEl) {
            drawerBackdropEl.classList.add('open');
            drawerEl.classList.add('open');
          }
        });
      });
    } else {
      drawerBackdropEl.classList.add('open');
      drawerEl.classList.add('open');
    }
  }

  function closeDrawer() {
    if (!drawerEl) return;
    drawerOpen = false;
    if (hoverOpenTimer) { clearTimeout(hoverOpenTimer); hoverOpenTimer = null; }
    if (hoverCloseTimer) { clearTimeout(hoverCloseTimer); hoverCloseTimer = null; }
    drawerBackdropEl.classList.remove('open');
    drawerEl.classList.remove('open');
    if (drawerCloseTimer) clearTimeout(drawerCloseTimer);
    drawerCloseTimer = setTimeout(() => {
      if (!drawerOpen && drawerEl) {
        drawerEl.classList.remove('visible');
        drawerBackdropEl.classList.remove('visible');
      }
    }, 290);
  }

  // Capture exact CSS coordinates of right-click
  window.addEventListener('contextmenu', (e) => {
    lastCtxPos = { x: e.clientX, y: e.clientY, time: Date.now() };
  }, { capture: true, passive: true });

  // Dismiss menus on click/escape/blur
  window.addEventListener('mousedown', (e) => {
    if (ctxMenuOpen && ctxMenuEl) {
      const path = e.composedPath ? e.composedPath() : [];
      if (!path.includes(ctxMenuEl)) {
        closeContextMenu();
      }
    }
  }, { capture: true, passive: true });

  window.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') {
      if (ctxMenuOpen) closeContextMenu();
      if (drawerOpen) closeDrawer();
    }
  }, { capture: true, passive: true });

  window.addEventListener('blur', () => {
    if (ctxMenuOpen) closeContextMenu();
  });

  // Re-mount into fullscreenElement when HTML5 video fullscreen toggles
  document.addEventListener('fullscreenchange', () => {
    if (hostEl) {
      ensureMounted();
    }
  });

  // Left-edge TOUCH swipe trigger (maximized/fullscreen only)
  window.addEventListener('touchstart', (e) => {
    if (drawerOpen || !state.options.enableEdgeSwipeMenu || !state.isEdgeMenuAllowed) return;
    if (e.touches.length !== 1) return;
    const t = e.touches[0];
    if (t.clientX <= 34) {
      touchSwipe = { startX: t.clientX, startY: t.clientY, active: false, dx: 0 };
    }
  }, { capture: true, passive: true });

  window.addEventListener('touchmove', (e) => {
    if (!touchSwipe || e.touches.length !== 1) return;
    const t = e.touches[0];
    const dx = t.clientX - touchSwipe.startX;
    const dy = t.clientY - touchSwipe.startY;
    if (!touchSwipe.active) {
      if (Math.abs(dy) > 22 && Math.abs(dy) > dx) {
        touchSwipe = null;
        return;
      }
      if (dx > 14 && dx > Math.abs(dy) * 1.6) {
        touchSwipe.active = true;
        if (ensureMounted()) {
          if (drawerCloseTimer) { clearTimeout(drawerCloseTimer); drawerCloseTimer = null; }
          renderDrawerContents();
          drawerEl.classList.add('visible', 'dragging');
          drawerBackdropEl.classList.add('visible', 'open');
        }
      }
    }
    if (touchSwipe && touchSwipe.active) {
      touchSwipe.dx = dx;
      const offset = Math.min(0, -330 + dx);
      drawerEl.style.transform = `translateX(${offset}px)`;
    }
  }, { capture: true, passive: true });

  window.addEventListener('touchend', () => {
    if (!touchSwipe) return;
    if (touchSwipe.active && drawerEl) {
      drawerEl.classList.remove('dragging');
      drawerEl.style.transform = '';
      if (touchSwipe.dx >= 52) {
        openDrawer(true);
      } else {
        closeDrawer();
      }
    }
    touchSwipe = null;
  }, { capture: true, passive: true });

  // Left-edge MOUSE hover trigger with configurable dwell delay (default 500ms)
  window.addEventListener('mousemove', (e) => {
    if (drawerOpen || !state.options.enableEdgeSwipeMenu || !state.isEdgeMenuAllowed) return;
    if (e.buttons !== 0) return;

    if (e.clientX <= 4) {
      if (ensureMounted()) {
        edgeHintEl.classList.add('visible');
      }
      if (!hoverOpenTimer) {
        const delayMs = Math.max(50, Math.min(5000, Number(state.options.edgeHoverDelayMs) || 500));
        hoverOpenTimer = setTimeout(() => {
          hoverOpenTimer = null;
          openDrawer(false);
        }, delayMs);
      }
    } else if (e.clientX > 18) {
      if (hoverOpenTimer) { clearTimeout(hoverOpenTimer); hoverOpenTimer = null; }
      if (edgeHintEl) edgeHintEl.classList.remove('visible');
    }
  }, { capture: true, passive: true });

  // Receive host state updates & context menu triggers from C# Runner
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', (event) => {
      const msg = event.data;
      if (!msg || typeof msg !== 'object') return;

      if (msg.type === 'ping') {
        postAction('overlayReady');
      } else if (msg.type === 'syncState') {
        state = Object.assign(state, msg.state || {});
        applyOverscrollLock();
        if (!state.isEdgeMenuAllowed && drawerOpen) {
          closeDrawer();
        } else if (drawerOpen) {
          renderDrawerContents();
        }
      } else if (msg.type === 'showContextMenu') {
        if (msg.state) {
          state = Object.assign(state, msg.state);
          applyOverscrollLock();
        }
        showContextMenu(msg);
      }
    });
  }

  function notifyReady() {
    applyOverscrollLock();
    postAction('overlayReady');
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', notifyReady, { once: true });
  } else {
    notifyReady();
  }
  window.addEventListener('load', notifyReady, { once: true });
})();
""";
    }
}
