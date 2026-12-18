(function () {
  'use strict';
  var SY = window.SY = window.SY || {};
  var U = SY.util, D = SY.data, CFG = D.CONFIG;
  var esc = U.esc;
  SY.views = SY.views || {};

  /* ------------------------------------------------------------------ */
  /* Icons (inline stroke SVG)                                           */
  /* ------------------------------------------------------------------ */
  var ICONS = {
    home: '<path d="M4 11l8-6 8 6"/><path d="M6 10v9h12v-9"/>',
    layers: '<path d="M12 3l8 4.5-8 4.5-8-4.5z"/><path d="M4 12l8 4.5 8-4.5"/><path d="M4 16.5L12 21l8-4.5"/>',
    play: '<path d="M7 5l12 7-12 7z"/>',
    chip: '<rect x="7" y="7" width="10" height="10" rx="1.5"/><path d="M10 3v3M14 3v3M10 18v3M14 18v3M3 10h3M3 14h3M18 10h3M18 14h3"/>',
    database: '<ellipse cx="12" cy="6" rx="7" ry="3"/><path d="M5 6v6c0 1.7 3.1 3 7 3s7-1.3 7-3V6"/><path d="M5 12v6c0 1.7 3.1 3 7 3s7-1.3 7-3v-6"/>',
    book: '<path d="M5 4h10a3 3 0 013 3v13H8a3 3 0 01-3-3z"/><path d="M5 17a3 3 0 013-3h10"/>',
    users: '<circle cx="9" cy="8" r="3"/><path d="M3 20c0-3.3 2.7-6 6-6s6 2.7 6 6"/><path d="M16 5.5a3 3 0 010 5.8"/><path d="M18 14.5c1.8.9 3 2.9 3 5.5"/>',
    file: '<path d="M6 3h8l4 4v14H6z"/><path d="M14 3v4h4"/><path d="M9 12h6M9 16h6"/>',
    logout: '<path d="M10 4H5v16h5"/><path d="M15 8l4 4-4 4"/><path d="M19 12H9"/>',
    menu: '<path d="M4 7h16M4 12h16M4 17h16"/>',
    plus: '<path d="M12 5v14M5 12h14"/>',
    x: '<path d="M6 6l12 12M18 6L6 18"/>',
    copy: '<rect x="8" y="8" width="11" height="11" rx="1.5"/><path d="M5 15V5h10"/>',
    reset: '<path d="M4 12a8 8 0 108-8"/><path d="M4 4v5h5"/>',
    download: '<path d="M12 4v11M7 11l5 5 5-5M5 20h14"/>',
    leaf: '<path d="M5 19c0-8 5-13 14-14 0 9-5 14-12 14"/><path d="M5 19c2-4 5-6 9-7"/>',
    thermo: '<path d="M10 14V5a2 2 0 014 0v9a4 4 0 11-4 0z"/><path d="M12 9v7"/>',
    sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M2 12h2M20 12h2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/>',
    wind: '<path d="M3 8h10a3 3 0 10-3-3"/><path d="M3 12h15a3 3 0 11-3 3"/><path d="M3 16h6"/>',
    fan: '<circle cx="12" cy="12" r="2"/><path d="M12 10c0-4 1-7 4-7 2 0 3 2 2 4s-3 3-6 3"/><path d="M14 12c4 0 7 1 7 4 0 2-2 3-4 2s-3-3-3-6"/><path d="M12 14c0 4-1 7-4 7-2 0-3-2-2-4s3-3 6-3"/><path d="M10 12c-4 0-7-1-7-4 0-2 2-3 4-2s3 3 3 6"/>',
    shade: '<path d="M3 6h18"/><path d="M5 6l2 7h10l2-7"/><path d="M7 13v5M12 13v6M17 13v5"/>',
    heat: '<path d="M12 3c2 3 5 5 5 9a5 5 0 01-10 0c0-2 1-3 2-5 1 2 2 2 3-4z"/>',
    drop: '<path d="M12 3s6 6.5 6 11a6 6 0 01-12 0c0-4.5 6-11 6-11z"/>',
    bulb: '<path d="M9 18h6M10 21h4"/><path d="M8 14a6 6 0 1110 0c-.8 1-2 1.8-2 4H10c0-2.2-1.2-3-2-4z"/>',
    dot: '<circle cx="12" cy="12" r="3"/>',
    pause: '<path d="M8 5v14M16 5v14"/>',
    eye: '<path d="M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12z"/><circle cx="12" cy="12" r="3"/>',
    link: '<path d="M10 14a4 4 0 005.7 0l3-3a4 4 0 00-5.7-5.7l-1.3 1.3"/><path d="M14 10a4 4 0 00-5.7 0l-3 3a4 4 0 005.7 5.7l1.3-1.3"/>',
    lock: '<rect x="5" y="11" width="14" height="9" rx="1.5"/><path d="M8 11V8a4 4 0 018 0v3"/>',
    check: '<path d="M5 12.5l4.5 4.5L19 7.5"/>',
    edit: '<path d="M4 20h4l11-11-4-4L4 16z"/><path d="M13 7l4 4"/>',
    trash: '<path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13"/><path d="M10 11v6M14 11v6"/>',
    search: '<circle cx="11" cy="11" r="6.5"/><path d="M16 16l4.5 4.5"/>',
    clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3.5 2"/>',
    plug: '<path d="M9 3v5M15 3v5"/><path d="M6 8h12v3a6 6 0 01-12 0z"/><path d="M12 17v4"/>',
    wifi: '<path d="M3 9a14 14 0 0118 0"/><path d="M6.5 12.5a9 9 0 0111 0"/><path d="M10 16a4 4 0 014 0"/><circle cx="12" cy="19" r="1"/>',
    alert: '<path d="M12 4l9 16H3z"/><path d="M12 10v4M12 17v.5"/>',
    left: '<path d="M14 6l-6 6 6 6"/>',
    save: '<path d="M5 4h11l3 3v13H5z"/><path d="M8 4v5h7V4M8 20v-7h8v7"/>',
    shield: '<path d="M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z"/><path d="M8.5 12l2.5 2.5 4.5-5"/>'
  };

  function icon(name, cls) {
    return '<svg class="od-icon' + (cls ? ' ' + cls : '') + '" width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">' + (ICONS[name] || ICONS.dot) + '</svg>';
  }
  function deviceIcon(iconName) { return icon(iconName || 'chip'); }

  /* ------------------------------------------------------------------ */
  /* Toasts                                                              */
  /* ------------------------------------------------------------------ */
  function toast(msg, kind) {
    var host = document.getElementById('toasts');
    if (!host) return;
    var el = document.createElement('div');
    el.className = 'toast ' + (kind === 'err' ? 'err' : kind === 'info' ? 'info' : 'ok');
    el.setAttribute('role', kind === 'err' ? 'alert' : 'status');
    el.innerHTML = '<span class="toast-dot"></span><span>' + esc(msg) + '</span>';
    host.appendChild(el);
    setTimeout(function () {
      el.classList.add('out');
      setTimeout(function () { if (el.parentNode) el.parentNode.removeChild(el); }, 280);
    }, 3600);
    while (host.children.length > 4) host.removeChild(host.firstChild);
  }

  /* ------------------------------------------------------------------ */
  /* Modal                                                               */
  /* ------------------------------------------------------------------ */
  function modal(opts) {
    opts = opts || {};
    var host = document.getElementById('modalHost');
    var back = document.createElement('div');
    back.className = 'modal-backdrop';
    back.innerHTML =
      '<div class="modal" role="dialog" aria-modal="true" style="max-width:' + (opts.width || 520) + 'px">' +
        '<div class="modal-head"><h3 class="modal-title">' + esc(opts.title || '') + '</h3>' +
          '<button type="button" class="modal-x" data-close aria-label="关闭">' + icon('x') + '</button></div>' +
        '<div class="modal-body">' + (opts.body || '') + '</div>' +
        (opts.foot ? '<div class="modal-foot">' + opts.foot + '</div>' : '') +
      '</div>';
    var api = { el: back.querySelector('.modal'), close: close };
    function close(result) {
      if (!back.parentNode) return;
      document.removeEventListener('keydown', onKey);
      back.parentNode.removeChild(back);
      if (opts.onClose) opts.onClose(result);
    }
    function onKey(e) { if (e.key === 'Escape') { e.stopPropagation(); close(); } }
    back.addEventListener('mousedown', function (e) { if (e.target === back && opts.dismissable !== false) close(); });
    back.querySelector('[data-close]').addEventListener('click', function () { close(); });
    host.appendChild(back);
    document.addEventListener('keydown', onKey);
    if (opts.onMount) opts.onMount(api.el, close);
    var first = api.el.querySelector('input:not([type=hidden]):not([type=checkbox]), select, textarea');
    if (first) setTimeout(function () { try { first.focus(); } catch (e) {} }, 30);
    return api;
  }

  function confirmDialog(o) {
    return new Promise(function (resolve) {
      modal({
        title: o.title || '请确认',
        width: o.width || 440,
        body: '<p class="modal-text">' + esc(o.text || '') + '</p>',
        foot: '<button type="button" class="btn ghost" data-cancel>' + esc(o.cancel || '取消') + '</button>' +
          '<button type="button" class="btn ' + (o.danger ? 'danger' : 'primary') + '" data-ok>' + esc(o.ok || '确认') + '</button>',
        onClose: function (r) { resolve(r === true); },
        onMount: function (el, close) {
          el.querySelector('[data-cancel]').addEventListener('click', function () { close(false); });
          el.querySelector('[data-ok]').addEventListener('click', function () { close(true); });
        }
      });
    });
  }

  /* ------------------------------------------------------------------ */
  /* Small utilities                                                     */
  /* ------------------------------------------------------------------ */
  function copyText(text) {
    function fallback() {
      try {
        var ta = document.createElement('textarea');
        ta.value = text; ta.style.position = 'fixed'; ta.style.opacity = '0';
        document.body.appendChild(ta); ta.select();
        var ok = document.execCommand('copy');
        document.body.removeChild(ta);
        return ok;
      } catch (e) { return false; }
    }
    if (navigator.clipboard && navigator.clipboard.writeText) {
      return navigator.clipboard.writeText(text).then(function () { return true; }, function () { return fallback(); });
    }
    return Promise.resolve(fallback());
  }

  function download(filename, text, mime) {
    try {
      var blob = new Blob([text], { type: mime || 'application/json' });
      var url = URL.createObjectURL(blob);
      var a = document.createElement('a');
      a.href = url; a.download = filename;
      document.body.appendChild(a); a.click(); a.remove();
      setTimeout(function () { URL.revokeObjectURL(url); }, 1000);
      toast('已下载 ' + filename, 'ok');
    } catch (e) { toast('下载失败：' + e.message, 'err'); }
  }

  function fmtVal(type, tagName, value) {
    var ts = SY.sim.tagSpec(type, tagName);
    if (!ts) return value == null ? '—' : String(value);
    if (value == null || !isFinite(value)) return '—';
    if (ts.dataType === 'Bool') return value ? '1' : '0';
    return U.fmt(value, ts.precision == null ? 2 : ts.precision);
  }

  function runStateBadge(state) {
    if (state === 'running') return '<span class="badge ok"><i class="dot"></i>运行中</span>';
    if (state === 'paused') return '<span class="badge warn"><i class="dot"></i>已暂停</span>';
    return '<span class="badge muted"><i class="dot"></i>已停止</span>';
  }
  function qualityBadge(q) {
    if (q === 'good') return '<span class="q good" title="质量：正常">正常</span>';
    if (q === 'bad') return '<span class="q bad" title="质量：坏">坏</span>';
    return '<span class="q unready" title="质量：未就绪">未就绪</span>';
  }
  function accountName(username) {
    var a = SY.store.account(username);
    return a ? a.displayName : username;
  }
  function sceneName(id) {
    var sc = SY.store.scene(id);
    return sc ? sc.name : '（场景已删除）';
  }
  function stockStatusBadge(status) {
    if (status === 'assigned') return '<span class="badge signal"><i class="dot"></i>已指派</span>';
    if (status === 'shared') return '<span class="badge violet"><i class="dot"></i>共享池</span>';
    return '<span class="badge muted"><i class="dot"></i>在库</span>';
  }

  /* ------------------------------------------------------------------ */
  /* Router + shell                                                      */
  /* ------------------------------------------------------------------ */
  var NAV = [
    { path: '/home', label: '工作台', icon: 'home', roles: ['student', 'teacher', 'admin'] },
    { path: '/scenes', label: '场景库', icon: 'layers', roles: ['student', 'teacher', 'admin'] },
    { path: '/runs', label: '运行实例', icon: 'play', roles: ['student', 'teacher', 'admin'] },
    { path: '/devices', label: '我的设备', icon: 'chip', roles: ['student'] },
    { path: '/stock', label: '设备库', icon: 'database', roles: ['teacher', 'admin'] },
    { path: '/catalog', label: '设备目录', icon: 'book', roles: ['student', 'teacher', 'admin'] },
    { path: '/accounts', label: '账号管理', icon: 'users', roles: ['admin'] },
    { path: '/audit', label: '审计日志', icon: 'file', roles: ['admin'] }
  ];

  var current = null;
  var shellBuilt = false;

  function parseHash() {
    var raw = (location.hash || '').replace(/^#/, '') || '/home';
    var q = {}, qi = raw.indexOf('?');
    if (qi >= 0) {
      raw.slice(qi + 1).split('&').forEach(function (kv) {
        var p = kv.split('=');
        if (p[0]) { try { q[decodeURIComponent(p[0])] = decodeURIComponent(p[1] || ''); } catch (e) { q[p[0]] = p[1] || ''; } }
      });
      raw = raw.slice(0, qi);
    }
    if (raw.charAt(0) !== '/') raw = '/' + raw;
    raw = raw.replace(/\/+$/, '') || '/home';
    return { path: raw, query: q };
  }

  function navigate(path, replace) {
    var target = '#' + path;
    if (replace) {
      try { history.replaceState(null, '', target); } catch (e) { location.hash = target; return; }
      route();
    } else if (location.hash === target) {
      route();
    } else {
      location.hash = target;
    }
  }

  function buildShell() {
    var app = document.getElementById('app');
    app.innerHTML =
      '<div class="shell">' +
        '<aside class="sidebar">' +
          '<div class="sidebar-brand"><span class="brand-mark">' + icon('layers') + '</span>' +
            '<div class="brand-text"><b>SimYard</b><span>传感器虚拟仿真</span></div></div>' +
          '<nav class="sidenav" id="sidenav" aria-label="主导航"></nav>' +
          '<div class="sidebar-foot">' +
            '<button class="btn ghost sm wide" id="btnReset" type="button">' + icon('reset') + '<span>重置演示数据</span></button>' +
            '<div class="foot-note">原型 · 数据只保存在本机浏览器</div>' +
          '</div>' +
        '</aside>' +
        '<div class="main">' +
          '<header class="topbar">' +
            '<button class="btn icon ghost nav-toggle" id="btnNav" type="button" aria-label="折叠导航">' + icon('menu') + '</button>' +
            '<div class="topbar-title" id="topTitle"></div>' +
            '<div class="topbar-right" id="topRight"></div>' +
          '</header>' +
          '<div class="content" id="content"><div class="view" id="view"></div></div>' +
        '</div>' +
      '</div>';
    shellBuilt = true;
    try { if (localStorage.getItem('simyard.nav') === '1') app.querySelector('.shell').classList.add('nav-collapsed'); } catch (e) {}
    document.getElementById('btnReset').addEventListener('click', function () {
      confirmDialog({
        title: '重置演示数据',
        text: '将清空本机浏览器里的所有改动（新建的场景、实例、设备与账号调整），恢复到初始演示状态，并退出登录。',
        ok: '重置并退出', danger: true
      }).then(function (ok) { if (ok) SY.store.resetDemo(); });
    });
    document.getElementById('btnNav').addEventListener('click', function () {
      var sh = app.querySelector('.shell');
      sh.classList.toggle('nav-collapsed');
      try { localStorage.setItem('simyard.nav', sh.classList.contains('nav-collapsed') ? '1' : '0'); } catch (e) {}
    });
  }

  function renderTop() {
    var u = SY.store.me();
    if (!u) return;
    var roleName = D.ROLE_NAMES[u.role];
    document.getElementById('topTitle').innerHTML = current
      ? '<h1 class="top-h">' + esc(current.title) + '</h1>'
      : '';
    document.getElementById('topRight').innerHTML =
      '<span class="user-chip"><span class="avatar">' + esc(String(u.displayName || u.username).slice(0, 1)) + '</span>' +
      '<span class="user-meta"><b>' + esc(u.displayName) + '</b><span>' + esc(roleName) + ' · ' + esc(u.username) + '</span></span></span>' +
      '<button class="btn ghost sm" id="btnLogout" type="button">' + icon('logout') + '<span>退出</span></button>';
    document.getElementById('btnLogout').addEventListener('click', function () { SY.store.logout(); });
    var nav = document.getElementById('sidenav');
    var active = '/' + ((current && current.path.split('/')[1]) || 'home');
    nav.innerHTML = NAV.filter(function (n) { return n.roles.indexOf(u.role) >= 0; }).map(function (n) {
      var on = n.path === active;
      return '<a class="nav-item' + (on ? ' active' : '') + '" href="#' + n.path + '"' + (on ? ' aria-current="page"' : '') + '>' +
        icon(n.icon) + '<span>' + esc(n.label) + '</span></a>';
    }).join('');
  }

  function forbiddenDef(msg) {
    return { view: SY.views.forbidden, params: { msg: msg }, title: '无权访问' };
  }

  function resolveRoute(path, role) {
    var seg = path.split('/').filter(Boolean);
    var s0 = seg[0] || 'home';
    if (s0 === 'home') return { view: SY.views.home, params: {}, title: '工作台' };
    if (s0 === 'scenes' && seg.length === 1) return { view: SY.views.scenes, params: {}, title: '场景库' };
    if (s0 === 'scenes' && seg[1] === 'new') return { view: SY.views.sceneEditor, params: { id: null }, title: '新建场景' };
    if (s0 === 'scenes' && seg.length === 3 && seg[2] === 'edit') return { view: SY.views.sceneEditor, params: { id: seg[1] }, title: '编辑场景' };
    if (s0 === 'scenes' && seg.length === 2) return { view: SY.views.sceneDetail, params: { id: seg[1] }, title: '场景详情' };
    if (s0 === 'runs' && seg.length === 1) return { view: SY.views.runs, params: {}, title: '运行实例' };
    if (s0 === 'runs' && seg.length === 2) return { view: SY.views.runDetail, params: { id: seg[1] }, title: '实例详情' };
    if (s0 === 'devices') return role === 'student' ? { view: SY.views.myDevices, params: {}, title: '我的设备' } : null;
    if (s0 === 'stock') {
      return (role === 'teacher' || role === 'admin') ? { view: SY.views.stock, params: {}, title: '设备库' } : forbiddenDef('设备库只对教师与管理员开放');
    }
    if (s0 === 'catalog') return { view: SY.views.catalog, params: {}, title: '设备目录' };
    if (s0 === 'accounts') {
      return role === 'admin' ? { view: SY.views.accounts, params: {}, title: '账号管理' } : forbiddenDef('账号管理只对管理员开放');
    }
    if (s0 === 'audit') {
      return role === 'admin' ? { view: SY.views.audit, params: {}, title: '审计日志' } : forbiddenDef('审计日志只对管理员开放');
    }
    return { view: SY.views.notFound, params: {}, title: '页面不存在' };
  }

  function route() {
    var u = SY.store.me();
    if (!u) { renderLogin(); return; }
    var h = parseHash();
    var path = h.path;
    if (path === '/login' || path === '/') { navigate('/home', true); return; }
    var def = resolveRoute(path, u.role);
    if (!def) { navigate(u.role === 'student' ? '/devices' : '/stock', true); return; }
    if (!shellBuilt) buildShell();
    var host = document.getElementById('view');
    if (current && current.view && current.view.destroy) { try { current.view.destroy(); } catch (e) {} }
    var api = null;
    var title = def.title;
    try {
      host.innerHTML = '';
      api = def.view(host, def.params || {}, h.query) || null;
      if (api && api.title) { title = api.title; def.title = title; }
    } catch (e) {
      if (window.console) console.error(e);
      host.innerHTML = '<div class="empty"><div class="empty-title">页面渲染出错</div><div class="empty-sub">' + esc(e && e.message ? e.message : String(e)) + '</div></div>';
      api = null;
    }
    current = { path: path, title: def.title, view: api || {} };
    document.title = def.title + ' · SimYard';
    renderTop();
    var c = document.getElementById('content');
    if (c) c.scrollTop = 0;
  }

  function renderLogin() {
    shellBuilt = false;
    if (current && current.view && current.view.destroy) { try { current.view.destroy(); } catch (e) {} }
    var host = document.getElementById('app');
    host.innerHTML = '';
    var api = SY.views.login(host, {}, {}) || {};
    current = { path: '/login', title: '登录', view: api };
    document.title = '登录 · SimYard';
  }

  function onAuth() {
    if (SY.store.me()) route(); else renderLogin();
  }

  function init() {
    SY.store.init();
    SY.store.on('auth', onAuth);
    SY.store.on('change', function () {
      if (!SY.store.me()) { renderLogin(); return; }
      if (current && current.view && current.view.onchange) { try { current.view.onchange(); } catch (e) { if (window.console) console.error(e); } }
      else route();
    });
    SY.store.on('tick', function () {
      if (current && current.view && current.view.ontick) { try { current.view.ontick(); } catch (e) { if (window.console) console.error(e); } }
    });
    window.addEventListener('hashchange', function () { route(); });
    window.addEventListener('resize', function () {
      if (current && current.view && current.view.onresize) { try { current.view.onresize(); } catch (e) {} }
    });
    if (SY.store.me()) route(); else renderLogin();
  }

  SY.ui = {
    icon: icon, deviceIcon: deviceIcon, toast: toast, modal: modal, confirm: confirmDialog,
    copy: copyText, download: download, fmtVal: fmtVal, esc: esc, navigate: navigate, route: route,
    runStateBadge: runStateBadge, qualityBadge: qualityBadge, accountName: accountName, sceneName: sceneName,
    stockStatusBadge: stockStatusBadge, refreshTop: renderTop
  };

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
  else init();
})();
