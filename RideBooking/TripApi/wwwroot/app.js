const byId = id => document.getElementById(id);

async function api(url, options) {
  const response = await fetch(url, options);
  const body = await response.json();
  if (!response.ok) throw new Error(body.error || 'Không gọi được máy chủ.');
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
      textElement('p', `Tạo lúc: ${new Date(trip.createdAt).toLocaleString('vi-VN')}`)
    );
    list.append(item);
  }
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
    message.textContent = 'Đã tạo chuyến. Chuyến được lưu vào SQLite.';
    await loadTrips();
  } catch (error) {
    message.textContent = error.message;
  }
});

byId('passenger').addEventListener('change', loadTrips);
byId('refresh').addEventListener('click', loadTrips);

(async () => {
  try {
    await loadPassengers();
    await loadTrips();
  } catch (error) {
    byId('message').textContent = error.message;
  }
})();
