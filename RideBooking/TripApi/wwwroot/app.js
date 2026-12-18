const byId = id => document.getElementById(id);
let connection;
let reconnectTimeout;

async function api(url, options) {
  const response = await fetch(url, options);
  const raw = await response.text();
  const body = raw ? JSON.parse(raw) : null;
  if (!response.ok) throw new Error(body?.error || 'Không gọi được máy chủ.');
  return body;
}

function textElement(tag, text) {
  const element = document.createElement(tag);
  element.textContent = text;
  return element;
}

async function loadPassengers() {
  const passengers = await api('/passengers');
  const select = byId('passenger');
  select.replaceChildren();
  for (const passenger of passengers) {
    const option = document.createElement('option');
    option.value = passenger.id;
    option.textContent = `${passenger.id} · ${passenger.name}`;
    select.append(option);
  }
}

async function loadTrips() {
  const trips = await api(`/users/${byId('passenger').value}/trips`);
  const list = byId('trips');
  list.replaceChildren();
  if (trips.length === 0) {
    list.textContent = 'Chưa có chuyến nào. Hãy tạo chuyến đầu tiên ở phía trên.';
    return;
  }

  for (const trip of trips) {
    const item = document.createElement('article');
    item.className = 'trip';
    item.append(
      textElement('strong', `#${trip.id} · ${trip.pickup} → ${trip.destination}`),
      textElement('p', `Hành khách: ${trip.passengerName}`),
      textElement('p', `Trạng thái: ${trip.status}`),
      textElement('p', `Tài xế: ${trip.driverName || 'Đang tìm tài xế'}${trip.vehiclePlate ? ` · Xe ${trip.vehiclePlate}` : ''}`),
      textElement('p', `Tạo lúc: ${new Date(trip.createdAt).toLocaleString('vi-VN')}`)
    );
    list.append(item);
  }
}

async function joinSelectedPassenger() {
  if (connection?.state === signalR.HubConnectionState.Connected) {
    await connection.invoke('JoinUser', Number(byId('passenger').value));
  }
}

async function startConnection() {
  if (!connection) return;
  try {
    await connection.start();
    await joinSelectedPassenger();
    byId('connection').textContent = 'Đã kết nối cập nhật trực tiếp.';
  } catch {
    byId('connection').textContent = 'Chưa kết nối được. Đang thử lại...';
    reconnectTimeout = window.setTimeout(startConnection, 5000);
  }
}

async function connectNotifications() {
  if (!window.signalR) {
    byId('connection').textContent = 'Không tải được thư viện SignalR. Kiểm tra Internet rồi tải lại trang.';
    return;
  }

  connection = new signalR.HubConnectionBuilder()
    .withUrl('http://localhost:5051/hubs/trips')
    .withAutomaticReconnect()
    .build();
  connection.on('TripChanged', event => {
    if (event.userId !== Number(byId('passenger').value)) return;
    byId('events').textContent = `Chuyến #${event.tripId}: ${event.status}${event.driverName ? ` · Tài xế ${event.driverName}` : ''}${event.vehiclePlate ? ` · Xe ${event.vehiclePlate}` : ''}`;
    loadTrips();
  });
  connection.onreconnecting(() => {
    byId('connection').textContent = 'Mất kết nối, đang thử lại...';
  });
  connection.onreconnected(async () => {
    await joinSelectedPassenger();
    byId('connection').textContent = 'Đã kết nối cập nhật trực tiếp.';
    await loadTrips();
  });
  connection.onclose(() => {
    byId('connection').textContent = 'Đang kết nối lại...';
    reconnectTimeout = window.setTimeout(startConnection, 5000);
  });
  await startConnection();
}

byId('create').addEventListener('click', async () => {
  const message = byId('message');
  message.textContent = '';
  try {
    await api('/trips', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        userId: Number(byId('passenger').value),
        pickup: byId('pickup').value,
        destination: byId('destination').value
      })
    });
    byId('pickup').value = '';
    byId('destination').value = '';
    message.textContent = 'Đã tạo chuyến. Hệ thống đang tìm tài xế...';
    await loadTrips();
  } catch (error) {
    message.textContent = error.message;
  }
});

byId('passenger').addEventListener('change', async () => {
  try {
    await joinSelectedPassenger();
    await loadTrips();
  } catch (error) { byId('message').textContent = error.message; }
});
byId('refresh').addEventListener('click', loadTrips);

(async () => {
  try {
    await loadPassengers();
    await loadTrips();
    connectNotifications();
  } catch (error) {
    byId('message').textContent = error.message;
  }
})();
