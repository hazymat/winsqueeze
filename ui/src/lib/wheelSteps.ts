// Turns wheel events into whole volume steps: 2 per notch of an ordinary wheel, in proportion on a touchpad or free-spinning wheel. Up is positive
export function wheelSteps() {
  let travel = 0
  return (event: WheelEvent) => {
    const notches = Number((event as any).wheelDeltaY ?? -event.deltaY) / 120
    if (notches * travel < 0) travel = 0 // turned back: start afresh
    travel += notches * 2; const steps = Math.trunc(travel); travel -= steps; return steps
  }
}
