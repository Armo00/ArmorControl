/* Display preferences are local to this browser; server language is unchanged. */
(() => {
  'use strict';
  const palettes = ['orbital', 'graphite', 'tidal', 'daylight'];
  const key = 'armorControlPalette';
  const root = document.documentElement;
  let palette = 'orbital';
  try {
    const stored = localStorage.getItem(key);
    if (palettes.includes(stored)) palette = stored;
  } catch { /* Private browsing may disable storage. */ }
  const requested = new URLSearchParams(location.search).get('palette');
  if (palettes.includes(requested)) palette = requested;
  root.dataset.palette = palette;

  function apply(value, persist = false) {
    if (!palettes.includes(value)) return;
    palette = value;
    root.dataset.palette = value;
    document.querySelectorAll('[name="consolePalette"]').forEach(input => { input.checked = input.value === value; });
    if (persist) {
      try { localStorage.setItem(key, value); } catch { /* Still apply for this session. */ }
      // A comparison deep link should not override the user's next choice on reload.
      if (new URLSearchParams(location.search).has('palette')) {
        const url = new URL(location.href);
        url.searchParams.delete('palette');
        history.replaceState(history.state, '', url);
      }
    }
    const meta = document.querySelector('meta[name="theme-color"]');
    if (meta) meta.content = getComputedStyle(root).getPropertyValue('--ink').trim();
    document.dispatchEvent(new CustomEvent('armorcontrol:themechange', { detail: { palette: value } }));
  }

  function start() {
    const dialog = document.getElementById('appearanceDialog');
    const trigger = document.getElementById('appearanceTrigger');
    trigger.addEventListener('click', () => {
      dialog.showModal();
      dialog.querySelector('input:checked')?.focus();
    });
    dialog.addEventListener('click', event => {
      if (event.target !== dialog) return;
      const rect = dialog.getBoundingClientRect();
      if (event.clientX < rect.left || event.clientX > rect.right || event.clientY < rect.top || event.clientY > rect.bottom) dialog.close();
    });
    dialog.addEventListener('change', event => {
      if (event.target.name === 'consolePalette') apply(event.target.value, true);
    });
    dialog.addEventListener('close', () => trigger.focus());
    window.addEventListener('storage', event => {
      if (event.key === key) apply(palettes.includes(event.newValue) ? event.newValue : 'orbital');
    });

    const toggle = document.getElementById('navToggle');
    const rail = document.getElementById('mainNavigation');
    const scrim = document.getElementById('navScrim');
    const mobile = matchMedia('(max-width: 760px)');
    const closeNavigation = (restoreFocus = false) => {
      root.classList.remove('navigation-open');
      toggle.setAttribute('aria-expanded', 'false');
      scrim.hidden = true;
      rail.inert = mobile.matches;
      if (restoreFocus) toggle.focus();
    };
    toggle.addEventListener('click', () => {
      if (root.classList.contains('navigation-open')) return closeNavigation(true);
      root.classList.add('navigation-open');
      toggle.setAttribute('aria-expanded', 'true');
      rail.inert = false;
      scrim.hidden = false;
      rail.querySelector('.nav-item.is-active')?.focus();
    });
    scrim.addEventListener('click', () => closeNavigation(true));
    document.addEventListener('keydown', event => {
      if (!root.classList.contains('navigation-open')) return;
      if (event.key === 'Escape') { closeNavigation(true); return; }
      if (event.key !== 'Tab') return;
      const links = rail.querySelectorAll('.nav-item[href]:not([hidden])');
      const first = links[0], last = links[links.length - 1];
      if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
      else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
    });
    rail.addEventListener('click', event => {
      if (!event.target.closest('.nav-item')) return;
      if (mobile.matches) closeNavigation(true);
    });
    window.addEventListener('popstate', () => {
      if (root.classList.contains('navigation-open')) closeNavigation(true);
    });
    mobile.addEventListener('change', () => closeNavigation());
    closeNavigation();
    apply(palette);
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true });
  else start();
})();
