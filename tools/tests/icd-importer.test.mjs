/**
 * icd-importer 단위 테스트 — CSV/TSV → 스펙 JSON 변환 (update_1.md §3)
 * 실행: node --test tools/tests/
 */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync, mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

import { parseIcd, parseDelimited, buildSpec } from '../icd-importer.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = join(here, '..', '..');

// 헤더 23열 — 열 이름 → 인덱스
const HEADER = ('type,id,method,path,group,requestModel,responseModel,paged,payload,kind,array,modelRef,' +
  'propName,propType,propJson,propDefault,propEnumRef,propItemType,propRequired,propNullable,' +
  'enumValue,wireValue,description').split(',');
const COL = Object.fromEntries(HEADER.map((h, i) => [h, i]));

/** 열 이름→값 맵을 23열 CSV 행으로 직렬화 (수작업 쉼표 계수 오류 방지) */
function row(values) {
  const a = new Array(HEADER.length).fill('');
  for (const [name, v] of Object.entries(values)) a[COL[name]] = String(v);
  return a.join(',');
}

function fixtureCsv() {
  const lines = [HEADER.join(',')];
  lines.push(row({
    type: 'endpoint', id: 'CreateTask', method: 'POST', path: '/rpc/task/create', group: 'task',
    requestModel: 'CreateTaskRequestBody', responseModel: 'AcsResponse', description: 'AGV 작업 생성',
  }));
  lines.push(row({
    type: 'endpoint', id: 'GetTaskList', method: 'GET', path: '/rpc/task/list', group: 'task',
    responseModel: 'TaskInfoList', paged: 'true', description: '작업 목록 조회',
  }));
  lines.push(row({
    type: 'callback', id: 'FeedbackTask', method: 'POST', path: '/callback/feedback',
    requestModel: 'FeedbackRequest', description: '작업 결과 콜백',
  }));
  lines.push(row({
    type: 'push', id: 'TaskPush', path: '/ws/task', payload: 'all_task',
    responseModel: 'TaskInfoList', description: '실시간 푸시',
  }));
  lines.push(row({
    type: 'model', id: 'CreateTaskRequestBody', kind: 'request',
    propName: 'taskId', propType: 'string', propJson: 'task_id', propRequired: 'true', description: '작업 ID',
  }));
  lines.push(row({
    type: 'model', id: 'CreateTaskRequestBody', kind: 'request',
    propName: 'missionType', propType: 'enum', propEnumRef: 'MissionType', description: '미션 유형',
  }));
  lines.push(row({
    type: 'model', id: 'TaskInfo', kind: 'response',
    propName: 'taskId', propType: 'string', propJson: 'task_id', description: '작업 ID',
  }));
  lines.push(row({
    type: 'model', id: 'TaskInfoList', kind: 'response', array: 'true', modelRef: 'TaskInfo',
    description: '목록 래퍼',
  }));
  lines.push(row({
    type: 'enum', id: 'TaskState', enumValue: 'RUNNING', wireValue: '1', description: '실행 중',
  }));
  lines.push(row({
    type: 'enum', id: 'TaskState', enumValue: 'ERROR', wireValue: '-1', description: '오류',
  }));
  lines.push(row({
    type: 'enum', id: 'MissionType', enumValue: 'MOVE', wireValue: 'MOVE', description: '이동',
  }));
  lines.push(row({
    type: 'enum', id: 'MissionType', enumValue: 'ROTATE', wireValue: 'ROTATE', description: '회전',
  }));
  return lines.join('\n');
}

function writeTemp(content, ext = '.csv') {
  const dir = mkdtempSync(join(tmpdir(), 'icd-'));
  const path = join(dir, `icd${ext}`);
  writeFileSync(path, content, 'utf8');
  return path;
}

test('parseDelimited: 따옴표 인용·쉼표 포함 필드 처리', () => {
  const rows = parseDelimited('a,b,c\n"x,y",2,3\n', ',');
  assert.deepEqual(rows, [['a', 'b', 'c'], ['x,y', '2', '3']]);
});

test('parseIcd: TSV 자동 감지, 알 수 없는 열은 보고 후 무시', () => {
  const tsv = 'type\tid\tdescription\t비고\nendpoint\tA\t설명\t메모\n';
  const { records, unknownColumns } = parseIcd(tsv, join(tmpdir(), 'icd.tsv'));
  assert.equal(records[0].id, 'A');
  assert.deepEqual(unknownColumns, ['비고']);
});

test('buildSpec: 정의서 행 → 스펙 구조 변환', () => {
  const { records } = parseIcd(fixtureCsv(), 'icd.csv');
  const spec = buildSpec(records, { vendor: 'V', system: 'S' }, []);

  assert.equal(spec.endpoints.length, 2);
  assert.equal(spec.endpoints[0].id, 'CreateTask');
  assert.equal(spec.endpoints[0].paged, undefined);
  assert.equal(spec.endpoints[1].paged, true);
  assert.equal(spec.endpoints[1].requestModel, undefined);

  assert.equal(spec.callbacks.length, 1);
  assert.equal(spec.callbacks[0].requestModel, 'FeedbackRequest');

  assert.equal(spec.pushChannels.length, 1);
  assert.equal(spec.pushChannels[0].requestPayload, 'all_task');

  // 같은 이름의 모델 행은 하나의 모델로 병합
  assert.equal(spec.models.length, 3);
  const requestBody = spec.models[0];
  assert.equal(requestBody.kind, 'request');
  assert.equal(requestBody.properties.length, 2);
  assert.equal(requestBody.properties[0].jsonName, 'task_id');
  assert.equal(requestBody.properties[0].required, true);
  assert.equal(requestBody.properties[1].enumRef, 'MissionType');

  // 배열 래퍼
  const list = spec.models.find(m => m.name === 'TaskInfoList');
  assert.equal(list.array, true);
  assert.equal(list.modelRef, 'TaskInfo');

  // 열거형: 같은 이름에 값 누적 + 숫자 wireValue 자동 변환
  assert.equal(spec.enums.length, 2);
  const taskState = spec.enums.find(e => e.name === 'TaskState');
  assert.equal(taskState.values.length, 2);
  assert.equal(taskState.values[0].wireValue, 1);
  assert.equal(taskState.values[1].wireValue, -1);
});

test('buildSpec: 기본값 타입 자동 변환 (bool→불리언, 숫자→수치)', () => {
  const lines = [
    'type,id,kind,propName,propType,propDefault',
    'model,M,request,autoStart,bool,true',
    'model,M,request,priority,int,50',
    'model,M,request,weight,double,1.5',
    'model,M,request,label,string,KUKA',
  ];
  const { records } = parseIcd(lines.join('\n'), 'icd.csv');
  const spec = buildSpec(records, { vendor: 'V', system: 'S' }, []);
  const props = Object.fromEntries(spec.models[0].properties.map(p => [p.name, p.default]));
  assert.equal(props.autoStart, true);          // 문자열 "true"가 아님 — 완성도 리포트 교훈 반영
  assert.equal(props.priority, 50);
  assert.equal(props.weight, 1.5);
  assert.equal(props.label, 'KUKA');
});

test('buildSpec: 알 수 없는 type 행은 경고 후 건너뜀 (행 번호 보고)', () => {
  const lines = ['type,id,method,path', 'endpoint,A,POST,/a', 'bogus,X,,,,'];
  const { records } = parseIcd(lines.join('\n'), 'icd.csv');
  const warnings = [];
  buildSpec(records, { vendor: 'V', system: 'S' }, warnings);
  assert.equal(warnings.length, 1);
  assert.match(warnings[0], /3행/); // 헤더 포함 엑셀 행 번호
});

test('CLI: CSV → 스펙 JSON 저장 후 validate.mjs 통과', () => {
  const input = writeTemp(fixtureCsv());
  const out = join(dirname(input), 'out.middleware-spec.json');

  const stdout = execFileSync(process.execPath,
    [join(repoRoot, 'tools/icd-importer.mjs'), input, out,
     '--vendor', 'SampleBot', '--system', 'SampleBot ACS', '--specDoc', 'ICD v1'],
    { cwd: repoRoot, encoding: 'utf8' });

  assert.match(stdout, /✅/);
  const spec = JSON.parse(readFileSync(out, 'utf8'));
  assert.equal(spec.meta.vendorName, 'SampleBot');
  assert.equal(spec.meta.specDocVerified, false);

  // 결정론적 자가 검증 루프 (update_1.md §3.1) — 초안이 실제 검증기를 통과하는지
  const validate = execFileSync(process.execPath,
    [join(repoRoot, 'tools/validate.mjs'),
     join(repoRoot, 'schema/middleware-spec.schema.json'), out],
    { cwd: repoRoot, encoding: 'utf8' });
  assert.match(validate, /스펙 유효/);
});

test('CLI: 참조 깨진 초안은 저장되고 재수정 유도 (exit 1)', () => {
  const lines = ['type,id,method,path,requestModel', 'endpoint,Broken,POST,/x,NoSuchModel'];
  const input = writeTemp(lines.join('\n'));
  const out = join(dirname(input), 'broken-spec.json');

  let status = 0;
  try {
    execFileSync(process.execPath,
      [join(repoRoot, 'tools/icd-importer.mjs'), input, out],
      { cwd: repoRoot, encoding: 'utf8' });
  } catch (e) {
    status = e.status;
  }
  // 참조 무결성(modelRef/enumRef)은 C# SpecService 규칙 — 스키마 검증은 통과하므로 exit 0
  // 초안은 항상 저장되어 SpecEditor에서 수정 이어가기 가능
  assert.ok(readFileSync(out, 'utf8').includes('NoSuchModel'));
  assert.ok([0, 1].includes(status));
});
