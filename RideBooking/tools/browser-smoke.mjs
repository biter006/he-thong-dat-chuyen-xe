import { spawn } from 'node:child_process';
import { mkdtemp, readFile, rm, mkdir, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';

const chrome = process.env.CHROME_PATH || 'C:/Program Files/Google/Chrome/Application/chrome.exe';
const api = process.env.RIDE_API_URL || 'http://localhost:5050';
const adminEmail = process.env.RIDE_ADMIN_EMAIL || 'admin@ridebooking.local';
const adminPassword = process.env.RIDE_ADMIN_PASSWORD || 'DemoAdmin-Change-Me';
const screenshots = process.argv.includes('--screenshots');
const sessions = [];
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));

async function waitFor(check, description, timeout = 30000) {
  const end = Date.now() + timeout;
  while (Date.now() < end) {
    try { const result = await check(); if (result) return result; } catch {}
    await pause(250);
  }
  throw new Error('Hết thời gian chờ ' + description);
}

async function browser() {
  const profile = await mkdtemp(path.join(os.tmpdir(), 'ridebooking-browser-'));
  const child = spawn(chrome, ['--headless=new', '--disable-gpu', '--no-first-run',
    '--no-default-browser-check', '--disable-background-networking', '--remote-debugging-port=0',
    '--user-data-dir=' + profile, 'about:blank'], { windowsHide: true, stdio: 'ignore' });
  const session = { profile, child };
  sessions.push(session);
  const port = await waitFor(async () => (await readFile(path.join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0], 'Chrome');
  const pages = await (await fetch('http://127.0.0.1:' + port + '/json/list')).json();
  const socket = new WebSocket(pages.find(page => page.type === 'page').webSocketDebuggerUrl);
  session.socket = socket;
  await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
  let next = 0;
  const pending = new Map();
  const errors = [];
  socket.onmessage = event => {
    const message = JSON.parse(event.data);
    if (message.id && pending.has(message.id)) {
      const { resolve, reject } = pending.get(message.id);
      pending.delete(message.id);
      message.error ? reject(new Error(message.error.message)) : resolve(message.result);
    }
    if (message.method === 'Runtime.exceptionThrown')
      errors.push(message.params.exceptionDetails.exception?.description || message.params.exceptionDetails.text);
  };
  const send = (method, params = {}) => new Promise((resolve, reject) => {
    const id = ++next;
    pending.set(id, { resolve, reject });
    socket.send(JSON.stringify({ id, method, params }));
  });
  const evaluate = async expression => {
    const result = await send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
    if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description || result.exceptionDetails.text);
    return result.result.value;
  };
  await send('Runtime.enable');
  await send('Page.enable');
  await send('Emulation.setDeviceMetricsOverride', { width: 1440, height: 1000, deviceScaleFactor: 1, mobile: false });
  return { send, evaluate, errors };
}

async function shot(page, name) {
  if (!screenshots) return;
  const result = await page.send('Page.captureScreenshot', { format: 'png' });
  const dir = new URL('../docs/images/', import.meta.url);
  await mkdir(dir, { recursive: true });
  await writeFile(new URL(name, dir), Buffer.from(result.data, 'base64'));
}

try {
  const passenger = await browser();
  const operations = await browser();
  await passenger.send('Page.navigate', { url: api });
  await operations.send('Page.navigate', { url: api + '/operations.html' });
  await waitFor(() => passenger.evaluate("!!window.rideReady"), 'trang đặt chuyến');
  await waitFor(() => operations.evaluate("!!window.rideReady"), 'trang điều phối');
  await passenger.evaluate("window.rideReady.then(()=>true)");
  await operations.evaluate("window.rideReady.then(()=>true)");
  console.log('PASS tải giao diện');
  const email = 'browser-' + Date.now() + '@example.test';
  await passenger.evaluate("document.querySelector('#passenger-register-tab').click();" +
    "const f=document.querySelector('#passenger-register'); f.elements.name.value='Hành khách trình duyệt';" +
    "f.elements.email.value=" + JSON.stringify(email) + "; f.elements.password.value='Browser-Password-123!'; f.requestSubmit();");
  await operations.evaluate("const f=document.querySelector('#login-form'); f.elements.email.value=" + JSON.stringify(adminEmail) +
    "; f.elements.password.value=" + JSON.stringify(adminPassword) + "; f.requestSubmit();");
  await waitFor(() => passenger.evaluate("document.querySelector('#connection')?.textContent.includes('Đã kết nối')"), 'SignalR hành khách');
  await waitFor(() => operations.evaluate("document.querySelector('#signalr-status')?.textContent.includes('Đã kết nối')"), 'SignalR điều phối');
  await waitFor(() => operations.evaluate("!!document.querySelector('#driver-summary tr')"), 'bảng tổng quan');
  console.log('PASS đăng nhập và kết nối SignalR');
  const routeName = 'Tuyến trình duyệt ' + Date.now();
  await operations.evaluate("(()=>{const r=document.querySelector('#route-form');" +
    "r.elements.name.value=" + JSON.stringify(routeName) + "; r.elements.pickup.value='Điểm thử A';" +
    "r.elements.destination.value='Điểm thử B'; r.elements.stops.value='Trạm A';" +
    "r.elements.schedule.value='08:00'; r.elements.fixedFare.value='50000'; r.requestSubmit();})()");
  await waitFor(() => operations.evaluate("document.querySelector('#route-list').textContent.includes(" +
    JSON.stringify(routeName) + ")"), 'lưu tuyến từ giao diện');
  await operations.evaluate("(()=>{const e=document.querySelector('#expense-form'); e.elements.amount.value='12000';" +
    "e.elements.note.value='Chi phí thử giao diện'; e.requestSubmit();})()");
  await waitFor(() => operations.evaluate("document.querySelector('#expense-list').textContent.includes('Chi phí thử giao diện')"),
    'ghi chi phí từ giao diện');
  await shot(operations, 'dashboard.png');
  await passenger.evaluate("document.querySelector('#pickup').value='Trường ICTU';" +
    "document.querySelector('#destination').value='Bến xe'; document.querySelector('#create').click();");
  await waitFor(() => passenger.evaluate("document.querySelector('#events')?.textContent.includes('Matched')"), 'thông báo ghép chuyến');
  if (screenshots) {
    await passenger.send('Emulation.setDeviceMetricsOverride', { width: 1000, height: 1550, deviceScaleFactor: 1, mobile: false });
    await passenger.evaluate("window.scrollTo(0,0);");
    await pause(300);
    await shot(passenger, 'passenger.png');
    await passenger.send('Emulation.setDeviceMetricsOverride', { width: 1440, height: 1000, deviceScaleFactor: 1, mobile: false });
  }
  const clickAction = async label => {
    const find = "Array.from(document.querySelectorAll('#trips button')).find(b=>b.textContent===" + JSON.stringify(label) + ")";
    await waitFor(() => operations.evaluate("!!" + find), label);
    await operations.evaluate(find + ".click();");
  };
  await clickAction('Bắt đầu chuyến');
  await waitFor(() => passenger.evaluate("document.querySelector('#events')?.textContent.includes('InProgress')"), 'thông báo bắt đầu');
  await clickAction('Hoàn tất chuyến');
  await waitFor(() => passenger.evaluate("document.querySelector('#events')?.textContent.includes('Completed')"), 'thông báo hoàn tất');
  if (passenger.errors.length || operations.errors.length)
    throw new Error('Lỗi JavaScript: ' + [...passenger.errors, ...operations.errors].join('\n'));
  console.log('PASS Chrome: đăng ký, đăng nhập, đặt chuyến, điều phối và cập nhật SignalR.');
} catch (error) {
  console.error('FAIL', error.message);
  process.exitCode = 1;
} finally {
  for (const session of sessions) {
    session.socket?.close();
    session.child.kill();
    await pause(500);
    const resolved = path.resolve(session.profile);
    if (path.dirname(resolved) === path.resolve(os.tmpdir()) && path.basename(resolved).startsWith('ridebooking-browser-'))
      await rm(resolved, { recursive: true, force: true }).catch(() => {});
  }
}
