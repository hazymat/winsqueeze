import { sendToShell } from '../bridge'
// A knock in a haptic mouse for each step a control moves (app/Shell/MouseHaptics.cs). Steps that come faster than you could tell apart are left out, so a fast drag doesn't buzz
const quietMilliseconds = 40
let lastKnockAt = 0
export const readyKnocks = () => sendToShell({ type: 'hapticsReady' }) // the mouse has reached a control that knocks
export function knock() { const now = performance.now(); if (now - lastKnockAt < quietMilliseconds) return; lastKnockAt = now; sendToShell({ type: 'knock' }) }
