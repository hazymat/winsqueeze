<script lang="ts">
  import { t } from '../lib/i18n'
  import { formatTime } from '../state.svelte'
  import { secondPixels, volumePitch } from '../lib/fineDrag'
  // Fine control: the value, a band sliding under a fixed mark in the middle of the window, its scale and a hint, for the volume and for the playing position
  let { kind, level, top, shape = [] }: { kind: 'seek' | 'volume'; level: number; top: number; shape?: number[] } = $props()
  const toBody = (node: HTMLElement) => { document.body.appendChild(node); return { destroy: () => node.remove() } } // the glass transport bar would otherwise keep it inside itself
  let width = $state(window.innerWidth)
  const barPitch = 10, slotsPerSecond = 4 // the waveform's (TrackWaveform.cs)
  const shapeAt = (second: number) => { if (!shape.length) return 0.1; const place = Math.max(0, Math.min(shape.length - 1, second * slotsPerSecond)), low = Math.floor(place), high = Math.min(shape.length - 1, low + 1); return shape[low] * (1 - place + low) + shape[high] * (place - low) }
  const seconds = $derived.by(() => { const list: number[] = [], reach = width / 2 / secondPixels, step = barPitch / secondPixels; for (let second = Math.max(0, Math.ceil(level - reach)); second <= Math.min(top, level + reach); second += step) list.push(second); return list })
  const steps = Array.from({ length: 101 }, (unused, step) => step)
</script>
<svelte:window bind:innerWidth={width} />

<div class="fine" use:toBody>
  <div class="value">{kind === 'seek' ? formatTime(level) : Math.round(level)}</div>
  <div class="band">
    {#if kind === 'seek'}{#each seconds as second (second)}<i class:lit={second <= level} style:left={`${width / 2 + (second - level) * secondPixels}px`} style:height={`${6 + shapeAt(second) * 90}%`}></i>{#if second % 10 === 0}<span style:left={`${width / 2 + (second - level) * secondPixels}px`}>{formatTime(second)}</span>{/if}{/each}
    {:else}{#each steps as step}<i class:lit={step <= Math.round(level)} style:left={`${width / 2 + (step - level) * volumePitch}px`} style:height={`${step % 10 === 0 ? 82 : step % 5 === 0 ? 55 : 33}%`}></i>{#if step % 10 === 0}<span style:left={`${width / 2 + (step - level) * volumePitch}px`}>{step}</span>{/if}{/each}{/if}
    <b></b>
  </div>
  <div class="hint">{kind === 'seek' ? t('Drag towards the edge for the start or end') : t('Drag towards the edge for 0 or 100')}</div>
</div>

<style>
  .fine { position: fixed; inset: 0; z-index: 1000; display: flex; flex-direction: column; justify-content: center; background: color-mix(in srgb, var(--bg) 97%, transparent); color: var(--fg); cursor: none; /* the mark in the middle is the pointer meanwhile */ user-select: none; animation: arrive 160ms ease-out; }
  .value { text-align: center; font-size: min(150px, 28vh, 26vw); line-height: 1.12; font-weight: 200; letter-spacing: -0.03em; font-variant-numeric: tabular-nums; }
  .band { position: relative; height: min(220px, 32vh); margin: min(24px, 3vh) 0 40px; } i, b, span { position: absolute; transform: translate(-50%, -50%); top: 50%; }
  i { width: 5px; border-radius: 2.5px; background: color-mix(in srgb, var(--fg) 20%, transparent); transition: height 250ms ease-out; } i.lit { background: var(--accent); }
  b { left: 50%; width: 4px; height: 100%; border-radius: 2px; background: var(--fg); }
  span { top: calc(100% + 18px); color: var(--fg-quiet); font-size: 16px; font-variant-numeric: tabular-nums; }
  .hint { margin-top: 24px; text-align: center; color: var(--fg-quiet); font-size: 16px; }
  @media (max-height: 340px) { .hint { display: none; } .band { margin-bottom: 26px; } span { top: calc(100% + 12px); font-size: 11px; } } /* mini player */
  @keyframes arrive { from { opacity: 0; } }
</style>
