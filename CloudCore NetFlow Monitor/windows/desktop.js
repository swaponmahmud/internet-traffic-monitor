"use strict";
(() => {
  const get = (id) => document.getElementById(id);
  const panel = get("setupDialog");
  let snapshot,
    first = true,
    stopped = false;
  async function call(path, body) {
    const options = body
      ? { method: "POST", headers: { "X-CloudCore-Action": "desktop" }, body: JSON.stringify(body) }
      : {};
    const r = await fetch("/desktop/" + path, options);
    if (!r.ok) throw new Error(await r.text());
    return r.status === 204 ? null : r.json();
  }
  function info(title, detail, state = "") {
    get("wireTitle").textContent = title;
    get("wireNote").textContent = detail;
    get("wireIcon").parentElement.dataset.state = state;
  }
  function guide() {
    const name = get("uplink").value.trim();
    const label = /^[A-Za-z0-9_. -]{1,40}$/.test(name) ? name : "WAN";
    get("readIndex").textContent = '/interface/print oid where name="' + label + '"';
    get("wireGuide").textContent =
      "Target: " +
      (get("routerIP").value.trim() || "router IP") +
      " → " +
      (get("bindIP").value || "PC address") +
      " · UDP " +
      get("flowPort").value +
      " · IPFIX. Select " +
      label +
      " and use a 1 min active timeout. Check existing targets before enabling.";
  }
  function setup() {
    if (!snapshot) return;
    const p = snapshot.profile,
      choose = get("bindIP");
    choose.replaceChildren();
    for (const a of snapshot.addresses) choose.add(new Option(a.Name + "  ·  " + a.IP, a.IP));
    if (p.local && !snapshot.addresses.some((a) => a.IP === p.local))
      choose.add(new Option(p.local + " (offline)", p.local));
    if (p.local) choose.value = p.local;
    if (!choose.options.length) choose.add(new Option("No active IPv4 adapter", ""));
    get("routerIP").value = p.router;
    get("flowPort").value = p.port;
    get("uplink").value = p.interface;
    get("ifIndex").value = p.index || "";
    get("configError").hidden = true;
    guide();
    panel.showModal();
  }
  async function poll() {
    if (stopped) return;
    try {
      const data = await call("connection");
      if (stopped) return;
      if (snapshot && JSON.stringify(data.profile) !== JSON.stringify(snapshot.profile)) {
        location.reload();
        return;
      }
      snapshot = data;
      const p = data.profile;
      if (!p.index) {
        info("Connect your MikroTik", "Select the PC address, router and uplink to start collecting.");
        if (first) setup();
      } else if (data.problem) {
        info("Collector paused", data.problem, "warn");
      } else {
        const title = p.interface + "  ·  " + p.router + " → " + p.local + "  ·  UDP " + p.port;
        let msg =
          "Listening for IPFIX. Check the WinBox target and Windows Firewall if no packets arrive.";
        if (data.rejected && !data.packets)
          msg = "Receiving data from another source. Check the router source IP.";
        if (data.packets)
          msg =
            data.packets.toLocaleString("en-US") +
            " IPFIX packets received · " +
            (data.matches
              ? "History updates after each completed minute."
              : "Waiting for matching flows. Check the ifIndex and IPFIX template.");
        info(title, msg, data.packets ? "ok" : "");
      }
      first = false;
    } catch (e) {
      if (!stopped) info("Monitor unavailable", "Open the EXE again to reconnect.", "warn");
    }
  }
  get("setupBtn").onclick = setup;
  get("wireForm").oninput = guide;
  get("dismiss").onclick = () => panel.close();
  get("wireForm").onsubmit = async (e) => {
    e.preventDefault();
    try {
      await call("connection", {
        router: get("routerIP").value.trim(),
        local: get("bindIP").value,
        port: Number(get("flowPort").value),
        interface: get("uplink").value.trim(),
        index: Number(get("ifIndex").value),
      });
      location.reload();
    } catch (err) {
      get("configError").textContent = err.message;
      get("configError").hidden = false;
    }
  };
  get("quitBtn").onclick = () => get("closeMonitor").showModal();
  get("cancelStop").onclick = () => get("closeMonitor").close();
  get("stopNow").onclick = async () => {
    try {
      await call("quit", {});
      stopped = true;
      controller?.abort();
      get("closeMonitor").close();
      const main = document.createElement("main");
      main.className = "wrap";
      const head = document.createElement("h1");
      head.className = "intro";
      head.textContent = "Monitor stopped";
      const text = document.createElement("p");
      text.textContent = "You can close this tab. Open CloudCore NetFlow Monitor to resume collection.";
      main.append(head, text);
      document.body.replaceChildren(main);
    } catch (err) {
      get("closeMonitor").querySelector("p").textContent = err.message;
    }
  };
  poll();
  setInterval(() => {
    if (!document.hidden) poll();
  }, 5000);
})();
