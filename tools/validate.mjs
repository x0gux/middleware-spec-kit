#!/usr/bin/env node
/**
 * middleware-spec 검증기 — 의존성 없음 (Node 내장만 사용)
 *
 * JSON Schema draft 2020-12의 하위집합을 지원:
 *   type, required, properties, additionalProperties, items, enum,
 *   minimum, maximum, exclusiveMinimum, exclusiveMaximum, multipleOf,
 *   minLength, maxLength, pattern, const, minItems, maxItems, uniqueItems,
 *   anyOf, oneOf, allOf, $ref (#/$defs/...), default
 *
 * 그 외 미지원 키워드(if/then 등)가 스키마에 있으면
 * "조용히 무시"되지 않도록 실행 전에 경고를 출력한다 (조용한 검증 누락 방지).
 *
 * 사용법:
 *   node validate.mjs <schema.json> <spec.json> [<spec2.json> ...]
 *
 * 테스트: node --test tools/tests/
 */
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

// ── $ref 해석기 ─────────────────────────────────────────────
export function resolveRef(root, ref) {
  if (!ref.startsWith('#/')) throw new Error(`지원하지 않는 $ref: ${ref} (로컬 참조만 지원)`);
  let node = root;
  for (const seg of ref.slice(2).split('/')) {
    node = node?.[seg.replace(/~1/g, '/').replace(/~0/g, '~')];
    if (node === undefined) throw new Error(`$ref 해석 실패: ${ref}`);
  }
  return node;
}

// ── 타입 검사 ───────────────────────────────────────────────
export function typeOf(v) {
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

// ── 미지원 키워드 스캔 (조용한 검증 누락 방지) ───────────────
export const SUPPORTED_KEYWORDS = new Set([
  '$schema', '$id', '$ref', 'title', 'description', 'default',
  'type', 'required', 'properties', 'additionalProperties',
  'items', 'enum', 'const', 'pattern',
  'minimum', 'maximum', 'exclusiveMinimum', 'exclusiveMaximum', 'multipleOf',
  'minLength', 'maxLength', 'minItems', 'maxItems', 'uniqueItems',
  'anyOf', 'oneOf', 'allOf',
  '$defs', 'examples',
]);

/**
 * 스키마 전체를 순회하며 이 검증기가 처리하지 못하는 키워드를 수집한다.
 * 반환: [{ path, keyword }] — path는 "#/properties.meta" 형태
 */
export function findUnsupportedKeywords(schema) {
  const found = [];
  const visit = (node, path) => {
    if (node === null || typeof node !== 'object' || Array.isArray(node)) return;
    // $defs: 정의 이름은 키워드가 아니므로 각 정의 값만 순회
    if (path === '#.$defs') {
      for (const [name, def] of Object.entries(node)) visit(def, `${path}.${name}`);
      return;
    }
    for (const [key, val] of Object.entries(node)) {
      if (key === 'properties') {
        // 속성 이름은 키워드가 아니므로 각 속성 스키마만 순회
        for (const [k, sub] of Object.entries(val)) visit(sub, `${path}.${k}`);
        continue;
      }
      if (key === 'items' || key === 'additionalProperties') {
        if (val && typeof val === 'object' && !Array.isArray(val)) visit(val, `${path}.${key}`);
        continue;
      }
      if (!SUPPORTED_KEYWORDS.has(key)) {
        found.push({ path: path || '#', keyword: key });
        continue; // 미지원 키워드의 하위는 더 볼 필요 없음
      }
      if (val && typeof val === 'object' && !Array.isArray(val)
          && !['enum', 'type', 'pattern', 'const', 'description', 'title', 'default', 'examples'].includes(key)) {
        // $defs 컨테이너에 도달하면 이름이 아닌 정의 값만 순회
        visit(val, key === '$defs' ? `${path}.$defs` : `${path}.${key}`);
      }
    }
  };
  visit(schema, '#');
  return found;
}

// ── 핵심 검증 ───────────────────────────────────────────────
export function validate(schema, data, root, path, errors) {
  if (schema.$ref) {
    return validate(resolveRef(root, schema.$ref), data, root, path, errors);
  }
  if (schema.enum) {
    if (!schema.enum.some(e => JSON.stringify(e) === JSON.stringify(data))) {
      errors.push(`${path}: 값 ${JSON.stringify(data)}이(가) enum ${JSON.stringify(schema.enum)}에 없음`);
      return;
    }
  }
  if (schema.const !== undefined && JSON.stringify(schema.const) !== JSON.stringify(data)) {
    errors.push(`${path}: 값 ${JSON.stringify(data)}이(가) const ${JSON.stringify(schema.const)}와 불일치`);
  }
  if (schema.type) {
    const types = Array.isArray(schema.type) ? schema.type : [schema.type];
    const ok = types.some(t => TYPE_OK[t]?.(data));
    if (!ok && !(data === null && types.includes('null'))) {
      errors.push(`${path}: 타입 불일치 — 기대 ${types.join('|')}, 실제 ${typeOf(data)}`);
      return;
    }
  }
  // 결합 키워드(anyOf/oneOf/allOf) — 각 분기는 임시 배열로 검증해 오류 누수 방지
  if (schema.anyOf) {
    const passes = schema.anyOf.some(sub => {
      const branch = [];
      validate(sub, data, root, path, branch);
      return branch.length === 0;
    });
    if (!passes) errors.push(`${path}: anyOf ${schema.anyOf.length}개 분기 중 어느 것도 만족하지 않음`);
  }
  if (schema.oneOf) {
    const matched = schema.oneOf.filter(sub => {
      const branch = [];
      validate(sub, data, root, path, branch);
      return branch.length === 0;
    }).length;
    if (matched !== 1) errors.push(`${path}: oneOf ${schema.oneOf.length}개 분기 중 ${matched}개 일치 (정확히 1개 필요)`);
  }
  if (schema.allOf) {
    for (const [i, sub] of schema.allOf.entries()) {
      const branch = [];
      validate(sub, data, root, path, branch);
      if (branch.length > 0) errors.push(`${path}: allOf[${i}] 미만족 — ${branch[0]}`);
    }
  }
  if (typeof data === 'number') {
    if (schema.minimum !== undefined && data < schema.minimum)
      errors.push(`${path}: ${data} < minimum(${schema.minimum})`);
    if (schema.maximum !== undefined && data > schema.maximum)
      errors.push(`${path}: ${data} > maximum(${schema.maximum})`);
    if (schema.exclusiveMinimum !== undefined && data <= schema.exclusiveMinimum)
      errors.push(`${path}: ${data} <= exclusiveMinimum(${schema.exclusiveMinimum})`);
    if (schema.exclusiveMaximum !== undefined && data >= schema.exclusiveMaximum)
      errors.push(`${path}: ${data} >= exclusiveMaximum(${schema.exclusiveMaximum})`);
    if (schema.multipleOf !== undefined && (data / schema.multipleOf) % 1 !== 0)
      errors.push(`${path}: ${data}은(는) multipleOf(${schema.multipleOf})의 배수가 아님`);
  }
  if (typeof data === 'string') {
    if (schema.minLength !== undefined && data.length < schema.minLength)
      errors.push(`${path}: 길이 ${data.length} < minLength(${schema.minLength})`);
    if (schema.maxLength !== undefined && data.length > schema.maxLength)
      errors.push(`${path}: 길이 ${data.length} > maxLength(${schema.maxLength})`);
    if (schema.pattern) {
      if (!new RegExp(schema.pattern).test(data))
        errors.push(`${path}: "${data}"이(가) pattern ${schema.pattern} 미일치`);
    }
  }
  if (Array.isArray(data)) {
    if (schema.minItems !== undefined && data.length < schema.minItems)
      errors.push(`${path}: 항목 ${data.length}개 < minItems(${schema.minItems})`);
    if (schema.maxItems !== undefined && data.length > schema.maxItems)
      errors.push(`${path}: 항목 ${data.length}개 > maxItems(${schema.maxItems})`);
    if (schema.uniqueItems && new Set(data.map(x => JSON.stringify(x))).size !== data.length)
      errors.push(`${path}: uniqueItems 위반 — 중복 항목 존재`);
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

/** 파일 1개 검증 — CLI와 테스트 공유. 오류 문자열 배열 반환 */
export function validateFile(schemaRoot, filePath) {
  const errors = [];
  try {
    const spec = JSON.parse(readFileSync(filePath, 'utf8'));
    validate(schemaRoot, spec, schemaRoot, '$', errors);
  } catch (e) {
    errors.push(`파일 파싱 실패: ${e.message}`);
  }
  return errors;
}

// ── 실행 (직접 실행될 때만 — 테스트 import 시에는 건너뜀) ──
const isMain = process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href;

if (isMain) {
  const [,, schemaPath, ...specPaths] = process.argv;
  if (!schemaPath || specPaths.length === 0) {
    console.error('사용법: node validate.mjs <schema.json> <spec.json> [...]');
    process.exit(2);
  }

  const root = JSON.parse(readFileSync(schemaPath, 'utf8'));

  // 미지원 키워드 경고 — "조용한 검증 누락" 방지
  const unsupported = findUnsupportedKeywords(root);
  if (unsupported.length > 0) {
    const shown = unsupported.slice(0, 10)
      .map(u => `${u.keyword}(${u.path})`).join(', ');
    console.log(`⚠ 이 검증기가 처리하지 않는 키워드 ${unsupported.length}곳 — 해당 규칙은 검증되지 않음: ${shown}${unsupported.length > 10 ? ' …' : ''}\n`);
  }

  let failed = 0;

  for (const p of specPaths) {
    const errors = validateFile(root, p);
    if (errors.length === 0) {
      console.log(`✅ ${p} — 스펙 유효`);
    } else {
      failed++;
      console.log(`❌ ${p} — ${errors.length}개 오류:`);
      for (const e of errors) console.log(`   · ${e}`);
    }
  }

  process.exit(failed ? 1 : 0);
}
