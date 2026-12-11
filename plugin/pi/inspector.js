'use strict';
(() => {
  const $ = id => document.getElementById(id);
  const text = (id, value) => { $(id).textContent = value; };
  const opt = (value, label) => new Option(label, value);
  const object = x => x !== null && typeof x === 'object' && !Array.isArray(x);
  const actionNames = { 'com.local.voicemeeter.gain': '调节增益', 'com.local.voicemeeter.mute': '切换静音', 'com.local.voicemeeter.device': '切换设备' };
  // [all strips, all buses, physical strips, physical buses]. Device slots ≠ buses.
  const profiles = { basic: [3, 2, 2, 1], banana: [5, 5, 3, 3], potato: [8, 8, 5, 5] };
  const virtualInputs = ['VAIO', 'AUX', 'VAIO 3'];
  let socket, uuid, context, action, kind, settings = {}, edition = 'basic', detected = null;
  let choices = [], waitingChannel = '', statusTimer, devicesTimer, manualEdition = false;
  const channel = () => typeof settings.channel === 'string' ? settings.channel : 'strip:0';
  const devices = () => Array.isArray(settings.devices) ? settings.devices : [];
  const counts = () => detected ? detected.counts : profiles[edition];
  const live = () => socket && socket.readyState === WebSocket.OPEN;

  function send(event, payload) {
    if (!live()) return false;
    const frame = { event, context };
    if (event === 'sendToPlugin') frame.action = action;
    if (payload !== undefined) frame.payload = payload;
    socket.send(JSON.stringify(frame));
    return true;
  }
  // A pre-unit action may contain just the old dial setting. Never reinterpret its numbers as percentages.
  const gainUnits = {
    percent: { key: 'gainPercent', dialKey: 'dialStepPercent', fixed: [0, 100], step: [-100, 100], dialMax: 100, fixedSuffix: '%', stepSuffix: '个百分点' },
    db: { key: 'gainDb', dialKey: 'dialStepDb', fixed: [-60, 12], step: [-72, 72], dialMax: 12, fixedSuffix: 'dB', stepSuffix: 'dB' }
  };
  function gainUnit(s) {
    if (s.gainUnit === 'percent' || s.gainUnit === 'db') return s.gainUnit;
    return 'gainDb' in s || 'dialStepDb' in s ? 'db' : 'percent';
  }
  const isBus = value => /^bus:\d+$/.test(value);
  const needsReview = () => !!settings.channelEdition && settings.channelEdition !== edition;
  function save(changes, confirmChannel = false) {
    if (!confirmChannel && (needsReview() || $('channel').selectedOptions[0]?.disabled)) { text('notice', '未保存。请先重新选择或确认此版本的目标通道。'); render(); return false; }
    const next = { ...settings, channel: channel(), ...changes, channelEdition: edition };
    if (kind === 'gain') {
      if (next.gainMode === undefined) next.gainMode = 'step';
      next.gainUnit = gainUnit(next);
      const spec = gainUnits[next.gainUnit];
      if (next[spec.key] === undefined) next[spec.key] = Math.max(-3, spec[next.gainMode === 'set' ? 'fixed' : 'step'][0]);
      if (next[spec.dialKey] === undefined) next[spec.dialKey] = 1;
      if (!isBus(next.channel) || next.channel !== channel() || (confirmChannel && needsReview())) delete next.bindSystemVolume;
    }
    if (!send('setSettings', next)) return false;
    settings = next;
    text('notice', '');
    return true;
  }
  function inferEdition() {
    if (Object.prototype.hasOwnProperty.call(profiles, settings.channelEdition)) return settings.channelEdition;
    // Avoid mislabelling a saved high index as a Basic channel while offline.
    const match = /^(strip|bus):(\d+)$/.exec(channel());
    return Object.keys(profiles).find(key => !match || Number(match[2]) < profiles[key][(kind === 'device' ? 2 : 0) + Number(match[1] === 'bus')]) || 'potato';
  }
  function renderChannels() {
    const [ns, nb, hs, hb] = counts();
    const select = $('channel');
    select.replaceChildren();
    for (const [prefix, max, hard] of [['strip', ns, hs], ['bus', nb, hb]]) {
      const group = document.createElement('optgroup');
      group.label = prefix === 'strip' ? '输入通道 · Strip' : '输出总线 · Bus';
      for (let i = 0; i < (kind === 'device' ? hard : max); i++) {
        const name = prefix === 'strip' ? (i < hard ? `硬件输入 ${i+1}` : `虚拟输入 ${virtualInputs[i-hard] || i-hard+1}`) : (i < hard ? `硬件输出 A${i+1}` : `虚拟输出 B${i-hard+1}`);
        group.append(opt(`${prefix}:${i}`, `${name}　·　${prefix}:${i}`));
      }
      select.append(group);
    }
    select.value = channel();
    const valid = select.selectedIndex >= 0;
    if (!valid) { const other = opt(channel(), `当前配置不适用：${channel()}`); other.disabled = true; select.append(other); select.value = channel(); }
    text('channelNote', !valid ? '已保留原配置，请选择此版本支持的通道。' : kind === 'device' ? '只列出可绑定设备的硬件输入和输出。' : 'Strip 为输入，Bus 为输出；通道索引从 0 开始。');
    $('review').hidden = !needsReview();
    if (needsReview()) {
      const previous = String(settings.channelEdition);
      text('reviewNote', `原配置 ${previous} / ${channel()}，当前版本 ${edition}。相同索引的含义可能不同，请重新选择通道，或确认当前映射。`);
      $('confirmChannel').disabled = !valid;
    }
    $('refresh').disabled = !valid;
    $('manual').disabled = !valid;
    const selected = $('driver').value;
    const drivers = ['wdm', 'mme', 'ks'];
    if (channel() === 'bus:0') drivers.push('asio');
    $('driver').replaceChildren(...drivers.map(d => opt(d, d.toUpperCase())));
    if (drivers.includes(selected)) $('driver').value = selected;
  }
  function renderGain() {
    const unit = gainUnit(settings), spec = gainUnits[unit], fixed = settings.gainMode === 'set';
    const [min, max] = fixed ? spec.fixed : spec.step;
    const suffix = fixed ? spec.fixedSuffix : spec.stepSuffix;
    $('gainUnit').value = unit;
    $('mode').value = fixed ? 'set' : 'step';
    $('gainValue').min = min; $('gainValue').max = max; $('gainValue').value = settings[spec.key] ?? Math.max(min, -3);
    $('dialStep').max = spec.dialMax; $('dialStep').value = settings[spec.dialKey] ?? 1;
    text('gainLabel', fixed ? '按键固定值' : '按键步进');
    text('gainSuffix', suffix); text('dialSuffix', spec.stepSuffix);
    const rangeHint = fixed ? `每次按键设为指定值，范围 ${min} 至 ${max} ${suffix}。` : `每次按键在当前值上增减，范围 ${min} 至 +${max} ${suffix}。`;
    text('gainHint', rangeHint + (unit === 'percent' ? ' 0% = −60 dB，50% = −24 dB，100% = +12 dB。' : '')
      + ' 调到下限自动静音，调高音量自动解除静音。');
    text('dialHint', `右转增大，左转减小；每格 0.1 至 ${spec.dialMax} ${spec.stepSuffix}，默认 1 ${spec.stepSuffix}。`);
    const canBind = isBus(channel()) && !$('channel').selectedOptions[0]?.disabled;
    $('binding').hidden = !canBind;
    $('bindSystemVolume').disabled = !canBind || needsReview();
    $('bindSystemVolume').checked = canBind && settings.bindSystemVolume === true;
  }
  function renderQueue() {
    const list = $('queue');
    list.replaceChildren();
    const rows = devices();
    if (!rows.length) { const li = document.createElement('li'); li.className = 'empty'; li.textContent = '列表为空。请先添加一个设备。'; list.append(li); }
    rows.forEach((d, i) => {
      const row = document.createElement('li'), label = document.createElement('span');
      label.textContent = `${i+1}. ${String(d?.driver || '?').toUpperCase()} · ${d?.name || '未命名设备'}`;
      row.append(label);
      for (const [caption, tip, delta] of [['↑', '上移', -1], ['↓', '下移', 1], ['×', '移除', 0]]) {
        const btn = document.createElement('button'); btn.type = 'button'; btn.textContent = caption; btn.title = `${tip}第 ${i+1} 个设备`; btn.setAttribute('aria-label', btn.title);
        btn.disabled = (delta && (i+delta < 0 || i+delta >= rows.length)) || false;
        btn.onclick = () => { const next = [...devices()]; if (delta) [next[i], next[i+delta]] = [next[i+delta], next[i]]; else next.splice(i, 1); if (save({ devices: next })) renderQueue(); };
        row.append(btn);
      }
      list.append(row);
    });
  }
  function render() {
    $('edition').value = edition;
    $('edition').disabled = !!detected;
    renderChannels();
    if (kind === 'gain') renderGain();
    if (kind === 'device') renderQueue();
  }
  function clearChoices(message) {
    clearTimeout(devicesTimer); waitingChannel = ''; choices = [];
    $('available').replaceChildren(opt('', '暂无可选设备')); $('available').disabled = true; $('add').disabled = true;
    text('deviceStatus', message);
  }
  function requestDevices() {
    clearChoices('正在读取设备…');
    if ($('refresh').disabled) { clearChoices('请先选择有效通道。'); return; }
    waitingChannel = channel();
    if (!send('sendToPlugin', { request: 'devices', channel: waitingChannel })) { clearChoices('未连接宿主。'); return; }
    devicesTimer = setTimeout(() => { text('deviceStatus', '尚未收到设备列表。请检查 Voicemeeter，然后刷新，或手动添加。'); }, 5000);
  }
  function requestStatus() {
    manualEdition = false; clearTimeout(statusTimer);
    text('status', '正在检测 Voicemeeter…');
    send('sendToPlugin', { request: 'status' });
    statusTimer = setTimeout(() => { detected = null; render(); text('status', '检测超时，可手选版本或再次检测。'); }, 5000);
  }
  function applyStatus(p) {
    // Process-wide input diagnostics are independent of mixer availability and edition selection.
    if (typeof p.dialStats === 'string') text('dialStats', `旋钮统计（本进程累计，点「检测」刷新）：${p.dialStats}`);
    if (manualEdition) return;
    clearTimeout(statusTimer);
    if (p.error) { detected = null; render(); text('status', `未检测到混音器，可手选版本。${p.error}`); return; }
    const raw = String(p.edition ?? '').toLowerCase();
    const c = [p.stripCount, p.busCount, p.hardwareInCount, p.hardwareOutCount];
    const fallback = Object.keys(profiles).find(k => profiles[k].every((n, i) => n === c[i]));
    const key = /potato/.test(raw) || raw === '3' ? 'potato' : /banana/.test(raw) || raw === '2' ? 'banana' : /basic|standard|voicemeeter/.test(raw) || raw === '1' ? 'basic' : fallback;
    const valid = c.every(n => Number.isInteger(n) && n > 0 && n <= 32) && c[0] >= c[2] && c[1] >= c[3];
    if (!key) { detected = null; render(); text('status', '无法识别版本，可手动选择。'); return; }
    edition = key; detected = { counts: valid ? c : profiles[key] }; render();
    text('status', `已检测：${$('edition').selectedOptions[0].textContent}。`);
    if (kind === 'device' && !choices.length && !waitingChannel && !$('refresh').disabled) requestDevices();
  }
  function handleMessage(e) {
    let msg; try { msg = JSON.parse(e.data); } catch { return; }
    const sameContext = (a,b) => a === b || (object(a) && object(b) && Object.keys(a).length === Object.keys(b).length && Object.keys(a).every(k => sameContext(a[k], b[k])));
    if (!object(msg) || (msg.context && !sameContext(msg.context, context) && !sameContext(msg.context, uuid)) || (msg.action && msg.action !== action) || !object(msg.payload)) return;
    const p = msg.payload;
    if (msg.event === 'didReceiveSettings' && object(p.settings)) {
      const old = channel(); settings = { ...p.settings }; if (!detected && !manualEdition) edition = inferEdition(); render(); if (kind === 'device' && channel() !== old) requestDevices();
    } else if (msg.event === 'sendToPropertyInspector') {
      if (p.request === 'status') applyStatus(p);
      if (p.request !== 'devices' || kind !== 'device' || !waitingChannel || p.channel !== channel() || p.channel !== waitingChannel) return;
      clearChoices(p.error ? `未能列出设备：${p.error}` : '没有找到可用设备。可刷新或手动添加。');
      if (p.error || !Array.isArray(p.devices)) return;
      choices = p.devices.filter(d => object(d) && typeof d.driver === 'string' && d.driver.trim() && typeof d.name === 'string' && d.name.trim()).map(d => ({ driver: d.driver.toLowerCase(), name: d.name }));
      if (choices.length) {
        $('available').replaceChildren(...choices.map((d,i) => opt(String(i), `${d.driver.toUpperCase()} · ${d.name}`)));
        $('available').disabled = false; $('add').disabled = false; text('deviceStatus', `找到 ${choices.length} 个设备。`);
      }
    }
  }
  function addDevice(d) {
    if (!d || !d.name.trim()) { text('notice', '请填写完整设备名。'); $('name').focus(); return false; }
    if (devices().some(x => String(x?.name || '').trim().toLowerCase() === d.name.trim().toLowerCase())) { text('notice', '此设备名已在列表中。Voicemeeter 按名称识别当前设备，不同驱动也不能重名。'); return false; }
    if (!save({ devices: [...devices(), d] })) return false;
    renderQueue(); return true;
  }
  $('detect').onclick = requestStatus;
  $('edition').onchange = () => { manualEdition = true; clearTimeout(statusTimer); edition = $('edition').value; render(); if (!needsReview() && !$('channel').selectedOptions[0]?.disabled) save({}); text('status', '手动选择；插件执行时会核实实际版本。'); if (kind === 'device') requestDevices(); };
  $('channel').onchange = $('confirmChannel').onclick = () => { save({ channel: $('channel').value }, true); render(); if (kind === 'device') { requestDevices(); if (devices().length) text('notice', '已保留切换列表，请确认这些设备适用于新通道。'); } };
  $('mode').onchange = $('gainUnit').onchange = () => {
    const mode = $('mode').value, unit = $('gainUnit').value, spec = gainUnits[unit];
    const [min, max] = mode === 'set' ? spec.fixed : spec.step;
    // Restore the chosen unit's own value, never convert a legacy dB value into a percentage.
    const previous = Number(settings[spec.key] ?? -3);
    save({ gainMode: mode, gainUnit: unit, [spec.key]: Math.min(max, Math.max(min, Number.isFinite(previous) ? previous : -3)) });
    renderGain();
  };
  function saveGainInput(id, dial) {
    const input = $(id), spec = gainUnits[gainUnit(settings)];
    if (!input.checkValidity() || !Number.isFinite(input.valueAsNumber)) {
      text('notice', `未保存。请输入 ${input.min} 至 ${input.max} ${$(dial ? 'dialSuffix' : 'gainSuffix').textContent} 之间的数值。`); return;
    }
    save({ [dial ? spec.dialKey : spec.key]: input.valueAsNumber });
  }
  $('gainValue').onchange = () => saveGainInput('gainValue', false);
  $('dialStep').onchange = () => saveGainInput('dialStep', true);
  $('bindSystemVolume').onchange = () => { if (!$('bindSystemVolume').disabled) save({ bindSystemVolume: $('bindSystemVolume').checked }); renderGain(); };
  $('refresh').onclick = requestDevices;
  $('add').onclick = () => addDevice(choices[$('available').selectedIndex]);
  $('manual').onclick = () => { if (addDevice({ driver: $('driver').value, name: $('name').value.trim() })) $('name').value = ''; };

  // Both hosts invoke this global after loading the inspector document.
  window.connectElgatoStreamDeckSocket = (port, piUUID, registerEvent, _hostInfo, actionInfo) => {
    if (socket) { socket.onclose = socket.onmessage = socket.onopen = socket.onerror = null; socket.close(); }
    socket = null; clearTimeout(statusTimer); clearChoices('点击刷新以枚举设备。'); detected = null; manualEdition = false; $('panel').disabled = true; text('notice', '');
    text('dialStats', '旋钮统计：等待检测。');
    let info; try { info = typeof actionInfo === 'string' ? JSON.parse(actionInfo) : actionInfo; } catch { /* invalid handshake */ }
    action = info?.action; uuid = piUUID; context = info?.context || piUUID;
    if (!Object.prototype.hasOwnProperty.call(actionNames, action) || !context || !/^\d{1,5}$/.test(String(port)) || Number(port) < 1 || Number(port) > 65535) { text('connection', '无法识别宿主传入的动作或连接参数。'); return; }
    kind = action.split('.').pop(); text('title', actionNames[action]);
    for (const type of ['gain','mute','device']) $(type).hidden = type !== kind;
    settings = object(info.payload?.settings) ? { ...info.payload.settings } : {}; edition = inferEdition(); render();
    const disconnect = () => { clearTimeout(statusTimer); clearChoices('设备枚举不可用。'); $('panel').disabled = true; text('connection', '与宿主的连接已断开。请关闭并重新打开此动作。'); };
    try { socket = new WebSocket(`ws://127.0.0.1:${port}`); } catch { disconnect(); return; }
    socket.onopen = () => {
      socket.send(JSON.stringify({ event: registerEvent, uuid })); $('panel').disabled = false; text('connection', '已连接宿主 · 修改会自动保存');
      send('getSettings'); requestStatus(); if (kind === 'device') requestDevices();
    };
    socket.onmessage = handleMessage; socket.onclose = socket.onerror = disconnect;
  };
})();
