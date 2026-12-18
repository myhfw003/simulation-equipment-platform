(function () {
  'use strict';
  var SY = window.SY, U = SY.util, D = SY.data, CFG = D.CONFIG, S = SY.store, esc = U.esc;
  var ui = SY.ui;

  var ACTIONS = {
    'run.create': '开实例',
    'run.activate': '激活 Modbus',
    'run.deactivate': '撤销 Modbus 激活',
    'run.pause': '暂停时钟',
    'run.resume': '恢复时钟',
    'run.stop': '停止实例',
    'run.write': '写入控制量',
    'run.fault.inject': '注入运行故障',
    'run.fault.clear': '清除运行故障',
    'run.join': '调整共享成员',
    'scene.create': '新建场景',
    'scene.update': '编辑场景',
    'scene.delete': '删除场景',
    'device.assign': '指派设备',
    'device.revoke': '收回设备',
    'device.share': '放入共享池',
    'device.unshare': '移出共享池',
    'device.update': '调整设备母本',
    'device.add': '新增库存设备',
    'account.create': '新建账号',
    'account.update': '更新账号',
    'user.login': '登录',
    'user.logout': '退出登录'
  };

  var GROUPS = [
    { key: 'all', label: '全部' },
    { key: 'run', label: '实例操作' },
    { key: 'scene', label: '场景变更' },
    { key: 'device', label: '设备库' },
    { key: 'account', label: '账号' },
    { key: 'user', label: '登录' }
  ];

  function groupOf(action) {
    var i = String(action || '').indexOf('.');
    return i > 0 ? action.slice(0, i) : 'other';
  }

  function actionTone(action) {
    if (/^run\.fault\./.test(action)) return 'warn';
    if (/^run\.(stop|deactivate)$/.test(action) || /^user\.logout$/.test(action)) return 'muted';
    if (/^scene\.delete$/.test(action) || /^device\.revoke$/.test(action)) return 'muted';
    if (/^device\.|^account\./.test(action)) return 'violet';
    return 'signal';
  }

  function actorHtml(username) {
    if (!username || username === 'system') {
      return '<div class="cell-user"><span class="avatar sm sys">' + ui.icon('dot') + '</span><div><b>系统</b><div class="sub mono">system</div></div></div>';
    }
    var a = S.account(username);
    var name = a ? a.displayName : username;
    return '<div class="cell-user"><span class="avatar sm">' + esc(String(name).slice(0, 1)) + '</span><div><b>' + esc(name) + '</b><div class="sub mono">' + esc(username) + '</div></div></div>';
  }

  SY.views.audit = function (host) {
    var filters = { group: 'all', actor: 'all', q: '' };

    function allSorted() {
      return S.state.audit.map(function (e, i) { return { e: e, i: i }; }).sort(function (a, b) {
        if (a.e.time !== b.e.time) return a.e.time < b.e.time ? 1 : -1;
        return b.i - a.i;
      }).map(function (x) { return x.e; });
    }

    function list() {
      var q = filters.q.trim().toLowerCase();
      return allSorted().filter(function (e) {
        if (filters.group !== 'all' && groupOf(e.action) !== filters.group) return false;
        if (filters.actor !== 'all' && e.actor !== filters.actor) return false;
        if (q) {
          var hay = [e.actor, ui.accountName(e.actor), e.action, ACTIONS[e.action] || '', e.target || '', e.note || '', e.ip || ''].join(' ').toLowerCase();
          if (hay.indexOf(q) < 0) return false;
        }
        return true;
      });
    }

    function rowsHtml() {
      var items = list();
      if (!items.length) return '<tr><td colspan="6"><div class="empty sm"><div class="empty-title">没有匹配的审计记录</div><div class="empty-sub">换一个分组、操作人或关键词试试。</div></div></td></tr>';
      return items.map(function (e) {
        var label = ACTIONS[e.action] || e.action;
        return '<tr>' +
          '<td class="mono nowrap">' + esc(e.time || '—') + '</td>' +
          '<td>' + actorHtml(e.actor) + '</td>' +
          '<td><span class="badge ' + actionTone(e.action) + '">' + esc(label) + '</span><div class="sub mono">' + esc(e.action) + '</div></td>' +
          '<td class="mono">' + (e.target ? esc(e.target) : '<span class="muted">—</span>') + '</td>' +
          '<td class="mono sub">' + esc(e.ip || '—') + '</td>' +
          '<td>' + esc(e.note || '') + '</td>' +
        '</tr>';
      }).join('');
    }

    function updateUi() {
      var body = host.querySelector('#auditBody');
      if (body) body.innerHTML = rowsHtml();
      var c = host.querySelector('#auditCount');
      if (c) c.textContent = '显示 ' + list().length + ' / ' + S.state.audit.length + ' 条';
      Array.prototype.forEach.call(host.querySelectorAll('[data-ag]'), function (b) {
        b.classList.toggle('active', b.getAttribute('data-ag') === filters.group);
      });
    }

    function render() {
      var all = allSorted();
      var nRun = all.filter(function (e) { return groupOf(e.action) === 'run'; }).length;
      var nScene = all.filter(function (e) { return groupOf(e.action) === 'scene'; }).length;
      var nAsset = all.filter(function (e) { var g = groupOf(e.action); return g === 'device' || g === 'account'; }).length;
      var actorOpts = '<option value="all">全部操作人</option>' +
        '<option value="system"' + (filters.actor === 'system' ? ' selected' : '') + '>系统（system）</option>' +
        S.state.accounts.map(function (a) {
          return '<option value="' + esc(a.username) + '"' + (filters.actor === a.username ? ' selected' : '') + '>' + esc(a.displayName) + '（' + esc(a.username) + '）</option>';
        }).join('');

      host.innerHTML =
        '<div class="page">' +
          '<div class="page-head"><div><h2 class="page-title">审计日志</h2>' +
            '<p class="page-sub">谁在什么时候对哪个对象做了什么：开实例、激活连接、写入控制量、注入故障、改场景、管设备与账号，全部按时间倒序记录在案。</p></div>' +
            '<div class="page-actions"><button class="btn ghost" type="button" id="auditExport">' + ui.icon('download') + '<span>导出 CSV</span></button></div></div>' +
          '<div class="callout info"><b>说明：</b>故障注入只记入审计日志，<b>不会通知</b>实例归属者——这是教学验收的一部分：学生要从数据里自己看出异常。日志最多保留最近 400 条，超过后自动裁掉最早的记录。</div>' +
          '<div class="stat-row">' +
            '<div class="stat-card"><div class="stat-label">记录总数</div><div class="stat-value mono">' + all.length + '</div><div class="stat-sub">本机浏览器内的全部审计记录</div></div>' +
            '<div class="stat-card"><div class="stat-label">实例操作</div><div class="stat-value mono">' + nRun + '</div><div class="stat-sub">开实例、激活、暂停、写入、故障、停止</div></div>' +
            '<div class="stat-card"><div class="stat-label">场景变更</div><div class="stat-value mono">' + nScene + '</div><div class="stat-sub">新建、编辑、删除场景</div></div>' +
            '<div class="stat-card"><div class="stat-label">设备与账号</div><div class="stat-value mono">' + nAsset + '</div><div class="stat-sub">设备库流转与账号管理</div></div>' +
          '</div>' +
          '<section class="panel"><div class="panel-head"><h3 class="panel-title">操作记录</h3><span class="sub" id="auditCount"></span></div>' +
            '<div class="panel-body"><div class="toolbar">' +
              '<div class="chips" id="auditChips">' + GROUPS.map(function (g) {
                return '<button type="button" class="chip-btn' + (filters.group === g.key ? ' active' : '') + '" data-ag="' + g.key + '">' + esc(g.label) + '</button>';
              }).join('') + '</div>' +
              '<select class="select" id="auditActor">' + actorOpts + '</select>' +
              '<div class="search-box">' + ui.icon('search') + '<input class="input" id="auditSearch" type="search" placeholder="搜索对象、动作或说明" value="' + esc(filters.q) + '"></div>' +
            '</div></div>' +
            '<div class="table-wrap"><table class="data"><thead><tr>' +
              '<th>时间</th><th>操作人</th><th>动作</th><th>对象</th><th>来源 IP</th><th>说明</th>' +
            '</tr></thead><tbody id="auditBody">' + rowsHtml() + '</tbody></table></div>' +
          '</section>' +
        '</div>';

      Array.prototype.forEach.call(host.querySelectorAll('[data-ag]'), function (b) {
        b.addEventListener('click', function () { filters.group = b.getAttribute('data-ag'); updateUi(); });
      });
      var sel = host.querySelector('#auditActor');
      sel.addEventListener('change', function () { filters.actor = sel.value; updateUi(); });
      var search = host.querySelector('#auditSearch');
      search.addEventListener('input', function () { filters.q = search.value; updateUi(); });
      host.querySelector('#auditExport').addEventListener('click', function () {
        var items = list();
        var head = ['时间', '操作人', '动作代码', '动作', '对象', '来源IP', '说明'];
        function cell(v) { v = v == null ? '' : String(v); return /[",\n]/.test(v) ? '"' + v.replace(/"/g, '""') + '"' : v; }
        var rows = [head.join(',')].concat(items.map(function (e) {
          return [e.time, e.actor === 'system' ? '系统' : (ui.accountName(e.actor) + '（' + e.actor + '）'), e.action, ACTIONS[e.action] || '', e.target, e.ip, e.note].map(cell).join(',');
        }));
        ui.download('simyard-audit-' + U.pad(new Date().getMonth() + 1) + U.pad(new Date().getDate()) + '.csv', '\ufeff' + rows.join('\r\n'), 'text/csv');
      });
      updateUi();
    }

    render();
    return { title: '审计日志', onchange: render };
  };
})();
