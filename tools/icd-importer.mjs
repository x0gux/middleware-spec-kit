#!/usr/bin/env node
/**
 * icd-importer — 인터페이스 정의서(CSV/TSV) → middleware-spec.json 변환기 (update_1.md §3)
 *
 * 현장 엔지니어가 정의서를 스펙 JSON으로 수작업으로 옮기는 병목을 제거한다.
 * 엑셀은 "CSV UTF-8로 저장" 후 입력하면 된다 (의존성 0 유지 — Node 내장 모듈만 사용).
 *
 * 사용법:
 *   node icd-importer.mjs <icd.csv|icd.tsv> <출력.json> [--vendor V] [--system S]
 *                         [--project P] [--namespace N] [--specDoc D] [--force]
 *
 * 열 형식 (첫 행 = 헤더, 순서 무관, 없는 열은 생략 가능):
 *   type        — endpoint | callback | push | model | enum
 *   id          — endpoint/callback/push id · 모델 이름 · 열거형 이름
 *   method      — endpoint/callback (GET/POST/PUT/DELETE)
 *   path        — endpoint/callback/push
 *   group       — endpoint 그룹 (task/storage/map/robot/alarm/container/policy/system)
 *   requestModel / responseModel / paged / payload
 *   kind        — 모델 종류 (request/response/dto/webSocket)
 *   array       — 모델 배열 래퍼 여부 (true → modelRef 사용)
 *   modelRef    — 배열 래퍼가 감쌀 요소 모델
 *   propName / propType / propJson / propDefault / propEnumRef / propModelRef /
 *   propItemType / propRequired / propNullable
 *   enumValue / wireValue — type=enum 행의 값 이름과 원문값
 *   description
 *
 * 종료코드: 0=성공, 1=변환 후 검증 실패, 2=사용법/입력 오류
 */
import { readFileSync, writeFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

// ── CSV/TSV 파싱 (따옴표 인용 지원) ──────────────────────────
export function parseDelimited(text, delimiter) {
  const rows = [];
  let row = [];
  let field = '';
  let inQuotes = false;

  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (inQuotes) {
      if (ch === '"') {
        if (text[i + 1] === '"') { field += '"'; i++; }
        else inQuotes = false;
      } else field += ch;
      continue;
    }
    if (ch === '"') { inQuotes = true; continue; }
    if (ch === delimiter) { row.push(field); field = ''; continue; }
    if (ch === '\n') { row.push(field); rows.push(row); row = []; field = ''; continue; }
    if (ch === '\r') continue;
    field += ch;
  }
  if (field.length > 0 || row.length > 0) { row.push(field); rows.push(row); }
  return rows.filter(r => r.some(c => c.trim().length > 0));
}

function splitLines(text) {
  return text.split(/\r?\n/).filter(l => l.trim().length > 0);
}

/** 파일 확장자/내용으로 구분자를 정하고 헤더+행 객체 배열로 변환 */
export function parseIcd(text, filePath) {
  const firstLine = splitLines(text)[0] ?? '';
  const tabCount = (firstLine.match(/\t/g) ?? []).length;
  const commaCount = (firstLine.match(/,/g) ?? []).length;
  const delimiter = filePath.endsWith('.tsv') || tabCount > commaCount ? '\t' : ',';

  const rows = parseDelimited(text, delimiter);
  if (rows.length < 2) throw new Error('정의서에 헤더 + 데이터 행이 1개 이상 필요합니다.');

  const header = rows[0].map(h => h.trim());
  const unknown = header.filter(h => h && !COLUMNS.has(h));
  const records = rows.slice(1).map(r => {
    const obj = {};
    header.forEach((h, i) => { if (h) obj[h] = (r[i] ?? '').trim(); });
    return obj;
  });
  return { records, unknownColumns: unknown };
}

const COLUMNS = new Set([
  'type', 'id', 'method', 'path', 'group', 'requestModel', 'responseModel', 'paged',
  'payload', 'kind', 'array', 'modelRef', 'propName', 'propType', 'propJson',
  'propDefault', 'propEnumRef', 'propModelRef', 'propItemType', 'propRequired',
  'propNullable', 'enumValue', 'wireValue', 'description',
]);

const parseBool = v => v === 'true' || v === 'TRUE' || v === '1' || v === 'Y' || v === 'y';
const clean = v => (v === undefined || v === null || String(v).trim() === '' ? null : String(v).trim());

/** 파싱된 행 객체 → 스펙 초안 (SpecService.Validate가 통과하는 구조) */
export function buildSpec(records, meta, warnings) {
  const spec = {
    specVersion: '1.0',
    meta: {
      vendorName: meta.vendor,
      systemName: meta.system,
      specDoc: meta.specDoc ?? undefined,
      specDocVerified: false,
      projectName: meta.project ?? undefined,
      rootNamespace: meta.namespace ?? 'Middleware',
    },
    channels: {},
    endpoints: [],
    pushChannels: [],
    callbacks: [],
    models: [],
    enums: [],
  };

  const modelsByName = new Map();
  const enumsByName = new Map();

  for (const [index, rec] of records.entries()) {
    const line = index + 2; // 헤더 포함 행 번호 (엑셀 행 번호와 일치)
    const type = (rec.type ?? '').toLowerCase();

    switch (type) {
      case 'endpoint':
        spec.endpoints.push({
          id: rec.id,
          method: (rec.method ?? 'POST').toUpperCase(),
          path: rec.path,
          ...(rec.group ? { group: rec.group } : {}),
          ...(clean(rec.requestModel) ? { requestModel: rec.requestModel } : {}),
          ...(clean(rec.responseModel) ? { responseModel: rec.responseModel } : {}),
          ...(parseBool(rec.paged) ? { paged: true } : {}),
          ...(rec.description ? { description: rec.description } : {}),
        });
        break;

      case 'callback':
        spec.callbacks.push({
          id: rec.id,
          method: (rec.method ?? 'POST').toUpperCase(),
          path: rec.path,
          requestModel: rec.requestModel ?? '',
          ...(rec.description ? { description: rec.description } : {}),
        });
        break;

      case 'push':
        spec.pushChannels.push({
          id: rec.id,
          path: rec.path,
          requestPayload: rec.payload ?? '',
          ...(clean(rec.responseModel) ? { responseModel: rec.responseModel } : {}),
          ...(rec.description ? { description: rec.description } : {}),
        });
        break;

      case 'model':
      {
        const name = rec.id;
        if (!modelsByName.has(name)) {
          const model = {
            name,
            kind: rec.kind ?? 'request',
            properties: [],
          };
          if (parseBool(rec.array)) {
            model.array = true;
            model.modelRef = rec.modelRef ?? '';
          }
          if (rec.description) model.description = rec.description;
          modelsByName.set(name, model);
          spec.models.push(model);
        }
        if (clean(rec.propName)) {
          const prop = { name: rec.propName, type: rec.propType ?? 'string' };
          if (clean(rec.propJson)) prop.jsonName = rec.propJson;
          if (clean(rec.propEnumRef)) prop.enumRef = rec.propEnumRef;
          if (clean(rec.propModelRef)) prop.modelRef = rec.propModelRef;
          if (clean(rec.propItemType)) prop.itemType = rec.propItemType;
          if (clean(rec.propDefault)) {
            prop.default = rec.propDefault;
            if (rec.propType === 'bool') prop.default = parseBool(rec.propDefault);
            else if (['int', 'long'].includes(rec.propType) && /^-?\d+$/.test(rec.propDefault)) prop.default = Number(rec.propDefault);
            else if (rec.propType === 'double' && /^-?\d+(\.\d+)?$/.test(rec.propDefault)) prop.default = Number(rec.propDefault);
          }
          if (parseBool(rec.propRequired)) prop.required = true;
          if (parseBool(rec.propNullable)) prop.nullable = true;
          if (rec.description) prop.description = rec.description;
          modelsByName.get(name).properties.push(prop);
        }
        break;
      }

      case 'enum':
      {
        const name = rec.id;
        if (!enumsByName.has(name)) {
          const def = { name, values: [] };
          if (rec.description) def.description = rec.description;
          enumsByName.set(name, def);
          spec.enums.push(def);
        }
        if (clean(rec.enumValue)) {
          const wire = clean(rec.wireValue);
          const value = { name: rec.enumValue };
          if (wire !== null) value.wireValue = /^-?\d+$/.test(wire) ? Number(wire) : wire;
          if (rec.description) value.description = rec.description;
          enumsByName.get(name).values.push(value);
        }
        break;
      }

      default:
        warnings.push(`${line}행: 알 수 없는 type "${rec.type}" — 행을 건너뜁니다 (endpoint/callback/push/model/enum)`);
    }
  }

  return spec;
}

// ── 실행 (직접 실행될 때만) ─────────────────────────────────
const isMain = process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href;

if (isMain) {
  const positional = [];
  const flags = {};
  for (let i = 2; i < process.argv.length; i++) {
    const arg = process.argv[i];
    if (arg.startsWith('--')) flags[arg.slice(2)] = process.argv[i + 1] ?? '';
    else positional.push(arg);
  }

  if (positional.length < 2) {
    console.error('사용법: node icd-importer.mjs <icd.csv|icd.tsv> <출력.json> [--vendor V] [--system S] [--project P] [--namespace N] [--specDoc D] [--force]');
    process.exit(2);
  }

  const [inputPath, outputPath] = positional;
  const warnings = [];
  try {
    const text = readFileSync(inputPath, 'utf8').replace(/^\uFEFF/, ''); // BOM 제거
    const { records, unknownColumns } = parseIcd(text, inputPath);
    if (unknownColumns.length > 0)
      warnings.push(`정의되지 않은 열 무시: ${unknownColumns.join(', ')}`);

    const spec = buildSpec(records, {
      vendor: flags.vendor ?? 'UnknownVendor',
      system: flags.system ?? 'Unknown System',
      project: flags.project,
      namespace: flags.namespace,
      specDoc: flags.specDoc,
    }, warnings);

    // 스펙 초안 검증 — 실패해도 초안은 저장한다 (수정 후 재검증용)
    const { validate } = await import('./validate.mjs');
    const errors = [];
    validate(spec, spec, spec, '$', errors);

    if (errors.length > 0 && !flags.force)
      warnings.push(`스펙 초안에 검증 오류 ${errors.length}개 — 수정 후 validate.mjs로 재검증하세요 (--force로 저장 무시):`);

    const json = JSON.stringify(spec, null, 2);
    writeFileSync(outputPath, json + '\n', 'utf8');

    for (const w of warnings) console.log(`⚠ ${w}`);
    for (const e of errors.slice(0, 20)) console.log(`   · ${e}`);
    if (errors.length > 20) console.log(`   · … 외 ${errors.length - 20}건`);

    console.log(`✅ ${inputPath} → ${outputPath}`);
    console.log(`   endpoint ${spec.endpoints.length} · callback ${spec.callbacks.length} · push ${spec.pushChannels.length} · model ${spec.models.length} · enum ${spec.enums.length}`);
    process.exit(errors.length > 0 && !flags.force ? 1 : 0);
  } catch (e) {
    console.error(`❌ 변환 실패: ${e.message}`);
    process.exit(2);
  }
}
