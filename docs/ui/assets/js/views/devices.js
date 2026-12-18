(function () {
  'use strict';
  var SY = window.SY, U = SY.util, D = SY.data, CFG = D.CONFIG, S = SY.store, esc = U.esc;
  var ui = SY.ui;

  function fmtParam(p, v) {
    if (p.kind === 'enum') return String(v);
    var n = Number(v);
    var s = isFinite(n) ? String(Math.round(n * 1000) / 1000) : '—';
    return s + (p.unit ? ' ' + p.unit : '');
  }

  function paramChips(item) {
    var meta = D.DEVICE_TYPES[item.type];
    if (!meta) return '';
    var defs = D.defaultParams(item.type);
    var out = [];
    meta.params.forEach(function (p) {
      if (!item.params || !(p.name in item.params)) return;
      var v = item.params[p.name];
      var changed = String(v) !== String(defs[p.name]);
      var important = /calibration|exposeQuality/.test(p.name);
      if (!changed && !important) return;
      out.push('<span class="chip' + (changed ? ' chg' : '') + '">' + esc(p.displayName) + ' <b>' + esc(fmtParam(p, v)) + '</b></span>');
    });
    return out.length ? '<div class="chips">' + out.join('') + '</div>' : '<div class="hint">全部参数为默认值</div>';
  }

  function stat(label, value, sub, tone) {
    return '<div class="stat-card' + (tone ? ' ' + tone : '') + '"><div class="stat-label">' + esc(label) + '</div><div class="stat-value mono">' + value + '</div><div class="stat-sub">' + esc(sub) + '</div></div>';
  }

  function devCard(item, extraFoot) {
    var meta = D.DEVICE_TYPES[item.type] || { displayName: item.type, model: '—', icon: 'chip' };
    return '<article class="dev-card">' +
      '<div class="dev-head">' +
        '<span class="comp-ico">' + ui.deviceIcon(meta.icon) + '</span>' +
        '<div class="dev-title"><b>' + esc(meta.displayName) + '</b><span class="sub mono">' + esc(item.serial) + ' · ' + esc(meta.model) + '</span></div>' +
        ui.stockStatusBadge(item.status) +
      '</div>' +
      paramChips(item) +
      (item.note ? '<p class="dev-note sub">' + esc(item.note) + '</p>' : '') +
      '<div class="dev-foot">' +
        '<a class="link sub" href="#/catalog?type=' + encodeURIComponent(item.type) + '">查看点表与参数</a>' +
        (extraFoot || '') +
      '</div>' +
    '</article>';
  }

  /* ------------------------------------------------------------------ */
  /* Student: my devices                                                 */
  /* ------------------------------------------------------------------ */
  SY.views.myDevices = function (host) {
    var u = S.me();
    var mine = S.state.stock.filter(function (s) { return s.status === 'assigned' && s.assignee === u.username; });
    var shared = S.state.stock.filter(function (s) { return s.status === 'shared'; });
    var avail = S.state.stock.filter(function (s) { return s.status === 'stock'; });
    var types = {};
    mine.forEach(function (s) { types[s.type] = true; });

    host.innerHTML =
      '<div class="page">' +
        '<div class="page-head"><div><h2 class="page-title">我的设备</h2>' +
          '<p class="page-sub">这里列出教师指派给你的实体设备母本。开实例时若场景引用「库存」设备，会按序列号顺序取用母本，并复制它的校准偏差与噪声种子。</p></div>' +
          '<div class="page-actions"><a class="btn ghost" href="#/catalog">' + ui.icon('book') + '<span>设备目录</span></a></div></div>' +
        '<div class="stat-row">' +
          stat('已指派给我', String(mine.length), '来自设备库，由教师或管理员指派') +
          stat('覆盖设备类型', String(Object.keys(types).length), '不同型号的母本数量') +
          stat('共享池设备', String(shared.length), '只读共享，任何人的实例都可取用') +
          stat('在库可指派', String(avail.length), '尚未指派给任何学生') +
        '</div>' +
        '<div class="callout info"><b>怎么用：</b>自己不需要手动挑选序列号——在场景设备组里把来源设为「库存」，再开实例，系统会自动取用。校准偏差、采样周期、噪声种子等都固化在母本上，要调整请联系教师。</div>' +
        '<section class="scene-section"><div class="section-head"><h3 class="section-title">指派给我的设备</h3>' +
          '<span class="section-sub">' + mine.length + ' 台</span></div>' +
          (mine.length
            ? '<div class="dev-grid">' + mine.map(function (s) { return devCard(s, ''); }).join('') + '</div>'
            : '<div class="empty"><div class="empty-title">还没有设备指派给你</div><div class="empty-sub">教师或管理员在「设备库」里把设备指派给你之后，会出现在这里。没有库存设备也不影响开实例——场景里的设备默认由系统生成。</div><div class="empty-act"><a class="btn primary" href="#/scenes">去场景库</a></div></div>') +
        '</section>' +
        '<section class="scene-section"><div class="section-head"><h3 class="section-title">共享池设备</h3>' +
          '<span class="section-sub">只读 · ' + shared.length + ' 台</span></div>' +
          (shared.length
            ? '<div class="dev-grid">' + shared.map(function (s) { return devCard(s, ''); }).join('') + '</div>'
            : '<div class="empty sm"><div class="empty-title">共享池里暂时没有设备</div></div>') +
        '</section>' +
      '</div>';
    return { title: '我的设备' };
  };

  /* ------------------------------------------------------------------ */
  /* Teacher / admin: device library                                     */
  /* ------------------------------------------------------------------ */
  function stockModalAssign(item) {
    var students = S.state.accounts.filter(function (a) { return a.role === 'student' && a.status === 'active'; });
    var meta = D.DEVICE_TYPES[item.type] || { displayName: item.type };
    var body =
      '<div class="od-stack" style="--od-gap:12px">' +
        '<div class="modal-scene"><b>' + esc(meta.displayName) + '</b><span class="mono">' + esc(item.serial) + ' · ' + esc(item.id) + '</span></div>' +
        (students.length
          ? '<label class="field"><span class="label">指派给</span><select class="select" id="asUser">' +
              students.map(function (a) { return '<option value="' + esc(a.username) + '">' + esc(a.displayName) + '（' + esc(a.username) + '）</option>'; }).join('') +
            '</select><span class="hint">指派后设备从「在库」变为「已指派」，学生可在「我的设备」里看到母本的校准与参数。</span></label>'
          : '<div class="callout bad">没有启用中的学生账号，请先到「账号管理」启用或新建学生账号。</div>') +
        '<div class="err-text" id="asErr" role="alert" hidden></div>' +
      '</div>';
    var foot = '<button type="button" class="btn ghost" data-cancel>取消</button>' +
      '<button type="button" class="btn primary" data-ok' + (students.length ? '' : ' disabled') + '>确认指派</button>';
    ui.modal({
      title: '指派设备', width: 460, body: body, foot: foot,
      onMount: function (el, close) {
        el.querySelector('[data-cancel]').addEventListener('click', function () { close(); });
        el.querySelector('[data-ok]').addEventListener('click', function () {
          var sel = el.querySelector('#asUser');
          if (!sel) return;
          var r = S.assignDevice(item.id, sel.value);
          if (!r.ok) { var e = el.querySelector('#asErr'); e.textContent = r.error; e.hidden = false; return; }
          close();
          ui.toast('已把 ' + item.serial + ' 指派给 ' + ui.accountName(sel.value), 'ok');
        });
      }
    });
  }

  function stockModalEdit(item) {
    var meta = D.DEVICE_TYPES[item.type];
    if (!meta) { ui.toast('未知的设备类型', 'err'); return; }
    var fields = meta.params.map(function (p) {
      var v = item.params && p.name in item.params ? item.params[p.name] : p.default;
      if (p.kind === 'enum') {
        return '<label class="field"><span class="label">' + esc(p.displayName) + '</span><select class="select" data-pn="' + esc(p.name) + '">' +
          p.options.map(function (o) { return '<option value="' + esc(o) + '"' + (String(v) === String(o) ? ' selected' : '') + '>' + esc(o) + '</option>'; }).join('') +
          '</select>' + (p.desc ? '<span class="hint">' + esc(p.desc) + '</span>' : '') + '</label>';
      }
      return '<label class="field"><span class="label">' + esc(p.displayName) + (p.unit ? ' <span class="sub">(' + esc(p.unit) + ')</span>' : '') + '</span>' +
        '<input class="input" type="number" data-pn="' + esc(p.name) + '" value="' + esc(v) + '" step="any"' +
          (p.min != null ? ' min="' + p.min + '"' : '') + (p.max != null ? ' max="' + p.max + '"' : '') + '>' +
        (p.desc ? '<span class="hint">' + esc(p.desc) + '</span>' : '') + '</label>';
    }).join('');
    var body =
      '<div class="od-stack" style="--od-gap:12px">' +
        '<div class="modal-scene"><b>' + esc(meta.displayName) + '</b><span class="mono">' + esc(item.serial) + ' · 校准与参数</span></div>' +
        '<div class="form-grid cols-2">' + fields + '</div>' +
        '<label class="field"><span class="label">备注</span><input class="input" id="seNote" maxlength="60" value="' + esc(item.note || '') + '" placeholder="例如：已校准 · 放在 3 号工位"></label>' +
        '<div class="err-text" id="seErr" role="alert" hidden></div>' +
      '</div>';
    var foot = '<button type="button" class="btn ghost" data-cancel>取消</button><button type="button" class="btn primary" data-ok>保存</button>';
    ui.modal({
      title: '编辑设备母本', width: 640, body: body, foot: foot,
      onMount: function (el, close) {
        el.querySelector('[data-cancel]').addEventListener('click', function () { close(); });
        el.querySelector('[data-ok]').addEventListener('click', function () {
          var params = {};
          Array.prototype.forEach.call(el.querySelectorAll('[data-pn]'), function (inp) {
            params[inp.getAttribute('data-pn')] = inp.value;
          });
          var r = S.updateStockItem(item.id, { params: params, note: el.querySelector('#seNote').value });
          if (!r.ok) { var e = el.querySelector('#seErr'); e.textContent = r.error; e.hidden = false; return; }
          close();
          ui.toast('已保存 ' + item.serial + ' 的校准与参数', 'ok');
        });
      }
    });
  }

  function stockModalAdd() {
    var opts = D.SCENE_TYPE_ORDER.filter(function (t) { return D.DEVICE_TYPES[t]; }).map(function (t) {
      var m = D.DEVICE_TYPES[t];
      return '<option value="' + esc(t) + '">' + esc(m.displayName) + '（' + esc(m.model) + '）</option>';
    }).join('');
    var body =
      '<div class="od-stack" style="--od-gap:12px">' +
        '<label class="field"><span class="label">设备类型</span><select class="select" id="saType">' + opts + '</select></label>' +
        '<label class="field"><span class="label">序列号 <span class="sub">（可留空，自动按型号编号）</span></span><input class="input mono" id="saSerial" maxlength="24" placeholder="例如 TH202-000210"></label>' +
        '<label class="field"><span class="label">备注</span><input class="input" id="saNote" maxlength="60" placeholder="例如：新到货，待校准"></label>' +
        '<div class="callout info">新设备以默认参数入库，状态为「在库」。添加后可点「编辑」调整校准偏差、噪声、采样周期等母本参数。</div>' +
        '<div class="err-text" id="saErr" role="alert" hidden></div>' +
      '</div>';
    var foot = '<button type="button" class="btn ghost" data-cancel>取消</button><button type="button" class="btn primary" data-ok>入库</button>';
    ui.modal({
      title: '新增库存设备', width: 480, body: body, foot: foot,
      onMount: function (el, close) {
        el.querySelector('[data-cancel]').addEventListener('click', function () { close(); });
        el.querySelector('[data-ok]').addEventListener('click', function () {
          var r = S.addStockItem({
            type: el.querySelector('#saType').value,
            serial: el.querySelector('#saSerial').value,
            note: el.querySelector('#saNote').value
          });
          if (!r.ok) { var e = el.querySelector('#saErr'); e.textContent = r.error; e.hidden = false; return; }
          close();
          ui.toast('已入库 ' + r.item.serial, 'ok');
        });
      }
    });
  }

  SY.views.stock = function (host) {
    var filters = { status: 'all', type: 'all', q: '' };

    function list() {
      var q = filters.q.trim().toLowerCase();
      return S.state.stock.filter(function (s) {
        if (filters.status !== 'all' && s.status !== filters.status) return false;
        if (filters.type !== 'all' && s.type !== filters.type) return false;
        if (q) {
          var meta = D.DEVICE_TYPES[s.type] || {};
          var hay = [s.serial, s.id, s.note || '', meta.displayName || '', meta.model || '', ui.accountName(s.assignee || '')].join(' ').toLowerCase();
          if (hay.indexOf(q) < 0) return false;
        }
        return true;
      });
    }

    function rowsHtml() {
      var items = list();
      if (!items.length) return '<tr><td colspan="6"><div class="empty sm"><div class="empty-title">没有符合条件的设备</div><div class="empty-sub">换一个筛选条件，或者新增一台库存设备。</div></div></td></tr>';
      var active = S.me();
      return items.map(function (s) {
        var meta = D.DEVICE_TYPES[s.type] || { displayName: s.type, model: '—', icon: 'chip' };
        var acts = [];
        if (s.status === 'stock') {
          acts.push('<button class="btn ghost sm" type="button" data-assign="' + esc(s.id) + '">指派</button>');
          acts.push('<button class="btn ghost sm" type="button" data-share="' + esc(s.id) + '">入共享池</button>');
        } else if (s.status === 'assigned') {
          acts.push('<button class="btn ghost sm" type="button" data-revoke="' + esc(s.id) + '">收回</button>');
        } else if (s.status === 'shared') {
          acts.push('<button class="btn ghost sm" type="button" data-unshare="' + esc(s.id) + '">移出共享池</button>');
        }
        acts.push('<button class="btn ghost sm" type="button" data-edit="' + esc(s.id) + '">编辑</button>');
        var holder = s.status === 'assigned'
          ? '<b>' + esc(ui.accountName(s.assignee)) + '</b><div class="sub mono">' + esc(s.assignee) + '</div>'
          : (s.status === 'shared' ? '<span class="muted">共享池 · 只读取用</span>' : '<span class="muted">—</span>');
        return '<tr>' +
          '<td><div class="cell-dev"><span class="comp-ico">' + ui.deviceIcon(meta.icon) + '</span><div><b>' + esc(meta.displayName) + '</b><div class="sub mono">' + esc(s.serial) + ' · ' + esc(s.id) + '</div></div></div></td>' +
          '<td class="mono">' + esc(meta.model) + '</td>' +
          '<td>' + ui.stockStatusBadge(s.status) + '</td>' +
          '<td>' + holder + '</td>' +
          '<td>' + (s.note ? esc(s.note) : '<span class="muted">—</span>') + '</td>' +
          '<td class="ta-r"><div class="row-actions">' + acts.join('') + '</div></td>' +
        '</tr>';
      }).join('');
    }

    function statusChips() {
      var defs = [['all', '全部'], ['stock', '在库'], ['assigned', '已指派'], ['shared', '共享池']];
      return defs.map(function (d) {
        var n = d[0] === 'all' ? S.state.stock.length : S.state.stock.filter(function (s) { return s.status === d[0]; }).length;
        return '<button type="button" class="chip-btn' + (filters.status === d[0] ? ' active' : '') + '" data-sf="' + d[0] + '">' + d[1] + ' <b class="mono">' + n + '</b></button>';
      }).join('');
    }

    function render() {
      var all = S.state.stock;
      var nStock = all.filter(function (s) { return s.status === 'stock'; }).length;
      var nAssigned = all.filter(function (s) { return s.status === 'assigned'; }).length;
      var nShared = all.filter(function (s) { return s.status === 'shared'; }).length;
      var typeOpts = '<option value="all">全部类型</option>' + D.SCENE_TYPE_ORDER.filter(function (t) { return D.DEVICE_TYPES[t]; }).map(function (t) {
        return '<option value="' + esc(t) + '"' + (filters.type === t ? ' selected' : '') + '>' + esc(D.DEVICE_TYPES[t].displayName) + '</option>';
      }).join('');

      host.innerHTML =
        '<div class="page">' +
          '<div class="page-head"><div><h2 class="page-title">设备库</h2>' +
            '<p class="page-sub">设备库是「库存（Stock）」设备的母本仓库：指派给学生或放入共享池后，场景里的库存设备组会按序列号顺序取用，并复制母本的校准偏差与噪声种子。缺一台，整批失败。</p></div>' +
            '<div class="page-actions"><button class="btn primary" type="button" id="stkAdd">' + ui.icon('plus') + '<span>新增库存设备</span></button></div></div>' +
          '<div class="stat-row">' +
            stat('设备总数', String(all.length), '所有状态的设备母本') +
            stat('在库', String(nStock), '可指派给学生或放入共享池') +
            stat('已指派', String(nAssigned), '归属某个学生账号') +
            stat('共享池', String(nShared), '只读共享，所有实例可取用') +
          '</div>' +
          '<section class="panel"><div class="panel-head"><h3 class="panel-title">设备清单</h3>' +
            '<div class="od-cluster"><div class="chips" id="stkChips">' + statusChips() + '</div></div></div>' +
            '<div class="panel-body"><div class="toolbar">' +
              '<div class="search-box">' + ui.icon('search') + '<input class="input" id="stkSearch" type="search" placeholder="搜索序列号、型号、持有人或备注" value="' + esc(filters.q) + '"></div>' +
              '<select class="select" id="stkType">' + typeOpts + '</select>' +
              '<span class="sub" id="stkCount"></span>' +
            '</div></div>' +
            '<div class="table-wrap"><table class="data"><thead><tr>' +
              '<th>设备</th><th>型号</th><th>状态</th><th>持有人 / 去向</th><th>备注</th><th></th>' +
            '</tr></thead><tbody id="stkBody">' + rowsHtml() + '</tbody></table></div>' +
          '</section>' +
          '<div class="callout info"><b>占用规则：</b>同一台设备母本同一时刻只能处于一种状态——在库、已指派或共享池。已指派的设备要先收回才能放入共享池；共享池设备要先移出才能指派。序列号相同的设备不能重复入库。</div>' +
        '</div>';

      updateCount();
      bind();
    }

    function updateCount() {
      var c = host.querySelector('#stkCount');
      if (c) c.textContent = '共 ' + list().length + ' 台';
    }

    function bind() {
      var add = host.querySelector('#stkAdd');
      if (add) add.addEventListener('click', stockModalAdd);

      Array.prototype.forEach.call(host.querySelectorAll('[data-sf]'), function (b) {
        b.addEventListener('click', function () {
          filters.status = b.getAttribute('data-sf');
          Array.prototype.forEach.call(host.querySelectorAll('[data-sf]'), function (x) {
            x.classList.toggle('active', x.getAttribute('data-sf') === filters.status);
          });
          host.querySelector('#stkBody').innerHTML = rowsHtml();
          updateCount();
          bindRows();
        });
      });

      var search = host.querySelector('#stkSearch');
      if (search) search.addEventListener('input', function () {
        filters.q = search.value;
        host.querySelector('#stkBody').innerHTML = rowsHtml();
        updateCount();
        bindRows();
      });
      var type = host.querySelector('#stkType');
      if (type) type.addEventListener('change', function () {
        filters.type = type.value;
        host.querySelector('#stkBody').innerHTML = rowsHtml();
        updateCount();
        bindRows();
      });
      bindRows();
    }

    function bindRows() {
      var body = host.querySelector('#stkBody');
      if (!body) return;
      Array.prototype.forEach.call(body.querySelectorAll('[data-assign]'), function (b) {
        b.addEventListener('click', function () {
          var item = S.stockItem(b.getAttribute('data-assign'));
          if (item) stockModalAssign(item);
        });
      });
      Array.prototype.forEach.call(body.querySelectorAll('[data-edit]'), function (b) {
        b.addEventListener('click', function () {
          var item = S.stockItem(b.getAttribute('data-edit'));
          if (item) stockModalEdit(item);
        });
      });
      Array.prototype.forEach.call(body.querySelectorAll('[data-revoke]'), function (b) {
        b.addEventListener('click', function () {
          var item = S.stockItem(b.getAttribute('data-revoke'));
          if (!item) return;
          ui.confirm({ title: '收回设备', text: '从 ' + ui.accountName(item.assignee) + ' 收回 ' + item.serial + '？收回后状态变为「在库」。', ok: '收回' }).then(function (ok) {
            if (!ok) return;
            var r = S.revokeDevice(item.id);
            if (!r.ok) ui.toast(r.error, 'err'); else ui.toast('已收回 ' + item.serial, 'ok');
          });
        });
      });
      Array.prototype.forEach.call(body.querySelectorAll('[data-share]'), function (b) {
        b.addEventListener('click', function () {
          var item = S.stockItem(b.getAttribute('data-share'));
          if (!item) return;
          ui.confirm({ title: '放入共享池', text: '把 ' + item.serial + ' 放入共享池？共享池设备只读，任何人的实例都可取用。', ok: '放入共享池' }).then(function (ok) {
            if (!ok) return;
            var r = S.shareDevice(item.id);
            if (!r.ok) ui.toast(r.error, 'err'); else ui.toast('已把 ' + item.serial + ' 放入共享池', 'ok');
          });
        });
      });
      Array.prototype.forEach.call(body.querySelectorAll('[data-unshare]'), function (b) {
        b.addEventListener('click', function () {
          var item = S.stockItem(b.getAttribute('data-unshare'));
          if (!item) return;
          var r = S.unshareDevice(item.id);
          if (!r.ok) ui.toast(r.error, 'err'); else ui.toast('已把 ' + item.serial + ' 移出共享池', 'ok');
        });
      });
    }

    render();
    return { title: '设备库', onchange: render };
  };
})();
