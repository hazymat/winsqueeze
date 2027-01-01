<script lang="ts">
  import { t } from '../lib/i18n'
  import Hint from './Hint.svelte'
  import { command, query, sendToShell, trackArt } from '../bridge'
  import { app, ui, meters, nav, openSection, back, canGoBack, currentTrack, formatTime } from '../state.svelte'
  import Analyser from './Analyser.svelte'
  import FidelityBadge from './FidelityBadge.svelte'
  import Icon from './Icon.svelte'
  import Meters from './Meters.svelte'
  import FineControl from './FineControl.svelte'
  import { fineDrag, secondPixels, volumePitch } from '../lib/fineDrag'
  import { knock, readyKnocks } from '../lib/knock'
  import { wheelSteps } from '../lib/wheelSteps'
  import { infoQuery } from '../lib/nowPlayingInfo'
  let { mini = false }: { mini?: boolean } = $props()
  let now = $state(Date.now())
  let volumeOpen = $state(false)
  // Mini: the speaker swaps the seek bar for a volume slider until a few seconds after the last change
  let miniVolume = $state(false), miniVolumeTimer = 0
  const showMiniVolume = () => { miniVolume = true; clearTimeout(miniVolumeTimer); miniVolumeTimer = window.setTimeout(() => miniVolume = false, 4000) }
  // A click on the volume selects it (it has the focus, and a ring shows it) until a click elsewhere or Esc. While selected, the wheel over this bar steps the volume, never the position. The mini player needs no click
  let volumeFocused = $state(false), wheelSendTimer = 0
  const volumeSelected = $derived(volumeFocused || volumeOpen), stepsFrom = wheelSteps()
  const focusSlider = (slider: HTMLInputElement) => slider.focus()
  function wheelVolume(event: WheelEvent) {
    if ((!mini && !volumeSelected) || fineVolume !== null || fineSeconds !== null) return
    event.preventDefault(); const steps = stepsFrom(event); if (mini) showMiniVolume(); if (!steps) return
    clearTimeout(volumeReleaseTimer); clearTimeout(wheelSendTimer); const nextVolume = draggingVolume = Math.max(0, Math.min(100, volume + steps))
    const send = () => { lastVolumeSent = Date.now(); command('mixer', 'volume', nextVolume) }
    if (Date.now() - lastVolumeSent > 60) send(); else wheelSendTimer = window.setTimeout(send, 60)
    volumeReleaseTimer = window.setTimeout(() => draggingVolume = null, 1200)
  }
  $effect(() => { const ticker = setInterval(() => now = Date.now(), 250); return () => clearInterval(ticker) })
  // The art opens Now playing; again goes back to exactly where you were (level, search, scroll)
  function showNowPlaying() { if (nav.section !== 'queue' || nav.stack.length) openSection('queue'); else if (canGoBack()) back(); else openSection('artists') }
  const status = $derived(app.nowPlaying)
  const track = $derived(currentTrack())
  const playing = $derived(status?.mode === 'play')
  const duration = $derived(Number(status?.duration ?? track?.duration ?? 0))
  // Smooth position between ~1 s polls
  const position = $derived(Math.min(duration || Infinity, Number(status?.time ?? 0) + (playing ? (now - app.receivedAt) / 1000 : 0)))
  // While dragging, the slider owns the value and sends it continuously (throttled), so polls don't yank it back
  let draggingVolume = $state<number | null>(null)
  let lastVolumeSent = 0, volumeReleaseTimer = 0
  const volume = $derived(draggingVolume ?? Math.abs(Number(status?.['mixer volume'] ?? 0)))
  function dragVolume(event: Event) {
    if (fineVolume !== null || fineVolumeEnded) { (event.target as HTMLInputElement).value = String(volume); return } // the big display has the mouse
    clearTimeout(volumeReleaseTimer); if (mini) showMiniVolume(); draggingVolume = Number((event.target as HTMLInputElement).value)
    if (Date.now() - lastVolumeSent > 60) { lastVolumeSent = Date.now(); command('mixer', 'volume', draggingVolume) }
  }
  function releaseVolume(event: Event) { if (fineVolumeEnded) { (event.target as HTMLInputElement).value = String(volume); return }; command('mixer', 'volume', (event.target as HTMLInputElement).value); volumeReleaseTimer = window.setTimeout(() => draggingVolume = null, 1200) }
  // Press and hold (0.45 s, still) for fine control: a big display over the whole window that follows the mouse until it's let go. Esc drops it
  const holdDelay = 450, stillPixels = 4
  function pressAndHold(event: PointerEvent, open: (clientX: number) => void, drag: (clientX: number) => void, close: (dropped: boolean) => void) {
    const held = event.currentTarget as HTMLElement; let stillX = event.clientX, holdTimer = 0, opened = false
    const wait = () => { clearTimeout(holdTimer); holdTimer = window.setTimeout(() => { opened = true; held.style.cursor = 'none'; open(stillX) }, holdDelay) }
    const move = (moved: PointerEvent) => { if (opened) drag(moved.clientX); else if (Math.abs(moved.clientX - stillX) > stillPixels) { stillX = moved.clientX; wait() } }
    const finish = (dropped: boolean) => { clearTimeout(holdTimer); window.removeEventListener('pointermove', move); window.removeEventListener('pointerup', letGo); window.removeEventListener('pointercancel', drop); window.removeEventListener('blur', drop); window.removeEventListener('keydown', escape, true); held.style.cursor = ''; if (opened) close(dropped) }
    const letGo = () => finish(false), drop = () => finish(true), escape = (key: KeyboardEvent) => { if (key.key === 'Escape' && opened) { key.preventDefault(); key.stopPropagation(); drop() } }
    window.addEventListener('pointermove', move); window.addEventListener('pointerup', letGo); window.addEventListener('pointercancel', drop); window.addEventListener('blur', drop); window.addEventListener('keydown', escape, true); wait()
  }
  const onceReleased = (dropped: boolean, clear: () => void) => { if (dropped) window.addEventListener('pointerup', () => setTimeout(clear), { once: true }); else setTimeout(clear) } // after Esc the button is still down, and its click or change comes when it goes up
  let fineVolume = $state<number | null>(null), fineVolumeEnded = false
  function holdVolume(event: PointerEvent) {
    if (event.button !== 0) return
    fineVolumeEnded = false; let anchorX = 0, anchorLevel = 0, volumeBefore = volume
    const send = () => { lastVolumeSent = Date.now(); command('mixer', 'volume', draggingVolume) }
    pressAndHold(event, clientX => { clearTimeout(volumeReleaseTimer); anchorX = clientX; anchorLevel = volume; fineVolume = draggingVolume = volume }, clientX => {
      const next = fineDrag(anchorLevel, anchorX, clientX, 100, window.innerWidth, 1 / volumePitch); anchorX = next.anchorX; fineVolume = Math.max(0, Math.min(100, next.level))
      if (Math.round(fineVolume) !== draggingVolume) { draggingVolume = Math.round(fineVolume); knock(); if (Date.now() - lastVolumeSent > 60) send() }
    }, dropped => {
      if (dropped) draggingVolume = volumeBefore
      send(); fineVolume = null; fineVolumeEnded = true; onceReleased(dropped, () => fineVolumeEnded = false); if (mini) showMiniVolume(); volumeReleaseTimer = window.setTimeout(() => draggingVolume = null, 1200) // the slider's own change event comes straight after
    })
  }
  let fineSeconds = $state<number | null>(null), fineSeekEnded = false
  function holdSeek(event: PointerEvent) {
    if (event.button !== 0 || !duration) return
    const bar = event.currentTarget as HTMLElement, box = bar.getBoundingClientRect(), heldTrack = track?.id, top = duration, before = position, hopEvery = ownSelected ? 450 : 700, endSpared = 5
    fineSeekEnded = false; let anchorX = 0, anchorLevel = 0, scrubTimer = 0, hopSent = 0, heard = -1
    // Scrubbing: while the track plays, the music hops to the spot under the mark, with room for a little music between hops. A paused track stays silent, and the last seconds are left out so the next track doesn't start
    const scrub = () => {
      if (!playing || scrubTimer) return
      const wait = hopSent + hopEvery - Date.now(); if (wait > 0) { scrubTimer = window.setTimeout(() => { scrubTimer = 0; scrub() }, wait); return }
      const spot = Math.floor(Math.min(fineSeconds!, Math.max(0, top - endSpared))); if (spot === heard || track?.id !== heldTrack) return
      heard = spot; hopSent = Date.now(); command('time', spot)
    }
    pressAndHold(event, clientX => { loadWaveform(); anchorX = clientX; anchorLevel = fineSeconds = Math.max(0, Math.min(1, (clientX - box.left) / box.width)) * top; scrub() }, clientX => {
      const next = fineDrag(anchorLevel, anchorX, clientX, top, window.innerWidth, 1 / secondPixels); anchorX = next.anchorX; const second = Math.floor(fineSeconds!); fineSeconds = Math.max(0, Math.min(top, next.level)); if (Math.floor(fineSeconds) !== second) knock(); scrub()
    }, dropped => { clearTimeout(scrubTimer); const spot = Math.floor(dropped ? before : fineSeconds!), alreadyThere = spot === heard && Date.now() - hopSent < 1000; if (track?.id === heldTrack && !alreadyThere && (!dropped || heard >= 0)) command('time', spot); fineSeconds = null; fineSeekEnded = true; onceReleased(dropped, () => fineSeekEnded = false) }) // the click that follows letting go mustn't seek again
  }
  // The track's waveform, asked for when the mouse rests on the seek bar of a playing track or holds it, so nothing is read otherwise (#383). Streams have none
  let waveform = $state<number[]>([]), waveformFor = '', waveformTimer = 0
  const waveformKey = $derived(track && Number(track.remote) !== 1 && Number(track.id) > 0 ? String(track.id) : '')
  $effect(() => { if (waveformKey !== waveformFor) { waveform = []; waveformFor = '' } })
  function loadWaveform() {
    const key = waveformKey; if (!key || waveformFor === key) return
    waveformFor = key; query<number[]>('waveform', { track: key }).then(slots => { if (waveformFor !== key) return; if (slots?.length) waveform = slots.map(slot => slot / 100); else waveformFor = '' })
  }
  // Mini: lyrics pop out into a window of their own, offered when the playing track has some
  let hasLyrics = $state(false), lyricsFor = ''
  $effect(() => {
    const playing = track, key = mini && playing ? [playing.id, playing.artist, playing.album, playing.title].join('|') : ''
    if (key === lyricsFor) return
    if (key && app.nowPlaying?.mode !== 'play') { hasLyrics = false; return } // looked up once it plays, not at start-up (#383)
    lyricsFor = key; hasLyrics = false
    if (key && app.trackInfoTabs.includes('lyrics')) infoQuery('lyrics', playing).then(result => { if (lyricsFor === key) hasLyrics = !!result?.found })
  })
  const ownSelected = $derived(!app.selectedPlayer || app.selectedPlayer === app.ownPlayer)
  // Record (SPEC.md › Recording): only while this PC's player plays a radio station or other stream (never library files), or while a recording runs
  const recording = $derived(app.status?.recording ?? {})
  const showRecord = $derived(recording.available && ownSelected && (recording.on || status?.remote == 1))
  const recordedFor = $derived(recording.on && recording.startedAt ? formatTime((now - recording.startedAt) / 1000) : '')
  const seek = (event: MouseEvent) => { if (fineSeekEnded) return; const bar = event.currentTarget as HTMLElement; const ratio = (event.clientX - bar.getBoundingClientRect().left) / bar.clientWidth; if (duration) command('time', Math.round(ratio * duration)) }
  // Hold Next / Previous (after half a second) to scan through the track like a CD player: hops of 5 s, a little music between each; a tap still skips
  let scanDirection = $state(0), scanUsed = false
  function holdToScan(button: HTMLElement, direction: number) {
    let holdTimer = 0, hopTimer = 0
    const stop = () => { clearTimeout(holdTimer); clearInterval(hopTimer); scanDirection = 0 }
    const start = (event: PointerEvent) => { if (event.button !== 0) return; scanUsed = false; holdTimer = window.setTimeout(() => { scanUsed = true; scanDirection = direction; const hop = () => command('time', direction > 0 ? '+5' : '-5'); hop(); hopTimer = window.setInterval(hop, 450) }, 500) }
    button.addEventListener('pointerdown', start); button.addEventListener('pointerup', stop); button.addEventListener('pointerleave', stop); button.addEventListener('pointercancel', stop)
    return { destroy: () => { stop(); button.removeEventListener('pointerdown', start); button.removeEventListener('pointerup', stop); button.removeEventListener('pointerleave', stop); button.removeEventListener('pointercancel', stop) } }
  }
</script>
<svelte:window onkeydown={(event) => { if (event.key === 'Escape' && volumeSelected && !event.defaultPrevented) { event.preventDefault(); volumeOpen = false; (document.activeElement as HTMLElement | null)?.blur() } }} />

<div class="transport-host" class:mini-host={mini}>
<footer class="transport" class:mini onwheel={wheelVolume}>
  <div class="left">
  <button class="now" onclick={showNowPlaying} title={t('Now playing')}>
    {#if trackArt(track)}<img src={trackArt(track, 120)} alt="" />{:else}<span class="no-art">♪</span>{/if}
    <span class="text"><span class="title">{track?.title ?? t('Nothing playing')}</span><span class="artist" title={track?.artist ?? (ownSelected ? app.status?.message ?? '' : '')}>{track?.artist ?? (ownSelected ? app.status?.message ?? '' : '')}</span></span>
  </button>
  {#if showRecord}<button class="record" class:on={recording.on} onclick={() => sendToShell({ type: 'toggleRecording' })} title={recording.on ? t('Recording {time}', { time: recordedFor }) + (recording.files > 1 ? ' · ' + t('file {count}', { count: recording.files }) : '') + '. ' + t('Click to stop') : t('Record this station')} aria-label={recording.on ? t('Stop recording') : t('Record')}><span class="dot"></span>{#if recording.on && !mini}<span class="rec-time">{recordedFor}</span>{/if}</button>{#if !mini && !recording.on}<span class="record-anchor"><Hint id="transport-record" text={t('Click to record this station')} bubble /></span>{/if}{/if}
  </div>
  <div class="centre">
    <div class="buttons">
      <button class:scanning={scanDirection < 0} use:holdToScan={-1} onclick={() => { if (!scanUsed) command('playlist', 'index', '-1'); scanUsed = false }} aria-label={t('Previous')} title={t('Previous (hold to rewind)')}><Icon name="previous" /></button>
      <button class="play" onclick={() => command('pause', playing ? '1' : '0')} aria-label={playing ? t('Pause') : t('Play')}><Icon name={playing ? 'pause' : 'play'} size={20} /></button>
      <button class:scanning={scanDirection > 0} use:holdToScan={1} onclick={() => { if (!scanUsed) command('playlist', 'index', '+1'); scanUsed = false }} aria-label={t('Next')} title={t('Next (hold to fast-forward)')}><Icon name="next" /></button>
    </div>
    {#if mini && miniVolume}<div class="seek-row mini-volume"><input type="range" min="0" max="100" value={volume} oninput={dragVolume} onpointerenter={readyKnocks} onpointerdown={holdVolume} onchange={releaseVolume} aria-label={t('Volume')} title={t('Volume (scroll, or hold for fine control)')} /><span class="time">{volume}</span></div>
    {:else}<div class="seek-row">
      <span class="time">{formatTime(position)}</span>
      <div class="seek" role="slider" tabindex="0" aria-label={t('Seek')} title={t('Seek (hold for the big waveform)')} aria-valuenow={Math.round(position)} onpointerenter={() => { readyKnocks(); if (playing) waveformTimer = window.setTimeout(loadWaveform, 150) }} onpointerleave={() => clearTimeout(waveformTimer)} onpointerdown={holdSeek} onclick={seek} onkeydown={(event) => { if (event.key === 'ArrowRight') command('time', Math.round(position + 10)); if (event.key === 'ArrowLeft') command('time', Math.max(0, Math.round(position - 10))) }}>
        <div class="fill" style:width={duration ? `${(position / duration) * 100}%` : '0'}></div>
      </div>
      <span class="time">{formatTime(duration)}</span>
    </div>{/if}
  </div>
  <div class="right">
    <div class="meter-anchor"><button class="pixel-meter" title={t('Equaliser (click to open or close)')} onclick={() => sendToShell({ type: 'toggleEq' })}><Analyser levels={meters.bands} compact={true} segments={14} /></button><Hint id="transport-eq" text={t('Click for EQ')} bubble /></div>
    <div class="volume" onfocusin={(event) => volumeFocused = (event.target as HTMLElement).matches('input')} onfocusout={() => volumeFocused = false}>
      <FidelityBadge />
      <input type="range" min="0" max="100" value={volume} oninput={dragVolume} onpointerenter={readyKnocks} onpointerdown={holdVolume} onchange={releaseVolume} aria-label={t('Volume')} title={t('Volume (click, then scroll; hold for fine control)')} />
      <span class="volume-number" class:show={draggingVolume !== null || volumeSelected}>{volume}</span>
      <button class="volume-icon" class:on={volumeOpen} aria-expanded={volumeOpen} onclick={() => volumeOpen = !volumeOpen} aria-label={t('Volume')}><Icon name="volume" /></button>
      {#if volumeOpen}<div class="volume-pop"><input use:focusSlider type="range" min="0" max="100" value={volume} oninput={dragVolume} onpointerenter={readyKnocks} onpointerdown={holdVolume} onchange={releaseVolume} aria-label={t('Volume')} title={t('Volume (click, then scroll; hold for fine control)')} /></div>{/if}
    </div>
    {#if mini}<div class="mini-meters"><Meters size="large" /></div>{#if hasLyrics}<button class="mini-speaker" onclick={() => sendToShell({ type: 'openLyrics' })} title={t('Lyrics in a window of their own')}><Icon name="lyrics" size={16} /></button>{/if}<button class="mini-speaker" class:on={miniVolume} onclick={() => miniVolume ? miniVolume = false : showMiniVolume()} title={t('Volume (or scroll)')}><Icon name="volume" size={16} /></button><button class="pin" class:on={ui.pinned} onclick={() => { ui.pinned = !ui.pinned; sendToShell({ type: 'setTopmost', on: ui.pinned }) }} title={t('Always on top')}><Icon name="pin" size={16} /></button>{/if}
  </div>
</footer>
{#if fineSeconds !== null}<FineControl kind="seek" level={fineSeconds} top={duration} shape={waveform} />{:else if fineVolume !== null}<FineControl kind="volume" level={fineVolume} top={100} />{/if}
</div>

<style>
  /* The host is the size container: a container query can't restyle the container itself */
  .transport-host { container-type: inline-size; } .mini-host { height: 100%; container-type: size; }
  .transport { display: grid; grid-template-columns: minmax(0, 1fr) minmax(260px, 1.3fr) minmax(max-content, 1fr); /* equal sides keep the buttons centred; the right never shrinks below its content */ align-items: center; gap: 16px; padding: 10px 16px; background: var(--glass); backdrop-filter: blur(var(--blur)) saturate(1.4); border-top: 1px solid var(--line); }
  .left { display: flex; align-items: center; gap: 8px; min-width: 0; }
  /* Record: a quiet red ring beside a playing station; solid and pulsing while it records */
  .record { display: flex; align-items: center; gap: 6px; flex-shrink: 0; height: 26px; padding: 0 7px; background: none; border: 0; border-radius: 13px; cursor: pointer; color: #e5484d; font: inherit; }
  .record:hover { background: var(--hover); }
  .record .dot { width: 10px; height: 10px; border-radius: 50%; box-sizing: border-box; border: 2px solid currentColor; opacity: 0.75; }
  .record:hover .dot { opacity: 1; }
  .record.on .dot { background: currentColor; opacity: 1; animation: recording-pulse 1.4s ease-in-out infinite; }
  .rec-time { font-size: 11px; font-variant-numeric: tabular-nums; }
  @keyframes recording-pulse { 0%, 100% { box-shadow: 0 0 0 0 color-mix(in srgb, #e5484d 60%, transparent); } 50% { box-shadow: 0 0 0 5px transparent; opacity: 0.55; } }
  .now { display: flex; align-items: center; gap: 10px; min-width: 0; background: none; border: 0; color: var(--fg); cursor: pointer; text-align: left; padding: 0; font: inherit; }
  .now img, .no-art { width: 52px; height: 52px; border-radius: 6px; object-fit: cover; flex-shrink: 0; display: grid; place-items: center; background: var(--panel-strong); box-shadow: 0 2px 10px var(--shadow); }
  .text { display: flex; flex-direction: column; min-width: 0; }
  .title { font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .artist { color: var(--fg-quiet); font-size: 12px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .centre { display: flex; flex-direction: column; align-items: center; gap: 4px; min-width: 0; }
  .buttons { display: flex; gap: 14px; align-items: center; }
  .buttons button { display: grid; place-items: center; padding: 0; background: none; border: 0; color: var(--fg); cursor: pointer; width: 36px; height: 36px; border-radius: 50%; transition: background 120ms, transform 80ms; }
  .buttons button:hover { background: var(--hover); }
  .buttons button:active { transform: scale(0.94); }
  .buttons .play { width: 44px; height: 44px; color: var(--on-accent); background: linear-gradient(180deg, color-mix(in srgb, var(--accent) 100%, white 22%), var(--accent)); box-shadow: 0 4px 14px color-mix(in srgb, var(--accent) 40%, transparent), inset 0 1px 0 rgba(255, 255, 255, 0.35); }
  .buttons .play:hover { background: linear-gradient(180deg, color-mix(in srgb, var(--accent) 100%, white 32%), var(--accent)); }
  .seek-row { display: flex; align-items: center; gap: 8px; width: 100%; }
  .time { color: var(--fg-quiet); font-size: 11px; font-variant-numeric: tabular-nums; min-width: 34px; text-align: center; }
  .seek { flex: 1; height: 5px; background: var(--track); border-radius: 3px; cursor: pointer; position: relative; touch-action: none; }
  .seek:hover { height: 7px; } .seek::before { content: ""; position: absolute; inset: -4px 0 -7px; } /* easier to catch than it looks */
  .fill { height: 100%; background: var(--accent); border-radius: 3px; }
  /* glowing segments over a soft pool of their own light, behind a faint glass edge */
  .pixel-meter { position: relative; display: flex; width: 76px; height: 46px; padding: 4px 4px 7px; background: none; border: 0; cursor: pointer; border-radius: 6px; } /* the analyser opens the EQ */
  .pixel-meter :global(canvas) { filter: drop-shadow(0 0 4px rgba(92, 230, 200, 0.7)); }
  .pixel-meter::before { content: ""; position: absolute; left: 6px; right: 6px; bottom: 0; height: 7px; border-radius: 50%; background: radial-gradient(closest-side, rgba(92, 230, 200, 0.25), transparent); filter: blur(2px); pointer-events: none; }
  .pixel-meter::after { content: ""; position: absolute; inset: 0; border-radius: 6px; pointer-events: none; border: 1px solid rgba(255, 255, 255, 0.07); background: linear-gradient(180deg, rgba(255, 255, 255, 0.1), transparent 35%); }
  /* No bezel here: the bars sit straight on the glass bar */
  .pixel-meter :global(.frame), .pixel-meter :global(.window) { background: none; box-shadow: none; padding: 0; } .pixel-meter :global(.window::after) { display: none; }
  .pixel-meter :global(.analyser) { flex: 1; } .pixel-meter:hover { filter: brightness(1.15); }
  .right { display: flex; align-items: center; justify-content: flex-end; gap: 10px; min-width: 0; }
  .right > * { flex-shrink: 0; }
  /* The right column sizes to its content, so it can never spill over the buttons */
  .record-anchor { position: relative; width: 0; align-self: center; margin-left: -23px; } /* the tip centres over the record dot */
  .right { align-self: stretch; } .meter-anchor { position: relative; margin: 0 auto; } /* the analyser sits midway between the seek bar and the volume */
  /* Format and Bit-perfect/Scaled stacked above the slider, which sits low, in line with the seek bar */
  .volume { position: relative; display: flex; flex-direction: column; align-items: flex-end; justify-content: flex-end; align-self: stretch; gap: 5px; }
  .volume input { width: 90px; accent-color: var(--accent); }
  .volume input:focus { outline: 2px solid var(--accent); outline-offset: 3px; border-radius: 4px; } .volume-icon.on { color: var(--accent); background: var(--accent-soft); border-radius: 6px; } /* selected: the wheel moves it */
  /* the number appears beside the slider while hovering, dragging or selected */
  .volume-number { position: absolute; right: calc(100% + 6px); bottom: 1px; color: var(--fg-quiet); font-size: 10px; font-variant-numeric: tabular-nums; opacity: 0; transition: opacity 150ms; pointer-events: none; }
  .volume:hover .volume-number, .volume-number.show { opacity: 1; }
  .volume-icon { display: none; background: none; border: 0; cursor: pointer; color: var(--fg); padding: 4px; }
  .volume-pop { position: absolute; bottom: 36px; right: 0; background: var(--panel-solid); border: 1px solid var(--line); border-radius: 8px; padding: 10px; box-shadow: 0 8px 24px var(--shadow); }
  .pin { background: none; border: 0; cursor: pointer; opacity: 0.5; color: var(--fg); padding: 4px; } .pin.on { opacity: 1; }
  /* Never drop transport controls: collapse the readout, player switcher, seek times, then the volume slider (SPEC.md › Transport) */
  @container (max-width: 900px) { .transport { grid-template-columns: minmax(0, 1fr) minmax(200px, 1.4fr) auto; } }
  @container (max-width: 700px) { .time, .meter-anchor { display: none; } }
  @container (max-width: 540px) { .volume > input, .volume-number, .volume :global(.fidelity) { display: none; } .volume { justify-content: center; } .volume-icon { display: block; } .transport { grid-template-columns: 1fr auto auto; } .seek-row { display: none; } }
  /* Mini: Winamp-style strip */
  .mini { grid-template-columns: fit-content(55%) minmax(0, 1fr); grid-template-rows: auto auto; gap: 6px 10px; padding: 10px; height: 100%; box-sizing: border-box; border: 0; }
  .mini .centre { grid-column: 1 / 3; grid-row: 2; flex-direction: row; }
  .mini .seek-row { display: flex; } .mini .seek-row .time { display: none; }
  .mini .volume, .mini .meter-anchor { display: none; }
  .mini .right { gap: 4px; }
  .mini .title, .mini .artist { white-space: normal; display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; overflow-wrap: anywhere; } /* wrap into the spare height instead of truncating */
  .mini .title { line-height: 1.25; }
  /* mini meters fill whatever the title and artist leave: the text column takes its natural width (wrapping past 55%), the meters get the rest of the row */
  .mini-meters { flex: 1 1 0; min-width: 0; align-self: stretch; container-type: size; display: flex; justify-content: center; align-items: center; } .mini .right > .mini-meters { flex-shrink: 1; }
  .mini-meters :global(.meters) { gap: 6px; } .mini-meters :global(:is(.large .vu, .large .designed)) { width: min((100cqw - 6px) / 2, 100cqh * 1.66, 300px); height: auto; } .mini-meters :global(.large .designed) { width: min((100cqw - 6px) / 2, 100cqh * 1.66 * var(--aspect-scale, 1), 300px); }
  .mini-meters :global(.large .panel) { width: auto; height: min(100cqh, 100cqw / var(--aspect), 180px); } /* whole panels: as big as fits, their own shape */
  .mini-meters :global(.large .spectrum) { width: min(100cqw, 100cqh * 2.2, 360px); height: min(100cqh, 160px); }
  .mini-speaker { background: none; border: 0; cursor: pointer; color: var(--fg); opacity: 0.6; padding: 4px; } .mini-speaker.on, .mini-speaker:hover { opacity: 1; color: var(--accent); }
  .mini-volume input { flex: 1; accent-color: var(--accent); } .mini .mini-volume .time { display: inline; }
  @container (max-width: 480px) or (max-height: 230px) { .mini-meters { display: none; } } /* small mini player: no meters, the title and artist get the room */
  .mini .now img, .mini .no-art { width: clamp(44px, min(100cqh - 96px, 20cqw), 150px); height: clamp(44px, min(100cqh - 96px, 20cqw), 150px); }
  .buttons button.scanning { color: var(--accent); background: var(--accent-soft); }
  .mini .buttons { gap: 6px; } .mini .buttons button { width: 30px; height: 30px; } .mini .buttons .play { width: 34px; height: 34px; }
</style>
