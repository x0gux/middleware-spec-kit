#!/usr/bin/env node
/**
 * frame-check — 실측 캡처 프레임 vs 스펙 binaryProtocol 대조 검증 도구
 *
 * 목적: "문서를 맹신하지 말고 실장비 캡처로 검증하라" (MachineStatus LEN 사례)
 *  - 실장비에서 캡처한 hex 프레임을 스펙의 binaryProtocol 정의와 대조
 *  - STX/ETX/LEN/CHK 구조 검증 + 메시지 인식 + 필드 디코드 미리보기
 *  - lengthMode=fixed면 총 길이 일치, computed면 LEN vs 필드 합계 불일치 검출
 *  - 전부 통과하면 specDocVerified=true 갱신 근거가 됨
 *
 * 사용법:
 *   node frame-check.mjs <spec.json> <hex문자열 | hex파일...>
 *   hex 형식: 공백/쉼표/개행 허용, 0x 접두사 허용
 *     예: node frame-check.mjs examples/tutorial.middleware-spec.json "02 4D 0B 01 03 ED ..."
 *     예: node frame-check.mjs examples/tutorial.middleware-spec.json capture1.hex capture2.hex
 *
 * 종료코드: 0=전부 통과(경고 포함), 1=FAIL 존재
 *
 * 테스트: node --test tools/tests/  (검증 로직은 전부 export된 순수 함수)
 */
import { readFileSync, existsSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

// ── 스펙 로드 ────────────────────────────────────────────────
/** 스펙 JSON → 검증 컨텍스트. CLI와 테스트가 공유한다. */
export function loadSpec(json) {
  const proto = json.binaryProtocol;
  if (!proto) throw new Error('스펙에 binaryProtocol 섹션이 없습니다.');
  const F = proto.framing;
  return {
    proto,
    framing: F,
    lengthOffset: F.lengthOffset ?? 2,
    msgIdOffset: F.msgIdOffset ?? 4,
    byId: new Map(proto.messages.map(m => [m.id, m])),
  };
}

// ── hex 파싱 (문자열이면 1프레임, 파일이면 줄당 1프레임) ────
export function parseFrames(input) {
  const text = existsSync(input) ? readFileSync(input, 'utf8') : input;
  const label = existsSync(input) ? input : '(인자 hex)';
  return text.split('\n')
    .map(l => l.trim())
    .filter(l => l && !l.startsWith('#'))
    .map(l => ({
      label,
      line: l,
      bytes: l.replace(/0x/gi, '').split(/[\s,]+/).filter(Boolean)
              .map(t => parseInt(t, 16)).filter(n => !Number.isNaN(n)),
    }));
}

// ── crc16 (CCITT-FALSE: poly 0x1021, init 0xFFFF) ───────────
/** 표준 검증 벡터: crc16ccitt('123456789') === 0x29B1 */
export function crc16(bytes, init = 0xFFFF) {
  let crc = init;
  for (const byte of bytes) {
    crc ^= byte << 8;
    for (let i = 0; i < 8; i++)
      crc = (crc & 0x8000) ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
  }
  return crc >>> 0;
}

// ── 필드 디코드 ──────────────────────────────────────────────
export function decodeField(b, f, bigEndian) {
  const slice = b.slice(f.offset, f.offset + f.length);
  switch (f.type) {
    case 'u8':  return String(slice[0]);
    case 'u16': return String(bigEndian ? (slice[0] << 8) | slice[1] : (slice[1] << 8) | slice[0]);
    case 'u32': return String(bigEndian
      ? ((slice[0] << 24) | (slice[1] << 16) | (slice[2] << 8) | slice[3]) >>> 0
      : ((slice[3] << 24) | (slice[2] << 16) | (slice[1] << 8) | slice[0]) >>> 0);
    case 'ascii': return `"${String.fromCharCode(...slice).replace(/[^\x20-\x7E]/g, '.')}"`;
    case 'bcd':   return slice.map(x => x.toString(16).padStart(2, '0')).join('');
    default:      return slice.map(x => x.toString(16).padStart(2, '0').toUpperCase()).join(' ');
  }
}

// ── CHK 계산 ────────────────────────────────────────────────
export function calcChk(b, framing) {
  const F = framing;
  const lengthOffset = F.lengthOffset ?? 2;
  const range = (F.chkRange ?? 'TYPE..DATA').toUpperCase();
  let start = 1, end = b.length - 3;               // 기본: TYPE..마지막 DATA (CHK/ETX 제외)
  if (range.startsWith('STX')) start = 0;
  if (range === 'DATA') start = lengthOffset + 1;
  const seg = b.slice(start, end + 1);
  if ((F.chkAlgorithm ?? 'xor') === 'sum') return seg.reduce((a, x) => (a + x) & 0xFF, 0);
  return seg.reduce((a, x) => a ^ x, 0);           // 기본 xor
}

// ── 프레임 1개 검증 ─────────────────────────────────────────
export function checkFrame(fr, ctx) {
  const { framing: F, lengthOffset, msgIdOffset, byId } = ctx;
  const out = { findings: [], fail: 0, warn: 0 };
  const ok   = m => out.findings.push(`  ✓ ${m}`);
  const bad  = m => { out.findings.push(`  ✗ ${m}`); out.fail++; };
  const warn = m => { out.findings.push(`  ⚠ ${m}`); out.warn++; };

  const b = fr.bytes;
  const hex = n => '0x' + n.toString(16).padStart(2, '0').toUpperCase();
  const bigEndian = (F.endianness ?? 'big') === 'big';

  if (b.length < 5) { bad(`프레임이 너무 짧음 (${b.length}바이트, 최소 5)`); return out; }

  // 1) STX / ETX
  if (b[0] !== F.stx) bad(`STX 불일치 — 첫 바이트 ${hex(b[0])}, 스펙 ${hex(F.stx)}`);
  else ok(`STX ${hex(b[0])}`);
  if (b[b.length - 1] !== F.etx) bad(`ETX 불일치 — 마지막 바이트 ${hex(b[b.length - 1])}, 스펙 ${hex(F.etx)}`);
  else ok(`ETX ${hex(b[b.length - 1])}`);

  // 2) 최대 길이
  if (b.length > (F.maxFrameSize ?? 255)) bad(`프레임 ${b.length}바이트 > maxFrameSize ${F.maxFrameSize}`);

  // 3) 메시지 인식 (MSG_ID: msgIdOffset부터 2바이트, endianness 적용)
  const msgId = bigEndian ? (b[msgIdOffset] << 8) | b[msgIdOffset + 1]
                          : (b[msgIdOffset + 1] << 8) | b[msgIdOffset];
  const msg = byId.get(msgId);
  const typeByte = b[1];
  if (!msg) {
    warn(`미정의 MSG_ID ${msgId} (0x${msgId.toString(16).toUpperCase()}) — TYPE=0x${typeByte.toString(16).toUpperCase()}. 스펙에 메시지 추가 필요?`);
  } else {
    ok(`메시지 인식: ${msg.name} (MSG_ID ${msgId}, ${msg.direction}, ACK=${msg.ack ?? 'none'})`);
  }

  // 4) 길이 검증 — 이 도구의 핵심 (MachineStatus LEN 사례)
  const lenByte = b[lengthOffset];
  if (msg?.lengthMode === 'fixed') {
    if (b.length !== msg.totalLength)
      bad(`lengthMode=fixed — 실측 ${b.length}바이트 ≠ 스펙 totalLength ${msg.totalLength}`);
    else ok(`lengthMode=fixed — 총 ${msg.totalLength}바이트 일치`);
    // LEN 바이트와 필드 합계의 교차 검증은 참고 정보로만
    const fieldEnd = Math.max(...msg.fields.map(f => f.offset + f.length), 0);
    const fieldLen = fieldEnd - (lengthOffset + 1);
    if (lenByte !== fieldLen)
      warn(`LEN 바이트 ${hex(lenByte)} ≠ 필드 합계 ${hex(fieldLen)} — 문서 오류 패턴(MachineStatus LEN 사례). fixed 모드라 처리에는 영향 없음`);
  } else if (msg) {
    const dataStart = lengthOffset + 1;
    const trailer = 2;                              // CHK + ETX
    const expectedTotal = dataStart + lenByte + trailer;
    const fieldEnd = Math.max(...msg.fields.map(f => f.offset + f.length), 0);
    const fieldTotal = fieldEnd + trailer;
    if (b.length !== expectedTotal)
      bad(`길이 불일치 — 실측 ${b.length}바이트, LEN(${hex(lenByte)}) 기준 계산 ${expectedTotal}바이트`);
    else ok(`LEN 기준 총 길이 일치 (${b.length}바이트)`);
    if (fieldTotal !== expectedTotal)
      warn(`LEN(${hex(lenByte)}) ≠ 필드 정의 합계(${fieldTotal - trailer}=${hex(fieldTotal - trailer)}) — 문서 LEN 오류 가능성 (MachineStatus 사례와 동일 패턴)`);
    else ok(`LEN = 필드 정의 합계 일치`);
  }

  // 5) CHK
  if (F.chkAlgorithm === 'crc16') {
    // crc16/CCITT-FALSE — CHK 2바이트(마지막 ETX 바로 앞)를 endianness에 따라 대조
    const expect = crc16(b.slice(0, b.length - 3)); // CHK 2바이트 + ETX 1바이트 직전까지 (STX..DATA)
    const lo = b[b.length - 3], hi = b[b.length - 2];
    const actual = bigEndian ? (lo << 8) | hi : (hi << 8) | lo;
    if (actual !== expect) bad(`CHK(crc16) 불일치 — 프레임 ${hex(actual)}, 계산 ${hex(expect)} (CCITT-FALSE)`);
    else ok(`CHK(crc16) ${hex(actual)} 일치 (CCITT-FALSE, 범위 STX..DATA)`);
  } else {
    const actual = b[b.length - 2];
    const expect = calcChk(b, F);
    if (actual !== expect) bad(`CHK 불일치 — 프레임 ${hex(actual)}, 계산 ${hex(expect)} (${F.chkAlgorithm ?? 'xor'})`);
    else ok(`CHK ${hex(actual)} 일치 (${F.chkAlgorithm ?? 'xor'}, 범위 ${F.chkRange ?? 'TYPE..DATA'})`);
  }

  // 6) 필드 디코드 미리보기
  if (msg && b.length >= 8) {
    const rows = msg.fields.map(f => {
      const val = f.offset + f.length <= b.length ? decodeField(b, f, bigEndian) : '(범위 초과)';
      return `      ${f.name.padEnd(12)} @${String(f.offset).padStart(2)} +${f.length}  ${val}${f.description ? '   — ' + f.description : ''}`;
    });
    out.findings.push(rows.join('\n'));
  }

  return out;
}

// ── 실행 (직접 실행될 때만 — 테스트 import 시에는 건너뜀) ──
const isMain = process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href;

if (isMain) {
  const [, , specPath, ...inputs] = process.argv;
  if (!specPath || inputs.length === 0) {
    console.error('사용법: node frame-check.mjs <spec.json> <hex문자열 | hex파일...>');
    process.exit(2);
  }

  const spec = JSON.parse(readFileSync(specPath, 'utf8'));
  const ctx = loadSpec(spec);

  const frames = inputs.flatMap(parseFrames);
  if (frames.length === 0) { console.error('검증할 프레임이 없습니다.'); process.exit(2); }

  let totalFail = 0, totalWarn = 0, totalOk = 0;
  console.log(`스펙: ${specPath} — ${ctx.proto.messages.length}개 메시지, CHK=${ctx.framing.chkAlgorithm ?? 'xor'}, ${ctx.framing.endianness ?? 'big'}-endian\n`);

  for (const fr of frames) {
    if (fr.bytes.length === 0) continue;
    const r = checkFrame(fr, ctx);
    totalFail += r.fail; totalWarn += r.warn;
    if (r.fail === 0) totalOk++;
    const verdict = r.fail > 0 ? '❌ FAIL' : r.warn > 0 ? '⚠️  WARN' : '✅ PASS';
    console.log(`${verdict}  ${fr.label}${fr.label === '(인자 hex)' ? '' : ':' + fr.line.slice(0, 60) + (fr.line.length > 60 ? '…' : '')}`);
    console.log(r.findings.join('\n'));
    console.log('');
  }

  console.log('─'.repeat(60));
  console.log(`결과: ${frames.length}개 프레임 — PASS ${totalOk} / WARN+ ${totalWarn}건 / FAIL ${totalFail}건`);
  if (totalFail === 0) {
    console.log(totalWarn === 0
      ? '✅ 스펙 문서가 실측과 일치합니다 — specDocVerified=true 갱신 근거 충족.'
      : '⚠️  경고가 있습니다 — 위 내용을 스펙에 반영한 뒤 specDocVerified=true로 갱신하세요.');
  }
  process.exit(totalFail > 0 ? 1 : 0);
}
