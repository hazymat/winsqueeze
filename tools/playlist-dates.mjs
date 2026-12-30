// Reads back every date style Lyrion has, in several languages: node --experimental-strip-types tools/playlist-dates.mjs
import { ageOf, dayOf, madeOn } from '../ui/src/lib/playlistDates.ts'
let problems = 0
const same = (what, got, wanted) => { if (got !== wanted) { problems++; console.log(what + ': got ' + got + ', wanted ' + wanted) } }
const day = (year, month, date) => new Date(year, month - 1, date).getTime(), wanted = day(2026, 12, 3)
for (const text of ['Thursday, December 3, 2026, 21:36', 'Thu, Dec 3, 2026, 9:36 PM', "Thu, Dec 3, '26, 21:36", 'Thursday, 3 December 2026, 21.36', 'Donnerstag, 3. Dezember 2026, 21:36', 'Do, 3. Dez 2026, 21:36', 'jeudi 3 décembre 2026, 21h36', '2026/12/03(木), 21:36', '2026-12-03 Thursday, 21:36', '木曜日, 12月 3, 2026, 21:36', 'четвер, 3 грудня 2026, 21:36', 'czwartek, 3 grudnia 2026, 21:36', 'čtvrtek, 3. prosince 2026, 21:36', 'torstai, 3. joulukuuta 2026, 21:36']) same(text, dayOf(text), wanted)
same('March in French', dayOf('mardi 3 mars 2026, 10:00'), day(2026, 3, 3)); same('May in Dutch', dayOf('zondag 3 mei 2026'), day(2026, 5, 3))
for (const text of [undefined, '', 'nonsense', 'Thursday, Smarch 3, 2026']) same(String(text), dayOf(text), undefined)
same('older file wins', madeOn('Thursday, December 3, 2026, 21:36', 'Monday, March 2, 2020, 10:00'), day(2020, 3, 2)); same('no added date', madeOn(undefined, 'Monday, March 2, 2020, 10:00'), undefined)
const now = new Date(2026, 11, 30, 15).getTime(), age = (year, month, date) => { const found = ageOf(day(year, month, date), now); return found.count + ' ' + found.unit }
same('today', age(2026, 12, 30), '0 day'); same('yesterday', age(2026, 12, 29), '1 day'); same('45 days', age(2026, 11, 15), '45 day'); same('months', age(2026, 9, 1), '3 month'); same('years', age(2020, 1, 1), '6 year')
console.log(problems ? problems + ' problems' : 'All dates read'); process.exit(problems ? 1 : 0)
