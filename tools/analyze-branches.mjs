#!/usr/bin/env node
/**
 * 브랜치 정규화 분석 — 벤더 토큰 치환 후 남는 차이로 템플릿 후보 측정
 */
import { readFileSync, readdirSync, statSync, existsSync } from 'node:fs';
import { join, relative } from 'node:path';

const BASE = process.argv[2]; // branches 디렉터리
const BRANCHES = ['Tusk_Middleware', 'Kuka_Middleware', 'Omron_Middleware', 'Dambach_Middleware'];

// 벤더별 토큰 사전 — 정규화 시 "VENDOR" 등으로 치환
const TOKENS = {
  Tusk_Middleware:    { 'Tusk': 'VENDOR', 'TUSK': 'VENDORUP', 'tusk': 'vendorlc' },
  Kuka_Middleware:    { 'Kuka': 'VENDOR', 'KUKA': 'VENDORUP', 'kuka': 'vendorlc', 'K-MReS': 'SYSNAME' },
  Omron_Middleware:   { 'Omron': 'VENDOR', 'OMRON': 'VENDORUP', 'omron': 'vendorlc' },
  Dambach_Middleware: { 'Dambach': 'VENDOR', 'DAMBACH': 'VENDORUP', 'dambach': 'vendorlc', 'DAMBACH_Middleware': 'PROJ' },
};

function walk(dir) {
  let out = [];
  for (const e of readdirSync(dir)) {
    const p = join(dir, e);
    if (statSync(p).isDirectory()) out.push(...walk(p));
    else out.push(p);
  }
  return out;
}

function normalize(text, branch) {
  let t = text;
  for (const [from, to] of Object.entries(TOKENS[branch])) t = t.split(from).join(to);
  return t;
}

const tuskFiles = walk(join(BASE, 'Tusk_Middleware')).map(f => relative(join(BASE, 'Tusk_Middleware'), f));
const rows = [];

for (const rel of tuskFiles) {
  const contents = {};
  let present = 0;
  for (const b of BRANCHES) {
    const p = join(BASE, b, rel);
    if (existsSync(p)) { contents[b] = readFileSync(p, 'utf8'); present++; }
  }
  if (present < 2) continue;

  const norm = {};
  for (const [b, c] of Object.entries(contents)) norm[b] = normalize(c, b);

  // Tusk 기준으로 다른 브랜치와의 "정규화 후 다른 줄 수" 최대값
  const tuskLines = norm['Tusk_Middleware'].split('\n');
  let maxDiffLines = 0, maxDiffPct = 0;
  for (const b of BRANCHES) {
    if (!norm[b] || b === 'Tusk_Middleware') continue;
    const other = norm[b].split('\n');
    const t = new Set(tuskLines);
    let diff = other.filter(l => !t.has(l)).length;
    // 반대 방향도 확인 (교집합 기준)
    const o = new Set(other);
    const diffRev = tuskLines.filter(l => !o.has(l)).length;
    const d = Math.max(diff, diffRev);
    const total = Math.max(tuskLines.length, other.length);
    if (d > maxDiffLines) { maxDiffLines = d; maxDiffPct = Math.round((d / total) * 100); }
  }

  rows.push({
    file: rel,
    present,
    identical: maxDiffLines === 0,
    normDiffLines: maxDiffLines,
    normDiffPct: maxDiffPct,
  });
}

// 출력: 템플릿 적합도 순
rows.sort((a, b) => a.normDiffLines - b.normDiffLines);
console.log('파일'.padEnd(62), '정규화후 차이줄', '판정');
console.log('-'.repeat(90));
for (const r of rows) {
  const verdict = r.identical ? '★ 완전동일' : r.normDiffPct <= 20 ? '◎ 고템플릿' : r.normDiffPct <= 60 ? '△ 부분' : '✗ 벤더전용';
  console.log(r.file.padEnd(62), String(r.normDiffLines).padStart(8), ' ', verdict);
}
const groups = {
  '완전동일': rows.filter(r => r.identical).length,
  '고템플릿(≤20%)': rows.filter(r => !r.identical && r.normDiffPct <= 20).length,
  '부분(21~60%)': rows.filter(r => r.normDiffPct > 20 && r.normDiffPct <= 60).length,
  '벤더전용(>60%)': rows.filter(r => r.normDiffPct > 60).length,
};
console.log('\n=== 요약 ===');
for (const [k, v] of Object.entries(groups)) console.log(`${k}: ${v}개`);
