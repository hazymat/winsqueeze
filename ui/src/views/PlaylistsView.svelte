<script lang="ts">
  import { t, tn } from '../lib/i18n'
  import PinButton from '../parts/PinButton.svelte'
  import PageHead from '../parts/PageHead.svelte'
  import { untrack } from 'svelte'
  import { live, artUrl } from '../bridge'
  import { app, ui, openView, toast, formatTime, newPlaylist, playlist } from '../state.svelte'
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
    const fresh = (await live(['playlists', 0, 1000, 'tags:u']))?.playlists_loop
    if (fresh && !playlistId && !loading && JSON.stringify(fresh) !== JSON.stringify(items)) items = fresh
  }
  $effect(() => { if (playlistId) return; playlist.open; untrack(refresh); const timer = setInterval(refresh, 5000); document.addEventListener('visibilitychange', refresh); return () => { clearInterval(timer); document.removeEventListener('visibilitychange', refresh) } })
  const plain = (text: string) => (text ?? '').toLowerCase()
  const shown = $derived(ui.search.length >= 2 ? items.filter(item => plain(item.playlist ?? item.title).includes(plain(ui.search))) : items)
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
  <PageHead title={t('Playlists')} detail={items.length ? t('{count} saved', { count: items.length }) : ''} />
  {#if !loading && !items.length}<p class="quiet">{t('No saved playlists on the server yet. Use New playlist to make one.')}</p>{/if}
  <div use:selectable={{ scope: 'playlists', noun: 'playlist', actions: listActions }}>
  {#each shown as item (item.id)}
    <div class="row" data-select-key={String(item.id)}>
      <button class="main" onclick={() => openView({ kind: 'playlist', key: String(item.id), title: item.playlist })}><span class="glyph">☰</span><span class="text"><span>{item.playlist}</span></span></button>
      <button class="ghost" onclick={() => play(String(item.id), item.playlist)}>{t('Play')}</button>
    </div>
  {/each}
  </div>
{/if}

<style>
  .list { display: flex; flex-direction: column; gap: 2px; }
  .row { display: flex; align-items: center; gap: 10px; width: 100%; min-height: 48px; background: none; border: 0; color: var(--fg); padding: 5px 8px; border-radius: 8px; font: inherit; text-align: left; cursor: pointer; }
  .row:hover { background: var(--hover); }
  .main { flex: 1; min-width: 0; display: flex; align-items: center; gap: 10px; background: none; border: 0; color: var(--fg); font: inherit; text-align: left; cursor: pointer; padding: 0; }
  img, .glyph { width: 36px; height: 36px; border-radius: 5px; object-fit: cover; display: grid; place-items: center; background: var(--panel-strong); flex-shrink: 0; }
  .text { flex: 1; min-width: 0; display: flex; flex-direction: column; }
  .text span { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
</style>
