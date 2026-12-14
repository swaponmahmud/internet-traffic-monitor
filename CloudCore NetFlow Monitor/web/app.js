"use strict";
const $ = (s) => document.getElementById(s);
const fmt = (n, d = 2) => n.toLocaleString("en-US", { maximumFractionDigits: d });
function scale(n, units) {
  let i = 0;
  while (n >= 1000 && i < units.length - 1) {
    n /= 1000;
    i++;
  }
  return fmt(n) + " " + units[i];
}
const bytes = (n) => scale(n, ["B", "KB", "MB", "GB", "TB", "PB"]);
const rate = (n, count) =>
  count ? scale((n * 8) / (count * 60), ["bps", "kbps", "Mbps", "Gbps", "Tbps"]) : "—";
const stamp = (t, long = false) =>
  new Date(t * 1000).toLocaleString("en-GB", {
    ...(long ? { day: "numeric", month: "short" } : {}),
    hour: "2-digit",
    minute: "2-digit",
    hour12: false,
  });
const svg = (tag, attrs, text = "") => {
  const node = document.createElementNS("http://www.w3.org/2000/svg", tag);
  for (const [k, v] of Object.entries(attrs)) node.setAttribute(k, v);
  if (text) node.textContent = text;
  return node;
};
let period = "1h",
  order = "rx",
  ip = "",
  report,
  statusInfo,
  controller,
  stampMinute = 0,
  latest = true;
let displayed;
function note(id, message) {
  $(id).hidden = !message;
  $(id).textContent = message;
}
function draw() {
  if (!report) return;
  const plot = $("plot"),
    r = report,
    data = r.Series,
    w = $("graph").clientWidth,
    h = $("graph").clientHeight;
  plot.replaceChildren();
  $("tip").hidden = true;
  plot.setAttribute("viewBox", "0 0 " + w + " " + h);
  const values = data.map((d) =>
    d.Minutes ? [(d.RX * 8) / (60 * d.Minutes), (d.TX * 8) / (60 * d.Minutes)] : null,
  );
  const max = Math.max(1, ...values.filter(Boolean).flat()),
    unit = max >= 1e9 ? 1e9 : max >= 1e6 ? 1e6 : max >= 1e3 ? 1e3 : 1;
  const unitLabel = { 1: "bps", 1000: "kbps", 1000000: "Mbps", 1000000000: "Gbps" }[unit];
  const ceiling = Math.ceil((max / unit) * 10) / 10;
  const left = 49,
    right = w - 10,
    top = 23,
    base = h - 31;
  const x = (i) => left + ((right - left) * i) / (values.length - 1);
  const y = (v) => base - (v / unit / ceiling) * (base - top);
  plot.append(svg("text", { x: 0, y: 12, "font-size": 11 }, unitLabel));
  for (let i = 0; i <= 4; i++) {
    const sy = base - (i / 4) * (base - top);
    plot.append(
      svg("line", { x1: left, x2: right, y1: sy, y2: sy, class: "grid" }),
      svg(
        "text",
        { x: left - 8, y: sy + 4, "text-anchor": "end", "font-size": 11 },
        fmt((i * ceiling) / 4, 3),
      ),
    );
  }
  const n = Math.min(8, Math.max(2, Math.floor((right - left) / 92)));
  for (let i = 0; i <= n; i++) {
    const idx = Math.round((i * (data.length - 1)) / n);
    const label =
      r.Step >= 3600
        ? new Date(data[idx].Time * 1000).toLocaleDateString("en-GB", { day: "numeric", month: "short" })
        : stamp(data[idx].Time);
    plot.append(
      svg(
        "text",
        {
          x: x(idx),
          y: h - 10,
          "font-size": 11,
          "text-anchor": i === n ? "end" : i === 0 ? "start" : "middle",
        },
        label,
      ),
    );
  }
  ["r", "t"].forEach((cls, j) => {
    const d = trafficCurve(values.map((v) => v && y(v[j])), x);
    values.forEach((v, i) => {
      if (v && (!values[i + 1] || !values[i - 1]))
        plot.append(svg("circle", { cx: x(i), cy: y(v[j]), r: 3.2, class: "c" + cls }));
    });
    plot.append(svg("path", { class: cls, d }));
  });
  note(
    "empty",
    r.Minutes
      ? ""
      : r.IP
        ? "No saved samples for this IP in this period."
        : "Waiting for a completed minute of matching IPFIX records.",
  );
  const line = svg("line", { y1: top, y2: base, class: "cursor", visibility: "hidden" });
  const markers = ["cr", "ct"].map((cls) =>
    svg("circle", { r: 4.2, class: cls + " sample", visibility: "hidden" }),
  );
  plot.append(line, ...markers);
  plot.onpointermove = plot.onpointerdown = (e) => {
    const dx = e.clientX - plot.getBoundingClientRect().left;
    const i = Math.min(
      data.length - 1,
      Math.max(0, Math.round(((dx - left) / (right - left)) * (data.length - 1))),
    );
    const v = data[i],
      tip = $("tip");
    line.setAttribute("x1", x(i));
    line.setAttribute("x2", x(i));
    line.setAttribute("visibility", "visible");
    markers.forEach((dot, j) => {
      dot.setAttribute("visibility", values[i] ? "visible" : "hidden");
      if (!values[i]) return;
      dot.setAttribute("cx", x(i));
      dot.setAttribute("cy", y(values[i][j]));
    });
    tip.textContent =
      stamp(v.Time, true) +
      " – " +
      stamp(v.Time + r.Step) +
      "\n" +
      (v.Minutes
        ? "↓  " +
          rate(v.RX, v.Minutes) +
          "\n↑  " +
          rate(v.TX, v.Minutes) +
          "\n" +
          v.Minutes +
          " of " +
          r.Step / 60 +
          " min recorded"
        : "No saved observation");
    tip.hidden = false;
    tip.style.left =
      Math.max(0, Math.min(w - tip.offsetWidth, dx < w / 2 ? dx + 12 : dx - tip.offsetWidth - 12)) +
      "px";
  };
  plot.onpointerleave = () => {
    $("tip").hidden = true;
    line.setAttribute("visibility", "hidden");
    markers.forEach((dot) => dot.setAttribute("visibility", "hidden"));
  };
}
new ResizeObserver(draw).observe($("graph"));
function render(r) {
  report = r;
  displayed = { period, order };
  $("scope").textContent = r.IP || "All remote IPs";
  $("subtitle").textContent =
    r.Link +
    " · Average over recorded minutes · " +
    stamp(r.Series[0].Time, true) +
    " – " +
    stamp(r.End, true);
  $("back").hidden = !r.IP;
  $("rx").textContent = rate(r.RX, r.Minutes);
  $("tx").textContent = rate(r.TX, r.Minutes);
  $("dr").textContent = r.Minutes ? bytes(r.RX) + " received" : "From remote IPs";
  $("ur").textContent = r.Minutes ? bytes(r.TX) + " sent" : "To remote IPs";
  $("volume").textContent = r.Minutes ? bytes(r.TX + r.RX) : "—";
  $("coverage").textContent =
    fmt(r.Minutes) + " of " + fmt((r.Step * r.Series.length) / 60) + " min recorded";
  $("interval").textContent =
    (r.Step >= 3600 ? r.Step / 3600 + " hour" : r.Step / 60 + " min") +
    " intervals · Gaps indicate missing observations";
  $("tz").textContent = Intl.DateTimeFormat().resolvedOptions().timeZone;
  const detailed = !!statusInfo.detailBudget;
  const coverage = [];
  if (detailed && r.IP) {
    if (r.DetailError) coverage.push("Could not read detailed history. Showing saved rankings only.");
    if (r.DetailedFrom)
      coverage.push("First full IP record in this range · " + stamp(r.DetailedFrom, true) + ".");
    if (r.Minutes) {
      coverage.push(
        fmt(r.Minutes) + " of " + fmt(r.LinkMinutes) + " recorded uplink minutes available for this IP.",
      );
      if (r.IdleMinutes)
        coverage.push("Zero reported traffic in " + fmt(r.IdleMinutes) + " min.");
      if (r.Minutes < r.LinkMinutes)
        coverage.push("Gaps include older or incomplete minutes without this IP.");
    } else if (r.LinkMinutes) {
      coverage.push("No matching IP in stored records. Older minutes may contain only the top IPs.");
    }
  }
  note("detailInfo", coverage.join(" "));
  $("csv").disabled = !r.Minutes;
  showLeaders();
  const messages = [];
  if (r.Trimmed && !detailed)
    messages.push(
      "Peer totals cover retained minutes only. " +
        fmt(r.Trimmed) +
        " minutes exceeded the per-minute ranking limit.",
    );
  if (r.Overflow)
    messages.push(
      "Incomplete IP records in " + fmt(r.Overflow) +
      " min. This can happen during updates or when the address limit is reached.",
    );
  if (r.PartialRank) messages.push("Address limit reached for the period ranking.");
  if (r.Alerts.length && r.End - r.Latest <= 180)
    messages.push(
      "Threshold " +
        statusInfo.threshold +
        " Mbps reached by " +
        r.Alerts.slice(0, 5)
          .map((p) => p.IP)
          .join(", ") +
        (r.Alerts.length > 5 ? " and " + (r.Alerts.length - 5) + " more" : "") +
        ".",
    );
  note("alert", messages.join(" "));
  draw();
}
function showLeaders() {
  const r = report;
  if (!r) return;
  const rows = latest ? r.LatestTop : r.Top;
  const direction = displayed.order === "rx" ? "download" : "upload";
  const when = r.Latest ? stamp(r.Latest, true) + (r.End - r.Latest > 180 ? " (stale)" : "") : "Waiting";
  $("rankinfo").textContent =
    (latest ? when + " · " + direction + " rate" : "Recorded " + direction + " volume") +
    " · " +
    displayed.period +
    " · Select an IP for its graph";
  $("none").hidden = !!rows.length;
  const table = $("list");
  table.replaceChildren();
  const peaks = ["RX", "TX"].map((key) => Math.max(1, ...rows.map((t) => t[key])));
  rows.forEach((p, i) => {
    const tr = table.insertRow();
    tr.insertCell().textContent = i + 1;
    const btn = document.createElement("button");
    btn.textContent = p.IP;
    btn.onclick = () => focusIP(p.IP);
    tr.insertCell().append(btn);
    if (p.IP === r.IP) tr.className = "chosen";
    ["RX", "TX"].forEach((key, k) => {
      const cell = tr.insertCell();
      const bar = svg("svg", { viewBox: "0 0 100 5", "aria-hidden": "true" });
      bar.append(
        svg("rect", { width: 100, height: 5, rx: 2, fill: "var(--line)" }),
        svg("rect", {
          width: (100 * p[key]) / peaks[k],
          height: 5,
          rx: 2,
          fill: k ? "var(--up)" : "var(--blue)",
        }),
      );
      cell.append(bar, document.createTextNode(latest ? rate(p[key], 1) : bytes(p[key])));
    });
    tr.insertCell().textContent = fmt(p.Minutes) + " min";
  });
}
function focusIP(value) {
  ip = value;
  $("ip").value = value;
  load();
  document.querySelector(".intro").scrollIntoView({ block: "start" });
}
function updateStatus(s) {
  statusInfo = s;
  if (!$("link").options.length) {
    for (const name of s.links) $("link").add(new Option(name, name));
    for (const a of s.pins) $("pins").append(new Option(a, a));
  }
  const live = s.matched && s.now - s.matched < 180;
  const recent = s.last && s.now - s.last < 180;
  const label = live ? "Receiving" : recent ? "No match" : s.last ? "Stale" : "Waiting";
  $("health").className = "badge " + (live ? "live" : "warning");
  $("health").lastChild.textContent = label;
  $("stamp").textContent = s.last
    ? "Last export " + stamp(s.last, true) + " · IPFIX"
    : "Waiting for the router to send IPFIX records";
  $("retention").textContent =
    (s.detailBudget ? "IP history up to " + bytes(s.detailBudget) + " · " : "") +
    "Up to " +
    s.days +
    " days · Top " +
    s.limit +
    " per direction each minute" +
    (s.detailBudget ? " for rankings" : " + " + s.pins.length + " pinned");
  const dl = $("diagnostics");
  dl.replaceChildren();
  for (const [label, value] of Object.entries({
    "IPFIX datagrams": s.packets,
    "Decoded flows": s.records,
    "Other interfaces / excluded": s.unmatched,
    "Missing template sets": s.missing,
    "Unsupported sets": s.unsupported,
    "Malformed messages": s.invalid,
    "Rejected sources": s.rejected,
    "Skipped history writes": s.lost,
    "Summary budget": s.disk + " MiB",
    ...(s.detailBudget ? { "IP history budget": bytes(s.detailBudget) } : {}),
    "IP alert threshold": s.threshold ? s.threshold + " Mbps" : "Off",
  })) {
    const k = document.createElement("dt"),
      v = document.createElement("dd");
    k.textContent = label;
    v.textContent = typeof value === "number" ? fmt(value) : value;
    dl.append(k, v);
  }
  const warnings = [];
  if (s.detailFailed) warnings.push("Detailed IP history unavailable. Check free space and reopen the monitor.");
  if (s.lost) warnings.push("Some history writes failed. Check storage and logs.");
  if (recent && !live)
    warnings.push("No matching flows yet. Check the VLAN ifIndex and IPFIX templates.");
  if (s.last && !recent) warnings.push("No exports in the last 3 minutes. Showing saved history.");
  note("error", warnings.join(" "));
}
async function read(url, signal) {
  const r = await fetch(url, { signal, cache: "no-store" });
  if (!r.ok) throw new Error("HTTP " + r.status + " · " + (await r.text()).slice(0, 100));
  return r.json();
}
async function load(force = true) {
  if (!force && controller) return;
  controller?.abort();
  const c = new AbortController();
  controller = c;
  try {
    const stats = await read("/api/status", c.signal);
    updateStatus(stats);
    const minute = Math.floor(stats.now / 60);
    if (force || stampMinute !== minute) {
      const q = new URLSearchParams({ range: period, order, link: $("link").value, ip });
      const r = await read("/api/report?" + q, c.signal);
      if (c.signal.aborted) return;
      ip = r.IP;
      render(r);
      // The latest minute may still be committing at the boundary.
      stampMinute = stats.now - stats.matched < 60 && r.Latest < r.End - 60 ? 0 : minute;
    }
  } catch (e) {
    if (!c.signal.aborted) {
      note("error", e.message);
      if (report) {
        ip = report.IP;
        period = displayed.period;
        order = displayed.order;
        $("ip").value = ip;
        $("link").value = report.Link;
        mark();
      }
    }
  } finally {
    if (controller === c) controller = null;
  }
}
function mark() {
  document.querySelectorAll("[data-order]").forEach((b) => {
    const active = order === b.dataset.order;
    b.setAttribute("aria-pressed", active);
    b.textContent = (b.dataset.order === "rx" ? "Download" : "Upload") + (active ? " ↓" : "");
  });
  document
    .querySelectorAll("[data-range]")
    .forEach((b) => b.setAttribute("aria-pressed", period === b.dataset.range));
  document
    .querySelectorAll("[data-rank]")
    .forEach((b) => b.setAttribute("aria-pressed", latest === (b.dataset.rank === "minute")));
}
$("lookup").onsubmit = (e) => {
  e.preventDefault();
  focusIP($("ip").value.trim());
};
$("back").onclick = () => focusIP("");
$("link").onchange = () => focusIP("");
$("refresh").onclick = () => load();
$("about").onclick = () => $("aboutBox").showModal();
$("health").onclick = $("details").onclick = () => $("healthBox").showModal();
document.querySelectorAll("[data-range]").forEach(
  (b) =>
    (b.onclick = () => {
      period = b.dataset.range;
      mark();
      load();
    }),
);
document.querySelectorAll("[data-order]").forEach(
  (b) =>
    (b.onclick = () => {
      order = b.dataset.order;
      mark();
      load();
    }),
);
document.querySelectorAll("[data-rank]").forEach(
  (b) =>
    (b.onclick = () => {
      latest = b.dataset.rank === "minute";
      mark();
      showLeaders();
    }),
);
$("csv").onclick = () => {
  if (!report) return;
  const rows = ["start_utc,interval_seconds,recorded_minutes,remote_ip,rx_bytes,tx_bytes"];
  for (const p of report.Series)
    rows.push(
      [
        new Date(p.Time * 1000).toISOString(),
        report.Step,
        p.Minutes,
        report.IP || "ALL",
        p.Minutes ? p.RX : "",
        p.Minutes ? p.TX : "",
      ].join(","),
    );
  const a = document.createElement("a");
  a.href = URL.createObjectURL(new Blob([rows.join("\r\n")], { type: "text/csv" }));
  a.download = "netflow-" + report.Link + "-" + report.End + ".csv";
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 5000);
};
mark();
load();
setInterval(() => {
  if (!document.hidden && $("plot")) load(false);
}, 15000);
