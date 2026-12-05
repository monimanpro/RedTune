// 05.12 (the user: «у нас нет их названий, го поправим»): the sound page's hints no longer name the 1176 / LA-2A (the
// buttons are FET-76 / Opto-2A / Vari-Mu), and the «Чужие названия» row in «О программе» is gone. The three hints keep
// their translations with the brand part taken out. Writes new-2026-12-05-no-trademarks.json for add.js.
const fs = require('fs'), path = require('path');
function fnv(s) { let h = 0x811C9DC5; for (let i = 0; i < s.length; i++) { h ^= s.charCodeAt(i); h = Math.imul(h, 0x01000193) >>> 0; } return h.toString(16).padStart(8, '0'); }
const ratio = 'f' + fnv('4, 8, 12 или 20 к 1');
const fet = 'f' + fnv('FET-76: быстрый и плотный, мгновенно ловит пики, при сильном сжатии слегка пачкает');
const opto = 'f' + fnv('Opto-2A (оптика и лампы): мягкий и плавный, для голоса; отпускает в две стадии');
const t = {
  es: ['4, 8, 12 o 20 a 1', 'FET-76: rápido y denso, atrapa los picos al instante, ensucia un poco cuando comprime fuerte', 'Opto-2A (óptica y válvulas): suave y fluido, para la voz; libera en dos etapas'],
  pt: ['4, 8, 12 ou 20 para 1', 'FET-76: rápido e denso, pega os picos na hora, suja um pouco quando comprime forte', 'Opto-2A (óptica e válvulas): suave e fluido, para voz; libera em duas etapas'],
  zh: ['4、8、12 或 20 比 1', 'FET-76：快速而紧密，瞬间抓住峰值，重压缩时略带颗粒感', 'Opto-2A（光电与电子管）：柔和顺滑，适合人声；分两段释放'],
  ko: ['4, 8, 12 또는 20 대 1', 'FET-76: 빠르고 단단하며 피크를 즉시 잡고, 강하게 압축하면 약간 거칠어집니다', 'Opto-2A(광학과 진공관): 부드럽고 매끄러워 목소리에 좋으며 두 단계로 놓아 줍니다'],
  th: ['4, 8, 12 หรือ 20 ต่อ 1', 'FET-76: เร็วและแน่น จับพีคได้ทันที เมื่อบีบแรงจะมีความหยาบเล็กน้อย', 'Opto-2A (ออปติคัลและหลอด): นุ่มนวล เหมาะกับเสียงพูด ปล่อยเป็นสองช่วง'],
  vi: ['4, 8, 12 hoặc 20 trên 1', 'FET-76: nhanh và dày, bắt đỉnh ngay lập tức, hơi sạn khi nén mạnh', 'Opto-2A (quang học và đèn): mềm và mượt, cho giọng nói; nhả theo hai giai đoạn'],
  id: ['4, 8, 12 atau 20 banding 1', 'FET-76: cepat dan padat, menangkap puncak seketika, sedikit kasar saat menekan kuat', 'Opto-2A (optik dan tabung): lembut dan halus, untuk suara; melepas dalam dua tahap'],
};
const out = { [ratio]: {}, [fet]: {}, [opto]: {} };
for (const [c, v] of Object.entries(t)) { out[ratio][c] = v[0]; out[fet][c] = v[1]; out[opto][c] = v[2]; }
fs.writeFileSync(path.join(__dirname, 'new-2026-12-05-no-trademarks.json'), JSON.stringify(out, null, 1), 'utf8');
console.log(ratio, fet, opto);
