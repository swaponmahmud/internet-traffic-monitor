"use strict";
const { test } = require("node:test");
const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { runInNewContext } = require("node:vm");
const source = readFileSync(require.resolve("../web/curve.js"), "utf8");
const path = runInNewContext(source + "\ntrafficCurve");
const x = (i) => 49 + i * 13;
const near = (a, b) => assert.ok(Math.abs(a - b) < 1e-9, `${a} and ${b} differ`);

test("no curves over missing slots, including a measured zero next to a gap", () => {
  assert.equal(path([], x), "");
  assert.equal(path([null, null], x), "");
  assert.equal(path([null, 0, null, 2], x), "M62 0M88 2");
  const d = path([0, 5, null, 6, 8, null, 9], x);
  assert.equal(d.match(/[MC]/g).join(""), "MCMCM");
  assert.doesNotMatch(d, /NaN|Infinity/);
});

test("every sample is exact, tangents agree, and no curve overshoots its endpoints", () => {
  for (const points of [
    [0, 1],
    [0, 0, 0, 0],
    [2, 4, 6, 6, 3, 0, 1],
    [1, 1.01, 200, 0, 0.05, 0.001, 20, 1, 1],
    Array.from({ length: 288 }, (_, i) => (i * 103) % 167),
  ]) {
    const [first, ...segments] = path(points, x).split("C");
    assert.equal(first, `M${x(0)} ${points[0]}`);
    assert.equal(segments.length, points.length - 1);
    let previousTangent;
    segments.forEach((part, i) => {
      const [x1, y1, x2, y2, end, value] = part.trim().split(/\s+/).map(Number);
      assert.equal(value, points[i + 1]);
      assert.equal(end, x(i + 1));
      assert.ok(x(i) < x1 && x1 < x2 && x2 < end);
      const dir = Math.sign(value - points[i]);
      if (!dir) {
        assert.equal(y1, value);
        assert.equal(y2, value);
      } else {
        assert.ok((y1 - points[i]) * dir >= 0 && (y2 - y1) * dir >= 0 && (value - y2) * dir >= 0);
      }
      if (i) near(previousTangent, (y1 - points[i]) / (x1 - x(i)));
      previousTangent = (value - y2) / (end - x2);
      if (i && (points[i] - points[i - 1]) * dir < 0) near(y1, points[i]);
    });
  }
});
