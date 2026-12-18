(function () {
  'use strict';
  var SY = window.SY = window.SY || {};
  var U = SY.util, D = SY.data, CFG = D.CONFIG, SIM = SY.sim;
  var KEY = 'simyard.state.v1';
  var TICK_MS = 250;

  var S = { accounts: [], stock: [], scenes: [], runs: [], audit: [], session: null };
  var engines = {};
  var acc = {};
  var listeners = {};
  var timer = null;
  var lastSaveAt = 0;
  var lastCheck = 0;

  /* ------------------------------------------------------------------ */
  /* helpers                                                             */
  /* ------------------------------------------------------------------ */
  function clone(o) { return JSON.parse(JSON.stringify(o)); }
  function stamp() {
    var d = new Date();
    return d.getFullYear() + '-' + U.pad(d.getMonth() + 1) + '-' + U.pad(d.getDate()) + ' ' + U.pad(d.getHours()) + ':' + U.pad(d.getMinutes());
  }
  function elapsed(sec) {
    var s = Math.max(0, Math.floor(sec || 0));
    return U.pad(Math.floor(s / 3600)) + ':' + U.pad(Math.floor((s % 3600) / 60)) + ':' + U.pad(s % 60);
  }
  function on(evt, fn) {
    (listeners[evt] = listeners[evt] || []).push(fn);
    return function () {
      var a = listeners[evt] || [];
      var i = a.indexOf(fn);
      if (i >= 0) a.splice(i, 1);
    };
  }
  function emit(evt, data) {
    (listeners[evt] || []).slice().forEach(function (fn) {
      try { fn(data); } catch (e) { if (window.console) console.error(e); }
    });
  }
  function save() {
    lastSaveAt = Date.now();
    try {
      localStorage.setItem(KEY, JSON.stringify({
        v: 1, accounts: S.accounts, stock: S.stock, scenes: S.scenes, runs: S.runs, audit: S.audit, session: S.session
      }));
    } catch (e) { /* storage unavailable: keep state in memory */ }
  }
  function changed() { save(); emit('change'); }

  function load() {
    try {
      var raw = localStorage.getItem(KEY);
      if (!raw) return false;
      var d = JSON.parse(raw);
      if (!d || d.v !== 1) return false;
      if (!Array.isArray(d.accounts) || !Array.isArray(d.stock) || !Array.isArray(d.scenes) || !Array.isArray(d.runs) || !Array.isArray(d.audit)) return false;
      S.accounts = d.accounts; S.stock = d.stock; S.scenes = d.scenes; S.runs = d.runs; S.audit = d.audit; S.session = d.session || null;
      return true;
    } catch (e) { return false; }
  }

  function seedState() {
    S.accounts = clone(D.ACCOUNTS);
    S.stock = clone(D.STOCK);
    S.scenes = clone(D.SCENES);
    S.runs = clone(D.RUNS).map(function (r) {
      r.simTime = Number(r.warmup) || 0;
      delete r.warmup;
      r.controls = r.controls || {};
      r.runtimeFaults = r.runtimeFaults || [];
      r.participants = r.participants || [];
      r.redeemed = r.redeemed || [];
      r.activatedAt = r.activated ? Date.now() : null;
      r.lastActivityAt = r.activated ? Date.now() : null;
      r.token = r.token || null;
      r.tokenIssuedAt = null;
      r.invite = r.invite || null;
      r.sameSubnet = !!r.sameSubnet;
      r.mqttPassword = r.mqttPassword || ('mq_' + U.randHex(14));
      return r;
    });
    S.audit = clone(D.AUDIT);
    S.session = null;
    engines = {}; acc = {};
  }

  /* ------------------------------------------------------------------ */
  /* accessors & permissions                                             */
  /* ------------------------------------------------------------------ */
  function me() {
    if (!S.session) return null;
    for (var i = 0; i < S.accounts.length; i++) if (S.accounts[i].username === S.session.username) return S.accounts[i];
    return null;
  }
  function role() { var u = me(); return u ? u.role : null; }
  function account(username) {
    for (var i = 0; i < S.accounts.length; i++) if (S.accounts[i].username === username) return S.accounts[i];
    return null;
  }
  function scene(id) {
    for (var i = 0; i < S.scenes.length; i++) if (S.scenes[i].id === id) return S.scenes[i];
    return null;
  }
  function run(id) {
    for (var i = 0; i < S.runs.length; i++) if (S.runs[i].id === id) return S.runs[i];
    return null;
  }
  function stockItem(id) {
    for (var i = 0; i < S.stock.length; i++) if (S.stock[i].id === id) return S.stock[i];
    return null;
  }
  function canViewScene(sc) {
    var u = me();
    if (!u || !sc) return false;
    return !!sc.isPublic || sc.author === u.username || u.role === 'admin';
  }
  function canEditScene(sc) {
    var u = me();
    return !!u && !!sc && (sc.author === u.username || u.role === 'admin');
  }
  function isOwner(r) { var u = me(); return !!u && !!r && r.owner === u.username; }
  function canViewRun(r) {
    var u = me();
    if (!u || !r) return false;
    if (r.owner === u.username) return true;
    if ((r.participants || []).indexOf(u.username) >= 0) return true;
    return u.role === 'teacher' || u.role === 'admin';
  }
  function canViewAllRuns() { var r = role(); return r === 'teacher' || r === 'admin'; }
  function mqttPassword(r) {
    if (!r.mqttPassword) r.mqttPassword = 'mq_' + U.randHex(14);
    return r.mqttPassword;
  }
  function log(actor, action, target, note) {
    S.audit.push({ time: stamp(), actor: actor || 'system', action: action, target: target || '', ip: CFG.sourceIp, note: note || '' });
    if (S.audit.length > 400) S.audit.splice(0, S.audit.length - 350);
  }

  /* ------------------------------------------------------------------ */
  /* engines                                                             */
  /* ------------------------------------------------------------------ */
  function engineFor(r) {
    if (!r) return null;
    if (engines[r.id]) return engines[r.id];
    var sc = scene(r.sceneId);
    if (!sc) return null;
    var eng = SIM.createEngine(sc, r, S.stock);
    if (!eng) return null;
    var target = Math.max(0, Math.floor(r.simTime || 0));
    if (target > eng.t) SIM.advance(eng, target - eng.t);
    engines[r.id] = eng;
    return eng;
  }
  function dropEngine(id) { delete engines[id]; delete acc[id]; }
  function expansionFor(sc) { return SIM.expandScene(sc, S.stock); }

  /* ------------------------------------------------------------------ */
  /* auth                                                                */
  /* ------------------------------------------------------------------ */
  function login(username, password) {
    var u = account(String(username || '').trim());
    if (!u || u.password !== password) return { ok: false, error: '用户名或密码不正确' };
    if (u.status !== 'active') return { ok: false, error: '账号已停用，请联系管理员' };
    S.session = { username: u.username, at: Date.now() };
    log(u.username, 'user.login', u.username, '登录控制台');
    save();
    emit('auth');
    return { ok: true };
  }
  function logout() {
    if (S.session) log(S.session.username, 'user.logout', S.session.username, '退出登录');
    S.session = null;
    save();
    emit('auth');
  }

  /* ------------------------------------------------------------------ */
  /* runs                                                                */
  /* ------------------------------------------------------------------ */
  function activeRunsOwned(username) {
    return S.runs.filter(function (r) { return r.owner === username && r.state !== 'stopped'; });
  }
  function allocatePort() {
    var used = {};
    S.runs.forEach(function (r) { if (r.state !== 'stopped' && r.port != null) used[r.port] = true; });
    for (var p = CFG.portPool[0]; p <= CFG.portPool[1]; p++) if (!used[p]) return p;
    return null;
  }
  function createRun(sceneId, opts) {
    opts = opts || {};
    var u = me();
    if (!u) return { ok: false, error: '未登录' };
    var sc = scene(sceneId);
    if (!sc || !canViewScene(sc)) return { ok: false, error: '场景不存在或不可见' };
    var name = String(opts.name == null ? sc.name : opts.name).trim().slice(0, 40) || sc.name;
    var mode = (opts.mode === 'shared' && (u.role === 'teacher' || u.role === 'admin')) ? 'shared' : 'independent';
    var own = activeRunsOwned(u.username);
    if (own.length >= CFG.maxRunsPerUser) {
      return { ok: false, error: '每人最多同时保留 ' + CFG.maxRunsPerUser + ' 个未停止的运行实例，请先停止「' + own[0].name + '」。' };
    }
    var exp = SIM.expandScene(sc, S.stock);
    if (!exp.ok) return { ok: false, error: exp.errors.join(' '), errors: exp.errors };
    var port = allocatePort();
    if (port == null) return { ok: false, error: '端口池 ' + CFG.portPool[0] + '–' + CFG.portPool[1] + ' 已用尽，请稍后再试' };
    var id = U.randHex(6);
    while (run(id)) id = U.randHex(6);
    var participants = [];
    if (mode === 'shared' && Array.isArray(opts.participants)) {
      opts.participants.forEach(function (p) {
        var a = account(p);
        if (a && a.role === 'student' && a.status === 'active' && participants.indexOf(p) < 0) participants.push(p);
      });
    }
    var r = {
      id: id, name: name, sceneId: sc.id, owner: u.username, mode: mode, state: 'running', speed: 1,
      activated: false, activatedIp: null, port: port, simTime: 0, participants: participants,
      sameSubnet: !!opts.sameSubnet, createdAt: stamp(), runtimeFaults: [], invite: null, token: null, redeemed: [],
      controls: {}, activatedAt: null, lastActivityAt: null, mqttPassword: 'mq_' + U.randHex(14)
    };
    S.runs.push(r);
    log(u.username, 'run.create', id, '场景《' + sc.name + '》展开 · ' + (mode === 'shared' ? '共享一份' : '独立副本') + ' · ' + exp.components.length + ' 台设备' + (participants.length ? ' · 参与者 ' + participants.join('、') : ''));
    engineFor(r);
    changed();
    return { ok: true, run: r, expansion: exp };
  }
  function pauseRun(id) {
    var r = run(id), u = me();
    if (!r || !u) return { ok: false, error: '实例不存在' };
    if (!isOwner(r)) return { ok: false, error: '只有实例所有者可以暂停时钟' };
    if (r.state !== 'running') return { ok: false, error: '只有运行中的实例可以暂停' };
    r.state = 'paused';
    log(u.username, 'run.pause', r.id, '暂停时钟（仿真 ' + elapsed(r.simTime) + '）');
    changed();
    return { ok: true };
  }
  function resumeRun(id) {
    var r = run(id), u = me();
    if (!r || !u) return { ok: false, error: '实例不存在' };
    if (!isOwner(r)) return { ok: false, error: '只有实例所有者可以继续时钟' };
    if (r.state !== 'paused') return { ok: false, error: '只有已暂停的实例可以继续' };
    r.state = 'running';
    r.lastActivityAt = Date.now();
    log(u.username, 'run.resume', r.id, '继续时钟（仿真 ' + elapsed(r.simTime) + '）');
    changed();
    return { ok: true };
  }
  function stopRun(id) {
    var r = run(id), u = me();
    if (!r || !u) return { ok: false, error: '实例不存在' };
    if (!isOwner(r) && u.role !== 'admin') return { ok: false, error: '只有实例所有者可以停止实例' };
    if (r.state === 'stopped') return { ok: false, error: '实例已停止' };
    var port = r.port;
    r.state = 'stopped';
    r.stoppedAt = stamp();
    r.activated = false; r.activatedIp = null; r.token = null;
    log(u.username, 'run.stop', r.id, '停止实例，端口 ' + port + ' 已回收');
    changed();
    return { ok: true };
  }
  function stopInternal(r, note) {
    r.state = 'stopped'; r.stoppedAt = stamp(); r.activated = false; r.activatedIp = null; r.token = null;
    log('system', 'run.stop', r.id, note);
    changed();
  }
  function setSpeed(id, speed) {
    var r = run(id), u = me();
    if (!r || !u) return { ok: false, error: '实例不存在' };
    if (!isOwner(r)) return { ok: false, error: '只有实例所有者可以调整仿真速度' };
    if (r.state === 'stopped') return { ok: false, error: '实例已停止' };
    var sp = Number(speed);
    if ([1, 2, 4, 10].indexOf(sp) < 0) return { ok: false, error: '速度无效' };
    r.speed = sp;
    changed();
    return { ok: true };
  }
  function activateRun(id) {
    var r = run(id), u = me();
    if (!r || !u) return { ok: false, error: '实例不存在' };
    if (!isOwner(r)) return { ok: false, error: '只有实例所有者可以激活 Modbus 连接' };
    if (r.state === 'stopped') return { ok: false, error: '实例已停止，无法激活' };
    if (r.activated) return { ok: false, error: 'Modbus 已处于激活状态' };
    r.activated = true;
    r.activatedIp = CFG.sourceIp;
    r.activatedAt = Date.now();
    r.lastActivityAt = Date.now();
    r.token = 'mbt_' + U.randHex(20);
    r.tokenIssuedAt = Date.now();
    log(u.username, 'run.activate', r.id, '激活 Modbus · 端口 ' + r.port + ' · 来源 ' + CFG.sourceIp);
    changed();
    return { ok: true, token: r.token };
  }
  function deactivateRun(id) {
    var r = run(id), u = me();
    if (!r || !u) return { ok: false, error: '实例不存在' };
    if (!isOwner(r)) return { ok: false, error: '只有实例所有者可以撤销激活' };
    if (!r.activated) return { ok: false, error: '当前未激活' };
    r.activated = false; r.token = null; r.activatedIp = null;
    log(u.username, 'run.deactivate', r.id, '手动撤销 Modbus 激活');
    changed();
    return { ok: true };
  }
  function touchActivity(id) {
    var r = run(id);
    if (r && r.activated) r.lastActivityAt = Date.now();
  }
  function setControl(runId, compKey, tag, value, source) {
    var r = run(runId), u = me();
    if (!r || !u) return { ok: false, error: '实例不存在' };
    if (!isOwner(r)) return { ok: false, error: '只有实例所有者可以写入控制量' };
    if (r.state === 'stopped') return { ok: false, error: '实例已停止，无法写入' };
    var eng = engineFor(r);
    if (!eng) return { ok: false, error: '实例引擎不可用' };
    var res = SIM.setControl(eng, compKey, tag, value);
    if (!res.ok) return res;
    r.controls[compKey] = r.controls[compKey] || {};
    r.controls[compKey][tag] = res.value;
    r.lastActivityAt = Date.now();
    log(u.username, 'run.write', r.id, compKey + '.' + tag + ' ← ' + res.value + '（' + (source || '控制台') + '）');
    changed();
    return res;
  }
  function injectFault(runId, f) {
    var r = run(runId), u = me();
    if (!r || !u) return { ok: false, error: '实例不存在' };
    if (u.role !== 'teacher' && u.role !== 'admin') return { ok: false, error: '只有教师或管理员可以注入运行时故障' };
    if (r.state === 'stopped') return { ok: false, error: '实例已停止，无法注入故障' };
    var eng = engineFor(r);
    if (!eng) return { ok: false, error: '实例引擎不可用' };
    var c = eng.comps[f.component];
    if (!c || !c.isSensor) return { ok: false, error: '只能对传感器点位注入故障（设定值不可承载故障）' };
    var ts = SIM.tagSpec(c.type, f.tag);
    if (!ts || ts.semantic !== 'Measurement') return { ok: false, error: '只能对测量点位注入故障（设定值不可承载故障）' };
    var kind = D.FAULT_KINDS[f.kind] ? f.kind : null;
    if (!kind) return { ok: false, error: '未知故障类型' };
    var start = Math.round(Number(f.startSeconds));
    if (!isFinite(start) || start < 0) return { ok: false, error: '开始时间需为不小于 0 的仿真秒数' };
    var end = (f.endSeconds === '' || f.endSeconds == null) ? null : Math.round(Number(f.endSeconds));
    if (end != null && (!isFinite(end) || end <= start)) return { ok: false, error: '结束时间必须大于开始时间' };
    var amp = 0;
    if (D.FAULT_KINDS[kind].amplitude) {
      amp = Number(f.amplitude);
      if (!isFinite(amp) || amp <= 0) return { ok: false, error: '幅值需为正数（' + D.FAULT_KINDS[kind].ampLabel + '）' };
    }
    var rule = {
      id: 'f-' + U.randHex(6), component: f.component, tag: f.tag, kind: kind,
      startSeconds: start, endSeconds: end, amplitude: amp, runtime: true,
      note: '运行时注入 · ' + (u.displayName || u.username)
    };
    r.runtimeFaults.push(rule);
    SIM.refreshFaults(eng, scene(r.sceneId), r);
    log(u.username, 'run.fault.inject', r.id, f.component + '.' + f.tag + ' · ' + kind + ' · 仿真 ' + start + '–' + (end == null ? '∞' : end) + ' 秒（不通知归属者）');
    changed();
    return { ok: true, rule: rule };
  }
  function clearFault(runId, fid) {
    var r = run(runId), u = me();
    if (!r || !u) return { ok: false, error: '实例不存在' };
    if (u.role !== 'teacher' && u.role !== 'admin') return { ok: false, error: '无权限移除故障规则' };
    var before = r.runtimeFaults.length;
    r.runtimeFaults = r.runtimeFaults.filter(function (f) { return f.id !== fid; });
    if (r.runtimeFaults.length === before) return { ok: false, error: '故障规则不存在' };
    var eng = engineFor(r);
    if (eng) SIM.refreshFaults(eng, scene(r.sceneId), r);
    log(u.username, 'run.fault.clear', r.id, '移除运行时故障 ' + fid);
    changed();
    return { ok: true };
  }
  function addParticipant(runId, username) {
    var r = run(runId), u = me();
    if (!r || !u) return { ok: false, error: '实例不存在' };
    if (!isOwner(r) || r.mode !== 'shared') return { ok: false, error: '只有共享实例的所有者可以邀请成员' };
    var a = account(username);
    if (!a || a.role !== 'student') return { ok: false, error: '请选择有效的学生账号' };
    if (a.status !== 'active') return { ok: false, error: '该学生账号已停用' };
    if (r.participants.indexOf(username) >= 0) return { ok: false, error: '该学生已在共享实例中' };
    r.participants.push(username);
    log(u.username, 'run.join', r.id, '邀请 ' + a.displayName + '（' + username + '）加入共享实例');
    changed();
    return { ok: true };
  }
  function removeParticipant(runId, username) {
    var r = run(runId), u = me();
    if (!r || !u) return { ok: false, error: '实例不存在' };
    if (!isOwner(r)) return { ok: false, error: '只有共享实例的所有者可以移除成员' };
    r.participants = r.participants.filter(function (p) { return p !== username; });
    log(u.username, 'run.join', r.id, '将 ' + username + ' 移出共享实例');
    changed();
    return { ok: true };
  }

  /* ------------------------------------------------------------------ */
  /* scenes                                                              */
  /* ------------------------------------------------------------------ */
  function pkey(type) { return type + '|'; }
  function sanitizeParams(type, raw) {
    var meta = D.DEVICE_TYPES[type];
    var out = {};
    if (!raw) return out;
    meta.params.forEach(function (p) {
      if (!(p.name in raw)) return;
      var v = raw[p.name];
      if (p.kind === 'enum') {
        var s = String(v);
        out[p.name] = Number(p.options.indexOf(s) >= 0 ? s : p.default);
      } else {
        v = Number(v);
        if (!isFinite(v)) v = p.default;
        if (p.min != null) v = Math.max(p.min, v);
        if (p.max != null) v = Math.min(p.max, v);
        out[p.name] = v;
      }
    });
    return out;
  }
  function compKeysOf(groupKey, count) {
    var out = [];
    for (var i = 0; i < count; i++) out.push(SIM.compKey(groupKey, i));
    return out;
  }
  function validateScene(data) {
    var name = String(data.name == null ? '' : data.name).trim();
    if (!name) return { ok: false, error: '请填写场景名称' };
    if (name.length > 40) return { ok: false, error: '场景名称最多 40 个字符' };
    var desc = String(data.description == null ? '' : data.description).trim().slice(0, 300);
    var list = data.devices || [];
    if (!list.length) return { ok: false, error: '至少添加一个设备组' };
    if (list.length > 12) return { ok: false, error: '设备组过多（最多 12 组）' };
    var devices = [];
    var usedKeys = {};
    var usedComps = {};
    var total = 0;
    for (var i = 0; i < list.length; i++) {
      var g = list[i];
      var meta = D.DEVICE_TYPES[g.type];
      if (!meta || g.type === 'GreenhouseProcess' || D.SCENE_TYPE_ORDER.indexOf(g.type) < 0) {
        return { ok: false, error: '第 ' + (i + 1) + ' 个设备组的类型无效' };
      }
      var count = Math.floor(Number(g.count));
      if (!isFinite(count) || count < 1 || count > 8) return { ok: false, error: meta.displayName + ' 的数量需在 1–8 之间' };
      total += count;
      if (total > CFG.maxDevicesPerRun) return { ok: false, error: '单个实例最多 ' + CFG.maxDevicesPerRun + ' 台设备，当前合计 ' + total + ' 台' };
      var base = String(g.key || meta.shortName).replace(/[^a-zA-Z0-9_]/g, '') || meta.shortName;
      var key = base, n = 2;
      while (usedKeys[key] || compKeysOf(key, count).some(function (k) { return usedComps[k]; })) key = base + '_' + (n++);
      usedKeys[key] = true;
      compKeysOf(key, count).forEach(function (k) { usedComps[k] = true; });
      var labels = [];
      for (var j = 0; j < count; j++) labels.push(String((g.labels || [])[j] == null ? '' : g.labels[j]).trim().slice(0, 12));
      var perDevice = [];
      for (var j2 = 0; j2 < count; j2++) perDevice.push(sanitizeParams(g.type, (g.perDevice || [])[j2] || {}));
      devices.push({
        key: key, type: g.type, count: count, source: g.source === 'stock' ? 'stock' : 'generated',
        addressable: g.addressable !== false && meta.addressable !== false,
        labels: labels, params: sanitizeParams(g.type, g.params || {}), perDevice: perDevice
      });
    }
    var compType = {};
    devices.forEach(function (d) { compKeysOf(d.key, d.count).forEach(function (k) { compType[k] = d.type; }); });

    var fixedBindings = [];
    var fbSeen = {};
    var fbs = data.fixedBindings || [];
    for (var f = 0; f < fbs.length; f++) {
      var fb = fbs[f];
      var ctype = compType[fb.component];
      if (!ctype) return { ok: false, error: '固定绑定引用了不存在的设备：' + (fb.component || '（空）') };
      var ts = SIM.tagSpec(ctype, fb.tag);
      if (!ts || !ts.bind) return { ok: false, error: '固定绑定引用了不存在的点位：' + fb.component + '.' + fb.tag };
      var area = (fb.area === 'coil' || fb.area === 'holding') ? fb.area : ts.bind.area;
      var off = Math.floor(Number(fb.offset));
      if (!isFinite(off) || off < 0 || off > 2000) return { ok: false, error: '固定绑定偏移需为 0–2000 的整数（' + fb.component + '.' + fb.tag + '）' };
      var dupKey = area + '|' + fb.component + '|' + fb.tag;
      if (fbSeen[dupKey]) return { ok: false, error: '固定绑定重复：' + fb.component + '.' + fb.tag };
      fbSeen[dupKey] = true;
      fixedBindings.push({ component: fb.component, tag: fb.tag, area: area, offset: off });
    }

    var scriptFaults = [];
    var sfs = data.scriptFaults || [];
    for (var s = 0; s < sfs.length; s++) {
      var sf = sfs[s];
      var ftype = compType[sf.component];
      if (!ftype) return { ok: false, error: '剧本故障引用了不存在的设备：' + (sf.component || '（空）') };
      var fmeta = D.DEVICE_TYPES[ftype];
      if (fmeta.category !== '传感器') return { ok: false, error: '剧本故障只能作用于传感器：' + sf.component };
      var fts = SIM.tagSpec(ftype, sf.tag);
      if (!fts || fts.semantic !== 'Measurement') return { ok: false, error: '剧本故障只能作用于测量点位：' + sf.component + '.' + sf.tag };
      var fkind = D.FAULT_KINDS[sf.kind] ? sf.kind : null;
      if (!fkind) return { ok: false, error: '剧本故障类型无效' };
      var st = Math.round(Number(sf.startSeconds));
      if (!isFinite(st) || st < 0) return { ok: false, error: '剧本故障开始时间需为不小于 0 的仿真秒数' };
      var en = (sf.endSeconds === '' || sf.endSeconds == null) ? null : Math.round(Number(sf.endSeconds));
      if (en != null && (!isFinite(en) || en <= st)) return { ok: false, error: '剧本故障结束时间必须大于开始时间' };
      var amp = 0;
      if (D.FAULT_KINDS[fkind].amplitude) {
        amp = Number(sf.amplitude);
        if (!isFinite(amp) || amp <= 0) amp = D.FAULT_KINDS[fkind].ampDefault;
      }
      scriptFaults.push({ component: sf.component, tag: sf.tag, kind: fkind, startSeconds: st, endSeconds: en, amplitude: amp, note: String(sf.note || '').slice(0, 40) || '剧本故障' });
    }

    var baseP = D.defaultProcessParams();
    var pp = data.processParams || {};
    function numIn(v, def, lo, hi) { v = Number(v); if (!isFinite(v)) v = def; return U.clamp(v, lo, hi); }
    var processParams = {
      initialTemperature: numIn(pp.initialTemperature, baseP.initialTemperature, -40, 80),
      initialHumidity: numIn(pp.initialHumidity, baseP.initialHumidity, 0, 100),
      initialCo2: numIn(pp.initialCo2, baseP.initialCo2, 300, 5000),
      outdoorMode: pp.outdoorMode === 'diurnal' ? 'diurnal' : 'constant',
      outdoor: {
        temperature: numIn((pp.outdoor || {}).temperature, 20, -40, 60),
        light: numIn((pp.outdoor || {}).light, 60000, 0, 200000),
        humidity: numIn((pp.outdoor || {}).humidity, 60, 0, 100),
        co2: numIn((pp.outdoor || {}).co2, 420, 300, 5000)
      },
      heatCapacity: numIn(pp.heatCapacity, baseP.heatCapacity, 1000, 1000000),
      ua: numIn(pp.ua, baseP.ua, 1, 5000),
      collectArea: numIn(pp.collectArea, baseP.collectArea, 0, 100),
      eta: baseP.eta, ratedHeaterPower: baseP.ratedHeaterPower, ratedLampPower: baseP.ratedLampPower,
      fanMaxCoef: baseP.fanMaxCoef, qEvap: baseP.qEvap,
      lightPerWatt: baseP.lightPerWatt, lampRatedPower: baseP.lampRatedPower
    };
    return {
      ok: true, name: name, description: desc, isPublic: !!data.isPublic, processParams: processParams,
      devices: devices, fixedBindings: fixedBindings, scriptFaults: scriptFaults
    };
  }
  function createScene(data) {
    var u = me();
    if (!u) return { ok: false, error: '未登录' };
    var v = validateScene(data);
    if (!v.ok) return v;
    var now = stamp();
    var id = 'sc-' + U.randHex(5);
    while (scene(id)) id = 'sc-' + U.randHex(5);
    var sc = {
      id: id, name: v.name, description: v.description, isPublic: v.isPublic, author: u.username,
      createdAt: now, updatedAt: now, updatedBy: u.username, processParams: v.processParams,
      devices: v.devices, fixedBindings: v.fixedBindings, scriptFaults: v.scriptFaults
    };
    S.scenes.push(sc);
    log(u.username, 'scene.create', sc.id, '新建场景《' + sc.name + '》 · ' + (sc.isPublic ? '公开' : '私有'));
    changed();
    return { ok: true, scene: sc };
  }
  function updateScene(id, data) {
    var u = me();
    var sc = scene(id);
    if (!u || !sc) return { ok: false, error: '场景不存在' };
    if (!canEditScene(sc)) return { ok: false, error: '只有场景作者可以修改（其他用户视为不存在）' };
    var v = validateScene(data);
    if (!v.ok) return v;
    sc.name = v.name; sc.description = v.description; sc.isPublic = v.isPublic;
    sc.processParams = v.processParams; sc.devices = v.devices; sc.fixedBindings = v.fixedBindings; sc.scriptFaults = v.scriptFaults;
    sc.updatedAt = stamp(); sc.updatedBy = u.username;
    log(u.username, 'scene.update', sc.id, '更新场景《' + sc.name + '》 · ' + v.devices.reduce(function (a, d) { return a + d.count; }, 0) + ' 台设备');
    changed();
    return { ok: true, scene: sc };
  }
  function deleteScene(id) {
    var u = me();
    var sc = scene(id);
    if (!u || !sc) return { ok: false, error: '场景不存在' };
    if (!canEditScene(sc)) return { ok: false, error: '只有场景作者可以删除（其他用户视为不存在）' };
    var using = S.runs.filter(function (r) { return r.sceneId === id && r.state !== 'stopped'; });
    if (using.length) return { ok: false, error: '还有 ' + using.length + ' 个未停止的实例在使用该场景，请先停止它们再删除' };
    S.scenes = S.scenes.filter(function (s) { return s.id !== id; });
    log(u.username, 'scene.delete', id, '删除场景《' + sc.name + '》');
    changed();
    return { ok: true };
  }

  /* ------------------------------------------------------------------ */
  /* stock                                                               */
  /* ------------------------------------------------------------------ */
  function requireStockMgr() {
    var u = me();
    if (!u || (u.role !== 'teacher' && u.role !== 'admin')) return null;
    return u;
  }
  function assignDevice(id, username) {
    var u = requireStockMgr();
    if (!u) return { ok: false, error: '只有教师或管理员可以管理设备库' };
    var s = stockItem(id);
    if (!s) return { ok: false, error: '设备不存在' };
    var a = account(username);
    if (!a || a.role !== 'student') return { ok: false, error: '请选择学生账号' };
    if (a.status !== 'active') return { ok: false, error: '该学生账号已停用' };
    if (s.status === 'shared') return { ok: false, error: '共享池设备需先移出共享池，再指派' };
    s.status = 'assigned'; s.assignee = username;
    log(u.username, 'device.assign', s.id, '将 ' + s.serial + ' 指派给 ' + username);
    changed();
    return { ok: true };
  }
  function revokeDevice(id) {
    var u = requireStockMgr();
    if (!u) return { ok: false, error: '只有教师或管理员可以管理设备库' };
    var s = stockItem(id);
    if (!s) return { ok: false, error: '设备不存在' };
    if (s.status !== 'assigned') return { ok: false, error: '该设备未被指派' };
    var who = s.assignee;
    s.status = 'stock'; s.assignee = null;
    log(u.username, 'device.revoke', s.id, '从 ' + who + ' 收回 ' + s.serial);
    changed();
    return { ok: true };
  }
  function shareDevice(id) {
    var u = requireStockMgr();
    if (!u) return { ok: false, error: '只有教师或管理员可以管理设备库' };
    var s = stockItem(id);
    if (!s) return { ok: false, error: '设备不存在' };
    if (s.status === 'assigned') return { ok: false, error: '已指派给学生的设备需先收回，再放入共享池' };
    if (s.status === 'shared') return { ok: false, error: '该设备已在共享池中' };
    s.status = 'shared'; s.assignee = null;
    log(u.username, 'device.share', s.id, '将 ' + s.serial + ' 放入共享池（只读）');
    changed();
    return { ok: true };
  }
  function unshareDevice(id) {
    var u = requireStockMgr();
    if (!u) return { ok: false, error: '只有教师或管理员可以管理设备库' };
    var s = stockItem(id);
    if (!s) return { ok: false, error: '设备不存在' };
    if (s.status !== 'shared') return { ok: false, error: '该设备不在共享池中' };
    s.status = 'stock'; s.assignee = null;
    log(u.username, 'device.unshare', s.id, '将 ' + s.serial + ' 移出共享池');
    changed();
    return { ok: true };
  }
  function updateStockItem(id, patch) {
    var u = requireStockMgr();
    if (!u) return { ok: false, error: '只有教师或管理员可以管理设备库' };
    var s = stockItem(id);
    if (!s) return { ok: false, error: '设备不存在' };
    var merged = Object.assign({}, s.params, (patch && patch.params) || {});
    s.params = Object.assign(D.defaultParams(s.type), sanitizeParams(s.type, merged));
    if (patch && patch.note != null) s.note = String(patch.note).slice(0, 60);
    log(u.username, 'device.update', s.id, '调整 ' + s.serial + ' 的校准与参数');
    changed();
    return { ok: true };
  }
  function addStockItem(data) {
    var u = requireStockMgr();
    if (!u) return { ok: false, error: '只有教师或管理员可以管理设备库' };
    var type = data.type;
    var meta = D.DEVICE_TYPES[type];
    if (!meta || meta.category === '过程') return { ok: false, error: '请选择有效的设备类型' };
    var serial = String(data.serial || '').trim().toUpperCase();
    if (!serial) {
      var max = 0;
      S.stock.forEach(function (s) { if (s.type === type) { var m = /(\d+)$/.exec(s.serial); if (m) max = Math.max(max, Number(m[1])); } });
      serial = meta.model + '-' + U.pad(max + 1, 6);
    }
    if (S.stock.some(function (s) { return s.serial === serial; })) return { ok: false, error: '序列号已存在：' + serial };
    var maxId = 0;
    S.stock.forEach(function (s) { var m = /(\d+)$/.exec(s.id); if (m) maxId = Math.max(maxId, Number(m[1])); });
    var item = {
      id: 'stk-' + U.pad(maxId + 1, 3), serial: serial, type: type, status: 'stock', assignee: null,
      params: Object.assign(D.defaultParams(type), sanitizeParams(type, data.params || {})),
      note: String(data.note || '').slice(0, 60), createdAt: stamp()
    };
    S.stock.push(item);
    log(u.username, 'device.add', item.id, '新增库存设备 ' + item.serial + '（' + meta.displayName + '）');
    changed();
    return { ok: true, item: item };
  }

  /* ------------------------------------------------------------------ */
  /* accounts                                                            */
  /* ------------------------------------------------------------------ */
  function requireAdmin() {
    var u = me();
    if (!u || u.role !== 'admin') return null;
    return u;
  }
  function addAccount(d) {
    var u = requireAdmin();
    if (!u) return { ok: false, error: '只有管理员可以管理账号' };
    var username = String(d.username || '').trim();
    if (!/^[a-z][a-z0-9_]{2,19}$/.test(username)) return { ok: false, error: '账号需以小写字母开头，3–20 位小写字母、数字或下划线' };
    if (account(username)) return { ok: false, error: '账号已存在：' + username };
    var displayName = String(d.displayName || '').trim();
    if (!displayName) return { ok: false, error: '请填写姓名' };
    if (['student', 'teacher', 'admin'].indexOf(d.role) < 0) return { ok: false, error: '角色无效' };
    var pwd = String(d.password || '');
    if (pwd.length < CFG.passwordMin) return { ok: false, error: '密码至少 ' + CFG.passwordMin + ' 位' };
    var item = { username: username, displayName: displayName.slice(0, 20), role: d.role, password: pwd, status: 'active', createdAt: stamp(), source: '管理员创建' };
    S.accounts.push(item);
    log(u.username, 'account.create', username, '新建账号 ' + displayName + '（' + D.ROLE_NAMES[d.role] + '）');
    changed();
    return { ok: true, account: item };
  }
  function setAccountStatus(username, status) {
    var u = requireAdmin();
    if (!u) return { ok: false, error: '只有管理员可以管理账号' };
    var a = account(username);
    if (!a) return { ok: false, error: '账号不存在' };
    if (a.username === u.username) return { ok: false, error: '不能停用当前登录的账号' };
    a.status = status === 'active' ? 'active' : 'disabled';
    log(u.username, 'account.update', username, (a.status === 'active' ? '启用' : '停用') + '账号 ' + username);
    changed();
    return { ok: true };
  }
  function setPassword(username, pwd) {
    var u = requireAdmin();
    if (!u) return { ok: false, error: '只有管理员可以重置密码' };
    var a = account(username);
    if (!a) return { ok: false, error: '账号不存在' };
    pwd = String(pwd || '');
    if (pwd.length < CFG.passwordMin) return { ok: false, error: '密码至少 ' + CFG.passwordMin + ' 位' };
    a.password = pwd;
    log(u.username, 'account.update', username, '重置密码');
    changed();
    return { ok: true };
  }

  /* ------------------------------------------------------------------ */
  /* clock loop                                                          */
  /* ------------------------------------------------------------------ */
  function tick() {
    var now = Date.now();
    var moved = false;
    S.runs.forEach(function (r) {
      if (r.state !== 'running') return;
      var eng = engineFor(r);
      if (!eng) return;
      var speed = Number(r.speed) || 1;
      acc[r.id] = (acc[r.id] || 0) + speed * TICK_MS / 1000;
      var n = Math.floor(acc[r.id]);
      acc[r.id] -= n;
      if (n <= 0) return;
      var maxS = CFG.maxDurationMinutes * 60;
      if (eng.t + n >= maxS) {
        n = Math.max(0, maxS - eng.t);
        if (n > 0) { SIM.advance(eng, n); r.simTime = eng.t; }
        moved = true;
        stopInternal(r, '达到最长运行时长 ' + CFG.maxDurationMinutes + ' 分钟，实例自动停止');
        return;
      }
      SIM.advance(eng, n);
      r.simTime = eng.t;
      moved = true;
    });
    if (now - lastCheck >= CFG.activationCheckSeconds * 1000) {
      lastCheck = now;
      var flag = false;
      S.runs.forEach(function (r) {
        if (r.activated && r.lastActivityAt && now - r.lastActivityAt >= CFG.activationIdleMinutes * 60 * 1000) {
          r.activated = false; r.token = null; r.activatedIp = null;
          log('system', 'run.deactivate', r.id, '空闲 ' + CFG.activationIdleMinutes + ' 分钟，自动撤销 Modbus 激活');
          flag = true;
        }
      });
      if (flag) { save(); emit('change'); }
    }
    if (moved) {
      emit('tick');
      if (now - lastSaveAt > 3000) save();
    }
  }

  function init() {
    var ok = load();
    if (!ok) {
      seedState();
      save();
    } else {
      S.runs.forEach(function (r) {
        r.controls = r.controls || {}; r.runtimeFaults = r.runtimeFaults || [];
        r.participants = r.participants || []; r.redeemed = r.redeemed || [];
        r.simTime = Number(r.simTime) || 0;
        if (r.activated && !r.lastActivityAt) r.lastActivityAt = Date.now();
      });
      if (S.session && !account(S.session.username)) S.session = null;
      if (S.session && account(S.session.username).status !== 'active') S.session = null;
    }
    if (!timer) timer = setInterval(tick, TICK_MS);
    try { window.addEventListener('beforeunload', save); } catch (e) {}
  }

  function resetDemo() {
    try { localStorage.removeItem(KEY); } catch (e) {}
    engines = {}; acc = {};
    seedState();
    save();
    emit('auth');
    emit('change');
  }
  function resetAll() {
    try { localStorage.removeItem(KEY); } catch (e) {}
    engines = {}; acc = {};
    seedState();
    save();
    emit('auth');
    changed();
  }

  SY.store = {
    state: S, on: on, emit: emit, init: init, save: save, resetDemo: resetAll,
    me: me, role: role, account: account, scene: scene, run: run, stockItem: stockItem,
    canViewScene: canViewScene, canEditScene: canEditScene, isOwner: isOwner, canViewRun: canViewRun, canViewAllRuns: canViewAllRuns,
    engineFor: engineFor, expansionFor: expansionFor, dropEngine: dropEngine,
    login: login, logout: logout,
    createRun: createRun, pauseRun: pauseRun, resumeRun: resumeRun, stopRun: stopRun, setSpeed: setSpeed,
    activateRun: activateRun, deactivateRun: deactivateRun, touchActivity: touchActivity,
    setControl: setControl, injectFault: injectFault, clearFault: clearFault,
    addParticipant: addParticipant, removeParticipant: removeParticipant,
    createScene: createScene, updateScene: updateScene, deleteScene: deleteScene, validateScene: validateScene,
    assignDevice: assignDevice, revokeDevice: revokeDevice, shareDevice: shareDevice, unshareDevice: unshareDevice,
    updateStockItem: updateStockItem, addStockItem: addStockItem,
    addAccount: addAccount, setAccountStatus: setAccountStatus, setPassword: setPassword,
    activeRunsOwned: activeRunsOwned, allocatePort: allocatePort, mqttPassword: mqttPassword,
    log: log, stamp: stamp, elapsed: elapsed, clone: clone
  };
})();
