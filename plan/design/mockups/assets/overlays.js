// Full-screen overlays shared by the static mockups (02, 07) and the prototype (00).
(function () {
  const css = `
  .wd-now { width: 250px; display: flex; flex-direction: column; justify-content: center; gap: 10px; border-right: 1px solid var(--border); padding-right: 24px; flex: none; }
  .wd-now .row { display: flex; align-items: center; gap: 10px; color: var(--text-2); font-size: 16px; }
  .wd-now .row .ico { width: 20px; height: 20px; color: var(--text-3); }
  .wd-hourly { flex: 1; display: flex; flex-direction: column; min-width: 0; }
  .wd-week { width: 470px; flex: none; display: grid; grid-template-columns: repeat(7, 1fr); gap: 6px; padding-top: 56px; }
  .wd-week .d { background: var(--surface-2); border-radius: 14px; display: flex; flex-direction: column; align-items: center; gap: 6px; padding: 10px 0; font-size: 15px; }
  .wd-week .d.today { outline: 2px solid var(--text-3); }
  .wd-week .bar { width: 6px; flex: 1; background: var(--surface-3); border-radius: 3px; position: relative; min-height: 60px; }
  .wd-week .bar i { position: absolute; left: 0; right: 0; border-radius: 3px; background: linear-gradient(var(--work), var(--home)); }
  svg.chart text { font-family: var(--font); font-size: 14px; fill: var(--text-2); }
  .qr { width: 232px; height: 232px; background: #fff; border-radius: 12px; padding: 12px; flex: none; }
  .qr svg { width: 100%; height: 100%; display: block; }
  .sw { display: flex; align-items: center; gap: 14px; height: 64px; padding: 0 18px; border-radius: 16px; background: var(--surface-2); border: 1px solid var(--border); font-size: 18px; font-weight: 550; }
  .sw .ico { color: var(--text-2); }
  .sw .tg { margin-left: auto; width: 56px; height: 32px; border-radius: 16px; background: var(--surface-3); position: relative; flex: none; }
  .sw .tg::after { content: ""; position: absolute; top: 4px; left: 4px; width: 24px; height: 24px; border-radius: 12px; background: var(--text-2); }
  .sw .tg.on { background: var(--ok); } .sw .tg.on::after { left: 28px; background: #fff; }
  .kv { display: grid; grid-template-columns: 120px 1fr; row-gap: 6px; font-size: 15px; }
  .kv span:nth-child(odd) { color: var(--text-3); }`;
  document.head.insertAdjacentHTML('beforeend', `<style>${css}</style>`);
  const ico = DD.ico;

  // Next 24 h: temperature line plus rain-chance bars
  function hourly(w = 640, h = 236) {
    const T = [61,60,59,59,58,58,59,62,65,68,71,73,75,77,78,78,77,75,72,69,67,65,64,63];
    const P = [0,0,0,0,0,0,0,5,5,10,10,10,10,15,20,30,45,60,55,40,20,10,5,5];
    const top = 26, base = 150, barTop = 170, barBot = 206, x0 = 10, dx = (w - 20) / 23;
    const lo = 56, hi = 80, y = t => base - (t - lo) / (hi - lo) * (base - top);
    const line = T.map((t, i) => (i ? 'L' : 'M') + (x0 + i * dx).toFixed(1) + ' ' + y(t).toFixed(1)).join(' ');
    let s = `<svg class="chart" width="${w}" height="${h}" viewBox="0 0 ${w} ${h}">`;
    s += `<path d="${line} L ${x0 + 23 * dx} ${base} L ${x0} ${base} Z" fill="var(--work)" opacity=".10"/>`;
    s += `<path d="${line}" fill="none" stroke="var(--work)" stroke-width="3" stroke-linejoin="round"/>`;
    P.forEach((p, i) => { const bh = (barBot - barTop) * p / 100; s += `<rect x="${x0 + i * dx - 8}" y="${barBot - Math.max(bh, 2)}" width="16" height="${Math.max(bh, 2)}" rx="3" fill="var(--rain)" opacity="${p ? .9 : .25}"/>`; });
    const hours = ['11a', '2p', '5p', '8p', '11p', '2a', '5a', '8a'];
    for (let k = 0; k < 8; k++) {
      const i = k * 3 + 1, cx = x0 + i * dx;
      s += `<text x="${cx}" y="${y(T[i]) - 10}" text-anchor="middle" style="fill:var(--text);font-weight:600">${T[i]}°</text>`;
      s += `<circle cx="${cx}" cy="${y(T[i])}" r="4" fill="var(--surface)" stroke="var(--work)" stroke-width="2"/>`;
      s += `<text x="${cx}" y="${h - 6}" text-anchor="middle">${hours[k]}</text>`;
      if (P[i] >= 30) s += `<text x="${cx}" y="${barTop - 6}" text-anchor="middle" style="fill:var(--rain);font-size:12px">${P[i]}%</text>`;
    }
    s += `<line x1="${x0}" x2="${x0}" y1="${top - 10}" y2="${barBot}" stroke="var(--text-3)" stroke-dasharray="3 4"/><text x="${x0 + 6}" y="${top - 12}" style="font-size:12px;fill:var(--text-3)">now</text>`;
    return s + '</svg>';
  }
  const WEEK = [['Today','sun','var(--sun)',78,61,10],['Wed','cloud-sun','var(--cloud)',74,58,10],['Thu','cloud-rain','var(--rain)',66,55,80],
                ['Fri','sun','var(--sun)',70,52,0],['Sat','sun','var(--sun)',73,54,0],['Sun','cloud','var(--cloud)',69,57,20],['Mon','cloud-rain','var(--rain)',63,50,70]];
  function week() {
    const lo = 48, hi = 80;
    return `<div class="wd-week">${WEEK.map((d, i) => `<div class="d ${i === 0 ? 'today' : ''}">
      <span style="font-weight:600;color:${i ? 'var(--text-2)' : 'var(--text)'}">${d[0]}</span>
      <svg class="ico s32" style="color:${d[2]}"><use href="#i-${d[1]}"/></svg>
      <span style="font-size:12px;color:var(--rain);height:14px">${d[5] >= 30 ? d[5] + '%' : ''}</span>
      <b style="font-weight:600">${d[3]}°</b>
      <div class="bar"><i style="top:${(hi - d[3]) / (hi - lo) * 100}%;bottom:${(d[4] - lo) / (hi - lo) * 100}%"></i></div>
      <span style="color:var(--text-3)">${d[4]}°</span></div>`).join('')}</div>`;
  }
  DD.weatherDetail = () => `<div class="scrim" data-act="close"></div><div class="overlay">
      <div class="wd-now">
        <div style="display:flex;align-items:center;gap:14px"><svg class="ico s64" style="color:var(--sun)"><use href="#i-sun"/></svg>
          <div class="hero" style="font-size:64px">72<span style="font-size:24px;color:var(--text-2)">°F</span></div></div>
        <div style="font-size:20px;font-weight:600">Sunny · Home</div>
        <div class="row">${ico('thermo')}Feels 70° · Humidity 41%</div>
        <div class="row">${ico('wind')}6 mph NW</div>
        <div class="row">${ico('sunrise')}7:02 AM ${ico('sunset')}4:41 PM</div>
        <div class="row" style="font-size:13px;color:var(--text-3)">Updated 4 min ago · Open-Meteo</div>
      </div>
      <div class="wd-hourly"><div class="micro" style="margin-bottom:4px">Next 24 hours</div>${hourly()}</div>
      ${week()}
      <div class="close" data-act="close">${ico('x')}</div>
    </div>`;

  // Placeholder QR: deterministic module noise plus the three finder patterns. Not scannable;
  // the app renders a real code (QRCoder).
  DD.qr = function (n = 29) {
    let seed = 7; const r = () => (seed = (seed * 16807) % 2147483647) / 2147483647;
    let s = `<svg viewBox="0 0 ${n} ${n}" shape-rendering="crispEdges">`;
    const finder = (x, y) => `<rect x="${x}" y="${y}" width="7" height="7"/><rect x="${x + 1}" y="${y + 1}" width="5" height="5" fill="#fff"/><rect x="${x + 2}" y="${y + 2}" width="3" height="3"/>`;
    const inF = (x, y) => (x < 8 && y < 8) || (x > n - 9 && y < 8) || (x < 8 && y > n - 9);
    for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) if (!inF(x, y) && r() > .52) s += `<rect x="${x}" y="${y}" width="1" height="1"/>`;
    return s + finder(0, 0) + finder(n - 7, 0) + finder(0, n - 7) + '</svg>';
  };
  DD.infoSheet = (o = {}) => `<div class="scrim" data-act="close"></div><div class="overlay" style="gap:28px;padding:16px 20px">
    <div class="qr">${DD.qr()}</div>
    <div style="display:flex;flex-direction:column;justify-content:center;gap:12px;width:430px">
      <div class="micro">Admin site</div>
      <div style="font-size:34px;font-weight:600;letter-spacing:-.01em">deskdash.local</div>
      <div style="font-size:22px;color:var(--text-2)">http://192.168.1.40</div>
      <div class="caption">Scan with your phone, or type the address in a browser on the same network.</div>
    </div>
    <div class="kv" style="align-content:center;width:300px">
      <span>Version</span><span>0.4.0 (2026-11-20)</span><span>Uptime</span><span>6 d 4 h</span>
      <span>CPU temp</span><span>52 °C · not throttled</span><span>Wi-Fi</span><span>−58 dBm</span><span>Time sync</span><span style="color:var(--ok)">NTP synced</span>
    </div>
    <div style="flex:1;display:flex;flex-direction:column;justify-content:center;gap:10px;padding-right:66px">
      <div class="sw" data-act="night">${ico('moon')}Night mode<span class="tg ${o.night ? 'on' : ''}"></span></div>
      <div class="sw" data-act="screenoff">${ico('power')}<span>Screen off<br><span style="font-size:13px;color:var(--text-3);font-weight:450">until a PC wakes</span></span></div>
      <div class="sw">${ico('refresh')}Restart dashboard</div>
    </div>
    <div class="close" data-act="close">${ico('x')}</div></div>`;
})();
