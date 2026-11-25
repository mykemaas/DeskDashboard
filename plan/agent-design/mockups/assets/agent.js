// DeskDashboard Agent mockups: shared shell, extra icons, theme switches.
// Icons: the panel's set (../../design/mockups/assets/icons.js, loaded first) plus the agent-only ones below.
(function () {
  const extra = {
    search: '<circle cx="11" cy="11" r="7"/><path d="M21 21l-4.3-4.3"/>',
    trash: '<path d="M3 6h18M8 6V4h8v2M6 6l1 14h10l1-14"/>',
    edit: '<path d="M4 20h4L19 9l-4-4L4 16Z"/><path d="M14 6l4 4"/>',
    play: '<path d="M7 4v16l13-8Z"/>',
    link: '<path d="M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1"/><path d="M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1"/>',
    apps: '<rect x="3" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="3" width="7" height="7" rx="1.5"/><rect x="3" y="14" width="7" height="7" rx="1.5"/><rect x="14" y="14" width="7" height="7" rx="1.5"/>',
    sliders: '<path d="M4 6h10M18 6h2M4 12h4M12 12h8M4 18h12M20 18h0"/><circle cx="16" cy="6" r="2"/><circle cx="10" cy="12" r="2"/><circle cx="18" cy="18" r="2"/>',
    plug: '<path d="M9 2v6M15 2v6M6 8h12v4a6 6 0 0 1-12 0Z"/><path d="M12 18v4"/>',
    info: '<circle cx="12" cy="12" r="9"/><path d="M12 11v6M12 7.5v.5"/>',
    undo: '<path d="M9 14L4 9l5-5"/><path d="M4 9h11a5 5 0 0 1 0 10h-3"/>',
    copy: '<rect x="8" y="8" width="13" height="13" rx="2"/><path d="M16 8V5a2 2 0 0 0-2-2H5a2 2 0 0 0-2 2v9a2 2 0 0 0 2 2h3"/>',
    external: '<path d="M14 4h6v6M20 4l-9 9"/><path d="M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5"/>',
    usb: '<path d="M12 2v15M8 6l4-4 4 4M7 12v2l5 3 5-3v-3M7 12h0M17 11h0"/><circle cx="12" cy="20" r="2"/><rect x="5.5" y="10.5" width="3" height="3"/><circle cx="17" cy="10" r="1.5"/>',
    sparkle: '<path d="M12 3l1.8 5.2L19 10l-5.2 1.8L12 17l-1.8-5.2L5 10l5.2-1.8Z"/><path d="M19 15l.8 2.2L22 18l-2.2.8L19 21l-.8-2.2L16 18l2.2-.8Z"/>',
    layers: '<path d="M12 3l9 5-9 5-9-5Z"/><path d="M3 13l9 5 9-5"/>',
    keyboard2: '<rect x="2" y="6" width="20" height="12" rx="2"/><path d="M6 10h0M10 10h0M14 10h0M18 10h0M7 14h10"/>',
    pin: '<path d="M12 17v5M5 17h14l-2-5V5h1V3H6v2h1v7Z"/>',
    stop: '<rect x="6" y="6" width="12" height="12" rx="2"/>',
    switch: '<path d="M7 7h11l-3-3M17 17H6l3 3"/>'
  };
  let s = '<svg xmlns="http://www.w3.org/2000/svg" style="display:none">';
  for (const k in extra) s += '<symbol id="i-' + k + '" viewBox="0 0 24 24">' + extra[k] + '</symbol>';
  document.currentScript.insertAdjacentHTML('afterend', s + '</svg>');
})();

const AG = (() => {
  const ic = (n, cls = '') => `<svg class="i ${cls}"><use href="#i-${n}"/></svg>`;

  // Theme: remembered per browser; Light/Dark and Home/Work switches at the top of each page.
  const saved = (() => { try { return JSON.parse(localStorage.getItem('ag-theme') || '{}'); } catch { return {}; } })();
  const theme = { mode: saved.mode || 'dark', pc: saved.pc || 'home' };
  // ?light, ?dark, ?home, ?work in the URL override (for links to a specific view)
  for (const k of new URLSearchParams(location.search).keys()) { if (k === 'light' || k === 'dark') theme.mode = k; if (k === 'home' || k === 'work') theme.pc = k; }
  function apply() {
    document.body.classList.remove('dark', 'light', 'home', 'work');
    document.body.classList.add(theme.mode, theme.pc);
    try { localStorage.setItem('ag-theme', JSON.stringify(theme)); } catch {}
    document.querySelectorAll('[data-set]').forEach(el => {
      const [k, v] = el.dataset.set.split(':'); el.classList.toggle('on', theme[k] === v);
    });
    document.querySelectorAll('[data-pc-name]').forEach(el => el.textContent = theme.pc === 'home' ? 'Home' : 'Work');
    document.querySelectorAll('[data-other-name]').forEach(el => el.textContent = theme.pc === 'home' ? 'Work' : 'Home');
  }
  function switches() {
    return `<div class="switches">
      <div class="seg"><span data-set="mode:light">${ic('sun')} Light</span><span data-set="mode:dark">${ic('moon')} Dark</span></div>
      <div class="seg"><span data-set="pc:home">This PC: Home</span><span data-set="pc:work">This PC: Work</span></div></div>`;
  }
  document.addEventListener('click', e => {
    const el = e.target.closest('[data-set]'); if (!el) return;
    const [k, v] = el.dataset.set.split(':'); theme[k] = v; apply();
  });

  const NAV = [
    ['overview', 'Overview', 'house'], ['launchers', 'Launchers', 'apps'], ['panels', 'Panels', 'layers'],
    ['integrations', 'Integrations', 'plug'], ['settings', 'Settings', 'gear'],
  ];

  /** The main window. o: { page, body, width, height, savebar, badge: {panels: 3} } */
  function win(o) {
    const w = o.width || 1080, h = o.height || 720;
    const items = NAV.map(([id, label, icon]) =>
      `<div class="item ${o.page === id ? 'on' : ''}">${ic(icon, 'lg')}${label}${o.badge && o.badge[id] ? `<span class="badge">${o.badge[id]}</span>` : ''}</div>`).join('');
    return `<div class="win" style="width:${w}px;height:${h}px">
      ${titlebar('DeskDashboard Agent')}
      <div class="body">
        <div class="nav">
          <div class="me"><div class="pc">${ic('monitor', 'lg')}</div><div><b data-pc-name>Home</b><small>${o.meSub || 'Connected to the panel'}</small></div></div>
          <div class="tb" style="margin:0 8px 8px">${ic('search')}<span class="ph">Find a setting</span></div>
          ${items}
          <div class="spacer"></div>
          <div class="item ${o.page === 'about' ? 'on' : ''}">${ic('info', 'lg')}About &amp; logs</div>
        </div>
        <div class="content"><div class="scroll">${o.body}</div>${o.savebar || ''}</div>
      </div></div>`;
  }

  function titlebar(title) {
    return `<div class="titlebar"><span class="app">${ic('monitor')}</span><span class="ttl">${title}</span>
      <span class="caps"><span>—</span><span>☐</span><span>✕</span></span></div>`;
  }

  /** Bare window (dialogs with chrome, the setup wizard). */
  function frame(title, body, w = 640, h = 480) {
    return `<div class="win" style="width:${w}px;height:${h}px">${titlebar(title)}<div class="content" style="border-left:0;border-top-left-radius:0">${body}</div></div>`;
  }

  /** Tray glyph: state = selected | other | unknown | offline | switching */
  function tray(state) {
    const fill = state === 'selected';
    const col = { selected: 'var(--accent)', other: 'var(--text-2)', unknown: 'var(--warn)', offline: 'var(--bad)', switching: 'var(--accent)' }[state];
    const dot = { unknown: 'var(--warn)', offline: 'var(--bad)', switching: 'var(--accent)' }[state];
    return `<span class="tray" style="color:${col}"><svg viewBox="0 0 24 24" fill="${fill ? 'currentColor' : 'none'}" stroke="currentColor" stroke-width="2" stroke-linejoin="round" stroke-linecap="round">
      <rect x="2.5" y="3.5" width="19" height="13" rx="2" ${fill ? 'fill-opacity=".9"' : ''}/><path d="M8 21h8M12 17v4" fill="none"/></svg>${dot ? `<span class="dot" style="background:${dot}"></span>` : ''}</span>`;
  }

  /** A launcher / app icon square: name, colour, optional icon name */
  const app = (label, color, icon, sm) => `<span class="appicon ${sm ? 'sm' : ''}" style="background:${color}">${icon ? ic(icon) : label}</span>`;

  function put(html) { document.currentScript.insertAdjacentHTML('beforebegin', html); }

  document.addEventListener('DOMContentLoaded', apply);
  return { ic, win, frame, tray, app, put, switches, apply };
})();
