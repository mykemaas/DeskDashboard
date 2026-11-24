// Mockup page helpers (not product code).
// - Scales each 1480×320 bezel down to fit narrow windows (never up).
//   Add ?full to the URL to force 1:1, e.g. when screenshotting.
// - Press "m" to toggle measurement outlines; "n" to toggle the night palette on every panel.
(function () {
  const full = location.search.includes('full');
  function fit() {
    document.querySelectorAll('.scaler').forEach(sc => {
      const b = sc.firstElementChild; if (!b) return;
      const w = b.offsetWidth, h = b.offsetHeight;
      const k = full ? 1 : Math.min(1, sc.clientWidth / w);
      b.style.transform = 'scale(' + k + ')';
      sc.style.height = (h * k) + 'px';
    });
  }
  window.addEventListener('resize', fit);
  window.addEventListener('load', fit);
  document.addEventListener('DOMContentLoaded', fit);
  document.addEventListener('keydown', e => {
    if (e.target.closest('input,textarea')) return;
    if (e.key === 'm') document.body.classList.toggle('measure');
    if (e.key === 'n') document.querySelectorAll('.panel').forEach(p => p.classList.toggle('night'));
  });
  window.ddFit = fit;
})();
