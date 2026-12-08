/**
 * validate.mjs 단위 테스트 — Node 내장 test runner (의존성 0)
 * 실행: node --test tools/tests/
 */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, writeFileSync, mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

import { validate, resolveRef, typeOf, findUnsupportedKeywords, validateFile } from '../validate.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = join(here, '..', '..');

const schema = JSON.parse(readFileSync(join(repoRoot, 'schema/middleware-spec.schema.json'), 'utf8'));

function specErrors(spec) {
  const errors = [];
  validate(schema, spec, schema, '$', errors);
  return errors;
}

// ── 기본 요소 ───────────────────────────────────────────────

test('typeOf: integer/number/array/null 구분', () => {
  assert.equal(typeOf(1), 'integer');
  assert.equal(typeOf(1.5), 'number');
  assert.equal(typeOf([]), 'array');
  assert.equal(typeOf(null), 'null');
  assert.equal(typeOf('x'), 'string');
});

test('$ref 해석: $defs 참조와 실패 케이스', () => {
  assert.equal(resolveRef(schema, '#/$defs/endpoint').type, 'object');
  assert.throws(() => resolveRef(schema, 'https://remote/x'), /로컬 참조만 지원/);
  assert.throws(() => resolveRef(schema, '#/no/such/path'), /해석 실패/);
});

// ── 저장소 스키마 기반 회귀 ─────────────────────────────────

test('스키마가 사용하는 키워드는 전부 지원됨 (미지원 키워드 0건)', () => {
  assert.deepEqual(findUnsupportedKeywords(schema), []);
});

test('미지원 키워드(if/then) 탐지 — 조용한 누락 방지', () => {
  const synthetic = {
    type: 'object',
    properties: { a: { type: 'string', minLength: 1, if: { pattern: 'x' }, then: { maxLength: 2 } } },
    $defs: { d: { oneOf: [{ type: 'string' }, { type: 'integer', multipleOf: 2 }] } },
  };
  const found = findUnsupportedKeywords(synthetic);
  assert.deepEqual(found.map(f => f.keyword), ['if', 'then']);
});

// ── 유효 예제 ───────────────────────────────────────────────

test('tusk.middleware-spec.json 유효', () => {
  const errors = validateFile(schema, join(repoRoot, 'examples/tusk.middleware-spec.json'));
  assert.deepEqual(errors, []);
});

test('kuka.partial.middleware-spec.json 유효', () => {
  const errors = validateFile(schema, join(repoRoot, 'examples/kuka.partial.middleware-spec.json'));
  assert.deepEqual(errors, []);
});

// ── 실패 예제 — 각 파일이 의도한 규칙 1건으로 실패하는지 ──

const invalidCases = [
  ['invalid-missing-required.json', '필수 속성 "systemName" 누락'],
  ['invalid-identifier.json', 'pattern ^[A-Za-z][A-Za-z0-9]*$ 미일치'],
  ['invalid-enum-method.json', 'enum ["GET","POST","PUT","DELETE"]에 없음'],
  ['invalid-unknown-property.json', '정의되지 않은 속성 "respoonseModel"'],
  ['invalid-timing-range.json', '50 < minimum(100)'],
  ['invalid-port-format.json', 'anyOf 2개 분기 중 어느 것도 만족하지 않음'],
];

for (const [file, expected] of invalidCases) {
  test(`${file} — 의도한 규칙 1건으로 실패`, () => {
    const errors = validateFile(schema, join(repoRoot, 'examples/invalid', file));
    assert.equal(errors.length, 1, `1건이어야 함: ${errors.join(' | ')}`);
    assert.ok(errors[0].includes(expected), `"${expected}" 기대 — 실제: ${errors[0]}`);
  });
}

// ── 파서 실패 ───────────────────────────────────────────────

test('깨진 JSON → "파일 파싱 실패" 오류 1건', () => {
  const dir = mkdtempSync(join(tmpdir(), 'spec-'));
  const path = join(dir, 'broken.json');
  writeFileSync(path, '{ 깨진 JSON');
  const errors = validateFile(schema, path);
  assert.equal(errors.length, 1);
  assert.ok(errors[0].includes('파일 파싱 실패'));
});

// ── 검증 규칙 상세 ──────────────────────────────────────────

test('enum/추가속성/패턴/타입 위반이 한 스펙에서 모두 잡힘', () => {
  const spec = {
    specVersion: 'not-a-version',           // pattern 위반
    meta: { vendorName: 'V', systemName: 'S', unknown: 1 }, // 추가 속성
    channels: { restListener: { enabled: true, port: true } }, // anyOf 위반
    endpoints: [{ id: 'A', method: 'PATCH', path: 'no-slash' }], // enum + pattern 위반
  };
  const errors = specErrors(spec);
  assert.ok(errors.some(e => e.includes('pattern ^\\d'))); // specVersion 패턴 위반
  assert.ok(errors.some(e => e.includes('정의되지 않은 속성 "unknown"')));
  assert.ok(errors.some(e => e.includes('anyOf')));
  assert.ok(errors.some(e => e.includes('enum')));
  assert.ok(errors.some(e => e.includes('"no-slash"')));
});

test('minItems / maxLength / oneOf 동작', () => {
  const s = {
    type: 'object',
    required: ['list', 'code'],
    properties: {
      list: { type: 'array', minItems: 2, items: { type: 'string' } },
      code: { oneOf: [{ type: 'integer' }, { const: 'auto' }] },
    },
  };
  const errs = [];
  validate(s, { list: ['one'], code: true }, s, '$', errs);
  assert.equal(errs.length, 2);
  assert.ok(errs[0].includes('minItems(2)'));
  assert.ok(errs[1].includes('oneOf 2개 분기 중 0개'));
});
