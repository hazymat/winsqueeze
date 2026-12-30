// When a playlist was made. Lyrion writes its dates out in words, in its own language and any of its date styles ("Wednesday, December 30, 2026, 21:36", "Mi, 30. Dez 2026", "2026/12/30(Wed)"), so they are read back here.
// ui: node --experimental-strip-types tools/playlist-dates.mjs checks it
const languages = ['en', 'de', 'uk', 'es', 'fr', 'ja', 'zh', 'pl', 'it', 'nl', 'pt', 'sv', 'cs', 'da', 'nb', 'fi', 'ru', 'hu', 'he']
const english = ['january', 'february', 'march', 'april', 'may', 'june', 'july', 'august', 'september', 'october', 'november', 'december']
const plain = (word: string) => word.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase()
let month_words: Map<string, number> | undefined
function months() {
  if (month_words) return month_words
  const words = new Map<string, number>(), add = (text: string, month: number) => { for (const word of plain(text).match(/\p{L}{3,}/gu) || []) if (!words.has(word)) words.set(word, month) }
  english.forEach((name, month) => { add(name, month); add(name.slice(0, 3), month) })
  // Each month alone and beside a day, as many languages bend the name there
  for (const language of languages) for (let month = 0; month < 12; month++) for (const style of ['long', 'short'] as const) for (const day of [undefined, 'numeric'] as const) try { add(new Date(2026, month, 15).toLocaleDateString(language, { month: style, day }), month) } catch {}
  return month_words = words
}
// The day, as midnight on this device; undefined when it can't be read
export function dayOf(text?: string): number | undefined {
  if (!text) return undefined
  const midnight = (year: number, month: number, day: number) => month >= 0 && month < 12 && day >= 1 && day <= 31 && year > 1970 ? new Date(year, month, day).getTime() : undefined
  const by_number = text.match(/(\d{4})[/-](\d{1,2})[/-](\d{1,2})/)
  if (by_number) return midnight(Number(by_number[1]), Number(by_number[2]) - 1, Number(by_number[3]))
  const year = text.match(/(?<!\d)(\d{4})(?!\d)/) || text.match(/'(\d{2})(?!\d)/), rest = year ? text.replace(year[0], ' ') : '', numbered = rest.match(/(\d{1,2})\s*[月월]/)
  if (!year) return undefined
  const month = numbered ? Number(numbered[1]) - 1 : (plain(rest).match(/\p{L}+/gu) || []).map(word => months().get(word)).find(found => found !== undefined), day = (numbered ? rest.replace(numbered[0], ' ') : rest).match(/\d{1,2}/)
  return month === undefined || !day ? undefined : midnight(Number(year[1]) + (year[1].length === 2 ? 2000 : 0), month, Number(day[0]))
}
// Lyrion's own "added" moves to the last full rescan; the file itself may be older, and is never newer than the playlist it holds
export function madeOn(added?: string, file_changed?: string) { const days = [dayOf(added), dayOf(file_changed)].filter(day => day !== undefined) as number[]; return added && days.length ? Math.min(Math.min.apply(null, days), Date.now()) : undefined }
// How long ago: whole days, months or years, whichever reads best
export function ageOf(made: number, now = Date.now()): { unit: 'day' | 'month' | 'year'; count: number } {
  const today = new Date(now), then = new Date(made), days = Math.max(0, Math.round((new Date(today.getFullYear(), today.getMonth(), today.getDate()).getTime() - new Date(then.getFullYear(), then.getMonth(), then.getDate()).getTime()) / 86400000))
  const months_ago = (today.getFullYear() - then.getFullYear()) * 12 + today.getMonth() - then.getMonth() - (today.getDate() < then.getDate() ? 1 : 0)
  return days < 60 || months_ago < 2 ? { unit: 'day', count: days } : months_ago < 24 ? { unit: 'month', count: months_ago } : { unit: 'year', count: Math.floor(months_ago / 12) }
}
