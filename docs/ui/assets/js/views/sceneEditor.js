(function () {
  'use strict';
  var SY = window.SY, U = SY.util, D = SY.data, CFG = D.CONFIG, S = SY.store, SIM = SY.sim, esc = U.esc;
  var ui = SY.ui;

  function getPath(o, path) {
    return path.split('.').reduce(function (a, k) { return a == null ? undefined : a[k]; }, o);
  }
  function setPath(o, path, v) {
    var ks = path.split('.');
    var cur = o;
    for (var i = 0; i < ks.length - 1; i++) cur = cur[ks[i]];
    cur[ks[ks.length - 1]] = v;
  }
  function nint(v, def) { var n = parseInt(v, 10); return isFinite(n) ? n : def; }

  function draftFromScene(sc) {
    var base = D.defaultProcessParams();
    var pp = Object.assign(base, U.deepClone(sc.processParams || {}));
    pp.outdoor = Object.assign({ temperature: 20, light: 60000, humidity: 60, co2: 420 }, pp.outdoor || {});
    return {
      id: sc.id, name: sc.name, description: sc.description || '', isPublic: !!sc.isPublic, processParams: pp,
      devices: (sc.devices || []).map(function (g) {
        var count = Math.max(1, Math.min(8, nint(g.count, 1)));
        var meta = D.DEVICE_TYPES[g.type] || { shortName: 'dev' };
        var labels = [], perDevice = [], params = {};
        for (var i = 0; i < count; i++) {
          labels.push((g.labels || [])[i] || '');
          perDevice.push(Object.assign({}, (g.perDevice || [])[i] || {}));
        }
        Object.keys(g.params || {}).forEach(function (k) { params[k] = g.params[k]; });
        return { key: g.key || meta.shortName, type: g.type, count: count, source: g.source === 'stock' ? 'stock' : 'generated', addressable: g.addressable !== false, labels: labels, params: params, perDevice: perDevice };
      }),
      fixedBindings: (sc.fixedBindings || []).map(function (f) { return { component: f.component, tag: f.tag, area: f.area || '', offset: f.offset }; }),
      scriptFaults: (sc.scriptFaults || []).map(function (f) {
        return { component: f.component, tag: f.tag, kind: f.kind, startSeconds: f.startSeconds, endSeconds: f.endSeconds == null ? '' : f.endSeconds, amplitude: f.amplitude == null ? '' : f.amplitude, note: f.note || '' };
      })
    };
  }

  function newDraft() {
    return {
      id: null, name: '', description: '', isPublic: false, processParams: D.defaultProcessParams(),
      devices: [{ key: 'th', type: 'TempHumiditySensor', count: 1, source: 'generated', addressable: true, labels: ['中央'], params: {}, perDevice: [{}] }],
      fixedBindings: [], scriptFaults: []
    };
  }

  function compList(draft) {
    var usedKeys = {}, usedComps = {}, out = [];
    draft.devices.forEach(function (g, gi) {
      var meta = D.DEVICE_TYPES[g.type];
      if (!meta) return;
      var count = Math.max(1, Math.min(8, nint(g.count, 1)));
      var base = String(g.key || meta.shortName).replace(/[^a-zA-Z0-9_]/g, '') || meta.shortName;
      function keysOf(k) { var a = []; for (var i = 0; i < count; i++) a.push(SIM.compKey(k, i)); return a; }
      var key = base, n = 2;
      while (usedKeys[key] || keysOf(key).some(function (k) { return usedComps[k]; })) key = base + '_' + (n++);
      usedKeys[key] = true;
      keysOf(key).forEach(function (k) { usedComps[k] = true; });
      var labels = g.labels || [];
      for (var i = 0; i < count; i++) {
        var lab = String(labels[i] == null ? '' : labels[i]).trim();
        out.push({
          key: SIM.compKey(key, i), groupIndex: gi, index: i, type: g.type,
          addressable: g.addressable !== false && meta.addressable !== false,
          title: meta.displayName + (lab ? ' · ' + lab : (i > 0 ? ' ' + (i + 1) : ''))
        });
      }
    });
    return out;
  }

  function cleanDraft(d) {
    return {
      name: d.name, description: d.description, isPublic: !!d.isPublic, processParams: U.deepClone(d.processParams),
      devices: d.devices.map(function (g) {
        var count = Math.max(1, Math.min(8, nint(g.count, 1)));
        var params = {};
        Object.keys(g.params || {}).forEach(function (k) { var v = g.params[k]; if (v !== '' && v != null) params[k] = v; });
        var labels = [], perDevice = [];
        for (var i = 0; i < count; i++) {
          labels.push((g.labels || [])[i] || '');
          var src = (g.perDevice || [])[i] || {}, pd = {};
          Object.keys(src).forEach(function (k) { var v = src[k]; if (v !== '' && v != null) pd[k] = v; });
          perDevice.push(pd);
        }
        return { key: g.key, type: g.type, count: count, source: g.source, addressable: !!g.addressable, labels: labels, params: params, perDevice: perDevice };
      }),
      fixedBindings: d.fixedBindings.map(function (f) {
        var o = { component: f.component, tag: f.tag, offset: f.offset };
        if (f.area) o.area = f.area;
        return o;
      }),
      scriptFaults: d.scriptFaults.map(function (f) {
        var o = { component: f.component, tag: f.tag, kind: f.kind, startSeconds: f.startSeconds, endSeconds: f.endSeconds === '' || f.endSeconds == null ? null : f.endSeconds, note: f.note || '' };
        if (f.amplitude !== '' && f.amplitude != null) o.amplitude = f.amplitude;
        return o;
      })
    };
  }

  function bindableTags(type) {
    var meta = D.DEVICE_TYPES[type];
    if (!meta) return [];
    return meta.tags.filter(function (t) { return t.bind && !t.optional; });
  }
  function measurementTags(type) {
    var meta = D.DEVICE_TYPES[type];
    if (!meta) return [];
    return meta.tags.filter(function (t) { return t.semantic === 'Measurement'; });
  }
  function paramValue(v) { return v == null ? '' : String(v); }

  SY.views.sceneEditor = function (host, params) {
    var editing = params.id || null;
    var draft;
    if (editing) {
      var sc = S.scene(editing);
      if (!sc || !S.canEditScene(sc)) {
        host.innerHTML = '<div class="page"><div class="empty"><div class="empty-title">场景不存在或不可编辑</div>' +
          '<div class="empty-sub">只有场景作者可以修改；其他用户的私有场景视为不存在。</div>' +
          '<div class="empty-act"><a class="btn primary" href="#/scenes">返回场景库</a></div></div></div>';
        return { title: '编辑场景' };
      }
      draft = draftFromScene(sc);
    } else {
      draft = newDraft();
    }

    function render() {
      var pp = draft.processParams, od = pp.outdoor || (pp.outdoor = {});
      var comps = compList(draft);
      var addrComps = comps.filter(function (c) { return c.addressable; });
      var sensorComps = comps.filter(function (c) { return D.DEVICE_TYPES[c.type] && D.DEVICE_TYPES[c.type].category === '传感器'; });

      function opt(v, label, cur) { return '<option value="' + esc(v) + '"' + (String(cur) === String(v) ? ' selected' : '') + '>' + esc(label) + '</option>'; }

      /* process section */
      var procHtml =
        '<div class="form-grid cols-4">' +
          fld('初始温度 (℃)', '<input class="input" type="number" step="0.1" data-path="processParams.initialTemperature" value="' + esc(paramValue(pp.initialTemperature)) + '">') +
          fld('初始湿度 (%RH)', '<input class="input" type="number" step="0.1" data-path="processParams.initialHumidity" value="' + esc(paramValue(pp.initialHumidity)) + '">') +
          fld('初始 CO₂ (ppm)', '<input class="input" type="number" step="1" data-path="processParams.initialCo2" value="' + esc(paramValue(pp.initialCo2)) + '">') +
          fld('室外条件模式', '<select class="select" data-path="processParams.outdoorMode" data-rerender>' + opt('constant', '恒定', pp.outdoorMode) + opt('diurnal', '日变化（T=18+8·sin，光照半正弦）', pp.outdoorMode) + '</select>') +
        '</div>' +
        '<div class="form-grid cols-4">' +
          fld('室外气温 (℃)', '<input class="input" type="number" step="0.1" data-path="processParams.outdoor.temperature" value="' + esc(paramValue(od.temperature)) + '"' + (pp.outdoorMode === 'diurnal' ? ' disabled' : '') + '>') +
          fld('室外光照 (lux)', '<input class="input" type="number" step="1000" data-path="processParams.outdoor.light" value="' + esc(paramValue(od.light)) + '"' + (pp.outdoorMode === 'diurnal' ? ' disabled' : '') + '>') +
          fld('室外湿度 (%RH)', '<input class="input" type="number" step="1" data-path="processParams.outdoor.humidity" value="' + esc(paramValue(od.humidity)) + '">') +
          fld('室外 CO₂ (ppm)', '<input class="input" type="number" step="1" data-path="processParams.outdoor.co2" value="' + esc(paramValue(od.co2)) + '">') +
        '</div>' +
        '<div class="form-grid cols-3">' +
          fld('有效热容 C_th (J/K)', '<input class="input" type="number" step="500" data-path="processParams.heatCapacity" value="' + esc(paramValue(pp.heatCapacity)) + '">') +
          fld('围护散热系数 UA (W/K)', '<input class="input" type="number" step="1" data-path="processParams.ua" value="' + esc(paramValue(pp.ua)) + '">') +
          fld('采光面积 A (m²)', '<input class="input" type="number" step="0.1" data-path="processParams.collectArea" value="' + esc(paramValue(pp.collectArea)) + '">') +
        '</div>' +
        '<div class="hint">步长固定 0.1 s、按整秒推进；起始仿真时刻 08:00:00。' + (pp.outdoorMode === 'diurnal' ? '日变化模式下室外气温与光照由公式给出，温度与光照输入框不生效。' : '') + '</div>';

      /* devices */
      var devHtml = draft.devices.map(function (g, gi) {
        var meta = D.DEVICE_TYPES[g.type] || { displayName: g.type, params: [], shortName: 'dev' };
        var count = Math.max(1, Math.min(8, nint(g.count, 1)));
        var perRows = '';
        for (var i = 0; i < count; i++) {
          g.labels = g.labels || []; g.perDevice = g.perDevice || [];
          if (g.labels[i] == null) g.labels[i] = '';
          if (!g.perDevice[i]) g.perDevice[i] = {};
          perRows += '<div class="dev-line"><span class="mono g-idx">' + esc(SIM.compKey(String(g.key || meta.shortName).replace(/[^a-zA-Z0-9_]/g, '') || meta.shortName, i)) + '</span>' +
            '<input class="input" data-path="devices.' + gi + '.labels.' + i + '" maxlength="12" placeholder="位置标签（如 中央 / 近风口）" value="' + esc(g.labels[i]) + '">' +
            (g.type === 'TempHumiditySensor'
              ? '<input class="input sm-input" type="number" step="0.1" data-path="devices.' + gi + '.perDevice.' + i + '.calibrationTemperature" placeholder="温度校准偏差" value="' + esc(paramValue(g.perDevice[i].calibrationTemperature)) + '" title="温度校准偏差 (℃)，留空用默认 0">' +
                '<input class="input sm-input" type="number" step="0.1" data-path="devices.' + gi + '.perDevice.' + i + '.calibrationHumidity" placeholder="湿度校准偏差" value="' + esc(paramValue(g.perDevice[i].calibrationHumidity)) + '" title="湿度校准偏差 (%RH)，留空用默认 0">' +
                '<select class="select sm-select" data-path="devices.' + gi + '.perDevice.' + i + '.exposeQuality" title="暴露质量镜像点"><option value="">质量镜像：默认</option>' + opt('0', '不暴露', g.perDevice[i].exposeQuality) + opt('1', '暴露质量镜像点', g.perDevice[i].exposeQuality) + '</select>'
              : '') +
            '</div>';
        }
        var paramInputs = meta.params.map(function (p) {
          var v = g.params ? g.params[p.name] : '';
          if (p.kind === 'enum') {
            return fld(p.displayName, '<select class="select" data-path="devices.' + gi + '.params.' + p.name + '"><option value="">默认</option>' +
              p.options.map(function (o) { return opt(o, o === '0' ? '0（否）' : '1（是）', v == null ? '' : v); }).join('') + '</select>');
          }
          return fld(p.displayName + (p.unit ? ' (' + p.unit + ')' : ''), '<input class="input" type="number" step="any" data-path="devices.' + gi + '.params.' + p.name + '" placeholder="默认 ' + esc(p.default) + '" value="' + esc(paramValue(v)) + '">');
        }).join('');

        return '<div class="group-card">' +
          '<div class="group-head">' +
            '<span class="g-no mono">' + U.pad(gi + 1, 2) + '</span>' +
            '<select class="select" data-path="devices.' + gi + '.type" data-rerender aria-label="设备类型">' +
              D.SCENE_TYPE_ORDER.map(function (t) { return opt(t, D.DEVICE_TYPES[t].displayName + ' · ' + D.DEVICE_TYPES[t].model, g.type); }).join('') +
            '</select>' +
            '<label class="inline-field"><span>数量</span><input class="input sm-input" type="number" min="1" max="8" data-path="devices.' + gi + '.count" data-count="' + gi + '" value="' + count + '"></label>' +
            '<select class="select" data-path="devices.' + gi + '.source" data-rerender aria-label="来源">' +
              opt('generated', '现场生成', g.source) + opt('stock', '取自库存母本', g.source) + '</select>' +
            '<label class="check"><input type="checkbox" data-path="devices.' + gi + '.addressable"' + (g.addressable !== false ? ' checked' : '') + '><span>寻址（占站号与寄存器）</span></label>' +
            '<button class="btn ghost sm danger-text" type="button" data-act="del-dev" data-i="' + gi + '">移除</button>' +
          '</div>' +
          '<div class="group-body">' +
            '<div class="group-sub">' +
              '<label class="inline-field"><span>设备组别名（首台 key）</span><input class="input sm-input mono" data-path="devices.' + gi + '.key" value="' + esc(g.key || '') + '" placeholder="' + esc(meta.shortName) + '"></label>' +
              '<span class="hint">' + esc(meta.desc || '') + '</span>' +
            '</div>' +
            (g.type === 'TempHumiditySensor' ? '<div class="dev-hint hint">每台设备可单独填位置标签、校准偏差与是否暴露质量镜像点；留空表示使用默认值。</div>' : '<div class="hint">位置标签会显示在组件标题上；同一组多台设备按 key、key2、key3… 命名。</div>') +
            '<div class="dev-lines">' + perRows + '</div>' +
            '<details class="details"><summary>本组统一参数覆盖（留空使用默认值）</summary><div class="form-grid cols-4">' + paramInputs + '</div></details>' +
          '</div>' +
        '</div>';
      }).join('') || '<div class="hint pad">还没有设备组，点下方「添加设备组」。</div>';

      /* fixed bindings */
      var fbHtml = draft.fixedBindings.map(function (fb, fi) {
        var c = null;
        for (var k = 0; k < addrComps.length; k++) if (addrComps[k].key === fb.component) { c = addrComps[k]; break; }
        var tags = c ? bindableTags(c.type) : [];
        var ts = null;
        for (var t = 0; t < tags.length; t++) if (tags[t].name === fb.tag) { ts = tags[t]; break; }
        if (!ts && tags.length) { ts = tags[0]; fb.tag = ts.name; }
        var area = fb.area || (ts ? ts.bind.area : 'holding');
        var off = nint(fb.offset, 0);
        var label = ts && isFinite(off) ? SIM.addrLabel(area, Math.max(0, off)) : '—';
        return '<div class="fb-row">' +
          '<select class="select" data-path="fixedBindings.' + fi + '.component" data-rerender aria-label="设备">' +
            (addrComps.length ? addrComps.map(function (x) { return opt(x.key, x.title + '（' + x.key + '）', fb.component); }).join('') : '<option value="">无可寻址设备</option>') +
          '</select>' +
          '<select class="select" data-path="fixedBindings.' + fi + '.tag" data-rerender aria-label="点位">' +
            (tags.length ? tags.map(function (x) { return opt(x.name, x.displayName + '（' + x.name + '）', fb.tag); }).join('') : '<option value="">—</option>') +
          '</select>' +
          '<select class="select" data-path="fixedBindings.' + fi + '.area" data-rerender aria-label="区域">' + opt('holding', '保持寄存器', area) + opt('coil', '线圈', area) + '</select>' +
          '<label class="inline-field"><span>零基偏移</span><input class="input sm-input" type="number" min="0" max="2000" step="1" data-path="fixedBindings.' + fi + '.offset" value="' + esc(paramValue(fb.offset)) + '"></label>' +
          '<span class="fb-preview mono">→ ' + esc(label) + '</span>' +
          '<button class="btn ghost sm danger-text" type="button" data-act="del-fb" data-i="' + fi + '">移除</button>' +
        '</div>';
      }).join('') || '<div class="hint pad">没有固定绑定：所有点位按首次适配自动分配。固定绑定用于把某个点位钉在指定地址（例如首课把 th3 钉在 40006）。</div>';

      /* script faults */
      var sfHtml = draft.scriptFaults.map(function (sf, si) {
        var c = null;
        for (var k = 0; k < sensorComps.length; k++) if (sensorComps[k].key === sf.component) { c = sensorComps[k]; break; }
        var tags = c ? measurementTags(c.type) : [];
        var ts = null;
        for (var t = 0; t < tags.length; t++) if (tags[t].name === sf.tag) { ts = tags[t]; break; }
        if (!ts && tags.length) { ts = tags[0]; sf.tag = ts.name; }
        var fk = D.FAULT_KINDS[sf.kind] || D.FAULT_KINDS.offline;
        return '<div class="sf-row">' +
          '<select class="select" data-path="scriptFaults.' + si + '.component" data-rerender aria-label="传感器">' +
            (sensorComps.length ? sensorComps.map(function (x) { return opt(x.key, x.title + '（' + x.key + '）', sf.component); }).join('') : '<option value="">无传感器</option>') +
          '</select>' +
          '<select class="select" data-path="scriptFaults.' + si + '.tag" data-rerender aria-label="测量点位">' +
            (tags.length ? tags.map(function (x) { return opt(x.name, x.displayName + '（' + x.name + '）', sf.tag); }).join('') : '<option value="">—</option>') +
          '</select>' +
          '<select class="select" data-path="scriptFaults.' + si + '.kind" data-rerender aria-label="故障类型">' +
            Object.keys(D.FAULT_KINDS).map(function (k) { return opt(k, D.FAULT_KINDS[k].name + ' · ' + k, sf.kind); }).join('') +
          '</select>' +
          '<label class="inline-field"><span>开始 (仿真秒)</span><input class="input sm-input" type="number" min="0" step="1" data-path="scriptFaults.' + si + '.startSeconds" value="' + esc(paramValue(sf.startSeconds)) + '"></label>' +
          '<label class="inline-field"><span>结束（空=不恢复）</span><input class="input sm-input" type="number" min="0" step="1" data-path="scriptFaults.' + si + '.endSeconds" value="' + esc(paramValue(sf.endSeconds)) + '"></label>' +
          (fk.amplitude ? '<label class="inline-field"><span>' + esc(fk.ampLabel) + ' ' + esc(fk.ampUnit || '') + '</span><input class="input sm-input" type="number" step="any" data-path="scriptFaults.' + si + '.amplitude" value="' + esc(paramValue(sf.amplitude)) + '" placeholder="' + fk.ampDefault + '"></label>' : '') +
          '<input class="input" data-path="scriptFaults.' + si + '.note" maxlength="40" placeholder="备注（如 近风口停测）" value="' + esc(sf.note || '') + '">' +
          '<button class="btn ghost sm danger-text" type="button" data-act="del-sf" data-i="' + si + '">移除</button>' +
        '</div>';
      }).join('') || '<div class="hint pad">没有剧本故障。剧本故障随场景保存，实例从仿真 0 秒起按时间窗自动触发。</div>';

      host.innerHTML =
        '<div class="page">' +
          '<div class="crumb"><a class="link sub" href="#' + (editing ? '/scenes/' + esc(editing) : '/scenes') + '">← ' + (editing ? '返回场景详情' : '场景库') + '</a></div>' +
          '<div class="page-head"><div><h2 class="page-title">' + (editing ? '编辑场景' : '新建场景') + '</h2>' +
            '<p class="page-sub">场景 = 温室过程参数 + 设备清单。保存时会校验数量、地址重叠与故障规则，并即时预览展开后的点表。</p></div>' +
            '<div class="page-actions"><a class="btn ghost" href="#' + (editing ? '/scenes/' + esc(editing) : '/scenes') + '">取消</a>' +
            '<button class="btn primary" type="button" id="edSaveTop">保存场景</button></div></div>' +
          '<div class="editor-grid">' +
            '<div class="od-stack" style="--od-gap:16px">' +
              '<section class="panel"><div class="panel-head"><h3 class="panel-title">基本信息</h3></div><div class="panel-body">' +
                '<div class="form-grid cols-2">' +
                  fld('场景名称', '<input class="input" data-path="name" maxlength="40" placeholder="例如 温室教学箱" value="' + esc(draft.name) + '">') +
                  '<div class="field"><span class="label">可见性</span><label class="check"><input type="checkbox" data-path="isPublic"' + (draft.isPublic ? ' checked' : '') + '><span>公开到场景库（所有登录用户可见并可开实例）</span></label><span class="hint">不勾选则仅作者可见（管理员也可管理）。</span></div>' +
                '</div>' +
                fld('场景说明', '<textarea class="textarea" data-path="description" maxlength="300" rows="2" placeholder="这个场景用来做什么、点表里有哪些要点">' + esc(draft.description) + '</textarea>') +
              '</div></section>' +
              '<section class="panel"><div class="panel-head"><h3 class="panel-title">温室过程参数</h3><span class="sub">GreenhouseProcess</span></div><div class="panel-body od-stack" style="--od-gap:12px">' + procHtml + '</div></section>' +
              '<section class="panel"><div class="panel-head"><h3 class="panel-title">设备清单</h3><span class="sub">' + draft.devices.length + ' 组 · ' + comps.length + ' 台</span></div><div class="panel-body od-stack" style="--od-gap:12px">' + devHtml +
                '<div><button class="btn ghost" type="button" data-act="add-dev">' + ui.icon('plus') + '<span>添加设备组</span></button></div></div></section>' +
              '<section class="panel"><div class="panel-head"><h3 class="panel-title">固定绑定</h3><span class="sub">可选 · 先占位，其余自动排布</span></div><div class="panel-body od-stack" style="--od-gap:8px">' + fbHtml +
                '<div><button class="btn ghost" type="button" data-act="add-fb">' + ui.icon('plus') + '<span>添加固定绑定</span></button></div></div></section>' +
              '<section class="panel"><div class="panel-head"><h3 class="panel-title">剧本故障</h3><span class="sub">仅传感器测量点位 · 按仿真秒</span></div><div class="panel-body od-stack" style="--od-gap:8px">' + sfHtml +
                '<div><button class="btn ghost" type="button" data-act="add-sf">' + ui.icon('plus') + '<span>添加剧本故障</span></button></div></div></section>' +
            '</div>' +
            '<div class="editor-side"><section class="panel sticky"><div class="panel-head"><h3 class="panel-title">校验与展开预览</h3></div>' +
              '<div class="panel-body" id="edCheck"></div>' +
              '<div class="panel-foot od-stack" style="--od-gap:8px"><div class="err-text" id="edErr" role="alert" hidden></div>' +
              '<button class="btn primary wide" type="button" id="edSave">' + (editing ? '保存修改' : '创建场景') + '</button>' +
              '<span class="hint">保存后可在场景详情里查看完整点表，或直接开实例。</span></div></section></div>' +
          '</div>' +
        '</div>';

      updateCheck();
      host.querySelector('#edSave').addEventListener('click', save);
      host.querySelector('#edSaveTop').addEventListener('click', save);
    }

    function updateCheck() {
      var box = host.querySelector('#edCheck');
      if (!box) return;
      var payload = cleanDraft(draft);
      var v = S.validateScene(payload);
      if (!v.ok) {
        box.innerHTML = '<div class="callout bad"><b>还不能保存</b><div class="check-msg">' + esc(v.error) + '</div></div>' +
          '<div class="hint">请根据提示修正左侧表单，校验会随修改即时更新。</div>';
        return;
      }
      var scPreview = { id: draft.id || 'preview', name: v.name, description: v.description, isPublic: v.isPublic, processParams: v.processParams, devices: v.devices, fixedBindings: v.fixedBindings, scriptFaults: v.scriptFaults };
      var exp = SIM.expandScene(scPreview, S.state.stock);
      var html = '<div class="callout ' + (exp.ok ? 'ok' : 'bad') + '"><b>' + (exp.ok ? '校验通过 · 展开成功' : '展开校验未通过') + '</b></div>';
      if (!exp.ok) html += '<ul class="err-list">' + exp.errors.map(function (e) { return '<li>' + esc(e) + '</li>'; }).join('') + '</ul>';
      html += '<div class="check-stats"><div><b class="mono">' + exp.components.length + '</b><span>台设备</span></div>' +
        '<div><b class="mono">' + (exp.bindings.holding.length + exp.bindings.coil.length) + '</b><span>个点位</span></div>' +
        '<div><b class="mono">' + exp.groups.length + '</b><span>个站号</span></div></div>';
      html += '<div class="check-list">' + exp.groups.map(function (g) {
        return '<div class="check-group' + (g.error ? ' err' : '') + '"><div class="check-group-head"><span class="mono">站 ' + g.station + '</span><b>' + esc(g.displayName) + '</b><span class="sub">×' + g.requested + ' · ' + (g.source === 'stock' ? '库存' : '生成') + '</span></div>' +
          (g.error ? '<div class="err-text">' + esc(g.error) + '</div>' : '') +
          '<div class="sub">' + g.components.map(function (k) {
            var c = exp.components.filter(function (x) { return x.key === k; })[0];
            return c ? esc(c.title) + ' <span class="mono">(' + esc(c.key) + ')</span>' : esc(k);
          }).join('、') + '</div></div>';
      }).join('') + '</div>';
      if (exp.ok) {
        html += '<div class="hint">保存后生成独立实例：每个站号一组设备，端口从池中分配；点位地址以场景详情为准。</div>';
      }
      box.innerHTML = html;
    }

    function syncCount(d, raw) {
      var count = Math.max(1, Math.min(8, nint(raw, 1)));
      d.count = count;
      d.labels = d.labels || []; d.perDevice = d.perDevice || [];
      while (d.labels.length < count) d.labels.push('');
      d.labels.length = count;
      while (d.perDevice.length < count) d.perDevice.push({});
      d.perDevice.length = count;
    }

    function save() {
      var err = host.querySelector('#edErr');
      err.hidden = true;
      var payload = cleanDraft(draft);
      var r = draft.id ? S.updateScene(draft.id, payload) : S.createScene(payload);
      if (!r.ok) {
        err.textContent = r.error || '保存失败';
        err.hidden = false;
        ui.toast(r.error || '保存失败', 'err');
        return;
      }
      ui.toast(draft.id ? '场景已更新' : '场景已创建', 'ok');
      ui.navigate('/scenes/' + r.scene.id);
    }

    function fld(label, control) {
      return '<label class="field"><span class="label">' + esc(label) + '</span>' + control + '</label>';
    }

    host.oninput = function (e) {
      var t = e.target;
      var path = t.getAttribute && t.getAttribute('data-path');
      if (!path || t.getAttribute('data-rerender') != null) return;
      if (t.type === 'checkbox') return;
      setPath(draft, path, t.value);
      if (t.getAttribute('data-count') != null) {
        var d = draft.devices[Number(t.getAttribute('data-count'))];
        if (d) syncCount(d, t.value);
      }
      updateCheck();
    };

    host.onchange = function (e) {
      var t = e.target;
      var path = t.getAttribute && t.getAttribute('data-path');
      if (!path) return;
      if (t.type === 'checkbox') {
        setPath(draft, path, t.checked);
        updateCheck();
        return;
      }
      if (t.getAttribute('data-count') != null) {
        var gi = Number(t.getAttribute('data-count'));
        var d = draft.devices[gi];
        if (d) syncCount(d, t.value);
        render();
        return;
      }
      setPath(draft, path, t.value);
      if (t.getAttribute('data-rerender') != null) {
        var m = /^devices\.(\d+)\.type$/.exec(path);
        var m2 = /^devices\.(\d+)\.source$/.exec(path);
        if (m || m2) {
          var g = draft.devices[Number((m || m2)[1])];
          if (g && m) {
            var meta = D.DEVICE_TYPES[g.type];
            g.params = {}; g.perDevice = g.perDevice.map(function () { return {}; });
            if (g.key === '' || !g.key || D.DEVICE_TYPES[path] === undefined) { /* keep custom alias */ }
            if (!g.key || D.TYPE_ORDER.some(function (tp) { return D.DEVICE_TYPES[tp] && D.DEVICE_TYPES[tp].shortName === g.key && D.DEVICE_TYPES[tp].type !== g.type; })) g.key = meta.shortName;
            g.addressable = meta.addressable !== false;
          }
        }
        var mf = /^fixedBindings\.(\d+)\.(component|tag|area)$/.exec(path);
        if (mf) {
          var fb = draft.fixedBindings[Number(mf[1])];
          var cs = compList(draft).filter(function (c) { return c.addressable; });
          var cc = cs.filter(function (c) { return c.key === fb.component; })[0];
          if (mf[2] === 'component' && cc) {
            var tags = bindableTags(cc.type);
            fb.tag = tags.length ? tags[0].name : '';
            fb.area = tags.length ? tags[0].bind.area : 'holding';
            fb.offset = fb.offset === '' ? 0 : fb.offset;
          }
          if (mf[2] === 'tag' && cc) {
            var tgs = bindableTags(cc.type);
            for (var i = 0; i < tgs.length; i++) if (tgs[i].name === fb.tag) { fb.area = tgs[i].bind.area; break; }
          }
          if (fb.offset === '' || fb.offset == null) fb.offset = 0;
        }
        var ms = /^scriptFaults\.(\d+)\.(component|tag|kind)$/.exec(path);
        if (ms) {
          var sf = draft.scriptFaults[Number(ms[1])];
          var scs = compList(draft).filter(function (c) { return D.DEVICE_TYPES[c.type] && D.DEVICE_TYPES[c.type].category === '传感器'; });
          var sc2 = scs.filter(function (c) { return c.key === sf.component; })[0];
          if (ms[2] === 'component' && sc2) {
            var mts = measurementTags(sc2.type);
            sf.tag = mts.length ? mts[0].name : '';
            if (sf.startSeconds == null || sf.startSeconds === '') sf.startSeconds = 0;
          }
          if (ms[2] === 'kind') {
            var fk = D.FAULT_KINDS[sf.kind];
            if (fk && fk.amplitude && (sf.amplitude === '' || sf.amplitude == null)) sf.amplitude = fk.ampDefault;
          }
        }
        render();
        return;
      }
      updateCheck();
    };

    host.onclick = function (e) {
      var b = e.target.closest ? e.target.closest('[data-act]') : null;
      if (!b) return;
      var act = b.getAttribute('data-act');
      var i = Number(b.getAttribute('data-i'));
      if (act === 'del-dev') {
        if (draft.devices.length <= 1) { ui.toast('至少保留一个设备组', 'err'); return; }
        draft.devices.splice(i, 1);
        render();
      } else if (act === 'add-dev') {
        var used = {};
        draft.devices.forEach(function (g) { used[g.type] = true; });
        var pick = null;
        var order = ['TempHumiditySensor', 'Fan', 'LightSensor', 'Co2Sensor', 'Shade', 'Heater', 'SprayValve', 'GrowLight'];
        for (var k = 0; k < order.length; k++) if (!used[order[k]]) { pick = order[k]; break; }
        if (!pick) { ui.toast('设备组已覆盖全部类型，可调整现有组的数量', 'info'); return; }
        var meta = D.DEVICE_TYPES[pick];
        draft.devices.push({ key: meta.shortName, type: pick, count: 1, source: 'generated', addressable: true, labels: [''], params: {}, perDevice: [{}] });
        render();
      } else if (act === 'del-fb') {
        draft.fixedBindings.splice(i, 1);
        render();
      } else if (act === 'add-fb') {
        var cs = compList(draft).filter(function (c) { return c.addressable; });
        if (!cs.length) { ui.toast('没有可寻址的设备，先添加传感器 / 执行器或打开「寻址」', 'err'); return; }
        var c = cs[0], tags = bindableTags(c.type);
        if (!tags.length) { ui.toast('该设备没有可绑定寄存器的点位', 'err'); return; }
        draft.fixedBindings.push({ component: c.key, tag: tags[0].name, area: tags[0].bind.area, offset: 0 });
        render();
      } else if (act === 'del-sf') {
        draft.scriptFaults.splice(i, 1);
        render();
      } else if (act === 'add-sf') {
        var scs = compList(draft).filter(function (x) { return D.DEVICE_TYPES[x.type] && D.DEVICE_TYPES[x.type].category === '传感器'; });
        if (!scs.length) { ui.toast('剧本故障只能作用于传感器，先添加温湿度 / 光照 / CO₂ 传感器', 'err'); return; }
        var s0 = scs[0], mts = measurementTags(s0.type);
        draft.scriptFaults.push({ component: s0.key, tag: mts.length ? mts[0].name : '', kind: 'offline', startSeconds: 30, endSeconds: 60, amplitude: '', note: '' });
        render();
      }
    };

    render();
    return {
      title: editing ? '编辑场景' : '新建场景',
      onchange: function () {},
      destroy: function () { host.oninput = null; host.onchange = null; host.onclick = null; }
    };
  };
})();
