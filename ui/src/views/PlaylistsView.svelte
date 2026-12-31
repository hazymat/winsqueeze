<script lang="ts">
  import { t, tn } from '../lib/i18n'
  import PinButton from '../parts/PinButton.svelte'
  import PageHead from '../parts/PageHead.svelte'
  import ViewModes from '../parts/ViewModes.svelte'
  import Dropdown from '../parts/Dropdown.svelte'
  import CoverMosaic from '../parts/CoverMosaic.svelte'
  import { facts, loadFacts, readFacts, sizeText, lengthText, madeText, blocksFor, hourBlocks } from '../lib/playlistFacts.svelte'
  import { bringLost, findLost, forgetLost, lostPlaylists, putBack } from '../lib/playlistCopies.svelte'
  import { untrack } from 'svelte'
  import { live, artUrl } from '../bridge'
  import { app, ui, openView, toast, formatTime, newPlaylist, playlist, readSetting, writeSetting } from '../state.svelte'
  import { sortable, planMoves, blockOrder } from '../lib/sortable'
  import { selectable } from '../lib/selectable.svelte'
  import { browseActions, deletePlaylists } from '../lib/browseActions'
  import { isSelected, rowClick, selectOnHold, selection, type SelectionAction } from '../lib/selection.svelte'
  // Lyrion's saved playlists, read live (small, and other controllers change them)
  let { playlistId = '', title = '' }: { playlistId?: string; title?: string } = $props()
  let items = $state<any[]>([])
  let loading = $state(true)
  async function load() {
    loading = true
    const result = playlistId ? await live(['playlists', 'tracks', 0, 1000, `playlist_id:${playlistId}`, 'tags:adlcu']) : await live(['playlists', 0, 1000, 'tags:u'])
    items = (playlistId ? result?.playlisttracks_loop : result?.playlists_loop) ?? []
    loading = false
  }
  const serverName = $derived(String(app.status?.server ?? ''))
  $effect(() => { playlistId; serverName; untrack(load) })
  // The list keeps itself up to date while it's open (playlists are made on other devices too), and at once when the builder closes. A failed or unchanged reading leaves it as it is
  async function refresh() {
    if (document.hidden) return
    const result = await live(['playlists', 0, 1000, 'tags:u']), fresh = result?.playlists_loop ?? (result?.count !== undefined ? [] : undefined) // none left: only a count of 0
    if (fresh && !playlistId && !loading && JSON.stringify(fresh) !== JSON.stringify(items)) items = fresh
  }
  $effect(() => { if (playlistId) return; playlist.open; untrack(refresh); const timer = setInterval(refresh, 5000); document.addEventListener('visibilitychange', refresh); return () => { clearInterval(timer); document.removeEventListener('visibilitychange', refresh) } })
  // Playlists the server forgot at a scan: put back from the copies on this PC, or let go
  $effect(() => { if (playlistId || !serverName) return; items; untrack(() => { if (!loading) findLost() }) })
  const lost = $derived(lostPlaylists.server === serverName ? lostPlaylists.list : [])
  let puttingBack = $state(false)
  const lostLabel = (back: { name: string }[]) => back.length === 1 ? back[0].name : tn(back.length, '{count} playlist', '{count} playlists')
  async function putBackLost() {
    if (puttingBack) return
    puttingBack = true
    const back = $state.snapshot(lost), done = await putBack(back)
    puttingBack = false; await refresh(); toast(done ? t('Put back {what}', { what: lostLabel(back) }) : t('Lyrion isn\'t answering'))
  }
  function letGo() { const back = $state.snapshot(lost); forgetLost(back.map(each => each.name)); toast(t('Dismissed {what}', { what: lostLabel(back) }), () => bringLost(back)) }
  // Tiles, cards or a list, and their order, remembered on this PC. The details (covers, length, age) fill in by themselves
  let layout = $state(readSetting('playlistLayout', 'tiles')), sort = $state(readSetting('playlistSort', 'name'))
  const setLayout = (value: string) => { layout = value; writeSetting('playlistLayout', value) }, setSort = (value: string) => { sort = value; writeSetting('playlistSort', value) }
  const sorts: [string, string][] = [['name', t('Name')], ['made', t('Newest')], ['seconds', t('Longest')], ['count', t('Most tracks')]]
  $effect(() => { if (playlistId || !serverName) return; items; playlist.open; untrack(() => { loadFacts(serverName); if (!loading) readFacts(items) }) })
  const factsOf = (item: any) => { const known = facts.lists[String(item.id)]; return known?.name === item.playlist ? known : undefined }
  const plain = (text: string) => (text ?? '').toLowerCase()
  const shown = $derived(ui.search.length >= 2 ? items.filter(item => plain(item.playlist ?? item.title).includes(plain(ui.search))) : items)
  const listed = $derived.by(() => { if (playlistId) return []; const sizeOf = (item: any) => sort === 'name' ? 0 : factsOf(item)?.[sort as 'made' | 'seconds' | 'count'] ?? 0; return shown.slice().sort((first, second) => sizeOf(second) - sizeOf(first) || String(first.playlist).localeCompare(String(second.playlist), undefined, { sensitivity: 'base', numeric: true })) })
  const blocks = $derived(blocksFor(listed.reduce((longest, item) => Math.max(longest, factsOf(item)?.seconds ?? 0), 0)))
  const totalSeconds = $derived(items.reduce((total, item) => total + Number(item.duration || 0), 0))
  async function play(id: string, name: string, start = 0) { await live(['playlistcontrol', 'cmd:load', `playlist_id:${id}`], true); if (start) await live(['playlist', 'index', start], true); toast(t('Playing {items}', { items: name })) }
  // Editing a saved playlist on the server: reorder and remove, each with Undo
  const scope = 'playlist'
  const keys = $derived(items.map((item, index) => String(index)))
  async function applyOrder(finalOrder: number[], label: string, undoable = true) {
    const before = items.slice(); items = finalOrder.map(index => before[index])
    for (const [from, to] of planMoves(before.map((item, index) => index), finalOrder)) await live(['playlists', 'edit', 'cmd:move', `playlist_id:${playlistId}`, `index:${from}`, `toindex:${to}`])
    if (undoable) toast(label, () => applyOrder(finalOrder.map((unused, index) => finalOrder.indexOf(index)), t('Order restored'), false), 6000, { redo: () => applyOrder(finalOrder, label, false) })
  }
  function onMove(from: number, to: number) {
    const selected = selection.scope === scope ? selection.keys.map(Number) : []
    const order = blockOrder(items.length, selected.includes(from) ? selected : [from], from, to)
    applyOrder(order, t('Moved in {playlist}', { playlist: title }))
    if (selected.includes(from)) selection.keys = selected.map(index => String(order.indexOf(index)))
  }
  async function remove(indexKeys: string[]) {
    const indexes = indexKeys.map(Number).sort((first, second) => second - first), removed = indexes.map(index => ({ index, item: items[index] }))
    items = items.filter((item, index) => !indexes.includes(index))
    for (const index of indexes) await live(['playlists', 'edit', 'cmd:delete', `playlist_id:${playlistId}`, `index:${index}`])
    toast(removed.length === 1 ? t('Removed “{title}” from {playlist}', { title: removed[0].item?.title, playlist: title }) : t('Removed {count} tracks from {playlist}', { count: removed.length, playlist: title }), async () => {
      for (const { index, item } of removed.slice().reverse()) { if (!item?.url) continue; await live(['playlists', 'edit', 'cmd:add', `playlist_id:${playlistId}`, `url:${item.url}`]); const count = items.length + 1; await live(['playlists', 'edit', 'cmd:move', `playlist_id:${playlistId}`, `index:${count - 1}`, `toindex:${index}`]) ; items = items.slice(0, index).concat([item], items.slice(index)) }
    }, 6000, { redo: async () => { items = items.filter((item, index) => !indexes.includes(index)); for (const index of indexes) await live(['playlists', 'edit', 'cmd:delete', `playlist_id:${playlistId}`, `index:${index}`]) } })
  }
  const actions: SelectionAction[] = [
    { label: t('Play from here'), single: true, key: 'Enter', run: indexKeys => play(playlistId, title, Number(indexKeys[0])) },
    { label: t('Track info'), run: indexKeys => { ui.trackInfo = indexKeys.map(Number).sort((first, second) => first - second).map(index => Number(items[index]?.id)).filter(id => id > 0) } },
    { label: t('Remove from playlist'), key: 'Delete', danger: true, run: remove }
  ]
  const listActions = browseActions('playlist').concat([{ label: t('Delete'), key: 'Delete', danger: true, run: keys => deletePlaylists(keys, load) }])
  const edit = () => newPlaylist(title, items.map(item => ({ id: Number(item.id), title: item.title, artist: item.artist ?? '', duration: Number(item.duration || 0) })))
</script>

{#if playlistId}
  <PageHead title={title ?? ''} detail={tn(items.length, '{count} track', '{count} tracks') + ' · ' + formatTime(totalSeconds)}>{#snippet titleExtra()}<PinButton view={{ kind: 'playlist', key: playlistId, title }} />{/snippet}<button class="primary" onclick={() => play(playlistId, title)}>{t('Play')}</button><button class="ghost" onclick={edit}>{t('Edit as new playlist')}</button></PageHead>
  <div class="list" use:sortable={{ onMove, onHold: index => selectOnHold(scope, String(index), actions, 'track'), group: index => selection.scope === scope && selection.keys.includes(String(index)) ? selection.keys.map(Number) : [index], enabled: ui.search.length < 2 }}>
  {#each shown as item, index (index + ':' + item.id)}
    <button data-sort-row class="row" class:selected={isSelected(scope, String(index))} onclick={(event) => { if (!rowClick(event, scope, String(index), keys, actions, 'track')) play(playlistId, title, index) }}>
      {#if item.coverid}<img src={artUrl(item.coverid, 80)} alt="" loading="lazy" />{:else}<span class="glyph">♪</span>{/if}
      <span class="text"><span>{item.title}</span><span class="quiet">{item.artist}{item.album ? ` · ${item.album}` : ''}</span></span>
      <span class="quiet">{formatTime(Number(item.duration))}</span>
    </button>
  {/each}
  </div>
{:else}
  <PageHead title={t('Playlists')} detail={items.length ? t('{count} saved', { count: items.length }) : ''}><Dropdown label={t('Sort')} value={sort} options={sorts} onchange={setSort} /><ViewModes mode={layout} onchange={setLayout} /></PageHead>
  {#if lost.length}<div class="lost" role="status"><span class="lost-text"><span>{tn(lost.length, 'The server lost {count} playlist at its last scan', 'The server lost {count} playlists at its last scan')}</span><span class="quiet">{lost.map(each => each.name).join(', ')}</span></span><button class="ghost" disabled={puttingBack} onclick={putBackLost}>{puttingBack ? t('Putting back…') : t('Put back')}</button><button class="let-go" title={t('Dismiss')} aria-label={t('Dismiss')} onclick={letGo}>✕</button></div>{/if}
  {#if !loading && !items.length && !lost.length}<p class="quiet">{t('No saved playlists on the server yet. Use New playlist to make one.')}</p>{/if}
  <div class="playlists {layout}" use:selectable={{ scope: 'playlists', noun: 'playlist', actions: listActions }}>
  {#each listed as item (item.id)}
    {@const known = factsOf(item)}
    <div class="playlist" data-select-key={String(item.id)} title={known?.artists.join(', ') || item.playlist}>
      <button class="open" onclick={() => openView({ kind: 'playlist', key: String(item.id), title: item.playlist })}>
        <span class="collage"><CoverMosaic covers={known?.covers ?? []} name={item.playlist} rich={layout !== 'list'} size={layout === 'tiles' ? 300 : 160} /></span>
        <span class="about"><span class="name">{item.playlist}</span>{#if layout !== 'list'}<span class="fact">{known?.artists.join(', ') || '\u00a0'}</span>{/if}<span class="fact size">{known ? sizeText(known) : '\u00a0'}</span><span class="time">{#if known?.seconds}<span class="fact size">{lengthText(known.seconds)}</span><span class="blocks" title={t('Each block is one hour')}>{#each hourBlocks(known.seconds, blocks) as filled}<i><b style:width="{filled * 100}%"></b></i>{/each}</span>{:else}{'\u00a0'}{/if}</span><span class="fact">{known ? madeText(known) || '\u00a0' : '\u00a0'}</span></span>
      </button>
      <button class="play" title={t('Play')} aria-label={t('Play') + ' ' + item.playlist} onclick={() => play(String(item.id), item.playlist)}><svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><path d="M8 5v14l11-7z" fill="currentColor" /></svg></button>
    </div>
  {/each}
  </div>
{/if}

<style>
  .list { display: flex; flex-direction: column; gap: 2px; }
  .lost { display: flex; align-items: center; gap: 10px; margin: 0 0 14px; padding: 8px 8px 8px 14px; background: var(--panel); border: 1px solid var(--line); border-radius: 10px; } .lost-text { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; } .lost-text .quiet { font-size: 12px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .let-go { flex: none; width: 30px; height: 30px; padding: 0; background: none; border: 0; border-radius: 8px; color: var(--fg-quiet); cursor: pointer; } .let-go:hover { background: var(--hover); color: var(--fg); }
  .row { display: flex; align-items: center; gap: 10px; width: 100%; min-height: 48px; background: none; border: 0; color: var(--fg); padding: 5px 8px; border-radius: 8px; font: inherit; text-align: left; cursor: pointer; }
  .row:hover { background: var(--hover); }
  /* Tiles: the collage with its details under it. Cards: the same side by side. List: one line each. Play shows on the collage while pointed at, and always in the list */
  .playlists { display: grid; } .playlists.tiles { grid-template-columns: repeat(auto-fill, minmax(180px, 1fr)); gap: 18px 16px; } .playlists.cards { grid-template-columns: repeat(auto-fill, minmax(320px, 1fr)); gap: 12px 14px; } .playlists.list { gap: 2px; }
  .playlist { position: relative; min-width: 0; border-radius: 12px; } .playlist:hover { background: var(--hover); } .cards .playlist { background: var(--panel); border: 1px solid var(--line); } .cards .playlist:hover { background: var(--panel-strong); }
  .open { display: flex; width: 100%; box-sizing: border-box; min-width: 0; background: none; border: 0; border-radius: inherit; color: var(--fg); font: inherit; text-align: left; cursor: pointer; padding: 8px; }
  .tiles .open { flex-direction: column; gap: 9px; } .cards .open { align-items: center; gap: 14px; } .list .open { align-items: center; gap: 12px; padding: 5px 56px 5px 8px; }
  .collage { display: block; width: 100%; flex: none; } .cards .collage { width: 104px; } .list .collage { width: 40px; } .list .collage :global(.mosaic) { border-radius: 5px; box-shadow: none; } .list .collage :global(.letter), .cards .collage :global(.letter) { font-size: 20px; }
  .about { display: flex; flex-direction: column; gap: 2px; min-width: 0; } .list .about { flex: 1; flex-direction: row; align-items: baseline; gap: 14px; }
  .name { font-weight: 600; overflow-wrap: anywhere; display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; line-clamp: 2; overflow: hidden; } .list .name { flex: 1; min-width: 0; -webkit-line-clamp: 1; line-clamp: 1; font-weight: 400; }
  .fact { color: var(--fg-quiet); font-size: 12px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; } .fact.size { color: var(--fg); opacity: 0.85; } .list .fact { min-width: 150px; text-align: right; font-variant-numeric: tabular-nums; }
  .time { display: flex; align-items: center; gap: 10px; min-width: 0; font-size: 12px; } .blocks { flex: 1; display: flex; gap: 2px; min-width: 30px; max-width: 160px; } .blocks i { flex: 1; height: 5px; border-radius: 1.5px; overflow: hidden; background: color-mix(in srgb, var(--fg) 16%, transparent); } .blocks b { display: block; height: 100%; background: var(--accent); }
  .time .fact { min-width: 82px; } .list .time { width: 180px; flex: none; } @media (max-width: 760px) { .list .time { width: 128px; } .list .open { gap: 10px; } .list .about { gap: 10px; } .list .about > .fact { min-width: 0; } }
  .play { position: absolute; display: grid; place-items: center; width: 40px; height: 40px; padding: 0; border: 0; border-radius: 50%; background: var(--accent); color: var(--on-accent); cursor: pointer; opacity: 0; transition: opacity 120ms; box-shadow: 0 4px 14px var(--shadow); }
  .playlist:hover .play, .play:focus-visible { opacity: 1; } .play:hover { filter: brightness(1.1); }
  .tiles .play { right: 16px; top: 16px; } .cards .play { left: 40px; top: 50%; transform: translateY(-50%); } .list .play { right: 10px; top: 50%; transform: translateY(-50%); width: 32px; height: 32px; opacity: 1; background: none; color: var(--accent); box-shadow: none; } .list .play:hover { background: var(--accent-soft); }
  img, .glyph { width: 36px; height: 36px; border-radius: 5px; object-fit: cover; display: grid; place-items: center; background: var(--panel-strong); flex-shrink: 0; }
  .text { flex: 1; min-width: 0; display: flex; flex-direction: column; }
  .text span { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
</style>
