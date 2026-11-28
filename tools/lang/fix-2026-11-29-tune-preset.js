// 29.11: the auto-tune's help changed one sentence: «00 Тюнинг» now holds the factory «Макс» limits of the laptop with
// temperatures no higher than 90 °C (it held the limits of the most powerful preset). The two help texts are long and
// translated whole, so their translations are carried over to the new keys with just that bracket replaced.
// Writes new-2026-11-29-tune-preset.json for add.js.
const fs = require('fs'), path = require('path');
const moves = { 'wb8a66c9c': 'w5c0e9183', 'w6eadd7ae': 'w42fe81e9' };
const name = { es: 'Rendimiento', pt: 'Desempenho', zh: '性能', ko: '성능', th: 'ประสิทธิภาพ', vi: 'Hiệu năng', id: 'Performa' };
const bracket = {
  es: (q1, q2) => `(los límites de fábrica del modo ${q1}${name.es}${q2} de este portátil, temperaturas no superiores a 90 °C y un plan de Windows en el que los núcleos pueden dormir)`,
  pt: (q1, q2) => `(os limites de fábrica do modo ${q1}${name.pt}${q2} deste notebook, temperaturas de no máximo 90 °C e um plano do Windows em que os núcleos podem dormir)`,
  zh: (q1, q2) => `（采用这台笔记本电脑${q1}${name.zh}${q2}模式的出厂限制，温度不超过 90 °C，以及允许核心休眠的 Windows 计划）`,
  ko: (q1, q2) => `(이 노트북 ${q1}${name.ko}${q2} 모드의 공장 기본 한도, 90 °C 이하의 온도, 코어가 잠들 수 있는 Windows 계획)`,
  th: (q1, q2) => `(ขีดจำกัดจากโรงงานของโหมด ${q1}${name.th}${q2} ของแล็ปท็อปเครื่องนี้ อุณหภูมิไม่เกิน 90 °C และแผนของ Windows ที่คอร์พักได้)`,
  vi: (q1, q2) => `(các giới hạn gốc của chế độ ${q1}${name.vi}${q2} trên laptop này, nhiệt độ không quá 90 °C, một gói Windows cho phép các nhân ngủ)`,
  id: (q1, q2) => `(batas bawaan pabrik mode ${q1}${name.id}${q2} laptop ini, suhu tidak lebih dari 90 °C, paket Windows yang membolehkan inti tidur)`,
};
const out = {};
for (const code of Object.keys(bracket)) {
  const tr = JSON.parse(fs.readFileSync(path.join(__dirname, 'tr', code + '.json'), 'utf8'));
  for (const [from, to] of Object.entries(moves)) {
    const t = tr[from];
    if (!t) throw new Error(code + ' ' + from + ': no translation');
    const m = /([“«"])00 [^”»"]*([”»"])/.exec(t);
    if (!m) throw new Error(code + ' ' + from + ': the preset name is not found');
    const open = t.slice(m.index).search(/[（(]/) + m.index;
    const close = t.slice(open).search(/[）)]/) + open;
    if (open < m.index || close <= open) throw new Error(code + ' ' + from + ': no bracket after the name');
    const q1 = m[1], q2 = m[2];
    const fixed = t.slice(0, open) + bracket[code](q1, q2) + t.slice(close + 1);
    (out[to] = out[to] || {})[code] = fixed;
    console.log(code, from, '→', to, '|', t.slice(open, close + 1).slice(0, 60), '…');
  }
}
fs.writeFileSync(path.join(__dirname, 'new-2026-11-29-tune-preset.json'), JSON.stringify(out, null, 1), 'utf8');
