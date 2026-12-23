// Theme: Light, Dark or System, persisted in localStorage (no secret is ever stored here).
// The mode switches the shell colours, the Syncfusion control theme and, through data-theme, A2UI surfaces.
window.sbTheme = {
  apply(mode) {
    const dark = mode === 'dark' || (mode === 'system' && window.matchMedia('(prefers-color-scheme: dark)').matches);
    document.documentElement.dataset.theme = dark ? 'dark' : 'light';
    const link = document.getElementById('sb-sf-theme');
    if (link) link.setAttribute('href', `_content/Syncfusion.Blazor.Themes/material3${dark ? '-dark' : ''}.css?v=3`);
    document.documentElement.classList.toggle('e-dark-mode', dark);
  },
  get() { try { return localStorage.getItem('sb-theme') || 'system'; } catch { return 'system'; } },
  set(mode) { try { localStorage.setItem('sb-theme', mode); } catch { /* storage unavailable: applies for this visit */ } this.apply(mode); }
};
window.sbTheme.apply(window.sbTheme.get());
window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', () => window.sbTheme.apply(window.sbTheme.get()));

// Copy to the clipboard; a hidden text box and the copy command when the browser refuses it.
window.sbCopy = {
  async text(value) {
    try { await navigator.clipboard.writeText(value); return; } catch { /* fall back below */ }
    const box = document.createElement('textarea');
    box.value = value;
    box.style.position = 'fixed';
    box.style.opacity = '0';
    document.body.append(box);
    box.select();
    try { document.execCommand('copy'); } finally { box.remove(); }
  }
};

// The "Review" link of the awaiting-approval notice: scroll to the open approval card and focus it.
window.sbFocus = {
  // A newly opened card: bring its buttons into view, again after the chat's own follow-scroll. Focus stays where it is.
  reveal() {
    const show = () => document.querySelector('.sb-review[data-status="open"] .sb-actions')?.scrollIntoView({ block: 'center', behavior: 'smooth' });
    setTimeout(show, 150);
    setTimeout(show, 700);
  },
  review() {
    const card = document.querySelector('.sb-review[data-status="pending"], .sb-review:not([data-status="approved"]):not([data-status="declined"]):not([data-status="expired"])');
    if (!card) return;
    card.scrollIntoView({ block: 'center', behavior: 'smooth' });
    const target = card.querySelector('button:not([disabled]),input,select') || card;
    target.focus({ preventScroll: true });
  }
};

// Dialog focus: move focus in when it opens, give it back to the opener when it closes, keep Tab inside while open.
window.sbDialog = {
  opener: null,
  open(panel) {
    this.opener = document.activeElement;
    panel.focus();
    panel.addEventListener('keydown', this.trap);
  },
  trap(e) {
    if (e.key !== 'Tab') return;
    const items = [...e.currentTarget.querySelectorAll('button:not([disabled]),input,select,textarea,a[href]')];
    if (!items.length) return;
    const first = items[0], last = items[items.length - 1];
    if (e.shiftKey && (document.activeElement === first || document.activeElement === e.currentTarget)) { e.preventDefault(); last.focus(); }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
  },
  close() {
    const o = this.opener;
    this.opener = null;
    if (o && o.focus) setTimeout(() => o.focus(), 0);
  }
};

// Online demo: the visitor id the EJ2 AI AssistView demos send (a SHA-256 of a fixed canvas drawing), so one visitor has one token
// allowance across the demos. A random id is the fallback.
window.sbVisitor = {
  async id() {
    try {
      const canvas = document.createElement('canvas');
      canvas.width = 600;
      canvas.height = 300;
      const ctx = canvas.getContext('2d');
      const size = 24, gap = 4, startX = 30, startY = 30, blue = '#1A3276', orange = '#F28C00';
      const map = [['blue', 'blue', 'diamond'], ['blue', 'orange', 'blue'], ['blue', 'blue', 'blue']];
      for (let row = 0; row < 3; row++) {
        for (let col = 0; col < 3; col++) {
          const x = startX + col * (size + gap), y = startY + row * (size + gap);
          if (map[row][col] === 'diamond') {
            const cx = x + size / 2, cy = y + size / 2;
            ctx.fillStyle = orange;
            ctx.beginPath();
            ctx.moveTo(cx, cy - 14); ctx.lineTo(cx + 14, cy); ctx.lineTo(cx, cy + 14); ctx.lineTo(cx - 14, cy);
            ctx.closePath();
            ctx.fill();
          } else {
            ctx.fillStyle = map[row][col] === 'blue' ? blue : orange;
            ctx.fillRect(x, y, size, size);
          }
        }
      }
      ctx.font = '20px Arial';
      ctx.fillStyle = blue;
      ctx.textBaseline = 'middle';
      ctx.fillText('Syncfusion', startX + 3 * (size + gap) + 20, startY + size + gap);
      ctx.globalCompositeOperation = 'multiply';
      for (const [color, cx, cy] of [['rgb(255,0,255)', 50, 200], ['rgb(0,255,255)', 100, 200], ['rgb(255,255,0)', 75, 250]]) {
        ctx.fillStyle = color;
        ctx.beginPath();
        ctx.arc(cx, cy, 50, 0, Math.PI * 2);
        ctx.fill();
      }
      ctx.fillStyle = 'rgb(255,0,255)';
      ctx.beginPath();
      ctx.arc(200, 200, 75, 0, Math.PI * 2, true);
      ctx.arc(200, 200, 25, 0, Math.PI * 2, true);
      ctx.fill('evenodd');
      const hash = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(canvas.toDataURL()));
      return Array.from(new Uint8Array(hash), (b) => b.toString(16).padStart(2, '0')).join('');
    } catch {
      return crypto.randomUUID();
    }
  }
};

// Radio-group keyboard (recipient tiles): arrows move the choice and focus, Home/End jump; only the chosen tile is a Tab stop, so Tab leaves the group.
document.addEventListener('keydown', (e) => {
  const tile = e.target.closest?.('.bk-recipients [role="radio"]');
  if (!tile) return;
  const step = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[e.key];
  if (step === undefined && e.key !== 'Home' && e.key !== 'End') return;
  const all = [...tile.parentElement.querySelectorAll('[role="radio"]')];
  const at = all.indexOf(tile);
  const next = all[e.key === 'Home' ? 0 : e.key === 'End' ? all.length - 1 : Math.min(all.length - 1, Math.max(0, at + step))];
  e.preventDefault();
  if (next !== tile) { next.click(); next.focus(); }
});
