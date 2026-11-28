// 29.11, later: the auto-tune switches to «Свой» + «00 Тюнинг» itself, so the help's «Включите режим «Свой» с этим
// пресетом перед стартом» became «На время подбора программа сама включает режим «Свой» с этим пресетом, а потом
// возвращает прежний режим». The two long help texts carry their translations to the new keys with that sentence
// replaced. Usage: node fix-2026-11-29-tune-auto.js <old key 1> <new key 1> <old key 2> <new key 2>
const fs = require('fs'), path = require('path');
const [o1, n1, o2, n2] = process.argv.slice(2);
const swap = {
  es: [["Activa el modo Personalizado con este preajuste antes de empezar.", "Durante el ajuste, el programa activa por sí mismo el modo Personalizado con este preajuste y después vuelve al modo anterior."],
       ["Activa el modo «Personalizado» con este preajuste antes de empezar.", "Durante el ajuste, el programa activa por sí mismo el modo «Personalizado» con este preajuste y después vuelve al modo anterior."]],
  pt: [["Ative o modo Personalizado com esta predefinição antes de começar.", "Durante o ajuste, o programa ativa sozinho o modo Personalizado com esta predefinição e depois volta ao modo anterior."],
       ["Ative o modo «Personalizado» com essa predefinição antes de começar.", "Durante o ajuste, o programa ativa sozinho o modo «Personalizado» com essa predefinição e depois volta ao modo anterior."]],
  zh: [["开始前请用此预设开启自定义模式。", "调校期间程序会自动用此预设开启自定义模式，结束后恢复原来的模式。"],
       ["开始前请用此预设启用«自定义»模式。", "调校期间程序会自动用此预设启用«自定义»模式，结束后恢复原来的模式。"]],
  ko: [["시작하기 전에 이 프리셋으로 사용자 모드를 켜세요.", "튜닝하는 동안 프로그램이 이 프리셋으로 사용자 모드를 직접 켜고, 끝나면 이전 모드로 되돌립니다."],
       ["시작하기 전에 이 프리셋으로 «사용자» 모드를 켜세요.", "튜닝하는 동안 프로그램이 이 프리셋으로 «사용자» 모드를 직접 켜고, 끝나면 이전 모드로 되돌립니다."]],
  th: [["เปิดโหมดกำหนดเองด้วยพรีเซ็ตนี้ก่อนเริ่ม", "ระหว่างการปรับจูน โปรแกรมจะเปิดโหมดกำหนดเองด้วยพรีเซ็ตนี้เอง แล้วคืนโหมดเดิมเมื่อเสร็จ"],
       ["เปิดโหมด «กำหนดเอง» ด้วยพรีเซ็ตนี้ก่อนเริ่ม", "ระหว่างการปรับจูน โปรแกรมจะเปิดโหมด «กำหนดเอง» ด้วยพรีเซ็ตนี้เอง แล้วคืนโหมดเดิมเมื่อเสร็จ"]],
  vi: [["Hãy bật chế độ Tùy chỉnh với preset này trước khi bắt đầu.", "Trong lúc tinh chỉnh, chương trình tự bật chế độ Tùy chỉnh với preset này và sau đó trả lại chế độ trước."],
       ["Bật chế độ «Tùy chỉnh» với preset này trước khi bắt đầu.", "Trong lúc tinh chỉnh, chương trình tự bật chế độ «Tùy chỉnh» với preset này và sau đó trả lại chế độ trước."]],
  id: [["Nyalakan mode Kustom dengan preset ini sebelum mulai.", "Selama penyetelan, program sendiri menyalakan mode Kustom dengan preset ini lalu mengembalikan mode sebelumnya."],
       ["Aktifkan mode «Kustom» dengan preset ini sebelum mulai.", "Selama penyetelan, program sendiri mengaktifkan mode «Kustom» dengan preset ini lalu mengembalikan mode sebelumnya."]],
};
const out = {};
for (const code of Object.keys(swap)) {
  const tr = JSON.parse(fs.readFileSync(path.join(__dirname, 'tr', code + '.json'), 'utf8'));
  [[o1, n1, 0], [o2, n2, 1]].forEach(([from, to, i]) => {
    const t = tr[from], [a, b] = swap[code][i];
    if (!t || !t.includes(a)) throw new Error(code + ' ' + from + ': the sentence is not there');
    (out[to] = out[to] || {})[code] = t.replace(a, b);
  });
}
fs.writeFileSync(path.join(__dirname, 'new-2026-11-29-tune-auto.json'), JSON.stringify(out, null, 1), 'utf8');
console.log('written for', Object.keys(out).join(', '));
