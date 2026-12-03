const refreshInterval = 10_000;

async function requestNetwork(options) {
  const response = await fetch("/api/network", options);
  const result = await response.json();
  if (response.status === 403 && !options) return { address: null, interfaces: [], locked: result.error };
  if (!response.ok) throw new Error(result.error || "Network settings are unavailable.");
  return result;
}

export function setupNetworkPicker(get) {
  const picker = get("network");
  const name = get("network-name");
  const select = get("network-interface");
  const status = get("network-status");
  let settings;
  let pending;
  let refreshing = false;
  let switching = false;
  let revision = 0;
  let optionKey;
  let selectionError = "";

  function render(refreshError = "") {
    const address = settings?.address;
    const interfaces = settings?.interfaces ?? [];
    const active = interfaces.find((item) => item.address === address);
    const selectedName = address ? active?.name ?? address : settings?.locked ? "Network" : "Automatic";
    const options = [[settings?.locked ? "Network" : "Automatic", ""]];
    for (const item of interfaces) options.push([`${item.name} · ${item.address}`, item.address]);
    if (address && !active) options.push([`${address} (unavailable)`, address, true]);

    const nextKey = JSON.stringify(options);
    if (optionKey !== nextKey) {
      select.replaceChildren(...options.map(([label, value, disabled]) => {
        const option = new Option(label, value);
        option.disabled = Boolean(disabled);
        return option;
      }));
      optionKey = nextKey;
    }
    select.value = address ?? "";
    select.disabled = switching || !settings || Boolean(settings.locked);
    name.textContent = selectedName;
    const detail = address ? `${selectedName} · ${address}${active ? "" : " (unavailable)"}` : "DDS network interface: Automatic";
    const error = selectionError || refreshError;
    picker.title = error || settings?.locked || detail;
    picker.dataset.error = String(Boolean(error || (address && !active)));
    status.textContent = switching ? "Switching DDS network interface…" : picker.title;
  }

  async function refresh() {
    if (refreshing || switching || settings?.locked || document.hidden) return;
    refreshing = true;
    const expectedRevision = revision;
    try {
      const next = await requestNetwork();
      if (expectedRevision !== revision) return;
      pending = next;
      if (document.activeElement !== select) syncOptions();
    } catch (error) {
      if (expectedRevision === revision && document.activeElement !== select) render(error.message);
    } finally {
      refreshing = false;
    }
  }

  function syncOptions() {
    if (!pending) return;
    settings = pending;
    pending = undefined;
    render();
  }

  select.addEventListener("blur", syncOptions);
  select.addEventListener("pointerdown", syncOptions);
  select.addEventListener("change", async () => {
    const address = select.value || null;
    if (select.disabled || address === settings.address) return;
    revision++;
    pending = undefined;
    selectionError = "";
    switching = true;
    render();
    try {
      settings.address = (await requestNetwork({
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ address }),
      })).address;
    } catch (error) {
      selectionError = error.message;
    } finally {
      switching = false;
      render();
    }
  });
  document.addEventListener("visibilitychange", refresh);
  setInterval(refresh, refreshInterval);
  refresh();
}
