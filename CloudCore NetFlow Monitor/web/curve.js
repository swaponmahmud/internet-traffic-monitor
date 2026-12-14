"use strict";

// Each slot has the same time width. A null starts a gap in the SVG path.
function trafficCurve(points, x) {
  function slope(i) {
    const a = points[i - 1], b = points[i], c = points[i + 1];
    if (a == null) return c - b;
    if (c == null) return b - a;
    const left = b - a, right = c - b;
    // Use one tangent on both sides of a sample. Flatten at reversals
    // and limit its magnitude so controls stay between adjacent values.
    if (Math.sign(left) !== Math.sign(right)) return 0;
    return Math.sign(left) * Math.min(Math.abs(left), Math.abs(right));
  }

  const reach = 0.42;
  let d = "";
  points.forEach((value, i) => {
    if (value == null) return;
    const end = x(i), previous = points[i - 1];
    if (previous == null) {
      d += `M${end} ${value}`;
      return;
    }
    const start = x(i - 1), dx = (end - start) * reach;
    d += `C${start + dx} ${previous + slope(i - 1) * reach} ` +
      `${end - dx} ${value - slope(i) * reach} ${end} ${value}`;
  });
  return d;
}
