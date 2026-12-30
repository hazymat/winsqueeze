// What the Playlists page says about each saved playlist (SPEC.md › Browsing): tracks, genres, length, whose music, when it was made and the covers for its collage. Lyrion lists playlists by name alone, so each one's tracks are read once and the result is kept on this PC.
// Every round asks each playlist only for its track count; its tracks are read again when that changed, or after half an hour
import { live } from '../bridge'
import { readSetting, writeSetting } from '../state.svelte'
import { t, tn } from './i18n'
import { ageOf, madeOn } from './playlistDates'

export type PlaylistFacts = { name: string; count: number; seconds: number; genres?: number; covers: string[]; artists: string[]; made?: number; readAt: number }
const staleMs = 30 * 60000, mostCovers = 6, mostArtists = 4
export const facts = $state<{ server: string; lists: Record<string, PlaylistFacts> }>({ server: '', lists: {} })
let round = 0

// The names or covers with the most tracks first, in playlist order when equal
function byCount(values: string[]) { const counts = new Map<string, number>(); for (const value of values) if (value) counts.set(value, (counts.get(value) ?? 0) + 1); return Array.from(counts).sort((first, second) => second[1] - first[1]).map(([value]) => value) }
// Streams have no cover number of their own (it's negative), only a picture's address
const artOf = (track: any) => { const coverId = String(track.artwork_track_id ?? track.coverid ?? ''); return coverId && !coverId.startsWith('-') ? coverId : String(track.artwork_url ?? '') }

// What was kept for this server, at once
export function loadFacts(server: string) {
  if (facts.server === server) return
  round++; let kept: any = null; try { kept = JSON.parse(readSetting('playlistFacts', '')) } catch { }
  facts.server = server; facts.lists = kept?.server === server ? kept.lists ?? {} : {}
}
// One round over the playlists on the page; a new one stops the last
export async function readFacts(playlists: any[]) {
  const thisRound = ++round
  let changed = false
  for (const saved of playlists) {
    const id = String(saved.id), before = facts.lists[id]?.name === saved.playlist ? facts.lists[id] : undefined
    if (before && before.genres !== undefined && Date.now() - before.readAt < staleMs) { const light = await live(['playlists', 'tracks', 0, 1, `playlist_id:${id}`, 'tags:d']); if (thisRound !== round) return; if (!light || Number(light.count) === before.count) continue }
    // The playlist is kept among the tracks, and has its dates there
    const [listed, info] = await Promise.all([live(['playlists', 'tracks', 0, 100000, `playlist_id:${id}`, 'tags:adcJKP']), live(['songinfo', 0, 100, `track_id:${id}`, 'tags:Dn'])])
    if (thisRound !== round) return
    if (!listed) continue
    const tracks = (listed.playlisttracks_loop ?? []) as any[], dates = (info?.songinfo_loop ?? []).reduce((all: any, entry: any) => Object.assign(all, entry), {})
    facts.lists[id] = { name: saved.playlist, count: tracks.length, seconds: tracks.reduce((total, track) => total + Number(track.duration || 0), 0), genres: new Set(tracks.flatMap(track => String(track.genre_ids ?? '').split(',').map(genreId => genreId.trim()).filter(Boolean))).size, covers: byCount(tracks.map(artOf)).slice(0, mostCovers), artists: byCount(tracks.map(track => String(track.artist ?? ''))).slice(0, mostArtists), made: madeOn(dates.addedTime, dates.modificationTime) ?? before?.made, readAt: Date.now() }
    changed = true
  }
  for (const id of Object.keys(facts.lists)) if (!playlists.some(saved => String(saved.id) === id)) { delete facts.lists[id]; changed = true }
  if (changed) writeSetting('playlistFacts', JSON.stringify({ server: facts.server, lists: facts.lists }))
}

export function lengthText(seconds: number) { const minutes = Math.max(1, Math.round(seconds / 60)), hours = Math.floor(minutes / 60); return hours && minutes % 60 === 0 ? t('{hours} h', { hours }) : hours ? t('{hours} h {minutes} min', { hours, minutes: minutes % 60 }) : t('{count} min', { count: minutes }) }
export const sizeText = (known: PlaylistFacts) => [tn(known.count, '{count} track', '{count} tracks'), known.genres ? tn(known.genres, '{count} genre', '{count} genres') : ''].filter(Boolean).join(' · ')
// The play time as blocks, one for each hour, filled as far as it goes. Every playlist has the same number of blocks, enough for the longest (up to 12), so they compare at a glance
export const blocksFor = (longest: number) => Math.min(12, Math.max(3, Math.ceil(longest / 3600)))
export const hourBlocks = (seconds: number, blocks: number) => Array.from({ length: blocks }, (unused, hour) => Math.max(hour ? 0 : 0.12, Math.min(1, seconds / 3600 - hour)))
export function madeText(known: PlaylistFacts) {
  if (!known.made) return ''
  const { unit, count } = ageOf(known.made)
  return unit === 'year' ? tn(count, 'Created {count} year ago', 'Created {count} years ago') : unit === 'month' ? tn(count, 'Created {count} month ago', 'Created {count} months ago') : !count ? t('Created today') : count === 1 ? t('Created yesterday') : tn(count, 'Created {count} day ago', 'Created {count} days ago')
}
