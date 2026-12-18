(function () {
  'use strict';
  var SY = window.SY, U = SY.util, D = SY.data, CFG = D.CONFIG, S = SY.store, esc = U.esc;
  var ui = SY.ui;

  function clockOf(r) { return U.simClockAt(CFG.simStartSeconds + Math.floor(r.simTime || 0)); }

  function activeFaults(r, eng) {
    if (!eng || !eng.faultRules) return [];
    return eng.faultRules.filter(function (f) { return eng.t >= f.startSeconds && (f.endSeconds == null || eng.t < f.endSeconds); });
  }

  SY.views.home = function (host) {
    var u = S.me();
    var role = u.role;
    var all = S.state.runs.slice().sort(function (a, b) { return a.createdAt < b.createdAt ? 1 : -1; });
    var visible = all.filter(S.canViewRun);
    var own = all.filter(function (r) { return r.owner === u.username; });
    var ownActive = own.filter(function (r) { return r.state !== 'stopped'; });
    var students = S.state.accounts.filter(function (a) { return a.role === 'student' && a.status === 'active'; });
    var publicScenes = S.state.scenes.filter(function (sc) { return S.canViewScene(sc) && sc.isPublic; });
    var homeScene = S.scene('sc-home');

    var stats = '';
    if (role === 'student') {
      var ownRunning = ownActive.filter(function (r) { return r.state === 'running'; }).length;
      var ownAct = ownActive.filter(function (r) { return r.activated; }).length;
      stats =
        stat('未停止实例', ownActive.length + '<span class="stat-of"> / ' + CFG.maxRunsPerUser + '</span>', '配额：每人最多同时保留 ' + CFG.maxRunsPerUser + ' 个', ownActive.length >= CFG.maxRunsPerUser ? 'warn' : '') +
        stat('运行中', String(ownRunning), '暂停的实例不推进仿真时钟') +
        stat('已激活 Modbus', String(ownAct), '端口池 ' + CFG.portPool[0] + '–' + CFG.portPool[1] + ' · 空闲 ' + CFG.activationIdleMinutes + ' 分钟自动撤销') +
        stat('可选场景', String(publicScenes.length), '公开场景 + 你自己的私有场景');
    } else {
      var running = all.filter(function (r) { return r.state === 'running'; });
      var unact = running.filter(function (r) { return !r.activated && r.mode !== 'shared'; });
      var faulted = running.filter(function (r) { return (r.runtimeFaults || []).length > 0 || (S.scene(r.sceneId) || {}).scriptFaults && (S.scene(r.sceneId).scriptFaults || []).length > 0; });
      stats =
        stat('启用学生账号', String(students.length), '名册来自账号管理') +
        stat('运行中实例', String(running.length), '全部学生与教师的实例') +
        stat('未激活', String(unact.length), '运行中但尚未激活 Modbus') +
        stat('带故障规则的实例', String(faulted.length), '含剧本故障与运行时注入', faulted.length ? 'warn' : '');
    }

    /* hero */
    var hero = '';
    if (role === 'student') {
      hero = homeScene
        ? '<section class="hero-card">' +
            '<div class="hero-copy"><span class="kicker mono">QUICK START · 快速开始</span>' +
              '<h3>用《' + esc(homeScene.name) + '》开一个实例</h3>' +
              '<p>完整设备套件：温湿度、光照、CO₂ 三支传感器，加风机、遮阳帘、加热器、喷淋阀与补光灯五个执行器。开好后到「连接与接线」拿端口和令牌，用你自己的程序连上来。</p></div>' +
            '<div class="hero-side"><div class="hero-meta mono">8 台设备 · 独立副本 · 独立端口</div>' +
              '<button class="btn primary" id="homeQuickRun" type="button">' + ui.icon('play') + '<span>立即开实例</span></button></div>' +
          '</section>'
        : '';
    } else {
      hero = '<section class="hero-card">' +
        '<div class="hero-copy"><span class="kicker mono">CONSOLE · 巡视与演示</span>' +
          '<h3>先看运行概况，再决定要不要开共享实例</h3>' +
          '<p>教师与管理员可以查看全部实例的点位、曲线与故障注入；但连接凭据、接线单、激活、写入与时钟控制仍然只属于实例所有者——平台不替成员激活连接。</p></div>' +
        '<div class="hero-side"><div class="hero-meta mono">' + all.length + ' 个实例 · ' + S.state.scenes.length + ' 个场景</div>' +
          '<div class="od-row"><a class="btn ghost" href="#/scenes">去场景库</a><a class="btn primary" href="#/runs">' + ui.icon('play') + '<span>查看运行实例</span></a></div></div>' +
      '</section>';
    }

    /* recent runs */
    var recent = visible.slice(0, 5);
    var runsHtml = recent.length
      ? '<div class="table-wrap"><table class="data"><thead><tr><th>实例</th><th>状态</th><th>端口</th><th>仿真时钟</th>' + (role !== 'student' ? '<th>归属</th>' : '') + '<th></th></tr></thead><tbody>' +
        recent.map(function (r) {
          return '<tr>' +
            '<td><a class="link strong" href="#/runs/' + esc(r.id) + '">' + esc(r.name) + '</a><div class="sub mono">#' + esc(r.id) + ' · ' + esc(ui.sceneName(r.sceneId)) + '</div></td>' +
            '<td>' + ui.runStateBadge(r.state) + (r.mode === 'shared' ? ' <span class="badge violet">共享</span>' : '') + '</td>' +
            '<td class="mono">' + (r.state === 'stopped' ? '<span class="muted">已回收</span>' : (r.port + ' · ' + (r.activated ? '<span class="ok-text">已激活</span>' : '<span class="muted">未激活</span>'))) + '</td>' +
            '<td class="mono">' + clockOf(r) + '<div class="sub">仿真 ' + S.elapsed(r.simTime) + '</div></td>' +
            (role !== 'student' ? '<td>' + esc(ui.accountName(r.owner)) + '<div class="sub mono">' + esc(r.owner) + '</div></td>' : '') +
            '<td class="ta-r"><a class="btn sm ghost" href="#/runs/' + esc(r.id) + '">打开</a></td>' +
          '</tr>';
        }).join('') + '</tbody></table></div>'
      : '<div class="empty"><div class="empty-title">还没有运行实例</div><div class="empty-sub">到场景库选一个场景，点「开实例」即可展开一份设备副本。</div><div class="empty-act"><a class="btn primary" href="#/scenes">去场景库</a></div></div>';

    /* todos */
    var todos = [];
    function addTodo(kind, html) { todos.push({ kind: kind, html: html }); }
    if (ownActive.length >= CFG.maxRunsPerUser) {
      addTodo('warn', '配额已满：你有 <b>' + ownActive.length + '</b> 个未停止实例（上限 ' + CFG.maxRunsPerUser + '）。再开新实例前需先停止其中一个。');
    }
    (role === 'student' ? ownActive : all.filter(function (r) { return r.state !== 'stopped'; })).forEach(function (r) {
      if (r.state === 'running' && !r.activated && r.mode !== 'shared') {
        addTodo('info', '「<a class="link" href="#/runs/' + esc(r.id) + '">' + esc(r.name) + '</a>」' + (role === 'student' ? '' : '（' + esc(ui.accountName(r.owner)) + '）') + '运行中，但 Modbus 尚未激活。');
      }
      if (r.state === 'running' && r.activated && r.lastActivityAt && Date.now() - r.lastActivityAt > CFG.activationIdleMinutes * 0.75 * 60000) {
        addTodo('warn', '「<a class="link" href="#/runs/' + esc(r.id) + '">' + esc(r.name) + '</a>」的 Modbus 激活已长时间空闲，接近 ' + CFG.activationIdleMinutes + ' 分钟自动撤销。');
      }
      if ((r.runtimeFaults || []).length) {
        addTodo('warn', '「<a class="link" href="#/runs/' + esc(r.id) + '">' + esc(r.name) + '</a>」有 ' + r.runtimeFaults.length + ' 条运行时故障规则（' + esc(ui.accountName(r.owner)) + ' 的实例）。');
      }
      if (role === 'student' && r.state === 'paused') {
        addTodo('info', '「<a class="link" href="#/runs/' + esc(r.id) + '">' + esc(r.name) + '</a>」已暂停在仿真 ' + S.elapsed(r.simTime) + '，继续时钟后曲线才会前进。');
      }
    });
    var todoHtml = todos.length
      ? '<ul class="todo-list">' + todos.slice(0, 6).map(function (t) { return '<li class="todo ' + t.kind + '"><i class="dot"></i><div>' + t.html + '</div></li>'; }).join('') + '</ul>'
      : '<div class="empty sm"><div class="empty-title">没有需要处理的事项</div><div class="empty-sub">' + (role === 'student' ? '开一个实例开始实验，或者去看看场景库。' : '运行平稳，没有待处理的异常。') + '</div></div>';

    /* side scenes */
    var sceneList = publicScenes.slice(0, 4);
    var sideScenes = sceneList.length
      ? '<div class="od-stack" style="--od-gap:8px">' + sceneList.map(function (sc) {
          return '<div class="mini-scene"><div class="mini-scene-main"><a class="link strong" href="#/scenes/' + esc(sc.id) + '">' + esc(sc.name) + '</a>' +
            '<span class="sub">' + sc.devices.reduce(function (a, d) { return a + (Number(d.count) || 0); }, 0) + ' 台设备 · ' + (sc.builtIn ? '课程场景' : '自定义') + '</span></div>' +
            '<button class="btn sm ghost" type="button" data-open-scene="' + esc(sc.id) + '">开实例</button></div>';
        }).join('') + '</div>'
      : '<div class="empty sm"><div class="empty-title">暂无公开场景</div></div>';

    /* roster (teacher) */
    var roster = '';
    if (role !== 'student') {
      roster = '<section class="panel"><div class="panel-head"><h3 class="panel-title">成员动态</h3><a class="link sub" href="#/runs">全部实例</a></div>' +
        '<div class="panel-body"><div class="roster">' + students.map(function (a) {
          var active = all.filter(function (r) { return r.owner === a.username && r.state !== 'stopped'; });
          var running = active.filter(function (r) { return r.state === 'running'; }).length;
          var act = active.filter(function (r) { return r.activated; }).length;
          return '<div class="roster-row"><span class="avatar sm">' + esc(a.displayName.slice(0, 1)) + '</span>' +
            '<div class="roster-meta"><b>' + esc(a.displayName) + '</b><span class="mono">' + esc(a.username) + '</span></div>' +
            '<div class="roster-stat"><span class="' + (active.length ? 'ok-text' : 'muted') + '">' + active.length + ' 个未停止</span><span class="sub">' + running + ' 运行 · ' + act + ' 已激活</span></div></div>';
        }).join('') + '</div></div></section>';
    }

    host.innerHTML =
      '<div class="page">' +
        '<div class="page-head"><div><h2 class="page-title">你好，' + esc(u.displayName) + '</h2>' +
          '<p class="page-sub">' + (role === 'student' ? '从这里开实例、拿连接信息，再用自己的程序把数据采上来。' : '全部实例概况、异常与故障规则都在这里汇总；连接凭据仍只属于归属者。') + '</p></div>' +
          '<div class="page-actions"><a class="btn ghost" href="#/scenes/new">' + ui.icon('plus') + '<span>新建场景</span></a></div></div>' +
        '<div class="stat-row">' + stats + '</div>' +
        hero +
        '<div class="home-grid">' +
          '<div class="od-stack" style="--od-gap:16px">' +
            '<section class="panel"><div class="panel-head"><h3 class="panel-title">' + (role === 'student' ? '我的实例' : '最近实例') + '</h3><a class="link sub" href="#/runs">查看全部</a></div>' +
              '<div class="panel-body flush">' + runsHtml + '</div></section>' +
            roster +
          '</div>' +
          '<div class="od-stack" style="--od-gap:16px">' +
            '<section class="panel"><div class="panel-head"><h3 class="panel-title">待办</h3><span class="badge ' + (todos.length ? 'warn' : 'muted') + '">' + todos.length + '</span></div>' +
              '<div class="panel-body">' + todoHtml + '</div></section>' +
            '<section class="panel"><div class="panel-head"><h3 class="panel-title">公开场景</h3><a class="link sub" href="#/scenes">场景库</a></div>' +
              '<div class="panel-body">' + sideScenes + '</div></section>' +
          '</div>' +
        '</div>' +
      '</div>';

    function stat(label, value, sub, tone) {
      return '<div class="stat-card' + (tone ? ' ' + tone : '') + '"><div class="stat-label">' + esc(label) + '</div><div class="stat-value mono">' + value + '</div><div class="stat-sub">' + esc(sub) + '</div></div>';
    }

    var quick = host.querySelector('#homeQuickRun');
    if (quick) quick.addEventListener('click', function () {
      SY.vshared.openInstanceModal('sc-home', function (id) { ui.navigate('/runs/' + id); });
    });
    Array.prototype.forEach.call(host.querySelectorAll('[data-open-scene]'), function (b) {
      b.addEventListener('click', function () {
        SY.vshared.openInstanceModal(b.getAttribute('data-open-scene'), function (id) { ui.navigate('/runs/' + id); });
      });
    });
    return { title: '工作台' };
  };
})();
