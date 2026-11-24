// Reusable mockup parts. Each function returns HTML for one component in one state,
// so every mockup (and the clickable prototype) draws the same components the same way.
// The parameters mirror the view-model properties the Avalonia views will bind to.
window.DD = (function () {
  const ico = (n, cls = '') => `<svg class="ico ${cls}"><use href="#i-${n}"/></svg>`;
  const POWER = { awake: 'Awake', displayoff: 'Display off', asleep: 'Asleep', offline: 'Offline', unknown: 'No agent' };
  const DOT = { awake: 'awake', displayoff: 'dim', asleep: 'asleep', offline: '', unknown: '' };

  // ---------- Clock ----------
  function clock(o = {}) {
    const { time = '10:42', ampm = 'AM', date = 'Tuesday, November 24', unsynced = false, label = null, width = 400, seconds = null } = o;
    return `<div class="card clock" style="width:${width}px">
      ${label ? `<div class="label micro">${label}</div>` : ''}
      ${unsynced ? `<div class="sync">${ico('alert', 's16')}NOT SYNCED</div>` : ''}
      <div class="time"><span class="display">${time}</span>${seconds ? `<span class="ampm" style="margin-top:62px;color:var(--text-3)">${seconds}</span>` : ''}${ampm ? `<span class="ampm">${ampm}</span>` : ''}</div>
      <div class="date">${date}</div>
    </div>`;
  }

  // ---------- Weather ----------
  const DAYS = [
    { d: 'Wed', i: 'cloud-sun', c: 'var(--cloud)', hi: 74, lo: 58, pop: 10 },
    { d: 'Thu', i: 'cloud-rain', c: 'var(--rain)', hi: 66, lo: 55, pop: 80 },
    { d: 'Fri', i: 'sun', c: 'var(--sun)', hi: 70, lo: 52, pop: 0 }
  ];
  function weather(o = {}) {
    const { state = 'ok', temp = 72, icon = 'sun', tint = 'var(--sun)', cond = 'Sunny', hi = 78, lo = 61, feels = 70,
      wind = '6 mph NW', pop = 10, hum = 41, days = DAYS, updated = '47 min ago' } = o;
    if (state === 'error') return `<div class="card flex error">
        <div><svg class="ico err-icon"><use href="#i-cloud"/></svg>
        <div class="title" style="color:var(--text)">Weather unavailable</div>
        <div class="caption" style="margin-top:6px">No data yet. Check the location in the admin site.</div></div></div>`;
    if (state === 'loading') return `<div class="card flex error"><div class="caption">Loading weather…</div></div>`;
    const stale = state === 'stale';
    return `<div class="card flex weather" ${stale ? 'style="color:var(--text-2)"' : ''}>
      ${stale ? `<div class="badge-stale">${ico('refresh')}Updated ${updated}</div>` : ''}
      <div class="wx-now"><svg class="ico s96" style="color:${stale ? 'var(--text-3)' : tint}"><use href="#i-${icon}"/></svg>
        <div class="wx-temp"><span class="hero">${temp}</span><span class="unit">°F</span></div></div>
      <div class="wx-cond"><div class="cond">${cond}</div><div class="hilo">H ${hi}°  ·  L ${lo}°</div></div>
      <div class="wx-meta"><span>${ico('thermo')}Feels ${feels}°</span><span>${ico('wind')}${wind}</span><span>${ico('droplet')}${pop}%</span><span style="color:var(--text-3)">Humidity ${hum}%</span></div>
      <div class="wx-days">${days.map(x => `<div class="wx-day"><span class="d">${x.d}</span>
        <svg class="ico s32" style="color:${stale ? 'var(--text-3)' : x.c}"><use href="#i-${x.i}"/></svg>
        ${x.pop >= 30 ? `<span class="pop">${x.pop}%</span>` : ''}
        <span class="t"><b>${x.hi}°</b> <span>${x.lo}°</span></span></div>`).join('')}</div>
    </div>`;
  }

  // ---------- KVM ----------
  // m = { id:'home'|'work', name, power, selected, switching, warn, sub }
  function kvmBtn(m) {
    const cls = ['kvm-btn', m.id, m.selected && 'selected', m.switching && 'switching', m.warn && 'warn', m.power === 'offline' && !m.selected && 'offline'].filter(Boolean).join(' ');
    const sub = m.sub || (m.switching ? 'Switching…' : m.selected ? `Selected · ${POWER[m.power]}` : `${POWER[m.power]}`);
    const right = m.selected && !m.switching && !(m.badges && m.badges.length) ? `<div class="right">${ico('keyboard', 's20')}${ico('mouse', 's20')}</div>`
      : m.warn ? `<div class="right" style="color:var(--warn)">${ico('alert', 's32')}</div>`
      : m.switching ? `<div class="right" style="color:var(--acc)">${ico('refresh', 's32')}</div>` : '';
    const badges = (m.badges || []).map(b => `<span class="kvm-badge ${b.cls || ''}">${ico(b.icon, 's16')}${b.text}</span>`).join('');
    return `<div class="${cls}"${m.style ? ` style="${m.style}"` : ''}>${ico('monitor', 's32 pc')}
      <div><div class="name">${m.name.toUpperCase()}</div><div class="sub"><span class="dot ${DOT[m.power] || ''}"></span>${sub}</div></div>${badges ? `<div class="kvm-badges">${badges}</div>` : ''}${right}</div>`;
  }
  function kvm(o = {}) {
    const { width = 360, home = {}, work = {}, selected = 'home' } = o;
    const H = Object.assign({ id: 'home', name: 'Home', power: 'awake', selected: selected === 'home' }, home);
    const W = Object.assign({ id: 'work', name: 'Work', power: 'asleep', selected: selected === 'work' }, work);
    return `<div class="card kvm" style="width:${width}px">${kvmBtn(H)}${kvmBtn(W)}</div>`;
  }

  // ---------- Page / panel / frame ----------
  const dots = (n = 2, on = 0) => `<div class="page-dots">${Array.from({ length: n }, (_, i) => `<i class="${i === on ? 'on' : ''}"></i>`).join('')}</div>`;
  function home(o = {}) {
    return `<div class="page">${clock(o.clock)}${weather(o.weather)}${kvm(o.kvm)}</div>${o.dots === false ? '' : dots(3, 0)}`;
  }
  function panel(inner, o = {}) {
    return `<div class="panel ${o.night ? 'night' : ''}" style="${o.width ? `width:${o.width}px;` : ''}${o.style || ''}">${inner}</div>`;
  }
  const frame = (panelHtml) => `<div class="scaler"><div class="bezel">${panelHtml}</div></div>`;
  function put(html) { document.currentScript.insertAdjacentHTML('beforebegin', html); }

  // ---------- PC Controls ----------
  const LAUNCHERS = {
    work: [['Zoom', '#2D8CFF', 'Z'], ['VS Code', '#2B7BD6', '{}'], ['Teams', '#5B5FC7', 'T'], ['Outlook', '#0F6CBD', 'O'],
           ['Terminal', '#2E3440', '>_'], ['Browser', '#1A73E8', 'B'], ['Standup', '#00897B', 'S']],
    home: [['Steam', '#1B2838', 'S'], ['Discord', '#5865F2', 'D'], ['StarCraft II', '#0E5C8C', 'SC'], ['Spotify', '#1DB954', '♪'],
           ['Browser', '#1A73E8', 'B'], ['Photos', '#C2185B', 'P'], ['VS Code', '#2B7BD6', '{}']]
  };
  const appTile = (l, extra = '', corner = '') =>
    `<div class="tile ${extra}">${corner}<div class="app-icon" style="background:${l[1]}">${l[2]}</div>${l[0]}</div>`;
  function pcControls(o = {}) {
    const { pc = 'work', vol = 42, muted = false, asleep = false, targetOther = false, okIndex = -1 } = o;
    const name = pc === 'work' ? 'Work' : 'Home';
    const ls = LAUNCHERS[pc];
    const acc = `var(--${pc})`;
    return `<div class="card flex" style="--acc:${acc};padding:18px 24px;display:flex;flex-direction:column;gap:14px">
      <div style="display:flex;align-items:center;gap:12px;height:30px">
        ${ico('monitor', 's20" style="color:' + acc)}
        <span class="title" style="font-size:22px;color:${acc}">${name.toUpperCase()}</span>
        ${targetOther ? `<span class="caption" style="color:${acc}">Targeting ${name} without switching the KVM · tap name to return</span>`
          : `<span class="caption">Selected PC · long-press name to target the other PC</span>`}
        <span style="margin-left:auto" class="caption">${asleep ? '' : `${ico('volume', 's20')}`}</span>
      </div>
      <div style="display:flex;align-items:center;gap:14px;${asleep ? 'opacity:.35' : ''}">
        <div class="btn ${muted ? 'on' : ''}" style="width:72px">${ico(muted ? 'volume-x' : 'volume')}</div>
        <div class="btn" style="width:64px">${ico('minus')}</div>
        <div class="slider"><div class="track"></div><div class="fill" style="width:${vol}%;${muted ? 'background:var(--text-3)' : ''}"></div><div class="thumb" style="left:${vol}%"></div></div>
        <div class="btn" style="width:64px">${ico('plus')}</div>
        <div class="hero" style="font-size:40px;width:96px;text-align:right;${muted ? 'color:var(--text-3)' : ''}">${vol}<span style="font-size:20px;color:var(--text-2)">%</span></div>
      </div>
      <div style="display:flex;gap:12px;flex:1;align-items:stretch;position:relative">
        ${ls.map((l, i) => appTile(l, (asleep ? 'disabled ' : '') + (i === okIndex ? 'ok' : ''), i === okIndex ? `<span class="corner">${ico('check')}</span>` : '')).join('')}
        <div class="tile ${asleep ? 'disabled' : ''}">${ico('more')}More</div>
        ${asleep ? `<div style="position:absolute;inset:0;display:grid;place-items:center"><div class="toast" style="position:static;transform:none">${ico('moon', 's20')}${name} is asleep · controls unavailable</div></div>` : ''}
      </div>
    </div>`;
  }

  // ---------- Context panels ----------
  // Teams: Mute uses Win+Alt+K (no focus); the rest focus the meeting window first
  const TEAMS = [['mic-off', 'Mute'], ['video', 'Camera'], ['share', 'Share'], ['hand', 'Raise hand'], ['blur', 'Blur'], ['phone-off', 'Leave', 'danger']];
  const TEAMS_CALL = [['video', 'Accept with video', 'positive'], ['phone', 'Accept audio', 'positive'], ['phone-off', 'Decline', 'danger']];
  const ZOOM = [['mic-off', 'Mute'], ['video', 'Video'], ['share', 'Share'], ['chat', 'Chat'], ['users', 'Participants'], ['record', 'Record'], ['hand', 'Raise hand'], ['phone-off', 'Leave', 'danger']];
  function ctxPanel(o = {}) {
    const { pc = 'work', name = 'Zoom', buttons = ZOOM, tabs = null, tab = 0, note = null, states = {}, style = '' } = o;
    const pcName = pc === 'work' ? 'Work' : 'Home';
    return `<div class="ctx ${pc}" style="${style}">
      <div class="ctx-head"><div class="min">${ico('chev-r')}</div>
        <span class="name">${name}</span><span class="pc">${ico('monitor', 's16')}${pcName}</span>
        ${tabs ? `<div class="ctx-tabs">${tabs.map((t, i) => `<span class="${i === tab ? 'on' : ''}">${t}</span>`).join('')}</div>` : ''}
        ${note ? `<span class="note">${ico('alert', 's16')}${note}</span>` : ''}
      </div>
      <div class="ctx-body">${buttons.map((b, i) => {
        const st = states[i] || '';
        const label = st === 'confirm' ? 'Tap again to ' + b[1].toLowerCase() : b[1];
        const corner = st === 'ok' ? `<span class="corner">${ico('check')}</span>` : st === 'fail' ? `<span class="corner">${ico('alert')}</span>` : '';
        const tog = b[3] ? `<span class="toggle-badge">toggle</span>` : '';
        return `<div class="tile ${b[2] || ''} ${st}">${tog}${corner}${ico(b[0])}${label}</div>`;
      }).join('')}</div>
    </div>`;
  }
  const edgeTab = (pc = 'work', name = 'Zoom') => `<div class="ctx-tab-edge" style="--acc:var(--${pc})">${ico('chev-l', 's20')}<span class="v">${name}</span></div>`;
  const toast = (icon, text, color) => `<div class="toast">${color ? `<svg class="ico s20" style="color:${color}"><use href="#i-${icon}"/></svg>` : ico(icon, 's20')}${text}</div>`;

  // ---------- Claude Code usage ----------
  // meter: { label, pct, value, sub, money }   pct drives the bar and the threshold colour
  function meter(m) {
    const lvl = m.pct >= 90 ? 'danger' : m.pct >= 75 ? 'warn' : '';
    return `<div class="meter ${lvl} ${m.muted ? 'muted' : ''}">
      <div class="m-top"><span class="m-label">${m.label}</span><span class="m-value">${m.value ?? Math.round(m.pct) + '<small>%</small>'}</span></div>
      <div class="m-bar"><i style="width:${Math.min(100, m.pct)}%"></i>${m.budgetMark ? `<b style="left:${m.budgetMark}%"></b>` : ''}</div>
      <div class="m-sub">${m.sub || ''}</div></div>`;
  }
  const MODE = { Subscription: 'Max plan', GatewaySpend: 'Gateway · spend limit', ApiSpend: 'API key', CloudSpend: 'Bedrock', NotSignedIn: 'Not signed in', NotConnected: 'Not connected' };
  // row: { pc, mode, modeLabel, session, week, spend, active, asOf, note }
  function claudeRow(r) {
    const name = r.pc === 'work' ? 'Work' : 'Home';
    let body;
    if (r.mode === 'Subscription') body = meter(Object.assign({ label: 'Session · 5 h' }, r.session)) + meter(Object.assign({ label: 'Week' }, r.week));
    else if (r.spend) body = meter(r.spend);
    else body = `<div class="c-empty">${ico(r.mode === 'NotSignedIn' ? 'key' : 'gauge', 's20')}${r.note}</div>`;
    return `<div class="c-row" style="--acc:var(--${r.pc})">
      <div class="c-who">${ico('monitor', 's20')}<b>${name.toUpperCase()}</b>
        <span class="c-mode">${r.modeLabel || MODE[r.mode]}</span>
        ${r.active ? `<span class="c-active"><i></i>${r.active} active</span>` : ''}
        ${r.asOf ? `<span class="c-asof">${r.asOf}</span>` : ''}</div>
      <div class="c-body">${body}</div></div>`;
  }
  function claude(o = {}) {
    const rows = o.rows || [
      { pc: 'home', mode: 'Subscription', active: 1, session: { pct: 38, sub: 'resets 3:40 PM' }, week: { pct: 61, sub: 'resets Mon 9:00 AM' } },
      { pc: 'work', mode: 'ApiSpend', active: 2, spend: { label: 'November · est.', pct: 37, value: '$18.40 <small>of $50</small>', sub: 'today $2.10 · budget set on Work', budgetMark: 0 } }
    ];
    return `<div class="card claude" style="width:${o.width || 620}px">
      <div class="w-head">${ico('terminal', 's20')}<span>Claude Code</span>${o.shared ? '<span class="c-shared">Home + Work · one account</span>' : ''}</div>
      ${rows.map(claudeRow).join('')}</div>`;
  }

  // ---------- Slack ----------
  const KIND = { dm: ['chat', 'DM'], mention: ['at', 'Mention'], thread: ['hash', 'Thread'], keyword: ['bell', 'Keyword'] };
  // item: { pc, kind, sender, conv, preview, time, unseen }
  function slackItem(n) {
    return `<div class="s-item ${n.unseen ? 'unseen' : ''}" style="--acc:var(--${n.pc})">
      <span class="s-kind">${ico(KIND[n.kind][0], 's20')}</span>
      <div class="s-main"><div class="s-line"><b>${n.sender}</b><span class="s-conv">${n.conv}</span></div>
        <div class="s-prev">${n.preview ?? '<i>Preview off on ' + (n.pc === 'work' ? 'Work' : 'Home') + '</i>'}</div></div>
      <div class="s-meta"><span class="s-pc">${n.pc === 'work' ? 'WORK' : 'HOME'}</span><span>${n.time}</span></div></div>`;
  }
  const SLACK_ITEMS = [
    { pc: 'work', kind: 'mention', sender: 'Priya N.', conv: '#deploys', preview: null, time: '2 min', unseen: true },
    { pc: 'work', kind: 'dm', sender: 'Alex K.', conv: 'Direct message', preview: null, time: '9 min', unseen: true },
    { pc: 'home', kind: 'dm', sender: 'Sam', conv: 'Direct message', preview: 'Dinner at 7 still good?', time: '24 min' },
    { pc: 'work', kind: 'thread', sender: 'Jordan L.', conv: 'Thread in #platform', preview: null, time: '1 h' }
  ];
  function slack(o = {}) {
    const items = o.items || SLACK_ITEMS;
    return `<div class="card flex slackw">
      <div class="w-head">${ico('hash', 's20')}<span>Slack</span>
        <span class="s-count" style="--acc:var(--work)">WORK <b>${o.work ?? 2}</b></span><span class="s-count" style="--acc:var(--home)">HOME <b>${o.home ?? 0}</b></span></div>
      <div class="s-list">${items.slice(0, o.max || 4).map(slackItem).join('')}</div></div>`;
  }
  function banner(n, more) {
    return `<div class="banner" style="--acc:var(--${n.pc})">
      <span class="s-kind">${ico(KIND[n.kind][0], 's20')}</span>
      <span class="s-pc">${n.pc === 'work' ? 'WORK' : 'HOME'}</span>
      <b>${n.sender}</b><span class="s-conv">${n.conv}</span>
      <span class="b-prev">${n.preview ?? ''}</span>
      ${more ? `<span class="b-more">+${more} more</span>` : ''}<span class="b-time">now</span></div>`;
  }
  function workPage(o = {}) {
    return `<div class="page">${claude(o.claude)}${slack(o.slack)}</div>${dots(3, 2)}`;
  }

  return { meter, claude, claudeRow, slack, slackItem, banner, workPage, SLACK_ITEMS, ico, clock, weather, kvm, kvmBtn, home, panel, frame, put, dots, pcControls, ctxPanel, edgeTab, toast, LAUNCHERS, ZOOM, TEAMS, TEAMS_CALL, POWER };
})();
