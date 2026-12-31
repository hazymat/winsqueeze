// Saved playlists the server loses (SPEC.md › Browsing). Lyrion keeps a playlist as a file in its Playlists folder and forgets, at its next scan, any without one: when it can't write there, or the folder moved or is away. The server is never changed for that: a copy of each playlist stays on this PC, and the Playlists page offers to put the lost ones back
import { live, onPlaylistWrite } from '../bridge'
import { app } from '../state.svelte'

type Copy = { id: string; name: string; urls: string[]; dated?: string; datedAt: number; hasFile?: boolean } // hasFile: a playlist without a file gets the present time as its date, so a date that stands still means there is one
export type LostPlaylist = { name: string; urls: string[] }
type Kept = { scan: string; copies: Copy[]; lost: LostPlaylist[] }
export const lostPlaylists = $state<{ server: string; list: LostPlaylist[] }>({ server: '', list: [] })
const roundMs = 30 * 60000, lookMs = 2 * 60000, settledMs = 90000

// In IndexedDB, as a few hundred long playlists don't fit in localStorage
const opened = new Promise<IDBDatabase>((resolve, reject) => { const opening = indexedDB.open('winsqueeze-playlists', 1); opening.onupgradeneeded = () => opening.result.createObjectStore('servers'); opening.onsuccess = () => resolve(opening.result); opening.onerror = () => reject(opening.error) })
opened.catch(() => {})
const ask = async <Value>(mode: IDBTransactionMode, run: (store: IDBObjectStore) => IDBRequest<Value>) => { const database = await opened; return new Promise<Value>((resolve, reject) => { const asked = run(database.transaction('servers', mode).objectStore('servers')); asked.onsuccess = () => resolve(asked.result); asked.onerror = () => reject(asked.error) }) }
const readKept = async (server: string): Promise<Kept> => (await ask('readonly', store => store.get(server))) ?? { scan: '', copies: [], lost: [] }
const writeKept = (server: string, kept: Kept) => ask('readwrite', store => store.put(JSON.parse(JSON.stringify(kept)), server))

// One job at a time, so none works on what another is changing
let jobs: Promise<unknown> = Promise.resolve()
const queued = <Value>(job: () => Promise<Value>) => { const next = jobs.catch(() => {}).then(job); jobs = next; next.catch(() => {}); return next }
// What's deleted here isn't lost, until the copies are up to date again
let writes = 0, writesKept = 0, lastRound = 0
const serverNow = () => app.status?.offline ? '' : String(app.status?.server ?? '')
// The saved playlists, or undefined when the server doesn't answer. An empty list has a count of 0
const listed = async () => { const result = await live(['playlists', 0, 100000, 'tags:u']); return result && (result.playlists_loop || result.count !== undefined) ? (result.playlists_loop ?? []) as any[] : undefined }

// Lost: gone since a scan, without a file as far as known, and no other one without a file came through that scan. Otherwise somebody deleted it
async function look(server: string): Promise<{ playlists: any[]; kept: Kept } | undefined> {
  const status = await live(['serverstatus', 0, 0]); if (!status?.version || Number(status.rescan)) return undefined
  const playlists = await listed(); if (!playlists || serverNow() !== server) return undefined
  const kept = await readKept(server), scan = String(status.lastscan ?? ''), ids = new Set(playlists.map(saved => String(saved.id))), names = new Set(playlists.map(saved => String(saved.playlist)))
  const gone = kept.copies.filter(copy => !names.has(copy.name) && !ids.has(copy.id)), purged = writes === writesKept && !!kept.scan && kept.scan !== scan && !kept.copies.some(copy => !copy.hasFile && ids.has(copy.id))
  const lost = kept.lost.filter(each => !names.has(each.name))
  if (purged) for (const copy of gone) if (!copy.hasFile && copy.urls.length && !lost.some(each => each.name === copy.name)) lost.push({ name: copy.name, urls: copy.urls })
  const changed = scan !== kept.scan || gone.length > 0 || lost.length !== kept.lost.length, next = { scan, copies: kept.copies.filter(copy => !gone.includes(copy)), lost }
  if (changed) await writeKept(server, next)
  lostPlaylists.server = server; lostPlaylists.list = lost
  return { playlists, kept: next }
}
async function copyAll(server: string) {
  const writesBefore = writes, found = await look(server); if (!found) return
  const copies: Copy[] = []
  for (const saved of found.playlists) {
    const id = String(saved.id), name = String(saved.playlist), old = found.kept.copies.find(copy => copy.name === name)
    const [tracks, info] = await Promise.all([live(['playlists', 'tracks', 0, 100000, `playlist_id:${id}`, 'tags:u']), live(['songinfo', 0, 100, `track_id:${id}`, 'tags:n'])])
    if (serverNow() !== server || !(tracks?.playlisttracks_loop || tracks?.count !== undefined)) return
    const dated = (info?.songinfo_loop ?? []).reduce((all: any, entry: any) => Object.assign(all, entry), {}).modificationTime as string | undefined, waited = !!old?.dated && Date.now() - old.datedAt >= settledMs, keepsDate = !!old?.dated && !waited
    copies.push({ id, name, urls: (tracks.playlisttracks_loop ?? []).map((track: any) => track.url).filter(Boolean), dated: keepsDate ? old!.dated : dated, datedAt: keepsDate ? old!.datedAt : Date.now(), hasFile: waited ? !!dated && dated === old!.dated : old?.hasFile })
  }
  await writeKept(server, { scan: found.kept.scan, copies, lost: found.kept.lost }); writesKept = writesBefore; lastRound = Date.now()
}
export const findLost = () => { const server = serverNow(); return server ? queued(() => look(server)) : undefined }

// Copies are taken a little after the start, after every change made here and every half hour; whether the server lost any is looked at every two minutes
export function keepPlaylistCopies() {
  let soon = 0
  const round = () => { const server = serverNow(); if (server) queued<unknown>(() => Date.now() - lastRound >= roundMs || writes !== writesKept || lostPlaylists.server !== server ? copyAll(server) : look(server)) }
  const stopListening = onPlaylistWrite(() => { writes++; clearTimeout(soon); soon = window.setTimeout(round, 3000) })
  const first = window.setTimeout(round, 8000), timer = setInterval(round, lookMs)
  return () => { stopListening(); clearTimeout(soon); clearTimeout(first); clearInterval(timer) }
}

const setLost = (change: (lost: LostPlaylist[]) => LostPlaylist[]) => { const server = lostPlaylists.server; return queued(async () => { const kept = await readKept(server), lost = change(kept.lost); await writeKept(server, Object.assign({}, kept, { lost })); if (lostPlaylists.server === server) lostPlaylists.list = lost }) }
export const forgetLost = (names: string[]) => setLost(lost => lost.filter(each => !names.includes(each.name)))
export const bringLost = (back: LostPlaylist[]) => setLost(lost => lost.concat(back.filter(each => !lost.some(other => other.name === each.name))))
// All or nothing for each: half a one would hold on to the name. False when the server stopped answering; the rest stay on the list
export async function putBack(back: LostPlaylist[]) {
  for (const { name, urls } of back) {
    const playlists = await listed(); if (!playlists) return false
    if (!playlists.some(saved => String(saved.playlist).toLowerCase() === name.toLowerCase())) {
      const made = await live(['playlists', 'new', `name:${name}`]); if (!made?.playlist_id) return false
      for (const url of urls) { const added = await live(['playlists', 'edit', 'cmd:add', `playlist_id:${made.playlist_id}`, `url:${url}`]); if (added && !added.error) continue; await live(['playlists', 'delete', `playlist_id:${made.playlist_id}`]); return false }
    }
    await forgetLost([name])
  }
  return true
}
