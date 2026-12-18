(function () {
  'use strict';
  var SY = window.SY, U = SY.util, D = SY.data, CFG = D.CONFIG, S = SY.store, SIM = SY.sim, esc = U.esc;
  var ui = SY.ui, vs = SY.vshared, charts = SY.charts;
  var REVEAL_MS = 30000;

  var ACTION_TEXT = {
    create: '开实例', pause: '暂停时钟', resume: '继续时钟', stop: '停止实例', activate: '激活连接', deactivate: '撤销激活',
    write: '写入控制', 'fault.inject': '注入故障', 'fault.clear': '移除故障', join: '调整成员'
  };

  function clockOf(r) { return U.simClockAt(CFG.simStartSeconds + Math.floor(r.simTime || 0)); }
  function hms(ts) {
    if (!ts) return '—';
    var d = new Date(ts);
    return U.pad(d.getHours()) + ':' + U.pad(d.getMinutes()) + ':' + U.pad(d.getSeconds());
  }
  function up(el, attr) {
    while (el && el.getAttribute) {
      if (el.getAttribute(attr) != null) return el;
      el = el.parentNode;
    }
    return null;
  }
  function tagText(c, ts, rd) {
    if (rd.value == null || !isFinite(rd.value)) return '—';
    return ui.fmtVal(c.type, ts.name, rd.value);
  }
  function paramText(type, key) {
    var meta = D.DEVICE_TYPES[type];
    if (!meta) return key;
    for (var i = 0; i < meta.params.length; i++) if (meta.params[i].name === key) return meta.params[i];
    return null;
  }
  function hex4(w) { return '0x' + U.pad((w & 0xFFFF).toString(16).toUpperCase(), 4); }
  function kv(k, v) { return '<div class="kv"><span class="kv-k">' + esc(k) + '</span><span class="kv-v mono">' + esc(v) + '</span></div>'; }

  /* ================================================================== */
  /* Runs list                                                           */
  /* ================================================================== */
  SY.views.runs = function (host) {
    var u = S.me();
    var filter = 'all';
    var FILTERS = [
      { id: 'all', label: '全部', test: function () { return true; } },
      { id: 'running', label: '运行中', test: function (r) { return r.state === 'running'; } },
      { id: 'paused', label: '已暂停', test: function (r) { return r.state === 'paused'; } },
      { id: 'stopped', label: '已停止', test: function (r) { return r.state === 'stopped'; } },
      { id: 'shared', label: '共享', test: function (r) { return r.mode === 'shared'; } }
    ];

    function visibleAll() {
      return S.state.runs.slice().sort(function (a, b) {
        return String(b.createdAt || '') < String(a.createdAt || '') ? -1 : String(b.createdAt || '') > String(a.createdAt || '') ? 1 : 0;
      }).sort(function (a, b) {
        var aStop = a.state === 'stopped' ? 1 : 0, bStop = b.state === 'stopped' ? 1 : 0;
        if (aStop !== bStop) return aStop - bStop;
        return String(b.createdAt || '') < String(a.createdAt || '') ? -1 : 1;
      }).filter(S.canViewRun);
    }

    function statsHtml() {
      var all = S.state.runs.filter(S.canViewRun);
      var scoped = u.role === 'student' ? all.filter(function (r) { return r.owner === u.username; }) : all;
      var active = scoped.filter(function (r) { return r.state !== 'stopped'; }).length;
      var running = scoped.filter(function (r) { return r.state === 'running'; }).length;
      var act = scoped.filter(function (r) { return r.activated; }).length;
      var stopped = scoped.filter(function (r) { return r.state === 'stopped'; }).length;
      var quotaSub = u.role === 'student' ? '配额：每人最多同时保留 ' + CFG.maxRunsPerUser + ' 个' : '全部学生与教师的实例';
      return '<div class="stat-row">' +
        '<div class="stat-card' + (u.role === 'student' && active >= CFG.maxRunsPerUser ? ' warn' : '') + '"><div class="stat-label">未停止</div><div class="stat-value mono">' + active + (u.role === 'student' ? '<span class="stat-of"> / ' + CFG.maxRunsPerUser + '</span>' : '') + '</div><div class="stat-sub">' + esc(quotaSub) + '</div></div>' +
        '<div class="stat-card"><div class="stat-label">运行中</div><div class="stat-value mono">' + running + '</div><div class="stat-sub">时钟持续推进</div></div>' +
        '<div class="stat-card"><div class="stat-label">已激活 Modbus</div><div class="stat-value mono">' + act + '</div><div class="stat-sub">空闲 ' + CFG.activationIdleMinutes + ' 分钟自动撤销</div></div>' +
        '<div class="stat-card"><div class="stat-label">已停止</div><div class="stat-value mono">' + stopped + '</div><div class="stat-sub">端口已回收，仅保留记录</div></div>' +
      '</div>';
    }

    function rowsHtml() {
      var all = visibleAll();
      var f = FILTERS.filter(function (x) { return x.id === filter; })[0] || FILTERS[0];
      var list = all.filter(f.test);
      if (!list.length) {
        return '<div class="empty"><div class="empty-title">' + (all.length ? '当前筛选下没有实例' : '还没有运行实例') + '</div>' +
          '<div class="empty-sub">' + (all.length ? '换一个筛选条件看看。' : '到场景库选一个场景，点「开实例」即可展开一份设备副本。') + '</div>' +
          '<div class="empty-act">' + (all.length ? '<button class="btn ghost" type="button" data-act="clear-filter">查看全部</button>' : '<a class="btn primary" href="#/scenes">去场景库</a>') + '</div></div>';
      }
      return '<div class="table-wrap"><table class="data"><thead><tr>' +
        '<th>实例</th><th>状态</th><th>归属</th><th>端口 / 激活</th><th>仿真时钟</th><th>速度</th><th>参与者</th><th></th>' +
        '</tr></thead><tbody>' + list.map(function (r) {
          var mine = r.owner === u.username;
          var parts = r.participants || [];
          return '<tr>' +
            '<td><a class="link strong" href="#/runs/' + esc(r.id) + '">' + esc(r.name) + '</a>' +
              '<div class="sub mono">#' + esc(r.id) + ' · ' + esc(ui.sceneName(r.sceneId)) + '</div></td>' +
            '<td>' + ui.runStateBadge(r.state) + (r.mode === 'shared' ? ' <span class="badge violet">共享</span>' : '') + '</td>' +
            '<td>' + esc(ui.accountName(r.owner)) + (mine ? ' <span class="badge signal">我</span>' : '') + '<div class="sub mono">' + esc(r.owner) + '</div></td>' +
            '<td class="mono">' + (r.state === 'stopped' ? '<span class="muted">已回收</span>' : (r.port + ' · ' + (r.activated ? '<span class="ok-text">已激活</span>' : '<span class="muted">未激活</span>'))) + '</td>' +
            '<td class="mono"><span data-clock="' + esc(r.id) + '">' + clockOf(r) + '</span><div class="sub">仿真 <span data-elapsed="' + esc(r.id) + '">' + S.elapsed(r.simTime) + '</span></div></td>' +
            '<td class="mono">×' + (r.speed || 1) + '</td>' +
            '<td>' + (parts.length ? esc(parts.map(ui.accountName).join('、')) : '<span class="muted">—</span>') + '</td>' +
            '<td class="ta-r"><a class="btn sm ' + (mine ? 'primary' : 'ghost') + '" href="#/runs/' + esc(r.id) + '">打开</a></td>' +
          '</tr>';
        }).join('') + '</tbody></table></div>';
    }

    function render() {
      var all = visibleAll();
      var counts = {};
      FILTERS.forEach(function (x) { counts[x.id] = all.filter(x.test).length; });
      host.innerHTML =
        '<div class="page">' +
          '<div class="page-head"><div><h2 class="page-title">运行实例</h2>' +
            '<p class="page-sub">' + (u.role === 'student'
              ? '每个未停止的实例独占一个端口，展开一份独立的设备副本；点开实例拿连接信息、写入控制量、看曲线。'
              : '你可以查看全部学生的实例、点位与曲线，并对传感器注入运行时故障；凭据、接线单、激活与写入只属于实例所有者。') + '</p></div>' +
            '<div class="page-actions"><a class="btn primary" href="#/scenes">' + ui.icon('play') + '<span>从场景开实例</span></a></div></div>' +
          statsHtml() +
          '<section class="panel"><div class="panel-head"><h3 class="panel-title">实例列表</h3>' +
            '<div class="seg" role="tablist" aria-label="筛选实例">' + FILTERS.map(function (x) {
              return '<button type="button" class="seg-btn' + (filter === x.id ? ' active' : '') + '" data-filter="' + x.id + '">' + esc(x.label) + ' <span class="mono">' + counts[x.id] + '</span></button>';
            }).join('') + '</div></div>' +
            '<div class="panel-body flush" id="runsBody">' + rowsHtml() + '</div></section>' +
        '</div>';

      var body = host.querySelector('#runsBody');
      body.onclick = function (e) {
        var b = up(e.target, 'data-act');
        if (b && b.getAttribute('data-act') === 'clear-filter') { filter = 'all'; render(); }
      };
      Array.prototype.forEach.call(host.querySelectorAll('[data-filter]'), function (b) {
        b.addEventListener('click', function () {
          filter = b.getAttribute('data-filter');
          Array.prototype.forEach.call(host.querySelectorAll('[data-filter]'), function (x) { x.classList.toggle('active', x === b); });
          body.innerHTML = rowsHtml();
        });
      });
    }

    render();
    return {
      title: '运行实例',
      onchange: render,
      ontick: function () {
        Array.prototype.forEach.call(host.querySelectorAll('[data-clock]'), function (el) {
          var r = S.run(el.getAttribute('data-clock'));
          if (r) el.textContent = clockOf(r);
        });
        Array.prototype.forEach.call(host.querySelectorAll('[data-elapsed]'), function (el) {
          var r = S.run(el.getAttribute('data-elapsed'));
          if (r) el.textContent = S.elapsed(r.simTime);
        });
      }
    };
  };

  /* ================================================================== */
  /* Run detail helpers                                                  */
  /* ================================================================== */
  var SPEC_PARAMS = {
    sampleSeconds: '采样', responseSeconds: '响应',
    temperatureNoise: '温度噪声 σ', humidityNoise: '湿度噪声 σ', noise: '噪声 σ',
    calibrationTemperature: '温度校准', calibrationHumidity: '湿度校准',
    rampSeconds: '爬升时间', travelSeconds: '全行程', followSeconds: '跟随时间',
    fullScale: '量程上限', ratedPower: '额定功率', lightPerWatt: '光效', ratedFlow: '额定流量'
  };
  var CALIB_PARAMS = { calibrationTemperature: 1, calibrationHumidity: 1 };

  function simClockOf(sec) { return U.simClockAt(CFG.simStartSeconds + Math.floor(sec)); }

  function qPill(q) {
    var cls = q === 'good' ? 'good' : q === 'bad' ? 'bad' : 'unready';
    return '<span class="q-pill ' + cls + '" title="数据质量：' + SIM.qualityText(q) + '"><i></i>' + SIM.qualityText(q) + '</span>';
  }

  function activeFaultsAt(eng, key, tag) {
    return (eng.faultRules || []).filter(function (f) {
      if (f.component !== key) return false;
      if (tag && f.tag !== tag) return false;
      return eng.t >= f.startSeconds && (f.endSeconds == null || eng.t < f.endSeconds);
    });
  }

  function faultName(kind) { return (D.FAULT_KINDS[kind] || { name: kind }).name; }

  function tagLabel(c, name) {
    var t = c && c.meta.tags.filter(function (x) { return x.name === name; })[0];
    return t ? t.displayName : name;
  }

  function rulePhase(f, t) {
    if (t < f.startSeconds) return { phase: 'pending', text: Math.ceil(f.startSeconds - t) + ' s 后' };
    if (f.endSeconds == null) return { phase: 'active', text: '不自动恢复' };
    if (t < f.endSeconds) return { phase: 'active', text: '剩 ' + Math.max(0, Math.ceil(f.endSeconds - t)) + ' s' };
    return { phase: 'ended', text: '已结束' };
  }

  function compTone(eng, key, runState) {
    var c = eng.comps[key];
    if (!c) return { tone: 'muted', label: '未知', fault: false };
    if (runState === 'stopped') return { tone: 'muted', label: '已停止', fault: false };
    if (c.isSensor) {
      var reads = c.meta.tags.filter(function (ts) { return ts.semantic === 'Measurement'; }).map(function (ts) { return SIM.readTag(eng, key, ts.name); });
      var faults = activeFaultsAt(eng, key).filter(function (f) { return c.tags[f.tag] && c.tags[f.tag].kind === 'measure'; });
      if (faults.length) {
        var kind = faults[0].kind;
        return { tone: kind === 'offline' ? 'bad' : 'warn', label: kind === 'offline' ? '离线' : '故障 · ' + faultName(kind), fault: true };
      }
      if (reads.some(function (x) { return x.quality === 'bad'; })) return { tone: 'bad', label: '数据异常', fault: false };
      if (reads.length && reads.every(function (x) { return x.quality === 'unready'; })) return { tone: 'muted', label: '未就绪', fault: false };
      if (reads.some(function (x) { return x.quality === 'unready'; })) return { tone: 'warn', label: '采样中', fault: false };
      return { tone: runState === 'paused' ? 'info' : 'ok', label: runState === 'paused' ? '在线 · 暂停' : '在线', fault: false };
    }
    if (runState === 'paused') return { tone: 'info', label: '输出保持', fault: false };
    return { tone: 'ok', label: '运行中', fault: false };
  }

  function rangePct(ts, v) {
    if (v == null || !isFinite(v) || ts.min == null || ts.max == null || !(ts.max > ts.min)) return null;
    return U.clamp((v - ts.min) / (ts.max - ts.min) * 100, 0, 100);
  }

  function gaugeHtml(eng, c, ts, key) {
    var rd = SIM.readTag(eng, key, ts.name);
    var faults = activeFaultsAt(eng, key, ts.name);
    var fk = faults.length ? faultName(faults[0].kind) : null;
    var pct = rd.quality === 'good' ? rangePct(ts, rd.value) : null;
    var valTxt = tagText(c, ts, rd);
    var aria = ts.displayName + '：' + valTxt + (ts.unit ? ' ' + ts.unit : '') +
      (ts.min != null && ts.max != null ? '，量程 ' + ts.min + ' 至 ' + ts.max + ' ' + (ts.unit || '') : '') + '，质量' + SIM.qualityText(rd.quality);
    var lo = ts.min == null ? '' : String(ts.min);
    var hi = ts.max == null ? '' : String(ts.max) + (ts.unit ? ' ' + ts.unit : '');
    return '<div class="gauge' + (rd.quality !== 'good' ? ' is-' + rd.quality : '') + '">' +
      '<div class="gauge-head"><span class="gauge-label">' + esc(ts.displayName) + '</span><span class="gauge-flags">' +
        (fk ? '<span class="q-pill fault" title="正在生效的故障：' + esc(fk) + '"><i></i>' + esc(fk) + '</span>' : '') + qPill(rd.quality) + '</span></div>' +
      '<div class="gauge-main" role="img" aria-label="' + esc(aria) + '"><span class="gauge-val mono">' + esc(valTxt) + '</span>' +
        (ts.unit ? '<span class="gauge-unit">' + esc(ts.unit) + '</span>' : '') + '</div>' +
      '<div class="gauge-bar" aria-hidden="true"><span class="gauge-track">' +
        (pct == null ? '' : '<span class="gauge-fill" style="width:' + pct.toFixed(1) + '%"></span><span class="gauge-pin" style="left:' + pct.toFixed(1) + '%"></span>') +
      '</span></div>' +
      '<div class="gauge-range mono"><span>' + esc(lo) + '</span><span>' + esc(hi) + '</span></div>' +
    '</div>';
  }

  function spHtml(eng, c, ts, key) {
    var rd = SIM.readTag(eng, key, ts.name);
    var isBool = ts.dataType === 'Bool';
    var on = isBool && !!rd.value;
    var txt = isBool ? (on ? '开' : '关') : tagText(c, ts, rd);
    return '<div class="sp-row"><span class="sp-name">' + esc(ts.displayName) + '<em class="rd-src">给定</em></span>' +
      '<span class="sp-val' + (isBool ? (on ? ' is-on' : ' is-off') : '') + '"><b class="mono">' + esc(txt) + '</b>' +
      (!isBool && ts.unit ? ' <small>' + esc(ts.unit) + '</small>' : '') + '</span></div>';
  }

  function specItems(c) {
    var items = [];
    (c.meta.params || []).forEach(function (p) {
      var label = SPEC_PARAMS[p.name];
      if (!label || p.kind === 'enum') return;
      var n = Number(c.params ? c.params[p.name] : p.default);
      if (!isFinite(n)) return;
      if (CALIB_PARAMS[p.name] && Math.abs(n) < 1e-9) return;
      var txt = CALIB_PARAMS[p.name] ? (n > 0 ? '+' : '') + U.fmt(n, 1) : String(U.round(n, 2));
      items.push(label + ' ' + txt + (p.unit ? ' ' + p.unit : ''));
    });
    return items;
  }

  function stampOf(c) {
    if (!c.isSensor) return null;
    var latest = null;
    c.meta.tags.forEach(function (ts) {
      if (ts.semantic !== 'Measurement') return;
      var rt = c.tags[ts.name];
      if (rt && rt.updateT != null && (latest == null || rt.updateT > latest)) latest = rt.updateT;
    });
    return latest;
  }

  function devActHtml(eng, c, key) {
    if (!c.isSensor) return '';
    var tags = c.meta.tags.filter(function (ts) { return ts.semantic === 'Measurement'; });
    if (!tags.length) return '';
    var rtFaults = (eng.faultRules || []).filter(function (f) { return !f.script && f.component === key; });
    var chips = rtFaults.map(function (f) {
      var ph = rulePhase(f, eng.t);
      if (ph.phase === 'ended') return '';
      var cls = 'fx-chip' + (ph.phase === 'pending' ? ' is-pending' : (f.kind === 'offline' ? ' is-bad' : ''));
      return '<button type="button" class="' + cls + '" data-act="fx-quick-del" data-id="' + esc(f.id) + '" title="移除该运行时故障">' +
        '<i class="dot"></i><span>' + esc(faultName(f.kind)) + ' · ' + esc(tagLabel(c, f.tag)) + ' · ' + esc(ph.text) + '</span><span class="fx-chip-x" aria-hidden="true">×</span></button>';
    }).join('');
    var pick = rtFaults.length ? rtFaults[rtFaults.length - 1].tag : tags[0].name;
    if (!tags.some(function (ts) { return ts.name === pick; })) pick = tags[0].name;
    return '<div class="dev-card-act">' +
      '<div class="dev-act-chips">' + (chips || '<span class="fx-idle"><i class="dot"></i>' + (rtFaults.length ? '运行时故障已结束' : '未注入运行时故障') + '</span>') + '</div>' +
      '<button type="button" class="btn ghost sm fx-trigger" data-act="fx-open" data-key="' + esc(key) + '" data-tag="' + esc(pick) + '">' + ui.icon('heat') + '<span>注入故障</span></button>' +
    '</div>';
  }

  function deviceCardHtml(eng, key, runState, opts) {
    var c = eng.comps[key];
    if (!c) return '';
    var ec = c.ec, meta = c.meta;
    var injectable = !!(opts && opts.canInject);
    var st = compTone(eng, key, runState);
    var readings = meta.tags.filter(function (ts) { return ts.semantic === 'Measurement' || ts.semantic === 'Status'; });
    var setpoints = meta.tags.filter(function (ts) { return ts.semantic === 'Setpoint'; });
    var specs = specItems(c);
    var stamp = stampOf(c);
    var stampTxt = (stamp != null ? '最后采样 ' : '时钟 ') + simClockOf(stamp != null ? stamp : eng.t);
    return '<article class="dev-card tone-' + st.tone + '" data-devcard="' + esc(key) + '">' +
      '<header class="dev-card-head">' +
        '<span class="comp-ico">' + ui.deviceIcon(ec.icon) + '</span>' +
        '<div class="dev-card-id"><b class="dev-card-title">' + esc(ec.title || key) + '</b>' +
          '<span class="dev-card-meta mono">' + esc(key + ' · ' + meta.model + ' · ' + ec.serial) + '</span></div>' +
        '<span class="badge ' + st.tone + '" title="设备当前状态"><i class="dot"></i>' + esc(st.label) + '</span>' +
      '</header>' +
      '<div class="dev-card-body">' +
        readings.map(function (ts) { return gaugeHtml(eng, c, ts, key); }).join('') +
        (setpoints.length ? '<div class="sp-list">' + setpoints.map(function (ts) { return spHtml(eng, c, ts, key); }).join('') + '</div>' : '') +
      '</div>' +
      (injectable ? devActHtml(eng, c, key) : '') +
      '<footer class="dev-card-foot">' +
        '<span class="dev-foot-specs mono">' + (specs.length ? specs.map(function (s) { return '<span>' + esc(s) + '</span>'; }).join('') : '<span>无仪表参数</span>') + '</span>' +
        '<span class="dev-foot-right">' + (ec.source === 'stock' ? '<span class="badge signal">库存</span>' : '<span class="badge muted">生成</span>') +
          '<span class="mono dev-stamp">' + esc(stampTxt) + '</span></span>' +
      '</footer>' +
    '</article>';
  }

  function deviceCardsHtml(eng, r, opts) {
    return eng.keys.map(function (key) { return deviceCardHtml(eng, key, r.state, opts); }).join('');
  }

  function telSummaryHtml(eng, r) {
    var total = 0, sensors = 0, normal = 0, faulty = 0, unready = 0;
    eng.keys.forEach(function (key) {
      var c = eng.comps[key];
      if (!c) return;
      total += 1;
      if (c.isSensor) sensors += 1;
      if (r.state === 'stopped') return;
      var st = compTone(eng, key, r.state);
      if (st.fault || st.tone === 'bad') faulty += 1;
      else if (st.label === '未就绪' || st.label === '采样中') unready += 1;
      else normal += 1;
    });
    function cell(label, value, sub, cls) {
      return '<div class="tel-cell"><span class="tel-k">' + label + '</span><b class="tel-v mono' + (cls ? ' ' + cls : '') + '">' + value + '</b><span class="tel-sub">' + sub + '</span></div>';
    }
    return '<div class="tel-summary">' +
      cell('设备总数', total, sensors + ' 传感器 · ' + (total - sensors) + ' 执行器', '') +
      cell('在线正常', normal, r.state === 'stopped' ? '实例已停止，读数冻结' : '读数与状态正常刷新', normal > 0 ? 'is-ok' : 'is-muted') +
      cell('异常 · 故障', faulty, '断线 / 卡滞 / 漂移 / 噪声', faulty > 0 ? 'is-bad' : 'is-muted') +
      cell('未就绪', unready, '等待首次采样或采样中', unready > 0 ? 'is-warn' : 'is-muted') +
    '</div>';
  }

  function procCards(eng) {
    var p = eng.process;
    var out = SIM.outdoorAt(eng.params, CFG.simStartSeconds + Math.floor(eng.t));
    function card(label, value, unit, sub) {
      return '<div class="stat-card"><div class="stat-label">' + label + '</div><div class="stat-value mono">' + value + ' <span class="unit">' + unit + '</span></div><div class="stat-sub">' + sub + '</div></div>';
    }
    return card('过程 · 室内温度', U.fmt(p.temperature, 2), '℃', '室外 ' + U.fmt(out.temperature, 1) + ' ℃ · 一步 0.1 s / 推进 1 s') +
      card('过程 · 室内湿度', U.fmt(p.humidity, 2), '%RH', '室外 ' + U.fmt(out.humidity, 0) + ' %RH') +
      card('过程 · 室内光照', U.fmt(p.light, 0), 'lux', '室外 ' + U.fmt(out.light, 0) + ' lux · 遮阳与补光叠加') +
      card('过程 · CO₂ 浓度', U.fmt(p.co2, 1), 'ppm', '室外 ' + U.fmt(out.co2, 0) + ' ppm');
  }

  function seriesDefs(eng) {
    var out = [];
    [['temperature', '温度', '℃', 2], ['humidity', '湿度', '%RH', 2], ['light', '光照', 'lux', 0], ['co2', 'CO₂', 'ppm', 1]].forEach(function (d) {
      out.push({
        key: 'p:' + d[0], label: '过程 · ' + d[1], unit: d[2], precision: d[3],
        get: function (f) { return f.process ? f.process[d[0]] : null; }
      });
    });
    eng.keys.forEach(function (key) {
      var c = eng.comps[key];
      if (!c.isSensor) return;
      c.meta.tags.forEach(function (ts) {
        if (ts.semantic !== 'Measurement') return;
        out.push({
          key: 'c:' + key + ':' + ts.name, label: (c.ec.title || key) + ' · ' + ts.displayName, unit: ts.unit || '', precision: ts.precision == null ? 2 : ts.precision,
          get: function (f) {
            if (!f.values || !f.values[key] || !f.qualities || !f.qualities[key]) return null;
            return f.qualities[key][ts.name] === 'good' ? f.values[key][ts.name] : null;
          }
        });
      });
    });
    return out;
  }

  function faultStatus(f, t) {
    var ph = rulePhase(f, t);
    if (ph.phase === 'pending') return '<span class="badge muted"><i class="dot"></i>未开始 · ' + esc(ph.text) + '</span>';
    if (ph.phase === 'active') return '<span class="badge warn"><i class="dot"></i>进行中 · ' + esc(ph.text) + '</span>';
    return '<span class="badge muted"><i class="dot"></i>已结束</span>';
  }

  /* ================================================================== */
  /* Run detail                                                          */
  /* ================================================================== */
  SY.views.runDetail = function (host, params, query) {
    var u = S.me();
    var r = S.run(params.id);
    if (!r || !S.canViewRun(r)) {
      host.innerHTML = '<div class="page"><div class="empty"><div class="empty-title">实例不存在或不可见</div>' +
        '<div class="empty-sub">独立副本只对所有者可见；共享实例只对其所有者、参与者与教师开放。</div>' +
        '<div class="empty-act"><a class="btn primary" href="#/runs">返回运行实例</a></div></div></div>';
      return { title: '实例不存在' };
    }

    var owner = S.isOwner(r);
    var canManage = u.role === 'teacher' || u.role === 'admin';
    var canStop = owner || u.role === 'admin';
    var eng = S.engineFor(r);
    if (!eng) {
      host.innerHTML = '<div class="page"><div class="crumb"><a class="link sub" href="#/runs">← 运行实例</a></div>' +
        '<div class="empty"><div class="empty-title">实例引擎不可用</div><div class="empty-sub">该实例引用的场景已不存在或无法展开，无法继续仿真。</div>' +
        '<div class="empty-act"><a class="btn primary" href="#/runs">返回运行实例</a></div></div></div>';
      return { title: r.name };
    }

    var TABS = [
      { id: 'overview', label: '概览' },
      { id: 'replay', label: '状态重放' },
      { id: 'control', label: '控制台' },
      { id: 'connect', label: '连接与接线' },
      { id: 'protocol', label: '协议调试' },
      { id: 'faults', label: '故障规则' },
      { id: 'members', label: '共享成员' }
    ];
    var active = 'overview';
    if (query && query.tab && TABS.some(function (t) { return t.id === query.tab; })) active = query.tab;
    var ctrl = null;
    var revealUntil = 0;

    function live(stopState) {
      return {
        clock: clockOf(r),
        elapsed: S.elapsed(r.simTime),
        state: r.state
      };
    }

    function statsHtml() {
      var lv = live();
      return '<div class="stat-row">' +
        '<div class="stat-card"><div class="stat-label">仿真时钟</div><div class="stat-value mono" data-live-clock>' + lv.clock + '</div><div class="stat-sub">' + esc(CFG.simDate) + ' · 起始 08:00:00 · 按整秒推进</div></div>' +
        '<div class="stat-card"><div class="stat-label">已运行</div><div class="stat-value mono" data-live-elapsed>' + lv.elapsed + '</div><div class="stat-sub">上限 ' + CFG.maxDurationMinutes + ' 分钟，到点自动停止</div></div>' +
        '<div class="stat-card"><div class="stat-label">Modbus 端口</div><div class="stat-value mono">' + (r.state === 'stopped' ? '<span class="muted">已回收</span>' : r.port) + '</div><div class="stat-sub">' + (r.state === 'stopped' ? '实例已停止，端口回到端口池' : (r.activated ? '已激活 · 来源 ' + esc(r.activatedIp || '—') : '未激活 · 端口仅预占')) + '</div></div>' +
        '<div class="stat-card"><div class="stat-label">仿真速度</div><div class="stat-value mono">×' + (r.speed || 1) + '</div><div class="stat-sub">' + (r.state === 'paused' ? '已暂停，时钟不推进' : r.state === 'stopped' ? '不再推进' : '1 秒仿真 = ' + (1 / (r.speed || 1)).toFixed(2) + ' 秒真实时间') + '</div></div>' +
      '</div>';
    }

    function headerHtml() {
      var speedSel = owner && r.state !== 'stopped'
        ? '<label class="inline-field"><span>速度</span><select class="select sm-select" id="rdSpeed" aria-label="仿真速度">' +
            [1, 2, 4, 10].map(function (s) { return '<option value="' + s + '"' + (Number(r.speed) === s ? ' selected' : '') + '>×' + s + '</option>'; }).join('') +
          '</select></label>'
        : '';
      var clockBtns = '';
      if (owner && r.state === 'running') clockBtns += '<button class="btn ghost" type="button" id="rdPause">' + ui.icon('pause') + '<span>暂停时钟</span></button>';
      if (owner && r.state === 'paused') clockBtns += '<button class="btn primary" type="button" id="rdResume">' + ui.icon('play') + '<span>继续时钟</span></button>';
      if (canStop && r.state !== 'stopped') clockBtns += '<button class="btn ghost danger-text" type="button" id="rdStop">停止实例</button>';
      return '<div class="crumb"><a class="link sub" href="#/runs">← 运行实例</a></div>' +
        '<div class="page-head"><div><h2 class="page-title">' + esc(r.name) + ' ' + ui.runStateBadge(r.state) +
          (r.mode === 'shared' ? ' <span class="badge violet">共享</span>' : '') + (owner ? ' <span class="badge signal">我创建的</span>' : '') + '</h2>' +
          '<p class="page-sub">场景《<a class="link" href="#/scenes/' + esc(r.sceneId) + '">' + esc(ui.sceneName(r.sceneId)) + '</a>》 · 所有者 ' + esc(ui.accountName(r.owner)) + ' <span class="mono">' + esc(r.owner) + '</span> · 创建于 ' + esc(r.createdAt || '—') +
          (r.stoppedAt ? ' · 停止于 ' + esc(r.stoppedAt) : '') + '</p>' +
          '<div class="meta-line sub mono">#' + esc(r.id) + ' · ' + eng.exp.components.length + ' 台设备 · ' + eng.exp.groups.length + ' 个站号 · ' + esc(r.mode === 'shared' ? '共享一份' : '独立副本') + '</div></div>' +
          '<div class="page-actions">' + speedSel + clockBtns + '</div></div>';
    }

    function tabsHtml() {
      return '<div class="tabs" id="rdTabs" role="tablist" aria-label="实例详情分区">' + TABS.map(function (t) {
        return '<button type="button" class="tab-btn' + (t.id === active ? ' active' : '') + '" data-tab="' + t.id + '" role="tab">' + esc(t.label) + '</button>';
      }).join('') + '</div>';
    }

    function noticesHtml() {
      var out = '';
      if (!owner) {
        out += '<div class="callout info"><b>只读视图：</b>你可以查看点位、曲线与故障规则，但连接凭据、接线单、激活、写入与时钟控制仅实例所有者（' + esc(ui.accountName(r.owner)) + '）可用。</div>';
      }
      if (r.state === 'stopped') {
        out += '<div class="callout bad"><b>实例已停止：</b>端口 ' + r.port + ' 已回收，Modbus 激活已撤销；仍可查看历史曲线、点表与故障规则，但不能再写入或注入故障。</div>';
      } else if (r.state === 'paused') {
        out += '<div class="callout info"><b>时钟已暂停：</b>仿真停在 ' + S.elapsed(r.simTime) + '（' + clockOf(r) + '）。' + (owner ? '点右上角「继续时钟」恢复推进。' : '所有者继续后曲线才会前进。') + '</div>';
      }
      if (r.mode === 'shared' && !owner) {
        out += '<div class="callout info"><b>共享实例：</b>你以参与者身份只读查看同一份仿真；写入、时钟与凭据由所有者（' + esc(ui.accountName(r.owner)) + '）掌握。</div>';
      }
      return out;
    }

    /* ---------------------------------------------------------------- */
    /* 故障注入对话框：由概览设备卡片或故障规则页打开                       */
    /* ---------------------------------------------------------------- */
    function openFaultDialog(key, tagName) {
      var c = eng.comps[key];
      if (!c || !c.isSensor) { ui.toast('只能对传感器注入故障', 'err'); return; }
      if (!canManage) { ui.toast('只有教师或管理员可以注入运行时故障', 'err'); return; }
      if (r.state === 'stopped') { ui.toast('实例已停止，无法注入故障', 'err'); return; }
      var tags = c.meta.tags.filter(function (t) { return t.semantic === 'Measurement'; });
      if (!tags.length) { ui.toast('这个设备没有可注入故障的测量点位', 'err'); return; }

      var kindKeys = Object.keys(D.FAULT_KINDS);
      var st = {
        tag: tags.some(function (t) { return t.name === tagName; }) ? tagName : tags[0].name,
        kind: 'offline', startMode: 'now', dur: 60
      };
      function kindOf(k) { return D.FAULT_KINDS[k] || { name: k, amplitude: false, desc: '' }; }
      function tagOf(n) { return tags.filter(function (t) { return t.name === n; })[0] || tags[0]; }
      function nowSec() { return Math.floor(eng.t); }
      function startNow() { return '<div class="fx-dev">' +
        '<span class="comp-ico">' + ui.deviceIcon(c.ec.icon) + '</span>' +
        '<div class="fx-dev-id"><b>' + esc(c.ec.title || key) + '</b><span class="mono">' + esc(key + ' · ' + c.meta.model + ' · ' + c.ec.serial) + '</span></div>' +
        '<div class="fx-dev-now">当前仿真<b class="mono">' + esc(simClockOf(eng.t)) + ' · ' + Math.floor(eng.t) + ' s</b></div>' +
      '</div>'; }

      var bodyHtml =
        '<div class="fx-modal">' +
          startNow() +
          '<div class="fx-field"><span class="label">监测点位</span><div class="seg" role="radiogroup" aria-label="监测点位">' +
            tags.map(function (t) {
              return '<button type="button" class="seg-btn" role="radio" aria-checked="false" data-fx-tag="' + esc(t.name) + '">' + esc(t.displayName) + (t.unit ? ' <span class="mono">' + esc(t.unit) + '</span>' : '') + '</button>';
            }).join('') +
          '</div></div>' +
          '<div class="fx-field"><span class="label">故障类型</span><div class="seg" role="radiogroup" aria-label="故障类型">' +
            kindKeys.map(function (k) {
              return '<button type="button" class="seg-btn" role="radio" aria-checked="false" data-fx-kind="' + esc(k) + '">' + esc(kindOf(k).name) + '</button>';
            }).join('') +
          '</div><div class="fx-desc" data-fx-desc></div></div>' +
          '<div class="fx-field" data-fx-ampwrap hidden><span class="label" data-fx-amplabel>幅值</span>' +
            '<label class="inline-field"><input class="input sm-input mono" type="number" step="any" min="0" data-fx-amp aria-label="幅值"><span data-fx-ampunit></span><span class="sub" data-fx-ampdef></span></label>' +
          '</div>' +
          '<div class="fx-field"><span class="label">开始时刻</span><div class="fx-line">' +
            '<div class="seg" role="radiogroup" aria-label="开始时刻">' +
              '<button type="button" class="seg-btn" role="radio" aria-checked="false" data-fx-start="now">立即生效</button>' +
              '<button type="button" class="seg-btn" role="radio" aria-checked="false" data-fx-start="at">指定仿真秒</button>' +
            '</div>' +
            '<label class="inline-field" data-fx-atwrap hidden><span>开始于</span><input class="input sm-input mono" type="number" min="0" step="1" data-fx-at aria-label="开始仿真秒"><span>s</span></label>' +
          '</div></div>' +
          '<div class="fx-field"><span class="label">持续时间</span><div class="seg" role="radiogroup" aria-label="持续时间">' +
            [[30, '30 s'], [60, '60 s'], [120, '120 s'], [300, '300 s'], [0, '不自动恢复']].map(function (d) {
              return '<button type="button" class="seg-btn" role="radio" aria-checked="false" data-fx-dur="' + d[0] + '">' + d[1] + '</button>';
            }).join('') +
          '</div></div>' +
          '<div class="fx-preview" data-fx-preview></div>' +
          '<div class="fx-err" data-fx-err role="alert"></div>' +
        '</div>';

      ui.modal({
        title: '注入运行时故障 · ' + (c.ec.title || key),
        width: 560,
        body: bodyHtml,
        foot: '<span class="hint" style="margin-right:auto">注入不通知归属者，学生在数据质量、时间戳或读数上自行发现异常。</span>' +
          '<button type="button" class="btn ghost" data-fx-cancel>取消</button>' +
          '<button type="button" class="btn primary" data-fx-ok>' + ui.icon('heat') + '<span>注入故障</span></button>',
        onMount: function (el, close) {
          var atEl = el.querySelector('[data-fx-at]');
          var ampEl = el.querySelector('[data-fx-amp]');
          function mark(sel, attr, on) {
            Array.prototype.forEach.call(el.querySelectorAll(sel), function (b) {
              var yes = b.getAttribute(attr) === on;
              b.classList.toggle('active', yes);
              b.setAttribute('aria-checked', yes ? 'true' : 'false');
            });
          }
          function readForm() {
            var k = kindOf(st.kind);
            var start;
            if (st.startMode === 'now') {
              start = nowSec();
            } else {
              var raw = atEl.value;
              start = raw === '' ? NaN : Number(raw);
              if (!isFinite(start) || start < 0 || Math.round(start) !== start) return { error: '开始时刻需为不小于 0 的整数仿真秒' };
              if (start < nowSec()) return { error: '开始时刻不能早于当前仿真时钟（' + nowSec() + ' s）；要立刻生效请选「立即生效」' };
            }
            var amp = 0;
            if (k.amplitude) {
              amp = ampEl.value === '' ? NaN : Number(ampEl.value);
              if (!isFinite(amp) || amp <= 0) return { error: k.ampLabel + '需为正数（默认 ' + k.ampDefault + (k.ampUnit || '') + '）' };
            }
            return { start: Math.round(start), end: st.dur > 0 ? Math.round(start) + st.dur : null, amp: amp, kind: k };
          }
          function sync() {
            var k = kindOf(st.kind);
            mark('[data-fx-tag]', 'data-fx-tag', st.tag);
            mark('[data-fx-kind]', 'data-fx-kind', st.kind);
            mark('[data-fx-start]', 'data-fx-start', st.startMode);
            mark('[data-fx-dur]', 'data-fx-dur', String(st.dur));
            el.querySelector('[data-fx-desc]').innerHTML = '<b>' + esc(k.name) + '</b>（' + esc(st.kind) + ' · 质量 ' + esc(k.quality || 'Good') + '）：' + esc(k.desc || '');
            el.querySelector('[data-fx-ampwrap]').hidden = !k.amplitude;
            if (k.amplitude) {
              el.querySelector('[data-fx-amplabel]').textContent = k.ampLabel;
              el.querySelector('[data-fx-ampunit]').textContent = k.ampUnit || '';
              el.querySelector('[data-fx-ampdef]').textContent = '默认 ' + k.ampDefault + (k.ampUnit || '');
              if (ampEl.getAttribute('data-kind') !== st.kind) {
                ampEl.value = k.ampDefault;
                ampEl.setAttribute('data-kind', st.kind);
              }
            }
            el.querySelector('[data-fx-atwrap]').hidden = st.startMode !== 'at';
            if (st.startMode === 'at' && atEl.getAttribute('data-init') !== '1') {
              atEl.value = nowSec() + 10;
              atEl.setAttribute('data-init', '1');
            }
            el.querySelector('[data-fx-err]').textContent = '';
            var f = readForm(), pv = el.querySelector('[data-fx-preview]'), t = tagOf(st.tag);
            if (f.error) { pv.innerHTML = '<span class="sub">调整上方选项后，这里会显示即将写入的故障规则。</span>'; return; }
            var when = st.startMode === 'now' ? '自 ' + f.start + ' s 起（点下「注入故障」时的仿真时钟）' : '自 ' + f.start + ' s 起';
            pv.innerHTML = '将注入：<span class="mono">' + esc(key + '.' + st.tag) + '</span>（' + esc(t.displayName) + '）· <b>' + esc(f.kind.name) + '</b>（' + esc(st.kind) + '）' +
              (f.kind.amplitude ? ' · ' + esc(f.kind.ampLabel) + ' <b class="mono">' + esc(String(f.amp)) + esc(f.kind.ampUnit || '') + '</b>' : '') +
              ' · ' + esc(when) + '，' + (f.end == null ? '不自动恢复' : '持续 ' + st.dur + ' s 至 ' + f.end + ' s') + '。';
          }
          el.addEventListener('click', function (e) {
            var b = up(e.target, 'data-fx-tag');
            if (b) { st.tag = b.getAttribute('data-fx-tag'); sync(); return; }
            b = up(e.target, 'data-fx-kind');
            if (b) { st.kind = b.getAttribute('data-fx-kind'); sync(); return; }
            b = up(e.target, 'data-fx-start');
            if (b) { st.startMode = b.getAttribute('data-fx-start'); sync(); return; }
            b = up(e.target, 'data-fx-dur');
            if (b) { st.dur = Number(b.getAttribute('data-fx-dur')); sync(); return; }
          });
          el.addEventListener('input', function (e) {
            if (e.target === ampEl || e.target === atEl) sync();
          });
          el.querySelector('[data-fx-cancel]').addEventListener('click', function () { close(false); });
          el.querySelector('[data-fx-ok]').addEventListener('click', function () {
            var f = readForm();
            var errEl = el.querySelector('[data-fx-err]');
            if (f.error) { errEl.textContent = f.error; el.querySelector('[data-fx-preview]').innerHTML = '<span class="sub">调整上方选项后，这里会显示即将写入的故障规则。</span>'; return; }
            var res = S.injectFault(r.id, {
              component: key, tag: st.tag, kind: st.kind,
              startSeconds: f.start, endSeconds: f.end, amplitude: f.amp
            });
            if (!res.ok) { errEl.textContent = res.error || '注入失败'; return; }
            var rule = res.rule;
            var whenTxt = st.startMode === 'now' ? '立即生效' : '自 ' + rule.startSeconds + ' s 起';
            var untilTxt = rule.endSeconds == null ? '不自动恢复' : '持续 ' + (rule.endSeconds - rule.startSeconds) + ' s（至 ' + rule.endSeconds + ' s）';
            close(true);
            ui.toast('已注入 ' + rule.component + '.' + rule.tag + '（' + tagLabel(c, rule.tag) + '）· ' + faultName(rule.kind) + ' · ' + whenTxt + '，' + untilTxt + ' · 不通知归属者', 'ok');
          });
          sync();
        }
      });
    }

    /* ---------------------------------------------------------------- */
    /* Tab: overview                                                     */
    /* ---------------------------------------------------------------- */
    function mountOverview(body) {
      var injectOpts = { canInject: canManage && r.state !== 'stopped' };
      var defs = seriesDefs(eng);
      var sel = {};
      var usedUnits = [];
      var picked = 0;
      defs.some(function (d) {
        if (picked >= 6) return true;
        if (usedUnits.indexOf(d.unit) < 0) {
          if (usedUnits.length >= CFG.maxTrendUnits) return false;
          usedUnits.push(d.unit);
        }
        sel[d.key] = true; picked += 1;
        return false;
      });

      function chipsHtml(group, list) {
        if (!list.length) return '';
        return '<div class="series-group"><span class="series-title">' + esc(group) + '</span><div class="chips">' +
          list.map(function (d) { return '<button type="button" class="chip chip-btn" data-series="' + esc(d.key) + '">' + esc(d.label) + '</button>'; }).join('') +
        '</div></div>';
      }
      var procDefs = defs.filter(function (d) { return d.key.indexOf('p:') === 0; });
      var sensorDefs = defs.filter(function (d) { return d.key.indexOf('c:') === 0; });

      body.innerHTML =
        '<div class="od-stack" style="--od-gap:16px">' +
          '<div class="stat-row" id="ovProc">' + procCards(eng) + '</div>' +
          '<section class="panel"><div class="panel-head"><h3 class="panel-title">设备遥测与状态</h3>' +
            '<div class="panel-tools"><span class="sub">' + eng.keys.length + ' 台设备 · ' + eng.exp.groups.length + ' 个站号 · 实时刷新</span>' +
            '<button type="button" class="btn ghost sm" data-act="go-replay" title="按历史帧回看设备与场景状态">' + ui.icon('clock') + '<span>状态重放</span></button></div></div>' +
            '<div class="panel-body od-stack" style="--od-gap:12px">' +
              '<div id="ovTelSummary">' + telSummaryHtml(eng, r) + '</div>' +
              '<div class="tel-grid" id="ovDevices">' + deviceCardsHtml(eng, r, injectOpts) + '</div>' +
              '<div class="hint">刻线为设备量程，填充与标记表示当前读数在量程中的位置；执行器同时给出「实际」读数与「给定」值。质量为「坏」或「未就绪」时不绘制位置标记并置灰读数。' +
                (injectOpts.canInject ? '要在传感器上制造故障，点卡片底部的「注入故障」；已注入的运行时故障显示为可点击移除的标签。' : '') + '</div>' +
            '</div></section>' +
          '<section class="panel"><div class="panel-head"><h3 class="panel-title">趋势曲线</h3>' +
            '<span class="sub">最近 ' + CFG.windowSeconds + ' 秒 · 最多 ' + CFG.maxTrendSeries + ' 条曲线 / ' + CFG.maxTrendUnits + ' 种单位</span></div>' +
            '<div class="panel-body od-stack" style="--od-gap:10px">' +
              '<div id="ovSeries">' + chipsHtml('过程量', procDefs) + chipsHtml('设备测量', sensorDefs) + '</div>' +
              '<div class="legend" id="ovLegend"></div>' +
              '<div id="ovChart"></div>' +
              '<div class="hint">传感器读数只在质量为「正常」时连线；断线（坏）或未就绪的点会留出缺口。悬停曲线可读出每个采样时刻的值。</div>' +
            '</div></section>' +
        '</div>';

      var chartEl = body.querySelector('#ovChart');
      var legendEl = body.querySelector('#ovLegend');
      var chipsEl = body.querySelector('#ovSeries');
      var chart = charts.line(chartEl, { height: 300, clockOf: function (t) { return U.simClockAt(CFG.simStartSeconds + t); } });

      function draw() {
        var list = seriesDefs(eng);
        var frames = eng.history || [];
        var times = frames.map(function (f) { return f.t; });
        var chosen = list.filter(function (d) { return sel[d.key]; });
        var units = [];
        chosen.forEach(function (d) { if (units.indexOf(d.unit) < 0) units.push(d.unit); });
        var series = chosen.map(function (d, i) {
          return {
            label: d.label, unit: d.unit, color: charts.PALETTE[i % charts.PALETTE.length],
            axis: units.length > 1 && units.indexOf(d.unit) === 1 ? 'right' : 'left',
            values: frames.map(function (f) { var v = d.get(f); return v == null || !isFinite(v) ? null : v; })
          };
        });
        chart.set(times, series);
        legendEl.innerHTML = chosen.length
          ? chosen.map(function (d, i) {
              return '<span class="legend-item"><i class="sw" style="background:' + charts.PALETTE[i % charts.PALETTE.length] + '"></i>' + esc(d.label) +
                (d.unit ? ' <span class="sub">' + esc(d.unit) + '</span>' : '') + '</span>';
            }).join('') + (units.length > 1 ? '<span class="legend-note sub">左轴 ' + esc(units[0] || '—') + ' · 右轴 ' + esc(units[1] || '—') + '</span>' : '')
          : '<span class="sub">没有选中的曲线，点上方标签可添加。</span>';
        Array.prototype.forEach.call(chipsEl.querySelectorAll('[data-series]'), function (b) {
          b.classList.toggle('active', !!sel[b.getAttribute('data-series')]);
        });
      }

      chipsEl.onclick = function (e) {
        var b = up(e.target, 'data-series');
        if (!b) return;
        var k = b.getAttribute('data-series');
        var list = seriesDefs(eng);
        var def = list.filter(function (d) { return d.key === k; })[0];
        if (!def) return;
        if (sel[k]) {
          delete sel[k];
        } else {
          var chosen = list.filter(function (d) { return sel[d.key]; });
          if (chosen.length >= CFG.maxTrendSeries) { ui.toast('最多同时显示 ' + CFG.maxTrendSeries + ' 条曲线', 'err'); return; }
          var units = [];
          chosen.forEach(function (d) { if (units.indexOf(d.unit) < 0) units.push(d.unit); });
          if (units.indexOf(def.unit) < 0 && units.length >= CFG.maxTrendUnits) {
            ui.toast('最多同时显示 ' + CFG.maxTrendUnits + ' 种单位，当前已是 ' + units.join(' 与 ') + '；先取消一个其他单位的曲线', 'err');
            return;
          }
          sel[k] = true;
        }
        draw();
      };

      body.onclick = function (e) {
        var b = up(e.target, 'data-act');
        if (!b) return;
        var act = b.getAttribute('data-act');
        if (act === 'go-replay') {
          switchTab('replay');
        } else if (act === 'fx-open') {
          openFaultDialog(b.getAttribute('data-key'), b.getAttribute('data-tag'));
        } else if (act === 'fx-quick-del') {
          var fid = b.getAttribute('data-id');
          var rule = (eng.faultRules || []).filter(function (f) { return f.id === fid; })[0];
          var rr = S.clearFault(r.id, fid);
          if (!rr.ok) { ui.toast(rr.error || '移除失败', 'err'); return; }
          ui.toast('已移除 ' + (rule ? rule.component + '.' + rule.tag + '（' + tagLabel(eng.comps[rule.component], rule.tag) + '）· ' + faultName(rule.kind) : '运行时故障'), 'ok');
        }
      };

      draw();
      return {
        tick: function () {
          body.querySelector('#ovProc').innerHTML = procCards(eng);
          body.querySelector('#ovTelSummary').innerHTML = telSummaryHtml(eng, r);
          body.querySelector('#ovDevices').innerHTML = deviceCardsHtml(eng, r, injectOpts);
          draw();
        },
        resize: function () { chart.draw(); },
        destroy: function () { body.onclick = null; chart.destroy(); }
      };
    }

    /* ---------------------------------------------------------------- */
    /* Tab: control                                                      */
    /* ---------------------------------------------------------------- */
    function mountControl(body) {
      var writable = owner && r.state !== 'stopped';
      var acts = eng.keys.filter(function (key) {
        var c = eng.comps[key];
        return c.meta.category === '执行器';
      });

      function ctlRow(c, ts) {
        var rd = SIM.readTag(eng, c.key, ts.name);
        var ctl = ts.control || { kind: 'number' };
        var dis = writable ? '' : ' disabled';
        var op = '';
        if (ctl.kind === 'switch') {
          var on = !!rd.value;
          op = '<label class="switch' + (writable ? '' : ' is-disabled') + '"><input type="checkbox" data-ctl="' + esc(c.key + '|' + ts.name) + '" data-kind="switch"' + (on ? ' checked' : '') + dis + '>' +
            '<span class="switch-track"></span><span class="switch-text">' + (on ? '开' : '关') + '</span></label>';
        } else {
          op = '<div class="ctl-num"><input class="input sm-input mono" type="number" data-ctl="' + esc(c.key + '|' + ts.name) + '" data-kind="number" min="' + (ctl.min != null ? ctl.min : '') + '" max="' + (ctl.max != null ? ctl.max : '') + '" step="' + (ctl.step || 1) + '" value="' + esc(rd.value == null ? '' : rd.value) + '"' + dis + '>' +
            (ts.unit ? '<span class="unit">' + esc(ts.unit) + '</span>' : '') +
            '<button class="btn sm primary" type="button" data-apply="' + esc(c.key + '|' + ts.name) + '"' + dis + '>写入</button></div>' +
            '<div class="hint">' + (ctl.min != null ? ctl.min + '–' + ctl.max + (ts.unit ? ' ' + esc(ts.unit) : '') + ' · ' : '') + esc(ts.desc || '') + '</div>';
        }
        return '<div class="ctl-row"><div class="ctl-info"><b>' + esc(ts.displayName) + '</b><span class="sub mono">' + esc(c.key + '.' + ts.name) + '</span></div>' +
          '<div class="ctl-op">' + op + '</div></div>';
      }

      function cardHtml(c) {
        var ec = c.ec;
        var sp = c.meta.tags.filter(function (t) { return t.semantic === 'Setpoint'; });
        var st = c.meta.tags.filter(function (t) { return t.semantic === 'Status'; });
        return '<section class="panel ctl-card"><div class="panel-head"><div class="dev-name"><span class="comp-ico">' + ui.deviceIcon(ec.icon) + '</span>' +
            '<div><h3 class="panel-title">' + esc(ec.title) + '</h3><div class="sub mono">' + esc(c.key) + ' · ' + esc(ec.model) + ' · ' + esc(ec.serial) + '</div></div></div>' +
            '<span class="badge muted">执行器</span></div>' +
          '<div class="panel-body">' +
            '<div class="rds ctl-live" data-ctl-read="' + esc(c.key) + '">' + statusRds(c) + '</div>' +
            '<div class="ctl-rows">' + sp.map(function (ts) { return ctlRow(c, ts); }).join('') + '</div>' +
          '</div></section>';
      }

      function statusRds(c) {
        return c.meta.tags.filter(function (t) { return t.semantic === 'Status'; }).map(function (ts) {
          var rd = SIM.readTag(eng, c.key, ts.name);
          return '<div class="rd"><span class="rd-name">' + esc(ts.displayName) + '<em class="rd-src">实际</em></span>' +
            '<b class="mono rd-val">' + esc(tagText(c, ts, rd)) + '</b>' + (ts.unit ? '<span class="rd-unit">' + esc(ts.unit) + '</span>' : '') + '</div>';
        }).join('');
      }

      function write(spec, raw) {
        if (!writable) { ui.toast('只读：写入控制量仅实例所有者可用', 'err'); return; }
        var p = spec.split('|'), key = p[0], tag = p[1];
        var c = eng.comps[key];
        var ts = c ? SIM.tagSpec(c.type, tag) : null;
        var val = raw;
        if (ts && ts.dataType !== 'Bool') {
          val = Number(raw);
          if (!isFinite(val)) { ui.toast('请输入有效数值', 'err'); return; }
        }
        var res = S.setControl(r.id, key, tag, val, '控制台');
        if (!res.ok) { ui.toast(res.error || '写入失败', 'err'); return; }
        ui.toast('已写入 ' + key + '.' + tag + ' ← ' + res.value, 'ok');
      }

      body.innerHTML =
        '<div class="od-stack" style="--od-gap:16px">' +
          (!owner ? '<div class="callout info"><b>只读：</b>控制量写入仅实例所有者可用；下方显示的是当前给定值与执行器实际输出。' + '</div>' : '') +
          (owner && r.state === 'stopped' ? '<div class="callout bad"><b>实例已停止：</b>不能再写入控制量。</div>' : '') +
          '<div class="ctl-grid">' + (acts.length ? acts.map(function (k) { return cardHtml(eng.comps[k]); }).join('') : '<div class="empty sm"><div class="empty-title">这个场景没有可控执行器</div></div>') + '</div>' +
          '<div class="hint">写入与通过 Modbus 线圈 / 保持寄存器写入等价：都会更新对应的设定值，过程模型在下一秒推进时使用新的给定值。执行器的实际输出按各自的爬升 / 跟随时间逼近给定。</div>' +
        '</div>';

      body.onchange = function (e) {
        var el = e.target;
        if (el.getAttribute && el.getAttribute('data-kind') === 'switch') write(el.getAttribute('data-ctl'), el.checked ? 1 : 0);
      };
      body.onclick = function (e) {
        var b = up(e.target, 'data-apply');
        if (!b || b.disabled) return;
        var spec = b.getAttribute('data-apply');
        var inp = body.querySelector('[data-ctl="' + spec + '"]');
        if (inp) write(spec, inp.value);
      };
      return {
        tick: function () {
          Array.prototype.forEach.call(body.querySelectorAll('[data-ctl-read]'), function (el) {
            var c = eng.comps[el.getAttribute('data-ctl-read')];
            if (c) el.innerHTML = statusRds(c);
          });
        },
        destroy: function () { body.onclick = null; body.onchange = null; }
      };
    }

    /* ---------------------------------------------------------------- */
    /* Tab: replay                                                       */
    /* ---------------------------------------------------------------- */
    function mountReplay(body) {
      var hist = eng.history || [];
      if (hist.length < 2) {
        var stateTxt = r.state === 'running' ? '运行中，时钟每推进 1 秒记录一帧' : r.state === 'paused' ? '已暂停，继续时钟后才会产生新记录' : '已停止，不再产生新记录';
        body.innerHTML = '<div class="panel"><div class="panel-body">' +
          '<div class="empty"><div class="empty-title">还没有可回放的历史</div>' +
          '<div class="empty-sub">实例每推进 1 个仿真秒记录一帧（过程量 + 各设备点位读数与质量），最多保留最近 ' + CFG.windowSeconds + ' 秒。当前已记录 ' + hist.length + ' 帧 · ' + stateTxt + '。</div>' +
          '<div class="empty-act"><span class="sub">回放只读取历史帧，不会修改实例时钟、控制量或故障规则。</span></div></div>' +
        '</div></div>';
        return {
          tick: function () { if ((eng.history || []).length >= 2) switchTab('replay'); }
        };
      }

      var FILTERS = [
        { id: 'all', label: '全部' },
        { id: 'sensor', label: '传感器' },
        { id: 'actuator', label: '执行器' },
        { id: 'abnormal', label: '异常' }
      ];
      var cursorT = hist[hist.length - 1].t;
      var playing = false, speed = 1, filter = 'all', timer = null, lastReal = 0, drag = false;

      function snap() {
        var fr = eng.history || [];
        if (!fr.length) return null;
        var first = fr[0].t, last = fr[fr.length - 1].t;
        var t = Math.min(last, Math.max(first, cursorT));
        var idx = Math.round(t - first);
        if (idx < 0) idx = 0;
        if (idx > fr.length - 1) idx = fr.length - 1;
        return { frames: fr, first: first, last: last, idx: idx, frame: fr[idx] };
      }

      function rulesAt(t, key) {
        return (eng.faultRules || []).filter(function (f) {
          if (key && f.component !== key) return false;
          return t >= f.startSeconds && (f.endSeconds == null || t < f.endSeconds);
        });
      }

      function frameRead(f, key, ts) {
        var v = f.values && f.values[key] ? f.values[key][ts.name] : null;
        var q = f.qualities && f.qualities[key] ? f.qualities[key][ts.name] : 'unready';
        return { value: v, quality: q || 'unready' };
      }

      function sensorRulesAt(key, t) {
        var c = eng.comps[key];
        if (!c || !c.isSensor) return [];
        return rulesAt(t, key).filter(function (f) { return c.tags[f.tag] && c.tags[f.tag].kind === 'measure'; });
      }

      function frameTone(key, f) {
        var c = eng.comps[key];
        if (!c) return { tone: 'muted', label: '未知', fault: false };
        if (!c.isSensor) return { tone: 'ok', label: '运行中', fault: false };
        var qual = c.meta.tags.filter(function (ts) { return ts.semantic === 'Measurement'; }).map(function (ts) { return frameRead(f, key, ts); });
        var faults = sensorRulesAt(key, f.t);
        if (faults.length) {
          var kind = faults[faults.length - 1].kind;
          return { tone: kind === 'offline' ? 'bad' : 'warn', label: kind === 'offline' ? '离线' : '故障 · ' + faultName(kind), fault: true };
        }
        if (qual.some(function (x) { return x.quality === 'bad'; })) return { tone: 'bad', label: '数据异常', fault: false };
        if (qual.length && qual.every(function (x) { return x.quality === 'unready'; })) return { tone: 'muted', label: '未就绪', fault: false };
        if (qual.some(function (x) { return x.quality === 'unready'; })) return { tone: 'warn', label: '采样中', fault: false };
        return { tone: 'ok', label: '在线', fault: false };
      }

      function isAbnormal(c, tone) {
        return !!(tone.fault || tone.tone === 'bad' || tone.tone === 'warn' || tone.label === '未就绪');
      }

      function replayGaugeHtml(c, ts, rd, key, t) {
        var faults = rulesAt(t, key).filter(function (f) { return f.tag === ts.name; });
        var fk = faults.length ? faultName(faults[faults.length - 1].kind) : null;
        var pct = rd.quality === 'good' ? rangePct(ts, rd.value) : null;
        var valTxt = tagText(c, ts, rd);
        var lo = ts.min == null ? '' : String(ts.min);
        var hi = ts.max == null ? '' : String(ts.max) + (ts.unit ? ' ' + ts.unit : '');
        return '<div class="gauge' + (rd.quality !== 'good' ? ' is-' + rd.quality : '') + '">' +
          '<div class="gauge-head"><span class="gauge-label">' + esc(ts.displayName) + '</span><span class="gauge-flags">' +
            (fk ? '<span class="q-pill fault" title="回放时刻生效的故障：' + esc(fk) + '"><i></i>' + esc(fk) + '</span>' : '') + qPill(rd.quality) + '</span></div>' +
          '<div class="gauge-main"><span class="gauge-val mono">' + esc(valTxt) + '</span>' +
            (ts.unit ? '<span class="gauge-unit">' + esc(ts.unit) + '</span>' : '') + '</div>' +
          '<div class="gauge-bar" aria-hidden="true"><span class="gauge-track">' +
            (pct == null ? '' : '<span class="gauge-fill" style="width:' + pct.toFixed(1) + '%"></span><span class="gauge-pin" style="left:' + pct.toFixed(1) + '%"></span>') +
          '</span></div>' +
          '<div class="gauge-range mono"><span>' + esc(lo) + '</span><span>' + esc(hi) + '</span></div>' +
        '</div>';
      }

      function replayCardHtml(key, f, tone) {
        var c = eng.comps[key];
        if (!c) return '';
        var ec = c.ec, meta = c.meta;
        var readings = meta.tags.filter(function (ts) { return ts.semantic === 'Measurement' || ts.semantic === 'Status'; });
        var specs = specItems(c);
        var bodyHtml = readings.map(function (ts) {
          var rd = frameRead(f, key, ts);
          if (ts.semantic === 'Status') rd.quality = 'good';
          return replayGaugeHtml(c, ts, rd, key, f.t);
        }).join('');
        if (!bodyHtml) bodyHtml = '<div class="hint">该设备在历史帧中没有可回放的读数。</div>';
        return '<article class="dev-card tone-' + tone.tone + '" data-devcard="' + esc(key) + '">' +
          '<header class="dev-card-head">' +
            '<span class="comp-ico">' + ui.deviceIcon(ec.icon) + '</span>' +
            '<div class="dev-card-id"><b class="dev-card-title">' + esc(ec.title || key) + '</b>' +
              '<span class="dev-card-meta mono">' + esc(key + ' · ' + meta.model + ' · ' + ec.serial) + '</span></div>' +
            '<span class="badge ' + tone.tone + '" title="回放时刻的设备状态"><i class="dot"></i>' + esc(tone.label) + '</span>' +
          '</header>' +
          '<div class="dev-card-body">' + bodyHtml + '</div>' +
          '<footer class="dev-card-foot">' +
            '<span class="dev-foot-specs mono">' + (specs.length ? specs.map(function (s) { return '<span>' + esc(s) + '</span>'; }).join('') : '<span>无仪表参数</span>') + '</span>' +
            '<span class="dev-foot-right"><span class="mono dev-stamp">历史帧 t=' + f.t + ' s · ' + esc(simClockOf(f.t)) + '</span></span>' +
          '</footer>' +
        '</article>';
      }

      function segFilterHtml(f) {
        var counts = { all: 0, sensor: 0, actuator: 0, abnormal: 0 };
        eng.keys.forEach(function (key) {
          var c = eng.comps[key];
          if (!c) return;
          var tone = frameTone(key, f);
          counts.all += 1;
          if (c.isSensor) counts.sensor += 1; else counts.actuator += 1;
          if (isAbnormal(c, tone)) counts.abnormal += 1;
        });
        return '<div class="seg" id="rpFilter" role="group" aria-label="设备筛选">' + FILTERS.map(function (ft) {
          return '<button type="button" class="seg-btn' + (ft.id === filter ? ' active' : '') + '" data-rp-filter="' + ft.id + '">' + ft.label + ' <span class="mono">' + counts[ft.id] + '</span></button>';
        }).join('') + '</div>';
      }

      function chipsHtml(group, list) {
        if (!list.length) return '';
        return '<div class="series-group"><span class="series-title">' + esc(group) + '</span><div class="chips">' +
          list.map(function (d) { return '<button type="button" class="chip chip-btn" data-series="' + esc(d.key) + '">' + esc(d.label) + '</button>'; }).join('') +
        '</div></div>';
      }

      var defs = seriesDefs(eng);
      var sel = {};
      var usedUnits = [];
      var picked = 0;
      defs.some(function (d) {
        if (picked >= 6) return true;
        if (usedUnits.indexOf(d.unit) < 0) {
          if (usedUnits.length >= CFG.maxTrendUnits) return false;
          usedUnits.push(d.unit);
        }
        sel[d.key] = true; picked += 1;
        return false;
      });
      var procDefs = defs.filter(function (d) { return d.key.indexOf('p:') === 0; });
      var sensorDefs = defs.filter(function (d) { return d.key.indexOf('c:') === 0; });

      body.innerHTML =
        '<div class="od-stack" style="--od-gap:16px">' +
          '<section class="panel">' +
            '<div class="panel-head"><h3 class="panel-title">回放时间轴</h3><span class="sub" id="rpSpan"></span></div>' +
            '<div class="panel-body od-stack" style="--od-gap:12px">' +
              '<div class="rp-head">' +
                '<div class="rp-now"><span class="rp-k">回放时刻</span><b class="rp-clock mono" id="rpClock">—</b><span class="rp-sec mono" id="rpSec">—</span></div>' +
                '<div class="rp-live"><span class="rp-k">最新记录</span><b class="mono" id="rpLatest">—</b></div>' +
              '</div>' +
              '<div class="rp-tl" id="rpTl" role="slider" tabindex="0" aria-label="回放时间轴" aria-valuemin="0" aria-valuemax="0" aria-valuenow="0">' +
                '<div class="rp-tl-rail"></div>' +
                '<div class="rp-tl-fill" id="rpFill"></div>' +
                '<div class="rp-tl-spans" id="rpSpans"></div>' +
                '<div class="rp-tl-thumb" id="rpThumb"></div>' +
              '</div>' +
              '<div class="rp-ends mono"><span id="rpStart">—</span><span id="rpEnd">—</span></div>' +
              '<div class="rp-ctl">' +
                '<div class="rp-btns">' +
                  '<button type="button" class="btn ghost sm" data-rp="start" title="回到最早一帧">起始</button>' +
                  '<button type="button" class="btn ghost sm" data-rp="prev" title="后退 1 个仿真秒">−1 s</button>' +
                  '<button type="button" class="btn primary sm rp-play" data-rp="toggle" id="rpToggle"></button>' +
                  '<button type="button" class="btn ghost sm" data-rp="next" title="前进 1 个仿真秒">+1 s</button>' +
                  '<button type="button" class="btn ghost sm" data-rp="latest" title="跳到最新记录">最新</button>' +
                '</div>' +
                '<div class="rp-aux"><span class="rp-k">回放倍速</span><div class="seg" id="rpSpeed" role="group" aria-label="回放倍速">' +
                  [1, 2, 4].map(function (s) { return '<button type="button" class="seg-btn' + (s === speed ? ' active' : '') + '" data-rp-speed="' + s + '">×' + s + '</button>'; }).join('') +
                '</div></div>' +
              '</div>' +
              '<div class="rp-faults" id="rpFaults"></div>' +
              '<div class="hint">时间轴上的色段是故障规则的生效区间（琥珀为卡滞 / 漂移 / 噪声，红色为断线）。拖动时间轴、点击曲线或聚焦时间轴后按 ← → 可逐秒移动；空格播放或暂停。回放只读取历史帧，不会改变实例时钟与实时状态。</div>' +
            '</div>' +
          '</section>' +
          '<div class="stat-row" id="rpProc"></div>' +
          '<div id="rpSummary"></div>' +
          '<section class="panel">' +
            '<div class="panel-head"><h3 class="panel-title">回放时刻设备状态</h3><div class="panel-tools" id="rpFilterWrap"></div></div>' +
            '<div class="panel-body od-stack" style="--od-gap:12px">' +
              '<div class="tel-grid" id="rpDevices"></div>' +
              '<div class="hint">读数、质量与执行器实际输出取自所选时刻的历史帧，设备状态与下方曲线同步到同一时刻。故障标签按当前故障规则与该时刻匹配。历史帧不保存控制量（给定值）的过去值，因此执行器只显示实际输出，不显示当时的给定值。</div>' +
            '</div>' +
          '</section>' +
          '<section class="panel">' +
            '<div class="panel-head"><h3 class="panel-title">回放曲线</h3><span class="sub">同一窗口 · 竖线为回放时刻 · 点击曲线跳转</span></div>' +
            '<div class="panel-body od-stack" style="--od-gap:10px">' +
              '<div id="rpSeries">' + chipsHtml('过程量', procDefs) + chipsHtml('设备测量', sensorDefs) + '</div>' +
              '<div class="legend" id="rpLegend"></div>' +
              '<div id="rpChart"></div>' +
              '<div class="hint">曲线覆盖当前保留的全部历史帧（最多 ' + CFG.windowSeconds + ' 秒）；传感器读数只在质量为「正常」时连线。在曲线上点击可把回放时刻跳到对应位置，竖线上的圆点是该时刻各曲线的取值。</div>' +
            '</div>' +
          '</section>' +
        '</div>';

      var d = {};
      ['rpSpan', 'rpClock', 'rpSec', 'rpLatest', 'rpTl', 'rpSpans', 'rpFill', 'rpThumb', 'rpStart', 'rpEnd', 'rpToggle', 'rpSpeed', 'rpFaults', 'rpProc', 'rpSummary', 'rpFilterWrap', 'rpDevices', 'rpSeries', 'rpLegend', 'rpChart'].forEach(function (id) { d[id] = body.querySelector('#' + id); });

      var chartEl = d.rpChart;
      var chart = charts.line(chartEl, { height: 280, clockOf: function (t) { return U.simClockAt(CFG.simStartSeconds + t); } });
      var curEl = document.createElement('div');
      curEl.className = 'rp-cur';
      curEl.style.display = 'none';
      var dotsEl = document.createElement('div');
      dotsEl.className = 'rp-dots';

      function syncToggle() {
        if (!d.rpToggle) return;
        d.rpToggle.innerHTML = playing ? ui.icon('pause') + '<span>暂停回放</span>' : ui.icon('play') + '<span>播放回放</span>';
      }

      function stopPlay() {
        if (timer) { clearInterval(timer); timer = null; }
        if (playing) { playing = false; syncToggle(); }
      }

      function playStep() {
        var s = snap();
        if (!s) { stopPlay(); return; }
        var now = Date.now();
        var dt = Math.min(0.4, (now - lastReal) / 1000);
        lastReal = now;
        var next = cursorT + dt * speed;
        if (next >= s.last) { cursorT = s.last; stopPlay(); }
        else cursorT = next;
        refreshInstant();
      }

      function startPlay() {
        var s = snap();
        if (!s) return;
        if (s.last <= s.first) { ui.toast('历史只有 1 帧，暂时无法播放回放', 'err'); return; }
        if (cursorT >= s.last - 1e-6) cursorT = s.first;
        playing = true;
        lastReal = Date.now();
        if (!timer) timer = setInterval(playStep, 100);
        syncToggle();
        refreshInstant();
      }

      function jumpTo(t) {
        var s = snap();
        if (!s) return;
        cursorT = Math.min(s.last, Math.max(s.first, t));
        stopPlay();
        refreshInstant();
      }

      function posCursor(idx) {
        var L = chart.layout;
        if (!L || !chart.times.length) {
          curEl.style.display = 'none';
          dotsEl.innerHTML = '';
          return;
        }
        idx = Math.max(0, Math.min(chart.times.length - 1, idx));
        var t = chart.times[idx];
        var frac = (t - L.tMin) / (L.tMax - L.tMin);
        frac = Math.max(0, Math.min(1, frac));
        var cx = L.x0 + frac * (L.x1 - L.x0);
        if (curEl.parentNode !== chartEl) chartEl.appendChild(curEl);
        if (dotsEl.parentNode !== chartEl) chartEl.appendChild(dotsEl);
        curEl.style.display = 'block';
        curEl.style.left = cx.toFixed(1) + 'px';
        curEl.style.top = L.y0 + 'px';
        curEl.style.height = (L.y1 - L.y0) + 'px';
        dotsEl.innerHTML = chart.series.map(function (s) {
          var r = s.axis === 'right' && L.right ? L.right : L.left;
          if (!r) return '';
          var v = s.values[idx];
          if (v == null || !isFinite(v)) return '';
          var y = L.y1 - (v - r[0]) / (r[1] - r[0]) * (L.y1 - L.y0);
          if (y < L.y0 - 1 || y > L.y1 + 1) return '';
          return '<i style="left:' + cx.toFixed(1) + 'px;top:' + y.toFixed(1) + 'px;background:' + (s.color || charts.PALETTE[0]) + '"></i>';
        }).join('');
      }

      function drawChart(fr, idx) {
        var list = seriesDefs(eng);
        var times = fr.map(function (x) { return x.t; });
        var chosen = list.filter(function (x) { return sel[x.key]; });
        var units = [];
        chosen.forEach(function (x) { if (units.indexOf(x.unit) < 0) units.push(x.unit); });
        var series = chosen.map(function (x, i) {
          return {
            label: x.label, unit: x.unit, color: charts.PALETTE[i % charts.PALETTE.length],
            axis: units.length > 1 && units.indexOf(x.unit) === 1 ? 'right' : 'left',
            values: fr.map(function (x2) { var v = x.get(x2); return v == null || !isFinite(v) ? null : v; })
          };
        });
        chart.set(times, series);
        d.rpLegend.innerHTML = chosen.length
          ? chosen.map(function (x, i) {
              return '<span class="legend-item"><i class="sw" style="background:' + charts.PALETTE[i % charts.PALETTE.length] + '"></i>' + esc(x.label) +
                (x.unit ? ' <span class="sub">' + esc(x.unit) + '</span>' : '') + '</span>';
            }).join('') + (units.length > 1 ? '<span class="legend-note sub">左轴 ' + esc(units[0] || '—') + ' · 右轴 ' + esc(units[1] || '—') + '</span>' : '')
          : '<span class="sub">没有选中的曲线，点上方标签可添加。</span>';
        Array.prototype.forEach.call(d.rpSeries.querySelectorAll('[data-series]'), function (b) {
          b.classList.toggle('active', !!sel[b.getAttribute('data-series')]);
        });
        posCursor(idx);
      }

      function refreshInstant() {
        var s = snap();
        if (!s) return;
        var fr = s.frames, f = s.frame, n = fr.length;
        var frac = n > 1 ? s.idx / (n - 1) : 1;

        d.rpSpan.textContent = '已记录 ' + n + ' 帧 · 仿真 ' + s.first + ' – ' + s.last + ' s（' + simClockOf(s.first) + ' – ' + simClockOf(s.last) + '）';
        d.rpClock.textContent = simClockOf(f.t);
        d.rpSec.textContent = '仿真 ' + f.t + ' s';
        d.rpLatest.textContent = simClockOf(s.last) + ' · ' + s.last + ' s';
        d.rpFill.style.width = (frac * 100).toFixed(2) + '%';
        d.rpThumb.style.left = (frac * 100).toFixed(2) + '%';
        d.rpTl.setAttribute('aria-valuemin', String(s.first));
        d.rpTl.setAttribute('aria-valuemax', String(s.last));
        d.rpTl.setAttribute('aria-valuenow', String(f.t));
        d.rpTl.setAttribute('aria-valuetext', simClockOf(f.t) + '，仿真 ' + f.t + ' 秒');
        d.rpStart.textContent = simClockOf(s.first) + ' · ' + s.first + ' s';
        d.rpEnd.textContent = simClockOf(s.last) + ' · ' + s.last + ' s';

        var span = Math.max(1, s.last - s.first);
        var rules = (eng.faultRules || []).filter(function (x) { return x.startSeconds <= s.last && (x.endSeconds == null || x.endSeconds > s.first); });
        d.rpSpans.innerHTML = rules.map(function (x) {
          var a = Math.max(s.first, x.startSeconds);
          var b = Math.min(s.last, x.endSeconds == null ? s.last : x.endSeconds);
          var left = (a - s.first) / span * 100;
          var w = Math.max(1.2, (Math.max(a + 1, b) - a) / span * 100);
          w = Math.min(100 - left, w);
          var nm = faultName(x.kind) + ' · ' + x.component + '.' + tagLabel(eng.comps[x.component], x.tag) + ' · ' + x.startSeconds + '–' + (x.endSeconds == null ? '不自动恢复' : x.endSeconds + ' s');
          return '<span class="rp-span' + (x.kind === 'offline' ? ' is-bad' : '') + '" style="left:' + left.toFixed(2) + '%;width:' + w.toFixed(2) + '%" title="' + esc(nm) + '"></span>';
        }).join('');

        var active = (eng.faultRules || []).filter(function (x) { return f.t >= x.startSeconds && (x.endSeconds == null || f.t < x.endSeconds); });
        if (active.length) {
          d.rpFaults.innerHTML = '<span class="rp-k">该时刻生效的故障规则</span>' + active.map(function (x) {
            var c = eng.comps[x.component];
            return '<span class="fx-chip is-static' + (x.kind === 'offline' ? ' is-bad' : '') + '" title="' + esc(x.component + '.' + x.tag + ' · ' + x.kind + ' · ' + x.startSeconds + '–' + (x.endSeconds == null ? '不自动恢复' : x.endSeconds + ' s') + (x.script ? ' · 场景剧本' : ' · 运行时注入')) + '"><i class="dot"></i><span>' +
              esc(faultName(x.kind) + ' · ' + (c ? (c.ec.title || x.component) : x.component) + ' · ' + tagLabel(c, x.tag)) + '</span></span>';
          }).join('');
        } else {
          d.rpFaults.innerHTML = '<span class="rp-k">该时刻生效的故障规则</span><span class="fx-idle"><i class="dot"></i>' + (rules.length ? '没有生效中的故障' : '当前规则集中没有与回放窗口重叠的故障') + '</span>';
        }

        var p = f.process || {};
        var out = SIM.outdoorAt(eng.params, CFG.simStartSeconds + Math.floor(f.t));
        function pc(label, value, unit, sub) {
          return '<div class="stat-card"><div class="stat-label">' + label + '</div><div class="stat-value mono">' + value + ' <span class="unit">' + unit + '</span></div><div class="stat-sub">' + sub + '</div></div>';
        }
        d.rpProc.innerHTML =
          pc('回放 · 室内温度', U.fmt(p.temperature, 2), '℃', '室外 ' + U.fmt(out.temperature, 1) + ' ℃ · 帧 t=' + f.t + ' s') +
          pc('回放 · 室内湿度', U.fmt(p.humidity, 2), '%RH', '室外 ' + U.fmt(out.humidity, 0) + ' %RH · 取自已记录的过程量') +
          pc('回放 · 室内光照', U.fmt(p.light, 0), 'lux', '室外 ' + U.fmt(out.light, 0) + ' lux · 遮阳与补光叠加') +
          pc('回放 · CO₂ 浓度', U.fmt(p.co2, 1), 'ppm', '室外 ' + U.fmt(out.co2, 0) + ' ppm · 取自已记录的过程量');

        var counts = { total: 0, sensors: 0, normal: 0, faulty: 0, unready: 0 };
        var tones = {};
        eng.keys.forEach(function (key) {
          var c = eng.comps[key];
          if (!c) return;
          counts.total += 1;
          if (c.isSensor) counts.sensors += 1;
          var tone = frameTone(key, f);
          tones[key] = tone;
          if (tone.fault || tone.tone === 'bad') counts.faulty += 1;
          else if (tone.label === '未就绪' || tone.label === '采样中') counts.unready += 1;
          else counts.normal += 1;
        });
        function cell(label, value, sub, cls) {
          return '<div class="tel-cell"><span class="tel-k">' + label + '</span><b class="tel-v mono' + (cls ? ' ' + cls : '') + '">' + value + '</b><span class="tel-sub">' + sub + '</span></div>';
        }
        d.rpSummary.innerHTML = '<div class="tel-summary">' +
          cell('设备总数', counts.total, counts.sensors + ' 传感器 · ' + (counts.total - counts.sensors) + ' 执行器', '') +
          cell('读数正常', counts.normal, '质量正常、无生效故障', counts.normal > 0 ? 'is-ok' : 'is-muted') +
          cell('异常 · 故障', counts.faulty, '断线 / 卡滞 / 漂移 / 噪声 / 坏质量', counts.faulty > 0 ? 'is-bad' : 'is-muted') +
          cell('未就绪', counts.unready, '该时刻尚未完成首次采样', counts.unready > 0 ? 'is-warn' : 'is-muted') +
        '</div>';

        var shown = [];
        eng.keys.forEach(function (key) {
          var c = eng.comps[key];
          if (!c) return;
          var tone = tones[key] || frameTone(key, f);
          var ok = filter === 'all' ? true :
            filter === 'abnormal' ? isAbnormal(c, tone) :
            filter === 'sensor' ? c.isSensor : !c.isSensor;
          if (ok) shown.push(replayCardHtml(key, f, tone));
        });
        d.rpDevices.innerHTML = shown.length ? shown.join('') :
          '<div class="empty sm" style="grid-column:1/-1"><div class="empty-title">该时刻没有符合筛选条件的设备</div><div class="empty-sub">换一个筛选条件，或把回放时刻移到故障发生的时段。</div></div>';
        d.rpFilterWrap.innerHTML = segFilterHtml(f);

        drawChart(fr, s.idx);
      }

      function toggleSeries(k) {
        var list = seriesDefs(eng);
        var def = list.filter(function (x) { return x.key === k; })[0];
        if (!def) return;
        if (sel[k]) {
          delete sel[k];
        } else {
          var chosen = list.filter(function (x) { return sel[x.key]; });
          if (chosen.length >= CFG.maxTrendSeries) { ui.toast('最多同时显示 ' + CFG.maxTrendSeries + ' 条曲线', 'err'); return; }
          var units = [];
          chosen.forEach(function (x) { if (units.indexOf(x.unit) < 0) units.push(x.unit); });
          if (units.indexOf(def.unit) < 0 && units.length >= CFG.maxTrendUnits) {
            ui.toast('最多同时显示 ' + CFG.maxTrendUnits + ' 种单位，当前已是 ' + units.join(' 与 ') + '；先取消一个其他单位的曲线', 'err');
            return;
          }
          sel[k] = true;
        }
        var s = snap();
        if (s) refreshInstant();
      }

      function seekX(clientX) {
        var s = snap();
        if (!s) return;
        var rect = d.rpTl.getBoundingClientRect();
        if (!(rect.width > 0)) return;
        var frac = U.clamp((clientX - rect.left) / rect.width, 0, 1);
        var idx = Math.round(frac * (s.frames.length - 1));
        stopPlay();
        cursorT = s.frames[idx].t;
        refreshInstant();
      }
      function onMove(e) { if (drag) seekX(e.clientX); }
      function onUp() { drag = false; }

      d.rpTl.addEventListener('mousedown', function (e) {
        if (e.button != null && e.button !== 0) return;
        drag = true;
        try { d.rpTl.focus(); } catch (err) {}
        seekX(e.clientX);
        e.preventDefault();
      });
      document.addEventListener('mousemove', onMove);
      document.addEventListener('mouseup', onUp);
      d.rpTl.addEventListener('keydown', function (e) {
        var s = snap();
        if (!s) return;
        var k = e.key, t = s.frame.t, handled = true;
        if (k === 'ArrowLeft' || k === 'ArrowDown') t -= 1;
        else if (k === 'ArrowRight' || k === 'ArrowUp') t += 1;
        else if (k === 'PageUp') t -= 10;
        else if (k === 'PageDown') t += 10;
        else if (k === 'Home') t = s.first;
        else if (k === 'End') t = s.last;
        else if (k === ' ' || k === 'Spacebar') { e.preventDefault(); if (playing) stopPlay(); else startPlay(); return; }
        else handled = false;
        if (!handled) return;
        e.preventDefault();
        jumpTo(t);
      });

      chartEl.addEventListener('click', function (e) {
        var L = chart.layout;
        if (!L || !chart.times.length) return;
        var rect = chartEl.getBoundingClientRect();
        var px = e.clientX - rect.left;
        if (px < L.x0 - 6 || px > L.x1 + 6) return;
        var t = L.tMin + U.clamp((px - L.x0) / (L.x1 - L.x0), 0, 1) * (L.tMax - L.tMin);
        var idx = 0, best = Infinity;
        for (var i = 0; i < chart.times.length; i++) {
          var diff = Math.abs(chart.times[i] - t);
          if (diff < best) { best = diff; idx = i; }
        }
        jumpTo(chart.times[idx]);
      });

      body.onclick = function (e) {
        var b = up(e.target, 'data-rp');
        if (b) {
          var act = b.getAttribute('data-rp');
          var s = snap();
          if (!s) return;
          if (act === 'toggle') { if (playing) stopPlay(); else startPlay(); return; }
          if (act === 'prev') { jumpTo(s.frames[Math.max(0, s.idx - 1)].t); return; }
          if (act === 'next') { jumpTo(s.frames[Math.min(s.frames.length - 1, s.idx + 1)].t); return; }
          if (act === 'start') { jumpTo(s.first); return; }
          if (act === 'latest') { jumpTo(s.last); return; }
        }
        b = up(e.target, 'data-rp-speed');
        if (b) {
          speed = Number(b.getAttribute('data-rp-speed')) || 1;
          Array.prototype.forEach.call(d.rpSpeed.querySelectorAll('[data-rp-speed]'), function (x) {
            x.classList.toggle('active', Number(x.getAttribute('data-rp-speed')) === speed);
          });
          return;
        }
        b = up(e.target, 'data-rp-filter');
        if (b) { filter = b.getAttribute('data-rp-filter'); refreshInstant(); return; }
        b = up(e.target, 'data-series');
        if (b) { toggleSeries(b.getAttribute('data-series')); return; }
      };

      syncToggle();
      refreshInstant();

      return {
        tick: function () { refreshInstant(); },
        resize: function () { refreshInstant(); },
        destroy: function () {
          if (timer) { clearInterval(timer); timer = null; }
          playing = false; drag = false;
          document.removeEventListener('mousemove', onMove);
          document.removeEventListener('mouseup', onUp);
          body.onclick = null;
          chart.destroy();
        }
      };
    }

    /* ---------------------------------------------------------------- */
    /* Tab: connect                                                      */
    /* ---------------------------------------------------------------- */
    function mountConnect(body) {
      var revealed = revealUntil > Date.now();

      function credRow(label, valueHtml, copyVal, note) {
        return '<div class="cred"><div class="cred-k"><span>' + label + '</span>' + (note ? '<em>' + esc(note) + '</em>' : '') + '</div>' +
          '<div class="cred-v">' + valueHtml + (copyVal != null ? '<button class="btn sm ghost" type="button" data-act="copy" data-copy="' + esc(copyVal) + '">' + ui.icon('copy') + '<span>复制</span></button>' : '') + '</div></div>';
      }

      function html() {
        if (!owner) {
          return '<div class="od-stack" style="--od-gap:16px">' +
            '<div class="callout bad"><b>仅实例所有者可见：</b>连接凭据（激活令牌、MQTT 口令）、站号表与接线单只出现在所有者（' + esc(ui.accountName(r.owner)) + '）的连接指南里。教师与其他参与者查看的是不含站号与凭据的只读视图。</div>' +
            '<section class="panel"><div class="panel-head"><h3 class="panel-title">连接概况</h3></div><div class="panel-body"><div class="kv-grid">' +
              kv('实例编号', r.id) + kv('所有者', ui.accountName(r.owner) + ' · ' + r.owner) + kv('模式', r.mode === 'shared' ? '共享一份（只读同看）' : '独立副本') +
              kv('端口', r.state === 'stopped' ? '已回收' : String(r.port)) + kv('Modbus 主机', CFG.publicHost) +
              kv('Modbus 激活', r.activated ? '已激活' : '未激活') +
            '</div></div></section>' +
            '<div class="hint">站号是 Modbus 写权限的边界。需要接线单或连接信息时，请让所有者在其页面上导出接线单（不含凭据）后发给你。</div>' +
          '</div>';
        }
        var stopped = r.state === 'stopped';
        var act = r.activated;
        var tokenHtml, mqUser, mqPass;
        if (stopped) {
          tokenHtml = '<span class="muted">实例已停止，令牌已失效</span>';
          mqUser = '<span class="masked mono">••••••••••••</span>';
          mqPass = '<span class="masked mono">••••••••••••••••</span>';
        } else if (revealed) {
          tokenHtml = act && r.token ? '<code class="secret mono">' + esc(r.token) + '</code>' : '<span class="muted">尚未激活，激活后生成令牌</span>';
          mqUser = '<code class="secret mono">sim-' + esc(r.id) + '</code>';
          mqPass = '<code class="secret mono">' + esc(S.mqttPassword(r)) + '</code>';
        } else {
          tokenHtml = act ? '<span class="masked mono">••••••••••••••••••••••••</span>' : '<span class="muted">尚未激活，激活后生成令牌</span>';
          mqUser = '<span class="masked mono">••••••••••••••••</span>';
          mqPass = '<span class="masked mono">••••••••••••••••</span>';
        }
        var left = revealed ? Math.max(0, Math.ceil((revealUntil - Date.now()) / 1000)) : 0;
        var revealBtn = revealed
          ? '<button class="btn ghost sm" type="button" data-act="hide">立即隐藏</button>'
          : '<button class="btn primary sm" type="button" data-act="reveal">' + ui.icon('eye') + '<span>显示凭据（' + (REVEAL_MS / 1000) + ' 秒）</span></button>';

        var modbusAct = '';
        if (!stopped) {
          modbusAct = act
            ? '<button class="btn ghost danger-text" type="button" data-act="deactivate">撤销激活</button>'
            : '<button class="btn primary" type="button" data-act="activate">' + ui.icon('link') + '<span>激活 Modbus</span></button>';
        }

        var groupRows = eng.exp.groups.map(function (g) {
          var comps = eng.exp.components.filter(function (c) { return c.groupKey === g.key; });
          return '<tr><td class="mono strong">' + g.station + '</td>' +
            '<td><b>' + esc(g.displayName) + '</b><div class="sub mono">' + esc(g.key) + ' · ' + esc(g.type) + '</div></td>' +
            '<td>' + (g.source === 'stock' ? '<span class="badge signal">库存</span>' : '<span class="badge muted">生成</span>') + '</td>' +
            '<td>' + (g.error ? '<span class="bad">' + esc(g.error) + '</span>' : comps.map(function (c) {
              return '<div>' + esc(c.title) + ' <span class="sub mono">' + esc(c.key) + ' · ' + esc(c.serial) + '</span></div>';
            }).join('')) + '</td></tr>';
        }).join('');

        return '<div class="od-stack" style="--od-gap:16px">' +
          '<div class="callout info"><b>连接指南只属于所有者：</b>凭据默认隐藏，点「显示凭据」后只显示 ' + (REVEAL_MS / 1000) + ' 秒，超时自动重新隐藏。Modbus 令牌只在激活时生成，撤销激活或停止实例即失效；MQTT 口令每个实例独立。' + (revealed ? ' <b class="ok-text">当前已显示，剩余 <span data-reveal-left>' + left + '</span> 秒。</b>' : '') + '</div>' +

          '<section class="panel"><div class="panel-head"><h3 class="panel-title">Step 1 · 激活 Modbus 连接</h3>' +
            (stopped ? '<span class="badge muted"><i class="dot"></i>已停止</span>' : act ? '<span class="badge ok"><i class="dot"></i>已激活</span>' : '<span class="badge warn"><i class="dot"></i>未激活</span>') +
          '</div><div class="panel-body od-stack" style="--od-gap:12px">' +
            '<div class="kv-grid">' +
              kv('主机', CFG.publicHost) + kv('端口', stopped ? '已回收' : String(r.port)) +
              kv('单元号（站号）', '见下方站号表') + kv('端口池', CFG.portPool[0] + '–' + CFG.portPool[1]) +
              kv('激活来源 IP', act ? (r.activatedIp || '—') : '—') + kv('激活时间', act && r.activatedAt ? hms(r.activatedAt) : '—') +
              kv('最近活动', r.lastActivityAt ? hms(r.lastActivityAt) : '—') + kv('空闲自动撤销', CFG.activationIdleMinutes + ' 分钟') +
            '</div>' +
            '<div class="od-row">' + modbusAct +
              (act ? '<span class="hint">激活后只有所有者拿得到令牌；输入输出类请求需带上令牌与站号。</span>' : '<span class="hint">未激活时端口已预占但拒绝连接；激活后记录来源 IP 并生成一次性明文令牌。</span>') +
            '</div>' +
          '</div></section>' +

          '<section class="panel"><div class="panel-head"><h3 class="panel-title">Step 2 · 凭据</h3>' + revealBtn + '</div><div class="panel-body">' +
            '<div class="creds">' +
              credRow('Modbus 连接令牌', tokenHtml, revealed && act && r.token ? r.token : null, '明文只在激活时生成') +
              credRow('MQTT 用户名', mqUser, revealed && !stopped ? 'sim-' + r.id : null, '每实例独立') +
              credRow('MQTT 口令', mqPass, revealed && !stopped ? S.mqttPassword(r) : null, '每实例独立') +
            '</div>' +
            '<div class="hint">' + (revealed ? '复制后请妥善保管；' + (REVEAL_MS / 1000) + ' 秒后界面会自动重新隐藏这些值。' : '点右上角「显示凭据」查看明文，' + (REVEAL_MS / 1000) + ' 秒后自动隐藏。') + '</div>' +
          '</div></section>' +

          '<section class="panel"><div class="panel-head"><h3 class="panel-title">MQTT 接入参数</h3><span class="sub">主题前缀 sim/' + esc(r.id) + '</span></div><div class="panel-body">' +
            '<div class="kv-grid">' +
              kv('Broker 主机', CFG.publicHost) + kv('端口', String(CFG.mqttPort)) +
              kv('主题前缀', 'sim/' + r.id) + kv('心跳', CFG.mqttHeartbeatSeconds + ' 秒') +
              kv('遥测周期', CFG.telemetryPeriodSeconds + ' 秒 · 变化立即发布') +
              kv('主题格式', 'sim/{runId}/g{站号}/{设备}/telemetry|command|status') +
            '</div>' +
            '<div class="hint">遥测主题由设备所在组的站号决定；命令主题只对执行器有意义（发布到 command）。完整样例报文见「协议调试」页。</div>' +
          '</div></section>' +

          '<section class="panel"><div class="panel-head"><h3 class="panel-title">站号与设备组</h3><span class="sub">' + eng.exp.groups.length + ' 个站号 · ' + eng.exp.components.length + ' 台设备</span></div>' +
            '<div class="panel-body flush"><div class="table-wrap"><table class="data"><thead><tr><th>站号</th><th>设备组</th><th>来源</th><th>展开出的设备（key · 序列号）</th></tr></thead><tbody>' + groupRows + '</tbody></table></div></div>' +
            '<div class="panel-body"><div class="hint">站号按设备组顺序 1…n 分配，是该组的 Modbus 单元号，也是写权限的边界。不寻址的执行器不占站号，可用控制台或 MQTT 操作。</div></div>' +
          '</section>' +

          '<section class="panel"><div class="panel-head"><h3 class="panel-title">Step 3 · 接线单</h3><span class="sub">不含任何凭据</span></div><div class="panel-body od-stack" style="--od-gap:10px">' +
            '<p class="modal-text">接线单列出站号、设备组与每个点位的寄存器地址、类型、倍率与读写属性，可直接发给学生导入采集程序配置；它与点表一致，随场景展开即时生成。</p>' +
            '<div class="od-row">' +
              '<button class="btn primary" type="button" data-act="dl-json">' + ui.icon('download') + '<span>下载接线单 JSON</span></button>' +
              '<button class="btn ghost" type="button" data-act="dl-csv">' + ui.icon('download') + '<span>下载点表 CSV</span></button>' +
            '</div>' +
            '<div class="hint">文件：wiring-' + esc(r.id) + '.json / wiring-' + esc(r.id) + '.csv（CSV 带 BOM，Excel 可直接打开）。</div>' +
          '</div></section>' +
        '</div>';
      }

      function render() { body.innerHTML = html(); }
      render();

      body.onclick = function (e) {
        var b = up(e.target, 'data-act');
        if (!b) return;
        var act = b.getAttribute('data-act');
        if (act === 'activate') {
          revealUntil = Date.now() + REVEAL_MS;
          var res = S.activateRun(r.id);
          if (!res.ok) { revealUntil = 0; ui.toast(res.error || '激活失败', 'err'); render(); return; }
          ui.toast('Modbus 已激活 · 端口 ' + r.port + ' · 令牌仅显示 ' + (REVEAL_MS / 1000) + ' 秒', 'ok');
        } else if (act === 'deactivate') {
          revealUntil = 0;
          var d = S.deactivateRun(r.id);
          if (!d.ok) ui.toast(d.error || '撤销失败', 'err'); else ui.toast('已撤销 Modbus 激活，令牌失效', 'ok');
        } else if (act === 'reveal') {
          revealUntil = Date.now() + REVEAL_MS;
          render();
        } else if (act === 'hide') {
          revealUntil = 0;
          render();
        } else if (act === 'copy') {
          var text = b.getAttribute('data-copy') || '';
          ui.copy(text).then(function (ok) { ui.toast(ok ? '已复制到剪贴板' : '复制失败，请手动选择复制', ok ? 'ok' : 'err'); });
        } else if (act === 'dl-json') {
          ui.download('wiring-' + r.id + '.json', JSON.stringify(vs.wiringObject(r, eng.exp), null, 2), 'application/json');
        } else if (act === 'dl-csv') {
          ui.download('wiring-' + r.id + '.csv', vs.wiringCSV(r, eng.exp), 'text/csv');
        }
      };

      return {
        tick: function () {
          if (!revealUntil) return;
          var left = Math.ceil((revealUntil - Date.now()) / 1000);
          if (left <= 0) { revealUntil = 0; render(); return; }
          var el = body.querySelector('[data-reveal-left]');
          if (el) el.textContent = String(left);
        },
        destroy: function () { body.onclick = null; }
      };
    }

    /* ---------------------------------------------------------------- */
    /* Tab: protocol                                                     */
    /* ---------------------------------------------------------------- */
    function mountProtocol(body) {
      var allBindings = eng.exp.bindings.holding.concat(eng.exp.bindings.coil);
      var lastQuery = null;
      var mqKey = eng.keys.filter(function (k) { return eng.comps[k].isSensor; })[0] || eng.keys[0];

      function bindingsTableHtml() {
        if (!allBindings.length) return '<div class="hint pad">这个实例没有任何可寻址点位。</div>';
        return '<div class="table-wrap"><table class="data"><thead><tr>' +
          '<th>显示地址</th><th>区</th><th>设备</th><th>点位</th><th>语义</th><th>类型</th><th>倍率 / 单位</th><th>读写</th><th>原始字</th>' +
          '</tr></thead><tbody>' + allBindings.map(function (b, i) {
            return '<tr><td class="mono strong">' + esc(b.address) + '</td>' +
              '<td>' + (b.area === 'coil' ? '线圈' : '保持寄存器') + '</td>' +
              '<td>' + esc(b.componentTitle) + ' <span class="sub mono">' + esc(b.component) + '</span></td>' +
              '<td>' + esc(b.tagDisplay) + ' <span class="sub mono">' + esc(b.tag) + '</span></td>' +
              '<td><span class="sub">' + esc(vs.semName(b.semantic)) + '</span></td>' +
              '<td class="mono">' + esc(b.dataType) + (b.width > 1 ? ' <span class="sub">×' + b.width + ' 字</span>' : '') + '</td>' +
              '<td class="mono">' + b.scale + (b.unit ? ' · ' + esc(b.unit) : '') + '</td>' +
              '<td>' + (b.access === 'Read' ? '<span class="muted">只读</span>' : '<span class="chip write">可写</span>') + '</td>' +
              '<td class="mono" data-raw="' + i + '">' + rawHex(b) + '</td></tr>';
          }).join('') + '</tbody></table></div>';
      }

      function rawHex(b) {
        return SIM.rawAt(eng, b.area, b.offset, b.width).map(hex4).join(' ');
      }

      function previewHtml() {
        if (!lastQuery) return '<div class="empty sm"><div class="empty-title">还没有读取</div><div class="empty-sub">选择站号、区域与起始偏移后点「读取」，这里会给出请求 / 响应报文与解码后的点位值。</div></div>';
        var res = SIM.modbusPreview(eng, lastQuery.station, lastQuery.area, lastQuery.offset, lastQuery.count);
        if (!res.ok) return '<div class="callout bad">' + esc(res.error || '读取失败') + '</div>';
        var rows = res.rows.length
          ? '<div class="table-wrap"><table class="data"><thead><tr><th>显示地址</th><th>设备 · 点位</th><th>原始字</th><th>解码值</th></tr></thead><tbody>' + res.rows.map(function (row) {
              var b = row.binding;
              var val;
              if (b.area === 'coil') val = row.value ? '1（得电）' : '0（失电）';
              else if (b.semantic === 'Quality') val = row.value + '（' + (['正常', '坏', '未就绪'][row.value] || '—') + '）';
              else val = U.fmt(row.value, b.precision == null ? 2 : b.precision) + (b.unit ? ' ' + esc(b.unit) : '');
              return '<tr><td class="mono strong">' + esc(b.address) + '</td><td>' + esc(b.componentTitle) + ' · ' + esc(b.tagDisplay) + ' <span class="sub mono">' + esc(b.component + '.' + b.tag) + '</span></td>' +
                '<td class="mono">' + row.words.map(hex4).join(' ') + '</td><td class="mono">' + val + '</td></tr>';
            }).join('') + '</tbody></table></div>'
          : '<div class="hint pad">该地址范围内没有分配点位，返回的原始字全为 0。</div>';
        return '<div class="od-stack" style="--od-gap:10px">' +
          '<div class="hex-pair">' +
            '<div class="hex-row"><span class="hex-k">TX 请求</span><code class="hex mono">' + esc(res.tx) + '</code></div>' +
            '<div class="hex-row"><span class="hex-k">RX 响应</span><code class="hex mono">' + esc(res.rx) + '</code></div>' +
          '</div>' +
          '<div class="kv-grid">' +
            kv('功能码', '0x0' + res.fc + '（' + (res.fc === 3 ? '读保持寄存器' : '读线圈') + '）') +
            kv('站号', String(res.station)) + kv('起始偏移', String(res.offset)) + kv('数量', String(res.count)) +
            kv('原始字', res.words.map(hex4).join(' ')) +
          '</div>' +
          rows +
        '</div>';
      }

      function mqPayloadHtml() {
        var c = eng.comps[mqKey];
        if (!c) return '';
        var pay = SIM.telemetryPayload(eng, mqKey);
        var st = c.ec.station;
        var topics = '<div class="kv-grid">' +
          kv('遥测主题', SIM.topic(r.id, st, mqKey, 'telemetry')) +
          kv('命令主题', SIM.topic(r.id, st, mqKey, 'command') + (c.isSensor ? '（仅执行器需要）' : '')) +
          kv('状态主题', SIM.topic(r.id, st, mqKey, 'status')) +
        '</div>';
        return topics +
          '<div class="code-head"><span class="sub">遥测载荷 · 1 秒周期 + 变化触发 · 当前仿真 ' + esc(U.simClockAt(CFG.simStartSeconds + Math.floor(eng.t))) + '</span>' +
            '<button class="btn sm ghost" type="button" data-act="copy" data-copy="' + esc(JSON.stringify(pay)) + '">' + ui.icon('copy') + '<span>复制 JSON</span></button></div>' +
          '<pre class="code mono">' + esc(JSON.stringify(pay, null, 2)) + '</pre>';
      }

      function formHtml() {
        if (!owner) return '';
        return '<section class="panel"><div class="panel-head"><h3 class="panel-title">Modbus 读取预览</h3><span class="sub">仅所有者 · 浏览器内置仿真客户端</span></div><div class="panel-body od-stack" style="--od-gap:12px">' +
          '<div class="mb-form">' +
            '<label class="field"><span class="label">站号</span><select class="select" id="mbStation">' + eng.exp.groups.map(function (g) {
              return '<option value="' + g.station + '">站号 ' + g.station + ' · ' + esc(g.displayName) + '（' + esc(g.key) + '）</option>';
            }).join('') + '</select></label>' +
            '<label class="field"><span class="label">区域</span><select class="select" id="mbArea"><option value="holding">保持寄存器（功能码 03）</option><option value="coil">线圈（功能码 01）</option></select></label>' +
            '<label class="field"><span class="label">起始偏移（零基）</span><input class="input mono" id="mbOffset" type="number" min="0" step="1" value="0"></label>' +
            '<label class="field"><span class="label">数量</span><input class="input mono" id="mbCount" type="number" min="1" max="64" step="1" value="8"></label>' +
            '<button class="btn primary" type="button" data-act="mb-read">读取</button>' +
          '</div>' +
          '<div class="hint">显示地址 40001 对应零基偏移 0；40005 对应偏移 4。UInt32 点位占两个字、高字在前（ABCD）。站号只读取本站号内的点位，其他位置返回 0。</div>' +
          '<div id="mbResult">' + previewHtml() + '</div>' +
        '</div></section>';
      }

      body.innerHTML =
        '<div class="od-stack" style="--od-gap:16px">' +
          (!owner ? '<div class="callout info"><b>只读视图：</b>站号、Modbus 读取预览与 MQTT 主题样例仅所有者可用；下方是去掉站号的点表与实时原始字。</div>' : '') +
          formHtml() +
          '<section class="panel"><div class="panel-head"><h3 class="panel-title">点表 · 实时原始字</h3><span class="sub">' + allBindings.length + ' 个点位 · 不含站号</span></div>' +
            '<div class="panel-body flush">' + bindingsTableHtml() + '</div>' +
            '<div class="panel-body"><div class="hint">原始字按当前传感器读数实时量化：Int16 有符号、UInt16 无符号、UInt32 高字在前；质量镜像点 0 正常 / 1 坏 / 2 未就绪。</div></div></section>' +
          (owner
            ? '<section class="panel"><div class="panel-head"><h3 class="panel-title">MQTT 遥测样例</h3><span class="sub">主题前缀 sim/' + esc(r.id) + '</span></div>' +
                '<div class="panel-body od-stack" style="--od-gap:10px">' +
                  '<label class="field" style="max-width:420px"><span class="label">设备</span><select class="select" id="mqDev">' + eng.keys.map(function (k) {
                    var c = eng.comps[k];
                    return '<option value="' + esc(k) + '"' + (k === mqKey ? ' selected' : '') + '>' + esc(c.ec.title) + '（' + esc(k) + ' · ' + esc(c.typeName) + '）</option>';
                  }).join('') + '</select></label>' +
                  '<div id="mqOut" class="od-stack" style="--od-gap:10px">' + mqPayloadHtml() + '</div>' +
                  '<div class="hint">样例由浏览器内置的仿真客户端按 1 秒周期与变化触发规则生成，用于对照你自己的程序收发；原型不开放真实 TCP / MQTT 端口。</div>' +
                '</div></section>'
            : '') +
        '</div>';

      var mqSel = body.querySelector('#mqDev');
      if (mqSel) mqSel.addEventListener('change', function () { mqKey = mqSel.value; body.querySelector('#mqOut').innerHTML = mqPayloadHtml(); });

      body.onclick = function (e) {
        var b = up(e.target, 'data-act');
        if (!b) return;
        var act = b.getAttribute('data-act');
        if (act === 'copy') {
          ui.copy(b.getAttribute('data-copy') || '').then(function (ok) { ui.toast(ok ? '已复制到剪贴板' : '复制失败', ok ? 'ok' : 'err'); });
        } else if (act === 'mb-read') {
          var station = parseInt(body.querySelector('#mbStation').value, 10);
          var area = body.querySelector('#mbArea').value;
          var offset = Math.max(0, parseInt(body.querySelector('#mbOffset').value, 10) || 0);
          var count = Math.max(1, Math.min(64, parseInt(body.querySelector('#mbCount').value, 10) || 1));
          lastQuery = { station: station, area: area, offset: offset, count: count };
          body.querySelector('#mbResult').innerHTML = previewHtml();
        }
      };

      return {
        tick: function () {
          Array.prototype.forEach.call(body.querySelectorAll('[data-raw]'), function (td) {
            var i = parseInt(td.getAttribute('data-raw'), 10);
            var b = allBindings[i];
            if (b) td.textContent = rawHex(b);
          });
          var mb = body.querySelector('#mbResult');
          if (mb && lastQuery) mb.innerHTML = previewHtml();
          var mq = body.querySelector('#mqOut');
          if (mq) mq.innerHTML = mqPayloadHtml();
        },
        destroy: function () { body.onclick = null; }
      };
    }

    /* ---------------------------------------------------------------- */
    /* Tab: faults                                                       */
    /* ---------------------------------------------------------------- */
    function mountFaults(body) {
      var stopped = r.state === 'stopped';
      var canInject = canManage && !stopped;
      var sensors = eng.keys.filter(function (k) {
        var c = eng.comps[k];
        return c.isSensor && c.meta.tags.some(function (t) { return t.semantic === 'Measurement'; });
      });
      var scriptFaults = (S.scene(r.sceneId) || {}).scriptFaults || [];
      var runtime = r.runtimeFaults || [];

      function faultKind(kind) { return D.FAULT_KINDS[kind] || { name: kind, amplitude: false }; }
      function ruleWindow(f) { return f.startSeconds + ' – ' + (f.endSeconds == null ? '∞' : f.endSeconds) + ' s'; }

      function scriptRows() {
        if (!scriptFaults.length) return '<div class="hint pad">本场景没有剧本故障。剧本故障写在场景里，所有实例展开时自动生效。</div>';
        return '<div class="table-wrap"><table class="data"><thead><tr><th>设备 · 点位</th><th>类型</th><th>仿真时间窗</th><th>幅值</th><th>状态</th><th>备注</th></tr></thead><tbody>' +
          scriptFaults.map(function (f, i) {
            var k = faultKind(f.kind);
            return '<tr><td class="mono">' + esc(f.component) + '.' + esc(f.tag) + '</td>' +
              '<td>' + esc(k.name) + ' <span class="sub">' + esc(f.kind) + '</span></td>' +
              '<td class="mono">' + ruleWindow(f) + '</td>' +
              '<td class="mono">' + (k.amplitude ? esc(String(f.amplitude)) + (k.ampUnit || '') : '—') + '</td>' +
              '<td data-fstat="script-' + i + '">—</td><td>' + esc(f.note || '剧本故障') + '</td></tr>';
          }).join('') + '</tbody></table></div>';
      }

      function runtimeRows() {
        if (!runtime.length) return '<div class="hint pad">还没有运行时故障。' + (canInject ? '到「概览 · 设备遥测与状态」找到要注入的传感器卡片，点底部「注入故障」即可，注入不会通知实例归属者。' : (stopped ? '实例已停止，不能再注入故障。' : '运行时故障由教师或管理员在巡视时注入。')) + '</div>';
        return '<div class="table-wrap"><table class="data"><thead><tr><th>设备 · 点位</th><th>类型</th><th>仿真时间窗</th><th>幅值</th><th>状态</th><th>备注</th>' + (canManage && !stopped ? '<th></th>' : '') + '</tr></thead><tbody>' +
          runtime.map(function (f) {
            var k = faultKind(f.kind);
            return '<tr><td class="mono">' + esc(f.component) + '.' + esc(f.tag) + '</td>' +
              '<td>' + esc(k.name) + ' <span class="sub">' + esc(f.kind) + '</span></td>' +
              '<td class="mono">' + ruleWindow(f) + '</td>' +
              '<td class="mono">' + (k.amplitude ? esc(String(f.amplitude)) + (k.ampUnit || '') : '—') + '</td>' +
              '<td data-fstat="' + esc(f.id) + '">—</td><td>' + esc(f.note || '运行时注入') + '</td>' +
              (canManage && !stopped ? '<td class="ta-r"><button class="btn ghost sm danger-text" type="button" data-act="fx-del" data-id="' + esc(f.id) + '">移除</button></td>' : '') + '</tr>';
          }).join('') + '</tbody></table></div>';
      }

      function launcherHtml() {
        if (!canManage) return '';
        if (stopped) return '<div class="callout bad"><b>实例已停止：</b>不能再注入运行时故障。</div>';
        if (!sensors.length) return '<div class="callout info">这个实例没有可注入故障的传感器测量点位。</div>';
        return '<div class="fx-launch">' +
          '<label class="inline-field"><span>传感器</span><select class="select sm-select" id="fxPick">' + sensors.map(function (k) {
            var c = eng.comps[k];
            return '<option value="' + esc(k) + '">' + esc(c.ec.title) + ' · ' + esc(k) + '</option>';
          }).join('') + '</select></label>' +
          '<button class="btn primary sm" type="button" data-act="fx-launch">' + ui.icon('heat') + '<span>注入故障…</span></button>' +
          '<span class="hint">也可以直接在「概览 · 设备遥测与状态」的传感器卡片底部注入或移除；注入不通知归属者。</span>' +
        '</div>';
      }

      body.innerHTML =
        '<div class="od-stack" style="--od-gap:16px">' +
          '<div class="callout info"><b>故障语义：</b>断线（offline）保留最后有效值、质量变坏；卡滞（stuck）停止更新但质量仍正常，只能从时间戳看出数据陈旧；漂移（drift）与噪声（noise）质量正常。设定值点位不可承载故障。当前仿真 <b class="mono" data-fault-t>' + Math.floor(eng.t) + ' s</b>。</div>' +
          '<section class="panel"><div class="panel-head"><h3 class="panel-title">运行时故障</h3><span class="sub">' + runtime.length + ' 条 · 仅教师 / 管理员可注入与移除</span>' +
            (canInject ? '<button class="btn ghost sm" type="button" data-act="fx-go-overview">' + ui.icon('eye') + '<span>在概览中查看</span></button>' : '') + '</div>' +
            '<div class="panel-body flush">' + runtimeRows() + '</div>' +
            (canManage ? '<div class="panel-body">' + launcherHtml() + '</div>' : '') +
          '</section>' +
          '<section class="panel"><div class="panel-head"><h3 class="panel-title">剧本故障</h3><span class="sub">写在场景里 · 随实例展开生效 · 不可移除</span></div>' +
            '<div class="panel-body flush">' + scriptRows() + '</div></section>' +
        '</div>';

      body.onclick = function (e) {
        var b = up(e.target, 'data-act');
        if (!b) return;
        var act = b.getAttribute('data-act');
        if (act === 'fx-launch') {
          var sel = body.querySelector('#fxPick');
          if (!sel || !sel.value) return;
          openFaultDialog(sel.value);
        } else if (act === 'fx-go-overview') {
          switchTab('overview');
        } else if (act === 'fx-del') {
          var fid = b.getAttribute('data-id');
          ui.confirm({ title: '移除运行时故障', text: '移除后该故障规则立即失效，已发生的数据不受影响。', ok: '移除', danger: true }).then(function (ok) {
            if (!ok) return;
            var rr = S.clearFault(r.id, fid);
            if (!rr.ok) ui.toast(rr.error || '移除失败', 'err'); else ui.toast('已移除运行时故障', 'ok');
          });
        }
      };

      return {
        tick: function () {
          var tEl = body.querySelector('[data-fault-t]');
          if (tEl) tEl.textContent = Math.floor(eng.t) + ' s';
          Array.prototype.forEach.call(body.querySelectorAll('[data-fstat]'), function (td) {
            var id = td.getAttribute('data-fstat');
            var rule = eng.faultRules.filter(function (f) { return f.id === id; })[0];
            td.innerHTML = rule ? faultStatus(rule, eng.t) : '<span class="badge muted">—</span>';
          });
        },
        destroy: function () { body.onclick = null; }
      };
    }

    /* ---------------------------------------------------------------- */
    /* Tab: members                                                      */
    /* ---------------------------------------------------------------- */
    function mountMembers(body) {
      var students = S.state.accounts.filter(function (a) { return a.role === 'student' && a.status === 'active'; });
      var parts = r.participants || [];
      var canAdd = owner && r.mode === 'shared' && r.state !== 'stopped';
      var cands = students.filter(function (a) { return parts.indexOf(a.username) < 0; });

      var rows = parts.length
        ? parts.map(function (p) {
            var a = S.account(p);
            return '<div class="roster-row"><span class="avatar sm">' + esc((a ? a.displayName : p).slice(0, 1)) + '</span>' +
              '<div class="roster-meta"><b>' + esc(a ? a.displayName : p) + '</b><span class="mono">' + esc(p) + '</span></div>' +
              '<div class="roster-stat">' + (a && a.status !== 'active' ? '<span class="badge muted">已停用</span>' : '<span class="badge signal">只读同看</span>') + '</div>' +
              (owner ? '<button class="btn ghost sm danger-text" type="button" data-act="mem-del" data-u="' + esc(p) + '">移出</button>' : '') + '</div>';
          }).join('')
        : '<div class="empty sm"><div class="empty-title">还没有参与者</div><div class="empty-sub">' + (r.mode === 'shared' ? '共享实例创建后，所有者可以在下方邀请学生只读同看。' : '独立副本没有参与者——每个学生各自开自己的实例。') + '</div></div>';

      body.innerHTML =
        '<div class="od-stack" style="--od-gap:16px">' +
          '<div class="callout info"><b>模式：</b>' + (r.mode === 'shared'
            ? '共享一份（教师演示）——所有参与者看到同一份仿真与曲线，但只读；写入、时钟、激活与凭据只属于所有者。'
            : '独立副本——每个实例独立展开设备、独立端口与凭据，没有参与者。') + (r.sameSubnet ? ' 创建时声明了参与者与实例同网段（' + esc(CFG.trustedCidr) + '）。' : ' 未声明同网段。') + '</div>' +
          '<section class="panel"><div class="panel-head"><h3 class="panel-title">参与者</h3><span class="sub">' + parts.length + ' 人 · 只读</span></div>' +
            '<div class="panel-body"><div class="roster">' + rows + '</div></div>' +
            (canAdd
              ? '<div class="panel-foot od-row" style="align-items:flex-end">' +
                  '<label class="field" style="max-width:280px"><span class="label">邀请学生加入（只读同看）</span>' +
                    '<select class="select" id="memSel">' + (cands.length
                      ? cands.map(function (a) { return '<option value="' + esc(a.username) + '">' + esc(a.displayName) + '（' + esc(a.username) + '）</option>'; }).join('')
                      : '<option value="">没有可邀请的学生</option>') + '</select></label>' +
                  '<button class="btn primary" type="button" data-act="mem-add"' + (cands.length ? '' : ' disabled') + '>' + ui.icon('plus') + '<span>加入共享实例</span></button>' +
                '</div>'
              : '') +
          '</section>' +
          '<div class="hint">参与者由所有者邀请与移出；移出后对方立即看不到该实例。' + (r.mode === 'shared' && !owner ? '你当前不是该实例的所有者，只能查看成员列表。' : '') + '</div>' +
        '</div>';

      body.onclick = function (e) {
        var b = up(e.target, 'data-act');
        if (!b) return;
        var act = b.getAttribute('data-act');
        if (act === 'mem-add') {
          var sel = body.querySelector('#memSel');
          if (!sel || !sel.value) return;
          var res = S.addParticipant(r.id, sel.value);
          if (!res.ok) ui.toast(res.error || '加入失败', 'err'); else ui.toast('已邀请 ' + ui.accountName(sel.value) + ' 只读同看', 'ok');
        } else if (act === 'mem-del') {
          var who = b.getAttribute('data-u');
          var rr = S.removeParticipant(r.id, who);
          if (!rr.ok) ui.toast(rr.error || '移出失败', 'err'); else ui.toast('已将 ' + ui.accountName(who) + ' 移出共享实例', 'ok');
        }
      };
      return { destroy: function () { body.onclick = null; } };
    }

    var MNT = {
      overview: mountOverview, replay: mountReplay, control: mountControl, connect: mountConnect,
      protocol: mountProtocol, faults: mountFaults, members: mountMembers
    };

    function switchTab(id) {
      if (!MNT[id]) id = 'overview';
      active = id;
      Array.prototype.forEach.call(host.querySelectorAll('[data-tab]'), function (b) {
        var on = b.getAttribute('data-tab') === id;
        b.classList.toggle('active', on);
        b.setAttribute('aria-selected', on ? 'true' : 'false');
      });
      var body = host.querySelector('#tabBody');
      if (!body) return;
      if (ctrl && ctrl.destroy) { try { ctrl.destroy(); } catch (e) {} }
      ctrl = null;
      body.onclick = null; body.onchange = null; body.oninput = null;
      body.innerHTML = '';
      ctrl = MNT[id](body) || {};
    }

    function bindHeader() {
      var tabsEl = host.querySelector('#rdTabs');
      if (tabsEl) tabsEl.addEventListener('click', function (e) {
        var b = up(e.target, 'data-tab');
        if (b && b.getAttribute('data-tab') !== active) switchTab(b.getAttribute('data-tab'));
      });
      var pause = host.querySelector('#rdPause');
      if (pause) pause.addEventListener('click', function () {
        var res = S.pauseRun(r.id);
        if (!res.ok) ui.toast(res.error || '暂停失败', 'err'); else ui.toast('时钟已暂停在仿真 ' + S.elapsed(r.simTime), 'ok');
      });
      var resume = host.querySelector('#rdResume');
      if (resume) resume.addEventListener('click', function () {
        var res = S.resumeRun(r.id);
        if (!res.ok) ui.toast(res.error || '继续失败', 'err'); else ui.toast('时钟已继续', 'ok');
      });
      var stop = host.querySelector('#rdStop');
      if (stop) stop.addEventListener('click', function () {
        ui.confirm({
          title: '停止实例',
          text: '停止《' + r.name + '》后端口 ' + r.port + ' 会被回收，Modbus 激活与令牌立即失效，且不能恢复。确定停止？',
          ok: '停止实例', danger: true
        }).then(function (ok) {
          if (!ok) return;
          var res = S.stopRun(r.id);
          if (!res.ok) ui.toast(res.error || '停止失败', 'err'); else ui.toast('实例已停止，端口 ' + r.port + ' 已回收', 'ok');
        });
      });
      var sp = host.querySelector('#rdSpeed');
      if (sp) sp.addEventListener('change', function () {
        var res = S.setSpeed(r.id, Number(sp.value));
        if (!res.ok) ui.toast(res.error || '调速失败', 'err'); else ui.toast('仿真速度 ×' + (res.value != null ? res.value : sp.value), 'ok');
      });
    }

    function render() {
      if (ctrl && ctrl.destroy) { try { ctrl.destroy(); } catch (e) {} }
      ctrl = null;
      var content = document.getElementById('content');
      var scroll = content ? content.scrollTop : 0;
      host.innerHTML =
        '<div class="page">' +
          headerHtml() +
          statsHtml() +
          noticesHtml() +
          tabsHtml() +
          '<div id="tabBody" class="tab-body"></div>' +
        '</div>';
      bindHeader();
      switchTab(active);
      if (content) content.scrollTop = scroll;
    }

    render();
    return {
      title: r.name,
      onchange: render,
      ontick: function () {
        var cEl = host.querySelector('[data-live-clock]');
        if (cEl) cEl.textContent = clockOf(r);
        var eEl = host.querySelector('[data-live-elapsed]');
        if (eEl) eEl.textContent = S.elapsed(r.simTime);
        if (ctrl && ctrl.tick) { try { ctrl.tick(); } catch (e) { if (window.console) console.error(e); } }
      },
      onresize: function () { if (ctrl && ctrl.resize) { try { ctrl.resize(); } catch (e) {} } },
      destroy: function () {
        if (ctrl && ctrl.destroy) { try { ctrl.destroy(); } catch (e) {} }
        ctrl = null;
      }
    };
  };
})();
