// 轻量交互：滚动阴影、移动端菜单、滚动入场动画
// deploy: pages enabled 2026-12-05
(() => {
  const root = document.documentElement;
  const savedTheme = localStorage.getItem('stj-theme');
  if (savedTheme === 'light' || savedTheme === 'dark') root.dataset.theme = savedTheme;
  const qTheme = new URLSearchParams(location.search).get('theme');
  if (qTheme === 'light' || qTheme === 'dark') root.dataset.theme = qTheme;
  const themeToggle = document.getElementById('themeToggle');
  if (themeToggle) {
    themeToggle.addEventListener('click', () => {
      const current = root.dataset.theme
        || (window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light');
      const next = current === 'dark' ? 'light' : 'dark';
      root.dataset.theme = next;
      localStorage.setItem('stj-theme', next);
    });
  }

  const header = document.querySelector('.site-header');
  const applyHeaderTheme = () => {
    const dark = root.dataset.theme
      ? root.dataset.theme === 'dark'
      : window.matchMedia('(prefers-color-scheme: dark)').matches;
    if (header) header.style.background = dark ? '#202020' : '#f3f3f3';
  };
  applyHeaderTheme();
  if (themeToggle) themeToggle.addEventListener('click', () => requestAnimationFrame(applyHeaderTheme));
  window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', () => {
    if (!root.dataset.theme) applyHeaderTheme();
  });

  const onScroll = () => header.classList.toggle('scrolled', window.scrollY > 8);
  onScroll();
  window.addEventListener('scroll', onScroll, { passive: true });

  const nav = document.getElementById('nav');
  const toggle = document.getElementById('navToggle');
  if (toggle && nav) {
    toggle.addEventListener('click', () => {
      const open = nav.classList.toggle('open');
      toggle.setAttribute('aria-expanded', String(open));
    });
    nav.addEventListener('click', (e) => {
      if (e.target.closest('a')) {
        nav.classList.remove('open');
        toggle.setAttribute('aria-expanded', 'false');
      }
    });
  }

  const noMotion = new URLSearchParams(location.search).has('nomotion')
    || window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  if (noMotion) document.documentElement.classList.add('no-motion');

  // WinUI 顶部导航选中态：跟随滚动所在分区
  const navLinks = [...document.querySelectorAll('.nav a')];
  const navHashLinks = navLinks.filter(a => (a.getAttribute('href') || '').startsWith('#'));
  const spySections = navHashLinks
    .map(a => {
      const href = a.getAttribute('href');
      if (!href || href === '#') return null;
      try { return document.querySelector(href); } catch { return null; }
    })
    .filter(Boolean);
  const scrollSpy = () => {
    const y = window.scrollY + 90;
    let current = null;
    for (const sec of spySections) {
      if (sec.offsetTop <= y) current = sec.id;
    }
    if (!current && navHashLinks.length) navHashLinks[0].classList.add('active');
    navHashLinks.forEach(a => a.classList.toggle('active', a.getAttribute('href') === '#' + current));
  };
  scrollSpy();
  window.addEventListener('scroll', scrollSpy, { passive: true });

  const reveal = document.querySelectorAll('.reveal');
  if (noMotion) {
    reveal.forEach((el) => el.classList.add('visible'));
    return;
  }
  if ('IntersectionObserver' in window) {
    const io = new IntersectionObserver((entries) => {
      for (const entry of entries) {
        if (entry.isIntersecting) {
          entry.target.classList.add('visible');
          io.unobserve(entry.target);
        }
      }
    }, { rootMargin: '0px 0px -8% 0px', threshold: 0.08 });
    reveal.forEach((el) => io.observe(el));
  } else {
    reveal.forEach((el) => el.classList.add('visible'));
  }
})();