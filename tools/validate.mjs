#!/usr/bin/env node
/**
 * middleware-spec 검증기 — 의존성 없음 (Node 내장만 사용)
 *
 * JSON Schema draft 2020-12의 하위집합을 지원:
 *   type, required, properties, additionalProperties, items, enum,
 *   minimum, maximum, minItems, pattern, $ref (#/$defs/...), default
 *
 * 사용법:
 *   node validate.mjs <schema.json> <spec.json> [<spec2.json> ...]
 */
import { readFileSync } from 'node:fs';

// ── $ref 해석기 ─────────────────────────────────────────────
function resolveRef(root, ref) {
  if (!ref.startsWith('#/')) throw new Error(`지원하지 않는 $ref: ${ref} (로컬 참조만 지원)`);
  let node = root;
  for (const seg of ref.slice(2).split('/')) {
    node = node?.[seg.replace(/~1/g, '/').replace(/~0/g, '~')];
    if (node === undefined) throw new Error(`$ref 해석 실패: ${ref}`);
  }
  return node;
}

// ── 타입 검사 ───────────────────────────────────────────────
function typeOf(v) {
  if (v === null) return 'null';
  if (Array.isArray(v)) return 'array';
  if (typeof v === 'number') return Number.isInteger(v) ? 'integer' : 'number';
  return typeof v;
}

const TYPE_OK = {
  object:  v => typeOf(v) === 'object',
  array:   v => typeOf(v) === 'array',
  string:  v => typeof v === 'string',
  integer: v => Number.isInteger(v),
  number:  v => typeof v === 'number' && !Number.isNaN(v),
  boolean: v => typeof v === 'boolean',
  null:    v => v === null,
};

// ── 핵심 검증 ───────────────────────────────────────────────
function validate(schema, data, root, path, errors) {
  if (schema.$ref) {
    return validate(resolveRef(root, schema.$ref), data, root, path, errors);
  }
  if (schema.enum) {
    if (!schema.enum.some(e => JSON.stringify(e) === JSON.stringify(data))) {
      errors.push(`${path}: 값 ${JSON.stringify(data)}이(가) enum ${JSON.stringify(schema.enum)}에 없음`);
      return;
    }
  }
  if (schema.type) {
    const types = Array.isArray(schema.type) ? schema.type : [schema.type];
    const ok = types.some(t => TYPE_OK[t]?.(data));
    if (!ok && !(data === null && types.includes('null'))) {
      errors.push(`${path}: 타입 불일치 — 기대 ${types.join('|')}, 실제 ${typeOf(data)}`);
      return;
    }
  }
  if (typeof data === 'number') {
    if (schema.minimum !== undefined && data < schema.minimum)
      errors.push(`${path}: ${data} < minimum(${schema.minimum})`);
    if (schema.maximum !== undefined && data > schema.maximum)
      errors.push(`${path}: ${data} > maximum(${schema.maximum})`);
  }
  if (typeof data === 'string' && schema.pattern) {
    if (!new RegExp(schema.pattern).test(data))
      errors.push(`${path}: "${data}"이(가) pattern ${schema.pattern} 미일치`);
  }
  if (Array.isArray(data)) {
    if (schema.minItems !== undefined && data.length < schema.minItems)
      errors.push(`${path}: 항목 ${data.length}개 < minItems(${schema.minItems})`);
    if (schema.items)
      data.forEach((item, i) => validate(schema.items, item, root, `${path}[${i}]`, errors));
  }
  if (typeOf(data) === 'object') {
    for (const req of schema.required ?? []) {
      if (!(req in data)) errors.push(`${path}: 필수 속성 "${req}" 누락`);
    }
    if (schema.properties) {
      for (const [key, sub] of Object.entries(schema.properties)) {
        if (key in data) validate(sub, data[key], root, `${path}.${key}`, errors);
      }
    }
    if (schema.additionalProperties === false && schema.properties) {
      for (const key of Object.keys(data)) {
        if (!(key in schema.properties))
          errors.push(`${path}: 정의되지 않은 속성 "${key}" (additionalProperties=false)`);
      }
    } else if (schema.additionalProperties && typeof schema.additionalProperties === 'object') {
      for (const [key, val] of Object.entries(data)) {
        if (!schema.properties || !(key in schema.properties))
          validate(schema.additionalProperties, val, root, `${path}.${key}`, errors);
      }
    }
  }
}

// ── 실행 ────────────────────────────────────────────────────
const [,, schemaPath, ...specPaths] = process.argv;
if (!schemaPath || specPaths.length === 0) {
  console.error('사용법: node validate.mjs <schema.json> <spec.json> [...]');
  process.exit(2);
}

const root = JSON.parse(readFileSync(schemaPath, 'utf8'));
let failed = 0;

for (const p of specPaths) {
  const errors = [];
  try {
    const spec = JSON.parse(readFileSync(p, 'utf8'));
    validate(root, spec, root, '$', errors);
  } catch (e) {
    errors.push(`파일 파싱 실패: ${e.message}`);
  }
  if (errors.length === 0) {
    console.log(`✅ ${p} — 스펙 유효`);
  } else {
    failed++;
    console.log(`❌ ${p} — ${errors.length}개 오류:`);
    for (const e of errors) console.log(`   · ${e}`);
  }
}

process.exit(failed ? 1 : 0);
