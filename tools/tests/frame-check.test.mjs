/**
 * frame-check.mjs 단위 테스트 — Node 내장 test runner (의존성 0)
 * 실행: node --test tools/tests/
 */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

import { loadSpec, parseFrames, decodeField, calcChk, crc16, checkFrame } from '../frame-check.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = join(here, '..', '..');

// ── 테스트용 최소 스펙 (big-endian, xor) ─────────────────────
const testSpec = {
  binaryProtocol: {
    framing: { stx: 0x02, etx: 0x03, chkAlgorithm: 'xor', chkRange: 'TYPE..DATA',
               endianness: 'big', lengthOffset: 2, msgIdOffset: 4 },
    messages: [{
      id: 0x0103, name: 'MachineStatus', direction: 'ACS→MW', lengthMode: 'computed',
      fields: [
        { name: 'seq', offset: 6, length: 1, type: 'u8' },
        { name: 'value', offset: 7, length: 2, type: 'u16' },
      ],
    }],
  },
};
const testCtx = loadSpec(testSpec);

// ── u32 디코드 (P0 버그 회귀 테스트) ─────────────────────────

test('u32 little-endian: [01 02 03 04] → 0x04030201 (버그 재현 방지)', () => {
  // 과거 버그: slice[3]이 중복 사용되어 0x04040404가 나왔다
  const bytes = [0x01, 0x02, 0x03, 0x04];
  assert.equal(decodeField(bytes, { offset: 0, length: 4, type: 'u32' }, false), '67305985'); // 0x04030201
  assert.notEqual(decodeField(bytes, { offset: 0, length: 4, type: 'u32' }, false), '67372676'); // 0x04040404
});

test('u32 big-endian: [01 02 03 04] → 0x01020304', () => {
  assert.equal(decodeField([0x01, 0x02, 0x03, 0x04], { offset: 0, length: 4, type: 'u32' }, true), '16909060');
});

test('u16 little/big-endian', () => {
  const bytes = [0x01, 0x02];
  assert.equal(decodeField(bytes, { offset: 0, length: 2, type: 'u16' }, true), '258');   // 0x0102
  assert.equal(decodeField(bytes, { offset: 0, length: 2, type: 'u16' }, false), '513');  // 0x0201
});

test('u8 / ascii / bcd 디코드', () => {
  assert.equal(decodeField([0x41], { offset: 0, length: 1, type: 'u8' }, true), '65');
  assert.equal(decodeField([0x41, 0x42], { offset: 0, length: 2, type: 'ascii' }, true), '"AB"');
  assert.equal(decodeField([0x12, 0x34], { offset: 0, length: 2, type: 'bcd' }, true), '1234');
});

// ── crc16 (CCITT-FALSE) ─────────────────────────────────────

test('crc16 표준 검증 벡터: "123456789" → 0x29B1', () => {
  const bytes = [...'123456789'].map(c => c.charCodeAt(0));
  assert.equal(crc16(bytes), 0x29B1);
});

test('crc16 빈 입력 → init 값 0xFFFF', () => {
  assert.equal(crc16([]), 0xFFFF);
});

// ── CHK 계산 ────────────────────────────────────────────────

test('CHK xor (TYPE..DATA 기본 범위)', () => {
  // STX=02 TYPE=4d LEN=0b MSG=0103 DATA 6바이트 → TYPE..DATA xor
  const frame = [0x02, 0x4d, 0x0b, 0x01, 0x03, 0xed, 0x01, 0x00, 0x02, 0x01, 0x03, 0x00, 0x01, 0x01, 0xa8, 0x03];
  const seg = frame.slice(1, frame.length - 2); // TYPE..마지막 DATA
  const expected = seg.reduce((a, x) => a ^ x, 0);
  assert.equal(calcChk(frame, testSpec.binaryProtocol.framing), expected);
  assert.equal(calcChk(frame, testSpec.binaryProtocol.framing), 0xa8);
});

test('CHK sum 알고리즘', () => {
  const F = { ...testSpec.binaryProtocol.framing, chkAlgorithm: 'sum' };
  // TYPE..DATA 구간(인덱스 1..5) 합계: 0x10+0x02+0x01+0x03+0x00 = 0x16
  const frame = [0x02, 0x10, 0x02, 0x01, 0x03, 0x00, 0x16, 0x03];
  assert.equal(calcChk(frame, F), 0x16);
});

// ── checkFrame ──────────────────────────────────────────────

function buildFrame({ stx = 0x02, chk } = {}) {
  // 11바이트 computed 프레임: STX TYPE LEN pad MSGID(2@offset4) seq value(2) CHK ETX
  // LEN(6) = 마지막 필드 끝(9) - dataStart(3), 필드: seq@6 u8, value@7 u16
  const b = [stx, 0x01, 0x06, 0x00, 0x01, 0x03, 0x07, 0x00, 0x2A];
  b.push(chk ?? (b.slice(1, b.length).reduce((a, x) => a ^ x, 0)));
  b.push(0x03);
  return b;
}

test('정상 프레임 → fail 0, warn 0', () => {
  const r = checkFrame({ label: 't', line: '', bytes: buildFrame() }, testCtx);
  assert.equal(r.fail, 0, r.findings.join('\n'));
  assert.equal(r.warn, 0, r.findings.join('\n'));
});

test('CHK 손상 → fail 1, "CHK 불일치" 보고', () => {
  const r = checkFrame({ label: 't', line: '', bytes: buildFrame({ chk: 0x00 }) }, testCtx);
  assert.equal(r.fail, 1);
  assert.ok(r.findings.some(m => m.includes('CHK 불일치')));
});

test('STX 불일치 → fail 1', () => {
  const r = checkFrame({ label: 't', line: '', bytes: buildFrame({ stx: 0x55 }) }, testCtx);
  assert.equal(r.fail, 1);
  assert.ok(r.findings.some(m => m.includes('STX 불일치')));
});

test('crc16 스펙: 정상 프레임 통과, 손상 프레임 FAIL', () => {
  const spec16 = {
    binaryProtocol: {
      framing: { stx: 0x02, etx: 0x03, chkAlgorithm: 'crc16', endianness: 'big', lengthOffset: 2, msgIdOffset: 4 },
      messages: [{ id: 0x0103, name: 'M', direction: 'x', lengthMode: 'fixed', totalLength: 12,
                   fields: testSpec.binaryProtocol.messages[0].fields }],
    },
  };
  const ctx16 = loadSpec(spec16);
  const body = [0x02, 0x01, 0x06, 0x00, 0x01, 0x03, 0x07, 0x00, 0x2A]; // STX..DATA (9바이트)
  const crc = crc16(body);
  const good = [...body, (crc >> 8) & 0xFF, crc & 0xFF, 0x03];        // CHK(2, big-endian) + ETX
  const bad = [...good];
  bad[9] ^= 0xFF; // CHK 상위 바이트 손상

  const ok = checkFrame({ label: 't', line: '', bytes: good }, ctx16);
  assert.equal(ok.fail, 0, ok.findings.join('\n'));

  const ng = checkFrame({ label: 't', line: '', bytes: bad }, ctx16);
  assert.equal(ng.fail, 1);
  assert.ok(ng.findings.some(m => m.includes('CHK(crc16) 불일치')));
});

test('fixed 모드: totalLength 불일치 → fail, LEN≠필드합 → warn', () => {
  const fixedSpec = {
    binaryProtocol: {
      framing: testSpec.binaryProtocol.framing,
      messages: [{ id: 0x0103, name: 'M', direction: 'x', lengthMode: 'fixed', totalLength: 20,
                   fields: testSpec.binaryProtocol.messages[0].fields }],
    },
  };
  const ctx = loadSpec(fixedSpec);
  const frame = buildFrame(); // 11바이트 — totalLength 20과 불일치
  frame[2] = 0x09;                                    // LEN을 필드합(6)과 다르게 → warn 트리거
  frame[frame.length - 2] = frame.slice(1, 9).reduce((a, x) => a ^ x, 0); // CHK 재계산 (totalLength만 실패하게)
  const r = checkFrame({ label: 't', line: '', bytes: frame }, ctx);
  assert.equal(r.fail, 1);
  assert.ok(r.findings.some(m => m.includes('lengthMode=fixed')));
  assert.ok(r.findings.some(m => m.includes('문서 오류 패턴')));
});

// ── parseFrames ─────────────────────────────────────────────

test('hex 파싱: 공백/쉼표/0x 접두사/주석/빈 줄', () => {
  const frames = parseFrames('# 주석\n02 4d 0b\n\n0x02,0x4d,0x0b\n');
  assert.equal(frames.length, 2);
  assert.deepEqual(frames[0].bytes, [0x02, 0x4d, 0x0b]);
  assert.deepEqual(frames[1].bytes, [0x02, 0x4d, 0x0b]);
});

// ── 실제 저장소 산출물 회귀 ──────────────────────────────────

test('SampleBot 스펙 + 캡처(actual) → fail 0, warn 0', () => {
  const spec = JSON.parse(readFileSync(join(repoRoot, 'examples/tutorial.middleware-spec.json'), 'utf8'));
  const ctx = loadSpec(spec);
  const lines = readFileSync(join(repoRoot, 'examples/captures/samplebot-tutorial.hex'), 'utf8')
    .split('\n').filter(l => l.trim() && !l.startsWith('#'));
  const first = checkFrame({ label: 'actual', line: lines[0], bytes: parseFrames(lines[0])[0].bytes }, ctx);
  assert.equal(first.fail, 0, first.findings.join('\n'));
  assert.equal(first.warn, 0, first.findings.join('\n'));

  const second = checkFrame({ label: 'actual', line: lines[1], bytes: parseFrames(lines[1])[0].bytes }, ctx);
  assert.equal(second.fail, 0, second.findings.join('\n'));
  assert.equal(second.warn, 0, second.findings.join('\n'));
});

test('SampleBot 캡처 CHK 손상 → fail 1', () => {
  const spec = JSON.parse(readFileSync(join(repoRoot, 'examples/tutorial.middleware-spec.json'), 'utf8'));
  const ctx = loadSpec(spec);
  const line = readFileSync(join(repoRoot, 'examples/captures/samplebot-tutorial.hex'), 'utf8')
    .split('\n').find(l => l.trim() && !l.startsWith('#'));
  const bytes = parseFrames(line)[0].bytes;
  bytes[bytes.length - 2] ^= 0xFF; // CHK 손상
  const r = checkFrame({ label: 'broken', line, bytes }, ctx);
  assert.equal(r.fail, 1);
  assert.ok(r.findings.some(m => m.includes('CHK 불일치')));
});
