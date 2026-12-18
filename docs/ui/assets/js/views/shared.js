(function () {
  'use strict';
  var SY = window.SY, U = SY.util, D = SY.data, CFG = D.CONFIG, S = SY.store, SIM = SY.sim;
  var ui = SY.ui, esc = U.esc;

  var AREA_NAMES = { holding: '保持寄存器 (4x)', coil: '线圈 (0x)' };
  var SEM_NAMES = { Measurement: '测量', Setpoint: '设定值', Status: '状态', Quality: '质量' };

  function openInstanceModal(sceneId, onCreated) {
    var sc = S.scene(sceneId);
    if (!sc) { ui.toast('场景不存在或不可见', 'err'); return; }
    var u = S.me();
    var canShared = u.role === 'teacher' || u.role === 'admin';
    var students = S.state.accounts.filter(function (a) { return a.role === 'student' && a.status === 'active'; });
    var exp = S.expansionFor(sc);
    var summary = exp.ok
      ? '<div class="callout ok"><b>' + exp.components.length + ' 台设备</b> · ' + (exp.bindings.holding.length + exp.bindings.coil.length) + ' 个绑定点位 · ' + exp.groups.length + ' 个站号 · 约占用 1 个端口</div>'
      : '<div class="callout bad"><b>该场景当前无法展开：</b>' + exp.errors.map(esc).join('<br>') + '</div>';

    var body =
      '<div class="od-stack" style="--od-gap:14px">' +
        '<div class="modal-scene"><b>' + esc(sc.name) + '</b><span>' + (sc.builtIn ? '课程场景' : '自定义场景') + ' · ' + (sc.isPublic ? '公开' : '私有') + ' · 作者 ' + esc(ui.accountName(sc.author)) + '</span></div>' +
        summary +
        '<label class="field"><span class="label">实例名称</span><input class="input" id="oiName" maxlength="40" value="' + esc(sc.name) + '"></label>' +
        (canShared
          ? '<div class="od-stack" style="--od-gap:8px">' +
              '<label class="check"><input type="checkbox" id="oiShared"><span>共享一份（教师演示：多组学生看同一个实例，只读）</span></label>' +
              '<div id="oiPartWrap" hidden><div class="label">参与者（只读同看）</div><div class="check-grid">' +
                (students.length ? students.map(function (a) {
                  return '<label class="check"><input type="checkbox" class="oiPart" value="' + esc(a.username) + '"><span>' + esc(a.displayName) + ' <em class="mono">' + esc(a.username) + '</em></span></label>';
                }).join('') : '<span class="hint">暂无启用的学生账号</span>') +
              '</div></div>' +
            '</div>'
          : '') +
        '<label class="check"><input type="checkbox" id="oiSubnet"><span>声明参与者与实例同网段（10.0.24.0/24）</span></label>' +
        '<div class="err-text" id="oiErr" role="alert" hidden></div>' +
      '</div>';
    var foot = '<button type="button" class="btn ghost" data-cancel>取消</button><button type="button" class="btn primary" data-ok>创建实例</button>';

    ui.modal({
      title: '用场景开一个实例', width: 560, body: body, foot: foot,
      onMount: function (el, close) {
        var shared = el.querySelector('#oiShared');
        var partWrap = el.querySelector('#oiPartWrap');
        var err = el.querySelector('#oiErr');
        if (shared) shared.addEventListener('change', function () { partWrap.hidden = !shared.checked; });
        el.querySelector('[data-cancel]').addEventListener('click', function () { close(); });
        el.querySelector('[data-ok]').addEventListener('click', function () {
          err.hidden = true;
          var parts = [];
          Array.prototype.forEach.call(el.querySelectorAll('.oiPart:checked'), function (c) { parts.push(c.value); });
          var res = S.createRun(sceneId, {
            name: el.querySelector('#oiName').value,
            mode: shared && shared.checked ? 'shared' : 'independent',
            participants: parts,
            sameSubnet: el.querySelector('#oiSubnet').checked
          });
          if (!res.ok) { err.textContent = res.error || '创建失败'; err.hidden = false; return; }
          close();
          ui.toast('实例已创建 · 端口 ' + res.run.port + (res.run.mode === 'shared' ? ' · 共享一份' : ''), 'ok');
          if (onCreated) onCreated(res.run.id);
        });
      }
    });
  }

  function wiringBindings(exp) {
    var out = [];
    ['holding', 'coil'].forEach(function (area) {
      (exp.bindings[area] || []).forEach(function (b) {
        out.push(b);
      });
    });
    return out;
  }

  function wiringObject(run, exp) {
    return {
      runId: run.id,
      runName: run.name,
      scene: exp.sceneName,
      generatedAt: U.isoAt(run.simTime || 0),
      note: '接线单不含任何凭据；口令与令牌请另行获取。',
      modbus: { host: CFG.publicHost, port: run.port, pool: CFG.portPool.join('–'), unitHint: '站号见 groups[].station' },
      mqtt: { host: CFG.publicHost, port: CFG.mqttPort, topicPrefix: CFG.mqttTopicPrefix + '/' + run.id, heartbeatSeconds: CFG.mqttHeartbeatSeconds },
      groups: (exp.groups || []).map(function (g) { return { station: g.station, key: g.key, type: g.type, displayName: g.displayName, source: g.source, components: g.components }; }),
      components: (exp.components || []).map(function (c) {
        return { key: c.key, title: c.title, type: c.type, model: c.model, station: c.station, source: c.source, serial: c.serial, addressable: c.addressable, label: c.label };
      }),
      bindings: wiringBindings(exp).map(function (b) {
        return {
          component: b.component, componentTitle: b.componentTitle, station: b.station, tag: b.tag, tagDisplay: b.tagDisplay,
          semantic: b.semantic, area: b.area, address: b.address, offset: b.offset, wordCount: b.width,
          byteOrder: b.dataType === 'UInt32' ? 'ABCD' : '',
          dataType: b.dataType, scale: b.scale, unit: b.unit, access: b.access, writable: b.access !== 'Read'
        };
      })
    };
  }

  function csvCell(v) { v = v == null ? '' : String(v); if (/[",\n]/.test(v)) return '"' + v.replace(/"/g, '""') + '"'; return v; }

  function wiringCSV(run, exp) {
    var head = ['站号', '设备Key', '设备', '点位', '显示名', '语义', '区域', '显示地址', '零基偏移', '占用字数', '数据类型', '字序', '倍率', '单位', '读写'];
    var rows = [head.join(',')];
    wiringBindings(exp).forEach(function (b) {
      rows.push([
        b.station, b.component, b.componentTitle, b.tag, b.tagDisplay, SEM_NAMES[b.semantic] || b.semantic,
        b.area === 'coil' ? 'coil' : 'holding', b.address, b.offset, b.width, b.dataType,
        b.dataType === 'UInt32' ? 'ABCD' : '', b.scale, b.unit, b.access
      ].map(csvCell).join(','));
    });
    return '\ufeff' + rows.join('\r\n');
  }

  function areaName(a) { return AREA_NAMES[a] || a; }
  function semName(s) { return SEM_NAMES[s] || s; }

  SY.vshared = {
    openInstanceModal: openInstanceModal, wiringObject: wiringObject, wiringCSV: wiringCSV,
    wiringBindings: wiringBindings, areaName: areaName, semName: semName
  };
})();
