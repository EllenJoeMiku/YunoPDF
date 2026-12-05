/* YunoPDF 介绍站 —— 交互脚本（无依赖，约 4KB） */
(function () {
  'use strict';

  var root = document.documentElement;

  /* ---------- 主题：跟随系统，可手动覆盖并记住 ---------- */
  var STORE_KEY = 'yunopdf-site-theme';

  function applyTheme(mode) {
    root.setAttribute('data-theme', mode);
    var meta = document.querySelector('meta[name="theme-color"]');
    if (meta) meta.setAttribute('content', mode === 'dark' ? '#0d0e12' : '#f6f7f9');
  }

  function initTheme() {
    // 允许用 ?theme=dark / ?theme=light 强制指定（便于分享特定外观与截图核对）
    var q = null;
    try {
      q = new URLSearchParams(window.location.search).get('theme');
    } catch (_) {}
    if (q === 'dark' || q === 'light') {
      applyTheme(q);
      return;
    }

    var saved = null;
    try { saved = localStorage.getItem(STORE_KEY); } catch (_) {}
    if (saved === 'dark' || saved === 'light') {
      applyTheme(saved);
      return;
    }
    var prefersDark = window.matchMedia &&
      window.matchMedia('(prefers-color-scheme: dark)').matches;
    applyTheme(prefersDark ? 'dark' : 'light');
  }

  initTheme();

  var themeBtn = document.getElementById('themeBtn');
  if (themeBtn) {
    themeBtn.addEventListener('click', function () {
      var next = root.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
      applyTheme(next);
      try { localStorage.setItem(STORE_KEY, next); } catch (_) {}
    });
  }

  /* ---------- 导航栏滚动状态 ---------- */
  var nav = document.getElementById('nav');
  var ticking = false;

  function onScroll() {
    if (ticking) return;
    ticking = true;
    requestAnimationFrame(function () {
      if (nav) nav.classList.toggle('scrolled', window.scrollY > 8);
      ticking = false;
    });
  }
  window.addEventListener('scroll', onScroll, { passive: true });
  onScroll();

  /* ---------- 滚动入场 ---------- */
  var items = document.querySelectorAll('.reveal');

  // ?still=1：跳过入场动画，直接把所有内容显出来（方便截图核对与打印）
  var forceStill = false;
  try { forceStill = new URLSearchParams(window.location.search).get('still') === '1'; } catch (_) {}

  if (forceStill || !('IntersectionObserver' in window)) {
    items.forEach(function (el) { el.classList.add('in'); });
  } else {
    var io = new IntersectionObserver(function (entries) {
      entries.forEach(function (e) {
        if (e.isIntersecting) {
          e.target.classList.add('in');
          io.unobserve(e.target);
        }
      });
    }, { rootMargin: '0px 0px -8% 0px', threshold: 0.06 });

    items.forEach(function (el, i) {
      // 同一屏里的元素轻微错峰，避免一起弹出
      el.style.transitionDelay = (Math.min(i % 6, 5) * 45) + 'ms';
      io.observe(el);
    });
  }

  /* ---------- 截图灯箱 ---------- */
  var lb = document.getElementById('lightbox');
  var lbImg = document.getElementById('lbImg');
  var lbClose = document.getElementById('lbClose');
  var lastFocus = null;

  function openLightbox(btn) {
    var src = btn.getAttribute('data-src');
    if (!lb || !lbImg || !src) return;
    lastFocus = btn;
    lbImg.src = src;
    lbImg.alt = btn.querySelector('img') ? btn.querySelector('img').alt : '';
    lb.hidden = false;
    document.body.style.overflow = 'hidden';
    if (lbClose) lbClose.focus();
  }

  function closeLightbox() {
    if (!lb) return;
    lb.hidden = true;
    document.body.style.overflow = '';
    if (lastFocus) lastFocus.focus();
  }

  document.querySelectorAll('.shot').forEach(function (btn) {
    btn.addEventListener('click', function () { openLightbox(btn); });
  });

  if (lbClose) lbClose.addEventListener('click', closeLightbox);
  if (lb) {
    lb.addEventListener('click', function (e) {
      if (e.target === lb) closeLightbox();
    });
  }
  document.addEventListener('keydown', function (e) {
    if (e.key === 'Escape' && lb && !lb.hidden) closeLightbox();
  });

  /* ---------- 平滑锚点（尊重 prefers-reduced-motion） ---------- */
  var reduce = window.matchMedia &&
    window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  if (!reduce) {
    document.querySelectorAll('a[href^="#"]').forEach(function (a) {
      a.addEventListener('click', function (e) {
        var id = a.getAttribute('href');
        if (!id || id === '#') return;
        var target = document.querySelector(id);
        if (!target) return;
        e.preventDefault();
        target.scrollIntoView({ behavior: 'smooth', block: 'start' });
        history.replaceState(null, '', id);
      });
    });
  }
})();