let fleet;
let fleetDrivers = [];
let locationWatch;
let lastLocationSent = 0;

const sendFleet = (path, method, data) => api(path, {
  method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data)
});
const driverName = id => fleetDrivers.find(driver => driver.id === id)?.name || '#' + id;
function fillSelect(select, options, placeholder) {
  const selected = select.value;
  select.replaceChildren();
  if (placeholder !== undefined) select.append(new Option(placeholder, ''));
  for (const [value, label] of options) select.append(new Option(label, value));
  if ([...select.options].some(option => option.value === selected)) select.value = selected;
}
function listItems(id, items, render) {
  const list = byId(id);
  list.replaceChildren();
  if (!items.length) { list.textContent = 'Chưa có dữ liệu.'; return; }
  for (const item of items) {
    const row = document.createElement('li');
    row.textContent = render(item);
    list.append(row);
  }
}
function showLocation() {
  const id = Number(byId('location-driver').value);
  const point = fleet?.locations.find(item => item.driverId === id);
  const map = byId('location-map');
  if (!point) {
    byId('location-status').textContent = 'Chưa có vị trí được chia sẻ.';
    map.hidden = true;
    map.removeAttribute('src');
    return;
  }
  const { latitude: lat, longitude: lon } = point;
  byId('location-status').textContent = lat.toFixed(5) + ', ' + lon.toFixed(5) +
    ' · Cập nhật ' + new Date(point.updatedAt).toLocaleString('vi-VN');
  const bounds = [Math.max(-180, lon - .01), Math.max(-90, lat - .01),
    Math.min(180, lon + .01), Math.min(90, lat + .01)];
  const query = new URLSearchParams({ bbox: bounds.join(','), layer: 'mapnik', marker: lat + ',' + lon });
  const url = 'https://www.openstreetmap.org/export/embed.html?' + query;
  if (map.getAttribute('src') !== url) map.src = url;
  map.hidden = false;
}
window.loadFleet = async drivers => {
  fleetDrivers = drivers;
  fleet = await api('/operations/fleet');
  document.querySelectorAll('.driver-select').forEach(select =>
    fillSelect(select, drivers.map(driver => [driver.id, driver.name])));
  fillSelect(document.querySelector('.customer-select'),
    fleet.customers.map(customer => [customer.id, customer.name + ' · ' + customer.segment]));
  fillSelect(byId('route-form').elements.id, fleet.routes.map(route => [route.id, route.name]), 'Tuyến mới');
  listItems('promotion-list', fleet.promotions, p => p.code + ' · ' + p.percent + '% · đến ' + p.expires + (p.active ? '' : ' · Đã tắt'));
  listItems('route-list', fleet.routes, r => r.name + ' · ' + r.pickup + ' → ' + r.destination +
    ' · ' + r.schedule + ' · ' + money(r.fixedFare) + ' · Dừng: ' + (r.stops || 'Không có'));
  listItems('feedback-list', fleet.feedback, f => driverName(f.driverId) + ' · ' + f.kind +
    (f.rating ? ' ' + f.rating + '/5' : '') + ' · ' + f.note);
  listItems('payout-list', fleet.payouts, p => driverName(p.driverId) + ' · ' + money(p.amount) +
    ' · ' + new Date(p.paidAt).toLocaleString('vi-VN') + ' · ' + p.note);
  const shifts = byId('shift-list');
  shifts.replaceChildren();
  for (const shift of fleet.shifts) {
    const item = document.createElement('li');
    item.textContent = driverName(shift.driverId) + ' · ' + shift.date + ' ' + shift.start + '–' + shift.end + ' ';
    const control = document.createElement('button');
    control.className = 'small-button';
    control.textContent = shift.checkedOut ? 'Đã ra ca' : shift.checkedIn ? 'Ra ca' : 'Vào ca';
    control.disabled = !!shift.checkedOut;
    control.onclick = async () => {
      try {
        await sendFleet('/shifts/' + shift.id + '/attendance', 'PATCH', { checkIn: !shift.checkedIn });
        await window.loadFleet(fleetDrivers);
      } catch (error) { handleOperationError(error); }
    };
    item.append(control);
    shifts.append(item);
  }
  if (!fleet.shifts.length) shifts.textContent = 'Chưa có ca làm.';
  const summary = byId('driver-summary');
  summary.replaceChildren();
  for (const item of fleet.summaries) {
    const row = document.createElement('tr');
    for (const value of [driverName(item.driverId), item.trips, item.kilometers.toFixed(1),
      item.rating == null ? '—' : item.rating.toFixed(1), money(item.earned), money(item.paid)])
      cell(row, value);
    summary.append(row);
  }
  showLocation();
};
window.refreshFleetLocations = async () => {
  if (!fleet) return;
  const data = await api('/operations/locations');
  fleet.locations = data;
  showLocation();
};

function bindFleetForm(id, action) {
  byId(id).onsubmit = async event => {
    event.preventDefault();
    const form = event.currentTarget;
    const data = Object.fromEntries(new FormData(form));
    try {
      await action(data);
      form.reset();
      showMessage('Đã lưu thông tin.');
      await window.loadFleet(fleetDrivers);
    } catch (error) { handleOperationError(error); }
  };
}
bindFleetForm('customer-form', data => sendFleet('/passengers/' + data.id, 'PATCH',
  { segment: data.segment, agency: data.agency }));
byId('customer-form').elements.id.onchange = () => {
  const form = byId('customer-form');
  const customer = fleet?.customers.find(item => item.id === Number(form.elements.id.value));
  if (customer) {
    form.elements.segment.value = customer.segment;
    form.elements.agency.value = customer.agency || '';
  }
};
bindFleetForm('promotion-form', data => sendFleet('/promotions/' + encodeURIComponent(data.code), 'PUT',
  { percent: Number(data.percent), expires: data.expires, active: data.active === 'true' }));
byId('route-form').elements.id.onchange = () => {
  const form = byId('route-form');
  const route = fleet?.routes.find(item => item.id === Number(form.elements.id.value));
  for (const name of ['name', 'pickup', 'destination', 'stops', 'schedule', 'fixedFare'])
    form.elements[name].value = route?.[name] ?? '';
};
bindFleetForm('route-form', data => sendFleet(data.id ? '/routes/' + data.id : '/routes',
  data.id ? 'PUT' : 'POST', { name: data.name, pickup: data.pickup, destination: data.destination,
    stops: data.stops, schedule: data.schedule, fixedFare: Number(data.fixedFare) }));
bindFleetForm('shift-form', data => sendFleet('/drivers/' + data.driverId + '/shifts', 'POST',
  { date: data.date, start: data.start, end: data.end }));
bindFleetForm('feedback-form', data => sendFleet('/drivers/' + data.driverId + '/feedback', 'POST',
  { kind: data.kind, rating: data.kind === 'Rating' ? Number(data.rating) : null, note: data.note }));
bindFleetForm('payout-form', data => sendFleet('/drivers/' + data.driverId + '/payouts', 'POST',
  { amount: Number(data.amount), note: data.note }));
byId('shift-form').elements.date.value = today();
byId('location-driver').onchange = showLocation;
function stopLocation() {
  if (locationWatch !== undefined) navigator.geolocation.clearWatch(locationWatch);
  locationWatch = undefined;
  byId('location-status').textContent = 'Đã dừng chia sẻ vị trí.';
}
byId('stop-location').onclick = stopLocation;
byId('share-location').onclick = () => {
  stopLocation();
  const driverId = Number(byId('location-driver').value);
  if (!driverId || !navigator.geolocation) {
    byId('location-status').textContent = 'Chọn tài xế và dùng trình duyệt hỗ trợ vị trí.';
    return;
  }
  byId('location-status').textContent = 'Đang xin quyền vị trí từ trình duyệt...';
  locationWatch = navigator.geolocation.watchPosition(async position => {
    if (Date.now() - lastLocationSent < 10000) return;
    lastLocationSent = Date.now();
    try {
      await sendFleet('/drivers/' + driverId + '/location', 'PUT', {
        latitude: position.coords.latitude, longitude: position.coords.longitude
      });
      await window.refreshFleetLocations();
      byId('location-status').textContent += ' · Đang chia sẻ.';
    } catch (error) { byId('location-status').textContent = error.message; }
  }, error => { stopLocation(); byId('location-status').textContent = error.message; },
  { enableHighAccuracy: true, maximumAge: 10000 });
};
window.addEventListener('pagehide', stopLocation);
