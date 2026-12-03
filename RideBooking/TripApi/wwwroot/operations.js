const byId = id => document.getElementById(id);

async function api(url, options) {
  const response = await fetch(url, options);
  const body = await response.json();
  if (!response.ok) throw new Error(body.error || 'Yêu cầu không thực hiện được.');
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

async function refresh() {
  try {
    const [drivers, vehicles, trips] = await Promise.all([
      api('/drivers'), api('/vehicles'), api('/trips')
    ]);
    renderDrivers(drivers, vehicles);
    renderVehicles(vehicles);
    renderTrips(trips, drivers);
  } catch (error) {
    showError(error.message);
  }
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
      } catch (error) { showError(error.message); }
    }, 'small-button'));

    cell(row, driver.available ? 'Đang rảnh' : driver.status === 'Inactive' ? 'Tạm nghỉ' : driver.vehicleId ? 'Đang bận' : 'Chưa có xe');
    const actions = document.createElement('div');
    actions.className = 'row-actions';
    actions.append(button(driver.status === 'Active' ? 'Cho nghỉ' : 'Kích hoạt', async () => {
      try {
        await api(`/drivers/${driver.id}/status`, {
          method: 'PATCH', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ status: driver.status === 'Active' ? 'Inactive' : 'Active' })
        });
        await refresh();
      } catch (error) { showError(error.message); }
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
    cell(row, trip.status);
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
          } catch (error) { showError(error.message); }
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
    }
    cell(row, actions);
    body.append(row);
  }
}

async function changeTripStatus(id, status) {
  try {
    await api(`/trips/${id}/status`, {
      method: 'PATCH', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ status })
    });
    showMessage(`Đã cập nhật chuyến #${id}.`);
    await refresh();
  } catch (error) { showError(error.message); }
}

byId('driver-form').addEventListener('submit', async event => {
  event.preventDefault();
  const data = Object.fromEntries(new FormData(event.currentTarget));
  try {
    await api('/drivers', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(data)
    });
    event.currentTarget.reset();
    showMessage('Đã thêm hồ sơ tài xế. Chọn xe cho tài xế trong bảng bên dưới.');
    await refresh();
  } catch (error) { showError(error.message); }
});

byId('vehicle-form').addEventListener('submit', async event => {
  event.preventDefault();
  const raw = Object.fromEntries(new FormData(event.currentTarget));
  try {
    await api('/vehicles', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ ...raw, seats: Number(raw.seats) })
    });
    event.currentTarget.reset();
    showMessage('Đã thêm phương tiện. Có thể gán xe cho tài xế ở bảng phía trên.');
    await refresh();
  } catch (error) { showError(error.message); }
});

byId('reload').addEventListener('click', refresh);
refresh();
