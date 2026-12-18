(function () {
  'use strict';
  var SY = window.SY, U = SY.util, D = SY.data, CFG = D.CONFIG, S = SY.store, esc = U.esc;
  var ui = SY.ui;

  var ROLE_BADGE = { student: 'ok', teacher: 'violet', admin: 'warn' };

  function pwdHint() { return '至少 ' + CFG.passwordMin + ' 位；原型里密码只保存在本机浏览器。'; }

  function addAccountModal() {
    var body =
      '<div class="od-stack" style="--od-gap:12px">' +
        '<div class="form-grid cols-2">' +
          '<label class="field"><span class="label">账号</span><input class="input mono" id="naUser" maxlength="20" placeholder="小写字母开头，如 stu_wang" autocomplete="off"><span class="hint">3–20 位小写字母、数字或下划线</span></label>' +
          '<label class="field"><span class="label">姓名</span><input class="input" id="naName" maxlength="20" placeholder="显示在实例、场景与审计里"></label>' +
          '<label class="field"><span class="label">角色</span><select class="select" id="naRole">' +
            '<option value="student">学生</option><option value="teacher">教师</option><option value="admin">管理员</option>' +
          '</select><span class="hint">角色决定左侧导航与可执行的操作</span></label>' +
          '<label class="field"><span class="label">初始密码</span><input class="input" id="naPass" type="password" maxlength="64" autocomplete="new-password"><span class="hint">' + esc(pwdHint()) + '</span></label>' +
          '<label class="field"><span class="label">确认密码</span><input class="input" id="naPass2" type="password" maxlength="64" autocomplete="new-password"></label>' +
        '</div>' +
        '<div class="callout info">新账号创建后立即可用，状态为「启用」。学生账号可被指派设备、被邀请进共享实例；教师可查看全部实例并注入故障；管理员额外拥有账号管理、审计日志与设备库权限。</div>' +
        '<div class="err-text" id="naErr" role="alert" hidden></div>' +
      '</div>';
    var foot = '<button type="button" class="btn ghost" data-cancel>取消</button><button type="button" class="btn primary" data-ok>创建账号</button>';
    ui.modal({
      title: '新建账号', width: 620, body: body, foot: foot,
      onMount: function (el, close) {
        function showErr(msg) { var e = el.querySelector('#naErr'); e.textContent = msg; e.hidden = false; }
        el.querySelector('[data-cancel]').addEventListener('click', function () { close(); });
        el.querySelector('[data-ok]').addEventListener('click', function () {
          var p1 = el.querySelector('#naPass').value, p2 = el.querySelector('#naPass2').value;
          if (p1 !== p2) { showErr('两次输入的密码不一致'); return; }
          var r = S.addAccount({
            username: el.querySelector('#naUser').value,
            displayName: el.querySelector('#naName').value,
            role: el.querySelector('#naRole').value,
            password: p1
          });
          if (!r.ok) { showErr(r.error || '创建失败'); return; }
          close();
          ui.toast('已创建账号 ' + r.account.displayName + '（' + r.account.username + '）', 'ok');
        });
      }
    });
  }

  function resetPwdModal(acc) {
    var body =
      '<div class="od-stack" style="--od-gap:12px">' +
        '<div class="modal-scene"><b>' + esc(acc.displayName) + '</b><span class="mono">' + esc(acc.username) + ' · ' + esc(D.ROLE_NAMES[acc.role] || acc.role) + '</span></div>' +
        '<label class="field"><span class="label">新密码</span><input class="input" id="rpPass" type="password" maxlength="64" autocomplete="new-password"><span class="hint">' + esc(pwdHint()) + '</span></label>' +
        '<label class="field"><span class="label">确认新密码</span><input class="input" id="rpPass2" type="password" maxlength="64" autocomplete="new-password"></label>' +
        '<div class="err-text" id="rpErr" role="alert" hidden></div>' +
      '</div>';
    var foot = '<button type="button" class="btn ghost" data-cancel>取消</button><button type="button" class="btn primary" data-ok>重置密码</button>';
    ui.modal({
      title: '重置密码', width: 460, body: body, foot: foot,
      onMount: function (el, close) {
        function showErr(msg) { var e = el.querySelector('#rpErr'); e.textContent = msg; e.hidden = false; }
        el.querySelector('[data-cancel]').addEventListener('click', function () { close(); });
        el.querySelector('[data-ok]').addEventListener('click', function () {
          var p1 = el.querySelector('#rpPass').value, p2 = el.querySelector('#rpPass2').value;
          if (p1 !== p2) { showErr('两次输入的密码不一致'); return; }
          var r = S.setPassword(acc.username, p1);
          if (!r.ok) { showErr(r.error || '重置失败'); return; }
          close();
          ui.toast('已重置 ' + acc.username + ' 的密码', 'ok');
        });
      }
    });
  }

  SY.views.accounts = function (host) {
    var filters = { role: 'all', q: '' };

    function list() {
      var q = filters.q.trim().toLowerCase();
      return S.state.accounts.filter(function (a) {
        if (filters.role !== 'all' && a.role !== filters.role) return false;
        if (q) {
          var hay = [a.username, a.displayName, D.ROLE_NAMES[a.role] || ''].join(' ').toLowerCase();
          if (hay.indexOf(q) < 0) return false;
        }
        return true;
      });
    }

    function rowsHtml() {
      var items = list();
      if (!items.length) return '<tr><td colspan="6"><div class="empty sm"><div class="empty-title">没有匹配的账号</div><div class="empty-sub">换一个角色筛选或关键词。</div></div></td></tr>';
      var me = S.me();
      return items.map(function (a) {
        var self = a.username === me.username;
        var role = D.ROLE_NAMES[a.role] || a.role;
        return '<tr>' +
          '<td><div class="cell-user"><span class="avatar sm">' + esc(String(a.displayName || a.username).slice(0, 1)) + '</span>' +
            '<div><b>' + esc(a.displayName) + '</b>' + (self ? ' <span class="badge signal">当前登录</span>' : '') +
            '<div class="sub mono">' + esc(a.username) + '</div></div></div></td>' +
          '<td><span class="badge ' + (ROLE_BADGE[a.role] || 'muted') + '">' + esc(role) + '</span></td>' +
          '<td>' + (a.status === 'active' ? '<span class="badge ok"><i class="dot"></i>启用</span>' : '<span class="badge muted"><i class="dot"></i>已停用</span>') + '</td>' +
          '<td class="sub">' + esc(a.source || '演示数据') + (a.createdAt ? '<div class="mono">' + esc(a.createdAt) + '</div>' : '') + '</td>' +
          '<td class="sub">' + (a.role === 'student' ? '开实例 · 用库存设备' : (a.role === 'teacher' ? '查看全部实例 · 故障注入' : '账号 / 设备库 / 审计')) + '</td>' +
          '<td class="ta-r"><div class="row-actions">' +
            '<button class="btn ghost sm" type="button" data-pwd="' + esc(a.username) + '">重置密码</button>' +
            '<button class="btn ghost sm' + (a.status === 'active' ? ' danger-text' : '') + '" type="button" data-toggle="' + esc(a.username) + '"' + (self ? ' disabled title="不能停用当前登录的账号"' : '') + '>' + (a.status === 'active' ? '停用' : '启用') + '</button>' +
          '</div></td>' +
        '</tr>';
      }).join('');
    }

    function updateUi() {
      var body = host.querySelector('#accBody');
      if (body) { body.innerHTML = rowsHtml(); bindRows(); }
      var c = host.querySelector('#accCount');
      if (c) c.textContent = '共 ' + list().length + ' 个账号';
      Array.prototype.forEach.call(host.querySelectorAll('[data-crf]'), function (b) {
        b.classList.toggle('active', b.getAttribute('data-crf') === filters.role);
      });
    }

    function bindRows() {
      var body = host.querySelector('#accBody');
      if (!body) return;
      Array.prototype.forEach.call(body.querySelectorAll('[data-pwd]'), function (b) {
        b.addEventListener('click', function () {
          var a = S.account(b.getAttribute('data-pwd'));
          if (a) resetPwdModal(a);
        });
      });
      Array.prototype.forEach.call(body.querySelectorAll('[data-toggle]'), function (b) {
        b.addEventListener('click', function () {
          var a = S.account(b.getAttribute('data-toggle'));
          if (!a) return;
          var disabling = a.status === 'active';
          function apply() {
            var r = S.setAccountStatus(a.username, disabling ? 'disabled' : 'active');
            if (!r.ok) ui.toast(r.error, 'err'); else ui.toast((disabling ? '已停用 ' : '已启用 ') + a.displayName, 'ok');
          }
          if (!disabling) { apply(); return; }
          ui.confirm({
            title: '停用账号',
            text: '停用 ' + a.displayName + '（' + a.username + '）？停用后该账号无法登录，也不能被指派设备或邀请进共享实例；已有实例保持不变。',
            ok: '停用', danger: true
          }).then(function (ok) { if (ok) apply(); });
        });
      });
    }

    var roleDefs = [['all', '全部'], ['student', '学生'], ['teacher', '教师'], ['admin', '管理员']];

    function render() {
      var all = S.state.accounts;
      var nActive = all.filter(function (a) { return a.status === 'active'; }).length;
      var nStu = all.filter(function (a) { return a.role === 'student' && a.status === 'active'; }).length;
      var nStaff = all.filter(function (a) { return a.role !== 'student' && a.status === 'active'; }).length;
      var nOff = all.filter(function (a) { return a.status !== 'active'; }).length;

      host.innerHTML =
      '<div class="page">' +
        '<div class="page-head"><div><h2 class="page-title">账号管理</h2>' +
          '<p class="page-sub">管理平台的学生、教师与管理员账号：新建、停用 / 启用、重置密码。停用立即生效，但不会删除账号已有的场景与实例。</p></div>' +
          '<div class="page-actions"><button class="btn primary" type="button" id="accAdd">' + ui.icon('plus') + '<span>新建账号</span></button></div></div>' +
        '<div class="stat-row">' +
          '<div class="stat-card"><div class="stat-label">账号总数</div><div class="stat-value mono">' + all.length + '</div><div class="stat-sub">' + nActive + ' 个启用 · ' + nOff + ' 个停用</div></div>' +
          '<div class="stat-card"><div class="stat-label">启用学生</div><div class="stat-value mono">' + nStu + '</div><div class="stat-sub">可被指派设备、邀请进共享实例</div></div>' +
          '<div class="stat-card"><div class="stat-label">启用教师 / 管理员</div><div class="stat-value mono">' + nStaff + '</div><div class="stat-sub">可查看全部实例；管理员另有管理权限</div></div>' +
          '<div class="stat-card' + (nOff ? ' warn' : '') + '"><div class="stat-label">已停用</div><div class="stat-value mono">' + nOff + '</div><div class="stat-sub">无法登录，已有数据保留</div></div>' +
        '</div>' +
        '<section class="panel"><div class="panel-head"><h3 class="panel-title">账号列表</h3>' +
          '<div class="chips" id="accChips">' + roleDefs.map(function (d) {
            var n = d[0] === 'all' ? all.length : all.filter(function (a) { return a.role === d[0]; }).length;
            return '<button type="button" class="chip-btn' + (filters.role === d[0] ? ' active' : '') + '" data-crf="' + d[0] + '">' + d[1] + ' <b class="mono">' + n + '</b></button>';
          }).join('') + '</div></div>' +
          '<div class="panel-body"><div class="toolbar">' +
            '<div class="search-box">' + ui.icon('search') + '<input class="input" id="accSearch" type="search" placeholder="搜索账号或姓名" value="' + esc(filters.q) + '"></div>' +
            '<span class="sub" id="accCount"></span>' +
          '</div></div>' +
          '<div class="table-wrap"><table class="data"><thead><tr>' +
            '<th>用户</th><th>角色</th><th>状态</th><th>来源 / 创建时间</th><th>权限范围</th><th></th>' +
          '</tr></thead><tbody id="accBody">' + rowsHtml() + '</tbody></table></div>' +
        '</section>' +
        '<div class="callout info"><b>演示密码约定：</b>初始演示账号的密码都是角色级统一口令（见登录页的演示账号按钮，点一下自动填入）。忘记密码时由管理员在这里重置；管理员不能停用自己当前登录的账号。</div>' +
      '</div>';

      host.querySelector('#accAdd').addEventListener('click', addAccountModal);
      Array.prototype.forEach.call(host.querySelectorAll('[data-crf]'), function (b) {
        b.addEventListener('click', function () { filters.role = b.getAttribute('data-crf'); updateUi(); });
      });
      var search = host.querySelector('#accSearch');
      search.addEventListener('input', function () { filters.q = search.value; updateUi(); });
      updateUi();
      bindRows();
    }

    render();
    return { title: '账号管理', onchange: render };
  };
})();
