(function () {
  'use strict';
  var SY = window.SY, U = SY.util, D = SY.data, CFG = D.CONFIG, S = SY.store, esc = U.esc;
  var ui = SY.ui, vs = SY.vshared;

  var CATS = [
    { key: 'all', label: '全部' },
    { key: '过程', label: '过程' },
    { key: '传感器', label: '传感器' },
    { key: '执行器', label: '执行器' }
  ];

  function accessText(t) {
    if (t.access === 'Read') return '<span class="muted">只读</span>';
    if (t.access === 'Write') return '<span class="chip write">只写</span>';
    return '<span class="chip write">读写</span>';
  }

  function bindText(t) {
    if (!t.bind) return '<span class="muted">过程量 · 不进点表</span>';
    var area = t.bind.area === 'coil' ? '线圈 0x' : '保持寄存器 4x';
    return '<span class="chip">' + area + '</span> <span class="sub">占 ' + t.bind.width + (t.bind.area === 'coil' ? ' 位' : ' 字') + '</span>';
  }

  function rangeText(m) {
    var out = [];
    ['Measurement', 'Status', 'Setpoint'].some(function (sem) {
      m.tags.forEach(function (t) {
        if (t.semantic !== sem || t.min == null || t.max == null || t.dataType === 'Bool') return;
        out.push(t.min + ' … ' + t.max + (t.unit ? ' ' + t.unit : ''));
      });
      return out.length > 0;
    });
    return out.join(' / ');
  }

  function resText(m) {
    var hit = m.tags.filter(function (t) { return t.bind && (t.dataType === 'Int16' || t.dataType === 'UInt16' || t.dataType === 'UInt32'); })[0];
    if (!hit) return '—';
    return (hit.scale == null ? 1 : hit.scale) + (hit.unit ? ' ' + hit.unit : '') + '/LSB';
  }

  function specStrip(m) {
    var holding = (m.bindings && m.bindings.holding) || [];
    var coil = (m.bindings && m.bindings.coil) || [];
    var faultable = m.tags.some(function (x) { return x.bind && x.semantic === 'Measurement'; });
    var range = rangeText(m);
    var env = (m.params || []).filter(function (p) { return p.name === 'sampleSeconds' || p.name === 'responseSeconds'; }).map(function (p) {
      return (p.name === 'sampleSeconds' ? '采样 ' : '响应 ') + p.default + (p.unit ? ' ' + p.unit : '');
    }).join(' · ');
    function cell(k, v, mono) {
      return '<div class="spec-cell"><span class="spec-k">' + esc(k) + '</span><span class="spec-v' + (mono ? ' mono' : '') + '">' + v + '</span></div>';
    }
    return '<div class="spec-strip" role="group" aria-label="设备规格摘要">' +
      cell('类别', esc(m.category)) +
      cell('量程', range ? esc(range) : '<span class="muted">—</span>', true) +
      cell('分辨率', esc(resText(m)), true) +
      cell('通信接口', (holding.length + coil.length) ? 'Modbus TCP · MQTT' : '控制台 · MQTT') +
      cell('故障注入', faultable ? '断线 / 卡滞 / 漂移 / 噪声' : '<span class="muted">不支持</span>') +
      (env ? cell('采样 · 响应', esc(env), true) : '') +
    '</div>';
  }

  function tagsTable(meta) {
    return '<div class="table-wrap"><table class="data"><thead><tr>' +
      '<th>点位</th><th>数据类型</th><th>单位 / 倍率</th><th>读写</th><th>语义</th><th>默认绑定</th><th>说明</th>' +
      '</tr></thead><tbody>' + meta.tags.map(function (t) {
        return '<tr>' +
          '<td><b>' + esc(t.displayName) + '</b>' + (t.optional ? ' <span class="badge muted">可选</span>' : '') + '<div class="sub mono">' + esc(t.name) + '</div></td>' +
          '<td class="mono">' + esc(t.dataType) + '</td>' +
          '<td class="mono">' + (t.unit ? esc(t.unit) : '—') + (t.scale !== 1 ? ' <span class="sub">×' + t.scale + '</span>' : '') + '</td>' +
          '<td>' + accessText(t) + '</td>' +
          '<td>' + esc(vs.semName(t.semantic)) + '</td>' +
          '<td>' + bindText(t) + '</td>' +
          '<td class="sub">' + esc(t.desc || '') + '</td>' +
        '</tr>';
      }).join('') + '</tbody></table></div>';
  }

  function paramsTable(meta) {
    if (!meta.params || !meta.params.length) return '<div class="hint pad">该类型没有可调参数。</div>';
    return '<div class="table-wrap"><table class="data"><thead><tr>' +
      '<th>参数</th><th>默认值</th><th>范围 / 选项</th><th>说明</th>' +
      '</tr></thead><tbody>' + meta.params.map(function (p) {
        var range;
        if (p.kind === 'enum') range = '<span class="mono">' + p.options.map(esc).join(' / ') + '</span>';
        else if (p.min != null && p.max != null) range = '<span class="mono">' + p.min + ' – ' + p.max + (p.unit ? ' ' + esc(p.unit) : '') + '</span>';
        else range = '<span class="muted">—</span>';
        return '<tr>' +
          '<td><b>' + esc(p.displayName) + '</b><div class="sub mono">' + esc(p.name) + '</div></td>' +
          '<td class="mono">' + esc(p.default) + (p.unit ? ' ' + esc(p.unit) : '') + '</td>' +
          '<td>' + range + '</td>' +
          '<td class="sub">' + esc(p.desc || '') + '</td>' +
        '</tr>';
      }).join('') + '</tbody></table></div>';
  }

  function portsHtml(meta) {
    if (!meta.ports || !meta.ports.length) return '<div class="hint">没有声明物理端口。</div>';
    var seen = {}, out = [];
    meta.ports.forEach(function (p, i) {
      var k = p.dir + '|' + p.name + '|' + p.label + '|' + p.kind + '|' + i;
      if (seen[k]) return;
      seen[k] = true;
      out.push('<span class="chip">' + esc(p.label) + ' <b class="mono">' + esc(p.name) + '</b> <em>' + (p.dir === 'In' ? '输入' : '输出') + ' · ' + (p.kind === 'Digital' ? '数字' : '模拟') + '</em></span>');
    });
    return '<div class="chips">' + out.join('') + '</div>';
  }

  SY.views.catalog = function (host, params, query) {
    var metaOrder = D.TYPE_ORDER.filter(function (t) { return D.DEVICE_TYPES[t]; });
    var st = { cat: 'all', q: '', sel: (query && query.type && D.DEVICE_TYPES[query.type]) ? query.type : 'TempHumiditySensor' };
    if (!D.DEVICE_TYPES[st.sel]) st.sel = metaOrder[0];

    function listTypes() {
      var q = st.q.trim().toLowerCase();
      return metaOrder.filter(function (t) {
        var m = D.DEVICE_TYPES[t];
        if (st.cat !== 'all' && m.category !== st.cat) return false;
        if (q) {
          var hay = [m.displayName, m.type, m.model, m.vendor, m.desc, m.category].join(' ').toLowerCase();
          if (hay.indexOf(q) < 0) return false;
        }
        return true;
      });
    }

    function listHtml() {
      var list = listTypes();
      if (!list.length) return '<div class="empty sm"><div class="empty-title">没有匹配的设备类型</div><div class="empty-sub">换一个分类或关键词。</div></div>';
      return list.map(function (t) {
        var m = D.DEVICE_TYPES[t];
        var addr = m.bindings && (m.bindings.holding.length + m.bindings.coil.length) ? '可寻址' : '不寻址';
        return '<button type="button" class="cat-item' + (t === st.sel ? ' active' : '') + '" data-ct="' + esc(t) + '">' +
          '<span class="comp-ico">' + ui.deviceIcon(m.icon) + '</span>' +
          '<span class="cat-item-main"><b>' + esc(m.displayName) + '</b><span class="sub mono">' + esc(m.model) + ' · ' + esc(m.type) + '</span></span>' +
          '<span class="cat-item-meta"><span class="badge ' + (m.category === '传感器' ? 'signal' : m.category === '执行器' ? 'violet' : 'muted') + '">' + esc(m.category) + '</span><span class="sub">' + addr + '</span></span>' +
        '</button>';
      }).join('');
    }

    function detailHtml() {
      var t = st.sel;
      var m = D.DEVICE_TYPES[t];
      if (!m) return '<div class="empty"><div class="empty-title">请选择左侧的设备类型</div></div>';
      var holding = (m.bindings && m.bindings.holding) || [];
      var coil = (m.bindings && m.bindings.coil) || [];
      var tagNames = {};
      m.tags.forEach(function (x) { tagNames[x.name] = x; });
      var bindChips = holding.map(function (b) {
        var tg = tagNames[b.tag] || {};
        return '<span class="chip">' + esc(tg.displayName || b.tag) + ' <b class="mono">4x · ' + b.width + ' 字</b></span>';
      }).concat(coil.map(function (b) {
        var tg = tagNames[b.tag] || {};
        return '<span class="chip">' + esc(tg.displayName || b.tag) + ' <b class="mono">0x · ' + b.width + ' 位</b></span>';
      })).join('');
      var faultable = m.tags.some(function (x) { return x.bind && x.semantic === 'Measurement'; });

      return '<div class="od-stack" style="--od-gap:16px">' +
        '<div class="cat-head">' +
          '<span class="comp-ico lg">' + ui.deviceIcon(m.icon) + '</span>' +
          '<div class="cat-head-main"><div class="badges"><span class="badge ' + (m.category === '传感器' ? 'signal' : m.category === '执行器' ? 'violet' : 'muted') + '">' + esc(m.category) + '</span>' +
            (m.addressable === false ? '<span class="badge muted">仅控制台 / MQTT</span>' : '<span class="badge ok">可寻址</span>') +
            (faultable ? '<span class="badge warn">可注入故障</span>' : '') + '</div>' +
            '<h3 class="cat-title">' + esc(m.displayName) + '</h3>' +
            '<div class="meta-line sub mono">型号 ' + esc(m.model) + ' · 厂商 ' + esc(m.vendor) + ' · 类型键 ' + esc(m.type) + '</div></div>' +
        '</div>' +
        '<p class="cat-desc">' + esc(m.desc) + '</p>' +
        specStrip(m) +
        '<div class="callout info">' + ((holding.length + coil.length)
          ? '<b>默认占位：</b>' + headingFix(holding, coil) + '<div class="chips" style="margin-top:8px">' + bindChips + '</div>'
          : '<b>默认占位：</b>该类型没有默认寄存器绑定，点位仅存在于控制台与 MQTT 遥测。') +
          (faultable ? ' 只有语义为「测量」的可寻址点位可以承载故障（断线 / 卡滞 / 漂移 / 噪声）。' : '') + '</div>' +
        '<section class="panel"><div class="panel-head"><h3 class="panel-title">点位表</h3><span class="sub">' + m.tags.length + ' 个点位</span></div>' +
          '<div class="panel-body flush">' + tagsTable(m) + '</div></section>' +
        '<section class="panel"><div class="panel-head"><h3 class="panel-title">类型参数</h3><span class="sub">' + (m.params || []).length + ' 项</span></div>' +
          '<div class="panel-body flush">' + paramsTable(m) + '</div></section>' +
        '<section class="panel"><div class="panel-head"><h3 class="panel-title">物理端口</h3><span class="sub">过程耦合</span></div>' +
          '<div class="panel-body">' + portsHtml(m) + '</div></section>' +
      '</div>';
    }

    function headingFix(holding, coil) {
      var parts = [];
      if (holding.length) parts.push('保持寄存器 ' + holding.length + ' 个');
      if (coil.length) parts.push('线圈 ' + coil.length + ' 个');
      return '默认绑定 ' + parts.join('、') + '（开实例时由设备组自动分配绝对地址）。';
    }

    function renderList() {
      var box = host.querySelector('#catList');
      if (box) box.innerHTML = listHtml();
      var c = host.querySelector('#catCount');
      if (c) c.textContent = listTypes().length + ' / ' + metaOrder.length + ' 个类型';
      bindList();
    }

    function renderDetail() {
      var box = host.querySelector('#catDetail');
      if (box) box.innerHTML = detailHtml();
    }

    function bindList() {
      Array.prototype.forEach.call(host.querySelectorAll('[data-ct]'), function (b) {
        b.addEventListener('click', function () {
          st.sel = b.getAttribute('data-ct');
          Array.prototype.forEach.call(host.querySelectorAll('[data-ct]'), function (x) {
            x.classList.toggle('active', x.getAttribute('data-ct') === st.sel);
          });
          renderDetail();
          var d = host.querySelector('#catDetail');
          if (d && d.scrollIntoView) { try { d.scrollIntoView({ block: 'nearest', behavior: 'smooth' }); } catch (e) {} }
        });
      });
    }

    host.innerHTML =
      '<div class="page">' +
        '<div class="page-head"><div><h2 class="page-title">设备目录</h2>' +
          '<p class="page-sub">平台内置的全部设备类型：过程底座、传感器与执行器。点表、数据类型、倍率与可调参数都在这里，供写采集程序与核对点位时查阅。</p></div>' +
          '<div class="page-actions"><a class="btn ghost" href="#/scenes/new">' + ui.icon('plus') + '<span>用这些设备新建场景</span></a></div></div>' +
        '<div class="callout info"><b>读表提示：</b>显示地址 = 区基址 + 站号 × 100 + 偏移（如站号 1 的保持寄存器偏移 0 显示为 40101）。站号只在运行实例的「连接指南」里给出，不同实例的站号与绝对地址互不相干。UInt32 占两个寄存器，字序固定 ABCD（高字在前）。</div>' +
        '<div class="catalog-layout">' +
          '<section class="panel catalog-side"><div class="panel-head"><h3 class="panel-title">设备类型</h3><span class="sub" id="catCount"></span></div>' +
            '<div class="panel-body"><div class="chips" id="catChips">' +
              CATS.map(function (c, i) {
                var n = c.key === 'all' ? metaOrder.length : metaOrder.filter(function (t) { return D.DEVICE_TYPES[t].category === c.key; }).length;
                return '<button type="button" class="chip-btn' + (i === 0 ? ' active' : '') + '" data-cc="' + esc(c.key) + '">' + esc(c.label) + ' <b class="mono">' + n + '</b></button>';
              }).join('') +
            '</div>' +
            '<div class="search-box">' + ui.icon('search') + '<input class="input" id="catSearch" type="search" placeholder="搜索名称、型号或用途"></div></div>' +
            '<div class="cat-list" id="catList">' + listHtml() + '</div>' +
          '</section>' +
          '<section class="panel catalog-main"><div class="panel-body" id="catDetail">' + detailHtml() + '</div></section>' +
        '</div>' +
      '</div>';

    renderList();
    bindList();
    var search = host.querySelector('#catSearch');
    if (search) search.addEventListener('input', function () { st.q = search.value; renderList(); });
    Array.prototype.forEach.call(host.querySelectorAll('[data-cc]'), function (b) {
      b.addEventListener('click', function () {
        st.cat = b.getAttribute('data-cc');
        Array.prototype.forEach.call(host.querySelectorAll('[data-cc]'), function (x) { x.classList.toggle('active', x.getAttribute('data-cc') === st.cat); });
        renderList();
      });
    });
    return { title: '设备目录' };
  };
})();
