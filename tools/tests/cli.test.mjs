/**
 * CLI 종료코드 게이트 테스트 — CI에서 실제 커맨드가 게이트로 동작함을 보증
 * 실행: node --test tools/tests/
 */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = join(here, '..', '..');

const node = process.execPath;
const run = (...args) =>
  execFileSync(node, args, { cwd: repoRoot, encoding: 'utf8' });

/** 종료코드 1을 기대하는 실행 — 실패 시 throw된 status를 검사 */
const runExpectFail = (...args) => {
  try {
    execFileSync(node, args, { cwd: repoRoot, encoding: 'utf8', stdio: 'pipe' });
  } catch (e) {
    return e.status;
  }
  return 0;
};

test('validate.mjs — 유효 예제 2건 → 종료코드 0', () => {
  const out = run('tools/validate.mjs', 'schema/middleware-spec.schema.json',
    'examples/tusk.middleware-spec.json', 'examples/kuka.partial.middleware-spec.json');
  assert.match(out, /스펙 유효/);
});

test('validate.mjs — 실패 예제 → 종료코드 1 (CI 게이트)', () => {
  for (const f of ['invalid-identifier.json', 'invalid-enum-method.json', 'invalid-missing-required.json',
                   'invalid-timing-range.json', 'invalid-unknown-property.json', 'invalid-port-format.json']) {
    assert.equal(runExpectFail('tools/validate.mjs', 'schema/middleware-spec.schema.json',
      join('examples/invalid', f)), 1, `${f}는 종료코드 1이어야 함`);
  }
});

test('frame-check.mjs — 실측 캡처(actual) → 종료코드 0', () => {
  const out = run('tools/frame-check.mjs', 'examples/tusk.middleware-spec.json',
    'examples/captures/machinestatus-actual.hex');
  assert.match(out, /PASS 1/);
});

test('frame-check.mjs — CHK 손상 프레임 → 종료코드 1 (CI 게이트)', () => {
  // 실측 프레임의 CHK 바이트를 손상해 FAIL → exit 1 재현
  const line = readFileSync(join(repoRoot, 'examples/captures/machinestatus-actual.hex'), 'utf8')
    .split('\n').find(l => l.trim());
  const bytes = line.trim().split(/\s+/).map(t => parseInt(t, 16));
  bytes[bytes.length - 2] ^= 0xFF; // CHK 손상
  const broken = bytes.map(b => b.toString(16).padStart(2, '0')).join(' ');
  assert.equal(runExpectFail('tools/frame-check.mjs', 'examples/tusk.middleware-spec.json', broken), 1);
});
