(function () {
  'use strict';
  var SY = window.SY, U = SY.util, D = SY.data, CFG = D.CONFIG, S = SY.store, SIM = SY.sim, esc = U.esc;
  var ui = SY.ui, vs = SY.vshared;

  function sceneCard(sc) {
    var exp = S.expansionFor(sc);
    var editable = S.canEditScene(sc);
    var bindCount = exp.bindings.holding.length + exp.bindings.coil.length;
    var chips = sc.devices.map(function (d) {
      var meta = D.DEVICE_TYPES[d.type];
      return '<span class="chip">' + esc(meta ? meta.displayName : d.type) + ' <b>×' + (Number(d.count) || 0) + '</b>' + (d.source === 'stock' ? ' <em>库存</em>' : '') + '</span>';
    }).join('');
    return '<article class="scene-card' + (exp.ok ? '' : ' has-err') + '">' +
      '<div class="scene-card-head"><div class="scene-card-title"><h3>' + esc(sc.name) + '</h3>' +
        '<div class="badges">' +
          (sc.isPublic ? '<span class="badge signal">公开</span>' : '<span class="badge muted">私有</span>') +
          (sc.builtIn ? '<span class="badge violet">课程场景</span>' : '') +
        '</div></div></div>' +
      '<p class="scene-desc clamp-3">' + esc(sc.description || '（没有填写说明）') + '</p>' +
      '<div class="chips">' + chips + '</div>' +
      '<div class="scene-state ' + (exp.ok ? 'ok' : 'bad') + '">' +
        (exp.ok
          ? '<span class="mono">' + exp.components.length + '</span> 台设备 · <span class="mono">' + bindCount + '</span> 个绑定点位 · <span class="mono">' + exp.groups.length + '</span> 个站号'
          : '当前无法展开：' + esc(exp.errors[0] || '未知错误')) +
      '</div>' +
      '<div class="scene-foot"><div class="scene-author"><span class="avatar sm">' + esc(ui.accountName(sc.author).slice(0, 1)) + '</span>' +
        '<span class="sub">' + esc(ui.accountName(sc.author)) + ' · 更新于 ' + esc((sc.updatedAt || '').slice(5)) + '</span></div>' +
        '<div class="scene-actions">' +
          '<button class="btn primary sm" type="button" data-open="' + esc(sc.id) + '">开实例</button>' +
          '<a class="btn ghost sm" href="#/scenes/' + esc(sc.id) + '">详情</a>' +
          (editable ? '<a class="btn ghost sm" href="#/scenes/' + esc(sc.id) + '/edit">编辑</a>' : '') +
          (editable ? '<button class="btn ghost sm danger-text" type="button" data-del="' + esc(sc.id) + '">删除</button>' : '') +
        '</div></div>' +
    '</article>';
  }

  function bindEvents(host) {
    Array.prototype.forEach.call(host.querySelectorAll('[data-open]'), function (b) {
      b.addEventListener('click', function () {
        vs.openInstanceModal(b.getAttribute('data-open'), function (id) { ui.navigate('/runs/' + id); });
      });
    });
    Array.prototype.forEach.call(host.querySelectorAll('[data-del]'), function (b) {
      b.addEventListener('click', function () {
        var sc = S.scene(b.getAttribute('data-del'));
        if (!sc) return;
        ui.confirm({ title: '删除场景', text: '确定删除场景《' + sc.name + '》？还有未停止实例在用的场景不能删除。', ok: '删除', danger: true }).then(function (ok) {
          if (!ok) return;
          var r = S.deleteScene(sc.id);
          if (!r.ok) ui.toast(r.error, 'err'); else ui.toast('已删除场景《' + sc.name + '》', 'ok');
        });
      });
    });
  }

  /* ------------------------------------------------------------------ */
  /* Scene library                                                       */
  /* ------------------------------------------------------------------ */
  SY.views.scenes = function (host) {
    var u = S.me();
    var all = S.state.scenes.slice();
    var pub = all.filter(function (sc) { return sc.isPublic && S.canViewScene(sc); });
    var mine = all.filter(function (sc) { return sc.author === u.username; });
    var others = u.role === 'admin' ? all.filter(function (sc) { return !sc.isPublic && sc.author !== u.username; }) : [];

    function section(title, sub, list) {
      return '<section class="scene-section"><div class="section-head"><h3 class="section-title">' + esc(title) + '</h3>' +
        '<span class="section-sub">' + esc(sub) + ' · ' + list.length + ' 个</span></div>' +
        (list.length
          ? '<div class="scene-grid">' + list.map(sceneCard).join('') + '</div>'
          : '<div class="empty sm"><div class="empty-title">这里还没有场景</div></div>') +
        '</section>';
    }

    host.innerHTML =
      '<div class="page">' +
        '<div class="page-head"><div><h2 class="page-title">场景库</h2>' +
          '<p class="page-sub">场景是过程底座 + 设备清单的模板。每次「开实例」都会按它展开一份独立副本：生成站号、分配寄存器、按库存取母本。</p></div>' +
          '<div class="page-actions"><a class="btn primary" href="#/scenes/new">' + ui.icon('plus') + '<span>新建场景</span></a></div></div>' +
        section('公开场景', '所有登录用户可见，可用来开实例', pub) +
        section('我的场景', '你创建的场景，可编辑与删除', mine) +
        (others.length ? section('其他私有场景', '仅管理员可见', others) : '') +
      '</div>';
    bindEvents(host);
    return { title: '场景库' };
  };

  /* ------------------------------------------------------------------ */
  /* Scene detail                                                        */
  /* ------------------------------------------------------------------ */
  function bindingsTable(list, emptyText, showStation) {
    if (!list.length) return '<div class="hint pad">' + esc(emptyText) + '</div>';
    return '<div class="table-wrap"><table class="data"><thead><tr>' +
      '<th>显示地址</th><th>区</th>' + (showStation ? '<th>站号</th>' : '') + '<th>设备</th><th>点位</th><th>数据类型</th><th>倍率 / 单位</th><th>读写</th><th>分配</th>' +
      '</tr></thead><tbody>' + list.map(function (b) {
        return '<tr>' +
          '<td class="mono strong">' + esc(b.address) + '</td>' +
          '<td>' + esc(vs.areaName(b.area)) + '</td>' +
          (showStation ? '<td class="mono">' + b.station + '</td>' : '') +
          '<td>' + esc(b.componentTitle) + ' <span class="sub mono">' + esc(b.component) + '</span></td>' +
          '<td>' + esc(b.tagDisplay) + ' <span class="sub mono">' + esc(b.tag) + '</span></td>' +
          '<td class="mono">' + esc(b.dataType) + (b.width > 1 ? ' <span class="sub">×' + b.width + ' 字</span>' : '') + '</td>' +
          '<td class="mono">' + b.scale + (b.unit ? ' · ' + esc(b.unit) : '') + '</td>' +
          '<td>' + (b.access === 'Read' ? '<span class="muted">只读</span>' : '<span class="chip write">可写</span>') + ' <span class="sub">' + esc(vs.semName(b.semantic)) + '</span></td>' +
          '<td>' + (b.fixed ? '<span class="badge violet">固定</span>' : '<span class="badge muted">自动</span>') + '</td>' +
        '</tr>';
      }).join('') + '</tbody></table></div>';
  }

  SY.views.sceneDetail = function (host, params) {
    var sc = S.scene(params.id);
    if (!sc || !S.canViewScene(sc)) {
      host.innerHTML = '<div class="page"><div class="empty"><div class="empty-title">场景不存在或不可见</div>' +
        '<div class="empty-sub">私有场景只对作者本人与管理员可见。</div><div class="empty-act"><a class="btn primary" href="#/scenes">返回场景库</a></div></div></div>';
      return { title: '场景不存在' };
    }
    var exp = S.expansionFor(sc);
    var editable = S.canEditScene(sc);
    var showStation = S.role() !== 'student';
    var pp = sc.processParams || D.defaultProcessParams();
    var od = pp.outdoor || {};
    var groupsHtml = sc.devices.map(function (g) {
      var meta = D.DEVICE_TYPES[g.type];
      return '<span class="chip">' + esc(meta ? meta.displayName : g.type) + ' <b>×' + g.count + '</b>' + (g.source === 'stock' ? ' <em>库存</em>' : ' <em>生成</em>') + (g.addressable === false ? ' <em>不寻址</em>' : '') + '</span>';
    }).join('');

    var compRows = exp.components.map(function (c) {
      return '<tr><td><span class="comp-ico">' + ui.deviceIcon(c.icon) + '</span></td>' +
        '<td><b>' + esc(c.title) + '</b><div class="sub mono">' + esc(c.key) + ' · ' + esc(c.type) + '</div></td>' +
        (showStation ? '<td class="mono">' + c.station + '</td>' : '') +
        '<td>' + (c.source === 'stock' ? '<span class="badge signal">库存</span>' : '<span class="badge muted">生成</span>') + '</td>' +
        '<td class="mono">' + esc(c.serial) + '</td>' +
        '<td>' + (c.addressable ? '<span class="ok-text">可寻址</span>' : '<span class="muted">仅控制台 / MQTT</span>') + '</td></tr>';
    }).join('');

    var faults = sc.scriptFaults || [];
    var faultHtml = faults.length
      ? '<div class="table-wrap"><table class="data"><thead><tr><th>设备 · 点位</th><th>类型</th><th>仿真时间窗</th><th>幅值</th><th>备注</th></tr></thead><tbody>' +
        faults.map(function (f) {
          var k = D.FAULT_KINDS[f.kind] || { name: f.kind };
          return '<tr><td class="mono">' + esc(f.component) + '.' + esc(f.tag) + '</td><td>' + esc(k.name) + ' <span class="sub">' + esc(f.kind) + '</span></td>' +
            '<td class="mono">' + f.startSeconds + ' – ' + (f.endSeconds == null ? '∞' : f.endSeconds) + ' s</td>' +
            '<td class="mono">' + (k.amplitude ? f.amplitude + (k.ampUnit || '') : '—') + '</td><td>' + esc(f.note || '') + '</td></tr>';
        }).join('') + '</tbody></table></div>'
      : '<div class="hint pad">本场景没有剧本故障。</div>';

    host.innerHTML =
      '<div class="page">' +
        '<div class="crumb"><a class="link sub" href="#/scenes">← 场景库</a></div>' +
        '<div class="page-head"><div><h2 class="page-title">' + esc(sc.name) + ' ' +
          (sc.isPublic ? '<span class="badge signal">公开</span>' : '<span class="badge muted">私有</span>') +
          (sc.builtIn ? ' <span class="badge violet">课程场景</span>' : '') + '</h2>' +
          '<p class="page-sub">' + esc(sc.description || '（没有填写说明）') + '</p>' +
          '<div class="meta-line sub">作者 ' + esc(ui.accountName(sc.author)) + ' · 创建于 ' + esc(sc.createdAt || '—') + ' · 更新于 ' + esc(sc.updatedAt || '—') + '</div></div>' +
          '<div class="page-actions">' +
            '<button class="btn primary" type="button" id="sdOpen">' + ui.icon('play') + '<span>开实例</span></button>' +
            (editable ? '<a class="btn ghost" href="#/scenes/' + esc(sc.id) + '/edit">编辑场景</a>' : '') +
            (editable ? '<button class="btn ghost danger-text" type="button" id="sdDel">删除</button>' : '') +
          '</div></div>' +
        (!exp.ok ? '<div class="callout bad"><b>展开校验未通过：</b><ul class="err-list">' + exp.errors.map(function (e) { return '<li>' + esc(e) + '</li>'; }).join('') + '</ul></div>' : '') +
        '<div class="callout info">点表由 <b>设备组</b> 展开：站号按设备组顺序 1…n 分配，固定绑定先占位，其余点位按首次适配自动排布。站号只在实例的连接指南里出现。</div>' +
        '<div class="detail-grid">' +
          '<div class="od-stack" style="--od-gap:16px">' +
            '<section class="panel"><div class="panel-head"><h3 class="panel-title">设备清单</h3><span class="sub">' + exp.components.length + ' 台 · ' + (exp.groups || []).length + ' 组</span></div>' +
              '<div class="panel-body"><div class="chips">' + groupsHtml + '</div></div>' +
              (compRows
                ? '<div class="table-wrap"><table class="data"><thead><tr><th></th><th>设备</th>' + (showStation ? '<th>站号</th>' : '') + '<th>来源</th><th>序列号</th><th>寻址</th></tr></thead><tbody>' + compRows + '</tbody></table></div>'
                : '<div class="hint pad">没有成功展开的设备。</div>') +
            '</section>' +
            '<section class="panel"><div class="panel-head"><h3 class="panel-title">保持寄存器 · 4xxxx</h3><span class="sub">' + exp.bindings.holding.length + ' 个点位</span></div>' +
              '<div class="panel-body flush">' + bindingsTable(exp.bindings.holding, '没有保持寄存器点位。', showStation) + '</div></section>' +
            '<section class="panel"><div class="panel-head"><h3 class="panel-title">线圈 · 0xxxx</h3><span class="sub">' + exp.bindings.coil.length + ' 个点位</span></div>' +
              '<div class="panel-body flush">' + bindingsTable(exp.bindings.coil, '没有线圈点位（风机、遮阳帘、加热器、喷淋阀、补光灯的启停才占线圈）。', showStation) + '</div></section>' +
            '<section class="panel"><div class="panel-head"><h3 class="panel-title">剧本故障</h3><span class="sub">' + faults.length + ' 条</span></div>' +
              '<div class="panel-body flush">' + faultHtml + '</div></section>' +
          '</div>' +
          '<div class="od-stack" style="--od-gap:16px">' +
            '<section class="panel"><div class="panel-head"><h3 class="panel-title">温室过程参数</h3></div><div class="panel-body"><div class="kv-grid">' +
              kv('初始温度', pp.initialTemperature + ' ℃') + kv('初始湿度', pp.initialHumidity + ' %RH') + kv('初始 CO₂', pp.initialCo2 + ' ppm') +
              kv('室外模式', pp.outdoorMode === 'diurnal' ? '日变化' : '恒定') +
              kv('室外气温', od.temperature + ' ℃') + kv('室外光照', od.light + ' lux') +
              kv('室外湿度', od.humidity + ' %RH') + kv('室外 CO₂', od.co2 + ' ppm') +
              kv('有效热容 C_th', pp.heatCapacity + ' J/K') + kv('散热系数 UA', pp.ua + ' W/K') + kv('采光面积 A', pp.collectArea + ' m²') +
            '</div></div></section>' +
            '<div class="callout info"><b>站号提示：</b>学生侧点表不显示站号，站号只在运行实例的「连接指南」里给出；同一场景展开出的每个实例都有独立的端口与凭据。</div>' +
          '</div>' +
        '</div>' +
      '</div>';

    function kv(k, v) { return '<div class="kv"><span class="kv-k">' + esc(k) + '</span><span class="kv-v mono">' + esc(v) + '</span></div>'; }

    host.querySelector('#sdOpen').addEventListener('click', function () {
      vs.openInstanceModal(sc.id, function (id) { ui.navigate('/runs/' + id); });
    });
    var del = host.querySelector('#sdDel');
    if (del) del.addEventListener('click', function () {
      ui.confirm({ title: '删除场景', text: '确定删除场景《' + sc.name + '》？还有未停止实例在用的场景不能删除。', ok: '删除', danger: true }).then(function (ok) {
        if (!ok) return;
        var r = S.deleteScene(sc.id);
        if (!r.ok) ui.toast(r.error, 'err'); else { ui.toast('已删除场景《' + sc.name + '》', 'ok'); ui.navigate('/scenes'); }
      });
    });
    return { title: sc.name };
  };

  SY.views.forbidden = function (host, params) {
    host.innerHTML = '<div class="page"><div class="empty"><div class="empty-title">无权访问</div>' +
      '<div class="empty-sub">' + esc(params.msg || '你的角色没有访问该页面的权限。') + '</div>' +
      '<div class="empty-act"><a class="btn primary" href="#/home">返回工作台</a></div></div></div>';
    return { title: '无权访问' };
  };

  SY.views.notFound = function (host) {
    host.innerHTML = '<div class="page"><div class="empty"><div class="empty-title">页面不存在</div>' +
      '<div class="empty-sub">地址可能写错了，或者页面已经移到别处。</div>' +
      '<div class="empty-act"><a class="btn primary" href="#/home">返回工作台</a></div></div></div>';
    return { title: '页面不存在' };
  };
})();
