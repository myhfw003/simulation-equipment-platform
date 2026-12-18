(function () {
  'use strict';
  var SY = (window.SY = window.SY || {});

  var PALETTE = ['#3cc7c1', '#e3a33f', '#8f95f5', '#5aa6f0', '#58c27a', '#e2685f', '#93a3b8', '#d77fb2'];

  function fmtTick(v) {
    var a = Math.abs(v);
    if (a >= 10000) return Math.round(v / 1000) + 'k';
    if (a >= 100) return String(Math.round(v));
    if (a >= 10) return String(Math.round(v * 10) / 10);
    return String(Math.round(v * 100) / 100);
  }

  function extent(series) {
    var lo = Infinity, hi = -Infinity, n = 0;
    series.forEach(function (s) {
      for (var i = 0; i < s.values.length; i++) {
        var v = s.values[i];
        if (v != null && isFinite(v)) { if (v < lo) lo = v; if (v > hi) hi = v; n++; }
      }
    });
    if (!n) return null;
    if (hi === lo) { hi += 1; lo -= 1; }
    var pad = (hi - lo) * 0.08;
    return [lo - pad, hi + pad];
  }

  /* ------------------------------------------------------------------ */
  /* Line chart: shared x array (times) + series aligned by index        */
  /* ------------------------------------------------------------------ */
  function line(container, opts) {
    opts = opts || {};
    var chart = { times: [], series: [], opts: opts, layout: null, W: 0, H: 0 };

    var svgWrap = document.createElement('div');
    svgWrap.className = 'chart-svg';
    var cross = document.createElement('div');
    cross.className = 'chart-cross';
    cross.style.display = 'none';
    var tip = document.createElement('div');
    tip.className = 'chart-tip';
    tip.style.display = 'none';
    container.classList.add('chart');
    container.appendChild(svgWrap);
    container.appendChild(cross);
    container.appendChild(tip);

    chart.set = function (times, series) {
      chart.times = times || [];
      chart.series = series || [];
      chart.draw();
    };

    chart.draw = function () {
      var W = container.clientWidth || 640;
      var H = typeof opts.height === 'function' ? opts.height() : (opts.height || 260);
      if (W < 40) return;
      chart.W = W; chart.H = H;
      var times = chart.times, list = chart.series;
      var hasData = times.length > 0 && list.some(function (s) { return s.values.some(function (v) { return v != null && isFinite(v); }); });
      if (!hasData) {
        svgWrap.innerHTML = '<div class="chart-empty" style="height:' + H + 'px">暂无数据 · 实例运行时每秒记录一次，保留最近 ' + SY.data.CONFIG.windowSeconds + ' 秒</div>';
        chart.layout = null;
        tip.style.display = 'none'; cross.style.display = 'none';
        return;
      }
      var left = list.filter(function (s) { return s.axis !== 'right'; });
      var right = list.filter(function (s) { return s.axis === 'right'; });
      var lr = extent(left), rr = right.length ? extent(right) : null;
      if (!lr && rr) { lr = rr; rr = null; right.forEach(function (s) { s.axis = 'left'; }); left = list; right = []; }
      var ml = 50, mr = rr ? 52 : 16, mt = 12, mb = 26;
      var x0 = ml, x1 = W - mr, y0 = mt, y1 = H - mb;
      var plotW = Math.max(10, x1 - x0), plotH = Math.max(10, y1 - y0);
      var tMin = times[0], tMax = times[times.length - 1];
      if (tMax === tMin) { tMax = tMin + 1; }
      var xOf = function (t) { return x0 + (t - tMin) / (tMax - tMin) * plotW; };
      var yOf = function (v, r) { return y1 - (v - r[0]) / (r[1] - r[0]) * plotH; };

      var parts = [];
      parts.push('<svg width="' + W + '" height="' + H + '" viewBox="0 0 ' + W + ' ' + H + '" role="img" aria-label="趋势曲线">');
      // horizontal grid + left ticks
      var ticks = 4, i, k;
      for (i = 0; i <= ticks; i++) {
        var gy = y0 + plotH * i / ticks;
        parts.push('<line x1="' + x0 + '" y1="' + gy + '" x2="' + x1 + '" y2="' + gy + '" class="c-grid"/>');
        if (lr) {
          var lv = lr[1] - (lr[1] - lr[0]) * i / ticks;
          parts.push('<text x="' + (x0 - 7) + '" y="' + (gy + 3.5) + '" text-anchor="end" class="c-tick">' + fmtTick(lv) + '</text>');
        }
        if (rr) {
          var rv = rr[1] - (rr[1] - rr[0]) * i / ticks;
          parts.push('<text x="' + (x1 + 7) + '" y="' + (gy + 3.5) + '" text-anchor="start" class="c-tick">' + fmtTick(rv) + '</text>');
        }
      }
      // axis unit captions
      if (lr) {
        var lu = (left[0] && left[0].unit) || '';
        var sameR = rr && right[0] && left[0] && right[0].unit === left[0].unit;
        parts.push('<text x="' + (x0 - 7) + '" y="' + (y0 - 2) + '" text-anchor="end" class="c-unit">' + esc(lu) + '</text>');
        if (rr && !sameR) parts.push('<text x="' + (x1 + 7) + '" y="' + (y0 - 2) + '" text-anchor="start" class="c-unit">' + esc((right[0] && right[0].unit) || '') + '</text>');
      }
      // x ticks
      var xt = Math.min(5, Math.max(2, Math.floor(plotW / 110)));
      for (i = 0; i <= xt; i++) {
        var tv = tMin + (tMax - tMin) * i / xt;
        var gx = xOf(tv);
        parts.push('<line x1="' + gx + '" y1="' + y1 + '" x2="' + gx + '" y2="' + (y1 + 4) + '" class="c-axis"/>');
        var lab = opts.clockOf ? opts.clockOf(Math.round(tv)) : String(Math.round(tv));
        var anchor = i === 0 ? 'start' : i === xt ? 'end' : 'middle';
        parts.push('<text x="' + gx + '" y="' + (H - 7) + '" text-anchor="' + anchor + '" class="c-tick">' + esc(lab) + '</text>');
      }
      parts.push('<line x1="' + x0 + '" y1="' + y1 + '" x2="' + x1 + '" y2="' + y1 + '" class="c-axis"/>');

      // series paths
      list.forEach(function (s) {
        var r = s.axis === 'right' && rr ? rr : lr;
        if (!r) return;
        var d = '', pen = false;
        for (k = 0; k < times.length; k++) {
          var v = s.values[k];
          if (v == null || !isFinite(v)) { pen = false; continue; }
          var px = xOf(times[k]), py = yOf(v, r);
          d += (pen ? 'L' : 'M') + px.toFixed(1) + ' ' + py.toFixed(1);
          pen = true;
        }
        if (d) {
          parts.push('<path d="' + d + '" fill="none" stroke="' + (s.color || PALETTE[0]) + '" stroke-width="' + (s.width || 1.75) + '" stroke-linejoin="round" stroke-linecap="round"' + (s.dash ? ' stroke-dasharray="' + s.dash + '"' : '') + '/>');
        }
        // last point marker
        for (k = times.length - 1; k >= 0; k--) {
          if (s.values[k] != null && isFinite(s.values[k])) {
            parts.push('<circle cx="' + xOf(times[k]).toFixed(1) + '" cy="' + yOf(s.values[k], r).toFixed(1) + '" r="2.6" fill="' + (s.color || PALETTE[0]) + '"/>');
            break;
          }
        }
      });
      parts.push('</svg>');
      svgWrap.innerHTML = parts.join('');

      chart.layout = { x0: x0, x1: x1, y0: y0, y1: y1, tMin: tMin, tMax: tMax, W: W, H: H, left: lr, right: rr };
    };

    chart.move = function (clientX) {
      var L = chart.layout;
      if (!L) return;
      var rect = container.getBoundingClientRect();
      var px = clientX - rect.left;
      if (px < L.x0 - 6 || px > L.x1 + 6) { tip.style.display = 'none'; cross.style.display = 'none'; return; }
      var n = chart.times.length;
      var t = L.tMin + (px - L.x0) / (L.x1 - L.x0) * (L.tMax - L.tMin);
      var idx = 0, best = Infinity;
      for (var i = 0; i < n; i++) {
        var d = Math.abs(chart.times[i] - t);
        if (d < best) { best = d; idx = i; }
      }
      var cx = L.x0 + (chart.times[idx] - L.tMin) / (L.tMax - L.tMin) * (L.x1 - L.x0);
      cross.style.display = 'block';
      cross.style.left = cx + 'px';
      cross.style.top = L.y0 + 'px';
      cross.style.height = (L.y1 - L.y0) + 'px';
      var rows = chart.series.map(function (s) {
        var v = s.values[idx];
        var txt = (v == null || !isFinite(v)) ? '—' : (Math.abs(v) >= 100 ? (Math.round(v * 10) / 10) : (Math.round(v * 100) / 100));
        return '<div class="tip-row"><i style="background:' + (s.color || PALETTE[0]) + '"></i><span>' + esc(s.label) + '</span><b class="mono">' + txt + ' ' + esc(s.unit || '') + '</b></div>';
      }).join('');
      tip.innerHTML = '<div class="tip-time mono">仿真 ' + (opts.clockOf ? opts.clockOf(Math.round(chart.times[idx])) : chart.times[idx]) + '</div>' + rows;
      tip.style.display = 'block';
      var tw = tip.offsetWidth || 190;
      var leftPx = cx + 14;
      if (leftPx + tw > L.W - 4) leftPx = cx - tw - 14;
      tip.style.left = Math.max(4, leftPx) + 'px';
      tip.style.top = (L.y0 + 6) + 'px';
    };
    container.addEventListener('mousemove', function (ev) { chart.move(ev.clientX); });
    container.addEventListener('mouseleave', function () { tip.style.display = 'none'; cross.style.display = 'none'; });

    chart.destroy = function () { container.innerHTML = ''; };
    return chart;
  }

  function esc(s) {
    return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
  }

  /* ------------------------------------------------------------------ */
  /* Sparkline (inline SVG string)                                       */
  /* ------------------------------------------------------------------ */
  function spark(values, o) {
    o = o || {};
    var w = o.w || 88, h = o.h || 22, pad = 2.5;
    if (!values || values.length < 2) return '<span class="spark-empty">—</span>';
    var lo = Infinity, hi = -Infinity, n = 0, i;
    for (i = 0; i < values.length; i++) {
      var v = values[i];
      if (v != null && isFinite(v)) { if (v < lo) lo = v; if (v > hi) hi = v; n++; }
    }
    if (n < 2) return '<span class="spark-empty">—</span>';
    if (hi === lo) { hi += 1; lo -= 1; }
    var pts = [], last = null;
    for (i = 0; i < values.length; i++) {
      var vv = values[i];
      if (vv == null || !isFinite(vv)) continue;
      var x = pad + (i / (values.length - 1)) * (w - pad * 2);
      var y = h - pad - ((vv - lo) / (hi - lo)) * (h - pad * 2);
      pts.push(x.toFixed(1) + ',' + y.toFixed(1));
      last = [x, y];
    }
    var color = o.color || 'currentColor';
    return '<svg class="spark" width="' + w + '" height="' + h + '" viewBox="0 0 ' + w + ' ' + h + '" aria-hidden="true">' +
      '<polyline points="' + pts.join(' ') + '" fill="none" stroke="' + color + '" stroke-width="1.5" stroke-linejoin="round" stroke-linecap="round"/>' +
      (last ? '<circle cx="' + last[0].toFixed(1) + '" cy="' + last[1].toFixed(1) + '" r="1.8" fill="' + color + '"/>' : '') +
      '</svg>';
  }

  SY.charts = { PALETTE: PALETTE, line: line, spark: spark };
})();
