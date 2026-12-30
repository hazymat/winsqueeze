// How far a dragging pointer moves the volume or the playing position in fine control. The room from where it was held to each edge of the window covers the rest of the way, so both ends stay in reach
const edge_margin = 28
export function fineDrag(anchorLevel: number, anchorX: number, pointerX: number, top: number, windowWidth: number, perPixel: number) {
  const moved = pointerX - anchorX, room = Math.max(20, moved < 0 ? anchorX - edge_margin : windowWidth - edge_margin - anchorX), span = moved < 0 ? anchorLevel : top - anchorLevel
  // An end that's near: a steady drag, and the anchor comes along past it so turning back moves at once
  if (span / room <= perPixel) { const reach = span / perPixel, travel = Math.abs(moved), direction = Math.sign(moved); return travel <= reach ? { level: anchorLevel + direction * travel * perPixel, anchorX } : { level: anchorLevel + direction * span, anchorX: pointerX - direction * reach } }
  const travel = Math.min(1, Math.abs(moved) / room), gentle = perPixel * room / span
  return { level: anchorLevel + Math.sign(moved) * span * (gentle * travel + (1 - gentle) * travel ** 3), anchorX }
}
export const volumePitch = 18, secondPixels = 10
