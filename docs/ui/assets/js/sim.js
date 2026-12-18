(function () {
  'use strict';
  var SY = (window.SY = window.SY || {});
  var U = SY.util, D = SY.data, CFG = D.CONFIG;

  function tagSpec(type, name) {
    var meta = D.DEVICE_TYPES[type];
    if (!meta) return null;
    for (var i = 0; i < meta.tags.length; i++) if (meta.tags[i].name === name) return meta.tags[i];
    return null;
  }
  function compKey(groupKey, i) { return i === 0 ? groupKey : groupKey + (i + 1); }
  function cap(s) { return s.charAt(0).toUpperCase() + s.slice(1); }
  function addrLabel(area, offset) { return area === 'coil' ? '0' + U.pad(offset + 1, 4) : '4' + U.pad(offset + 1, 4); }
  function num(v, d) { v = Number(v); return isFinite(v) ? v : d; }

  /* ================================================================== */
  /* Scene expansion                                                     */
  /* ================================================================== */

  function expandScene(scene, stock) {
    var errors = [];
    var components = [];
    var groups = [];
    var stationNo = 0;
    var usedStock = {};
    var defs = (scene && scene.devices) || [];

    defs.forEach(function (g) {
      var meta = D.DEVICE_TYPES[g.type];
      if (!meta) { errors.push('未知设备类型：' + g.type); return; }
      var count = Math.floor(num(g.count, 0));
      if (count <= 0) return;
      var groupKey = g.key || meta.shortName;
      stationNo += 1;
      var group = {
        key: groupKey, type: g.type, displayName: meta.displayName, station: stationNo,
        source: g.source === 'stock' ? 'stock' : 'generated', requested: count, components: [], error: null
      };
      groups.push(group);
      var created = [];

      if (group.source === 'stock') {
        var pool = (stock || []).filter(function (m) {
          return m.type === g.type && m.status === 'stock' && !usedStock[m.id];
        }).sort(function (a, b) { return a.id < b.id ? -1 : a.id > b.id ? 1 : 0; });
        if (pool.length < count) {
          var msg = '库存不足：' + meta.displayName + ' 需要 ' + count + ' 台，库存可用 ' + pool.length + ' 台，缺 ' + (count - pool.length) + ' 台。整批未展开，请减少数量或改为「现场生成」。';
          group.error = msg;
          errors.push(msg);
          return;
        }
        pool.slice(0, count).forEach(function (m, i) {
          usedStock[m.id] = true;
          var params = Object.assign(D.defaultParams(g.type), m.params || {}, (g.perDevice || [])[i] || {});
          created.push({
            key: compKey(groupKey, i), type: g.type, typeName: meta.displayName, model: meta.model, icon: meta.icon,
            label: (g.labels && g.labels[i]) || '', groupKey: groupKey, groupIndex: i, station: group.station,
            addressable: g.addressable !== false && meta.addressable !== false,
            source: 'stock', stockId: m.id, serial: m.serial, params: params
          });
        });
      } else {
        for (var i = 0; i < count; i++) {
          var key = compKey(groupKey, i);
          var params2 = Object.assign(D.defaultParams(g.type), g.params || {}, (g.perDevice || [])[i] || {});
          created.push({
            key: key, type: g.type, typeName: meta.displayName, model: meta.model, icon: meta.icon,
            label: (g.labels && g.labels[i]) || '', groupKey: groupKey, groupIndex: i, station: group.station,
            addressable: g.addressable !== false && meta.addressable !== false,
            source: 'generated', stockId: null,
            serial: meta.model + '-' + U.hashHex(((scene && scene.id) || 'scene') + ':' + groupKey + ':' + i).slice(0, 6).toUpperCase(),
            params: params2
          });
        }
      }

      if (components.length + created.length > CFG.maxDevicesPerRun) {
        var msg2 = '单个实例最多 ' + CFG.maxDevicesPerRun + ' 台设备，当前场景超出上限。';
        group.error = msg2; errors.push(msg2); return;
      }
      created.forEach(function (c) {
        c.title = c.typeName + (c.label ? ' · ' + c.label : (c.groupIndex > 0 ? ' ' + (c.groupIndex + 1) : ''));
        group.components.push(c.key);
        components.push(c);
      });
    });

    /* ---- address allocation ---- */
    var holding = [], coil = [];
    function findComp(key) {
      for (var i = 0; i < components.length; i++) if (components[i].key === key) return components[i];
      return null;
    }
    function listOf(area) { return area === 'coil' ? coil : holding; }
    function overlapIn(list, off, width) {
      for (var i = 0; i < list.length; i++) {
        var b = list[i];
        if (b.offset < off + width && off < b.offset + b.width) {
          return { binding: b, offset: Math.max(b.offset, off) };
        }
      }
      return null;
    }

    (scene.fixedBindings || []).forEach(function (fb) {
      var c = findComp(fb.component);
      if (!c) { errors.push('固定绑定引用了不存在的设备：' + fb.component); return; }
      if (!c.addressable) { errors.push('固定绑定指向不可寻址的设备：' + fb.component); return; }
      var ts = tagSpec(c.type, fb.tag);
      if (!ts || !ts.bind) { errors.push('固定绑定引用了不存在的点位：' + fb.component + '.' + fb.tag); return; }
      var area = (fb.area === 'coil' || fb.area === 'holding') ? fb.area : ts.bind.area;
      var width = ts.bind.width || 1;
      var off = Math.max(0, Math.floor(num(fb.offset, 0)));
      var list = listOf(area);
      var hit = overlapIn(list, off, width);
      if (hit) {
        errors.push('地址重叠：' + addrLabel(area, hit.offset) + ' 同时分配给 ' + fb.component + '.' + fb.tag + ' 与 ' + hit.binding.component + '.' + hit.binding.tag + '，请调整固定绑定偏移。');
        return;
      }
      list.push({ component: fb.component, tag: fb.tag, area: area, width: width, offset: off, fixed: true });
    });

    function firstFit(list, width) {
      var off = 0;
      for (;;) {
        var clash = null;
        for (var i = 0; i < list.length; i++) {
          var b = list[i];
          if (b.offset < off + width && off < b.offset + b.width) { clash = b; break; }
        }
        if (!clash) return off;
        off = clash.offset + clash.width;
      }
    }

    components.forEach(function (c) {
      if (!c.addressable) return;
      var meta = D.DEVICE_TYPES[c.type];
      ['holding', 'coil'].forEach(function (area) {
        var list = listOf(area);
        (meta.bindings[area] || []).forEach(function (b) {
          var ts = tagSpec(c.type, b.tag);
          if (!ts) return;
          if (ts.optional && Number(c.params.exposeQuality || 0) !== 1) return;
          for (var i = 0; i < list.length; i++) {
            if (list[i].component === c.key && list[i].tag === b.tag) return;
          }
          var width = b.width || 1;
          list.push({ component: c.key, tag: b.tag, area: area, width: width, offset: firstFit(list, width), fixed: false });
        });
      });
    });

    function finish(list) {
      list.sort(function (a, b) { return a.offset - b.offset; });
      list.forEach(function (b) {
        var c = findComp(b.component);
        var ts = tagSpec(c.type, b.tag);
        b.address = addrLabel(b.area, b.offset);
        b.register = parseInt(b.address, 10);
        b.width = b.width || 1;
        b.dataType = ts.dataType; b.scale = ts.scale || 1; b.unit = ts.unit || '';
        b.access = ts.access; b.semantic = ts.semantic; b.precision = ts.precision;
        b.tagDisplay = ts.displayName; b.desc = ts.desc || ''; b.optional = !!ts.optional;
        b.componentTitle = c.title; b.station = c.station; b.typeName = c.typeName;
      });
      return list;
    }
    finish(holding);
    finish(coil);

    return {
      ok: errors.length === 0, errors: errors, components: components, groups: groups,
      bindings: { holding: holding, coil: coil },
      sceneId: scene && scene.id, sceneName: scene && scene.name
    };
  }

  /* ================================================================== */
  /* Engine                                                              */
  /* ================================================================== */

  function outdoorAt(P, absSec) {
    if (P.outdoorMode === 'diurnal') {
      var T = 18 + 8 * Math.sin(2 * Math.PI * (absSec - 9 * 3600) / 86400);
      var f = (absSec - 6 * 3600) / (12 * 3600);
      var L = (f > 0 && f < 1) ? 60000 * Math.sin(Math.PI * f) : 0;
      return { temperature: T, light: L, humidity: 60, co2: 420 };
    }
    var o = P.outdoor || {};
    return { temperature: num(o.temperature, 20), light: num(o.light, 60000), humidity: num(o.humidity, 60), co2: num(o.co2, 420) };
  }

  function setFaults(eng, scene, run) {
    var list = [];
    ((scene && scene.scriptFaults) || []).forEach(function (f, i) {
      list.push({
        component: f.component, tag: f.tag, kind: f.kind,
        startSeconds: Math.max(0, num(f.startSeconds, 0)),
        endSeconds: (f.endSeconds == null || f.endSeconds === '') ? null : num(f.endSeconds, null),
        amplitude: num(f.amplitude, 0), script: true, id: 'script-' + i, note: f.note || '剧本故障'
      });
    });
    ((run && run.runtimeFaults) || []).forEach(function (f) {
      list.push({
        component: f.component, tag: f.tag, kind: f.kind,
        startSeconds: Math.max(0, num(f.startSeconds, 0)),
        endSeconds: (f.endSeconds == null || f.endSeconds === '') ? null : num(f.endSeconds, null),
        amplitude: num(f.amplitude, 0), script: false, id: f.id, note: f.note || '运行时注入'
      });
    });
    eng.faultRules = list;
  }
  function refreshFaults(eng, scene, run) { setFaults(eng, scene, run); }

  function faultAt(eng, key, tag, t) {
    var act = null;
    for (var i = 0; i < eng.faultRules.length; i++) {
      var f = eng.faultRules[i];
      if (f.component !== key || f.tag !== tag) continue;
      if (t >= f.startSeconds && (f.endSeconds == null || t < f.endSeconds)) act = f;
    }
    return act;
  }

  function qualityNum(q) { return q === 'good' ? 0 : q === 'bad' ? 1 : 2; }
  function qualityText(q) { return q === 'good' ? '正常' : q === 'bad' ? '坏' : '未就绪'; }

  function mkComp(ec) {
    var meta = D.DEVICE_TYPES[ec.type];
    var isSensor = meta.category === '传感器';
    var c = {
      key: ec.key, type: ec.type, meta: meta, params: ec.params, ec: ec, sp: {}, actual: {}, tags: {}, isSensor: isSensor,
      rng: U.mulberry32((Math.floor(num(ec.params.seed, 1)) || 1) + parseInt(U.hashHex(ec.key + ':' + ec.serial).slice(0, 6), 16))
    };
    meta.tags.forEach(function (ts) {
      if (ts.semantic === 'Setpoint') {
        c.sp[ts.name] = ts.dataType === 'Bool' ? (ts.default ? 1 : 0) : num(ts.default, 0);
        c.tags[ts.name] = { kind: 'setpoint' };
      } else if (ts.semantic === 'Quality') {
        c.tags[ts.name] = { kind: 'mirror', mirrorOf: ts.mirrorOf };
      } else if (isSensor) {
        c.tags[ts.name] = {
          kind: 'measure', value: null, quality: 'unready', updateT: null, lagY: null,
          nextSampleT: Math.max(1, num(ec.params.sampleSeconds, 1))
        };
      } else {
        c.tags[ts.name] = { kind: 'status' };
      }
    });
    return c;
  }

  function trueValue(eng, c, tagName) {
    var p = eng.process;
    if (c.type === 'TempHumiditySensor') return tagName === 'temperature' ? p.temperature : p.humidity;
    if (c.type === 'LightSensor') return p.light;
    if (c.type === 'Co2Sensor') return p.co2;
    return 0;
  }

  function statusValue(c, tagName) {
    var a = c.actual;
    switch (c.type) {
      case 'Fan': return tagName === 'speed' ? (a.speed || 0) : 0;
      case 'Shade': return tagName === 'opening' ? (a.opening || 0) : 0;
      case 'Heater': return tagName === 'actualPower' ? (a.actualPower || 0) : 0;
      case 'SprayValve': return tagName === 'flow' ? (a.flow || 0) : 0;
    }
    return 0;
  }

  function quantBySpec(ts, v) {
    var scale = ts.scale || 1;
    return Math.round(v / scale) * scale;
  }

  function readTag(eng, key, tagName) {
    var c = eng.comps[key];
    if (!c) return { value: null, quality: 'unready' };
    var rt = c.tags[tagName];
    if (!rt) return { value: null, quality: 'unready' };
    if (rt.kind === 'setpoint') return { value: c.sp[tagName], quality: 'good' };
    if (rt.kind === 'status') {
      var ts = tagSpec(c.type, tagName);
      return { value: ts ? U.round(quantBySpec(ts, statusValue(c, tagName)), 6) : statusValue(c, tagName), quality: 'good' };
    }
    if (rt.kind === 'mirror') {
      var m = c.tags[rt.mirrorOf];
      return { value: qualityNum(m ? m.quality : 'unready'), quality: 'good' };
    }
    return { value: rt.value, quality: rt.quality };
  }

  function moveToward(cur, tgt, step) {
    if (cur < tgt) return Math.min(tgt, cur + step);
    if (cur > tgt) return Math.max(tgt, cur - step);
    return cur;
  }

  function stepSensorTag(eng, c, ts, rt, t) {
    var pr = c.params;
    var f = faultAt(eng, c.key, ts.name, t);
    var period = Math.max(1, Math.floor(num(pr.sampleSeconds, 1)) || 1);
    var tv = trueValue(eng, c, ts.name);
    var lag = Math.max(0, num(pr.responseSeconds, 0));
    if (rt.lagY == null) rt.lagY = tv;
    rt.lagY = lag > 0 ? rt.lagY + (tv - rt.lagY) * (1 - Math.exp(-1 / lag)) : tv;

    if (f && (f.kind === 'offline' || f.kind === 'stuck')) {
      rt.quality = f.kind === 'offline' ? 'bad' : (rt.updateT == null ? 'unready' : 'good');
      rt.nextSampleT = t;
      return;
    }
    if (t + 1e-9 < rt.nextSampleT) return;

    var v = rt.lagY + num(pr['calibration' + cap(ts.name)], num(pr.calibration, 0));
    var sigma = num(pr[ts.name + 'Noise'], num(pr.noise, 0));
    if (sigma > 0) v += U.gaussFrom(c.rng) * sigma;
    if (f && f.kind === 'drift') v += f.amplitude * (t - f.startSeconds);
    if (f && f.kind === 'noise') v += U.gaussFrom(c.rng) * f.amplitude;
    var lo = ts.min != null ? ts.min : -Infinity;
    var hi = ts.max != null ? ts.max : Infinity;
    v = U.clamp(v, lo, hi);
    if (typeof pr.fullScale === 'number' && isFinite(pr.fullScale)) v = Math.min(v, pr.fullScale);
    rt.value = U.round(quantBySpec(ts, v), 6);
    rt.updateT = t;
    rt.quality = 'good';
    rt.nextSampleT = t + period;
  }

  function toWords(ts, value) {
    var wide = ts.dataType === 'UInt32';
    if (value == null || !isFinite(Number(value))) return wide ? [0, 0] : [0];
    var raw;
    if (ts.dataType === 'Bool') {
      raw = value ? 1 : 0;
      return [raw];
    }
    raw = Math.round(Number(value) / (ts.scale || 1));
    if (ts.dataType === 'Int16') {
      raw = U.clamp(raw, -32768, 32767);
      if (raw < 0) raw += 65536;
      return [raw & 0xFFFF];
    }
    if (ts.dataType === 'UInt32') {
      raw = U.clamp(raw, 0, 4294967295);
      return [Math.floor(raw / 65536) & 0xFFFF, raw & 0xFFFF];
    }
    return [U.clamp(raw, 0, 65535) & 0xFFFF];
  }

  function bindingWords(eng, b) {
    var c = eng.comps[b.component];
    if (!c) return [0, 0];
    var ts = tagSpec(c.type, b.tag);
    if (!ts) return [0, 0];
    var r = readTag(eng, b.component, b.tag);
    return toWords(ts, r.value);
  }

  function rawAt(eng, area, offset, width) {
    var out = [], i, k;
    for (i = 0; i < width; i++) out.push(0);
    var list = area === 'coil' ? eng.exp.bindings.coil : eng.exp.bindings.holding;
    for (i = 0; i < list.length; i++) {
      var b = list[i];
      if (b.offset >= offset && b.offset + b.width <= offset + width) {
        var vals = bindingWords(eng, b);
        for (k = 0; k < b.width; k++) out[b.offset - offset + k] = vals[k] || 0;
      }
    }
    return out;
  }

  function snapshot(eng) {
    var p = eng.process;
    var values = {}, quals = {};
    eng.keys.forEach(function (key) {
      var c = eng.comps[key], v = {}, q = {};
      c.meta.tags.forEach(function (ts) {
        if (ts.semantic === 'Quality') return;
        var r = readTag(eng, key, ts.name);
        v[ts.name] = r.value;
        q[ts.name] = r.quality;
      });
      values[key] = v; quals[key] = q;
    });
    return {
      t: eng.t, clock: U.simClock(eng.t),
      process: { temperature: p.temperature, humidity: p.humidity, light: p.light, co2: p.co2 },
      values: values, qualities: quals
    };
  }

  function stepEngine(eng) {
    var P = eng.params;
    eng.t += 1;
    var t = eng.t;

    /* 1. actuator actual outputs */
    var fanFrac = 0, heatW = 0, shadeBlock = 0, sprayOn = false, lampW = 0, lampLux = 0;
    eng.keys.forEach(function (key) {
      var c = eng.comps[key], a = c.actual, pr = c.params;
      switch (c.type) {
        case 'Fan': {
          var tgt = c.sp.run ? U.clamp(num(c.sp.speedSetpoint, 0), 0, 100) : 0;
          var rate = 100 / Math.max(0.1, num(pr.rampSeconds, 5));
          a.speed = moveToward(a.speed == null ? 0 : a.speed, tgt, rate);
          fanFrac += a.speed / 100;
          break;
        }
        case 'Shade': {
          var tgtO = c.sp.run ? U.clamp(num(c.sp.targetOpening, 0), 0, 100) : 0;
          var rateO = 100 / Math.max(0.1, num(pr.travelSeconds, 30));
          a.opening = moveToward(a.opening == null ? 0 : a.opening, tgtO, rateO);
          var fr = U.clamp(a.opening / 100, 0, 1);
          shadeBlock = 1 - (1 - shadeBlock) * (1 - fr);
          break;
        }
        case 'Heater': {
          var rated = Math.max(1, num(pr.ratedPower, 800));
          var tgtW = c.sp.run ? Math.min(U.clamp(num(c.sp.power, 0), 0, 100000), rated) : 0;
          var rateW = rated / Math.max(0.1, num(pr.followSeconds, 10));
          a.actualPower = moveToward(a.actualPower == null ? 0 : a.actualPower, tgtW, rateW);
          heatW += a.actualPower;
          break;
        }
        case 'SprayValve': {
          var flow = c.sp.run ? Math.max(0, num(pr.ratedFlow, 12)) : 0;
          a.flow = flow;
          if (c.sp.run) sprayOn = true;
          break;
        }
        case 'GrowLight': {
          var lp = Math.max(0, num(pr.lightPerWatt, 100));
          var pw = c.sp.on ? Math.min(U.clamp(num(c.sp.power, 0), 0, 100000), Math.max(0, num(pr.ratedPower, 800))) : 0;
          a.power = pw;
          a.light = pw * lp;
          lampW += pw;
          lampLux += a.light;
          break;
        }
      }
    });
    fanFrac = U.clamp(fanFrac, 0, 2);

    /* 2. greenhouse process */
    var proc = eng.process;
    var out = outdoorAt(P, CFG.simStartSeconds + t);
    var T = proc.temperature, H = proc.humidity, L = proc.light, C = proc.co2;
    var Qsolar = 200 * num(P.collectArea, 2) * (out.light / 60000);
    var fanCool = num(P.fanMaxCoef, 60) * fanFrac * (T - out.temperature);
    var dT = (heatW + 0.5 * lampW + Qsolar - num(P.ua, 50) * (T - out.temperature) - fanCool) / Math.max(1, num(P.heatCapacity, 15000));
    T = U.clamp(T + dT, -20, 80);

    var dH = 0;
    if (sprayOn) dH += 2.0;
    if (L > 10000) dH += 0.02 * Math.min(1, L / 60000);
    dH -= (0.0006 + 0.006 * fanFrac) * (H - out.humidity);
    dH -= 1.5 * dT;
    H = U.clamp(H + dH, 15, 100);

    var Ltar = out.light * (1 - U.clamp(shadeBlock, 0, 1)) + lampLux;
    L = U.clamp(L + (Ltar - L) * (1 - Math.exp(-1)), 0, 200000);

    var photo = 0.03 * U.clamp(L / 60000, 0, 3);
    var dC = -photo + (0.0004 + 0.004 * fanFrac) * (out.co2 - C);
    C = U.clamp(C + dC, 300, 5000);

    proc.temperature = T; proc.humidity = H; proc.light = L; proc.co2 = C;

    /* 3. sensor sampling */
    eng.keys.forEach(function (key) {
      var c = eng.comps[key];
      if (!c.isSensor) return;
      c.meta.tags.forEach(function (ts) {
        var rt = c.tags[ts.name];
        if (rt && rt.kind === 'measure') stepSensorTag(eng, c, ts, rt, t);
      });
    });

    /* 4. history */
    eng.history.push(snapshot(eng));
    while (eng.history.length > CFG.windowSeconds + 1) eng.history.shift();
  }

  function advance(eng, seconds) {
    var n = Math.floor(num(seconds, 0));
    for (var i = 0; i < n; i++) stepEngine(eng);
    return eng.t;
  }

  function setControl(eng, key, tag, value) {
    var c = eng.comps[key];
    if (!c) return { ok: false, error: '设备不存在：' + key };
    var ts = tagSpec(c.type, tag);
    if (!ts || ts.semantic !== 'Setpoint' || ts.access !== 'ReadWrite') return { ok: false, error: '点位不可写：' + key + '.' + tag };
    var v;
    if (ts.dataType === 'Bool') {
      v = (value === true || value === 1 || value === '1' || value === 'true' || value === 'on' || value === 'ON') ? 1 : 0;
    } else {
      v = Number(value);
      if (!isFinite(v)) return { ok: false, error: '数值无效' };
      v = U.clamp(Math.round(v), ts.min != null ? ts.min : -Infinity, ts.max != null ? ts.max : Infinity);
    }
    c.sp[tag] = v;
    return { ok: true, value: v, tag: ts };
  }

  function applyControls(eng, controls) {
    Object.keys(controls || {}).forEach(function (k) {
      Object.keys(controls[k] || {}).forEach(function (tg) { setControl(eng, k, tg, controls[k][tg]); });
    });
  }

  function controlsOf(eng, key) {
    var c = eng.comps[key];
    if (!c) return {};
    return U.deepClone(c.sp);
  }

  function createEngine(scene, run, stock) {
    var exp = expandScene(scene, stock);
    if (!exp.ok) return null;
    var base = D.defaultProcessParams();
    var scp = scene.processParams || {};
    var P = Object.assign(base, scp);
    P.outdoor = Object.assign({ temperature: 20, light: 60000, humidity: 60, co2: 420 }, scp.outdoor || {});
    P.outdoorMode = scp.outdoorMode === 'diurnal' ? 'diurnal' : 'constant';
    var o0 = outdoorAt(P, CFG.simStartSeconds);
    var eng = {
      runId: run ? run.id : null, sceneId: scene.id, t: 0, exp: exp, params: P,
      process: {
        temperature: num(P.initialTemperature, 30), humidity: num(P.initialHumidity, 60),
        light: o0.light, co2: num(P.initialCo2, 420)
      },
      comps: {}, keys: [], history: [], faultRules: []
    };
    exp.components.forEach(function (ec) { eng.comps[ec.key] = mkComp(ec); eng.keys.push(ec.key); });
    setFaults(eng, scene, run);
    if (run && run.controls) applyControls(eng, run.controls);
    return eng;
  }

  /* ================================================================== */
  /* Modbus / MQTT helpers                                               */
  /* ================================================================== */

  function stationExists(eng, station) {
    for (var i = 0; i < eng.exp.groups.length; i++) if (eng.exp.groups[i].station === station) return true;
    return false;
  }
  function readHolding(eng, station, offset, count) {
    if (!stationExists(eng, station)) return { ok: false, error: '站号 ' + station + ' 不属于本实例' };
    if (offset < 0 || count <= 0 || count > 125) return { ok: false, error: '起始偏移或数量无效（1–125）' };
    return { ok: true, words: rawAt(eng, 'holding', offset, count) };
  }
  function readCoils(eng, station, offset, count) {
    if (!stationExists(eng, station)) return { ok: false, error: '站号 ' + station + ' 不属于本实例' };
    if (offset < 0 || count <= 0 || count > 2000) return { ok: false, error: '起始偏移或数量无效（1–2000）' };
    return { ok: true, words: rawAt(eng, 'coil', offset, count) };
  }

  function hex2(n) { return ('0' + (n & 0xFF).toString(16).toUpperCase()).slice(-2); }

  function decodeWords(b, words) {
    if (b.area === 'coil') return words[0] ? 1 : 0;
    var raw;
    if (b.dataType === 'Int16') { raw = words[0]; if (raw >= 32768) raw -= 65536; }
    else if (b.dataType === 'UInt32') raw = words[0] * 65536 + (words[1] || 0);
    else raw = words[0];
    if (b.tag === 'quality' || b.semantic === 'Quality') return raw;
    return raw * (b.scale || 1);
  }

  function modbusPreview(eng, station, area, offset, count) {
    var isCoil = area === 'coil';
    var fc = isCoil ? 1 : 3;
    offset = Math.max(0, Math.floor(num(offset, 0)));
    count = Math.max(1, Math.min(64, Math.floor(num(count, 1))));
    station = Math.floor(num(station, 1));
    var res = isCoil ? readCoils(eng, station, offset, count) : readHolding(eng, station, offset, count);
    if (!res.ok) return res;
    var tx = [0x00, 0x01, 0x00, 0x00, 0x00, 0x06, station & 0xFF, fc, (offset >> 8) & 0xFF, offset & 0xFF, (count >> 8) & 0xFF, count & 0xFF];
    var data = [], rx;
    if (isCoil) {
      var nb = Math.ceil(count / 8);
      for (var i = 0; i < nb; i++) data.push(0);
      res.words.forEach(function (bit, k) { if (bit) data[Math.floor(k / 8)] |= (1 << (k % 8)); });
    } else {
      res.words.forEach(function (w) { data.push((w >> 8) & 0xFF, w & 0xFF); });
    }
    /* MBAP: txId(2) proto(2) len(2) unit(1)；PDU: fc(1) byteCount(1) data */
    var len = 3 + data.length;
    rx = [0x00, 0x01, 0x00, 0x00, (len >> 8) & 0xFF, len & 0xFF, station & 0xFF, fc, data.length].concat(data);
    var rows = [];
    var list = isCoil ? eng.exp.bindings.coil : eng.exp.bindings.holding;
    list.forEach(function (b) {
      if (b.station !== station) return;
      if (b.offset >= offset && b.offset + b.width <= offset + count) {
        var words = res.words.slice(b.offset - offset, b.offset - offset + b.width);
        rows.push({ binding: b, words: words, value: decodeWords(b, words) });
      }
    });
    return {
      ok: true, fc: fc, tx: tx.map(hex2).join(' '), rx: rx.map(hex2).join(' '),
      words: res.words, rows: rows, offset: offset, count: count, station: station, area: area
    };
  }

  function topic(runId, station, key, suffix) {
    return [CFG.mqttTopicPrefix, runId, 'g' + station, key, suffix].join('/');
  }

  function telemetryPayload(eng, key) {
    var c = eng.comps[key];
    if (!c) return null;
    var values = {}, quality = {};
    c.meta.tags.forEach(function (ts) {
      if (ts.semantic === 'Quality') return;
      var r = readTag(eng, key, ts.name);
      values[ts.name] = r.value == null ? null : U.round(r.value, 3);
      quality[ts.name] = r.quality;
    });
    return {
      ts: U.isoAt(eng.t), simSeconds: eng.t, station: c.ec.station,
      device: key, type: c.type, values: values, quality: quality
    };
  }

  SY.sim = {
    expandScene: expandScene,
    createEngine: createEngine,
    step: stepEngine,
    advance: advance,
    setControl: setControl,
    applyControls: applyControls,
    controlsOf: controlsOf,
    refreshFaults: refreshFaults,
    readTag: readTag,
    rawAt: rawAt,
    toWords: toWords,
    readHolding: readHolding,
    readCoils: readCoils,
    modbusPreview: modbusPreview,
    decodeWords: decodeWords,
    telemetryPayload: telemetryPayload,
    topic: topic,
    outdoorAt: outdoorAt,
    tagSpec: tagSpec,
    qualityNum: qualityNum,
    qualityText: qualityText,
    addrLabel: addrLabel,
    compKey: compKey
  };
})();
