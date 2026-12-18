(function () {
  'use strict';
  var SY = window.SY, U = SY.util, D = SY.data, S = SY.store, esc = U.esc;
  var ui = SY.ui;

  SY.views.login = function (host) {
    var demos = S.state.accounts.filter(function (a) { return a.status === 'active'; }).slice(0, 6);
    host.innerHTML =
      '<div class="login-screen">' +
        '<div class="login-card">' +
          '<div class="login-brand">' +
            '<span class="brand-mark lg">' + ui.icon('layers') + '</span>' +
            '<div><div class="brand-name">SimYard</div><div class="brand-sub">传感器虚拟仿真平台</div></div>' +
          '</div>' +
          '<p class="login-tag">在浏览器里搭建仿真场景、开出虚拟设备实例，实时查看传感器读数与设备状态；用你自己的程序通过 Modbus TCP / MQTT 连上来采集与控制。</p>' +
          '<form id="loginForm" class="login-form od-stack" autocomplete="off" novalidate>' +
            '<label class="field"><span class="label">用户名</span>' +
              '<input class="input" id="lgUser" name="username" type="text" placeholder="例如 stu_lin" autocapitalize="off" spellcheck="false"></label>' +
            '<label class="field"><span class="label">密码</span>' +
              '<input class="input" id="lgPass" name="password" type="password" placeholder="请输入密码"></label>' +
            '<div class="err-text" id="lgErr" role="alert" hidden></div>' +
            '<button class="btn primary lg wide" type="submit">登录控制台</button>' +
          '</form>' +
          '<div class="demo-accounts">' +
            '<div class="demo-title">演示账号 · 点击填入</div>' +
            '<div class="demo-list">' +
              demos.map(function (a) {
                return '<button type="button" class="demo-account" data-u="' + esc(a.username) + '" data-p="' + esc(a.password) + '">' +
                  '<span class="avatar sm">' + esc(a.displayName.slice(0, 1)) + '</span>' +
                  '<span class="demo-meta"><b>' + esc(a.displayName) + '</b><span>' + esc(D.ROLE_NAMES[a.role]) + ' · ' + esc(a.username) + '</span></span>' +
                '</button>';
              }).join('') +
            '</div>' +
          '</div>' +
          '<div class="login-foot">账号由管理员统一导入，不提供注册入口 · 账号问题请联系管理员</div>' +
        '</div>' +
        '<div class="login-side" aria-hidden="true">' +
          '<div class="side-grid"></div>' +
          '<div class="side-copy">' +
            '<div class="side-kicker mono">PROCESS SIMULATION · MODBUS TCP · MQTT</div>' +
            '<div class="side-title">建场景，开实例，<br>用自己的程序连上来。</div>' +
            '<div class="side-rows">' +
              '<div><b class="mono">0.1 s</b><span>过程模型步长 · 按整秒推进</span></div>' +
              '<div><b class="mono">1502–1699</b><span>每个实例独占一个 Modbus 端口</span></div>' +
              '<div><b class="mono">1 s</b><span>遥测周期 · 变化触发</span></div>' +
            '</div>' +
          '</div>' +
        '</div>' +
      '</div>';

    var form = host.querySelector('#loginForm');
    var user = host.querySelector('#lgUser');
    var pass = host.querySelector('#lgPass');
    var err = host.querySelector('#lgErr');
    function showErr(msg) { err.textContent = msg; err.hidden = !msg; }
    Array.prototype.forEach.call(host.querySelectorAll('.demo-account'), function (b) {
      b.addEventListener('click', function () {
        user.value = b.getAttribute('data-u');
        pass.value = b.getAttribute('data-p');
        showErr('');
        pass.focus();
      });
    });
    form.addEventListener('submit', function (e) {
      e.preventDefault();
      showErr('');
      var r = S.login(user.value, pass.value);
      if (!r.ok) { showErr(r.error || '登录失败'); pass.select(); }
    });
    return {};
  };
})();
