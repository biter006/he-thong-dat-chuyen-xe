const byId = id => document.getElementById(id);
let connection;
let reconnectSignalR = false;
let editingDriver;
const money = value => Number(value).toLocaleString('vi-VN') + ' ₫';
const today = () => new Date(Date.now() + 7 * 3600000).toISOString().slice(0, 10);

async function api(url, options) {
  const response = await fetch(url, options);
  const raw = await response.text();
  const body = raw ? JSON.parse(raw) : null;
  if (!response.ok) {
    const error = new Error(body?.error || (response.status === 429 ? 'Bạn đã thử quá nhiều lần. Vui lòng chờ vài phút.'
      : response.status === 401
      ? 'Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.'
      : 'Yêu cầu không thực hiện được.'));
    error.status = response.status;
    throw error;
  }
  return body;
}

function cell(row, value) {
  const td = document.createElement('td');
  if (value instanceof Node) td.append(value);
  else td.textContent = value ?? '—';
  row.append(td);
  return td;
}

function button(label, action, style = '') {
  const control = document.createElement('button');
  control.type = 'button';
  control.textContent = label;
  if (style) control.className = style;
  control.addEventListener('click', action);
  return control;
}

function showError(message) {
  byId('notice').textContent = message;
  byId('notice').className = 'error';
}

function showMessage(message) {
  byId('notice').textContent = message;
  byId('notice').className = 'success';
}

function showAuthMessage(message, isError = true) {
  const notice = byId('auth-notice');
  notice.textContent = message;
  notice.className = isError ? 'error' : 'success';
}

function showLogin(message = '') {
  reconnectSignalR = false;
  if (connection) connection.stop();
  byId('login-panel').hidden = false;
  byId('ops-content').hidden = true;
  byId('account-bar').hidden = true;
  if (message) showAuthMessage(message);
}

async function enterOperations(account) {
  if (!['Admin', 'Dispatcher'].includes(account.role)) {
    showLogin('Hãy dùng tài khoản điều phối hoặc quản trị.');
    return;
  }
  byId('login-panel').hidden = true;
  byId('ops-content').hidden = false;
  byId('account-bar').hidden = false;
  byId('account-name').textContent = `${account.name} · ${account.role}`;
  showMessage('Đã đăng nhập. Bảng điều phối cập nhật khi trạng thái chuyến thay đổi.');
  await refresh();
  connectSignalR();
}

function setAuthMode(mode) {
  const registering = mode === 'register';
  byId('login-form').hidden = registering;
  byId('register-form').hidden = !registering;
  byId('auth-title').textContent = registering ? 'Tạo tài khoản điều phối' : 'Đăng nhập điều phối';
  showAuthMessage('');
}

async function submitAuth(form, endpoint) {
  const values = Object.fromEntries(new FormData(form));
  try {
    const account = await api(endpoint, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(values)
    });
    form.reset();
    await enterOperations(account);
  } catch (error) {
    showAuthMessage(error.message);
  }
}

async function restoreSession() {
  try {
    const account = await api('/auth/me');
    await enterOperations(account);
  } catch {
    showLogin();
  }
}

async function joinOperations() {
  await connection.invoke('JoinOperations');
}

async function startSignalR() {
  if (!reconnectSignalR || !connection) return;
  try {
    await connection.start();
    await joinOperations();
    byId('signalr-status').textContent = 'Đã kết nối cập nhật trực tiếp';
  } catch {
    byId('signalr-status').textContent = 'Đang thử kết nối lại...';
    window.setTimeout(startSignalR, 5000);
  }
}

async function connectSignalR() {
  if (!window.signalR) {
    byId('signalr-status').textContent = 'Không tải được SignalR. Kiểm tra Internet.';
    return;
  }

  const config = await api('/client-config');
  reconnectSignalR = true;
  connection = new signalR.HubConnectionBuilder()
    .withUrl(config.hubUrl)
    .withAutomaticReconnect()
    .build();
  connection.on('TripChanged', event => {
    showMessage(`Chuyến #${event.tripId}: ${event.status}${event.driverName ? ` · ${event.driverName}` : ''}`);
    refresh();
  });
  connection.onreconnecting(() => {
    byId('signalr-status').textContent = 'Mất kết nối, đang thử lại...';
  });
  connection.onreconnected(async () => {
    await joinOperations();
    byId('signalr-status').textContent = 'Đã kết nối cập nhật trực tiếp';
    await refresh();
  });
  connection.onclose(() => {
    if (reconnectSignalR) {
      byId('signalr-status').textContent = 'Đang kết nối lại...';
      window.setTimeout(startSignalR, 5000);
    }
  });
  await startSignalR();
}

async function refresh() {
  try {
    const [drivers, vehicles, trips, dashboard] = await Promise.all([
      api('/drivers'), api('/vehicles'), api('/trips'), api('/operations/dashboard')
    ]);
    renderDrivers(drivers, vehicles);
    renderVehicles(vehicles);
    renderTrips(trips, drivers);
    renderDashboard(dashboard);
    await loadFinance();
    if (window.loadFleet) await window.loadFleet(drivers);
  } catch (error) {
    if (error.status === 401) showLogin(error.message);
    else showError(error.message);
  }
}

function renderMetrics(container, entries) {
  container.replaceChildren();
  for (const [label, value] of entries) {
    const item = document.createElement('div');
    item.className = 'metric';
    const title = document.createElement('span');
    title.textContent = label;
    const number = document.createElement('strong');
    number.textContent = value;
    item.append(title, number);
    container.append(item);
  }
}

function renderDashboard(data) {
  renderMetrics(byId('dashboard'), [
    ['Chuyến đang chạy', data.running], ['Đã ghép chờ chạy', data.matched], ['Đơn mới hôm nay', data.newTrips],
    ['Chờ điều phối', data.requested], ['Tài xế rảnh', data.availableDrivers],
    ['Tài xế bận', data.busyDrivers], ['Doanh thu hôm nay', money(data.revenue)],
    ['Tỷ lệ hủy hôm nay', data.cancellationRate + '%']
  ]);
  const alerts = byId('alerts');
  alerts.replaceChildren();
  for (const alert of data.alerts) {
    const item = document.createElement('li');
    item.textContent = alert.message;
    alerts.append(item);
  }
  if (!data.alerts.length) alerts.textContent = 'Không có cảnh báo.';
}

async function loadFinance() {
  const from = byId('report-from').value;
  const to = byId('report-to').value;
  const report = await api('/reports/finance?from=' + encodeURIComponent(from) + '&to=' + encodeURIComponent(to));
  renderMetrics(byId('finance'), [
    ['Doanh thu đã đối soát', money(report.revenue)], ['Chi phí', money(report.expenses)],
    ['Hoa hồng tài xế (' + report.commissionPercent + '%)', money(report.commission)],
    ['Còn lại sau chi phí và hoa hồng', money(report.net)]
  ]);
  const list = byId('expense-list');
  list.replaceChildren();
  for (const item of report.items) {
    const row = document.createElement('li');
    row.textContent = item.date + ' · ' + item.category + ' · ' + money(item.amount) + ' · ' + item.note;
    list.append(row);
  }
}

function editDriver(driver) {
  editingDriver = driver.id;
  const form = byId('edit-driver-form');
  for (const name of ['name', 'phone', 'licenseNumber', 'licenseExpiry'])
    form.elements[name].value = driver[name] || '';
  byId('edit-driver').hidden = false;
  byId('edit-driver').scrollIntoView({ behavior: 'smooth' });
}

function renderDrivers(drivers, vehicles) {
  const body = byId('drivers');
  body.replaceChildren();
  if (!drivers.length) {
    const row = document.createElement('tr');
    cell(row, 'Chưa có tài xế.');
    body.append(row);
    return;
  }

  for (const driver of drivers) {
    const row = document.createElement('tr');
    cell(row, `${driver.name}${driver.phone ? ` · ${driver.phone}` : ''}`);
    cell(row, `${driver.licenseNumber || 'Chưa có số bằng'}${driver.licenseExpiry ? ` · Hết hạn ${driver.licenseExpiry}` : ''}`);

    const select = document.createElement('select');
    const none = document.createElement('option');
    none.value = '';
    none.textContent = 'Chưa gán xe';
    select.append(none);
    for (const vehicle of vehicles.filter(item => !item.driverId || item.driverId === driver.id)) {
      const option = document.createElement('option');
      option.value = vehicle.id;
      option.textContent = `${vehicle.plate} · ${vehicle.model}`;
      select.append(option);
    }
    select.value = driver.vehicleId ? String(driver.vehicleId) : '';
    select.disabled = !driver.available && driver.status === 'Active' && !!driver.vehicleId;
    const vehicleCell = cell(row, select);
    vehicleCell.append(button('Lưu xe', async () => {
      try {
        const raw = select.value;
        await api(`/drivers/${driver.id}/vehicle`, {
          method: 'PUT', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ vehicleId: raw ? Number(raw) : null })
        });
        showMessage(`Đã cập nhật xe cho ${driver.name}.`);
        await refresh();
      } catch (error) { handleOperationError(error); }
    }, 'small-button'));

    cell(row, driver.available ? 'Đang rảnh' : driver.status === 'Inactive' ? 'Tạm nghỉ' : driver.vehicleId ? 'Đang bận' : 'Chưa có xe');
    const actions = document.createElement('div');
    actions.className = 'row-actions';
    actions.append(button('Sửa hồ sơ', () => editDriver(driver), 'small-button'));
    actions.append(button(driver.status === 'Active' ? 'Cho nghỉ' : 'Kích hoạt', async () => {
      try {
        await api(`/drivers/${driver.id}/status`, {
          method: 'PATCH', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ status: driver.status === 'Active' ? 'Inactive' : 'Active' })
        });
        await refresh();
      } catch (error) { handleOperationError(error); }
    }, 'small-button'));
    cell(row, actions);
    body.append(row);
  }
}

function renderVehicles(vehicles) {
  const body = byId('vehicles');
  body.replaceChildren();
  for (const vehicle of vehicles) {
    const row = document.createElement('tr');
    cell(row, `${vehicle.plate} · ${vehicle.model}`);
    cell(row, String(vehicle.seats));
    cell(row, vehicle.driverName || 'Chưa gán tài xế');
    cell(row, vehicle.status === 'Busy' ? 'Đang có chuyến' : vehicle.status === 'Assigned' ? 'Đã gán · sẵn sàng' : 'Chưa gán');
    const date = document.createElement('input');
    date.type = 'date';
    date.value = vehicle.nextMaintenance || '';
    const maintenance = cell(row, date);
    maintenance.append(button('Lưu lịch', async () => {
      try {
        await api('/vehicles/' + vehicle.id + '/maintenance', {
          method: 'PATCH', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ date: date.value || null })
        });
        showMessage('Đã lưu lịch bảo dưỡng.');
        await refresh();
      } catch (error) { handleOperationError(error); }
    }, 'small-button'));
    body.append(row);
  }
}

function renderTrips(trips, drivers) {
  const body = byId('trips');
  body.replaceChildren();
  if (!trips.length) {
    const row = document.createElement('tr');
    cell(row, 'Chưa có chuyến. Hãy tạo chuyến ở trang đặt xe.');
    body.append(row);
    return;
  }

  for (const trip of trips) {
    const row = document.createElement('tr');
    cell(row, `#${trip.id}`);
    cell(row, `${trip.passengerName} · ${trip.pickup} → ${trip.destination}`);
    cell(row, trip.status + ' · ' + money(trip.fare) + (trip.paymentStatus === 'Paid' ? ' · Đã đối soát' : ''));
    cell(row, trip.driverName ? `${trip.driverName} · ${trip.vehiclePlate || 'Chưa rõ xe'}` : 'Chưa phân công');

    const actions = document.createElement('div');
    actions.className = 'row-actions';
    if (trip.status === 'Requested') {
      const candidates = drivers.filter(driver => driver.available);
      if (candidates.length) {
        const select = document.createElement('select');
        for (const driver of candidates) {
          const option = document.createElement('option');
          option.value = driver.id;
          option.textContent = `${driver.name} · ${driver.vehiclePlate}`;
          select.append(option);
        }
        actions.append(select, button('Phân công', async () => {
          try {
            await api(`/trips/${trip.id}/assign`, {
              method: 'POST', headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({ driverId: Number(select.value) })
            });
            showMessage(`Đã phân công tài xế cho chuyến #${trip.id}.`);
            await refresh();
          } catch (error) { handleOperationError(error); }
        }));
      } else {
        actions.textContent = 'Chưa có tài xế rảnh đã được gán xe.';
      }
      actions.append(button('Hủy chuyến', () => changeTripStatus(trip.id, 'Cancelled'), 'small-button'));
    } else if (trip.status === 'Matched') {
      actions.append(button('Bắt đầu chuyến', () => changeTripStatus(trip.id, 'InProgress')));
      actions.append(button('Hủy chuyến', () => changeTripStatus(trip.id, 'Cancelled'), 'small-button'));
    } else if (trip.status === 'InProgress') {
      actions.append(button('Hoàn tất chuyến', () => changeTripStatus(trip.id, 'Completed')));
    } else if (trip.status === 'Completed' && trip.paymentStatus !== 'Paid' && trip.fare > 0) {
      const method = document.createElement('select');
      for (const [value, label] of [['Cash', 'Tiền mặt'], ['Transfer', 'Chuyển khoản']]) {
        const option = document.createElement('option');
        option.value = value;
        option.textContent = label;
        method.append(option);
      }
      actions.append(method, button('Đối soát', async () => {
        try {
          await api('/trips/' + trip.id + '/payment', {
            method: 'PATCH', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ method: method.value })
          });
          showMessage('Đã ghi nhận thanh toán.');
          await refresh();
        } catch (error) { handleOperationError(error); }
      }, 'small-button'));
    }
    cell(row, actions);
    body.append(row);
  }
}

function handleOperationError(error) {
  if (error.status === 401) showLogin(error.message);
  else showError(error.message);
}

async function changeTripStatus(id, status) {
  try {
    await api(`/trips/${id}/status`, {
      method: 'PATCH', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ status })
    });
    showMessage(`Đã cập nhật chuyến #${id}.`);
    await refresh();
  } catch (error) { handleOperationError(error); }
}

byId('driver-form').addEventListener('submit', async event => {
  event.preventDefault();
  const form = event.currentTarget;
  const data = Object.fromEntries(new FormData(form));
  try {
    await api('/drivers', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(data)
    });
    form.reset();
    showMessage('Đã thêm hồ sơ tài xế. Chọn xe cho tài xế trong bảng bên dưới.');
    await refresh();
  } catch (error) { handleOperationError(error); }
});

byId('vehicle-form').addEventListener('submit', async event => {
  event.preventDefault();
  const form = event.currentTarget;
  const raw = Object.fromEntries(new FormData(form));
  try {
    await api('/vehicles', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ ...raw, seats: Number(raw.seats) })
    });
    form.reset();
    showMessage('Đã thêm phương tiện. Có thể gán xe cho tài xế ở bảng phía trên.');
    await refresh();
  } catch (error) { handleOperationError(error); }
});

byId('edit-driver-form').onsubmit = async event => {
  event.preventDefault();
  const data = Object.fromEntries(new FormData(event.currentTarget));
  try {
    await api('/drivers/' + editingDriver + '/profile', {
      method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data)
    });
    byId('edit-driver').hidden = true;
    showMessage('Đã lưu hồ sơ tài xế.');
    await refresh();
  } catch (error) { handleOperationError(error); }
};
byId('cancel-edit').onclick = () => { byId('edit-driver').hidden = true; };
byId('report-form').onsubmit = event => {
  event.preventDefault();
  loadFinance().catch(handleOperationError);
};
byId('expense-form').onsubmit = async event => {
  event.preventDefault();
  const form = event.currentTarget;
  const data = Object.fromEntries(new FormData(form));
  try {
    await api('/expenses', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ ...data, amount: Number(data.amount) })
    });
    form.reset();
    form.elements.date.value = today();
    showMessage('Đã ghi chi phí.');
    await loadFinance();
  } catch (error) { handleOperationError(error); }
};

byId('show-login').addEventListener('click', () => setAuthMode('login'));
byId('show-register').addEventListener('click', () => setAuthMode('register'));
byId('login-form').addEventListener('submit', event => {
  event.preventDefault();
  submitAuth(event.currentTarget, '/auth/login');
});
byId('register-form').addEventListener('submit', event => {
  event.preventDefault();
  submitAuth(event.currentTarget, '/auth/register-dispatcher');
});
byId('logout').addEventListener('click', async () => {
  try {
    await api('/auth/logout', { method: 'POST' });
    showLogin('Đã đăng xuất.');
  } catch (error) { showError(error.message); }
});
byId('reload').addEventListener('click', refresh);
byId('report-from').value = today();
byId('report-to').value = today();
byId('expense-form').elements.date.value = today();
window.setInterval(async () => {
  if (byId('ops-content').hidden) return;
  try {
    renderDashboard(await api('/operations/dashboard'));
    await loadFinance();
    if (window.refreshFleetLocations) await window.refreshFleetLocations();
  } catch (error) { handleOperationError(error); }
}, 15000);
window.rideReady = restoreSession();
