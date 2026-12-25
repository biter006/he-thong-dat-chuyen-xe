const byId = id => document.getElementById(id);
let account;
let connection;
let active = false;
let routes = [];
let quoteTimer;
let quoteVersion = 0;

function showMessage(text, success = false) {
  byId('message').className = success ? 'success' : 'error';
  byId('message').textContent = text;
}

async function api(url, options) {
  const response = await fetch(url, options);
  const raw = await response.text();
  const body = raw ? JSON.parse(raw) : null;
  if (!response.ok) throw new Error(body?.error || (response.status === 429 ? 'Bạn đã thử quá nhiều lần. Vui lòng chờ vài phút.'
    : response.status === 401
    ? 'Email hoặc mật khẩu không đúng, hoặc phiên đăng nhập đã hết hạn.'
    : response.status === 403 ? 'Bạn không có quyền thực hiện thao tác này.' : 'Không gọi được máy chủ.'));
  return body;
}

function textElement(tag, text) {
  const element = document.createElement(tag);
  element.textContent = text;
  return element;
}

async function loadTrips() {
  if (!account?.passengerId) return;
  const trips = await api('/users/' + account.passengerId + '/trips');
  const list = byId('trips');
  list.replaceChildren();
  if (!trips.length) {
    list.textContent = 'Chưa có chuyến nào.';
    return;
  }
  for (const trip of trips) {
    const item = document.createElement('article');
    item.className = 'trip';
    item.append(
      textElement('strong', '#' + trip.id + ' · ' + trip.pickup + ' → ' + trip.destination),
      textElement('p', 'Trạng thái: ' + trip.status),
      textElement('p', 'Tài xế: ' + (trip.driverName || 'Đang tìm tài xế') +
        (trip.vehiclePlate ? ' · Xe ' + trip.vehiclePlate : '')),
      textElement('p', 'Cước: ' + money(trip.fare) + ' · ' + (trip.paymentStatus === 'Paid' ? 'Đã đối soát' : 'Chưa đối soát')),
      textElement('p', 'Tạo lúc: ' + new Date(trip.createdAt).toLocaleString('vi-VN'))
    );
    list.append(item);
  }
}

const money = value => Number(value).toLocaleString('vi-VN') + ' ₫';
function updateFare() {
  clearTimeout(quoteTimer);
  const version = ++quoteVersion;
  if (!account || !byId('pickup').value.trim() || !byId('destination').value.trim()) return;
  quoteTimer = window.setTimeout(async () => {
    try {
      const quote = await api('/fare/quote', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ userId: Number(account.passengerId), pickup: byId('pickup').value,
          destination: byId('destination').value, distanceKm: Number(byId('distance').value),
          promoCode: byId('promo').value })
      });
      if (version === quoteVersion)
        byId('fare-estimate').textContent = 'Cước dự kiến ' + money(quote.fare) + ' · Giảm ' + money(quote.discount);
    } catch (error) {
      if (version === quoteVersion) byId('fare-estimate').textContent = error.message;
    }
  }, 300);
}
for (const id of ['pickup', 'destination', 'distance', 'promo']) byId(id).addEventListener('input', updateFare);
byId('route').onchange = () => {
  const route = routes.find(item => item.id === Number(byId('route').value));
  byId('route-info').textContent = route ? 'Giờ chạy ' + route.schedule + ' · Điểm dừng ' + route.stops : '';
  if (route) {
    byId('pickup').value = route.pickup;
    byId('destination').value = route.destination;
  }
  updateFare();
};
async function loadRoutes() {
  routes = await api('/routes');
  const select = byId('route');
  select.replaceChildren(new Option('Nhập điểm đi và điểm đến', ''));
  for (const route of routes) select.append(new Option(route.name, route.id));
}

function setAuthMode(registering) {
  byId('passenger-login').hidden = registering;
  byId('passenger-register').hidden = !registering;
  byId('auth-message').textContent = '';
}

async function startNotifications() {
  if (!active) return;
  try {
    await connection.start();
    await connection.invoke('JoinUser', Number(account.passengerId));
    byId('connection').textContent = 'Đã kết nối thông báo trực tiếp.';
  } catch {
    byId('connection').textContent = 'Chưa kết nối được. Đang thử lại...';
    if (active) window.setTimeout(startNotifications, 5000);
  }
}

async function connectNotifications() {
  const config = await api('/client-config');
  if (!window.signalR) {
    byId('connection').textContent = 'Không tải được thư viện SignalR.';
    return;
  }
  connection = new signalR.HubConnectionBuilder().withUrl(config.hubUrl)
    .withAutomaticReconnect().build();
  connection.on('TripChanged', event => {
    byId('events').textContent = 'Chuyến #' + event.tripId + ': ' + event.status +
      (event.driverName ? ' · Tài xế ' + event.driverName : '') +
      (event.vehiclePlate ? ' · Xe ' + event.vehiclePlate : '');
    loadTrips().catch(error => showMessage(error.message));
  });
  connection.onreconnecting(() => { byId('connection').textContent = 'Mất kết nối, đang thử lại...'; });
  connection.onreconnected(async () => {
    if (!active) return;
    await connection.invoke('JoinUser', Number(account.passengerId));
    byId('connection').textContent = 'Đã kết nối thông báo trực tiếp.';
    await loadTrips();
  });
  connection.onclose(() => {
    if (active) window.setTimeout(startNotifications, 5000);
  });
  await startNotifications();
}

async function enterPassenger(value) {
  if (value.role !== 'Passenger' || !value.passengerId) {
    byId('auth-message').textContent = 'Hãy đăng nhập bằng tài khoản hành khách.';
    return;
  }
  account = value;
  active = true;
  byId('passenger-auth').hidden = true;
  byId('passenger-content').hidden = false;
  byId('passenger-bar').hidden = false;
  byId('passenger-name').textContent = value.name;
  await loadRoutes();
  await loadTrips();
  await connectNotifications();
}

async function submitAuth(form, endpoint) {
  try {
    const value = await api(endpoint, {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(Object.fromEntries(new FormData(form)))
    });
    form.reset();
    await enterPassenger(value);
  } catch (error) { byId('auth-message').textContent = error.message; }
}

byId('passenger-login-tab').onclick = () => setAuthMode(false);
byId('passenger-register-tab').onclick = () => setAuthMode(true);
byId('passenger-login').onsubmit = event => {
  event.preventDefault();
  submitAuth(event.currentTarget, '/auth/login');
};
byId('passenger-register').onsubmit = event => {
  event.preventDefault();
  submitAuth(event.currentTarget, '/auth/register');
};
byId('passenger-logout').onclick = async () => {
  try {
    await api('/auth/logout', { method: 'POST' });
    active = false;
    if (connection) await connection.stop();
    window.location.reload();
  } catch (error) { showMessage(error.message); }
};
byId('create').onclick = async () => {
  try {
    await api('/trips', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ userId: Number(account.passengerId), pickup: byId('pickup').value,
        destination: byId('destination').value, distanceKm: Number(byId('distance').value),
        promoCode: byId('promo').value })
    });
    byId('pickup').value = '';
    byId('destination').value = '';
    byId('promo').value = '';
    byId('fare-estimate').textContent = '';
    showMessage('Đã tạo chuyến. Hệ thống đang tìm tài xế...', true);
    await loadTrips();
  } catch (error) { showMessage(error.message); }
};
byId('refresh').onclick = () => loadTrips().catch(error => showMessage(error.message));
window.rideReady = (async () => {
  try { await enterPassenger(await api('/auth/me')); }
  catch { setAuthMode(false); }
})();
