(function () {
  'use strict';
  var SY = (window.SY = window.SY || {});

  var CONFIG = {
    siteName: 'SimYard',
    platformName: 'SimYard 传感器虚拟仿真平台',
    maxRunsPerUser: 2,
    maxDurationMinutes: 240,
    portPool: [1502, 1699],
    activationIdleMinutes: 120,
    activationCheckSeconds: 30,
    mqttHeartbeatSeconds: 15,
    trustedCidr: '10.0.24.0/24',
    publicHost: '127.0.0.1',
    mqttPort: 1883,
    sourceIp: '10.0.24.17',
    passwordMin: 12,
    stepSeconds: 0.1,
    maxDevicesPerRun: 16,
    windowSeconds: 300,
    maxTrendSeries: 8,
    maxTrendUnits: 2,
    telemetryPeriodSeconds: 1,
    simDate: '2026-12-17',
    simStartSeconds: 8 * 3600,
    mqttTopicPrefix: 'sim'
  };

  function pad(n, w) {
    w = w || 2;
    return String(n).padStart(w, '0');
  }

  function clamp(v, lo, hi) {
    return Math.min(hi, Math.max(lo, v));
  }

  function round(v, digits) {
    var p = Math.pow(10, digits == null ? 2 : digits);
    return Math.round((v + Number.EPSILON) * p) / p;
  }

  function fmt(v, digits) {
    if (v == null || !isFinite(v)) return '—';
    var d = digits == null ? 2 : digits;
    var s = Number(v).toFixed(d);
    if (parseFloat(s) === 0) s = (0).toFixed(d);
    return s;
  }

  function simClockAt(absSeconds) {
    var s = ((Math.floor(absSeconds) % 86400) + 86400) % 86400;
    return pad(Math.floor(s / 3600)) + ':' + pad(Math.floor((s % 3600) / 60)) + ':' + pad(s % 60);
  }

  function simClock(seconds) {
    return simClockAt(CONFIG.simStartSeconds + Math.floor(seconds || 0));
  }

  function simDateTime(seconds) {
    return CONFIG.simDate + ' ' + simClock(seconds);
  }

  function simDuration(seconds) {
    var s = Math.max(0, Math.floor(seconds || 0));
    var m = Math.floor(s / 60);
    if (m >= 60) return Math.floor(m / 60) + ' 小时 ' + pad(m % 60) + ' 分';
    return pad(m) + ':' + pad(s % 60);
  }

  function isoAt(seconds) {
    var total = CONFIG.simStartSeconds + Math.floor(seconds || 0);
    var base = Date.UTC(2026, 11, 17, 0, 0, 0);
    var d = new Date(base + total * 1000);
    return d.toISOString().replace('.000Z', 'Z');
  }

  function hashHex(str) {
    var h1 = 0x811c9dc5, h2 = 0x01000193;
    for (var i = 0; i < str.length; i++) {
      var c = str.charCodeAt(i);
      h1 ^= c; h1 = Math.imul(h1, 0x01000193) >>> 0;
      h2 = Math.imul(h2 ^ c, 0x85ebca6b) >>> 0;
      h2 ^= h2 >>> 13;
    }
    return (h1 >>> 0).toString(16).padStart(8, '0') + (h2 >>> 0).toString(16).padStart(8, '0');
  }

  function mulberry32(seed) {
    var a = (seed >>> 0) || 1;
    return function () {
      a |= 0; a = (a + 0x6D2B79F5) | 0;
      var t = Math.imul(a ^ (a >>> 15), 1 | a);
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }

  function gaussFrom(rng) {
    var u = 0, v = 0;
    while (u === 0) u = rng();
    while (v === 0) v = rng();
    return Math.sqrt(-2.0 * Math.log(u)) * Math.cos(2.0 * Math.PI * v);
  }

  function esc(s) {
    return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
  }

  function randHex(len) {
    var chars = '0123456789abcdef';
    var out = '';
    for (var i = 0; i < len; i++) out += chars[Math.floor(Math.random() * 16)];
    return out;
  }

  function deepClone(o) {
    return JSON.parse(JSON.stringify(o));
  }

  function uid(prefix) {
    return (prefix || '') + randHex(6);
  }

  SY.util = {
    pad: pad, clamp: clamp, round: round, fmt: fmt,
    simClockAt: simClockAt, simClock: simClock, simDateTime: simDateTime, simDuration: simDuration, isoAt: isoAt,
    hashHex: hashHex, mulberry32: mulberry32, gaussFrom: gaussFrom, esc: esc, randHex: randHex, deepClone: deepClone, uid: uid
  };

  /* ------------------------------------------------------------------ */
  /* Device type metadata                                                */
  /* ------------------------------------------------------------------ */

  function tag(o) {
    return Object.assign({
      access: 'Read', semantic: 'Measurement', unit: '', scale: 1, valueOffset: 0,
      precision: 2, min: null, max: null, desc: ''
    }, o);
  }
  function pNum(name, displayName, def, unit, min, max, desc) {
    return { name: name, displayName: displayName, kind: 'number', default: def, unit: unit || '', min: min, max: max, desc: desc || '' };
  }
  function pEnum(name, displayName, def, options, desc) {
    return { name: name, displayName: displayName, kind: 'enum', default: def, options: options, unit: '', min: null, max: null, desc: desc || '' };
  }
  function port(name, label, dir, kind) {
    return { name: name, label: label, dir: dir, kind: kind || 'Analog' };
  }

  var DEVICE_TYPES = {
    GreenhouseProcess: {
      type: 'GreenhouseProcess', displayName: '温室过程', category: '过程', shortName: 'env',
      model: 'GH-30', vendor: 'SimYard', icon: 'leaf',
      desc: '被仿真的教学温室箱：温度、湿度、光照与 CO₂ 随室外条件、执行器动作与时间演化。过程量不是设备点位，不进点表。',
      ports: [
        port('fanSpeed', '风机转速', 'In'), port('heaterPower', '加热功率', 'In'),
        port('shadeOpening', '遮阳开度', 'In'), port('irrigation', '喷淋', 'In', 'Digital'),
        port('lampPower', '补光功率', 'In'), port('outdoor', '室外耦合', 'In'),
        port('temperature', '温度', 'Out'), port('humidity', '湿度', 'Out'),
        port('light', '光照', 'Out'), port('co2', 'CO₂', 'Out')
      ],
      tags: [
        tag({ name: 'temperature', displayName: '温度', dataType: 'Float64', unit: '℃', min: -40, max: 80, desc: '室内温度（过程量）' }),
        tag({ name: 'humidity', displayName: '湿度', dataType: 'Float64', unit: '%RH', min: 0, max: 100, desc: '室内相对湿度（过程量）' }),
        tag({ name: 'light', displayName: '光照', dataType: 'Float64', unit: 'lux', min: 0, max: 200000, precision: 0, desc: '室内光照（过程量）' }),
        tag({ name: 'co2', displayName: 'CO₂', dataType: 'Float64', unit: 'ppm', min: 0, max: 5000, precision: 1, desc: '室内 CO₂ 浓度（过程量）' })
      ],
      params: [
        pNum('initialTemperature', '初始温度', 30, '℃', -40, 80),
        pNum('heatCapacity', '有效热容 C_th', 15000, 'J/K', 1000, 1000000),
        pNum('ua', '围护散热系数 UA', 50, 'W/K', 1, 5000),
        pNum('collectArea', '采光面积 A', 2, 'm²', 0, 100)
      ],
      bindings: { holding: [], coil: [] },
      addressable: false
    },

    TempHumiditySensor: {
      type: 'TempHumiditySensor', displayName: '温湿度变送器', category: '传感器', shortName: 'th',
      model: 'TH-202', vendor: 'SimYard', icon: 'thermo',
      desc: '一体式温湿度变送器，采样保持并叠加高斯噪声；温度 int16（0.1 ℃/LSB）、湿度 uint16（0.1 %RH/LSB）。',
      ports: [port('temperature', '温度', 'In'), port('humidity', '湿度', 'In'), port('temperature', '温度', 'Out'), port('humidity', '湿度', 'Out')],
      tags: [
        tag({ name: 'temperature', displayName: '温度', dataType: 'Int16', unit: '℃', scale: 0.1, min: -40, max: 80, precision: 2, desc: '0.1 ℃/LSB，有符号 16 位', bind: { area: 'holding', width: 1 } }),
        tag({ name: 'humidity', displayName: '湿度', dataType: 'UInt16', unit: '%RH', scale: 0.1, min: 0, max: 100, precision: 2, desc: '0.1 %RH/LSB', bind: { area: 'holding', width: 1 } }),
        tag({ name: 'quality', displayName: '质量镜像', dataType: 'UInt16', unit: '', scale: 1, min: 0, max: 2, precision: 0, semantic: 'Quality', mirrorOf: 'temperature', optional: true, desc: '数值质量点：0 正常 / 1 停测 / 2 未就绪', bind: { area: 'holding', width: 1 } })
      ],
      params: [
        pNum('sampleSeconds', '采样周期', 1, 's', 0.1, 60, '须为仿真步长的整数倍'),
        pNum('responseSeconds', '响应时间', 0, 's', 0, 60, '一阶滞后；0 表示立即跟随'),
        pNum('temperatureNoise', '温度噪声 σ', 0.05, '℃', 0, 5),
        pNum('humidityNoise', '湿度噪声 σ', 0.1, '%RH', 0, 10),
        pNum('calibrationTemperature', '温度校准偏差', 0, '℃', -10, 10),
        pNum('calibrationHumidity', '湿度校准偏差', 0, '%RH', -20, 20),
        pEnum('exposeQuality', '暴露质量镜像点', '0', ['0', '1'], '是否把质量做成独立数值点（0 否 / 1 是）'),
        pNum('seed', '噪声种子', 20261, '', 1, 99999999)
      ],
      bindings: { holding: [{ tag: 'temperature', width: 1 }, { tag: 'humidity', width: 1 }], coil: [] },
      addressable: true
    },

    LightSensor: {
      type: 'LightSensor', displayName: '光照传感器', category: '传感器', shortName: 'lux',
      model: 'LS-100', vendor: 'SimYard', icon: 'sun',
      desc: '光照度变送器：uint32（1 lux/LSB，占两个保持寄存器，字序 ABCD 高字在前），带一阶滞后与量程封顶。',
      ports: [port('light', '光照', 'In'), port('light', '光照', 'Out')],
      tags: [
        tag({ name: 'light', displayName: '光照', dataType: 'UInt32', unit: 'lux', scale: 1, min: 0, max: 100000, precision: 0, byteOrder: 'ABCD', desc: '1 lux/LSB，UInt32 占两个字', bind: { area: 'holding', width: 2 } }),
        tag({ name: 'quality', displayName: '质量镜像', dataType: 'UInt16', unit: '', scale: 1, min: 0, max: 2, precision: 0, semantic: 'Quality', mirrorOf: 'light', optional: true, desc: '数值质量点：0 正常 / 1 停测 / 2 未就绪', bind: { area: 'holding', width: 1 } })
      ],
      params: [
        pNum('sampleSeconds', '采样周期', 1, 's', 0.1, 60),
        pNum('responseSeconds', '响应时间', 0.5, 's', 0, 60, '一阶滞后时间常数'),
        pNum('noise', '噪声 σ', 20, 'lux', 0, 5000),
        pNum('fullScale', '量程上限', 100000, 'lux', 1000, 200000, '读数超过上限时封顶'),
        pEnum('exposeQuality', '暴露质量镜像点', '0', ['0', '1']),
        pNum('seed', '噪声种子', 30101, '', 1, 99999999)
      ],
      bindings: { holding: [{ tag: 'light', width: 2 }], coil: [] },
      addressable: true
    },

    Co2Sensor: {
      type: 'Co2Sensor', displayName: '二氧化碳传感器', category: '传感器', shortName: 'co2',
      model: 'CO2-5000', vendor: 'SimYard', icon: 'wind',
      desc: 'CO₂ 浓度变送器：uint16（1 ppm/LSB），默认 2 秒采样、5 秒一阶滞后。',
      ports: [port('co2', 'CO₂', 'In'), port('co2', 'CO₂', 'Out')],
      tags: [
        tag({ name: 'co2', displayName: '浓度', dataType: 'UInt16', unit: 'ppm', scale: 1, min: 0, max: 5000, precision: 1, desc: '1 ppm/LSB', bind: { area: 'holding', width: 1 } }),
        tag({ name: 'quality', displayName: '质量镜像', dataType: 'UInt16', unit: '', scale: 1, min: 0, max: 2, precision: 0, semantic: 'Quality', mirrorOf: 'co2', optional: true, desc: '数值质量点：0 正常 / 1 停测 / 2 未就绪', bind: { area: 'holding', width: 1 } })
      ],
      params: [
        pNum('sampleSeconds', '采样周期', 2, 's', 0.1, 120),
        pNum('responseSeconds', '响应时间', 5, 's', 0, 120, '一阶滞后时间常数'),
        pNum('noise', '噪声 σ', 3, 'ppm', 0, 500),
        pNum('fullScale', '量程上限', 5000, 'ppm', 500, 20000),
        pEnum('exposeQuality', '暴露质量镜像点', '0', ['0', '1']),
        pNum('seed', '噪声种子', 30201, '', 1, 99999999)
      ],
      bindings: { holding: [{ tag: 'co2', width: 1 }], coil: [] },
      addressable: true
    },

    Fan: {
      type: 'Fan', displayName: '风机', category: '执行器', shortName: 'fan',
      model: 'FN-501', vendor: 'SimYard', icon: 'fan',
      desc: '启停（线圈）与转速给定（保持寄存器 1 %/LSB）可写；实际转速按爬升时间线性跟随，过程模型使用实际转速。',
      ports: [port('speed', '实际转速', 'Out')],
      tags: [
        tag({ name: 'run', displayName: '启停', dataType: 'Bool', unit: '', semantic: 'Setpoint', access: 'ReadWrite', precision: 0, default: 0, desc: '线圈写入，1 开 / 0 关', bind: { area: 'coil', width: 1 }, control: { kind: 'switch' } }),
        tag({ name: 'speedSetpoint', displayName: '转速给定', dataType: 'UInt16', unit: '%', semantic: 'Setpoint', access: 'ReadWrite', precision: 0, min: 0, max: 100, default: 0, desc: '0~100 %，1 %/LSB', bind: { area: 'holding', width: 1 }, control: { kind: 'number', min: 0, max: 100, step: 5 } }),
        tag({ name: 'speed', displayName: '实际转速', dataType: 'UInt16', unit: '%', semantic: 'Status', precision: 1, min: 0, max: 100, desc: '0~100 %，1 %/LSB', bind: { area: 'holding', width: 1 } })
      ],
      params: [
        pNum('rampSeconds', '转速爬升时间', 5, 's', 0.1, 120, '0 → 100% 所需时间'),
        pNum('seed', '噪声种子', 40101, '', 1, 99999999)
      ],
      bindings: { holding: [{ tag: 'speedSetpoint', width: 1 }, { tag: 'speed', width: 1 }], coil: [{ tag: 'run', width: 1 }] },
      addressable: true
    },

    Shade: {
      type: 'Shade', displayName: '遮阳帘', category: '执行器', shortName: 'shade',
      model: 'SD-300', vendor: 'SimYard', icon: 'shade',
      desc: '目标开度 0~100 % 可写；当前开度按全行程时间线性移动，过程模型使用实际开度。',
      ports: [port('opening', '当前开度', 'Out')],
      tags: [
        tag({ name: 'run', displayName: '启停', dataType: 'Bool', unit: '', semantic: 'Setpoint', access: 'ReadWrite', precision: 0, default: 1, desc: '0 时遮阳帘收起（开度归零）', bind: { area: 'coil', width: 1 }, control: { kind: 'switch' } }),
        tag({ name: 'targetOpening', displayName: '目标开度', dataType: 'UInt16', unit: '%', semantic: 'Setpoint', access: 'ReadWrite', precision: 0, min: 0, max: 100, default: 0, desc: '0~100 %，1 %/LSB', bind: { area: 'holding', width: 1 }, control: { kind: 'number', min: 0, max: 100, step: 5 } }),
        tag({ name: 'opening', displayName: '当前开度', dataType: 'UInt16', unit: '%', semantic: 'Status', precision: 1, min: 0, max: 100, desc: '0~100 %，1 %/LSB', bind: { area: 'holding', width: 1 } })
      ],
      params: [
        pNum('travelSeconds', '全行程时间', 30, 's', 0.1, 300, '0 → 100 % 所需时间'),
        pNum('seed', '噪声种子', 40201, '', 1, 99999999)
      ],
      bindings: { holding: [{ tag: 'targetOpening', width: 1 }, { tag: 'opening', width: 1 }], coil: [{ tag: 'run', width: 1 }] },
      addressable: true
    },

    Heater: {
      type: 'Heater', displayName: '加热器', category: '执行器', shortName: 'heater',
      model: 'HT-800', vendor: 'SimYard', icon: 'heat',
      desc: '启停（线圈）与功率给定（W）可写；实际功率按固定斜率跟随，初始满功率升温约 3.2 ℃/分钟。',
      ports: [port('power', '实际功率', 'Out')],
      tags: [
        tag({ name: 'run', displayName: '启停', dataType: 'Bool', unit: '', semantic: 'Setpoint', access: 'ReadWrite', precision: 0, default: 0, desc: '线圈写入，1 开 / 0 关', bind: { area: 'coil', width: 1 }, control: { kind: 'switch' } }),
        tag({ name: 'power', displayName: '功率给定', dataType: 'UInt16', unit: 'W', semantic: 'Setpoint', access: 'ReadWrite', precision: 0, min: 0, max: 800, default: 800, desc: '0~800 W', bind: { area: 'holding', width: 1 }, control: { kind: 'number', min: 0, max: 800, step: 50 } }),
        tag({ name: 'actualPower', displayName: '实际功率', dataType: 'UInt16', unit: 'W', semantic: 'Status', precision: 0, min: 0, max: 800, desc: '过程模型使用实际功率', bind: { area: 'holding', width: 1 } })
      ],
      params: [
        pNum('ratedPower', '额定功率', 800, 'W', 50, 5000),
        pNum('followSeconds', '功率跟随时间', 10, 's', 0.1, 300, '0 → 额定功率所需时间'),
        pNum('seed', '噪声种子', 40301, '', 1, 99999999)
      ],
      bindings: { holding: [{ tag: 'power', width: 1 }, { tag: 'actualPower', width: 1 }], coil: [{ tag: 'run', width: 1 }] },
      addressable: true
    },

    SprayValve: {
      type: 'SprayValve', displayName: '喷淋阀', category: '执行器', shortName: 'valve',
      model: 'SV-100', vendor: 'SimYard', icon: 'drop',
      desc: '喷淋阀启停即时生效：湿度上升、温度略降；启停写线圈，流量读保持寄存器。',
      ports: [port('flow', '流量', 'Out')],
      tags: [
        tag({ name: 'run', displayName: '启停', dataType: 'Bool', unit: '', semantic: 'Setpoint', access: 'ReadWrite', precision: 0, default: 0, desc: '线圈写入，1 开 / 0 关', bind: { area: 'coil', width: 1 }, control: { kind: 'switch' } }),
        tag({ name: 'flow', displayName: '流量', dataType: 'UInt16', unit: 'L/min', semantic: 'Status', precision: 1, min: 0, max: 20, scale: 0.1, desc: '0.1 L/min/LSB', bind: { area: 'holding', width: 1 } })
      ],
      params: [
        pNum('ratedFlow', '额定流量', 12, 'L/min', 0, 20),
        pNum('seed', '噪声种子', 40401, '', 1, 99999999)
      ],
      bindings: { holding: [{ tag: 'flow', width: 1 }], coil: [{ tag: 'run', width: 1 }] },
      addressable: true
    },

    GrowLight: {
      type: 'GrowLight', displayName: '补光灯', category: '执行器', shortName: 'lamp',
      model: 'GL-800', vendor: 'SimYard', icon: 'bulb',
      desc: '启停即时生效、功率 0~800 W 可调；补光同时带来光照（100 lux/W）与热量。',
      ports: [port('power', '补光功率', 'Out')],
      tags: [
        tag({ name: 'on', displayName: '启停', dataType: 'Bool', unit: '', semantic: 'Setpoint', access: 'ReadWrite', precision: 0, default: 0, desc: '线圈写入，1 开 / 0 关', bind: { area: 'coil', width: 1 }, control: { kind: 'switch' } }),
        tag({ name: 'power', displayName: '功率', dataType: 'UInt16', unit: 'W', semantic: 'Setpoint', access: 'ReadWrite', precision: 0, min: 0, max: 800, default: 800, desc: '0~800 W，关灯时不输出', bind: { area: 'holding', width: 1 }, control: { kind: 'number', min: 0, max: 800, step: 50 } })
      ],
      params: [
        pNum('ratedPower', '额定功率', 800, 'W', 50, 2000),
        pNum('lightPerWatt', '光效', 100, 'lux/W', 10, 300),
        pNum('seed', '噪声种子', 40501, '', 1, 99999999)
      ],
      bindings: { holding: [{ tag: 'power', width: 1 }], coil: [{ tag: 'on', width: 1 }] },
      addressable: true
    }
  };

  var TYPE_ORDER = ['GreenhouseProcess', 'TempHumiditySensor', 'LightSensor', 'Co2Sensor', 'Fan', 'Shade', 'Heater', 'SprayValve', 'GrowLight'];
  var SCENE_TYPE_ORDER = ['TempHumiditySensor', 'LightSensor', 'Co2Sensor', 'Fan', 'Heater', 'Shade', 'SprayValve', 'GrowLight'];

  function defaultParams(typeName) {
    var t = DEVICE_TYPES[typeName];
    var out = {};
    t.params.forEach(function (p) { out[p.name] = p.kind === 'enum' ? Number(p.default) : p.default; });
    return out;
  }

  /* ------------------------------------------------------------------ */
  /* Process defaults                                                    */
  /* ------------------------------------------------------------------ */

  function defaultProcessParams() {
    return {
      initialTemperature: 30,
      initialHumidity: 60,
      initialCo2: 420,
      outdoorMode: 'constant',
      outdoor: { temperature: 20, light: 60000, humidity: 60, co2: 420 },
      heatCapacity: 15000, ua: 50, collectArea: 2, eta: 0.5,
      ratedHeaterPower: 800, ratedLampPower: 200, fanMaxCoef: 60, qEvap: 150,
      lightPerWatt: 100, lampRatedPower: 800
    };
  }

  /* ------------------------------------------------------------------ */
  /* Accounts                                                            */
  /* ------------------------------------------------------------------ */

  var ACCOUNTS = [
    { username: 'stu_lin', displayName: '林晓', role: 'student', password: 'SimYard@2026-stu', status: 'active', createdAt: '2026-09-01 09:00', source: 'CSV 导入' },
    { username: 'stu_zhou', displayName: '周舟', role: 'student', password: 'SimYard@2026-stu', status: 'active', createdAt: '2026-09-01 09:00', source: 'CSV 导入' },
    { username: 'stu_he', displayName: '何禾', role: 'student', password: 'SimYard@2026-stu', status: 'active', createdAt: '2026-09-01 09:00', source: 'CSV 导入' },
    { username: 'tch_chen', displayName: '陈老师', role: 'teacher', password: 'SimYard@2026-tch', status: 'active', createdAt: '2026-08-20 10:00', source: '内置账号' },
    { username: 'adm_wu', displayName: '吴老师', role: 'admin', password: 'SimYard@2026-adm', status: 'active', createdAt: '2026-08-15 09:00', source: '内置账号' }
  ];

  /* ------------------------------------------------------------------ */
  /* Stock masters                                                       */
  /* ------------------------------------------------------------------ */

  function stock(id, serial, type, status, assignee, params, note) {
    return {
      id: id, serial: serial, type: type, status: status, assignee: assignee || null,
      params: Object.assign(defaultParams(type), params || {}), note: note || '',
      createdAt: '2026-12-10 15:30'
    };
  }

  var STOCK = [
    stock('stk-001', 'TH202-000201', 'TempHumiditySensor', 'assigned', 'stu_lin', { calibrationTemperature: 0.15, calibrationHumidity: -0.4, temperatureNoise: 0.05, humidityNoise: 0.1, sampleSeconds: 1, seed: 88121 }, '已校准：温度 +0.15 ℃'),
    stock('stk-002', 'TH202-000202', 'TempHumiditySensor', 'stock', null, { calibrationTemperature: -0.2, calibrationHumidity: 0.3, temperatureNoise: 0.05, humidityNoise: 0.1, sampleSeconds: 1, seed: 88202 }, '低温漂个体'),
    stock('stk-003', 'TH202-000203', 'TempHumiditySensor', 'stock', null, { calibrationTemperature: 0.05, calibrationHumidity: 0, temperatureNoise: 0.04, humidityNoise: 0.08, sampleSeconds: 1, seed: 88303 }, '低噪声个体'),
    stock('stk-004', 'LS100-000301', 'LightSensor', 'stock', null, { sampleSeconds: 1, responseSeconds: 0.5, noise: 20, fullScale: 100000, seed: 88401 }, ''),
    stock('stk-005', 'CO2-000311', 'Co2Sensor', 'stock', null, { sampleSeconds: 2, responseSeconds: 5, noise: 3, fullScale: 5000, seed: 88501 }, ''),
    stock('stk-006', 'CO2-000312', 'Co2Sensor', 'shared', null, { sampleSeconds: 2, responseSeconds: 5, noise: 3, fullScale: 5000, seed: 88502 }, '共享池 · 只读示例'),
    stock('stk-007', 'FN501-000401', 'Fan', 'stock', null, { rampSeconds: 5, seed: 88601 }, ''),
    stock('stk-008', 'FN501-000402', 'Fan', 'assigned', 'stu_lin', { rampSeconds: 5, seed: 88602 }, '已指派给 stu_lin'),
    stock('stk-009', 'HT800-000501', 'Heater', 'stock', null, { ratedPower: 800, followSeconds: 10, seed: 88701 }, ''),
    stock('stk-010', 'SD300-000511', 'Shade', 'shared', null, { travelSeconds: 30, seed: 88801 }, '共享池'),
    stock('stk-011', 'SV100-000521', 'SprayValve', 'stock', null, { ratedFlow: 12, seed: 88901 }, ''),
    stock('stk-012', 'GL800-000531', 'GrowLight', 'stock', null, { ratedPower: 800, lightPerWatt: 100, seed: 89001 }, ''),
    stock('stk-013', 'GL800-000532', 'GrowLight', 'shared', null, { ratedPower: 800, lightPerWatt: 100, seed: 89002 }, '共享池 · 只读示例')
  ];

  /* ------------------------------------------------------------------ */
  /* Scenes                                                              */
  /* ------------------------------------------------------------------ */

  function scene(o) {
    return Object.assign({
      isPublic: false, processType: 'GreenhouseProcess', processParams: defaultProcessParams(),
      devices: [], fixedBindings: [], scriptFaults: []
    }, o);
  }

  function homeProcess(overrides) {
    return Object.assign(defaultProcessParams(), overrides || {});
  }

  var SCENES = [
    scene({
      id: 'sc-home', name: '温室教学箱',
      description: '默认温室场景：三支探头之外的完整教学套件。温湿度 40001–40002、风机 40003–40004 与线圈 00001、光照 40005–40006、CO₂ 40007；遮阳帘、加热器、喷淋阀、补光灯不占寄存器，用控制台或 MQTT 操作。',
      isPublic: true, author: 'tch_chen', createdAt: '2026-12-15 14:20', updatedAt: '2026-12-16 17:05', updatedBy: 'tch_chen',
      processParams: homeProcess(),
      devices: [
        { key: 'th', type: 'TempHumiditySensor', count: 1, source: 'generated', addressable: true, labels: ['中央'] },
        { key: 'fan', type: 'Fan', count: 1, source: 'generated', addressable: true },
        { key: 'lux', type: 'LightSensor', count: 1, source: 'generated', addressable: true },
        { key: 'co2', type: 'Co2Sensor', count: 1, source: 'generated', addressable: true },
        { key: 'shade', type: 'Shade', count: 1, source: 'generated', addressable: false },
        { key: 'heater', type: 'Heater', count: 1, source: 'generated', addressable: false },
        { key: 'valve', type: 'SprayValve', count: 1, source: 'generated', addressable: false },
        { key: 'lamp', type: 'GrowLight', count: 1, source: 'generated', addressable: false }
      ]
    }),
    scene({
      id: 'sc-probe-a', name: '三探头辨识 · 点表 A',
      description: '首课练习：只采集三支温湿度变送器的温度。中央 th 在 40001；近风口 th2 在 40005；临窗 th3 在 40006。换表不换设备身份。',
      isPublic: true, author: 'tch_chen', createdAt: '2026-12-16 09:10', updatedAt: '2026-12-16 09:10', updatedBy: 'tch_chen',
      builtIn: 'probeAB',
      processParams: homeProcess(),
      devices: [
        {
          key: 'th', type: 'TempHumiditySensor', count: 3, source: 'generated', addressable: true, labels: ['中央', '近风口', '临窗'],
          perDevice: [{ calibrationTemperature: 0 }, { calibrationTemperature: -1.0 }, { calibrationTemperature: 1.5 }]
        }
      ],
      fixedBindings: [
        { component: 'th', tag: 'temperature', area: 'holding', offset: 0 },
        { component: 'th2', tag: 'temperature', area: 'holding', offset: 4 },
        { component: 'th3', tag: 'temperature', area: 'holding', offset: 5 }
      ]
    }),
    scene({
      id: 'sc-probe-b', name: '三探头辨识 · 点表 B',
      description: '与点表 A 同一场景，只把近风口 th2 与临窗 th3 的寄存器地址互换：th2 在 40006，th3 在 40005。学生不改程序，只换点表仍要认出同一支探头。',
      isPublic: true, author: 'tch_chen', createdAt: '2026-12-16 09:12', updatedAt: '2026-12-16 09:12', updatedBy: 'tch_chen',
      builtIn: 'probeAB',
      processParams: homeProcess(),
      devices: [
        {
          key: 'th', type: 'TempHumiditySensor', count: 3, source: 'generated', addressable: true, labels: ['中央', '近风口', '临窗'],
          perDevice: [{ calibrationTemperature: 0 }, { calibrationTemperature: -1.0 }, { calibrationTemperature: 1.5 }]
        }
      ],
      fixedBindings: [
        { component: 'th', tag: 'temperature', area: 'holding', offset: 0 },
        { component: 'th2', tag: 'temperature', area: 'holding', offset: 5 },
        { component: 'th3', tag: 'temperature', area: 'holding', offset: 4 }
      ]
    }),
    scene({
      id: 'sc-heat', name: '温室升温 · 停测排查',
      description: '升温课场景：打开加热器，临窗 th3 超过 35.0 ℃ 视为超温；近风口 th2 在仿真 40–75 秒停测（剧本故障，质量变坏），40 秒内若还没采样到质量镜像点会读到「未就绪」。th2 质量镜像点在 40007。',
      isPublic: true, author: 'tch_chen', createdAt: '2026-12-16 10:30', updatedAt: '2026-12-16 15:40', updatedBy: 'tch_chen',
      builtIn: 'heat',
      processParams: homeProcess({ initialTemperature: 30 }),
      devices: [
        {
          key: 'th', type: 'TempHumiditySensor', count: 3, source: 'generated', addressable: true, labels: ['中央', '近风口', '临窗'],
          perDevice: [
            { calibrationTemperature: 0, exposeQuality: 1 },
            { calibrationTemperature: -1.3, exposeQuality: 1 },
            { calibrationTemperature: 1.8, exposeQuality: 1 }
          ]
        },
        { key: 'heater', type: 'Heater', count: 1, source: 'generated', addressable: false },
        { key: 'fan', type: 'Fan', count: 1, source: 'generated', addressable: false }
      ],
      fixedBindings: [
        { component: 'th', tag: 'temperature', area: 'holding', offset: 0 },
        { component: 'th2', tag: 'temperature', area: 'holding', offset: 4 },
        { component: 'th3', tag: 'temperature', area: 'holding', offset: 5 },
        { component: 'th2', tag: 'quality', area: 'holding', offset: 6 }
      ],
      scriptFaults: [
        { component: 'th2', tag: 'temperature', kind: 'offline', startSeconds: 40, endSeconds: 75, amplitude: 0, note: '剧本故障 · 近风口停测' }
      ]
    }),
    scene({
      id: 'sc-stock-demo', name: '库存混搭 · 缺货演练',
      description: '私有场景：温湿度变送器 2 台与光照传感器 3 台取自库存，CO₂ 1 台现场生成。设备库里的光照传感器只有 1 台，展开时整批失败并说明缺 2 台。',
      isPublic: false, author: 'tch_chen', createdAt: '2026-12-16 16:20', updatedAt: '2026-12-16 16:20', updatedBy: 'tch_chen',
      processParams: homeProcess(),
      devices: [
        { key: 'th', type: 'TempHumiditySensor', count: 2, source: 'stock', addressable: true },
        { key: 'lux', type: 'LightSensor', count: 3, source: 'stock', addressable: true },
        { key: 'co2', type: 'Co2Sensor', count: 1, source: 'generated', addressable: true }
      ]
    }),
    scene({
      id: 'sc-stu-lin', name: '我的温室 · 试验台',
      description: '私有场景：两台温湿度变送器、一台风机、一支光照传感器与一盏补光灯。用来试自己配的设备清单与地址排布。',
      isPublic: false, author: 'stu_lin', createdAt: '2026-12-16 19:02', updatedAt: '2026-12-16 19:02', updatedBy: 'stu_lin',
      processParams: homeProcess(),
      devices: [
        { key: 'th', type: 'TempHumiditySensor', count: 2, source: 'generated', addressable: true },
        { key: 'fan', type: 'Fan', count: 1, source: 'generated', addressable: true },
        { key: 'lux', type: 'LightSensor', count: 1, source: 'generated', addressable: true },
        { key: 'lamp', type: 'GrowLight', count: 1, source: 'generated', addressable: false }
      ]
    })
  ];

  /* ------------------------------------------------------------------ */
  /* Seed runs                                                           */
  /* ------------------------------------------------------------------ */

  var RUNS = [
    {
      id: 'a1f3c9', name: '温室教学箱 · 随堂练习', sceneId: 'sc-home', owner: 'stu_lin', mode: 'independent',
      state: 'running', speed: 1, activated: true, activatedIp: '10.0.24.17', port: 1502, warmup: 75,
      participants: [], sameSubnet: false, createdAt: '2026-12-17 08:02:10', runtimeFaults: [], invite: null, token: null, redeemed: []
    },
    {
      id: 'b7d2e4', name: '三探头辨识 · 点表 A', sceneId: 'sc-probe-a', owner: 'stu_zhou', mode: 'independent',
      state: 'paused', speed: 1, activated: false, activatedIp: null, port: 1503, warmup: 34,
      participants: [], sameSubnet: false, createdAt: '2026-12-17 08:05:40', runtimeFaults: [], invite: null, token: null, redeemed: []
    },
    {
      id: 'c4e8f1', name: '温室教学箱 · 何禾', sceneId: 'sc-home', owner: 'stu_he', mode: 'independent',
      state: 'running', speed: 1, activated: true, activatedIp: '10.0.24.36', port: 1504, warmup: 52,
      participants: [], sameSubnet: false, createdAt: '2026-12-17 08:07:05',
      runtimeFaults: [
        { id: 'f-seed-1', component: 'th', tag: 'temperature', kind: 'offline', startSeconds: 30, endSeconds: 95, amplitude: 0, runtime: true, note: '运行时注入 · 教师巡视演示' }
      ],
      invite: null, token: null, redeemed: []
    },
    {
      id: 'd9a6b3', name: '温室教学箱 · A 组共享', sceneId: 'sc-home', owner: 'tch_chen', mode: 'shared',
      state: 'running', speed: 1, activated: false, activatedIp: null, port: 1505, warmup: 22,
      participants: ['stu_lin', 'stu_zhou'], sameSubnet: false, createdAt: '2026-12-17 08:09:30',
      runtimeFaults: [], invite: null, token: null, redeemed: []
    },
    {
      id: 'e5b1d7', name: '温室教学箱 · 旧练习', sceneId: 'sc-home', owner: 'stu_zhou', mode: 'independent',
      state: 'stopped', speed: 1, activated: false, activatedIp: null, port: 1506, warmup: 160,
      participants: [], sameSubnet: false, createdAt: '2026-12-17 07:58:00', stoppedAt: '2026-12-17 08:04:12',
      runtimeFaults: [], invite: null, token: null, redeemed: []
    }
  ];

  /* ------------------------------------------------------------------ */
  /* Seed audit log                                                      */
  /* ------------------------------------------------------------------ */

  var AUDIT = [
    { time: '2026-12-17 07:58:00', actor: 'stu_zhou', action: 'run.create', target: 'e5b1d7', ip: '10.0.24.32', note: '场景《温室教学箱》展开 · 独立副本 · 8 台设备' },
    { time: '2026-12-17 07:59:20', actor: 'stu_zhou', action: 'run.activate', target: 'e5b1d7', ip: '10.0.24.32', note: '激活 Modbus · 端口 1506' },
    { time: '2026-12-17 08:02:10', actor: 'stu_lin', action: 'run.create', target: 'a1f3c9', ip: '10.0.24.21', note: '场景《温室教学箱》展开 · 独立副本 · 8 台设备' },
    { time: '2026-12-17 08:02:44', actor: 'stu_lin', action: 'run.activate', target: 'a1f3c9', ip: '10.0.24.21', note: '激活 Modbus · 端口 1502' },
    { time: '2026-12-17 08:04:12', actor: 'stu_zhou', action: 'run.stop', target: 'e5b1d7', ip: '10.0.24.32', note: '停止实例，端口 1506 已回收' },
    { time: '2026-12-17 08:05:40', actor: 'stu_zhou', action: 'run.create', target: 'b7d2e4', ip: '10.0.24.32', note: '场景《三探头辨识 · 点表 A》展开 · 独立副本 · 3 台设备' },
    { time: '2026-12-17 08:06:15', actor: 'stu_zhou', action: 'run.pause', target: 'b7d2e4', ip: '10.0.24.32', note: '暂停时钟（仿真 00:00:34）' },
    { time: '2026-12-17 08:07:05', actor: 'stu_he', action: 'run.create', target: 'c4e8f1', ip: '10.0.24.36', note: '场景《温室教学箱》展开 · 独立副本 · 8 台设备' },
    { time: '2026-12-17 08:07:31', actor: 'stu_he', action: 'run.activate', target: 'c4e8f1', ip: '10.0.24.36', note: '激活 Modbus · 端口 1504' },
    { time: '2026-12-17 08:08:20', actor: 'tch_chen', action: 'device.assign', target: 'stk-001', ip: '10.0.24.10', note: '将 TH202-000201 指派给 stu_lin' },
    { time: '2026-12-17 08:08:52', actor: 'tch_chen', action: 'device.share', target: 'stk-006', ip: '10.0.24.10', note: '将 CO2-000312 放入共享池（只读）' },
    { time: '2026-12-17 08:09:30', actor: 'tch_chen', action: 'run.create', target: 'd9a6b3', ip: '10.0.24.10', note: '场景《温室教学箱》展开 · 共享一份 · 8 台设备' },
    { time: '2026-12-17 08:10:02', actor: 'tch_chen', action: 'run.join', target: 'd9a6b3', ip: '10.0.24.10', note: '邀请 stu_lin、stu_zhou 加入共享实例' },
    { time: '2026-12-17 08:11:18', actor: 'tch_chen', action: 'run.fault.inject', target: 'c4e8f1', ip: '10.0.24.10', note: 'th.temperature · offline · 仿真 30–95 秒（不通知归属者）' },
    { time: '2026-12-17 08:12:05', actor: 'tch_chen', action: 'scene.update', target: 'sc-home', ip: '10.0.24.10', note: '更新场景参数：室外恒定 20 ℃ / 60000 lux / 60 %RH / 420 ppm' }
  ];

  SY.data = {
    CONFIG: CONFIG,
    DEVICE_TYPES: DEVICE_TYPES,
    TYPE_ORDER: TYPE_ORDER,
    SCENE_TYPE_ORDER: SCENE_TYPE_ORDER,
    ACCOUNTS: ACCOUNTS,
    STOCK: STOCK,
    SCENES: SCENES,
    RUNS: RUNS,
    AUDIT: AUDIT,
    defaultParams: defaultParams,
    defaultProcessParams: defaultProcessParams,
    ROLE_NAMES: { student: '学生', teacher: '教师', admin: '管理员' },
    FAULT_KINDS: {
      offline: { name: '断线', quality: 'Bad', desc: '测量停止更新，保留最后有效值与采样时刻；质量戳置为坏。', amplitude: false },
      stuck: { name: '卡滞', quality: 'Good', desc: '测量停止更新，保留最后有效值；质量戳仍为正常，只能从时间戳看出数据陈旧。', amplitude: false },
      drift: { name: '漂移', quality: 'Good', desc: '读数叠加随时间线性增长的偏差；质量正常。', amplitude: true, ampLabel: '漂移速率', ampUnit: '/s', ampDefault: 0.05 },
      noise: { name: '噪声', quality: 'Good', desc: '读数叠加额外高斯噪声；质量正常。', amplitude: true, ampLabel: '额外噪声 σ', ampUnit: '', ampDefault: 1.5 }
    }
  };
})();
